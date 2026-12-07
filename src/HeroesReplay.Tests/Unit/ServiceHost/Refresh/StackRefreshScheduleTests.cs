using System;
using HeroesReplay.Core.ServiceHost.Refresh;
using Xunit;

namespace HeroesReplay.Tests.Unit.ServiceHost.Refresh;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class StackRefreshScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 17, 0, 0, TimeSpan.Zero);
    private static readonly StackRefreshSettings Settings = new() { Enabled = true };

    [Fact]
    public void NothingToCountFromAsksForABaseline()
    {
        StackRefreshDecision decision = StackRefreshSchedule.Evaluate(
            Now,
            new StackRefreshState(),
            obsStarted: null,
            Settings
        );

        Assert.False(decision.Due);
        Assert.True(decision.NeedsBaseline);
    }

    [Fact]
    public void AnObsOlderThanTheIntervalIsDueBeforeAnyRefresh()
    {
        StackRefreshDecision decision = StackRefreshSchedule.Evaluate(
            Now,
            new StackRefreshState { BaselineUtc = Now.AddDays(-2) },
            obsStarted: Now.AddDays(-31),
            Settings
        );

        Assert.True(decision.Due);
        Assert.Equal(Now.AddDays(-31), decision.Since);
    }

    [Fact]
    public void AYoungObsCountsFromItsStart()
    {
        StackRefreshDecision decision = StackRefreshSchedule.Evaluate(
            Now,
            new StackRefreshState(),
            obsStarted: Now.AddDays(-11),
            Settings
        );

        Assert.False(decision.Due);
        Assert.Equal(Now.AddDays(19), decision.NextDue);
    }

    [Fact]
    public void TheLastRefreshWinsOverAnOlderObs()
    {
        StackRefreshDecision decision = StackRefreshSchedule.Evaluate(
            Now,
            new StackRefreshState { LastRefreshUtc = Now.AddDays(-29) },
            obsStarted: Now.AddDays(-60),
            Settings
        );

        Assert.False(decision.Due);
        Assert.Equal(Now.AddDays(1), decision.NextDue);
    }

    [Fact]
    public void TheIntervalIsConfigurable()
    {
        StackRefreshDecision decision = StackRefreshSchedule.Evaluate(
            Now,
            new StackRefreshState { LastRefreshUtc = Now.AddDays(-8) },
            obsStarted: null,
            new StackRefreshSettings { Enabled = true, Interval = TimeSpan.FromDays(7) }
        );

        Assert.True(decision.Due);
    }

    [Fact]
    public void AnAttemptThatDidNotFinishWaitsForTheRetry()
    {
        var state = new StackRefreshState
        {
            LastRefreshUtc = Now.AddDays(-40),
            LastAttemptUtc = Now.AddHours(-3),
            LastOutcome = StackRefreshOutcome.Failed,
        };

        Assert.False(StackRefreshSchedule.Evaluate(Now, state, null, Settings).Due);
        Assert.True(StackRefreshSchedule.Evaluate(Now.AddDays(1), state, null, Settings).Due);
    }
}
