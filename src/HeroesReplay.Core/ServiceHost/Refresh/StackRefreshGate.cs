using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using HeroesReplay.Core.Configuration;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.Telemetry;
using Microsoft.Extensions.Logging;

namespace HeroesReplay.Core.ServiceHost.Refresh;

/// <summary>
/// Spectate's side of the scheduled stack refresh. Between replays, after the release check, the
/// engine asks <see cref="Due"/>. When the refresh is due and a supervisor runs, spectate starts
/// <c>services refresh --after-pid &lt;its pid&gt;</c> in a window of its own, writes the stop
/// file (which ends the supervisor and the other roles, as a release hand-off does) and leaves its
/// loop. <c>services refresh</c> then closes what is left (the game, OBS, the dashboard), can
/// update OBS, and starts the stack again; spectate starts OBS and the stream. A match is never
/// cut: the check only runs once a replay has finished.
/// </summary>
public sealed class StackRefreshGate
{
    private static readonly Counter<long> HandOffs =
        HeroesReplayTelemetry.Meter.CreateCounter<long>(
            "heroesreplay.stack_refresh.handoffs",
            description: "Scheduled stack refreshes spectate handed off between replays."
        );

    private readonly ILogger logger;
    private readonly StackRefreshSettings settings;
    private readonly Func<DateTimeOffset> now;
    private readonly Func<StackRefreshState> load;
    private readonly Action<StackRefreshState> save;
    private readonly Func<DateTimeOffset?> obsStarted;
    private readonly Func<bool> supervised;
    private readonly Action<string> startHelper;
    private readonly Action requestStop;
    private readonly DateTimeOffset processStarted;
    private bool reported;
    private StackRefreshDecision pending;

    public StackRefreshGate(ILogger<StackRefreshGate> logger, AppSettings settings)
        : this(
            logger,
            settings?.StackRefresh ?? new StackRefreshSettings(),
            () => DateTimeOffset.UtcNow,
            () => StackRefreshState.Load(),
            state => state.Save(),
            OldestObsStart,
            () => ServiceSupervisorFile.IsRunning(),
            StartHelper,
            () => ServiceStopFile.Request(),
            Process.GetCurrentProcess().StartTime.ToUniversalTime()
        ) { }

