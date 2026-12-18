using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using HeroesReplay.CLI.OpenTelemetry;
using HeroesReplay.Core.Telemetry;
using Xunit;

namespace HeroesReplay.Tests.Unit.Telemetry;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class AspireDashboardHostTests
{
    [Fact]
    public void Endpoints_MatchTheLocalAspireDashboard()
    {
        Assert.Equal(18888, new Uri(AspireDashboardHost.UiUrl).Port);
        Assert.Equal(4317, new Uri(AspireDashboardHost.OtlpGrpcEndpoint).Port);
        Assert.Equal(4318, new Uri(AspireDashboardHost.OtlpHttpEndpoint).Port);
        Assert.Equal(
            AspireDashboardHost.OtlpGrpcEndpoint,
            HeroesReplayOpenTelemetry.DefaultOtlpEndpoint
        );
        Assert.DoesNotContain("docker", AspireDashboardHost.RunArguments);
        Assert.DoesNotContain("compose", AspireDashboardHost.RunArguments);
        Assert.Contains("--allow-anonymous", AspireDashboardHost.RunArguments);
        Assert.Contains(AspireDashboardHost.UiUrl, AspireDashboardHost.RunArguments);
        Assert.Contains(AspireDashboardHost.OtlpGrpcEndpoint, AspireDashboardHost.RunArguments);
    }

    [Fact]
    public void RunArguments_PassTheTraceLimitToTheDashboard()
    {
        // The stream PC's dashboard held 8.5 GB with the default 10,000 traces (2026-10-08).
        string run = AspireDashboardHost.RunArguments;
        int separator = run.IndexOf(" -- ", StringComparison.Ordinal);

        Assert.True(separator > 0);
        Assert.Contains(
            "--Dashboard:TelemetryLimits:MaxTraceCount=1000",
            run[separator..],
            StringComparison.Ordinal
        );
        Assert.Contains("--Dashboard:TelemetryLimits:MaxLogCount=2000", run[separator..]);
    }

    [Fact]
    public void Resolve_CarriesTheConfiguredLimitsAndGcVariables()
    {
        var settings = new TelemetryDashboardSettings
        {
            MaxTraceCount = 300,
            GcHeapHardLimitMb = 512,
        };

        AspireCliInvocation invocation = AspireDashboardHost.Resolve(
            Array.Empty<string>(),
            path => false,
            aspireOnPath: true,
            @"C:\heroesreplay",
            settings
        );

        Assert.Contains("--Dashboard:TelemetryLimits:MaxTraceCount=300", invocation.Arguments);
        Assert.Equal("0", invocation.Environment["DOTNET_gcServer"]);
        Assert.Equal("0x20000000", invocation.Environment["DOTNET_GCHeapHardLimit"]);
    }

    [Fact]
    public void PowerShellStartCommand_SetsTheDashboardVariablesBeforeStartProcess()
    {
        string script = AspireDashboardHost.PowerShellStartCommand(
            "aspire",
            AspireDashboardHost.RunArguments,
            @"C:\heroesreplay",
            @"C:\logs\aspire-dashboard.log",
            @"C:\logs\aspire-dashboard.err.log",
            @"C:\logs\aspire-dashboard.pid",
            new Dictionary<string, string>
            {
                ["DOTNET_gcServer"] = "0",
                ["DOTNET_GCConserveMemory"] = "5",
                ["BAD NAME; rm"] = "x",
            }
        );

        int start = script.IndexOf("Start-Process", StringComparison.Ordinal);
        int variable = script.IndexOf("$env:DOTNET_gcServer = '0';", StringComparison.Ordinal);
        Assert.InRange(variable, 0, start);
        Assert.Contains("$env:DOTNET_GCConserveMemory = '5';", script);
        Assert.DoesNotContain("BAD NAME", script);
    }

    [Fact]
    public void Ensure_WhenOtlpIsListening_DoesNotStartAProcess()
    {
        int starts = 0;
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => true,
            invocation =>
            {
                starts++;
                return new AspireProcessStart(1, null, null);
            },
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: false,
            pathFallbackDirectory: null,
            log: _ => { },
            wait: _ => { },
            startupBudget: TimeSpan.Zero
        );

