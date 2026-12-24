using System;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;

namespace HeroesReplay.Core.Schedule;

/// <summary>
/// The Windows task that wakes the machine and starts the supervised stack
/// (<c>services install-schedule</c>). Sleep and hibernate keep the logon session, so
/// <c>HeroesReplay-live</c> does not run again; this task does.
/// </summary>
public static class ScheduleWakeTask
{
    public const string DefaultName = "HeroesReplay-wake";

    public static string Arguments(string roles) =>
        "services start --supervise"
        + (string.IsNullOrWhiteSpace(roles) ? string.Empty : " --roles " + roles.Trim());

    public static string Xml(
        string userId,
        string executable,
        string environment,
        string roles,
        DateTimeOffset wakeAt
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        string directory = Path.GetDirectoryName(Path.GetFullPath(executable));
        string command;
        string arguments;
        if (string.IsNullOrWhiteSpace(environment))
        {
            command = executable;
            arguments = Arguments(roles);
        }
        else
        {
            command = "cmd.exe";
            arguments =
                "/d /c \"set HEROES_REPLAY_ENV="
                + environment.Trim()
                + "&& \""
                + executable
                + "\" "
                + Arguments(roles)
                + "\"";
        }

        string start = wakeAt
            .ToLocalTime()
            .ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        var xml = new StringBuilder();
        xml.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
        xml.AppendLine(
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
        );
        xml.AppendLine("  <RegistrationInfo>");
        xml.AppendLine(
            "    <Description>Wakes this machine and starts the HeroesReplay stack supervised (heroesreplay services install-schedule).</Description>"
        );
        xml.AppendLine("  </RegistrationInfo>");
        xml.AppendLine("  <Triggers>");
        xml.AppendLine("    <TimeTrigger>");
        xml.AppendLine("      <Enabled>true</Enabled>");
        xml.AppendLine("      <StartBoundary>" + start + "</StartBoundary>");
        xml.AppendLine("    </TimeTrigger>");
        xml.AppendLine("  </Triggers>");
        xml.AppendLine("  <Principals>");
        xml.AppendLine("    <Principal id=\"Author\">");
        xml.AppendLine("      <UserId>" + Escape(userId) + "</UserId>");
        xml.AppendLine("      <LogonType>InteractiveToken</LogonType>");
        xml.AppendLine("      <RunLevel>LeastPrivilege</RunLevel>");
        xml.AppendLine("    </Principal>");
        xml.AppendLine("  </Principals>");
        xml.AppendLine("  <Settings>");
        xml.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
        xml.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
        xml.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
        xml.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
        xml.AppendLine("    <WakeToRun>true</WakeToRun>");
        xml.AppendLine("    <StartWhenAvailable>true</StartWhenAvailable>");
        xml.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
        xml.AppendLine("    <Enabled>true</Enabled>");
        xml.AppendLine("  </Settings>");
        xml.AppendLine("  <Actions Context=\"Author\">");
        xml.AppendLine("    <Exec>");
        xml.AppendLine("      <Command>" + Escape(command) + "</Command>");
        xml.AppendLine("      <Arguments>" + Escape(arguments) + "</Arguments>");
        xml.AppendLine("      <WorkingDirectory>" + Escape(directory) + "</WorkingDirectory>");
        xml.AppendLine("    </Exec>");
        xml.AppendLine("  </Actions>");
        xml.AppendLine("</Task>");
        return xml.ToString();
    }

    private static string Escape(string value) => SecurityElement.Escape(value);
}
