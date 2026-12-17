using System;
using System.Collections.Generic;

namespace HeroesReplay.Core.Analysis.Insights.Pirates;

/// <summary>
/// A Juice Pirates game: the structure-race cheese where Lt. Morales flies the team onto enemy
/// forts, keeps and the core with Medivac Dropship and Tyrael's Sanctification keeps them alive
/// while they burn the building, usually with Raynor, Gul'dan or Artanis for the damage. When a
/// team has a carrier but too few raids, or no Tyrael with Sanctification, <see cref="Carrier"/>,
/// <see cref="Dives"/> and <see cref="Raids"/> are still filled (for tuning) and
/// <see cref="Pirates"/> is false. Empty when neither team has Lt. Morales with Medivac.
/// </summary>
public sealed record PirateInsights
{
    public bool Pirates { get; set; }

    /// <summary>The pirate team, or null.</summary>
    public int? Team { get; set; }

    /// <summary>The hero who carried the team in: <c>Lt. Morales</c> (Medivac).</summary>
    public string Carrier { get; set; }

    /// <summary>Tyrael on the team took Sanctification.</summary>
    public bool Sanctification { get; set; }

    /// <summary>The pirate team's heroes.</summary>
    public IReadOnlyList<string> Heroes { get; set; } = Array.Empty<string>();

    /// <summary>How many times the team's Medivac set down anywhere (for tuning).</summary>
    public int MedivacDrops { get; set; }

    /// <summary>
    /// Separate base dives: several pirates at an enemy fort, keep or core with at most one
    /// defender there.
    /// </summary>
    public int Dives { get; set; }

    /// <summary>
    /// The dives that were raids: the Medivac set them down there, Morales and Tyrael were in it,
    /// and the pirates destroyed buildings.
    /// </summary>
    public int Raids { get; set; }

    /// <summary>Every dive, raid or not, in time order (for tuning and the insights report).</summary>
    public IReadOnlyList<PirateDive> DiveLog { get; set; } = Array.Empty<PirateDive>();

    /// <summary>The pirate team's share of both teams' structure damage (0 to 1).</summary>
    public double StructureDamageShare { get; set; }

    /// <summary>The other team's core fell.</summary>
    public bool Sunk { get; set; }
}

/// <summary>
/// One dive into the enemy base, from its first to its last diving sample: the most pirates there
/// at once, whether the carrier was there, and the towers, forts and keeps it destroyed.
/// </summary>
public sealed record PirateDive(
    TimeSpan Start,
    TimeSpan End,
    int Divers,
    bool Carrier,
    int Structures,
    bool Raid
)
{
    /// <summary>The team's Medivac set down at the building during the dive.</summary>
    public bool Medivac { get; init; }

    /// <summary>Tyrael with Sanctification was at the building during the dive.</summary>
    public bool Tyrael { get; init; }
}
