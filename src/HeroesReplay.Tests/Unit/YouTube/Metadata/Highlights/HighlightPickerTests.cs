using System.Linq;
using HeroesReplay.Core.Analysis.Insights.Focused;
using HeroesReplay.Core.Analysis.Insights.Lanes;
using HeroesReplay.Core.YouTube.Metadata.Highlights;
using Xunit;

namespace HeroesReplay.Tests.Unit.YouTube.Metadata.Highlights;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class HighlightPickerTests
{
    [Fact]
    public void Pick_TakesTheFirstKindInTheOrderTheMatchHas()
    {
        Highlight deathless = Pick(HighlightFixtures.Insights());
        Assert.Equal(HighlightKind.DeathlessCarry, deathless.Kind);
        Assert.Equal(
            new[]
            {
                "Deathless Teleport Li-Ming 12/0/9",
                "Deathless Li-Ming 12/0/9",
                "Deathless Li-Ming",
            },
            deathless.Variants
        );
        Assert.Equal("Li-Ming", deathless.Hero);

        Assert.Equal(
            HighlightKind.CoreRace,
            Pick(HighlightFixtures.Insights(coreRace: true, comeback: true)).Kind
        );
        Assert.Equal(HighlightKind.Comeback, Pick(HighlightFixtures.Insights(comeback: true)).Kind);
        Assert.Equal(
            "Valla pentakill",
            HighlightPicker
                .Default.Pick(
                    HighlightFixtures.Context(
                        HighlightFixtures.Insights(coreRace: true),
                        new[] { HighlightFixtures.Pentakill("Valla") }
                    )
                )
                .Text
        );
    }

    [Fact]
    public void Pick_FallsBackToTheMvpThenTheMostFollowedHero()
    {
        Highlight mvp = Pick(HighlightFixtures.Insights(deathless: false));
        Assert.Equal(HighlightKind.Mvp, mvp.Kind);
        Assert.Equal("MVP Orphea 7/1/5", mvp.Text);

        var settings = new HighlightSettings { Enabled = true, Order = new[] { "MostFollowed" } };
        Highlight followed = HighlightPicker.Default.Pick(
            HighlightFixtures.Context(HighlightFixtures.Insights(), settings: settings)
        );
        Assert.Equal(new[] { "Valla 3/4/10", "Valla" }, followed.Variants);
    }

    [Theory]
    [InlineData(0.84, "Teleport Build", false)]
    [InlineData(0.9, "Teleport Build", true)]
    [InlineData(1.0, "Standard Build", false)]
    [InlineData(1.0, "Basic Attacks Build", false)]
    public void ABuildIsNamedOnlyWhenStrongClearAndDistinctive(
        double score,
        string build,
        bool ambiguous
    )
    {
        Highlight highlight = Pick(
            HighlightFixtures.Insights(buildScore: score, buildName: build, ambiguous: ambiguous)
        );

        Assert.Equal("Deathless Li-Ming 12/0/9", highlight.Text);
    }

    [Fact]
    public void SoloLane_NeedsHighConfidence_AndNamesBothLanersWhenBothAreSure()
    {
        var settings = new HighlightSettings { Enabled = true, Order = new[] { "SoloLane" } };

        Assert.Equal(
            "Solo lane Muradin vs Thrall",
            HighlightPicker
                .Default.Pick(
                    HighlightFixtures.Context(
                        HighlightFixtures.Insights(
                            blueLane: LaneConfidence.High,
                            redLane: LaneConfidence.High
                        ),
                        settings: settings
                    )
                )
                .Text
        );
        Highlight one = HighlightPicker.Default.Pick(
            HighlightFixtures.Context(
                HighlightFixtures.Insights(
                    blueLane: LaneConfidence.High,
                    redLane: LaneConfidence.Medium
                ),
                settings: settings
            )
        );
        Assert.Equal("Solo laner Muradin", one.Text);
        Assert.Equal("Muradin", one.Hero);
        Assert.Null(
            HighlightPicker.Default.Pick(
                HighlightFixtures.Context(
                    HighlightFixtures.Insights(
                        blueLane: LaneConfidence.Medium,
                        redLane: LaneConfidence.Low
                    ),
                    settings: settings
                )
            )
        );
    }

