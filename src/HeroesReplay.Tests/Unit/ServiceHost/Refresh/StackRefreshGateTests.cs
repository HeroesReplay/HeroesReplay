using System;
using System.Collections.Generic;
using HeroesReplay.Core.ServiceHost.Refresh;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HeroesReplay.Tests.Unit.ServiceHost.Refresh;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class StackRefreshGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 17, 0, 0, TimeSpan.Zero);

    private sealed class Fake
    {
        public StackRefreshState State { get; set; } = new();
        public DateTimeOffset? Obs { get; set; }
        public bool Supervised { get; set; } = true;
        public bool HelperFails { get; set; }
        public List<string> Helpers { get; } = new();
        public int Stops { get; set; }

        public StackRefreshGate Gate(bool enabled = true) =>
            new(
                NullLogger.Instance,
                new StackRefreshSettings { Enabled = enabled },
                () => Now,
                () => State,
                state => State = state,
                () => Obs,
                () => Supervised,
                arguments =>
                {
                    if (HelperFails)
                    {
                        throw new InvalidOperationException("no exe");
                    }

                    Helpers.Add(arguments);
                },
                () => Stops++,
                Now.AddDays(-5)
            );
    }

    [Fact]
    public void OffNeverRefreshes()
    {
        var fake = new Fake { Obs = Now.AddDays(-60) };

        Assert.False(fake.Gate(enabled: false).Due());
    }

    [Fact]
    public void TheFirstLookRecordsABaselineWhenNothingRuns()
    {
        var fake = new Fake();

        Assert.False(fake.Gate().Due());
        Assert.Equal(Now, fake.State.BaselineUtc);
    }

    [Fact]
    public void DueHandsOffToServicesRefreshAndStopsTheStack()
    {
        var fake = new Fake { Obs = Now.AddDays(-31) };
        StackRefreshGate gate = fake.Gate();

        Assert.True(gate.Due());
        Assert.True(gate.HandOff());

        string helper = Assert.Single(fake.Helpers);
        Assert.StartsWith("services refresh --after-pid ", helper);
        Assert.EndsWith("--reason scheduled", helper);
        Assert.Equal(1, fake.Stops);
        Assert.Equal(StackRefreshOutcome.Started, fake.State.LastOutcome);
        Assert.Equal(Now, fake.State.LastAttemptUtc);
    }

    [Fact]
    public void WithoutASupervisorSpectatePlaysOn()
    {
        var fake = new Fake { Obs = Now.AddDays(-31), Supervised = false };

        Assert.False(fake.Gate().Due());
    }

    [Fact]
    public void AHelperThatDoesNotStartKeepsSpectatePlayingAndWaitsForTheRetry()
    {
        var fake = new Fake { Obs = Now.AddDays(-31), HelperFails = true };
        StackRefreshGate gate = fake.Gate();

        Assert.True(gate.Due());
        Assert.False(gate.HandOff());
        Assert.Equal(0, fake.Stops);
        Assert.Equal(StackRefreshOutcome.Failed, fake.State.LastOutcome);
        Assert.False(gate.Due());
    }

    [Fact]
    public void HandOffWithoutDueDoesNothing()
    {
        var fake = new Fake { Obs = Now.AddDays(-31) };

        Assert.False(fake.Gate().HandOff());
        Assert.Empty(fake.Helpers);
    }

    [Fact]
    public void TheHelperStartsDetachedThroughCmd()
    {
        string arguments = StackRefreshCommand.DetachedArguments(
            @"C:\SaltySadism\app\heroesreplay.exe",
            StackRefreshCommand.HelperArguments(42, "scheduled")
        );

        Assert.Equal(
            "/d /c start \"HeroesReplay stack refresh\" /MIN /D \"C:\\SaltySadism\\app\" \"C:\\SaltySadism\\app\\heroesreplay.exe\" services refresh --after-pid 42 --reason scheduled",
            arguments
        );
    }
}
