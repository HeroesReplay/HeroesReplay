using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using HeroesReplay.Core.Dependencies;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.Telemetry;

namespace HeroesReplay.CLI.OpenTelemetry;

public sealed record AspireCliInvocation(string FileName, string Arguments, string WorkingDirectory)
{
    /// <summary>Variables set for the dashboard process only: its GC settings (#538).</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; }
}

public sealed record AspireProcessStart(int? Pid, string Error, string LogPath);

public sealed record AspireLauncherDecision(bool KillLauncherOnly, int? Pid, string Error);

public sealed record DashboardEnsureResult(bool Listening, bool Launched, string Detail);

public static class AspireDashboardHost
{
    public const string UiUrl = "http://127.0.0.1:18888";
    public const string OtlpGrpcEndpoint = "http://127.0.0.1:4317";
    public const string OtlpHttpEndpoint = "http://127.0.0.1:4318";
    public const int UiPort = 18888;
    public const int OtlpGrpcPort = 4317;
    public const int OtlpHttpPort = 4318;

    private const string BaseRunArguments =
        "dashboard run --allow-anonymous --non-interactive --nologo --frontend-url "
        + UiUrl
        + " --otlp-grpc-url "
        + OtlpGrpcEndpoint
        + " --otlp-http-url "
        + OtlpHttpEndpoint;

    /// <summary>The run arguments with the default <see cref="TelemetryDashboardSettings"/>.</summary>
    public static string RunArguments => RunArgumentsFor(null);

    /// <summary>
    /// The arguments after <c>--</c> go to the dashboard itself: its telemetry limits
    /// (<c>OpenTelemetry:Dashboard</c>), far below its defaults, because it runs for days on the
    /// stream PC (8.5 GB with the default 10,000 traces, 2026-10-08).
    /// </summary>
    public static string RunArgumentsFor(TelemetryDashboardSettings settings)
    {
        IReadOnlyList<string> limits = (
            settings ?? new TelemetryDashboardSettings()
        ).DashboardArguments();
        return limits.Count == 0
            ? BaseRunArguments
            : BaseRunArguments + " -- " + string.Join(" ", limits);
    }

    public static readonly TimeSpan StartupBudget = TimeSpan.FromSeconds(30);