    [Fact]
    public void ATeamThatTookNoCampsIsNeverATitle_TheNextKindInTheOrderLeads()
    {
        Highlight mvp = Pick(HighlightFixtures.Insights(deathless: false, redCamps: 0));

        Assert.Equal(HighlightKind.Mvp, mvp.Kind);
        Assert.Equal("MVP Orphea 7/1/5", mvp.Text);
        Assert.DoesNotContain(
            new MatchHighlights().Find(
                HighlightFixtures.Context(HighlightFixtures.Insights(redCamps: 0))
            ),
            highlight =>
                highlight.Variants.Any(variant =>
                    variant.Contains("camp", System.StringComparison.OrdinalIgnoreCase)
                )
        );
    }

    [Fact]
    public void AnUnknownNameInTheOrderIsIgnored_AndAKindLeftOutIsNeverPicked()
    {
        var settings = new HighlightSettings
        {
            Enabled = true,
            Order = new[] { "CampDrought", "NoSuchKind", "", null, "mvp", "Mvp" },
        };

        Assert.Equal(new[] { HighlightKind.Mvp }, settings.Kinds());
        Assert.Equal(
            "MVP Orphea 7/1/5",
            HighlightPicker
                .Default.Pick(
                    HighlightFixtures.Context(
                        HighlightFixtures.Insights(redCamps: 0),
                        settings: settings
                    )
                )
                .Text
        );

        var onlyUnknown = new HighlightSettings { Enabled = true, Order = new[] { "CampDrought" } };
        Assert.Empty(onlyUnknown.Kinds());
        Assert.Null(
            HighlightPicker.Default.Pick(
                HighlightFixtures.Context(
                    HighlightFixtures.Insights(redCamps: 0),
                    settings: onlyUnknown
                )
            )
        );
    }

    [Fact]
    public void CountedHooks_NeedTheirNumbers_AndAreAboutNoOneHero()
    {
        static bool Counted(Highlight highlight) =>
            highlight.Kind
                is HighlightKind.LongGame
                    or HighlightKind.KillFest
                    or HighlightKind.SoloLaneDuel;

        // 27 kills, no match length and no duel on camera: nothing is counted.
        Assert.DoesNotContain(
            new MatchHighlights().Find(HighlightFixtures.Context(HighlightFixtures.Insights())),
            Counted
        );

        Core.Analysis.Insights.MatchInsights busy = HighlightFixtures.Insights();
        busy.Focus = busy.Focus with
        {
            MatchSeconds = 27 * 60 + 40,
            Duels = new[]
            {
                new FocusDuel(2, "Muradin", 6, "Thrall", 95),
                new FocusDuel(0, "Li-Ming", 5, "Orphea", 20),
            },
        };
        Highlight[] counted = new MatchHighlights()
            .Find(
                HighlightFixtures.Context(
                    busy,
                    settings: new HighlightSettings { Enabled = true, KillFestMinKills = 20 }
                )
            )
            .Where(Counted)
            .ToArray();

        Assert.Equal(
            new[] { "27-minute match", "27-kill match", "Muradin vs Thrall solo lane duel" },
            counted.Select(highlight => highlight.Text)
        );
        Assert.All(counted, highlight => Assert.Null(highlight.Hero));
        Assert.Equal(
            new[] { "Muradin vs Thrall solo lane duel", "Muradin vs Thrall duel" },
            counted[2].Variants
        );

        // A duel the camera showed for a minute is not long enough to title.
        busy.Focus = busy.Focus with
        {
            MatchSeconds = 24 * 60 + 59,
            Duels = new[] { new FocusDuel(2, "Muradin", 6, "Thrall", 89) },
        };
        Assert.DoesNotContain(new MatchHighlights().Find(HighlightFixtures.Context(busy)), Counted);
    }

    [Fact]
    public void Allowed_FiltersCandidates()
    {
        Highlight heroless = HighlightPicker.Default.Pick(
            HighlightFixtures.Context(HighlightFixtures.Insights(comeback: true)),
            candidate => candidate.Hero == null
        );

        Assert.Equal(HighlightKind.Comeback, heroless.Kind);
        Assert.Null(
            HighlightPicker.Default.Pick(
                HighlightFixtures.Context(HighlightFixtures.Insights()),
                candidate => candidate.Hero == null
            )
        );
        Assert.All(new HighlightSettings().Kinds(), kind =>
            Assert.Contains(kind.ToString(), HighlightSettings.DefaultOrder)
        );
        Assert.Equal(
            HighlightSettings.DefaultOrder.Length,
            new HighlightSettings().Kinds().Count()
        );
    }

    private static Highlight Pick(Core.Analysis.Insights.MatchInsights insights) =>
        HighlightPicker.Default.Pick(HighlightFixtures.Context(insights));
}
