using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;

namespace HeroesReplay.Core.GameClient.Firewall;

/// <summary>
/// The scheduled task <c>HeroesReplay-firewall</c> adds the inbound allow rule for every
/// installed Heroes client exe that has none. Adding a rule needs administrator rights and the
/// spectator runs unelevated, so the task runs as SYSTEM and its security descriptor lets the user
/// who installed it start it (<c>schtasks /Run</c>) without a UAC prompt. The spectator starts it
/// before a launch when a client has no rule, so a new <c>Versions\Base*</c> build never brings up
/// Windows' "allow public and private networks" prompt. Installing it needs an elevated shell
/// once: <c>heroesreplay client firewall --install-task</c>.
/// <para>
/// The action is a fixed PowerShell script (passed encoded) that only reads the game's
/// <c>Versions</c> folder, so SYSTEM never runs a file the user can change. It logs to <c>%ProgramData%\HeroesReplay\firewall-task.log</c>. A change to the script reaches a machine only when <c>--install-task</c> runs there again.
/// </para>
/// </summary>
public static class FirewallRuleTask
{
    public const string DefaultName = "HeroesReplay-firewall";

    /// <summary>The task's log, under <c>%ProgramData%\HeroesReplay</c>, readable by every user.</summary>
    public const string LogFileName = "firewall-task.log";

    /// <summary>
    /// The script the task runs. It applies the spectator's rule: any enabled inbound Allow rule
    /// for the exe counts, whatever its name; otherwise it adds <c>HeroesReplay inbound Base&lt;build&gt;</c>.
    /// It also removes extra copies of that named rule (older builds added one on every launch).
    /// </summary>
    public static string Script(string gameInstallDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameInstallDirectory);
        string versions = Path.Combine(Path.GetFullPath(gameInstallDirectory), "Versions");
        string exe = InstalledClientCatalog.ExeFileName;
        var script = new StringBuilder();
        script.AppendLine("$ErrorActionPreference = 'Stop'");
        script.AppendLine("$log = Join-Path $env:ProgramData 'HeroesReplay\\" + LogFileName + "'");
        script.AppendLine("New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null");
        script.AppendLine(
            "function Write-Log($text) { Add-Content -LiteralPath $log -Value ((Get-Date).ToString('s') + ' ' + $text) }"
        );
        script.AppendLine("try {");
        script.AppendLine("Write-Log 'Started'");
        script.AppendLine("$versions = " + PowerShellLiteral(versions));
        script.AppendLine(
            "if (-not (Test-Path -LiteralPath $versions)) { Write-Log \"No $versions\"; exit 0 }"
        );

        // One read of the rules and one of the program filters: a per-rule lookup takes seconds
        // on a store with many rules.
        script.AppendLine("$inbound = @{}");
        script.AppendLine(
            "Get-NetFirewallRule -Direction Inbound | ForEach-Object { $inbound[$_.Name] = $_ }"
        );
        script.AppendLine(
            "$filters = @(Get-NetFirewallApplicationFilter -All | Where-Object { $_.Program -like '*\\"
                + exe
                + "' -and $inbound.ContainsKey($_.InstanceID) })"
        );

        // Any enabled Allow rule counts, a duplicate copy included, so a new client gets its rule
        // first, before the slow clean-up below.
        script.AppendLine("$allowed = @{}");
        script.AppendLine("foreach ($filter in $filters) {");
        script.AppendLine("  $rule = $inbound[$filter.InstanceID]");
        script.AppendLine(
            "  if ($rule.Action -eq 'Allow' -and $rule.Enabled -eq 'True') { $allowed[[Environment]::ExpandEnvironmentVariables($filter.Program).ToLowerInvariant()] = $true }"
        );
        script.AppendLine("}");
        script.AppendLine(
            "foreach ($folder in Get-ChildItem -LiteralPath $versions -Directory -Filter 'Base*') {"
        );
        script.AppendLine("  $exe = Join-Path $folder.FullName '" + exe + "'");
        script.AppendLine("  if (-not (Test-Path -LiteralPath $exe)) { continue }");
        script.AppendLine("  if ($allowed.ContainsKey($exe.ToLowerInvariant())) { continue }");
        script.AppendLine(
            "  New-NetFirewallRule -DisplayName ('HeroesReplay inbound ' + $folder.Name) -Direction Inbound -Action Allow -Program $exe -Profile Any | Out-Null"
        );
        script.AppendLine("  Write-Log \"Allowed $exe\"");
        script.AppendLine("}");

