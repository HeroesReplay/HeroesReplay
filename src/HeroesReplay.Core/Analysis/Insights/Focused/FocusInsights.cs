using System;
using System.Collections.Generic;

namespace HeroesReplay.Core.Analysis.Insights.Focused;

/// <summary>
/// How long the spectator's camera followed each hero (#412): the focus calculators' pick for
/// every second from gates open to the core. The most followed hero was the most active one.
/// </summary>
public sealed record FocusInsights
{
    /// <summary>Most followed first.</summary>
    public IReadOnlyList<FocusShare> Players { get; set; } = Array.Empty<FocusShare>();

    public FocusShare Top { get; init; }

    /// <summary>
    /// The solo-lane duels the camera showed (#606), longest first: the seconds the focus timeline
    /// spent on each pair of duelists.
    /// </summary>
    public IReadOnlyList<FocusDuel> Duels { get; set; } = Array.Empty<FocusDuel>();

    /// <summary>
    /// The in-game clock at the core's death, in seconds (the replay's length when no core died):
    /// the match's length as the HUD shows it.
    /// </summary>
    public int MatchSeconds { get; init; }
}

/// <summary>One player's followed seconds and their share of the match.</summary>
public sealed record FocusShare(int PlayerIndex, int Team, string Hero, int Seconds, double Share);

/// <summary>
/// One solo-lane duel on camera: the two duelists, Blue's first, and the seconds the camera spent
/// on them as a duel.
/// </summary>
public sealed record FocusDuel(
    int PlayerIndex,
    string Hero,
    int OtherPlayerIndex,
    string OtherHero,
    int Seconds
);
