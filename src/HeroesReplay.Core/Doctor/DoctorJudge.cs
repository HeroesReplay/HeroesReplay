using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HeroesReplay.Core.SelfUpdate;
using HeroesReplay.Core.ServiceHost;

namespace HeroesReplay.Core.Doctor;

/// <summary>
/// Turns what one <c>doctor</c> run read (<see cref="DoctorInputs"/>) into checks and a verdict
/// (#634), by the rules of the <c>prod-health-check</c> skill's Judge section, with
/// <see cref="DoctorSettings"/> as the thresholds. It reads nothing itself. A role that this
/// machine's stack does not run (not in <c>services.json</c>) has its throughput checks skipped,
/// so a dev box with only some roles is judged on those.
/// </summary>
public static class DoctorJudge
{
    public const string Spectate = "spectate";
    public const string Download = "download";
    public const string Twitch = "twitch";
    public const string YouTube = "youtube";

    public static DoctorReport Evaluate(DoctorInputs inputs, DoctorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        settings ??= new DoctorSettings();
        var context = new Context(inputs, settings);
        List<DoctorCheck> checks =
        [
            .. Machine(context),
            .. Roles(context),
            .. Supervisor(context),
            .. Obs(context),
            .. SpectateChecks(context),
            .. DownloadChecks(context),
            .. YouTubeChecks(context),
            .. TwitchChecks(context),
            .. ReleaseChecks(context),
            .. StorageChecks(context),
        ];
        return new DoctorReport
        {
            Verdict = DoctorReport.VerdictOf(checks),
            CheckedAt = inputs.Now,
            WindowHours = Math.Round(settings.Window.TotalHours, 1),
            Checks = checks,
            Logs = inputs.Logs ?? [],
            Metrics = Metrics(context),
        };
    }

    /// <summary>The envelope code: the first failing check's, else the first warning's, else healthy.</summary>
    public static string CodeOf(IReadOnlyList<DoctorCheck> checks) =>
        checks?.FirstOrDefault(check => check.Status == DoctorCheck.Fail)?.Code
        ?? checks?.FirstOrDefault(check => check.Status == DoctorCheck.Warn)?.Code
        ?? DoctorCodes.Healthy;

    /// <summary>One line for a person: the verdict and the checks behind it.</summary>
    public static string MessageOf(DoctorReport report)
    {
        List<DoctorCheck> failed = report.Checks.Where(c => c.Status == DoctorCheck.Fail).ToList();
        List<DoctorCheck> warned = report.Checks.Where(c => c.Status == DoctorCheck.Warn).ToList();
        if (failed.Count == 0 && warned.Count == 0)
        {
            return $"{report.Verdict}: {report.Checks.Count} checks ok.";
        }

        IEnumerable<string> names = failed.Concat(warned).Select(c => c.Area + "." + c.Name);
        return $"{report.Verdict}: {failed.Count} failing, {warned.Count} warning ({string.Join(", ", names)}).";
    }