        // Older builds added a copy of their rule on every launch. Each removal takes about a
        // second on a store with thousands of rules, so it keeps one copy at every step and a run
        // that stops part way leaves the rest for the next.
        script.AppendLine(
            "$copies = @($filters | Where-Object { $inbound[$_.InstanceID].DisplayName -like 'HeroesReplay inbound *' } | Group-Object { $inbound[$_.InstanceID].DisplayName } | Where-Object Count -gt 1 | ForEach-Object { $_.Group | Select-Object -Skip 1 })"
        );
        script.AppendLine(
            "if ($copies.Count -gt 0) { Write-Log \"Removing $($copies.Count) duplicate HeroesReplay rules\" }"
        );
        script.AppendLine("$done = 0");
        script.AppendLine("foreach ($copy in $copies) {");
        // Another process may have removed a copy since the read (`client firewall` elevated
        // replaces its own duplicates): that copy is gone either way.
        script.AppendLine(
            "  Remove-NetFirewallRule -Name $copy.InstanceID -ErrorAction SilentlyContinue"
        );
        script.AppendLine("  $done++");
        script.AppendLine(
            "  if ($done % 100 -eq 0) { Write-Log \"Removed $done of $($copies.Count)\" }"
        );
        script.AppendLine("}");
        script.AppendLine(
            "if ($copies.Count -gt 0) { Write-Log \"Removed $($copies.Count) duplicate HeroesReplay rules\" }"
        );
        script.AppendLine("Write-Log \"Checked $versions\"");
        script.AppendLine("} catch {");
        script.AppendLine("  Write-Log (\"Failed: \" + $_)");
        script.AppendLine("  exit 1");
        script.AppendLine("}");
        return script.ToString();
    }

    /// <summary>The PowerShell arguments: the script as <c>-EncodedCommand</c> (UTF-16LE, base64).</summary>
    public static string Arguments(string gameInstallDirectory) =>
        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand "
        + Convert.ToBase64String(Encoding.Unicode.GetBytes(Script(gameInstallDirectory)));

    /// <summary>
    /// Administrators and SYSTEM keep full control; <paramref name="userSid"/> may read and run
    /// the task, which is what lets the unelevated spectator start it.
    /// </summary>
    public static string SecurityDescriptor(string userSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);
        return "D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;" + userSid.Trim() + ")";
    }

    /// <summary>The task definition for <c>schtasks /Create /XML</c> (saved as UTF-16).</summary>
    public static string Xml(string userSid, string gameInstallDirectory)
    {
        var xml = new StringBuilder();
        xml.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
        xml.AppendLine(
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
        );
        xml.AppendLine("  <RegistrationInfo>");
        xml.AppendLine(
            "    <Description>Adds the inbound Windows Firewall rule for each installed Heroes of the Storm client that has none, so Windows never asks to allow a new client build (heroesreplay client firewall --install-task). The spectator starts it before a launch.</Description>"
        );
        xml.AppendLine(
            "    <SecurityDescriptor>"
                + Escape(SecurityDescriptor(userSid))
                + "</SecurityDescriptor>"
        );
        xml.AppendLine("  </RegistrationInfo>");
        xml.AppendLine("  <Triggers>");
        xml.AppendLine("    <BootTrigger>");
        xml.AppendLine("      <Enabled>true</Enabled>");
        xml.AppendLine("      <Delay>PT1M</Delay>");
        xml.AppendLine("    </BootTrigger>");
        xml.AppendLine("    <LogonTrigger>");
        xml.AppendLine("      <Enabled>true</Enabled>");
        xml.AppendLine("    </LogonTrigger>");
        xml.AppendLine("  </Triggers>");
        xml.AppendLine("  <Principals>");
        xml.AppendLine("    <Principal id=\"Author\">");
        xml.AppendLine("      <UserId>S-1-5-18</UserId>");
        xml.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
        xml.AppendLine("    </Principal>");
        xml.AppendLine("  </Principals>");
        xml.AppendLine("  <Settings>");
        xml.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
        xml.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
        xml.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
        xml.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
        xml.AppendLine("    <StartWhenAvailable>true</StartWhenAvailable>");
        xml.AppendLine("    <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>");
        xml.AppendLine("    <Enabled>true</Enabled>");
        xml.AppendLine("  </Settings>");
        xml.AppendLine("  <Actions Context=\"Author\">");
        xml.AppendLine("    <Exec>");
        xml.AppendLine(
            "      <Command>%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe</Command>"
        );
        xml.AppendLine(
            "      <Arguments>" + Escape(Arguments(gameInstallDirectory)) + "</Arguments>"
        );
        xml.AppendLine("    </Exec>");
        xml.AppendLine("  </Actions>");
        xml.AppendLine("</Task>");
        return xml.ToString();
    }

    /// <summary>
    /// Starts the task (<c>schtasks /Run</c>); needs no elevation. False when the task is not
    /// installed or could not be started.
    /// </summary>
    public static bool TryRun(string name = DefaultName)
    {
        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "schtasks.exe")
            )
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            process.StartInfo.ArgumentList.Add("/Run");
            process.StartInfo.ArgumentList.Add("/TN");
            process.StartInfo.ArgumentList.Add(name);
            if (!process.Start())
            {
                return false;
            }

            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }

            return process.ExitCode == 0;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static string PowerShellLiteral(string value) =>
        "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string Escape(string value) => SecurityElement.Escape(value);
}
