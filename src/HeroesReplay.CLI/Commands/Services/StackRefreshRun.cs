using System;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.ServiceHost.Refresh;

namespace HeroesReplay.CLI.Commands.Services;

/// <summary>What the OBS update task did.</summary>
public sealed record ObsUpdateRun(bool Ran, bool Succeeded, string Detail)
{
    public static ObsUpdateRun Skipped(string detail) => new(false, true, detail);
}

/// <summary>How <c>services refresh</c> started the stack again.</summary>
public sealed record StackStart(bool Started, string Detail);

/// <summary>
/// <c>services refresh</c>: the scheduled stack refresh (or one by hand). It waits for the
/// spectate that handed off to exit, then runs <c>services shutdown</c> without a power action
/// (every role, the supervisor, the game, idle switchers; then OBS's stream and recording stopped
/// over the websocket and OBS closed), stops the Aspire dashboard, can update OBS through the
/// elevated task while OBS is closed, and starts the stack again the way a release does (the
/// <c>HeroesReplay-live</c> task, else <c>services start --supervise</c>). Spectate starts OBS and
/// the stream; the supervisor's watchdog starts the dashboard. The stack is always started again,
/// even when something did not stop cleanly. Tests replace each step.
/// </summary>
public sealed class StackRefreshRun
{
    public StackRefreshSettings Settings { get; init; } = new();
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    public Func<StackRefreshState> Load { get; init; }
    public Action<StackRefreshState> Save { get; init; }

    /// <summary>Waits for one pid to exit; true when it is gone.</summary>
    public Func<int, TimeSpan, bool> WaitForExit { get; init; }

    /// <summary><c>services shutdown</c> with no power action: the stack, then OBS.</summary>
    public Func<ServiceMachineShutdownResult> StopStackAndObs { get; init; }

    /// <summary><c>services stop</c> only, when <see cref="StackRefreshSettings.RestartObs"/> is off.</summary>
    public Func<ServiceStopResult> StopStack { get; init; }

    /// <summary>Stops the Aspire dashboard. 0 when it is stopped or was not running.</summary>
    public Func<int> StopDashboard { get; init; }

    /// <summary>The installed OBS's file version, or null.</summary>
    public Func<string> ObsVersion { get; init; }

    /// <summary>Runs the named OBS update task and waits for it.</summary>
    public Func<string, TimeSpan, ObsUpdateRun> UpdateObs { get; init; }
    public Action ClearStopFile { get; init; }
    public Func<StackStart> StartStack { get; init; }
    public Action<string> Write { get; init; } = Console.WriteLine;

    public StackRefreshOutcome Run(string reason, int afterPid)
    {
        reason = string.IsNullOrWhiteSpace(reason) ? "manual" : reason.Trim();
        DateTimeOffset started = Now();
        StackRefreshState state = SafeLoad();
        TrySave(
            state with
            {
                LastAttemptUtc = started,
                LastOutcome = StackRefreshOutcome.Started,
                LastReason = reason,
                LastDetail = "services refresh is running",
            }
        );
        Write($"Stack refresh ({reason}) started at {started:u}.");

        if (afterPid > 0)
        {
            bool exited = WaitForExit?.Invoke(afterPid, Settings.SpectateExitWait) ?? true;
            Write(
                exited
                    ? $"Spectate pid {afterPid} exited."
                    : $"Spectate pid {afterPid} is still running after {Settings.SpectateExitWait.TotalSeconds:0} s. services stop stops it."
            );
        }

        string obsBefore = SafeObsVersion();
        bool clean;
        bool obsClosed = false;
        if (Settings.RestartObs)
        {
            ServiceMachineShutdownResult shutdown = StopStackAndObs();
            obsClosed =
                shutdown.Obs
                    is ObsCloseOutcome.NotRunning
                        or ObsCloseOutcome.Closed
                        or ObsCloseOutcome.Killed;
            clean = shutdown.StackStopped && obsClosed;
            Write($"Stack stopped: {shutdown.StackStopped}. OBS: {shutdown.Obs}.");
        }
        else
        {
            ServiceStopResult stop = StopStack();
            clean = ServiceMachineShutdown.StackStopped(stop);
            Write(
                $"Stack stopped: {clean}. OBS was left running (StackRefresh:RestartObs is off)."
            );
        }

        if (Settings.RestartDashboard && StopDashboard != null)
        {
            int dashboard = StopDashboard();
            Write(
                dashboard == 0
                    ? "Aspire dashboard stopped. The supervisor's watchdog starts it again."
                    : "Aspire dashboard did not stop."
            );
        }

        ObsUpdateRun update = ObsUpdateRun.Skipped("not configured");
        if (!string.IsNullOrWhiteSpace(Settings.ObsUpdateTask))
        {
            update = !obsClosed
                ? ObsUpdateRun.Skipped("OBS was not closed")
                : UpdateObs?.Invoke(Settings.ObsUpdateTask.Trim(), Settings.ObsUpdateTimeout)
                    ?? ObsUpdateRun.Skipped("no updater");
            Write($"OBS update: {update.Detail}");
        }

        string obsAfter = SafeObsVersion();
        if (obsBefore != null && obsAfter != null && obsBefore != obsAfter)
        {
            Write($"OBS updated from {obsBefore} to {obsAfter}.");
        }

        ClearStopFile?.Invoke();
        StackStart start;
        try
        {
            start = StartStack();
        }
        catch (Exception e)
        {
            start = new StackStart(false, "the stack did not start: " + e.Message);
        }

        Write(start.Detail);
        StackRefreshOutcome outcome =
            !start.Started ? StackRefreshOutcome.Failed
            : clean && update.Succeeded ? StackRefreshOutcome.Refreshed
            : StackRefreshOutcome.Partial;
        string detail =
            $"stack stopped cleanly: {clean}; OBS closed: {obsClosed}; OBS update: {update.Detail}; {start.Detail}";
        TrySave(
            SafeLoad() with
            {
                LastAttemptUtc = started,
                LastRefreshUtc = start.Started ? Now() : state.LastRefreshUtc,
                LastOutcome = outcome,
                LastReason = reason,
                LastDetail = detail,
                ObsVersionBefore = obsBefore,
                ObsVersionAfter = obsAfter,
            }
        );
        Write(
            $"Stack refresh {outcome.ToString().ToLowerInvariant()} in {(Now() - started).TotalSeconds:0} s."
        );
        return outcome;
    }

    public static int ExitCode(StackRefreshOutcome outcome) =>
        outcome == StackRefreshOutcome.Refreshed ? 0 : 1;

    private StackRefreshState SafeLoad()
    {
        try
        {
            return Load?.Invoke() ?? new StackRefreshState();
        }
        catch (Exception)
        {
            return new StackRefreshState();
        }
    }

    private void TrySave(StackRefreshState value)
    {
        try
        {
            Save?.Invoke(value);
        }
        catch (Exception e)
        {
            Write($"The refresh state could not be written: {e.Message}");
        }
    }

    private string SafeObsVersion()
    {
        try
        {
            return ObsVersion?.Invoke();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
