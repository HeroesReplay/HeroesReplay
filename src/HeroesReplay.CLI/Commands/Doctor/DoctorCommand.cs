using System.CommandLine;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HeroesReplay.CLI.Output;
using HeroesReplay.Core.Doctor;
using HeroesReplay.Core.Shared;

namespace HeroesReplay.CLI.Commands.Doctor;

/// <summary>
/// <c>heroesreplay doctor</c> (#634): one read-only health report of this machine and its
/// HeroesReplay stack, the daily production check as a versioned command. It reads what
/// <c>services status</c>, <c>check</c>, <c>obs status</c>, the read-only <c>obs inspect</c> and
/// <c>update check</c> read, plus the role logs, throughput, and Windows, and judges them
/// (<see cref="DoctorJudge"/>). It never repairs anything; there is no <c>--fix</c>.
/// </summary>
public sealed class DoctorCommand : Command
{
    public DoctorCommand()
        : base(
            "doctor",
            "Report whether this machine and its HeroesReplay stack are healthy, read-only: roles and the supervisor (services status), OBS and the stream (obs status, read-only obs inspect), spectate sessions, downloads and YouTube uploads over the last day, the role logs (ERR, WRN against their baseline, loops), the release (update check), storage, and Windows (shutdowns, crashes, pending reboot, uptime, disks, network, commit, processes). Verdict GREEN, AMBER or RED; thresholds in Doctor:*. Safe to run on the live stream PC while it streams."
        )
    {
        Option<string> output = CliOutput.CreateOption(
            "JSON: schemaVersion, ok (true only when GREEN), code (the first failing check's doctor.<area>.<check>, else the first warning's, else doctor.healthy), message, environment, details (verdict, checkedAt, machine, version, windowHours, elapsedSeconds, metrics, checks[] with area, name, code, status ok|warn|fail, summary, evidence, and logs[] per role)."
        );
        Options.Add(output);
        SetAction(
            async (parseResult, cancellationToken) =>
                await RunAsync(
                        DoctorSources.Default,
                        CliOutput.Format(parseResult, output),
                        CliOutput.Out(parseResult),
                        cancellationToken
                    )
                    .ConfigureAwait(false)
        );
    }

    public static async Task<int> RunAsync(
        DoctorSources sources,
        CliOutputFormat format,
        TextWriter output,
        CancellationToken cancellationToken
    )
    {
        DoctorReport report = await DoctorRun
            .RunAsync(sources, cancellationToken)
            .ConfigureAwait(false);
        CliResult<DoctorReport> result = Envelope(report);
        if (format == CliOutputFormat.Json)
        {
            output.WriteLine(CliOutput.Serialize(result));
        }
        else
        {
            WriteText(report, result, output);
        }

        return DoctorReport.ExitCodeOf(report.Verdict);
    }

    /// <summary>The shared envelope: ok only when GREEN, so exit 0 is exactly ok.</summary>
    public static CliResult<DoctorReport> Envelope(DoctorReport report) =>
        new()
        {
            Ok = report.Verdict == DoctorReport.Green,
            Code = DoctorJudge.CodeOf(report.Checks),
            Message = DoctorJudge.MessageOf(report),
            Environment = CliJson.CurrentEnvironment(),
            Details = report,
        };

    public static void WriteText(
        DoctorReport report,
        CliResult<DoctorReport> result,
        TextWriter output
    )
    {
        output.WriteLine(
            $"Doctor: {report.Verdict} on {report.Machine} ({(string.IsNullOrWhiteSpace(report.Version) ? "source build" : report.Version)}), {report.ElapsedSeconds:0.#} s [{result.Code}]"
        );
        DoctorMetrics m = report.Metrics;
        output.WriteLine(
            $"  Roles ready {Show(m.RolesReady)}/{Show(m.RolesExpected)}, stream {m.StreamState ?? "unknown"}, commit {Show(m.CommitPercent)}%, lowest disk {Show(m.DiskFreeGigabytes)} GB free, up {Show(m.UptimeHours)} h"
        );
        output.WriteLine(
            $"  Last {report.WindowHours:0.#} h: {Show(m.SpectateSessions)} spectate sessions ({Show(m.FailedSessions)} failed), {Show(m.Downloads)} downloads, {Show(m.Uploads)} YouTube uploads"
        );
        foreach (
            DoctorCheck check in report.Checks.OrderBy(check =>
                check.Status switch
                {
                    DoctorCheck.Fail => 0,
                    DoctorCheck.Warn => 1,
                    _ => 2,
                }
            )
        )
        {
            string label = check.Status switch
            {
                DoctorCheck.Fail => "FAIL",
                DoctorCheck.Warn => "WARN",
                _ => "OK",
            };
            output.WriteLine($"[{label}] {check.Area}.{check.Name}: {check.Summary}");
            if (check.Status != DoctorCheck.Ok && check.Evidence != null)
            {
                output.WriteLine("       " + check.Evidence);
            }
        }

        output.WriteLine(result.Message);
    }

    private static string Show<T>(T? value)
        where T : struct => value?.ToString() ?? "?";
}
