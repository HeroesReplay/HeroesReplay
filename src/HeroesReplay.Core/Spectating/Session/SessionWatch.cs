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
