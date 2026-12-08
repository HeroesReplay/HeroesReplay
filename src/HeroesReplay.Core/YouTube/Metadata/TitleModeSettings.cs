namespace HeroesReplay.Core.YouTube.Metadata;

/// <summary>
/// A match spectate title (<c>YouTube:Titles:MatchSpectate</c>, #601): which heroes it names from
/// the seconds the camera followed each one (<see cref="MatchSpectateTitle"/>).
/// </summary>
public class MatchSpectateTitleSettings
{
    /// <summary>The most heroes a title names.</summary>
    public int MaxHeroes { get; set; } = 3;

    /// <summary>The two most followed heroes are named at this share of the camera or more, 0 to 1.</summary>
    public double PairMinShare { get; set; } = 0.10;

    /// <summary>A third hero is named at this share or more.</summary>
    public double MinShare { get; set; } = 0.12;
}

/// <summary>
/// A hero gameplay title (<c>YouTube:Titles:HeroGameplay</c>, #601): the facts a wording needs
/// before <see cref="HeroGameplayTitle"/> may use it. Every number is the focused player's own
/// score screen.
/// </summary>
public class HeroGameplayTitleSettings
{
    /// <summary>False writes the plain <c>Teleport Li-Ming 12/0/9</c> with no wording around it.</summary>
    public bool Hooks { get; set; } = true;

    /// <summary>Kills a player with no deaths needs for the deathless-carry wordings ("Unkillable").</summary>
    public int DeathlessCarryKills { get; set; } = 8;

    /// <summary>Kills for the dominant wordings ("dominates", "on a rampage").</summary>
    public int DominantKills { get; set; } = 10;

    /// <summary>The most deaths the dominant wordings allow.</summary>
    public int DominantMaxDeaths { get; set; } = 1;

    /// <summary>Kills plus assists a deathless game needs for the "never dies" wordings.</summary>
    public int DeathlessTakedowns { get; set; } = 8;

    /// <summary>Kills for the kill-count wordings ("racks up 12 kills").</summary>
    public int ManyKills { get; set; } = 10;

    /// <summary>Assists for the "in every fight" wordings.</summary>
    public int ManyAssists { get; set; } = 15;

    /// <summary>The most deaths the "in every fight" wordings allow.</summary>
    public int ManyAssistsMaxDeaths { get; set; } = 3;

    /// <summary>The share of the team's hero damage for the damage wordings, 0 to 1.</summary>
    public double DamageShare { get; set; } = 0.35;

    /// <summary>Kills plus assists per death for the "in control" wordings.</summary>
    public double StrongRatio { get; set; } = 5;

    /// <summary>Kills plus assists the "in control" wordings need.</summary>
    public int StrongTakedowns { get; set; } = 8;
}
