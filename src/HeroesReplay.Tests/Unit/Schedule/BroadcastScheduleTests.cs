using System;
using HeroesReplay.Core.Schedule;
using Xunit;

namespace HeroesReplay.Tests.Unit.Schedule;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class BroadcastScheduleTests
{
    private static readonly TimeZoneInfo Gmt = TimeZoneInfo.FindSystemTimeZoneById(
        "GMT Standard Time"
    );

    private static ScheduleSettings Prod() =>
        new()
        {
            Enabled = true,
            TimeZone = "GMT Standard Time",
            Start = TimeSpan.FromHours(20),
            End = TimeSpan.FromHours(8),
            Warmup = TimeSpan.FromMinutes(30),
            DrainLimit = TimeSpan.FromMinutes(90),
            Power = SchedulePowerMode.Hibernate,
        };

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute = 0) =>
        new(
            year,
            month,
            day,
            hour,
            minute,
            0,
            Gmt.GetUtcOffset(new DateTime(year, month, day, hour, minute, 0))
        );

    [Fact]
    public void Off_IsAlwaysOn()
    {
        ScheduleReading reading = BroadcastSchedule.Read(
            new ScheduleSettings { Enabled = false },
            At(2026, 12, 21, 12)
        );
        Assert.Equal(SchedulePhase.AlwaysOn, reading.Phase);
        Assert.True(reading.StreamOpen);
    }

    [Fact]
    public void WednesdayNight_IsStream()
    {
        ScheduleReading reading = BroadcastSchedule.Read(Prod(), At(2026, 12, 23, 21));
        Assert.Equal(SchedulePhase.Stream, reading.Phase);
        Assert.True(reading.StreamOpen);
    }

    [Fact]
    public void ThursdayMorning_BeforeEight_IsStream()
    {
        ScheduleReading reading = BroadcastSchedule.Read(Prod(), At(2026, 12, 24, 7, 30));
        Assert.Equal(SchedulePhase.Stream, reading.Phase);
    }

    [Fact]
    public void Thursday_AfterEight_IsDrainThenOff()
    {
        Assert.Equal(
            SchedulePhase.Drain,
            BroadcastSchedule.Read(Prod(), At(2026, 12, 24, 8, 15)).Phase
        );
        Assert.Equal(SchedulePhase.Off, BroadcastSchedule.Read(Prod(), At(2026, 12, 24, 10)).Phase);
    }

    [Fact]
    public void Wednesday_Warmup_IsBeforeStart()
    {
        ScheduleReading reading = BroadcastSchedule.Read(Prod(), At(2026, 12, 23, 19, 40));
        Assert.Equal(SchedulePhase.Warmup, reading.Phase);
        Assert.False(reading.StreamOpen);
    }

    [Fact]
    public void Monday_IsOff_UntilWednesdayWarmup()
    {
        ScheduleReading reading = BroadcastSchedule.Read(Prod(), At(2026, 12, 21, 12));
        Assert.Equal(SchedulePhase.Off, reading.Phase);
        Assert.Equal(At(2026, 12, 23, 19, 30), reading.NextWarmup);
    }

    [Fact]
    public void SundayNight_RunsIntoMondayMorning()
    {
        Assert.Equal(
            SchedulePhase.Stream,
            BroadcastSchedule.Read(Prod(), At(2026, 12, 28, 2)).Phase
        );
        Assert.Equal(
            SchedulePhase.Drain,
            BroadcastSchedule.Read(Prod(), At(2026, 12, 28, 8, 10)).Phase
        );
    }

    [Fact]
    public void NextPublishAt_OutsideWindow_IsNextStart()
    {
        DateTimeOffset next = BroadcastSchedule.NextPublishAt(Prod(), At(2026, 12, 24, 12));
        Assert.Equal(At(2026, 12, 24, 20), next);
    }

    [Fact]
    public void Validate_RejectsSameStartAndEnd()
    {
        var settings = Prod();
        settings.End = settings.Start;
        Assert.Contains(BroadcastSchedule.Validate(settings), error =>
            error.Contains("differ", StringComparison.Ordinal)
        );
    }
}