    private static IEnumerable<DoctorCheck> Machine(Context c)
    {
        MachineHealthReport machine = c.Inputs.Services?.Machine;
        MachineHealthSnapshot processes = c.Inputs.Processes;
        double? commit =
            machine?.CommitLimitMegabytes > 0 ? machine.CommitPercent
            : processes?.CommitLimitBytes > 0
                ? Math.Round(100.0 * processes.CommitBytes / processes.CommitLimitBytes, 1)
            : null;
        yield return commit is double percent
            ? Check(
                "machine",
                "commit",
                DoctorCodes.MachineCommit,
                percent >= c.Settings.CommitFailPercent ? DoctorCheck.Fail
                    : percent >= c.Settings.CommitWarnPercent ? DoctorCheck.Warn
                    : DoctorCheck.Ok,
                $"Commit charge is {Format(percent)}% (amber at {Format(c.Settings.CommitWarnPercent)}%, red at {Format(c.Settings.CommitFailPercent)}%).",
                Top(processes, 5)
            )
            : Unread("machine", "commit", DoctorCodes.MachineCommit, "Commit charge was not read.");

        if (processes != null)
        {
            HashSet<string> stack = new(c.Settings.Stack, StringComparer.OrdinalIgnoreCase);
            List<MachineProcessMemory> foreign = processes
                .AllProcesses.Where(p =>
                    p != null
                    && !stack.Contains(p.Name ?? string.Empty)
                    && p.PrivateMegabytes > c.Settings.ForeignProcessMegabytes
                )
                .OrderByDescending(p => p.PrivateMegabytes)
                .ToList();
            yield return Check(
                "machine",
                "memory",
                DoctorCodes.MachineMemory,
                foreign.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
                foreign.Count > 0
                    ? $"{foreign.Count} process(es) outside HeroesReplay hold more than {c.Settings.ForeignProcessMegabytes} MB private: {string.Join("; ", foreign.Take(3).Select(MachineHealth.DescribeProcess))}."
                    : $"No process outside HeroesReplay holds more than {c.Settings.ForeignProcessMegabytes} MB private.",
                Top(processes, 5)
            );

            int heroes = processes.HeroesProcesses;
            int agents = processes.AgentProcesses;
            var problems = new List<string>();
            if (heroes > c.Settings.MaxHeroesClients)
            {
                problems.Add(
                    $"{heroes} Heroes of the Storm clients (at most {c.Settings.MaxHeroesClients})"
                );
            }

            if (agents > c.Settings.MaxBattleNetAgents)
            {
                problems.Add(
                    $"{agents} Battle.net Agent.exe (at most {c.Settings.MaxBattleNetAgents})"
                );
            }

            yield return Check(
                "machine",
                "processes",
                DoctorCodes.MachineProcesses,
                problems.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
                problems.Count > 0
                    ? string.Join("; ", problems) + "."
                    : "Process counts are normal.",
                ProcessCounts(processes)
            );
        }
        else
        {
            yield return Unread(
                "machine",
                "processes",
                DoctorCodes.MachineProcesses,
                "The process table was not read."
            );
        }

        WindowsHealthSnapshot windows = c.Inputs.Windows;
        if (windows == null)
        {
            yield return Unread(
                "machine",
                "windows",
                DoctorCodes.MachineWindows,
                "Windows was not read."
            );
            yield break;
        }

        if (windows.Unreadable.Count > 0)
        {
            yield return Check(
                "machine",
                "windows",
                DoctorCodes.MachineWindows,
                DoctorCheck.Warn,
                $"{windows.Unreadable.Count} Windows read(s) failed.",
                string.Join("; ", windows.Unreadable)
            );
        }

        if (windows.Uptime is TimeSpan uptime)
        {
            yield return Check(
                "machine",
                "uptime",
                DoctorCodes.MachineUptime,
                uptime > c.Settings.UptimeWarn ? DoctorCheck.Warn : DoctorCheck.Ok,
                $"Up {Describe(uptime)}"
                    + (
                        uptime > c.Settings.UptimeWarn
                            ? $", over {Describe(c.Settings.UptimeWarn)}."
                            : "."
                    )
            );
        }

        yield return Check(
            "machine",
            "reboot_pending",
            DoctorCodes.MachineReboot,
            windows.RebootPending.Count > 0 ? DoctorCheck.Warn : DoctorCheck.Ok,
            windows.RebootPending.Count > 0 ? "A reboot is pending." : "No reboot is pending.",
            windows.RebootPending.Count > 0 ? string.Join("; ", windows.RebootPending) : null
        );

        List<WindowsEvent> system = windows
            .Events.Where(e =>
                string.Equals(e.Log, WindowsEvents.System, StringComparison.OrdinalIgnoreCase)
            )
            .ToList();
        List<WindowsEvent> unexpected = system
            .Where(e => e.Id != WindowsEvents.PlannedShutdown)
            .ToList();
        List<WindowsEvent> planned = system
            .Where(e => e.Id == WindowsEvents.PlannedShutdown)
            .ToList();
        yield return Check(
            "machine",
            "shutdowns",
            DoctorCodes.MachineShutdowns,
            unexpected.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
            unexpected.Count > 0
                    ? $"{unexpected.Count} unexpected shutdown or bug check event(s) (6008, 41, 1001) in {Describe(c.Settings.Window)}."
                : planned.Count > 0
                    ? $"No unexpected shutdown; {planned.Count} planned restart(s) (1074)."
                : $"No shutdown or restart in {Describe(c.Settings.Window)}.",
            Events(system)
        );

        List<WindowsEvent> application = windows
            .Events.Where(e =>
                string.Equals(e.Log, WindowsEvents.Application, StringComparison.OrdinalIgnoreCase)
            )
            .ToList();
        List<WindowsEvent> ours = application
            .Where(e =>
                WindowsEvents.WatchedImages.Any(image =>
                    (e.Message ?? string.Empty).Contains(image, StringComparison.OrdinalIgnoreCase)
                )
            )
            .ToList();
        yield return Check(
            "machine",
            "crashes",
            DoctorCodes.MachineCrashes,
            ours.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
            ours.Count > 0
                ? $"{ours.Count} crash or hang event(s) for HeroesReplay, OBS or the game in {Describe(c.Settings.Window)}."
                : $"No crash of HeroesReplay, OBS or the game; {application.Count} other application error event(s).",
            Events(ours.Count > 0 ? ours : application)
        );

        List<WindowsAdapter> slow = windows
            .Adapters.Where(a =>
                string.Equals(a.Kind, "Ethernet", StringComparison.OrdinalIgnoreCase)
                && a.SpeedMbps > 0
                && a.SpeedMbps < c.Settings.LinkSpeedMbps
            )
            .ToList();
        yield return Check(
            "machine",
            "network",
            DoctorCodes.MachineNetwork,
            slow.Count > 0 ? DoctorCheck.Warn : DoctorCheck.Ok,
            slow.Count > 0
                ? $"Ethernet below {c.Settings.LinkSpeedMbps} Mbps: {string.Join(", ", slow.Select(a => $"{a.Name} {a.SpeedMbps} Mbps"))}."
                : $"{windows.Adapters.Count} adapter(s) up.",
            string.Join(
                "; ",
                windows.Adapters.Select(a =>
                    $"{a.Name} ({a.Kind}) {a.SpeedMbps} Mbps, receive discards {a.ReceiveDiscards}, errors {a.ReceiveErrors}, send discards {a.SendDiscards}, errors {a.SendErrors}"
                )
            )
        );

        foreach (
            DoctorCheck check in FromCheck(
                c,
                "connectivity",
                "machine",
                DoctorCodes.MachineConnectivity
            )
        )
        {
            yield return check;
        }

        foreach (
            DoctorCheck check in FromCheck(c, "autostart", "machine", DoctorCodes.MachineAutostart)
        )
        {
            yield return check;
        }
    }

