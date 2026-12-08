using System;
using System.Collections.Generic;
using System.Linq;
using HeroesReplay.Core.Analysis.Insights.Focused;
using HeroesReplay.Core.YouTube.Metadata;
using HeroesReplay.Core.YouTube.Search;
using Xunit;

namespace HeroesReplay.Tests.Unit.YouTube.Metadata;

/// <summary>
/// A match spectate title (#601): the mode first, then the heroes the camera followed most, an
/// optional hook about the match, and the map, mode, rank and replay id.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public class MatchSpectateTitleTests
{
    private static readonly string[] Heroes = { "Leoric", "Thrall", "Johanna" };

    [Fact]
    public void TheTitle_NamesTheModeAndTheMostFollowedHeroes_AndKeepsTheReplayIdReadable()
    {
        string title = Compose(100, Heroes, hooks: null, draft: null);

        Assert.Equal(
            "Match spectate - Leoric, Thrall & Johanna - Haunted Mines - Storm League - Master - 66934053",
            title
        );
        Assert.True(YouTubeReplayMatch.TryReadTitleId(title, out int id));
        Assert.Equal(66934053, id);
    }

    [Fact]
    public void ScreenTime_NamesTheTopTwo_ThenOthersAtTheirShare_AndAHeroOnce()
    {
        var focus = new FocusInsights
        {
            Players = new[]
            {
                new FocusShare(3, 0, "Leoric", 205, 0.214),
                new FocusShare(0, 0, "Thrall", 187, 0.195),
                new FocusShare(6, 1, "Johanna", 139, 0.145),
                new FocusShare(4, 0, "Stitches", 126, 0.131),
                new FocusShare(9, 1, "Deathwing", 37, 0.039),
            },
        };

        Assert.Equal(
            new[] { "Leoric", "Thrall" },
            Named(focus, new MatchSpectateTitleSettings { MinShare = 0.15 })
        );
        Assert.Equal(
            new[] { "Leoric", "Thrall", "Johanna" },
            Named(focus, new MatchSpectateTitleSettings())
        );
        Assert.Equal(
            new[] { "Leoric", "Thrall", "Johanna", "Stitches" },
            Named(focus, new MatchSpectateTitleSettings { MinShare = 0.10, MaxHeroes = 4 })
        );
        Assert.Empty(Named(focus, new MatchSpectateTitleSettings { PairMinShare = 0.5 }));
        Assert.Empty(Named(null, null));

        var mirror = new FocusInsights
        {
            Players = new[]
            {
                new FocusShare(0, 0, "Valla", 300, 0.3),
                new FocusShare(5, 1, "Valla", 250, 0.25),
                new FocusShare(1, 0, "Muradin", 200, 0.2),
            },
        };
        Assert.Equal(new[] { "Valla", "Muradin" }, Named(mirror, new MatchSpectateTitleSettings()));
    }

    [Fact]
    public void TheScreenTimeLine_RoundsEachShareDown()
    {
        Assert.Equal(
            "Most screen time: Leoric 21%, Thrall 19%.",
            MatchSpectateTitle.ScreenTimeLine(
                new[]
                {
                    new FocusShare(3, 0, "Leoric", 205, 0.214),
                    new FocusShare(0, 0, "Thrall", 187, 0.199),
                }
            )
        );
        Assert.Null(MatchSpectateTitle.ScreenTimeLine(Array.Empty<FocusShare>()));
    }

    [Theory]
    [InlineData(
        200,
        "Match spectate - Leoric, Thrall & Johanna - Insane comeback - Ft. Xal'atath - Haunted Mines - Storm League - Master - Red dive - 66934053"
    )]
    [InlineData(
        126,
        "Match spectate - Leoric, Thrall & Johanna - Insane comeback - Ft. Xal'atath - Haunted Mines - Storm League - Master - 66934053"
    )]
    [InlineData(
        110,
        "Match spectate - Leoric, Thrall & Johanna - Insane comeback - Haunted Mines - Storm League - Master - 66934053"
    )]
    [InlineData(
        100,
        "Match spectate - Leoric, Thrall & Johanna - Insane comeback - Haunted Mines - Master - 66934053"
    )]
    [InlineData(
        90,
        "Match spectate - Leoric & Thrall - Insane comeback - Haunted Mines - Master - 66934053"
    )]
    [InlineData(
        80,
        "Match spectate - Leoric, Thrall & Johanna - Haunted Mines - Master - 66934053"
    )]
    [InlineData(75, "Match spectate - Leoric & Thrall - Haunted Mines - Master - 66934053")]
    [InlineData(65, "Match spectate - Leoric & Thrall - Haunted Mines - 66934053")]
    [InlineData(55, "Match spectate - Haunted Mines - 66934053")]
    [InlineData(45, "Match spectate - Haunted Mines - 66934053")]
    [InlineData(30, "Match spectate - 66934053")]
    public void OverTheLimit_PartsGoInOrder(int limit, string expected)
    {
        string title = MatchSpectateTitle.Compose(
            limit,
            Heroes,
            new[] { "Insane comeback" },
            "Ft. Xal'atath",
            "Haunted Mines",
            "Storm League",
            "Master",
            "Red dive",
            "66934053",
            out string used
        );

        Assert.Equal(expected, title);
        Assert.Equal(
            expected.Contains("Insane comeback", StringComparison.Ordinal)
                ? "Insane comeback"
                : null,
            used
        );
    }

    [Fact]
    public void AHook_TriesItsShorterWordings_BeforeTheThirdHeroGoes()
    {
        string title = MatchSpectateTitle.Compose(
            97,
            Heroes,
            new[] { "Teleport Li-Ming pentakill", "Li-Ming pentakill" },
            null,
            "Haunted Mines",
            "Storm League",
            "Master",
            null,
            "66934053",
            out string used
        );

        Assert.Equal(
            "Match spectate - Leoric, Thrall & Johanna - Li-Ming pentakill - Haunted Mines - Master - 66934053",
            title
        );
        Assert.Equal("Li-Ming pentakill", used);
    }

    [Fact]
    public void WithoutHeroes_TheTitleIsTheModeAndTheMatch_AndNothingAtAllIsEmpty()
    {
        Assert.Equal(
            "Match spectate - Haunted Mines - Storm League - Master - No healer - 66934053",
            Compose(100, null, hooks: null, draft: "No healer")
        );
        Assert.Equal(
            string.Empty,
            MatchSpectateTitle.Compose(100, null, null, null, null, null, null, null, null, out _)
        );
    }

    [Fact]
    public void TheLongestNames_FitWithTheTestMarker()
    {
        string title = MatchSpectateTitle.Compose(
            93,
            new[] { "The Lost Vikings", "Sgt. Hammer", "Lt. Morales" },
            new[] { "Juice Pirates: Lt. Morales flies the crew in", "Juice Pirates" },
            "Ft. Xal'atath",
            "Tomb of the Spider Queen",
            "Storm League",
            "Grandmaster",
            "Blue double bruiser, Red triple healer",
            "66934053",
            out _
        );

        Assert.True(title.Length <= 93, title);
        Assert.StartsWith("Match spectate - The Lost Vikings", title);
        Assert.True(YouTubeReplayMatch.TryReadTitleId(title, out int id), title);
        Assert.Equal(66934053, id);
    }

    private static string[] Named(FocusInsights focus, MatchSpectateTitleSettings settings) =>
        MatchSpectateTitle.ScreenTime(focus, settings).Select(share => share.Hero).ToArray();

    private static string Compose(
        int max,
        IReadOnlyList<string> heroes,
        IReadOnlyList<string> hooks,
        string draft
    ) =>
        MatchSpectateTitle.Compose(
            max,
            heroes,
            hooks,
            null,
            "Haunted Mines",
            "Storm League",
            "Master",
            draft,
            "66934053",
            out _
        );
}
