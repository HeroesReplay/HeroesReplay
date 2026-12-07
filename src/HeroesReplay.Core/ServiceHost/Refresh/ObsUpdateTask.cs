using System;
using System.Collections.Generic;
using System.Security;
using System.Text;

namespace HeroesReplay.Core.ServiceHost.Refresh;

/// <summary>
/// The elevated scheduled task that updates OBS Studio with winget while OBS is closed
/// (<c>services install-obs-update-task</c>). OBS installs under Program Files, so its update
/// needs administrator rights, and the stack runs unelevated (the <c>HeroesReplay-live</c> task).
/// Registered once from an elevated shell with the highest run level, it has no trigger: the
/// refresh starts it with <c>schtasks /Run</c>, which needs no elevation from the task's own user,
/// so no UAC prompt waits for anyone.
/// </summary>
public static class ObsUpdateTask
{
    public const string WingetPackage = "OBSProject.OBSStudio";

    /// <summary>The winget arguments: one package, silent, no prompt.</summary>
    public static string WingetArguments =>
        $"upgrade --id {WingetPackage} --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";

    /// <summary>
    /// winget exits 0 after an update, and with this code when the package has no newer version
    /// (APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE, 0x8A15002B).
    /// </summary>
    public const int NoUpdateExitCode = unchecked((int)0x8A15002B);

    public static bool Succeeded(int lastResult) =>
        lastResult == 0 || lastResult == NoUpdateExitCode;

    public static string Describe(int lastResult) =>
        lastResult == 0 ? "winget exited 0 (updated, or nothing to do)"
        : lastResult == NoUpdateExitCode ? "no newer OBS"
        : $"winget exited 0x{lastResult:X8}";

    /// <summary>The task definition for <c>schtasks /Create /XML</c> (saved as UTF-16).</summary>
    public static string Xml(string userId, string winget, TimeSpan timeLimit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(winget);
        int minutes = Math.Max(5, (int)Math.Ceiling(timeLimit.TotalMinutes));
        var xml = new StringBuilder();
        xml.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
        xml.AppendLine(
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
        );
        xml.AppendLine("  <RegistrationInfo>");
        xml.AppendLine(
            "    <Description>Updates OBS Studio with winget while OBS is closed. Started by the HeroesReplay stack refresh (heroesreplay services install-obs-update-task).</Description>"
        );
        xml.AppendLine("  </RegistrationInfo>");
        xml.AppendLine("  <Triggers />");
        xml.AppendLine("  <Principals>");
        xml.AppendLine("    <Principal id=\"Author\">");
        xml.AppendLine("      <UserId>" + Escape(userId) + "</UserId>");
        xml.AppendLine("      <LogonType>InteractiveToken</LogonType>");
        xml.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
        xml.AppendLine("    </Principal>");
        xml.AppendLine("  </Principals>");
        xml.AppendLine("  <Settings>");
        xml.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
        xml.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
        xml.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
        xml.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
        xml.AppendLine("    <ExecutionTimeLimit>PT" + minutes + "M</ExecutionTimeLimit>");
        xml.AppendLine("    <Enabled>true</Enabled>");
        xml.AppendLine("  </Settings>");
        xml.AppendLine("  <Actions Context=\"Author\">");
        xml.AppendLine("    <Exec>");
        xml.AppendLine("      <Command>" + Escape(winget) + "</Command>");
        xml.AppendLine("      <Arguments>" + Escape(WingetArguments) + "</Arguments>");
        xml.AppendLine("    </Exec>");
        xml.AppendLine("  </Actions>");
        xml.AppendLine("</Task>");
        return xml.ToString();
    }

    /// <summary>
    /// The task's <c>Status</c> and <c>Last Result</c> from <c>schtasks /Query /TN x /FO CSV /V</c>
    /// (a header line, then one row). Null when the output has neither.
    /// </summary>
    public static (string Status, int? LastResult)? ParseQuery(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return null;
        }

        string[] lines = csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2)
        {
            return null;
        }

        IReadOnlyList<string> header = SplitCsv(lines[0]);
        IReadOnlyList<string> row = SplitCsv(lines[1]);
        int status = IndexOf(header, "Status");
        int result = IndexOf(header, "Last Result");
        if (status < 0 || status >= row.Count)
        {
            return null;
        }

        int? last = null;
        if (result >= 0 && result < row.Count && long.TryParse(row[result], out long parsed))
        {
            last = unchecked((int)parsed);
        }

        return (row[status], last);
    }

    private static int IndexOf(IReadOnlyList<string> header, string name)
    {
        for (int i = 0; i < header.Count; i++)
        {
            if (string.Equals(header[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static IReadOnlyList<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (c == ',' && !quoted)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }

    private static string Escape(string value) => SecurityElement.Escape(value);
}