    private static IEnumerable<DoctorCheck> Roles(Context c)
    {
        ServiceStatusReport services = c.Inputs.Services;
        if (services == null)
        {
            yield return Check(
                "roles",
                "health",
                DoctorCodes.RolesHealth,
                DoctorCheck.Fail,
                "services status could not be read."
            );
        }
        else
        {
            List<ServiceRoleHealth> expected = services.Roles.Where(r => r.Expected).ToList();
            List<ServiceRoleHealth> bad = expected
                .Where(r => r.State != ServiceRoleState.Ready)
                .ToList();
            yield return Check(
                "roles",
                "health",
                DoctorCodes.RolesHealth,
                expected.Count == 0 ? DoctorCheck.Warn
                    : bad.Count > 0 ? DoctorCheck.Fail
                    : DoctorCheck.Ok,
                expected.Count == 0
                        ? "No role is recorded in services.json: the stack is not running here."
                    : bad.Count > 0
                        ? $"{bad.Count} of {expected.Count} role(s) not ready: {string.Join(", ", bad.Select(r => $"{r.Role} {r.State.ToString().ToLowerInvariant()}" + (r.CauseCode != null ? $" [{r.CauseCode}]" : string.Empty)))}."
                    : $"{expected.Count} role(s) ready: {string.Join(", ", expected.Select(r => r.Role))}.",
                string.Join(
                    "; ",
                    services.Roles.Select(r =>
                        $"{r.Role} {r.State.ToString().ToLowerInvariant()}"
                        + (
                            r.HeartbeatAgeSeconds is long beat
                                ? $", heartbeat {beat}s"
                                : string.Empty
                        )
                        + (r.WorkAgeSeconds is long work ? $", work {work}s" : string.Empty)
                        + (r.Cause != null ? $": {r.Cause}" : string.Empty)
                    )
                )
            );

            DateTimeOffset since = c.Since;
            List<string> restarts = [];
            foreach (ServiceRoleHealth role in services.Roles)
            {
                ServiceRoleRestartStatus r = role.Restarts;
                if (r == null)
                {
                    continue;
                }

                if (r.BudgetExhausted)
                {
                    restarts.Add(
                        $"{role.Role} used its restart budget [{ServiceHealthCodes.RestartBudgetExhausted}]"
                    );
                }

                if (r.LastRestartAt >= since)
                {
                    restarts.Add(
                        $"{role.Role} restarted at {Time(r.LastRestartAt)} ({r.LastReason})"
                    );
                }

                if (r.LastAdoptedAt >= since)
                {
                    restarts.Add($"{role.Role} adopted at {Time(r.LastAdoptedAt)}");
                }
            }

            yield return Check(
                "roles",
                "restarts",
                DoctorCodes.RolesRestarts,
                restarts.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
                restarts.Count > 0
                    ? $"{restarts.Count} restart(s) or adoption(s) in {Describe(c.Settings.Window)}."
                    : $"No role restarted or was adopted in {Describe(c.Settings.Window)}.",
                restarts.Count > 0 ? string.Join("; ", restarts) : null
            );
        }

        IReadOnlyList<RoleLogSummary> logs = c.Inputs.Logs ?? [];
        List<RoleLogSummary> errors = logs.Where(l => l.Errors > 0).ToList();
        yield return Check(
            "roles",
            "errors",
            DoctorCodes.RolesErrors,
            errors.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
            errors.Count > 0
                ? $"ERR or CRT lines in {Describe(c.Settings.Window)}: {string.Join(", ", errors.Select(l => $"{l.Role} {l.Errors}"))}."
                : $"No ERR or CRT line in any role log in {Describe(c.Settings.Window)}.",
            errors.Count > 0
                ? string.Join(
                    "; ",
                    errors.SelectMany(l =>
                        l.ErrorMessages.Select(m => $"{l.Role} x{m.Count}: {m.Message}")
                    )
                )
                : null
        );

        var noisy = new List<string>();
        foreach (RoleLogSummary log in logs)
        {
            int baseline = c.Settings.BaselineFor(log.Role);
            double limit =
                baseline
                * c.Settings.WarningBaselineFactor
                * Math.Max(c.Settings.Window.TotalDays, 0.01);
            if (log.Warnings > 0 && log.Warnings > limit)
            {
                noisy.Add($"{log.Role} {log.Warnings} WRN (baseline {baseline} a day)");
            }
        }

        yield return Check(
            "roles",
            "warnings",
            DoctorCodes.RolesWarnings,
            noisy.Count > 0 ? DoctorCheck.Warn : DoctorCheck.Ok,
            noisy.Count > 0
                ? $"Warnings over {Format(c.Settings.WarningBaselineFactor)} times their baseline: {string.Join(", ", noisy)}."
                : $"WRN lines within baseline: {string.Join(", ", logs.Select(l => $"{l.Role} {l.Warnings}"))}.",
            string.Join(
                "; ",
                logs.Where(l => l.Top.Count > 0)
                    .Select(l =>
                        l.Role
                        + ": "
                        + string.Join(
                            " | ",
                            l.Top.Where(m => m.Level == "WRN")
                                .Take(3)
                                .Select(m => $"x{m.Count} {m.Message}")
                        )
                    )
            )
        );

        List<string> loops = logs.SelectMany(l =>
                l.Loops.Select(loop =>
                    $"{l.Role} id {loop.Id} x{loop.Count} from {Time(loop.First)} to {Time(loop.Last)}: {loop.Message}"
                )
            )
            .ToList();
        yield return Check(
            "roles",
            "loops",
            DoctorCodes.RolesLoops,
            loops.Count > 0 ? DoctorCheck.Warn : DoctorCheck.Ok,
            loops.Count > 0
                ? $"{loops.Count} message(s) repeat for the same id over {Describe(c.Settings.LoopMinSpan)}."
                : "No message repeats for the same id across a day.",
            loops.Count > 0 ? string.Join("; ", loops.Take(10)) : null
        );

        List<string> markers = logs.SelectMany(l =>
                l.Markers.Where(m => m.Value > 0).Select(m => $"{l.Role} {m.Key} x{m.Value}")
            )
            .ToList();
        yield return Check(
            "roles",
            "events",
            DoctorCodes.RolesEvents,
            markers.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
            markers.Count > 0
                ? $"Supervisor or watchdog events in {Describe(c.Settings.Window)}: {string.Join(", ", markers)}."
                : "No restart, adoption, untracked kill, stall or OBS watchdog event in the logs."
        );

        List<string> unreadable = logs.SelectMany(l => l.Unreadable).ToList();
        if (unreadable.Count > 0)
        {
            yield return Check(
                "roles",
                "errors",
                DoctorCodes.RolesErrors,
                DoctorCheck.Warn,
                $"{unreadable.Count} log file(s) could not be read.",
                string.Join("; ", unreadable)
            );
        }
    }

