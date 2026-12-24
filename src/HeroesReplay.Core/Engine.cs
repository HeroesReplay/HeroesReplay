using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Heroes.ReplayParser;
using HeroesReplay.Core.Connectivity;
using HeroesReplay.Core.GameClient;
using HeroesReplay.Core.HeroesData;
using HeroesReplay.Core.Replays;
using HeroesReplay.Core.Requests;
using HeroesReplay.Core.Schedule;
using HeroesReplay.Core.SelfUpdate;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.ServiceHost.Refresh;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.Spectating.Session;
using HeroesReplay.Core.Status;
using HeroesReplay.Core.Telemetry;
using Microsoft.Extensions.Logging;

namespace HeroesReplay.Core;

public class Engine : IEngine
{
    private readonly ILogger<Engine> logger;
    private readonly IGameManager gameManager;
    private readonly IGameData gameData;
    private readonly IReplayProvider replayProvider;
    private readonly CancellationTokenProvider consoleTokenProvider;
    private readonly SpectatorStatusStore statusStore;
    private readonly IConnectivityWatchdog connectivityWatchdog;
    private readonly IReplayResume replayResume;
    private readonly IReplayLoader replayLoader;
    private readonly IReleaseUpdateGate releaseUpdate;
    private readonly Action<bool, string> recordSession;
    private readonly SpectateMemoryLog memoryLog;
    private readonly StreamHold streamHold;
    private readonly RuntimeRestart runtimeRestart;
    private readonly StackRefreshGate stackRefresh;
    private readonly ScheduleHold scheduleHold;
    private readonly Dictionary<int, int> frontAttempts = new();
    private LoadedReplay preparedNext;

    public Engine(
        ILogger<Engine> logger,
        IGameManager gameManager,
        IGameData gameData,
        IReplayProvider replayProvider,
        CancellationTokenProvider consoleTokenProvider,
        SpectatorStatusStore statusStore,
        IConnectivityWatchdog connectivityWatchdog,
        IReplayResume replayResume,
        IReplayLoader replayLoader,
        IReleaseUpdateGate releaseUpdate,
        SpectateMemoryLog memoryLog = null,
        StreamHold streamHold = null,
        RuntimeRestart runtimeRestart = null,
        StackRefreshGate stackRefresh = null,
        ScheduleHold scheduleHold = null
    )
        : this(
            logger,
            gameManager,
            gameData,
            replayProvider,
            consoleTokenProvider,
            statusStore,
            connectivityWatchdog,
            replayResume,
            replayLoader,
            releaseUpdate,
            heartbeat: null,
            memoryLog,
            streamHold,
            runtimeRestart,
            stackRefresh,
            scheduleHold
        ) { }

