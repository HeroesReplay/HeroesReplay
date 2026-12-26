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
            Days = new[]
            {
                "Monday",
                "Tuesday",
                "Wednesday",
                "Thursday",
                "Friday",
                "Saturday",
                "Sunday",
            },
            Start = TimeSpan.FromHours(18),
            End = TimeSpan.FromHours(2),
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
    public void MondayEvening_IsStream()
    {
        ScheduleReading reading = BroadcastSchedule.Read(Prod(), At(2026, 12, 21, 21));
        Assert.Equal(SchedulePhase.Stream, reading.Phase);
        Assert.True(reading.StreamOpen);
    }

    [Fact]
    public void TuesdayMorning_BeforeTwo_IsStream()
    {
        ScheduleReading reading = BroadcastSchedule.Read(Prod(), At(2026, 12, 22, 1, 30));
        Assert.Equal(SchedulePhase.Stream, reading.Phase);
    }

    [Fact]
    public void Tuesday_AfterTwo_IsDrainThenOff()
    {
        Assert.Equal(
            SchedulePhase.Drain,
            BroadcastSchedule.Read(Prod(), At(2026, 12, 22, 2, 15)).Phase
        );
        Assert.Equal(SchedulePhase.Off, BroadcastSchedule.Read(Prod(), At(2026, 12, 22, 4)).Phase);
    }

    [Fact]
    public void Monday_Warmup_IsBeforeStart()
    {
        ScheduleReading reading = BroadcastSchedule.Read(Prod(), At(2026, 12, 21, 17, 40));
        Assert.Equal(SchedulePhase.Warmup, reading.Phase);
        Assert.False(reading.StreamOpen);
    }

    [Fact]
    public void MondayAfternoon_IsOff_UntilMondayWarmup()
    {
        ScheduleReading reading = BroadcastSchedule.Read(Prod(), At(2026, 12, 21, 12));
        Assert.Equal(SchedulePhase.Off, reading.Phase);
        Assert.Equal(At(2026, 12, 21, 17, 30), reading.NextWarmup);
    }

    [Fact]
    public void SundayNight_RunsIntoMondayMorning()
    {
        Assert.Equal(
            SchedulePhase.Stream,
            BroadcastSchedule.Read(Prod(), At(2026, 12, 28, 1)).Phase
        );
        Assert.Equal(
            SchedulePhase.Drain,
            BroadcastSchedule.Read(Prod(), At(2026, 12, 28, 2, 10)).Phase
        );
    }

    [Fact]
    public void NextPublishAt_OutsideWindow_IsNextStart()
    {
        DateTimeOffset next = BroadcastSchedule.NextPublishAt(Prod(), At(2026, 12, 24, 12));
        Assert.Equal(At(2026, 12, 24, 18), next);
    }

    [Fact]
    public void Defaults_MatchTheEveningWindow()
    {
        var settings = new ScheduleSettings { Enabled = true, TimeZone = "GMT Standard Time" };
        Assert.Equal(TimeSpan.FromHours(18), settings.Start);
        Assert.Equal(TimeSpan.FromHours(2), settings.End);
        Assert.Equal(
            SchedulePhase.Stream,
            BroadcastSchedule.Read(settings, At(2026, 12, 21, 19)).Phase
        );
        Assert.Equal(
            SchedulePhase.Off,
            BroadcastSchedule.Read(settings, At(2026, 12, 21, 12)).Phase
        );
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