    private static IEnumerable<DoctorCheck> Supervisor(Context c)
    {
        ServiceSupervisorSummary supervisor = c.Inputs.Services?.Supervisor;
        bool stack = c.Inputs.Services?.Roles.Any(r => r.Expected) != false;
        if (supervisor == null || !supervisor.Running)
        {
            yield return Check(
                "supervisor",
                "running",
                DoctorCodes.SupervisorRunning,
                stack ? DoctorCheck.Fail : DoctorCheck.Ok,
                stack
                    ? "No supervisor runs: a failed role is not restarted."
                    : "No supervisor, and no stack to supervise.",
                supervisor?.Detail
            );
        }
        else
        {
            TimeSpan? age = supervisor.UpdatedAt is DateTimeOffset at ? c.Inputs.Now - at : null;
            bool stale = age > c.Settings.SupervisorMaxAge;
            yield return Check(
                "supervisor",
                "running",
                DoctorCodes.SupervisorRunning,
                stale ? DoctorCheck.Fail : DoctorCheck.Ok,
                $"Supervisor pid {supervisor.Pid} runs (seen via {supervisor.SeenVia})"
                    + (
                        age is TimeSpan a
                            ? $", supervisor.json written {Describe(a)} ago"
                            : string.Empty
                    )
                    + (stale ? $", over {Describe(c.Settings.SupervisorMaxAge)}." : "."),
                supervisor.Detail
            );
        }

        var obs = supervisor?.Obs;
        if (obs != null)
        {
            bool restarted = obs.LastRestartAt >= c.Since;
            yield return Check(
                "supervisor",
                "obs_watchdog",
                DoctorCodes.SupervisorObsWatchdog,
                obs.Exhausted || restarted ? DoctorCheck.Fail : DoctorCheck.Ok,
                obs.Exhausted
                        ? $"The OBS watchdog used its budget [{HeroesReplay.Core.Obs.ObsWatchdogState.ExhaustedCode}]."
                    : restarted
                        ? $"The OBS watchdog restarted OBS at {Time(obs.LastRestartAt)} ({obs.LastCause})."
                    : $"OBS watchdog {obs.State}, no restart in {Describe(c.Settings.Window)}.",
                obs.Describe(c.Inputs.Now)
            );
        }
    }

    private static IEnumerable<DoctorCheck> Obs(Context c)
    {
        bool streaming = c.Inputs.Arm?.StreamingEnabled == true;
        bool armed = c.Inputs.Arm?.Armed == true;
        yield return Check(
            "obs",
            "arm",
            DoctorCodes.ObsArm,
            streaming && !armed ? DoctorCheck.Fail : DoctorCheck.Ok,
            !streaming
                    ? $"OBS:StreamingEnabled is off here; this machine does not stream (arm: {(armed ? "armed" : "not armed")})."
                : armed ? "Streaming is on and this machine is armed."
                : "OBS:StreamingEnabled is on but this machine is not armed: no stream starts."
        );

        var inspection = c.Inputs.Obs;
        bool read = inspection?.Ok == true;
        bool desired = streaming && armed;
        if (!read)
        {
            yield return Check(
                "obs",
                "inspect",
                DoctorCodes.ObsInspect,
                desired ? DoctorCheck.Fail : DoctorCheck.Ok,
                desired
                    ? "OBS could not be read while the stream is desired."
                    : "OBS was not read (not streaming here).",
                inspection == null ? null : $"{inspection.Code}: {inspection.Error}"
            );
        }

        if (desired)
        {
            string state = c.Inputs.Status?.ObsStreamState;
            bool? active = read ? inspection.Stream?.Active : c.Inputs.Status?.ObsStreamActive;
            bool? reconnecting = read
                ? inspection.Stream?.Reconnecting
                : c.Inputs.Status?.ObsStreamReconnecting;
            bool live =
                active == true
                && reconnecting != true
                && (state == null || state == "Live" || read);
            yield return Check(
                "obs",
                "stream",
                DoctorCodes.ObsStream,
                live ? DoctorCheck.Ok : DoctorCheck.Fail,
                live ? "The stream is live."
                    : reconnecting == true ? "The stream is reconnecting: off air."
                    : $"The stream is not live (status.json: {state ?? "none"}).",
                $"active {Show(active)}, reconnecting {Show(reconnecting)}, status.json {state ?? "none"}"
                    + (
                        c.Inputs.Status?.ObsStreamStuckSince is DateTimeOffset stuck
                            ? $", stuck since {Time(stuck)}"
                            : string.Empty
                    )
            );

            if (read && inspection.Stream?.TotalFrames > 0)
            {
                double dropped =
                    100.0
                    * (inspection.Stream.DroppedFrames ?? 0)
                    / inspection.Stream.TotalFrames.Value;
                yield return Check(
                    "obs",
                    "dropped_frames",
                    DoctorCodes.ObsDroppedFrames,
                    dropped > c.Settings.DroppedFramesPercent ? DoctorCheck.Fail : DoctorCheck.Ok,
                    $"{Format(dropped, "0.###")}% of stream frames dropped (red above {Format(c.Settings.DroppedFramesPercent)}%).",
                    $"{inspection.Stream.DroppedFrames} of {inspection.Stream.TotalFrames}"
                );
            }
        }

        if (read && inspection.Selection != null)
        {
            yield return Check(
                "obs",
                "selection",
                DoctorCodes.ObsSelection,
                inspection.Selection.Ok ? DoctorCheck.Ok : DoctorCheck.Fail,
                inspection.Selection.Ok
                    ? $"OBS runs profile {inspection.Selection.ActiveProfile} and collection {inspection.Selection.ActiveCollection}."
                    : $"OBS runs profile {inspection.Selection.ActiveProfile} and collection {inspection.Selection.ActiveCollection}, not {inspection.Selection.ExpectedProfile} and {inspection.Selection.ExpectedCollection}.",
                inspection.Selection.Detail
            );
        }
    }

