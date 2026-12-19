using System;

namespace HeroesReplay.Core.Spectating.Session;

/// <summary>
/// A hung window is ignored while the match clock is moving forward.
/// </summary>
public static class SessionWatch
{
    /// <summary>The default for <see cref="SpectateSettings.MatchStallLimit"/>.</summary>
    public static readonly TimeSpan DefaultMatchStallLimit = TimeSpan.FromMinutes(3);

    public static bool IsHung(bool windowHung, bool clockAdvanced) => windowHung && !clockAdvanced;

    /// <summary>Hung checks, one a second, before the session ends <see cref="MatchOutcome.ClientHung"/>.</summary>
    public const int HungLimitChecks = 45;

    /// <summary>
    /// Hung checks before the waiting scene goes on air (#651), so a frozen frame is not shown for
    /// the whole hang limit and a one-second hitch does not flip the scene.
    /// </summary>
    public const int HungParkChecks = 5;

    /// <summary>
    /// The scene a hung-window check asks for: <see cref="HungScene.Waiting"/> once the window has
    /// been hung for <see cref="HungParkChecks"/> checks, and <see cref="HungScene.Game"/> when a
    /// parked window answers again after the match clock was seen. Before the clock, the first
    /// clock read selects game-scene, so a Blind Rating loading screen never goes on air (#411).
    /// </summary>
    public static HungScene SceneAfterCheck(
        bool hung,
        int hungChecks,
        bool parked,
        bool matchClockSeen
    )
    {
        if (hung)
        {
            return !parked && hungChecks >= HungParkChecks ? HungScene.Waiting : HungScene.None;
        }

        return parked && matchClockSeen ? HungScene.Game : HungScene.None;
    }

    /// <summary>
    /// A match that started and then stopped moving while the window still answers: a
    /// "Replay Desync!" menu, or a client stuck on a frame. The match clock is the only signal,
    /// so no screen is read. The end of a match is left to the end-screen logic: near the parsed
    /// core, or once the end screen started, a stopped clock is the victory screen, not a stall.
    /// </summary>
    /// <param name="clockSince">When the clock last moved forward, or first read if it never did.</param>
    public static bool IsStalled(
        bool matchStarted,
        bool endingOrEnded,
        DateTimeOffset clockSince,
        DateTimeOffset now,
        TimeSpan limit
    )
    {
        if (!matchStarted || endingOrEnded || clockSince == default)
        {
            return false;
        }

        return now - clockSince >= StallLimit(limit);
    }

    public static TimeSpan StallLimit(TimeSpan configured) =>
        configured > TimeSpan.Zero ? configured : DefaultMatchStallLimit;
}

/// <summary>What a hung-window check does to the OBS scene.</summary>
public enum HungScene
{
    None,
    Waiting,
    Game,
}
