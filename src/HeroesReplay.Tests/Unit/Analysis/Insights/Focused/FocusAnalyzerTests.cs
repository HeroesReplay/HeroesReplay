using System;
using System.Collections.Generic;
using HeroesReplay.Core.Analysis;
using HeroesReplay.Core.Analysis.Insights.Focused;
using HeroesReplay.Core.Analysis.Insights.Snapshot;
using Xunit;

namespace HeroesReplay.Tests.Unit.Analysis.Insights.Focused;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class FocusAnalyzerTests
{
    [Fact]
    public void Top_IsTheHeroTheTimelineFollowedLongest_BetweenGatesAndTheCore()
    {
        ReplaySnapshot snapshot = InsightFixtures.Snapshot(
            new[] { InsightFixtures.Player(0, 0, "Valla"), InsightFixtures.Player(7, 1, "Genji") }
        ) with
        {
            GatesOpen = TimeSpan.FromSeconds(10),
            End = TimeSpan.FromSeconds(100),
        };
        var timeline = new Dictionary<TimeSpan, Focus>();
        for (int second = 0; second < 120; second++)
        {
            timeline[TimeSpan.FromSeconds(second)] = new Focus(
                null,
                null,
                null,
                1,
                "test",
                second < 70 ? 7 : 0
            );
        }

        FocusInsights focus = new FocusAnalyzer().Analyze(snapshot, timeline);

        Assert.Equal("Genji", focus.Top.Hero);
        Assert.Equal(60, focus.Top.Seconds);
        Assert.Equal(60 / 90.0, focus.Top.Share, 3);
        Assert.Equal(30, focus.Players[1].Seconds);
        Assert.Null(new FocusAnalyzer().Analyze(snapshot, null).Top);
    }

    [Fact]
    public void Duels_CountTheSecondsTheCameraShowedEachPair_BluesDuelistFirst()
    {
        ReplaySnapshot snapshot = InsightFixtures.Snapshot(
            new[]
            {
                InsightFixtures.Player(3, 0, "Leoric"),
                InsightFixtures.Player(9, 1, "Deathwing"),
                InsightFixtures.Player(0, 0, "Thrall"),
            }
        ) with
        {
            GatesOpen = TimeSpan.FromSeconds(0),
            End = TimeSpan.FromSeconds(970),
        };
        var timeline = new Dictionary<TimeSpan, Focus>();
        for (int second = 0; second < 200; second++)
        {
            // The camera follows either duelist of the pair for 75 s, then Thrall.
            timeline[TimeSpan.FromSeconds(second)] = new Focus(
                null,
                null,
                null,
                1,
                "test",
                second < 40 ? 3
                    : second < 75 ? 9
                    : 0
            )
            {
                DuelPlayers = second < 75 ? (9, 3) : null,
            };
        }

        FocusInsights focus = new FocusAnalyzer().Analyze(snapshot, timeline);

        FocusDuel duel = Assert.Single(focus.Duels);
        Assert.Equal(new FocusDuel(3, "Leoric", 9, "Deathwing", 75), duel);
        Assert.Equal(970, focus.MatchSeconds);
        Assert.Empty(new FocusAnalyzer().Analyze(snapshot, null).Duels);
    }
}