    private static IEnumerable<DoctorCheck> SpectateChecks(Context c)
    {
        if (!c.Expected(Spectate))
        {
            yield return Skipped("spectate", "sessions", DoctorCodes.SpectateSessions, Spectate);
            yield break;
        }

        var status = c.Inputs.Status;
        TimeSpan? age = status == null ? null : c.Inputs.Now - status.UpdatedAt;
        yield return Check(
            "spectate",
            "status_file",
            DoctorCodes.SpectateStatusFile,
            age == null || age > c.Settings.StatusMaxAge ? DoctorCheck.Fail : DoctorCheck.Ok,
            age is TimeSpan a
                ? $"status.json written {Describe(a)} ago (phase {status.Phase}, replay {status.ReplayId?.ToString(CultureInfo.InvariantCulture) ?? "none"}, timer {status.Timer ?? "none"})."
                : "status.json is missing.",
            status?.Outcome
        );

        if (status?.StreamHoldSince is DateTimeOffset hold)
        {
            TimeSpan held = c.Inputs.Now - hold;
            yield return Check(
                "spectate",
                "stream_hold",
                DoctorCodes.SpectateStreamHold,
                held > c.Settings.StreamHoldMaxAge ? DoctorCheck.Fail : DoctorCheck.Warn,
                $"Spectate has held for the stream for {Describe(held)} ({status.StreamHoldReason}).",
                null
            );
        }

        RoleLogSummary log = c.Log(Spectate);
        IReadOnlyList<LogSession> sessions = log?.Sessions ?? [];
        HashSet<string> failed = new(c.Settings.Failed, StringComparer.OrdinalIgnoreCase);
        int inRow = 0;
        for (
            int index = sessions.Count - 1;
            index >= 0 && failed.Contains(sessions[index].Outcome);
            index--
        )
        {
            inRow++;
        }

        double coverage = c.Coverage(Spectate);
        int minimum = (int)Math.Floor(c.Settings.MinSpectateSessions * coverage);
        var problems = new List<string>();
        if (sessions.Count < minimum)
        {
            problems.Add($"{sessions.Count} sessions, under {minimum}");
        }

        if (inRow > c.Settings.MaxFailedSessionsInRow)
        {
            problems.Add($"the last {inRow} sessions failed");
        }

        yield return Check(
            "spectate",
            "sessions",
            DoctorCodes.SpectateSessions,
            problems.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
            problems.Count > 0
                ? $"Spectate: {string.Join("; ", problems)} in {Describe(c.Settings.Window)}."
                : $"{sessions.Count} spectate sessions in {Describe(c.Settings.Window)}"
                    + (
                        coverage < 1 ? $" (role up {Describe(c.Settings.Window * coverage)})." : "."
                    ),
            string.Join(
                ", ",
                sessions
                    .GroupBy(s => s.Outcome)
                    .OrderByDescending(g => g.Count())
                    .Select(g => $"{g.Key} {g.Count()}")
            )
        );

        if (status?.Clips is { } clips)
        {
            yield return Check(
                "spectate",
                "clips",
                DoctorCodes.SpectateClips,
                clips.Failed > 0 ? DoctorCheck.Warn : DoctorCheck.Ok,
                $"Clips this session: {clips.Cut} cut, {clips.Failed} failed, {clips.NotOnCamera} not on camera.",
                clips.Failed > 0 ? $"{Time(clips.LastFailureAt)}: {clips.LastFailure}" : null
            );
        }

        foreach (
            DoctorCheck check in FromCheck(c, "ffmpeg", "spectate", DoctorCodes.SpectateFfmpeg)
        )
        {
            yield return check;
        }
    }

