using System;
using Heroes.ReplayParser;

namespace HeroesReplay.Core.Analysis;

public class Focus
{
    public Type Calculator { get; set; }
    public Unit Unit { get; set; }
    public Player Target { get; set; }
    public float Points { get; set; }
    public string Description { get; set; }

    public Focus(
        Type calculator,
        Unit unit,
        Player target,
        float points,
        string description,
        int index = 0
    )
    {
        Calculator = calculator;
        Unit = unit;
        Target = target;
        Points = points;
        Description = description;
        Index = index;
    }

    public int Index { get; set; }

    /// <summary>
    /// The hero whose death this kill or death focus shows; for a kill streak, the first victim.
    /// The lead-in before the death follows this hero (#431).
    /// </summary>
    public Unit Victim { get; set; }

    /// <summary>
    /// The two heroes of the solo-lane duel this focus shows (#606), or null. It stays with the
    /// focus while the camera is kept or held on either of them.
    /// </summary>
    public (Unit Laner, Unit Enemy)? Duel { get; set; }

    /// <summary>
    /// The duelists' indexes in the replay's player list, set when the timeline is read out
    /// (<see cref="ReplayTimeline.ToDictionary"/>); null without a duel.
    /// </summary>
    public (int Laner, int Enemy)? DuelPlayers { get; set; }
}