    internal StackRefreshGate(
        ILogger logger,
        StackRefreshSettings settings,
        Func<DateTimeOffset> now,
        Func<StackRefreshState> load,
        Action<StackRefreshState> save,
        Func<DateTimeOffset?> obsStarted,
        Func<bool> supervised,
        Action<string> startHelper,
        Action requestStop,
        DateTimeOffset processStarted
    )
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.now = now;
        this.load = load;
        this.save = save;
        this.obsStarted = obsStarted;
        this.supervised = supervised;
        this.startHelper = startHelper;
        this.requestStop = requestStop;
        this.processStarted = processStarted;
    }

    /// <summary>
    /// True when the refresh is due and a supervisor runs (so this is the managed stack). The
    /// first call also logs how the last refresh ended when it restarted this process.
    /// </summary>
    public bool Due()
    {
        pending = null;
        if (!settings.Enabled)
        {
            return false;
        }

        StackRefreshState state;
        try
        {
            state = load() ?? new StackRefreshState();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Stack refresh: the state file could not be read.");
            return false;
        }

        ReportLastRun(state);
        DateTimeOffset at = now();
        StackRefreshDecision decision = StackRefreshSchedule.Evaluate(
            at,
            state,
            SafeObsStarted(),
            settings
        );
        if (decision.NeedsBaseline)
        {
            TrySave(state with { BaselineUtc = at });
            return false;
        }

        if (!decision.Due || !supervised())
        {
            return false;
        }

        pending = decision;
        return true;
    }

    /// <summary>
    /// Starts <c>services refresh</c> and writes the stop file. True when spectate should leave
    /// its loop; false (logged) when the helper could not start, and spectate plays on.
    /// </summary>
    public bool HandOff()
    {
        StackRefreshDecision decision = pending;
        pending = null;
        if (decision == null)
        {
            return false;
        }

        DateTimeOffset at = now();
        StackRefreshState state = SafeLoad();
        try
        {
            startHelper(StackRefreshCommand.HelperArguments(Environment.ProcessId, "scheduled"));
        }
        catch (Exception e)
        {
            logger.LogWarning(
                e,
                "Stack refresh is due ({Detail}) but `services refresh` did not start. Spectate plays on and tries again after {RetryAfter}.",
                decision.Detail,
                settings.RetryAfter
            );
            TrySave(
                state with
                {
                    LastAttemptUtc = at,
                    LastOutcome = StackRefreshOutcome.Failed,
                    LastReason = "scheduled",
                    LastDetail = "services refresh did not start: " + e.Message,
                }
            );
            return false;
        }

        TrySave(
            state with
            {
                LastAttemptUtc = at,
                LastOutcome = StackRefreshOutcome.Started,
                LastReason = "scheduled",
                LastDetail = decision.Detail,
            }
        );
        requestStop();
        HandOffs.Add(1);
        logger.LogWarning(
            "Stack refresh is due ({Detail}). Spectate stops after this replay; `services refresh` stops the stack, closes the game{Obs}, then starts everything again. The stream is down for a minute or two.",
            decision.Detail,
            settings.RestartObs
                ? ", OBS"
                    + (
                        string.IsNullOrWhiteSpace(settings.ObsUpdateTask)
                            ? string.Empty
                            : " (and updates it)"
                    )
                : string.Empty
        );
        return true;
    }

    private void ReportLastRun(StackRefreshState state)
    {
        if (reported)
        {
            return;
        }

        reported = true;
        if (
            state.LastAttemptUtc is not DateTimeOffset attempt
            || attempt < processStarted - TimeSpan.FromHours(1)
            || state.LastOutcome is not StackRefreshOutcome outcome
        )
        {
            return;
        }

        LogLevel level =
            outcome == StackRefreshOutcome.Refreshed ? LogLevel.Information : LogLevel.Warning;
        logger.Log(
            level,
            "Stack refresh {Outcome} ({Reason}, started {Attempt:u}): {Detail} OBS {Before} -> {After}.",
            outcome,
            state.LastReason,
            attempt,
            state.LastDetail,
            state.ObsVersionBefore ?? "?",
            state.ObsVersionAfter ?? "?"
        );
    }

    private StackRefreshState SafeLoad()
    {
        try
        {
            return load() ?? new StackRefreshState();
        }
        catch (Exception)
        {
            return new StackRefreshState();
        }
    }

    private DateTimeOffset? SafeObsStarted()
    {
        try
        {
            return obsStarted?.Invoke();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void TrySave(StackRefreshState state)
    {
        try
        {
            save(state);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Stack refresh: the state file could not be written.");
        }
    }

    /// <summary>The start of the oldest running obs64, or null.</summary>
    public static DateTimeOffset? OldestObsStart() =>
        ProcessTable
            .Snapshot()
            .Where(entry =>
                string.Equals(entry.Name, "obs64.exe", StringComparison.OrdinalIgnoreCase)
            )
            .Select(entry => entry.StartTime)
            .Where(start => start != null)
            .OrderBy(start => start)
            .FirstOrDefault();

    /// <summary>
    /// Starts the helper through <c>cmd /c start</c>, minimized, so its parent is a cmd that
    /// exits at once: a forced kill of spectate's process tree during <c>services stop</c> can
    /// never take the refresh with it (as <c>ObsLauncher</c> does for OBS, #409).
    /// </summary>
    private static void StartHelper(string arguments)
    {
        string exe = Environment.ProcessPath;
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = StackRefreshCommand.DetachedArguments(exe, arguments),
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        Process.Start(start)?.Dispose();
    }
}

/// <summary>The command line spectate hands the refresh to.</summary>
public static class StackRefreshCommand
{
    public static string HelperArguments(int afterPid, string reason) =>
        $"services refresh --after-pid {afterPid} --reason {reason}";

    /// <summary><c>/d /c start "stack refresh" /MIN /D "&lt;dir&gt;" "&lt;exe&gt;" &lt;arguments&gt;</c>.</summary>
    public static string DetachedArguments(string exe, string arguments) =>
        $"/d /c start \"HeroesReplay stack refresh\" /MIN /D \"{Path.GetDirectoryName(exe)}\" \"{exe}\" {arguments}";
}