    private static IEnumerable<DoctorCheck> DownloadChecks(Context c)
    {
        if (!c.Expected(Download))
        {
            yield return Skipped("download", "newest", DoctorCodes.DownloadNewest, Download);
            yield break;
        }

        ReplayFolderActivity downloads = c.Inputs.Downloads;
        TimeSpan? age = downloads?.Newest is DateTimeOffset newest ? c.Inputs.Now - newest : null;
        yield return Check(
            "download",
            "newest",
            DoctorCodes.DownloadNewest,
            age == null || age > c.Settings.DownloadMaxAge ? DoctorCheck.Fail : DoctorCheck.Ok,
            age is TimeSpan a
                ? $"{downloads.InWindow} replays downloaded in {Describe(c.Settings.Window)}; the newest {Describe(a)} ago."
                : $"No replay in {downloads?.Directory ?? "Data\\Standard"}.",
            downloads?.Directory
        );

        // #486: replays on a patch Battle.net has not installed are skipped until it does.
        string update = c.Inputs.ClientUpdate;
        yield return Check(
            "download",
            "client_update",
            DoctorCodes.DownloadClientUpdate,
            update == null ? DoctorCheck.Ok : DoctorCheck.Warn,
            update ?? "No listed replay waits on a Heroes build newer than the installed client.",
            null
        );
    }

    private static IEnumerable<DoctorCheck> YouTubeChecks(Context c)
    {
        if (!c.Expected(YouTube))
        {
            yield return Skipped("youtube", "uploads", DoctorCodes.YouTubeUploads, YouTube);
            yield break;
        }

        RoleLogSummary log = c.Log(YouTube);
        int uploads = log?.Uploads ?? 0;
        bool covered = c.Coverage(YouTube) * c.Settings.Window >= c.Settings.UploadMaxAge;
        TimeSpan? since = log?.LastUpload is DateTimeOffset last ? c.Inputs.Now - last : null;
        bool stale = since == null ? covered : since > c.Settings.UploadMaxAge;
        yield return Check(
            "youtube",
            "uploads",
            DoctorCodes.YouTubeUploads,
            stale ? DoctorCheck.Fail : DoctorCheck.Ok,
            uploads > 0
                    ? $"{uploads} YouTube upload(s) in {Describe(c.Settings.Window)}; the last {Describe(since ?? TimeSpan.Zero)} ago."
                : covered ? $"No YouTube upload in {Describe(c.Settings.UploadMaxAge)}."
                : "No YouTube upload yet; the role has not run long enough to judge."
        );

        var quota = c.Inputs.Quota;
        bool paused = quota?.UploadsPausedUntil > c.Inputs.Now;
        yield return Check(
            "youtube",
            "paused",
            DoctorCodes.YouTubePaused,
            paused ? DoctorCheck.Fail : DoctorCheck.Ok,
            paused ? $"YouTube uploads are paused until {Time(quota.UploadsPausedUntil)}."
                : quota == null ? "No YouTube quota ledger."
                : $"Uploads not paused; {quota.UploadCalls} upload call(s) this quota day.",
            null
        );

        int? retries = c.Inputs.UploadRetries;
        yield return Check(
            "youtube",
            "retries",
            DoctorCodes.YouTubeRetries,
            retries is null or > 0 ? DoctorCheck.Warn : DoctorCheck.Ok,
            retries == null ? "youtube-upload-retries.json does not parse."
                : retries > 0 ? $"{retries} interrupted upload(s) are being retried."
                : "No interrupted upload is waiting for a retry."
        );

        IReadOnlyDictionary<string, string> publication = c.Inputs.Publication
            ?? new Dictionary<string, string>();
        int stuck = Int(publication, "stuck-private");
        yield return Check(
            "youtube",
            "publication",
            DoctorCodes.YouTubePublication,
            stuck > 0 ? DoctorCheck.Warn : DoctorCheck.Ok,
            publication.Count == 0
                ? "No publication-status.txt."
                : $"Publication: {Int(publication, "pending")} pending, {stuck} stuck private, {Int(publication, "scheduled")} scheduled.",
            publication.Count == 0
                ? null
                : string.Join(
                    ", ",
                    publication.Where(p => p.Key != "candidates").Select(p => p.Key + "=" + p.Value)
                )
        );
    }

    private static IEnumerable<DoctorCheck> TwitchChecks(Context c)
    {
        if (!c.Expected(Twitch))
        {
            yield return Skipped("twitch", "requests", DoctorCodes.TwitchRequests, Twitch);
            yield break;
        }

        int? failed = c.Inputs.RequestsFailed;
        yield return Check(
            "twitch",
            "requests",
            DoctorCodes.TwitchRequests,
            failed is null or > 0 ? DoctorCheck.Warn : DoctorCheck.Ok,
            c.Inputs.RequestsWaiting == null
                ? "requests.json could not be read."
                : $"{c.Inputs.RequestsWaiting} request(s) waiting, {failed?.ToString(CultureInfo.InvariantCulture) ?? "unknown"} failed in {Describe(c.Settings.Window)}."
        );
    }

