using System;
using HeroesReplay.CLI.Commands.Services;
using HeroesReplay.Core.Schedule;
using Xunit;

namespace HeroesReplay.Tests.Unit.Schedule;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class ScheduleSleepRunTests
{
    [Fact]
    public void DoesNotSleep_WhenWakeCannotBeArmed()
    {
        bool slept = false;
        var run = new ScheduleSleepRun
        {
            Settings = new ScheduleSettings
            {
                Enabled = true,
                TimeZone = "GMT Standard Time",
                Power = SchedulePowerMode.Hibernate,
            },
            Now = () => new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
            StopStackAndObs = Stopped,
            ArmWake = _ => false,
            Sleep = _ =>
            {
                slept = true;
                return true;
            },
            Write = _ => { },
        };

        Assert.Equal(1, run.Run(0));
        Assert.False(slept);
    }

    [Fact]
    public void Sleeps_AfterWakeIsArmed()
    {
        DateTimeOffset? armed = null;
        SchedulePowerMode? slept = null;
        var run = new ScheduleSleepRun
        {
            Settings = new ScheduleSettings
            {
                Enabled = true,
                TimeZone = "GMT Standard Time",
                Power = SchedulePowerMode.Hibernate,
            },
            Now = () => new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
            StopStackAndObs = Stopped,
            ArmWake = at =>
            {
                armed = at;
                return true;
            },
            Sleep = power =>
            {
                slept = power;
                return true;
            },
            Write = _ => { },
        };

        Assert.Equal(0, run.Run(0));
        Assert.NotNull(armed);
        Assert.Equal(SchedulePowerMode.Hibernate, slept);
    }

    private static ServiceMachineShutdownResult Stopped() =>
        new(null, true, ObsCloseOutcome.NotRunning, MachinePowerAction.None, null);
}
