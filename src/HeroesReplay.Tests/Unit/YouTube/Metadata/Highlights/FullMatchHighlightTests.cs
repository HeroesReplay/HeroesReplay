using System;
using System.Linq;
using Heroes.ReplayParser;
using HeroesReplay.Core.Analysis.Insights;
using HeroesReplay.Core.Analysis.Insights.Focused;
using HeroesReplay.Core.HeroesProfile;
using HeroesReplay.Core.Replays;
using HeroesReplay.Core.YouTube;
using HeroesReplay.Core.YouTube.Metadata;
using HeroesReplay.Core.YouTube.Metadata.Highlights;
using Xunit;

namespace HeroesReplay.Tests.Unit.YouTube.Metadata.Highlights;

/// <summary>
/// Match insights through the title and description (#412, #601): a match spectate names the
/// heroes the camera followed, never one hero's score, and the insight lines stay in the
/// description.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public class FullMatchHighlightTests
{
    [Fact]
    public void Enabled_TheTitleNamesTheMostFollowedHeroes_AndTheDescriptionCarriesTheInsightLines()
    {
        FullMatchMetadata metadata = Build(HighlightFixtures.Insights(), enabled: true);

        // Li-Ming is deathless at 12/0/9 and Orphea is the MVP, but the camera gave Li-Ming 9%.
        Assert.Equal(
            "Match spectate - Valla, Muradin & Orphea - Garden of Terror - Storm League - Master - 65581797",
            metadata.Title
        );
        Assert.Null(metadata.Highlight);
        Assert.Equal(
            "Match spectate: the camera follows the action across all ten heroes, not one player.",
            metadata.DescriptionLines[0]
        );
        Assert.Equal(
            "Most screen time: Valla 30%, Muradin 22%, Orphea 16%.",
            metadata.DescriptionLines[1]
        );
        Assert.Contains(
            "Highlights: Li-Ming 12/0/9 with no deaths; MVP Orphea 7/1/5",
            metadata.DescriptionLines
        );
        Assert.Contains(
            "Camps: Blue 9 (4 on Red's side), Red 6 (0 on Blue's side)",
            metadata.DescriptionLines
        );
        Assert.Equal(
            "Talent builds (closest Icy Veins guide build, https://www.icy-veins.com/heroes/):",
            metadata.DescriptionLines.First(line =>
                line.StartsWith("Talent builds", StringComparison.Ordinal)
            )
        );
        Assert.Contains("Deathless", metadata.Tags);
        Assert.Contains("Teleport Li-Ming", metadata.Tags);
        Assert.Contains("Match spectate", metadata.Tags);
        Assert.Contains("Muradin", metadata.Tags);
        Assert.Equal("14", metadata.TemplateVersion);
    }

    [Fact]
    public void AHookAboutTheMatch_FollowsTheHeroes_AndTheModeGoesBeforeIt()
    {
        FullMatchMetadata metadata = Build(
            HighlightFixtures.Insights(comeback: true),
            enabled: true
        );

        Assert.Equal(
            "Match spectate - Valla, Muradin & Orphea - Down but not out - Garden of Terror - Master - 65581797",
            metadata.Title
        );
        Assert.Equal(metadata.Title, metadata.Highlight);
        Assert.Contains("Mode: Storm League", metadata.DescriptionLines);
    }

    [Fact]
    public void APentakill_IsAHook_OnlyForAHeroTheTitleNames()
    {
        FullMatchMetadata shown = Build(
            HighlightFixtures.Insights(),
            enabled: true,
            pentakill: "Valla"
        );
        FullMatchMetadata unseen = Build(
            HighlightFixtures.Insights(),
            enabled: true,
            pentakill: "Li-Ming"
        );

        Assert.Equal(
            "Match spectate - Valla, Muradin & Orphea - Valla pentakill - Garden of Terror - Master - 65581797",
            shown.Title
        );
        Assert.Equal(
            "Match spectate - Valla, Muradin & Orphea - Garden of Terror - Storm League - Master - 65581797",
            unseen.Title
        );
        Assert.Contains(unseen.DescriptionLines, line =>
            line.StartsWith("Highlights: Li-Ming pentakill", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ADuelTheCameraShowed_IsAHook_AndGivesUpTheThirdHeroBeforeItsOwnWords()
    {
        MatchInsights insights = HighlightFixtures.Insights();
        insights.Focus = insights.Focus with
        {
            Duels = new[] { new FocusDuel(2, "Muradin", 6, "Thrall", 120) },
        };

        FullMatchMetadata metadata = Build(insights, enabled: true);

        Assert.Equal(
            "Match spectate - Valla & Muradin - Muradin vs Thrall duel - Garden of Terror - Master - 65581797",
            metadata.Title
        );
        Assert.Contains(metadata.DescriptionLines, line =>
            line.StartsWith("Highlights: ", StringComparison.Ordinal)
            && line.Contains("Muradin vs Thrall solo lane duel", StringComparison.Ordinal)
        );
        Assert.Contains("Solo lane duel", metadata.Tags);
    }

    [Fact]
    public void Disabled_OrWithoutInsights_TheTitleNamesNoHeroes()
    {
        const string Before =
            "Match spectate - Garden of Terror - Storm League - Master - 65581797";

        Assert.Equal(Before, Build(HighlightFixtures.Insights(), enabled: false).Title);
        Assert.Equal(Before, Build(null, enabled: true).Title);
        Assert.Null(Build(HighlightFixtures.Insights(), enabled: false).Highlight);
        Assert.DoesNotContain(
            Build(HighlightFixtures.Insights(), enabled: false).DescriptionLines,
            line => line.StartsWith("Talent builds", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ANamedPlayerRequest_IsHeroGameplay_WithThatPlayersOwnScoreAndNoMatchHook()
    {
        FullMatchMetadata request = Build(
            HighlightFixtures.Insights(comeback: true),
            enabled: true,
            namedHero: "Orphea"
        );

        // Orphea is the MVP at 7/1/5: the MVP wordings, whichever the replay id picks.
        Assert.StartsWith("Orphea gameplay - ", request.Title);
        Assert.Contains("Orphea", request.Title, StringComparison.Ordinal);
        Assert.Contains("MVP", request.Title, StringComparison.Ordinal);
        Assert.Contains("7/1/5", request.Title, StringComparison.Ordinal);
        Assert.Contains(" - Garden of Terror - ", request.Title, StringComparison.Ordinal);
        Assert.EndsWith(" - Master - 65581797", request.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("comeback", request.Title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Valla", request.Title, StringComparison.Ordinal);
        Assert.Null(request.Highlight);
        Assert.StartsWith(
            "Orphea gameplay: the camera follows Orphea ",
            request.DescriptionLines[0],
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(request.DescriptionLines, line =>
            line.StartsWith("Most screen time:", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void TheEntry_KeepsTheModeAndScreenTimeLinesAboveTheTwitchLink()
    {
        YouTubeEntry entry = YouTubeEntryBuilder.Create(
            new LoadedReplay
            {
                ReplayId = 65581797,
                Replay = new Replay { Players = Array.Empty<Player>() },
                HeroesProfileReplay = new HeroesProfileReplay
                {
                    Id = 65581797,
                    Map = "Garden of Terror",
                    GameType = "Storm League",
                    Rank = "Master",
                },
            },
            new YouTubeSettings
            {
                Titles = new YouTubeTitleSettings
                {
                    Highlights = new HighlightSettings { Enabled = true },
                },
            },
            isCompleteRecording: true,
            insights: HighlightFixtures.Insights()
        );

        Assert.Equal(
            "Match spectate: the camera follows the action across all ten heroes, not one player.",
            entry.DescriptionLines[0]
        );
        Assert.Equal(
            "Most screen time: Valla 30%, Muradin 22%, Orphea 16%.",
            entry.DescriptionLines[1]
        );
        Assert.Equal("Twitch: https://twitch.tv/saltysadism", entry.DescriptionLines[2]);
        Assert.Equal("Complete match recording.", entry.DescriptionLines[3]);
    }

    private static FullMatchMetadata Build(
        MatchInsights insights,
        bool enabled,
        string namedHero = null,
        string pentakill = null
    ) =>
        FullMatchMetadataBuilder.Build(
            new FullMatchMetadataInput
            {
                ReplayId = 65581797,
                Map = "Garden of Terror",
                GameMode = "Storm League",
                Rank = "Master",
                FocusHero = namedHero,
                NamedPlayer = namedHero != null,
                Insights = insights,
                NotableEvents =
                    pentakill == null ? null : new[] { HighlightFixtures.Pentakill(pentakill) },
            },
            new FullMatchMetadataOptions
            {
                Titles = new YouTubeTitleSettings
                {
                    Highlights = new HighlightSettings { Enabled = enabled },
                },
            }
        );
}