    private static IEnumerable<DoctorCheck> ReleaseChecks(Context c)
    {
        var release = c.Inputs.Release;
        if (release == null)
        {
            yield return Unread(
                "release",
                "update",
                DoctorCodes.ReleaseUpdate,
                "update check was not run."
            );
        }
        else if (release.SourceBuild)
        {
            yield return Check(
                "release",
                "update",
                DoctorCodes.ReleaseUpdate,
                DoctorCheck.Ok,
                string.IsNullOrWhiteSpace(release.Installed)
                    ? "Source build: it does not self-update."
                    : $"Source build {release.Installed}: it does not self-update.",
                $"latest {release.Latest ?? "unread"}"
            );
        }
        else if (release.State == ReleaseCheck.Unread || release.State == ReleaseCheck.NoAsset)
        {
            yield return Check(
                "release",
                "update",
                DoctorCodes.ReleaseUpdate,
                DoctorCheck.Warn,
                $"The latest release could not be read ({release.State}).",
                release.Error
            );
        }
        else if (release.State == ReleaseCheck.Newer)
        {
            bool skipped =
                c.Inputs.SkippedReleases?.Any(t =>
                    string.Equals(t, release.Latest, StringComparison.OrdinalIgnoreCase)
                ) == true;
            TimeSpan? out_ = release.PublishedAt is DateTimeOffset at ? c.Inputs.Now - at : null;
            bool late = out_ == null || out_ > c.Settings.ReleaseGrace;
            yield return Check(
                "release",
                "update",
                DoctorCodes.ReleaseUpdate,
                skipped ? DoctorCheck.Warn
                    : late ? DoctorCheck.Fail
                    : DoctorCheck.Ok,
                skipped
                        ? $"{release.Latest} is newer than {release.Installed} but is on skipped-releases.txt (it rolled back here)."
                    : late
                        ? $"{release.Latest} was published {(out_ is TimeSpan o ? Describe(o) + " ago" : "at an unknown time")} and is not installed ({release.Installed})."
                    : $"{release.Latest} was published {Describe(out_.Value)} ago; it installs between replays.",
                $"installed {release.Installed}, latest {release.Latest}, published {Time(release.PublishedAt)}"
            );
        }
        else
        {
            yield return Check(
                "release",
                "update",
                DoctorCodes.ReleaseUpdate,
                DoctorCheck.Ok,
                $"Installed {release.Installed}; latest {release.Latest} ({release.State})."
            );
        }

        ReleaseLogActivity logs = c.Inputs.ReleaseLogs;
        if (logs != null)
        {
            yield return Check(
                "release",
                "rollback",
                DoctorCodes.ReleaseRollback,
                logs.RolledBack.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
                logs.RolledBack.Count > 0
                        ? $"A release rolled back in {Describe(c.Settings.Window)}."
                    : logs.Installed.Count > 0
                        ? $"{logs.Installed.Count} release(s) installed healthy in {Describe(c.Settings.Window)}."
                    : $"No release install in {Describe(c.Settings.Window)}.",
                string.Join("; ", logs.RolledBack.Concat(logs.Installed))
            );
        }

        foreach (
            DoctorCheck check in FromCheck(c, "runtime", "release", DoctorCodes.ReleaseRuntime)
        )
        {
            yield return check;
        }

        foreach (DoctorCheck check in FromCheck(c, "config", "release", DoctorCodes.ReleaseConfig))
        {
            yield return check;
        }
    }

    private static IEnumerable<DoctorCheck> StorageChecks(Context c)
    {
        IReadOnlyList<WindowsVolume> volumes = c.Inputs.Windows?.Volumes ?? [];
        if (volumes.Count > 0)
        {
            List<WindowsVolume> low = volumes
                .Where(v => v.FreeGigabytes < c.Settings.DiskFreeGigabytes)
                .ToList();
            yield return Check(
                "storage",
                "disk",
                DoctorCodes.StorageDisk,
                low.Count > 0 ? DoctorCheck.Fail : DoctorCheck.Ok,
                low.Count > 0
                    ? $"Under {Format(c.Settings.DiskFreeGigabytes)} GB free: {string.Join(", ", low.Select(Volume))}."
                    : $"Every fixed volume has {Format(c.Settings.DiskFreeGigabytes)} GB or more free.",
                string.Join(", ", volumes.Select(Volume))
            );
        }

        foreach (
            DoctorCheck check in FromCheck(c, "storage", "storage", DoctorCodes.StorageHousekeeping)
        )
        {
            yield return check;
        }
    }

    private static DoctorMetrics Metrics(Context c)
    {
        MachineHealthSnapshot p = c.Inputs.Processes;
        var stream = c.Inputs.Obs?.Stream;
        IReadOnlyList<LogSession> sessions = c.Log(Spectate)?.Sessions;
        HashSet<string> failed = new(c.Settings.Failed, StringComparer.OrdinalIgnoreCase);
        List<ServiceRoleHealth> expected = c.Inputs.Services?.Roles.Where(r => r.Expected).ToList();
        return new DoctorMetrics
        {
            CommitPercent =
                c.Inputs.Services?.Machine?.CommitLimitMegabytes > 0
                    ? c.Inputs.Services.Machine.CommitPercent
                : p?.CommitLimitBytes > 0
                    ? Math.Round(100.0 * p.CommitBytes / p.CommitLimitBytes, 1)
                : null,
            SpectateSessions = sessions?.Count,
            FailedSessions = sessions?.Count(s => failed.Contains(s.Outcome)),
            Downloads = c.Inputs.Downloads?.InWindow,
            Uploads = c.Log(YouTube)?.Uploads,
            DiskFreeGigabytes =
                c.Inputs.Windows?.Volumes.Count > 0
                    ? Math.Round(c.Inputs.Windows.Volumes.Min(v => v.FreeGigabytes), 1)
                    : null,
            UptimeHours = c.Inputs.Windows?.Uptime is TimeSpan up
                ? Math.Round(up.TotalHours, 1)
                : null,
            DroppedFramesPercent =
                stream?.TotalFrames > 0
                    ? Math.Round(100.0 * (stream.DroppedFrames ?? 0) / stream.TotalFrames.Value, 4)
                    : null,
            StreamState = c.Inputs.Status?.ObsStreamState,
            RolesExpected = expected?.Count,
            RolesReady = expected?.Count(r => r.State == ServiceRoleState.Ready),
        };
    }