    public static string LogDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HeroesReplay",
            "logs"
        );

    public static string StdoutLogPath => Path.Combine(LogDirectory, "aspire-dashboard.log");

    public static string StderrLogPath => Path.Combine(LogDirectory, "aspire-dashboard.err.log");

    public static string PidPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HeroesReplay",
            "aspire-dashboard.pid"
        );

    public static void ApplyExporterEnvironment()
    {
        ApplyExporterEnvironment(
            name => Environment.GetEnvironmentVariable(name),
            (name, value) => Environment.SetEnvironmentVariable(name, value)
        );
    }

    public static void ApplyExporterEnvironment(
        Func<string, string> getVariable,
        Action<string, string> setVariable
    )
    {
        ArgumentNullException.ThrowIfNull(getVariable);
        ArgumentNullException.ThrowIfNull(setVariable);
        if (string.IsNullOrWhiteSpace(getVariable("OTEL_EXPORTER_OTLP_ENDPOINT")))
        {
            setVariable("OTEL_EXPORTER_OTLP_ENDPOINT", OtlpGrpcEndpoint);
        }

        if (string.IsNullOrWhiteSpace(getVariable("OTEL_EXPORTER_OTLP_PROTOCOL")))
        {
            setVariable("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc");
        }
    }

    /// <summary>
    /// Starts the dashboard when it is not listening yet. Only <c>otel up</c> passes
    /// <paramref name="openBrowser"/>. The supervisor and spectate start it headless and only log
    /// its URL, because a dashboard tab left open on the stream PC grows without bound (#478).
    /// </summary>
    public static bool EnsureRunning(
        bool openBrowser = false,
        TelemetryDashboardSettings settings = null
    ) => EnsureRunningResult(openBrowser, settings, installWhenMissing: openBrowser).Listening;

    /// <summary>
    /// The supervisor's relaunch (#538): stops a recorded dashboard that runs but no longer
    /// listens, then starts one. Null when OTLP answers, otherwise why it does not.
    /// </summary>
    public static string Relaunch(TelemetryDashboardSettings settings)
    {
        if (IsPortListening(OtlpGrpcPort))
        {
            return null;
        }

        try
        {
            if (
                File.Exists(PidPath)
                && int.TryParse(File.ReadAllText(PidPath).Trim(), out int pid)
                && ProcessAlive(pid)
            )
            {
                Log(
                    $"Aspire dashboard pid {pid} runs but {OtlpGrpcEndpoint} is not listening. Stopping it before the relaunch."
                );
                StopRunning();
            }
        }
        catch (Exception e)
        {
            Log($"Could not stop the old Aspire dashboard before the relaunch: {e.Message}");
        }

        DashboardEnsureResult result = EnsureRunningResult(
            false,
            settings,
            installWhenMissing: true
        );
        return result.Listening ? null : result.Detail;
    }

    /// <summary>
    /// <paramref name="installWhenMissing"/>: <c>otel up</c> and the supervisor's relaunch install
    /// the pinned Aspire CLI when none is found. Spectate and <c>services start</c> never wait on
    /// that download; the watchdog's next relaunch does it.
    /// </summary>
    private static DashboardEnsureResult EnsureRunningResult(
        bool openBrowser,
        TelemetryDashboardSettings settings,
        bool installWhenMissing
    )
    {
        try
        {
            settings ??= LoadSettings();
            Action<string> opener = BrowserOpener(openBrowser);
            ApplyExporterEnvironment();
            using var mutex = new Mutex(false, @"Local\HeroesReplay.AspireDashboard");
            bool locked = false;
            try
            {
                locked = mutex.WaitOne(StartupBudget + TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                locked = true;
            }

            if (!locked)
            {
                if (IsPortListening(OtlpGrpcPort))
                {
                    Console.WriteLine(
                        $"Aspire dashboard is already listening. UI {UiUrl}. OTLP gRPC {OtlpGrpcEndpoint}."
                    );
                    if (openBrowser)
                    {
                        TryOpenDashboard(opener, Log);
                    }

                    return new DashboardEnsureResult(true, false, "already listening");
                }

                const string held =
                    "Aspire dashboard lock is held and OTLP is not listening yet. Continuing without the dashboard.";
                Console.Error.WriteLine(held);
                return new DashboardEnsureResult(false, false, held);
            }

            try
            {
                DependencySettings dependencies = LoadDependencySettings();
                return Ensure(
                    () => IsPortListening(OtlpGrpcPort),
                    Launch,
                    ProcessAlive,
                    SearchStarts(),
                    ManifestDeclaresAspire,
                    IsCommandOnPath("aspire", Environment.GetEnvironmentVariable("PATH")),
                    Directory.GetCurrentDirectory(),
                    Log,
                    Thread.Sleep,
                    StartupBudget,
                    openBrowser,
                    opener,
                    settings,
                    [PinnedExecutable(dependencies)],
                    UserExecutables(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    ),
                    installWhenMissing ? () => InstallPinned(dependencies, Log) : null
                );
            }
            finally
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException) { }
            }
        }
        catch (Exception e)
        {
            string failed =
                $"Aspire dashboard was not started. Continuing without the dashboard. {e.Message}";
            Console.Error.WriteLine(failed);
            return new DashboardEnsureResult(false, false, failed);
        }
    }

    /// <summary>
    /// <c>OpenTelemetry:Dashboard</c> from the effective appsettings. Defaults when it cannot be
    /// read, so a bad file never keeps the dashboard down.
    /// </summary>
    public static TelemetryDashboardSettings LoadSettings()
    {
        try
        {
            return ServiceCollectionExtensions.LoadTelemetrySettings().Dashboard
                ?? new TelemetryDashboardSettings();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(
                $"Could not read OpenTelemetry:Dashboard. Using its defaults. {e.Message}"
            );
            return new TelemetryDashboardSettings();
        }
    }

    public static DashboardEnsureResult Ensure(
        Func<bool> otlpListening,
        Func<AspireCliInvocation, AspireProcessStart> start,
        Func<int, bool> processAlive,
        IEnumerable<string> searchStarts,
        Func<string, bool> manifestDeclaresAspire,
        bool aspireOnPath,
        string pathFallbackDirectory,
        Action<string> log,
        Action<TimeSpan> wait,
        TimeSpan startupBudget,
        bool openWhenAlreadyListening = false,
        Action<string> openBrowser = null,
        TelemetryDashboardSettings settings = null,
        IReadOnlyList<string> pinnedExecutables = null,
        IReadOnlyList<string> userExecutables = null,
        Func<string> installPinned = null
    )
    {
        ArgumentNullException.ThrowIfNull(otlpListening);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(wait);

        if (otlpListening())
        {
            string already =
                $"Aspire dashboard is already listening. UI {UiUrl}. OTLP gRPC {OtlpGrpcEndpoint}.";
            log(already);
            if (openWhenAlreadyListening)
            {
                TryOpenDashboard(openBrowser, log);
            }

            return new DashboardEnsureResult(true, false, already);
        }

        AspireCliInvocation invocation = Resolve(
            searchStarts,
            manifestDeclaresAspire,
            aspireOnPath,
            pathFallbackDirectory,
            settings,
            pinnedExecutables,
            userExecutables
        );
        if (invocation == null && installPinned != null)
        {
            log("The Aspire CLI was not found. Installing the pinned Aspire CLI (deps install).");
            string installed = null;
            try
            {
                installed = installPinned();
            }
            catch (Exception e)
            {
                log($"The pinned Aspire CLI was not installed: {e.Message}");
            }

            if (!string.IsNullOrWhiteSpace(installed))
            {
                invocation = Resolve(
                    searchStarts,
                    manifestDeclaresAspire,
                    aspireOnPath,
                    pathFallbackDirectory,
                    settings,
                    [installed],
                    userExecutables
                );
            }
        }

        if (invocation == null)
        {
            string missing =
                "Aspire dashboard was not started: the Aspire CLI was not found. "
                + "Run `heroesreplay deps install` to install the pinned Aspire CLI. "
                + "Continuing without the dashboard.";
            log(missing);
            return new DashboardEnsureResult(false, false, missing);
        }

        log(
            $"Starting Aspire dashboard with `{invocation.FileName} {invocation.Arguments}` in {invocation.WorkingDirectory}."
        );
        AspireProcessStart started = start(invocation);
        if (started == null || started.Pid is not int pid || pid <= 0)
        {
            string reason = string.IsNullOrWhiteSpace(started?.Error)
                ? "process did not start"
                : started.Error;
            string failed =
                $"Aspire dashboard was not started ({reason}). Continuing without the dashboard.";
            log(failed);
            return new DashboardEnsureResult(false, false, failed);
        }

        log($"Aspire dashboard launcher pid {pid}. Waiting for {OtlpGrpcEndpoint}.");
        DateTimeOffset deadline = DateTimeOffset.UtcNow + startupBudget;
        while (true)
        {
            if (otlpListening())
            {
                string up =
                    $"Aspire dashboard is up. UI {UiUrl}. OTLP gRPC {OtlpGrpcEndpoint}. "
                    + "CLI processes export logs, metrics, and traces there.";
                log(up);
                TryOpenDashboard(openBrowser, log);
                return new DashboardEnsureResult(true, true, up);
            }

            if (processAlive != null && !processAlive(pid))
            {
                string tail = Tail(started.LogPath);
                string exited =
                    $"Aspire dashboard process {pid} exited before {OtlpGrpcEndpoint} was listening. "
                    + "Continuing without the dashboard.";
                if (!string.IsNullOrWhiteSpace(tail))
                {
                    exited += " " + tail;
                }

                log(exited);
                return new DashboardEnsureResult(false, true, exited);
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                break;
            }

            wait(TimeSpan.FromMilliseconds(200));
        }

        string pending =
            $"Aspire dashboard launcher pid {pid} is running but {OtlpGrpcEndpoint} is not listening yet. "
            + "Continuing without waiting. CLI export stays pointed at that endpoint.";
        log(pending);
        return new DashboardEnsureResult(false, true, pending);
    }

    /// <summary>
    /// Where the Aspire CLI comes from, first found wins: the pinned <c>deps install</c> copy
    /// (<paramref name="pinnedExecutables"/>, independent of the Windows account), a source tree's
    /// dotnet tool manifest, <c>aspire</c> on PATH, then the account's own installs
    /// (<paramref name="userExecutables"/>), which a supervisor started before PATH changed misses.
    /// </summary>
    public static AspireCliInvocation Resolve(
        IEnumerable<string> searchStarts,
        Func<string, bool> manifestDeclaresAspire,
        bool aspireOnPath,
        string pathFallbackDirectory,
        TelemetryDashboardSettings settings = null,
        IReadOnlyList<string> pinnedExecutables = null,
        IReadOnlyList<string> userExecutables = null
    )
    {
        settings ??= new TelemetryDashboardSettings();
        string run = RunArgumentsFor(settings);
        IReadOnlyDictionary<string, string> environment = settings.ProcessEnvironment();
        string working = string.IsNullOrWhiteSpace(pathFallbackDirectory)
            ? Directory.GetCurrentDirectory()
            : pathFallbackDirectory;
        string pinned = FirstExisting(pinnedExecutables);
        if (pinned != null)
        {
            return new AspireCliInvocation(pinned, run, working) { Environment = environment };
        }

        if (searchStarts != null && manifestDeclaresAspire != null)
        {
            foreach (string start in searchStarts)
            {
                string directory = FindToolDirectory(start, manifestDeclaresAspire);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    return new AspireCliInvocation("dotnet", "aspire " + run, directory)
                    {
                        Environment = environment,
                    };
                }
            }
        }

        if (aspireOnPath)
        {
            return new AspireCliInvocation("aspire", run, working) { Environment = environment };
        }

        string user = FirstExisting(userExecutables);
        return user == null
            ? null
            : new AspireCliInvocation(user, run, working) { Environment = environment };
    }

    /// <summary><c>Dependencies:Directory\aspire\aspire.exe</c>, where <c>deps install</c> puts it.</summary>
    public static string PinnedExecutable(DependencySettings dependencies) =>
        Path.Combine(
            DependencySettings.ToolDirectory(dependencies, DependencyManifest.AspireName),
            "aspire.exe"
        );

    /// <summary>
    /// The account's own Aspire CLI installs: the global dotnet tool and the Aspire install script.
    /// </summary>
    public static IReadOnlyList<string> UserExecutables(string userProfile)
    {
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            return Array.Empty<string>();
        }

        return
        [
            Path.Combine(userProfile, ".dotnet", "tools", "aspire.exe"),
            Path.Combine(userProfile, ".dotnet", "tools", "aspire.cmd"),
            Path.Combine(userProfile, ".aspire", "bin", "aspire.exe"),
        ];
    }

    /// <summary>
    /// Installs the pinned Aspire CLI the way <c>deps install</c> does (size and SHA-256 checked,
    /// staged, one install per tools folder), bounded by <c>Dependencies:DownloadTimeout</c>.
    /// Returns its <c>aspire.exe</c>, or null when it is not there afterwards.
    /// </summary>
    public static string InstallPinned(DependencySettings dependencies, Action<string> log)
    {
        string root = DependencySettings.Root(dependencies);
        TimeSpan timeout =
            dependencies?.DownloadTimeout > TimeSpan.Zero
                ? dependencies.DownloadTimeout
                : TimeSpan.FromMinutes(5);
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("HeroesReplay", "1"));
        using var limit = new CancellationTokenSource(timeout);
        DependencyInstallResult result;
        try
        {
            result = new DependencyInstaller(http, log)
                .InstallAsync(DependencyManifest.Aspire, root, limit.Token)
                .GetAwaiter()
                .GetResult();
        }
        catch (OperationCanceledException)
        {
            log(
                $"The pinned Aspire CLI was not installed: no finish within Dependencies:DownloadTimeout ({timeout})."
            );
            return null;
        }

        log(result.Message);
        string exe = PinnedExecutable(dependencies);
        return result.Ok && File.Exists(exe) ? exe : null;
    }

    private static DependencySettings LoadDependencySettings()
    {
        try
        {
            return ServiceCollectionExtensions.LoadToolSettings().Dependencies
                ?? new DependencySettings();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(
                $"Could not read Dependencies. Using its defaults. {e.Message}"
            );
            return new DependencySettings();
        }
    }

    private static string FirstExisting(IReadOnlyList<string> paths) =>
        paths?.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));

    public static string FindToolDirectory(string start, Func<string, bool> manifestDeclaresAspire)
    {
        if (string.IsNullOrWhiteSpace(start) || manifestDeclaresAspire == null)
        {
            return null;
        }

        DirectoryInfo dir;
        try
        {
            dir = new DirectoryInfo(start);
        }
        catch (Exception)
        {
            return null;
        }

        while (dir != null)
        {
            string manifest = Path.Combine(dir.FullName, ".config", "dotnet-tools.json");
            try
            {
                if (manifestDeclaresAspire(manifest))
                {
                    return dir.FullName;
                }
            }
            catch (Exception)
            {
                // Keep walking if a manifest cannot be read.
            }

            dir = dir.Parent;
        }

        return null;
    }

    public static bool ManifestDeclaresAspire(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        string json = File.ReadAllText(path);
        return json.Contains("\"aspire\"", StringComparison.Ordinal);
    }

    public static bool IsCommandOnPath(string name, string pathEnv)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(pathEnv))
        {
            return false;
        }

        foreach (
            string part in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        )
        {
            string dir = part.Trim();
            if (dir.Length == 0)
            {
                continue;
            }

            if (
                File.Exists(Path.Combine(dir, name))
                || File.Exists(Path.Combine(dir, name + ".exe"))
                || File.Exists(Path.Combine(dir, name + ".cmd"))
            )
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsDashboardLauncher(string processName)
    {
        string name = WithoutExe(processName);
        return name.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            || name.Equals("aspire", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <c>aspire</c> on PATH is the dotnet tool shim <c>aspire.cmd</c>, so the recorded pid can be
    /// cmd.exe. It counts only while the Aspire CLI is its child, so a reused pid is never killed.
    /// Before this, <c>otel down</c> refused the stream PC's dashboard ("Pid 17228 is cmd").
    /// </summary>
    public static bool IsDashboardLauncher(string processName, IEnumerable<string> childNames)
    {
        if (IsDashboardLauncher(processName))
        {
            return true;
        }

        return WithoutExe(processName).Equals("cmd", StringComparison.OrdinalIgnoreCase)
            && childNames != null
            && childNames.Any(IsDashboardLauncher);
    }

    private static string WithoutExe(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return string.Empty;
        }

        return processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;
    }

    public static int StopRecorded(
        string pidText,
        Func<int, string> processName,
        Func<int, IEnumerable<string>> childNames,
        Action<int> kill,
        Action<string> log
    )
    {
        ArgumentNullException.ThrowIfNull(processName);
        ArgumentNullException.ThrowIfNull(childNames);
        ArgumentNullException.ThrowIfNull(kill);
        ArgumentNullException.ThrowIfNull(log);
        if (!int.TryParse(pidText?.Trim(), out int pid) || pid <= 0)
        {
            log("Aspire dashboard pid file is empty. Nothing to stop.");
            return 0;
        }

        string name;
        try
        {
            name = processName(pid);
        }
        catch (Exception e)
        {
            log($"Could not inspect Aspire dashboard pid {pid}: {e.Message}");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            log($"Aspire dashboard pid {pid} is not running.");
            return 0;
        }

        if (!IsDashboardLauncher(name, childNames(pid)))
        {
            log($"Pid {pid} is {name}, not the Aspire CLI. Leaving it running.");
            return 1;
        }

        try
        {
            kill(pid);
            log($"Stopped Aspire dashboard pid {pid}.");
            return 0;
        }
        catch (Exception e)
        {
            log($"Could not stop Aspire dashboard pid {pid}: {e.Message}");
            return 1;
        }
    }

    public static int StopRunning()
    {
        try
        {
            if (!File.Exists(PidPath))
            {
                Console.WriteLine(
                    IsPortListening(OtlpGrpcPort)
                        ? $"No pid file. {OtlpGrpcEndpoint} is listening, but this CLI did not start it."
                        : "Aspire dashboard is not running."
                );
                return 0;
            }

            string text = File.ReadAllText(PidPath);
            int code = StopRecorded(
                text,
                ProcessNameOrNull,
                ChildNames,
                KillTree,
                Console.WriteLine
            );
            if (code == 0)
            {
                TryDelete(PidPath);
            }

            return code;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not stop the Aspire dashboard. {e.Message}");
            return 1;
        }
    }

    public static int PrintStatus()
    {
        bool otlp = IsPortListening(OtlpGrpcPort);
        bool ui = IsPortListening(UiPort);
        Console.WriteLine($"Dashboard UI: {UiUrl} ({(ui ? "listening" : "not listening")})");
        Console.WriteLine(
            $"OTLP gRPC: {OtlpGrpcEndpoint} ({(otlp ? "listening" : "not listening")})"
        );
        string export = Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT");
        Console.WriteLine(
            "CLI export: "
                + (
                    string.IsNullOrWhiteSpace(export)
                        ? OtlpGrpcEndpoint + " (appsettings or code default)"
                        : export
                )
        );
        if (File.Exists(PidPath) && int.TryParse(File.ReadAllText(PidPath).Trim(), out int pid))
        {
            string name = ProcessNameOrNull(pid);
            Console.WriteLine(
                name == null
                    ? $"Recorded pid {pid} is not running."
                    : $"Recorded pid {pid} ({name})."
            );
        }
        else
        {
            Console.WriteLine("Recorded pid: none.");
        }

        DependencySettings dependencies = LoadDependencySettings();
        AspireCliInvocation invocation = Resolve(
            SearchStarts(),
            ManifestDeclaresAspire,
            IsCommandOnPath("aspire", Environment.GetEnvironmentVariable("PATH")),
            Directory.GetCurrentDirectory(),
            null,
            [PinnedExecutable(dependencies)],
            UserExecutables(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
        );
        Console.WriteLine(
            invocation == null
                ? $"Aspire CLI: not found. Run `heroesreplay deps install` (it installs {PinnedExecutable(dependencies)})."
                : $"Aspire CLI: {invocation.FileName} {invocation.Arguments.Split(' ')[0]} ({invocation.WorkingDirectory})"
        );
        return otlp ? 0 : 1;
    }

    public static string PowerShellStartCommand(
        string fileName,
        string arguments,
        string workingDirectory,
        string stdoutLog,
        string stderrLog,
        string pidFile,
        IReadOnlyDictionary<string, string> environment = null
    )
    {
        string argList = string.Join(
            ",",
            (arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(PsQuote)
        );
        // Set in this powershell only; Start-Process hands them to the dashboard and its children.
        string variables = string.Concat(
            (environment ?? new Dictionary<string, string>())
                .Where(pair => IsVariableName(pair.Key))
                .Select(pair => $"$env:{pair.Key} = {PsQuote(pair.Value)}; ")
        );
        return "$ProgressPreference = 'SilentlyContinue'; "
            + variables
            + "$p = Start-Process -FilePath "
            + PsQuote(fileName)
            + " -ArgumentList "
            + argList
            + " -WorkingDirectory "
            + PsQuote(workingDirectory)
            // Minimized, never hidden: every process on the stream PC shows in the taskbar.
            + " -WindowStyle Minimized -RedirectStandardOutput "
            + PsQuote(stdoutLog)
            + " -RedirectStandardError "
            + PsQuote(stderrLog)
            + " -PassThru; Set-Content -LiteralPath "
            + PsQuote(pidFile)
            + " -Value $p.Id -NoNewline";
    }

    /// <summary>
    /// Decides what Launch should do after the bounded powershell wait.
    /// A live OTLP port means the dashboard is up, so the launcher is left alone.
    /// The parameterless Process.WaitForExit waits for redirected-pipe EOF. A child
    /// that inherited those pipes never signals EOF, so Launch must not call it.
    /// </summary>
    public static AspireLauncherDecision AfterLauncherWait(
        bool exitedWithinBudget,
        bool portListening,
        int? pid,
        int? exitCode,
        string errorText
    )
    {
        if (portListening)
        {
            return new AspireLauncherDecision(false, pid is > 0 ? pid : 1, null);
        }

        if (!exitedWithinBudget)
        {
            return new AspireLauncherDecision(
                true,
                null,
                "powershell timed out starting the Aspire CLI"
            );
        }

        if (exitCode != 0 || pid is not > 0)
        {
            string error = string.IsNullOrWhiteSpace(errorText)
                ? "powershell exited without a dashboard pid"
                : errorText;
            return new AspireLauncherDecision(false, null, error);
        }

        return new AspireLauncherDecision(false, pid, null);
    }

    public static AspireProcessStart Launch(AspireCliInvocation invocation)
    {
        if (invocation == null || string.IsNullOrWhiteSpace(invocation.FileName))
        {
            return new AspireProcessStart(null, "missing Aspire CLI launch", null);
        }

        try
        {
            Directory.CreateDirectory(LogDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(PidPath));
            TryDelete(StdoutLogPath);
            TryDelete(StderrLogPath);
            TryDelete(PidPath);
            string script = PowerShellStartCommand(
                invocation.FileName,
                invocation.Arguments,
                invocation.WorkingDirectory,
                StdoutLogPath,
                StderrLogPath,
                PidPath,
                invocation.Environment
            );
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            using Process process = Process.Start(
                new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -NonInteractive -EncodedCommand " + encoded,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                }
            );
            if (process == null)
            {
                return new AspireProcessStart(null, "powershell did not start", StderrLogPath);
            }

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            process.OutputDataReceived += (_, e) => AppendLine(stdout, e.Data);
            process.ErrorDataReceived += (_, e) => AppendLine(stderr, e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            bool exited = process.WaitForExit(15000);
            int? exitCode = null;
            if (exited)
            {
                try
                {
                    exitCode = process.ExitCode;
                }
                catch (InvalidOperationException)
                {
                    exitCode = null;
                }
            }

            int? pid = File.Exists(PidPath)
                ? Commands.Services.ServicesCommand.ParseProcessId(File.ReadAllText(PidPath))
                : null;
            string errorText = stderr.Length > 0 ? stderr.ToString() : stdout.ToString();
            AspireLauncherDecision decision = AfterLauncherWait(
                exited,
                IsPortListening(OtlpGrpcPort),
                pid,
                exitCode,
                TrimError(errorText)
            );
            if (decision.KillLauncherOnly)
            {
                try
                {
                    process.Kill(entireProcessTree: false);
                }
                catch (Exception) { }
            }

            return new AspireProcessStart(decision.Pid, decision.Error, StderrLogPath);
        }
        catch (Exception e)
        {
            return new AspireProcessStart(null, e.Message, StderrLogPath);
        }
    }

    public static bool IsPortListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, port);
            return client.Connected;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IEnumerable<string> SearchStarts()
    {
        yield return Directory.GetCurrentDirectory();
        yield return AppContext.BaseDirectory;
        string processDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(processDir))
        {
            yield return processDir;
        }
    }

    /// <summary>
    /// The browser launch <see cref="Ensure"/> gets: none unless the caller asked for the UI, so a
    /// fresh start from the supervisor or spectate opens no tab.
    /// </summary>
    public static Action<string> BrowserOpener(bool openBrowser) =>
        openBrowser ? OpenInBrowser : null;

    private static void TryOpenDashboard(Action<string> openBrowser, Action<string> log)
    {
        if (openBrowser == null)
        {
            return;
        }

        try
        {
            log($"Opening {UiUrl}.");
            openBrowser(UiUrl);
        }
        catch (Exception e)
        {
            log($"Could not open {UiUrl}. {e.Message}");
        }
    }

    private static void OpenInBrowser(string url)
    {
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    private static void Log(string message)
    {
        if (
            message.Contains("was not started", StringComparison.Ordinal)
            || message.Contains("not listening", StringComparison.Ordinal)
            || message.Contains("exited before", StringComparison.Ordinal)
            || message.Contains("Continuing without", StringComparison.Ordinal)
            || message.Contains("Could not open", StringComparison.Ordinal)
        )
        {
            Console.Error.WriteLine(message);
            return;
        }

        Console.WriteLine(message);
    }

    private static bool ProcessAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string ProcessNameOrNull(int pid)
    {
        try
        {
            return Process.GetProcessById(pid).ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static IEnumerable<string> ChildNames(int pid) =>
        ProcessTable.Snapshot().Where(entry => entry.ParentPid == pid).Select(entry => entry.Name);

    private static void KillTree(int pid)
    {
        using Process process = Process.GetProcessById(pid);
        process.Kill(entireProcessTree: true);
        process.WaitForExit(5000);
    }

    private static void AppendLine(StringBuilder builder, string line)
    {
        if (line == null)
        {
            return;
        }

        lock (builder)
        {
            builder.AppendLine(line);
        }
    }

    private static string Tail(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            string[] lines = File.ReadAllText(path)
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
            {
                return null;
            }

            int take = Math.Min(8, lines.Length);
            string text = string.Join(" ", lines[^take..]);
            return text.Length <= 500 ? text : text[^500..];
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string TrimError(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return "Aspire CLI exited without a pid";
        }

        string trimmed = error.Trim();
        return trimmed.Length <= 500 ? trimmed : trimmed[^500..];
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception) { }
    }

    private static bool IsVariableName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string PsQuote(string value) => "'" + (value ?? "").Replace("'", "''") + "'";
}