        Assert.True(result.Listening);
        Assert.False(result.Launched);
        Assert.Equal(0, starts);
        Assert.Contains("already listening", result.Detail);
    }

    [Fact]
    public void Ensure_StartsTheLocalDotnetToolAgainstTheDashboardEndpoints()
    {
        string root = NewManifestRoot();
        try
        {
            AspireCliInvocation seen = null;
            DashboardEnsureResult result = AspireDashboardHost.Ensure(
                () => seen != null,
                invocation =>
                {
                    seen = invocation;
                    return new AspireProcessStart(42, null, null);
                },
                pid => true,
                new[] { Path.Combine(root, "src", "bin") },
                AspireDashboardHost.ManifestDeclaresAspire,
                aspireOnPath: true,
                pathFallbackDirectory: root,
                log: _ => { },
                wait: _ => throw new InvalidOperationException("should not wait"),
                startupBudget: TimeSpan.FromMinutes(5)
            );

            Assert.True(result.Listening);
            Assert.True(result.Launched);
            Assert.Equal("dotnet", seen.FileName);
            Assert.Equal(root, seen.WorkingDirectory);
            Assert.StartsWith("aspire dashboard run", seen.Arguments);
            Assert.Contains("--allow-anonymous", seen.Arguments);
            Assert.Contains("http://127.0.0.1:18888", seen.Arguments);
            Assert.Contains("http://127.0.0.1:4317", seen.Arguments);
            Assert.Contains("http://127.0.0.1:4318", seen.Arguments);
            Assert.DoesNotContain("docker", seen.Arguments);
            Assert.Contains("logs, metrics, and traces", result.Detail);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Ensure_FallsBackToAspireOnPath()
    {
        AspireCliInvocation seen = null;
        AspireDashboardHost.Ensure(
            () => seen != null,
            invocation =>
            {
                seen = invocation;
                return new AspireProcessStart(9, null, null);
            },
            pid => true,
            new[] { Path.GetTempPath() },
            path => false,
            aspireOnPath: true,
            pathFallbackDirectory: @"C:\aspire-cli",
            log: _ => { },
            wait: _ => { },
            startupBudget: TimeSpan.Zero
        );

        Assert.Equal("aspire", seen.FileName);
        Assert.Equal(@"C:\aspire-cli", seen.WorkingDirectory);
        Assert.StartsWith("dashboard run", seen.Arguments);
        Assert.DoesNotContain("docker", seen.Arguments);
    }

    [Fact]
    public void Ensure_MissingCli_LogsAndDoesNotThrow()
    {
        var lines = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => false,
            invocation => throw new InvalidOperationException("should not start"),
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: false,
            pathFallbackDirectory: null,
            lines.Add,
            wait: _ => { },
            startupBudget: TimeSpan.Zero
        );

        Assert.False(result.Listening);
        Assert.False(result.Launched);
        Assert.Contains(lines, line => line.Contains("was not started"));
        Assert.Contains(lines, line => line.Contains("heroesreplay deps install"));
        Assert.Contains(lines, line => line.Contains("Continuing without the dashboard"));
    }

    [Fact]
    public void Ensure_StartFailure_ContinuesWithoutTheDashboard()
    {
        var lines = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => false,
            invocation => new AspireProcessStart(null, "restore failed", null),
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: true,
            pathFallbackDirectory: @"C:\repo",
            lines.Add,
            wait: _ => { },
            startupBudget: TimeSpan.Zero
        );

        Assert.False(result.Listening);
        Assert.False(result.Launched);
        Assert.Contains(lines, line => line.Contains("restore failed"));
        Assert.Contains(lines, line => line.Contains("Continuing without the dashboard"));
    }

    [Fact]
    public void Ensure_ProcessExitsBeforePortOpens_IncludesLogTail()
    {
        string log = Path.Combine(Path.GetTempPath(), $"aspire-dashboard-{Guid.NewGuid():N}.log");
        try
        {
            File.WriteAllText(
                log,
                "Run 'dotnet tool restore' to make the aspire command available."
            );
            DashboardEnsureResult result = AspireDashboardHost.Ensure(
                () => false,
                invocation => new AspireProcessStart(7, null, log),
                pid => false,
                Array.Empty<string>(),
                path => false,
                aspireOnPath: true,
                pathFallbackDirectory: @"C:\repo",
                log: _ => { },
                wait: _ => throw new InvalidOperationException("should not wait"),
                startupBudget: TimeSpan.FromMinutes(5)
            );

            Assert.False(result.Listening);
            Assert.True(result.Launched);
            Assert.Contains("exited before", result.Detail);
            Assert.Contains("dotnet tool restore", result.Detail);
            Assert.Contains("Continuing without the dashboard", result.Detail);
        }
        finally
        {
            File.Delete(log);
        }
    }

    [Fact]
    public void ApplyExporterEnvironment_SetsGrpcEndpointWithoutOverwriting()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        AspireDashboardHost.ApplyExporterEnvironment(
            name => values.TryGetValue(name, out string value) ? value : null,
            (name, value) => values[name] = value
        );

        Assert.Equal(AspireDashboardHost.OtlpGrpcEndpoint, values["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        Assert.Equal("grpc", values["OTEL_EXPORTER_OTLP_PROTOCOL"]);

        values["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://10.0.0.8:4317";
        AspireDashboardHost.ApplyExporterEnvironment(
            name => values.TryGetValue(name, out string value) ? value : null,
            (name, value) => values[name] = value
        );
        Assert.Equal("http://10.0.0.8:4317", values["OTEL_EXPORTER_OTLP_ENDPOINT"]);
    }

    [Fact]
    public void PowerShellStartCommand_MinimizesTheDashboardAndDoesNotUseDocker()
    {
        string script = AspireDashboardHost.PowerShellStartCommand(
            "dotnet",
            "aspire " + AspireDashboardHost.RunArguments,
            @"C:\heroesreplay\worktrees\develop",
            @"C:\logs\aspire-dashboard.log",
            @"C:\logs\aspire-dashboard.err.log",
            @"C:\logs\aspire-dashboard.pid"
        );

        Assert.Contains("-WindowStyle Minimized", script);
        Assert.DoesNotContain("-WindowStyle Hidden", script);
        Assert.Contains("-FilePath 'dotnet'", script);
        Assert.Contains("'aspire'", script);
        Assert.Contains("'dashboard'", script);
        Assert.Contains("'--allow-anonymous'", script);
        Assert.Contains("'http://127.0.0.1:4317'", script);
        Assert.Contains(@"-WorkingDirectory 'C:\heroesreplay\worktrees\develop'", script);
        Assert.DoesNotContain("docker", script);
        Assert.DoesNotContain("compose", script);
        Assert.DoesNotContain("-WindowStyle Normal", script);
    }

    [Fact]
    public void IsCommandOnPath_FindsAspireExe()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"aspire-path-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, "aspire.exe");
        try
        {
            File.WriteAllText(exe, "");
            Assert.True(AspireDashboardHost.IsCommandOnPath("aspire", dir + ";C:\\Windows"));
            Assert.False(AspireDashboardHost.IsCommandOnPath("missing-tool", dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("dotnet", true)]
    [InlineData("dotnet.exe", true)]
    [InlineData("aspire", true)]
    [InlineData("Aspire.EXE", true)]
    [InlineData("docker", false)]
    [InlineData("heroesreplay", false)]
    [InlineData(null, false)]
    public void IsDashboardLauncher_OnlyMatchesTheCli(string name, bool expected)
    {
        Assert.Equal(expected, AspireDashboardHost.IsDashboardLauncher(name));
    }

    [Fact]
    public void StopRecorded_KillsOnlyTheAspireLauncher()
    {
        var killed = new List<int>();
        var lines = new List<string>();
        int code = AspireDashboardHost.StopRecorded(
            "15",
            pid => "dotnet",
            NoChildren,
            killed.Add,
            lines.Add
        );

        Assert.Equal(0, code);
        Assert.Equal(new[] { 15 }, killed);
        Assert.Contains(lines, line => line.Contains("Stopped Aspire dashboard pid 15"));

        killed.Clear();
        int left = AspireDashboardHost.StopRecorded(
            "15",
            pid => "notepad",
            NoChildren,
            killed.Add,
            lines.Add
        );
        Assert.Equal(1, left);
        Assert.Empty(killed);

        int empty = AspireDashboardHost.StopRecorded(
            "",
            pid => "dotnet",
            NoChildren,
            killed.Add,
            lines.Add
        );
        Assert.Equal(0, empty);
        int gone = AspireDashboardHost.StopRecorded(
            "15",
            pid => null,
            NoChildren,
            killed.Add,
            lines.Add
        );
        Assert.Equal(0, gone);
    }

    [Fact]
    public void StopRecorded_KillsTheCmdShimOnlyWhileTheAspireCliIsItsChild()
    {
        // The stream PC recorded cmd.exe: `aspire` on PATH is the dotnet tool shim aspire.cmd.
        var killed = new List<int>();
        var lines = new List<string>();
        int shim = AspireDashboardHost.StopRecorded(
            "17228",
            pid => "cmd",
            pid => new[] { "conhost.exe", "aspire.exe" },
            killed.Add,
            lines.Add
        );

        Assert.Equal(0, shim);
        Assert.Equal(new[] { 17228 }, killed);

        killed.Clear();
        int reused = AspireDashboardHost.StopRecorded(
            "17228",
            pid => "cmd",
            pid => new[] { "conhost.exe", "heroesreplay.exe" },
            killed.Add,
            lines.Add
        );

        Assert.Equal(1, reused);
        Assert.Empty(killed);
        Assert.Contains(lines, line => line.Contains("Pid 17228 is cmd, not the Aspire CLI"));
    }

    private static IEnumerable<string> NoChildren(int pid) => Array.Empty<string>();

    [Fact]
    public void IsPortListening_SeesALoopbackListener()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            Assert.True(AspireDashboardHost.IsPortListening(port));
        }
        finally
        {
            listener.Stop();
        }

        Assert.False(AspireDashboardHost.IsPortListening(port));
    }

    [Fact]
    public void Repo_UsesTheAspireToolAndNotCompose()
    {
        string root = AspireDashboardHost.FindToolDirectory(
            AppContext.BaseDirectory,
            AspireDashboardHost.ManifestDeclaresAspire
        );

        Assert.False(string.IsNullOrWhiteSpace(root));
        string manifest = File.ReadAllText(Path.Combine(root, ".config", "dotnet-tools.json"));
        Assert.Contains("\"aspire.cli\"", manifest);
        Assert.Contains("\"aspire\"", manifest);
        Assert.False(File.Exists(Path.Combine(root, "deploy", "aspire", "docker-compose.yml")));
    }

    [Fact]
    public void AfterLauncherWait_WhenPowershellExits_ReturnsTheDashboardPid()
    {
        AspireLauncherDecision decision = AspireDashboardHost.AfterLauncherWait(
            exitedWithinBudget: true,
            portListening: false,
            pid: 4242,
            exitCode: 0,
            errorText: null
        );

        Assert.False(decision.KillLauncherOnly);
        Assert.Equal(4242, decision.Pid);
        Assert.Null(decision.Error);
    }

    [Fact]
    public void AfterLauncherWait_WhenThePortIsUp_LeavesTheDashboardRunning()
    {
        AspireLauncherDecision timedOut = AspireDashboardHost.AfterLauncherWait(
            exitedWithinBudget: false,
            portListening: true,
            pid: null,
            exitCode: null,
            errorText: null
        );
        AspireLauncherDecision exitedWithoutPid = AspireDashboardHost.AfterLauncherWait(
            exitedWithinBudget: true,
            portListening: true,
            pid: null,
            exitCode: 0,
            errorText: null
        );

        Assert.False(timedOut.KillLauncherOnly);
        Assert.Equal(1, timedOut.Pid);
        Assert.Null(timedOut.Error);
        Assert.False(exitedWithoutPid.KillLauncherOnly);
        Assert.Equal(1, exitedWithoutPid.Pid);
    }

    [Fact]
    public void AfterLauncherWait_WhenPowershellTimesOutAndThePortIsDown_KillsOnlyTheLauncher()
    {
        AspireLauncherDecision decision = AspireDashboardHost.AfterLauncherWait(
            exitedWithinBudget: false,
            portListening: false,
            pid: 9,
            exitCode: null,
            errorText: null
        );

        Assert.True(decision.KillLauncherOnly);
        Assert.Null(decision.Pid);
        Assert.Contains("timed out", decision.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AfterLauncherWait_WhenPowershellExitsWithoutAPid_ReportsTheError()
    {
        AspireLauncherDecision decision = AspireDashboardHost.AfterLauncherWait(
            exitedWithinBudget: true,
            portListening: false,
            pid: null,
            exitCode: 1,
            errorText: "aspire missing"
        );

        Assert.False(decision.KillLauncherOnly);
        Assert.Null(decision.Pid);
        Assert.Equal("aspire missing", decision.Error);
    }

    [Fact]
    public void Ensure_WhenTheDashboardComesUp_OpensTheDashboardUrl()
    {
        bool started = false;
        var opened = new List<string>();
        var lines = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => started,
            invocation =>
            {
                started = true;
                return new AspireProcessStart(42, null, null);
            },
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: true,
            pathFallbackDirectory: @"C:\repo",
            lines.Add,
            wait: _ => { },
            startupBudget: TimeSpan.FromMinutes(5),
            openBrowser: opened.Add
        );

        Assert.True(result.Listening);
        Assert.True(result.Launched);
        Assert.Equal(new[] { AspireDashboardHost.UiUrl }, opened);
        Assert.Contains(lines, line => line == "Opening http://127.0.0.1:18888.");
    }

    [Fact]
    public void Ensure_WhenTheDashboardComesUpHeadless_LogsTheUrlAndOpensNothing()
    {
        bool started = false;
        var lines = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => started,
            invocation =>
            {
                started = true;
                return new AspireProcessStart(42, null, null);
            },
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: true,
            pathFallbackDirectory: @"C:\repo",
            lines.Add,
            wait: _ => { },
            startupBudget: TimeSpan.FromMinutes(5),
            openBrowser: AspireDashboardHost.BrowserOpener(false)
        );

        Assert.True(result.Listening);
        Assert.True(result.Launched);
        Assert.Contains(lines, line => line.Contains("UI http://127.0.0.1:18888"));
        Assert.DoesNotContain(lines, line => line.StartsWith("Opening "));
    }

    [Fact]
    public void BrowserOpener_OnlyOtelUpGetsABrowser()
    {
        Assert.Null(AspireDashboardHost.BrowserOpener(false));
        Assert.NotNull(AspireDashboardHost.BrowserOpener(true));
    }

    [Fact]
    public void Ensure_WhenAlreadyListening_DoesNotOpenTheBrowser()
    {
        var opened = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => true,
            invocation => throw new InvalidOperationException("should not start"),
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: false,
            pathFallbackDirectory: null,
            log: _ => { },
            wait: _ => { },
            startupBudget: TimeSpan.Zero,
            openBrowser: opened.Add
        );

        Assert.True(result.Listening);
        Assert.False(result.Launched);
        Assert.Empty(opened);
    }

    [Fact]
    public void Ensure_WhenAlreadyListeningAndRequested_OpensTheDashboardUrl()
    {
        var opened = new List<string>();
        var lines = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => true,
            invocation => throw new InvalidOperationException("should not start"),
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: false,
            pathFallbackDirectory: null,
            lines.Add,
            wait: _ => { },
            startupBudget: TimeSpan.Zero,
            openWhenAlreadyListening: true,
            openBrowser: opened.Add
        );

        Assert.True(result.Listening);
        Assert.False(result.Launched);
        Assert.Equal(new[] { "http://127.0.0.1:18888" }, opened);
        Assert.Contains(lines, line => line == "Opening http://127.0.0.1:18888.");
    }

    [Fact]
    public void Ensure_WhenStartFails_DoesNotOpenTheBrowser()
    {
        var opened = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => false,
            invocation => new AspireProcessStart(null, "restore failed", null),
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: true,
            pathFallbackDirectory: @"C:\repo",
            log: _ => { },
            wait: _ => { },
            startupBudget: TimeSpan.Zero,
            openBrowser: opened.Add
        );

        Assert.False(result.Listening);
        Assert.False(result.Launched);
        Assert.Empty(opened);
    }

    [Fact]
    public void Ensure_WhenTheBrowserThrows_StillReportsTheDashboardListening()
    {
        bool started = false;
        var lines = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => started,
            invocation =>
            {
                started = true;
                return new AspireProcessStart(42, null, null);
            },
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: true,
            pathFallbackDirectory: @"C:\repo",
            lines.Add,
            wait: _ => { },
            startupBudget: TimeSpan.FromMinutes(5),
            openBrowser: _ => throw new InvalidOperationException("browser blocked")
        );

        Assert.True(result.Listening);
        Assert.True(result.Launched);
        Assert.Contains(lines, line =>
            line.Contains("Could not open http://127.0.0.1:18888. browser blocked")
        );
    }

    [Fact]
    public void Ensure_WhenTheProcessExitsBeforeThePortOpens_DoesNotOpenTheBrowser()
    {
        var opened = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => false,
            invocation => new AspireProcessStart(7, null, null),
            pid => false,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: true,
            pathFallbackDirectory: @"C:\repo",
            log: _ => { },
            wait: _ => throw new InvalidOperationException("should not wait"),
            startupBudget: TimeSpan.FromMinutes(5),
            openBrowser: opened.Add
        );

        Assert.False(result.Listening);
        Assert.True(result.Launched);
        Assert.Empty(opened);
    }

    [Fact]
    public void Ensure_WhenThePortNeverOpens_DoesNotOpenTheBrowser()
    {
        var opened = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => false,
            invocation => new AspireProcessStart(7, null, null),
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: true,
            pathFallbackDirectory: @"C:\repo",
            log: _ => { },
            wait: _ => { },
            startupBudget: TimeSpan.Zero,
            openBrowser: opened.Add
        );

        Assert.False(result.Listening);
        Assert.True(result.Launched);
        Assert.Empty(opened);
    }

    [Fact]
    public void Resolve_PrefersThePinnedInstallOverTheManifestAndPath()
    {
        string root = NewManifestRoot();
        try
        {
            string pinned = Touch(root, "tools", "aspire", "aspire.exe");

            AspireCliInvocation invocation = AspireDashboardHost.Resolve(
                new[] { Path.Combine(root, "src", "bin") },
                AspireDashboardHost.ManifestDeclaresAspire,
                aspireOnPath: true,
                root,
                pinnedExecutables: [pinned]
            );

            Assert.Equal(pinned, invocation.FileName);
            Assert.StartsWith("dashboard run", invocation.Arguments, StringComparison.Ordinal);
            Assert.Equal(root, invocation.WorkingDirectory);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Resolve_FallsBackToTheAccountsOwnInstallWhenPathMissesIt()
    {
        // The stream PC's supervisor runs as a new account with no aspire on PATH (2026-12-18).
        string root = NewManifestRoot();
        try
        {
            string user = Touch(root, "profile", ".aspire", "bin", "aspire.exe");
            IReadOnlyList<string> candidates = AspireDashboardHost.UserExecutables(
                Path.Combine(root, "profile")
            );

            AspireCliInvocation invocation = AspireDashboardHost.Resolve(
                Array.Empty<string>(),
                path => false,
                aspireOnPath: false,
                root,
                pinnedExecutables: [Path.Combine(root, "tools", "aspire", "aspire.exe")],
                userExecutables: candidates
            );

            Assert.Contains(user, candidates);
            Assert.Equal(user, invocation.FileName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Ensure_MissingCli_InstallsThePinnedCliAndStartsIt()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aspire-pinned-{Guid.NewGuid():N}");
        try
        {
            string pinned = Path.Combine(root, "aspire", "aspire.exe");
            int installs = 0;
            AspireCliInvocation seen = null;
            DashboardEnsureResult result = AspireDashboardHost.Ensure(
                () => seen != null,
                invocation =>
                {
                    seen = invocation;
                    return new AspireProcessStart(42, null, null);
                },
                pid => true,
                Array.Empty<string>(),
                path => false,
                aspireOnPath: false,
                pathFallbackDirectory: root,
                log: _ => { },
                wait: _ => { },
                startupBudget: TimeSpan.FromSeconds(1),
                pinnedExecutables: [pinned],
                installPinned: () =>
                {
                    installs++;
                    Directory.CreateDirectory(Path.GetDirectoryName(pinned));
                    File.WriteAllText(pinned, "exe");
                    return pinned;
                }
            );

            Assert.Equal(1, installs);
            Assert.True(result.Listening);
            Assert.Equal(pinned, seen.FileName);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Ensure_FailedInstall_ContinuesWithoutTheDashboard()
    {
        var lines = new List<string>();
        DashboardEnsureResult result = AspireDashboardHost.Ensure(
            () => false,
            invocation => throw new InvalidOperationException("should not start"),
            pid => true,
            Array.Empty<string>(),
            path => false,
            aspireOnPath: false,
            pathFallbackDirectory: null,
            lines.Add,
            wait: _ => { },
            startupBudget: TimeSpan.Zero,
            installPinned: () => throw new IOException("disk full")
        );

        Assert.False(result.Listening);
        Assert.Contains(lines, line => line.Contains("disk full"));
        Assert.Contains("heroesreplay deps install", result.Detail);
    }

    [Fact]
    public void PinnedExecutable_IsTheAspireFolderUnderTheDependencyDirectory()
    {
        Assert.Equal(
            @"E:\tools\aspire\aspire.exe",
            AspireDashboardHost.PinnedExecutable(
                new HeroesReplay.Core.Dependencies.DependencySettings { Directory = @"E:\tools" }
            )
        );
    }

    private static string Touch(string root, params string[] parts)
    {
        string path = Path.Combine([root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "exe");
        return path;
    }

    private static string NewManifestRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), $"aspire-manifest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, ".config"));
        Directory.CreateDirectory(Path.Combine(root, "src", "bin"));
        File.WriteAllText(
            Path.Combine(root, ".config", "dotnet-tools.json"),
            """
            { "tools": { "aspire.cli": { "commands": [ "aspire" ] } } }
            """
        );
        return root;
    }
}