    /// <summary>
    /// <paramref name="heartbeat"/> receives each session's match progress. Null sends it to the
    /// role's installed heartbeat (<see cref="ServiceHeartbeat.RecordSession"/>).
    /// <paramref name="memoryLog"/> logs spectate's own memory at each session end (#399).
    /// <paramref name="streamHold"/> holds the next replay while the desired stream is down
    /// (#396). Null never holds. <paramref name="runtimeRestart"/> stops spectate between replays
    /// once the .NET runtime it loaded was serviced and a supervisor will start it again (#450).
    /// Null never does. <paramref name="stackRefresh"/> hands the machine to `services refresh`
    /// between replays once the scheduled stack refresh is due. Null never does.
    /// </summary>
    internal Engine(
        ILogger<Engine> logger,
        IGameManager gameManager,
        IGameData gameData,
        IReplayProvider replayProvider,
        CancellationTokenProvider consoleTokenProvider,
        SpectatorStatusStore statusStore,
        IConnectivityWatchdog connectivityWatchdog,
        IReplayResume replayResume,
        IReplayLoader replayLoader,
        IReleaseUpdateGate releaseUpdate,
        ServiceHeartbeat heartbeat,
        SpectateMemoryLog memoryLog = null,
        StreamHold streamHold = null,
        RuntimeRestart runtimeRestart = null,
        StackRefreshGate stackRefresh = null,
        ScheduleHold scheduleHold = null
    )
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.gameManager = gameManager ?? throw new ArgumentNullException(nameof(gameManager));
        this.gameData = gameData ?? throw new ArgumentNullException(nameof(gameData));
        this.replayProvider = replayProvider
            ?? throw new ArgumentNullException(nameof(replayProvider));
        this.consoleTokenProvider = consoleTokenProvider
            ?? throw new ArgumentNullException(nameof(consoleTokenProvider));
        this.statusStore = statusStore ?? throw new ArgumentNullException(nameof(statusStore));
        this.connectivityWatchdog = connectivityWatchdog
            ?? throw new ArgumentNullException(nameof(connectivityWatchdog));
        this.replayResume = replayResume ?? throw new ArgumentNullException(nameof(replayResume));
        this.replayLoader = replayLoader ?? throw new ArgumentNullException(nameof(replayLoader));
        this.releaseUpdate = releaseUpdate
            ?? throw new ArgumentNullException(nameof(releaseUpdate));
        recordSession = heartbeat == null ? ServiceHeartbeat.RecordSession : heartbeat.Session;
        this.memoryLog = memoryLog;
        this.streamHold = streamHold;
        this.runtimeRestart = runtimeRestart;
        this.stackRefresh = stackRefresh;
        this.scheduleHold = scheduleHold;
    }

    public async Task<bool> RunAsync()
    {
        try
        {
            await Initialize().ConfigureAwait(false);
            using var spectatorDone = CancellationTokenSource.CreateLinkedTokenSource(
                consoleTokenProvider.Token
            );
            Task spectator = SpectatorAsync();
            Task connectivity = ConnectivityAsync(spectatorDone.Token);
            Task finished = await Task.WhenAny(spectator, connectivity).ConfigureAwait(false);
            if (ReferenceEquals(finished, spectator))
            {
                // Play-once spectate has left the replay loop. The watchdog
                // waits on the console token, which is only cancelled by
                // services stop, so cancel it here or spectate file never exits.
                spectatorDone.Cancel();
            }

            await Task.WhenAll(spectator, connectivity).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch (Exception e)
        {
            logger.LogError(e, "An unexpected error in the replay engine.");
            return false;
        }
    }

    private async Task Initialize()
    {
        using Activity activity = HeroesReplayTelemetry.StartSpan("heroesreplay.initialize");
        await gameData.LoadDataAsync();
    }

    private Task ConnectivityAsync(CancellationToken cancellationToken)
    {
        return connectivityWatchdog.RunAsync(cancellationToken);
    }

    private async Task SpectatorAsync()
    {
        while (!consoleTokenProvider.Token.IsCancellationRequested)
        {
            try
            {
                bool next = await SpectateOneAsync().ConfigureAwait(false);
                if (!next)
                {
                    break;
                }
            }
            catch (OperationCanceledException)
                when (consoleTokenProvider.Token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Spectate hit an error and is still running.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), consoleTokenProvider.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public static bool MayStartReplay(bool internetUp, TimeSpan downFor, TimeSpan stableFor)
    {
        return OutageMode.MaySpectate(OutageMode.Decide(internetUp, downFor, stableFor));
    }

    private async Task<bool> SpectateOneAsync()
    {
        using Activity replayActivity = HeroesReplayTelemetry.StartSpan("heroesreplay.replay");
        // Between replays, whatever the last one did (played, deferred, failed, an empty queue,
        // an outage pause): a serviced runtime restarts spectate before the next one (#450).
        if (runtimeRestart?.Due() == true && HandOffRuntime())
        {
            ReturnPreparedNext();
            logger.LogInformation(
                "Stopping before the next replay so the supervisor starts spectate again on the current .NET runtime."
            );
            return false;
        }

        // The same between replays: an idle stack (empty queue, outage, a hold) is refreshed too.
        if (stackRefresh?.Due() == true && HandOffRefresh())
        {
            ReturnPreparedNext();
            logger.LogInformation(
                "Stopping before the next replay for the scheduled stack refresh."
            );
            return false;
        }

        if (
            !MayStartReplay(
                connectivityWatchdog.IsOnline,
                connectivityWatchdog.DownFor,
                TimeSpan.Zero
            )
        )
        {
            logger.LogInformation(
                "Spectate stays paused while the outage is extended. The next replay is not loaded."
            );
            await Task.Delay(OutageMode.PauseDelay, consoleTokenProvider.Token)
                .ConfigureAwait(false);
            return true;
        }

        if (scheduleHold?.SleepDue() == true && scheduleHold.HandOffSleep())
        {
            ReturnPreparedNext();
            logger.LogInformation(
                "Stopping before the next replay so the machine can sleep until the next stream window."
            );
            return false;
        }

        if (scheduleHold?.Holds() == true)
        {
            ScheduleReading reading = scheduleHold.Read();
            logger.LogInformation(
                "Spectate holds: the broadcast schedule is {Phase}. {Detail}",
                reading.Phase,
                reading.Detail
            );
            await Task.Delay(ScheduleHold.PollInterval, consoleTokenProvider.Token)
                .ConfigureAwait(false);
            return true;
        }

        // #396: the stream is the product. While it is desired and not live, no replay loads.
        StreamHoldCheck hold = streamHold?.Check();
        if (hold?.Holds == true)
        {
            StreamHoldEnd end = await streamHold
                .HoldAsync(hold, StageReleaseAsync, consoleTokenProvider.Token)
                .ConfigureAwait(false);
            if (end == StreamHoldEnd.ReleaseStaged && HandOffRestart() is string reason)
            {
                ReturnPreparedNext();
                logger.LogInformation("Stopping during the stream hold so {Reason}.", reason);
                return false;
            }

            return true;
        }

        LoadedReplay loadedReplay = await TakeResumedReplayAsync().ConfigureAwait(false);
        if (loadedReplay != null)
        {
            ReturnPreparedNext();
        }
        else if (preparedNext != null)
        {
            loadedReplay = preparedNext;
            preparedNext = null;
            logger.LogInformation(
                "Playing replay {ReplayId} loaded during the previous report.",
                loadedReplay.ReplayId
            );
        }
        else
        {
            loadedReplay = await replayProvider.TryLoadNextReplayAsync().ConfigureAwait(false);
        }

        if (loadedReplay != null)
        {
            HeroesReplayTelemetry.TagReplay(
                replayActivity,
                loadedReplay.FileInfo?.FullName,
                loadedReplay.Replay?.Map,
                loadedReplay.ReplayId,
                loadedReplay.Replay?.ReplayVersion
            );
            Task<LoadedReplay> nextLoad = null;
            Task<bool> releaseCheck = null;
            bool marked = false;
            ReplaySessionKind session;
            try
            {
                session = await gameManager
                    .LaunchAndSpectate(
                        loadedReplay,
                        outcome => marked = MarkSpectatedWhenFinal(loadedReplay, outcome),
                        () =>
                        {
                            // The match is over. A new release is checked before the next
                            // replay is picked, so an update never interrupts a launched game.
                            releaseCheck = StageReleaseAsync();
                            nextLoad = HoldsNextReplay()
                                ? Task.FromResult<LoadedReplay>(null)
                                : LoadNextUnlessReleaseAsync(releaseCheck, loadedReplay);
                            return nextLoad;
                        }
                    )
                    .ConfigureAwait(false);
            }
            catch (Exception) when (!consoleTokenProvider.Token.IsCancellationRequested)
            {
                recordSession(false, ReplaySession.ErrorOutcome);
                memoryLog?.SessionEnded(loadedReplay.ReplayId, ReplaySession.ErrorOutcome);
                throw;
            }

            // Only a session that showed a match is spectate work. A defer, a hold, or a load
            // timeout leaves the last work where it was and counts toward degraded.
            recordSession(
                ReplaySession.MadeMatchProgress(session, gameManager.LastMatchClockSeen),
                gameManager.LastOutcome.ToString()
            );
            memoryLog?.SessionEnded(loadedReplay.ReplayId, gameManager.LastOutcome.ToString());
            if (ReplaySession.StaysQueued(session))
            {
                int attempt = NextFrontAttempt(loadedReplay);
                if (gameManager.LastOutcome == MatchOutcome.VersionMismatch)
                {
                    LauncherRecoveryAction recovery = LauncherRecoveryPlan.Decide(
                        ClientHoldReason.VersionMismatch,
                        attempt - 1
                    );
                    if (recovery == LauncherRecoveryAction.RestartLauncher)
                    {
                        replayProvider.Requeue(loadedReplay);
                        logger.LogWarning(
                            "Replay {ReplayId} is on the version mismatch dialog. Launcher plan {Action}. The replay stays leased. Battle.net was not clicked. Update was not clicked.",
                            loadedReplay.ReplayId,
                            recovery
                        );
                        await Task.Delay(ClientHold.RetryAfter, consoleTokenProvider.Token)
                            .ConfigureAwait(false);
                        return true;
                    }

                    if (loadedReplay.ReplayId is int mismatchId)
                    {
                        frontAttempts.Remove(mismatchId);
                    }

                    replayProvider.Defer(loadedReplay);
                    logger.LogWarning(
                        "Replay {ReplayId} is on the version mismatch dialog. Launcher plan {Action}. The replay stays leased and leaves the front. Battle.net was not clicked. Update was not clicked.",
                        loadedReplay.ReplayId,
                        recovery
                    );
                    return true;
                }

                // A match that stalled (a desync) stalls at the same moment on every try, so a
                // retry only freezes the stream again. It leaves the queue for good.
                if (gameManager.LastOutcome == MatchOutcome.MatchStalled)
                {
                    if (loadedReplay.ReplayId is int stalledId)
                    {
                        frontAttempts.Remove(stalledId);
                    }

                    gameManager.ReleaseClientAfterDefer();
                    replayProvider.Quarantine(loadedReplay);
                    return true;
                }

                ReplayRetryAction action = ReplayRetryPlan.Decide(gameManager.LastOutcome, attempt);
                if (action == ReplayRetryAction.Defer)
                {
                    if (loadedReplay.ReplayId is int deferredId)
                    {
                        frontAttempts.Remove(deferredId);
                    }

                    if (ReplayRetryPlan.ClosesClientAfterDefer(gameManager.LastOutcome))
                    {
                        gameManager.ReleaseClientAfterDefer();
                    }
                    else
                    {
                        logger.LogInformation(
                            "Replay {ReplayId} left the front. The Heroes client stays open.",
                            loadedReplay.ReplayId
                        );
                    }
                    replayProvider.Defer(loadedReplay);
                    logger.LogWarning(
                        "Replay {ReplayId} was not a match ({Session}) after {Attempt} attempts. It leaves the front of the queue. Spectate stays up.",
                        loadedReplay.ReplayId,
                        session,
                        attempt
                    );
                    return true;
                }

                replayProvider.Requeue(loadedReplay);
                logger.LogWarning(
                    "Replay {ReplayId} was not a match ({Session}). Spectate stays up and keeps this replay.",
                    loadedReplay.ReplayId,
                    session
                );
                if (session == ReplaySessionKind.Held)
                {
                    await Task.Delay(ClientHold.RetryAfter, consoleTokenProvider.Token)
                        .ConfigureAwait(false);
                }

                return true;
            }

            if (session == ReplaySessionKind.AwardFinished)
            {
                replayProvider.Requeue(loadedReplay);
                logger.LogInformation(
                    "Replay {ReplayId} was still on the award screen, so it stays queued. The next replay continues.",
                    loadedReplay.ReplayId
                );
            }
            else
            {
                if (loadedReplay.ReplayId is int playedId)
                {
                    frontAttempts.Remove(playedId);
                }

                if (!marked)
                {
                    MarkSpectatedWhenFinal(loadedReplay, session);
                }
            }

            await StorePreparedNextAsync(nextLoad).ConfigureAwait(false);
            // Without a report (OBS off, or an outcome that has none) nothing was checked yet,
            // and no next replay was launched either.
            bool releaseStaged = await (releaseCheck ?? StageReleaseAsync()).ConfigureAwait(false);
            if (releaseStaged && HandOffRestart() is string reason)
            {
                // spectated-ids.txt now contains this replay. A new process only reads that
                // file, so put a preloaded replay back before this one exits.
                ReturnPreparedNext();
                logger.LogInformation("Stopping after this replay so {Reason}.", reason);
                return false;
            }

            return true;
        }

        replayActivity?.SetTag("replay.empty", true);

        if (!replayProvider.ContinuesWhenEmpty)
        {
            statusStore.MarkIdle();
            return false;
        }

        statusStore.MarkIdle();
        await Task.Delay(TimeSpan.FromSeconds(5), consoleTokenProvider.Token).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// A verified match is written to spectated-ids as soon as its outcome is known, before the
    /// report scenes and the next replay's launch. A stop or a kill during the report then
    /// cannot play it again. Held, deferred, and requeued replays are not marked.
    /// </summary>
    private bool MarkSpectatedWhenFinal(LoadedReplay loaded, ReplaySessionKind session)
    {
        if (session != ReplaySessionKind.Played)
        {
            return false;
        }

        WorkState completed = WorkState.VerifiedCompleted;
        if (!WorkEnvelope.CountsAsPlayed(completed))
        {
            return false;
        }

        try
        {
            replayProvider.MarkSpectated(loaded);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "Could not mark replay {ReplayId} spectated.", loaded?.ReplayId);
            return false;
        }

        logger.LogInformation("Replay {ReplayId} is marked spectated.", loaded?.ReplayId);
        return true;
    }

    private int NextFrontAttempt(LoadedReplay loaded)
    {
        if (loaded?.ReplayId is not int id || id <= 0)
        {
            return 1;
        }

        frontAttempts.TryGetValue(id, out int previous);
        int attempt = previous + 1;
        frontAttempts[id] = attempt;
        return attempt;
    }

    /// <summary>
    /// The report of a finished match preloads no next replay while the desired stream is not
    /// live (#396): the report plays out, and the next loop holds before it loads anything.
    /// </summary>
    private bool HoldsNextReplay()
    {
        if (scheduleHold?.Holds() == true)
        {
            logger.LogInformation(
                "The next replay is not preloaded during the report: the broadcast schedule is closed."
            );
            return true;
        }

        StreamHoldCheck hold = streamHold?.Check(matchOver: true);
        if (hold?.Holds != true)
        {
            return false;
        }

        logger.LogInformation(
            "The next replay is not preloaded during the report: the stream is desired and not live ({Reason}). Spectate holds before the next replay until the stream is live.",
            hold.Reason
        );
        return true;
    }

    /// <summary>
    /// True when this process stops after the replay: a release is staged, or the .NET runtime
    /// it loaded was serviced and a supervisor will start it again (#450; a release that could
    /// not unzip for want of zlib reports that too). False otherwise, including a stop during the
    /// check.
    /// </summary>
    private async Task<bool> StageReleaseAsync()
    {
        try
        {
            if (await releaseUpdate.TryStageAsync(consoleTokenProvider.Token).ConfigureAwait(false))
            {
                return true;
            }
        }
        catch (OperationCanceledException) when (consoleTokenProvider.Token.IsCancellationRequested)
        {
            return false;
        }

        return runtimeRestart?.Due() == true || stackRefresh?.Due() == true;
    }

    /// <summary>
    /// A staged release launches no next replay: the report finishes on the waiting scene, this
    /// install is replaced, and the new build plays the next replay.
    /// </summary>
    private async Task<LoadedReplay> LoadNextUnlessReleaseAsync(
        Task<bool> releaseCheck,
        LoadedReplay current
    )
    {
        if (await releaseCheck.ConfigureAwait(false))
        {
            return null;
        }

        Task<LoadedReplay> next = StartNextLoad(current);
        return next == null ? null : await next.ConfigureAwait(false);
    }

    /// <summary>
    /// Why spectate stops now: the staged release is handed to the installer, or else the
    /// restart off a serviced runtime (#450). Null when neither happens and spectate plays on.
    /// </summary>
    private string HandOffRestart()
    {
        // Before the stop file exists: the watchdog stops the stream as soon as it sees it.
        connectivityWatchdog.KeepStreamThroughRestart(true);
        if (releaseUpdate.HandOff())
        {
            return "the new release can replace this install";
        }

        connectivityWatchdog.KeepStreamThroughRestart(false);
        if (HandOffRuntime())
        {
            return "the supervisor starts spectate again on the current .NET runtime";
        }

        return HandOffRefresh() ? "the scheduled stack refresh can restart everything" : null;
    }

    /// <summary>
    /// The scheduled stack refresh: `services refresh` takes over, the stop file ends the
    /// supervisor and the roles, and the stream stays on the waiting scene until the refresh
    /// stops it over the websocket and closes OBS.
    /// </summary>
    private bool HandOffRefresh()
    {
        if (stackRefresh == null)
        {
            return false;
        }

        // Before the stop file exists: the refresh stops the stream itself, cleanly.
        connectivityWatchdog.KeepStreamThroughRestart(true);
        if (stackRefresh.HandOff())
        {
            return true;
        }

        connectivityWatchdog.KeepStreamThroughRestart(false);
        return false;
    }

    /// <summary>
    /// The restart off a serviced runtime (#450): no stop file and no installer. Spectate leaves
    /// its loop, the stream stays up on the waiting scene as it does for a release, and the
    /// supervisor starts spectate again once it exits.
    /// </summary>
    private bool HandOffRuntime()
    {
        if (runtimeRestart == null)
        {
            return false;
        }

        connectivityWatchdog.KeepStreamThroughRestart(true);
        if (runtimeRestart.HandOff())
        {
            return true;
        }

        connectivityWatchdog.KeepStreamThroughRestart(false);
        return false;
    }

    private Task<LoadedReplay> StartNextLoad(LoadedReplay current)
    {
        if (replayResume.HasPending())
        {
            logger.LogInformation(
                "A replay is waiting to resume. The next file stays in the queue."
            );
            return null;
        }

        if (current?.ReplayId is int replayId && replayId > 0)
        {
            replayProvider.HoldBack(replayId);
        }

        logger.LogInformation("Loading the next replay during the report scenes.");
        return replayProvider.TryLoadNextReplayAsync();
    }

    private async Task StorePreparedNextAsync(Task<LoadedReplay> nextLoad)
    {
        if (nextLoad == null)
        {
            return;
        }

        LoadedReplay prepared;
        try
        {
            prepared = await nextLoad.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not load the next replay during the report.");
            return;
        }

        if (prepared == null)
        {
            return;
        }

        if (replayResume.HasPending())
        {
            replayProvider.Requeue(prepared);
            return;
        }

        preparedNext = prepared;
    }

    private void ReturnPreparedNext()
    {
        if (preparedNext == null)
        {
            return;
        }

        replayProvider.Requeue(preparedNext);
        preparedNext = null;
    }

    private async Task<LoadedReplay> TakeResumedReplayAsync()
    {
        if (!replayResume.TryTake(out int replayId, out string replayPath))
        {
            return null;
        }

        logger.LogInformation(
            "Replaying {ReplayId} after connectivity returned ({Path}).",
            replayId,
            replayPath
        );
        Replay replay = await replayLoader.LoadAsync(replayPath).ConfigureAwait(false);
        if (replay == null)
        {
            logger.LogWarning("Could not load the replay requested after connectivity returned.");
            return null;
        }

        return new LoadedReplay
        {
            ReplayId = replayId,
            Replay = replay,
            FileInfo = new FileInfo(replayPath),
        };
    }
}
