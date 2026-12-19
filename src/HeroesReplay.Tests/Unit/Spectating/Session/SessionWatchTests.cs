using System;
using HeroesReplay.Core.Spectating.Session;
using Xunit;

namespace HeroesReplay.Tests.Unit.Spectating.Session;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class SessionWatchTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsHung_IgnoresAWindowWhileTheClockAdvances()
    {
        Assert.False(SessionWatch.IsHung(windowHung: true, clockAdvanced: true));
    }

    [Fact]
    public void IsHung_CountsAStuckClock()
    {
        Assert.True(SessionWatch.IsHung(windowHung: true, clockAdvanced: false));
    }

    /// <summary>#651: a hitch keeps game-scene; a window hung for a few seconds parks the waiting scene.</summary>
    [Theory]
    [InlineData(1, HungScene.None)]
    [InlineData(SessionWatch.HungParkChecks - 1, HungScene.None)]
    [InlineData(SessionWatch.HungParkChecks, HungScene.Waiting)]
    [InlineData(SessionWatch.HungLimitChecks, HungScene.Waiting)]
    public void SceneAfterCheck_ParksTheWaitingSceneOnceTheWindowStaysHung(
        int hungChecks,
        HungScene expected
    )
    {
        Assert.Equal(
            expected,
            SessionWatch.SceneAfterCheck(
                hung: true,
                hungChecks,
                parked: false,
                matchClockSeen: true
            )
        );
    }

    [Fact]
    public void SceneAfterCheck_ParksOnlyOnce()
    {
        Assert.Equal(
            HungScene.None,
            SessionWatch.SceneAfterCheck(
                hung: true,
                SessionWatch.HungParkChecks + 1,
                parked: true,
                matchClockSeen: true
            )
        );
    }

    [Fact]
    public void SceneAfterCheck_PutsGameSceneBackWhenAParkedWindowAnswers()
    {
        Assert.Equal(
            HungScene.Game,
            SessionWatch.SceneAfterCheck(
                hung: false,
                hungChecks: 0,
                parked: true,
                matchClockSeen: true
            )
        );
        Assert.Equal(
            HungScene.None,
            SessionWatch.SceneAfterCheck(
                hung: false,
                hungChecks: 0,
                parked: false,
                matchClockSeen: true
            )
        );
    }

    /// <summary>#411: before the match clock, a Blind Rating loading screen must not go on air.</summary>
    [Fact]
    public void SceneAfterCheck_LeavesGameSceneToTheFirstClockReadBeforeTheMatchClock()
    {
        Assert.Equal(
            HungScene.None,
            SessionWatch.SceneAfterCheck(
                hung: false,
                hungChecks: 0,
                parked: true,
                matchClockSeen: false
            )
        );
    }

    [Fact]
    public void IsHung_IgnoresAResponsiveWindow()
    {
        Assert.False(SessionWatch.IsHung(windowHung: false, clockAdvanced: false));
        Assert.False(SessionWatch.IsHung(windowHung: false, clockAdvanced: true));
    }

    [Fact]
    public void IsStalled_EndsAStartedMatchWhoseClockStoppedPastTheLimit()
    {
        TimeSpan limit = TimeSpan.FromMinutes(3);

        Assert.False(Stalled(T0 + limit - TimeSpan.FromSeconds(1), limit));
        Assert.True(Stalled(T0 + limit, limit));
    }

    [Fact]
    public void IsStalled_UsesTheDefaultForAnUnsetLimit()
    {
        Assert.Equal(TimeSpan.FromMinutes(3), SessionWatch.StallLimit(TimeSpan.Zero));
        Assert.False(Stalled(T0 + TimeSpan.FromMinutes(2), TimeSpan.Zero));
        Assert.True(Stalled(T0 + TimeSpan.FromMinutes(3), TimeSpan.Zero));
    }

    [Fact]
    public void IsStalled_LeavesALoadingMatchToTheLoadTimeout()
    {
        Assert.False(
            SessionWatch.IsStalled(
                matchStarted: false,
                endingOrEnded: false,
                clockSince: T0,
                now: T0.AddHours(1),
                limit: TimeSpan.FromMinutes(3)
            )
        );
    }

    [Fact]
    public void IsStalled_LeavesTheEndScreenToTheEndOfMatchLogic()
    {
        Assert.False(
            SessionWatch.IsStalled(
                matchStarted: true,
                endingOrEnded: true,
                clockSince: T0,
                now: T0.AddHours(1),
                limit: TimeSpan.FromMinutes(3)
            )
        );
    }

    [Fact]
    public void IsStalled_NeedsAClockReading()
    {
        Assert.False(
            SessionWatch.IsStalled(
                matchStarted: true,
                endingOrEnded: false,
                clockSince: default,
                now: T0.AddHours(1),
                limit: TimeSpan.FromMinutes(3)
            )
        );
    }

    private static bool Stalled(DateTimeOffset now, TimeSpan limit) =>
        SessionWatch.IsStalled(
            matchStarted: true,
            endingOrEnded: false,
            clockSince: T0,
            now: now,
            limit: limit
        );
}
