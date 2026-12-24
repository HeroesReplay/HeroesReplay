using System;
using System.Threading;
using System.Threading.Tasks;

namespace HeroesReplay.Core.Obs;

public interface IObsController
{
    void BeginSession();
    void EndSession();
    void ConfigureFromContext();

    /// <summary>
    /// Hides the rank badge, tier division, and MMR on the game scene. The next replay's loading
    /// screen goes on air before its own rank is set, and a Blind Rating replay sets none (#411).
    /// </summary>
    void HideRank() { }
    Task CycleReportAsync(CancellationToken cancellationToken = default);
    void SwapToGameScene();
    void UpdateReplayInfoVisibility(TimeSpan matchTime);
    void SwapToWaitingScene();
    ObsRecordingResult StartRecording();
    ObsRecordingResult StopRecording();
    ObsStreamResult StartStreaming();
    ObsStreamResult StopStreaming();

    /// <summary>
    /// The stream's health from GetStreamStatus (#395). Only <see cref="ObsStreamState.Live"/>
    /// is on air; an output that is active but reconnecting or frozen is not.
    /// </summary>
    ObsStreamHealth ReadStreamHealth();

    /// <summary>
    /// Like <see cref="ReadStreamHealth"/>, for a decision between replays (#396): when the
    /// replay's session already ended and OBS runs, the websocket identifies first, so a live
    /// stream is not read as <see cref="ObsStreamState.Unknown"/>. OBS is never launched, and
    /// nothing is started or stopped.
    /// </summary>
    ObsStreamHealth CheckStreamHealth() => ReadStreamHealth();

    /// <summary>
    /// Puts the spectator's scene back on the program output when OBS shows another one (#407):
    /// a failed put-back, an OBS that restarted on the scene it saved, or a change in the OBS UI.
    /// The watchdog calls it on every tick while streaming is desired. One INF per correction;
    /// nothing while the spectator is switching scenes or OBS is not identified.
    /// </summary>
    void ReconcileScene() { }

    /// <summary>
    /// For a stream that reads live: restarts it before Twitch's 48-hour cap, or when Twitch
    /// shows the channel offline while OBS says live (#654). The watchdog calls it on each tick
    /// the stream reads live. True when it restarted the stream.
    /// </summary>
    bool ReconcileLiveStream() => false;
    ObsRuntimeSnapshot ReadObsState();
}
