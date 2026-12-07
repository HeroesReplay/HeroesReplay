using System;
using System.Collections.Generic;
using HeroesReplay.CLI.Commands.Services;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.ServiceHost.Refresh;
using Xunit;

namespace HeroesReplay.Tests.Unit.ServiceHost.Refresh;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class StackRefreshRunTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 17, 0, 0, TimeSpan.Zero);

    private sealed class Fake
    {
        public StackRefreshState State { get; set; } = new();
        public List<string> Steps { get; } = new();
        public bool StackStopped { get; set; } = true;
        public ObsCloseOutcome Obs { get; set; } = ObsCloseOutcome.Closed;
        public bool Starts { get; set; } = true;
        public ObsUpdateRun Update { get; set; } = new(true, true, "no newer OBS");
        public string ObsVersion { get; set; } = "32.2.2";

        public StackRefreshRun Run(StackRefreshSettings settings = null) =>
            new()
            {
                Settings = settings ?? new StackRefreshSettings { Enabled = true },
                Now = () => Now,
                Load = () => State,
                Save = state => State = state,
                WaitForExit = (pid, _) =>
                {
                    Steps.Add($"wait {pid}");
                    return true;
                },
                StopStackAndObs = () =>
                {
                    Steps.Add("shutdown");
                    return new ServiceMachineShutdownResult(
                        new ServiceStopResult(),
                        StackStopped,
                        Obs,
                        MachinePowerAction.None,
                        null
                    );
                },
                StopStack = () =>
                {
                    Steps.Add("stop");
                    return new ServiceStopResult { GameClosed = true };
                },
                StopDashboard = () =>
                {
                    Steps.Add("dashboard");
                    return 0;
                },
                ObsVersion = () => ObsVersion,
                UpdateObs = (task, _) =>
                {
                    Steps.Add("update " + task);
                    ObsVersion = "32.3.0";
                    return Update;
                },
                ClearStopFile = () => Steps.Add("clear"),
                StartStack = () =>
                {
                    Steps.Add("start");
                    return new StackStart(Starts, Starts ? "started" : "did not start");
                },
                Write = _ => { },
            };
    }

    [Fact]
    public void ARefreshStopsEverythingThenStartsTheStackAgain()
    {
        var fake = new Fake();

        StackRefreshOutcome outcome = fake.Run().Run("scheduled", 42);

        Assert.Equal(StackRefreshOutcome.Refreshed, outcome);
        Assert.Equal(["wait 42", "shutdown", "dashboard", "clear", "start"], fake.Steps);
        Assert.Equal(Now, fake.State.LastRefreshUtc);
        Assert.Equal("scheduled", fake.State.LastReason);
        Assert.Equal(0, StackRefreshRun.ExitCode(outcome));
    }

    [Fact]
    public void TheObsUpdateRunsOnlyWhileObsIsClosed()
    {
        var fake = new Fake();
        var settings = new StackRefreshSettings { ObsUpdateTask = "HeroesReplay-obs-update" };

        fake.Run(settings).Run("scheduled", 0);

        Assert.Contains("update HeroesReplay-obs-update", fake.Steps);
        Assert.Equal("32.2.2", fake.State.ObsVersionBefore);
        Assert.Equal("32.3.0", fake.State.ObsVersionAfter);

        var stillOpen = new Fake { Obs = ObsCloseOutcome.StillRunning };
        StackRefreshOutcome outcome = stillOpen.Run(settings).Run("scheduled", 0);
        Assert.DoesNotContain("update HeroesReplay-obs-update", stillOpen.Steps);
        Assert.Equal(StackRefreshOutcome.Partial, outcome);
        Assert.Contains("start", stillOpen.Steps);
    }

    [Fact]
    public void AFailedUpdateStillStartsTheStackAndIsPartial()
    {
        var fake = new Fake { Update = new ObsUpdateRun(true, false, "winget exited 0x80070005") };

        StackRefreshOutcome outcome = fake.Run(new StackRefreshSettings { ObsUpdateTask = "t" })
            .Run("scheduled", 0);

        Assert.Equal(StackRefreshOutcome.Partial, outcome);
        Assert.Equal("start", fake.Steps[^1]);
        Assert.Equal(Now, fake.State.LastRefreshUtc);
    }

    [Fact]
    public void AStackThatDoesNotStartIsFailedAndKeepsTheLastRefresh()
    {
        DateTimeOffset earlier = Now.AddDays(-30);
        var fake = new Fake
        {
            Starts = false,
            State = new StackRefreshState { LastRefreshUtc = earlier },
        };

        StackRefreshOutcome outcome = fake.Run().Run("manual", 0);

        Assert.Equal(StackRefreshOutcome.Failed, outcome);
        Assert.Equal(earlier, fake.State.LastRefreshUtc);
        Assert.Equal(Now, fake.State.LastAttemptUtc);
        Assert.Equal(1, StackRefreshRun.ExitCode(outcome));
    }

    [Fact]
    public void WithRestartObsOffOnlyTheStackRestarts()
    {
        var fake = new Fake();

        fake.Run(
                new StackRefreshSettings
                {
                    RestartObs = false,
                    RestartDashboard = false,
                    ObsUpdateTask = "t",
                }
            )
            .Run("manual", 0);

        Assert.Equal(["stop", "clear", "start"], fake.Steps);
    }
}
