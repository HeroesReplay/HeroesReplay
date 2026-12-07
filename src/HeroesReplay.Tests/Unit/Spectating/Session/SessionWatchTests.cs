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