    private static IEnumerable<DoctorCheck> FromCheck(
        Context c,
        string name,
        string area,
        string code
    )
    {
        DoctorCheckResult result = c.Inputs.ChecksRun?.FirstOrDefault(r => r.Name == name);
        if (result == null)
        {
            yield break;
        }

        yield return Check(
            area,
            code[(code.LastIndexOf('.') + 1)..],
            code,
            result.Status switch
            {
                "fail" => DoctorCheck.Fail,
                "warn" => DoctorCheck.Warn,
                _ => DoctorCheck.Ok,
            },
            $"check {name}: {result.Status} [{result.Code}]",
            result.Detail
        );
    }

    private static DoctorCheck Check(
        string area,
        string name,
        string code,
        string status,
        string summary,
        string evidence = null
    ) =>
        new(
            area,
            name,
            code,
            status,
            summary,
            string.IsNullOrWhiteSpace(evidence) ? null : evidence
        );

    private static DoctorCheck Unread(string area, string name, string code, string summary) =>
        Check(area, name, code, DoctorCheck.Warn, summary);

    private static DoctorCheck Skipped(string area, string name, string code, string role) =>
        Check(
            area,
            name,
            code,
            DoctorCheck.Ok,
            $"The {role} role does not run here (not in services.json); not judged."
        );

    private static string Top(MachineHealthSnapshot processes, int count) =>
        processes == null
            ? null
            : string.Join(
                "; ",
                MachineHealth
                    .TopConsumers(processes.AllProcesses, count)
                    .Select(MachineHealth.DescribeProcess)
            );

    private static string ProcessCounts(MachineHealthSnapshot processes)
    {
        int Count(string name) =>
            processes.AllProcesses.Count(p =>
                string.Equals(p?.Name, name, StringComparison.OrdinalIgnoreCase)
            );
        long aspire = processes
            .AllProcesses.Where(p =>
                string.Equals(p?.Name, "aspire-managed", StringComparison.OrdinalIgnoreCase)
            )
            .Sum(p => p.PrivateMegabytes);
        return $"heroesreplay {Count("heroesreplay")}, HeroesOfTheStorm_x64 {processes.HeroesProcesses}, HeroesSwitcher_x64 {Count("HeroesSwitcher_x64")}, Agent.exe {processes.AgentProcesses}, conhost {processes.ConhostProcesses}, obs64 {Count("obs64")}, aspire-managed {Count("aspire-managed")} ({aspire} MB private)";
    }

    private static string Events(IEnumerable<WindowsEvent> events) =>
        string.Join(
            "; ",
            events
                .OrderByDescending(e => e.At)
                .Take(10)
                .Select(e => $"{Time(e.At)} {e.Log} {e.Id} {e.Provider}: {e.Message}")
        );

    private static string Volume(WindowsVolume v) =>
        $"{v.Name} {Format(v.FreeGigabytes)} of {Format(v.TotalGigabytes)} GB free";

    private static int Int(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string text)
        && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : 0;

    private static string Show(bool? value) => value?.ToString().ToLowerInvariant() ?? "unknown";

    private static string Format(double value, string format = "0.#") =>
        value.ToString(format, CultureInfo.InvariantCulture);

    private static string Time(DateTimeOffset? at) =>
        at?.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)
        ?? "never";

    /// <summary>A span as a person says it: 45 s, 12 min, 3.5 h, 9 days.</summary>
    public static string Describe(TimeSpan span) =>
        span.TotalMinutes < 1 ? $"{Math.Max(0, (int)span.TotalSeconds)} s"
        : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min"
        : span.TotalDays < 2 ? $"{Format(span.TotalHours)} h"
        : $"{Format(span.TotalDays)} days";

    private sealed class Context(DoctorInputs inputs, DoctorSettings settings)
    {
        public DoctorInputs Inputs { get; } = inputs;
        public DoctorSettings Settings { get; } = settings;
        public DateTimeOffset Since => Inputs.Now - Settings.Window;

        public ServiceRoleHealth Role(string name) =>
            Inputs.Services?.Roles.FirstOrDefault(r =>
                string.Equals(r.Role, name, StringComparison.OrdinalIgnoreCase)
            );

        /// <summary>Whether this machine's stack runs the role; unknown (no services status) counts as yes.</summary>
        public bool Expected(string name) =>
            Inputs.Services == null || Role(name)?.Expected == true;

        public RoleLogSummary Log(string role) =>
            Inputs.Logs?.FirstOrDefault(l =>
                string.Equals(l.Role, role, StringComparison.OrdinalIgnoreCase)
            );

        /// <summary>How much of the window the role has run (0 to 1), from its start time.</summary>
        public double Coverage(string name)
        {
            if (
                Role(name)?.StartedAt is not DateTimeOffset started
                || Settings.Window <= TimeSpan.Zero
            )
            {
                return 1;
            }

            return Math.Clamp((Inputs.Now - started) / Settings.Window, 0, 1);
        }
    }
}
