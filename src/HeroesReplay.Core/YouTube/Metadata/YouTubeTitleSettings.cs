using HeroesReplay.Core.YouTube.Metadata.Highlights;

namespace HeroesReplay.Core.YouTube.Metadata;

/// <summary>
/// Which full-match title forms are used, and which unusual drafts are named.
/// A hero is featured when its name is listed or its release date is inside
/// <see cref="RecentHeroDays"/> of the match.
/// </summary>
public class YouTubeTitleSettings
{
    public static readonly string[] DefaultRecentHeroes = new[] { "Xal'atath" };

    public bool DraftNotes { get; set; } = true;
    public bool NamedPlayerTitles { get; set; } = true;
    public bool FeatureNewHeroes { get; set; } = true;
    public string FeaturePrefix { get; set; } = "Ft.";

    /// <summary>
    /// Days after release that a hero is still featured. Zero or less uses the name list only.
    /// </summary>
    public int RecentHeroDays { get; set; } = 60;

    /// <summary>
    /// Names to feature even when the catalog has no release date.
    /// Null means <see cref="DefaultRecentHeroes"/>. An empty list uses the date window only.
    /// </summary>
    public string[] RecentHeroes { get; set; }

    public string[] RecentHeroList()
    {
        return RecentHeroes ?? DefaultRecentHeroes;
    }

    public bool NoTankOrHealer { get; set; } = true;
    public bool NoHealer { get; set; } = true;
    public bool DoubleHealer { get; set; } = true;
    public bool TripleHealer { get; set; } = true;
    public bool DoubleBruiserWithoutTank { get; set; } = true;
    public bool NoTank { get; set; } = true;
    public bool DoubleTank { get; set; } = true;
    public bool TripleBruiser { get; set; } = true;
    public bool DoubleSupport { get; set; } = true;
    public bool NoRangedAssassin { get; set; } = true;

    /// <summary>Current hero-select role labels. These match the catalog, not the retired Warrior and Specialist names.</summary>
    public string Tank { get; set; } = "Tank";
    public string Bruiser { get; set; } = "Bruiser";
    public string Healer { get; set; } = "Healer";
    public string Support { get; set; } = "Support";
    public string MeleeAssassin { get; set; } = "Melee Assassin";
    public string RangedAssassin { get; set; } = "Ranged Assassin";

    /// <summary>Team-composition labels such as double soak or dive (<c>YouTube:Titles:Compositions</c>).</summary>
    public TeamCompositionSettings Compositions { get; set; } = new TeamCompositionSettings();

    /// <summary>Heroes Profile statistics hooks (<c>YouTube:Titles:StatHooks</c>). Off by default.</summary>
    public StatHookSettings StatHooks { get; set; } = new StatHookSettings();

    /// <summary>
    /// Stories from the players' Heroes Profile match history (<c>YouTube:Titles:PlayerStories</c>):
    /// streaks, climbs, one-tricks, best and worst heroes lately. Off by default.
    /// </summary>
    public PlayerStorySettings PlayerStories { get; set; } = new PlayerStorySettings();

    /// <summary>
    /// Match highlights from the replay's insights (<c>YouTube:Titles:Highlights</c>, #412): the
    /// title's lead and the description's insight lines. Off by default.
    /// </summary>
    public HighlightSettings Highlights { get; set; } = new HighlightSettings();

    /// <summary>Which heroes a match spectate title names (<c>YouTube:Titles:MatchSpectate</c>, #601).</summary>
    public MatchSpectateTitleSettings MatchSpectate { get; set; } =
        new MatchSpectateTitleSettings();

    /// <summary>The wordings of a hero gameplay title (<c>YouTube:Titles:HeroGameplay</c>, #601).</summary>
    public HeroGameplayTitleSettings HeroGameplay { get; set; } = new HeroGameplayTitleSettings();

    /// <summary>Clip titles from the clip's own facts (<c>YouTube:Titles:Clips</c>).</summary>
    public ClipTitleSettings Clips { get; set; } = new ClipTitleSettings();

    /// <summary>Notable hero skins in descriptions, tags and focus titles (<c>YouTube:Titles:Skins</c>).</summary>
    public SkinSettings Skins { get; set; } = new SkinSettings();

    /// <summary>The game's name at the end of a title (<c>YouTube:Titles:GameName</c>).</summary>
    public GameNameSettings GameName { get; set; } = new GameNameSettings();
}
