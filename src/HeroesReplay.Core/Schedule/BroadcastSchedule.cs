using System;
using System.Collections.Generic;

namespace HeroesReplay.Core.Schedule;

/// <summary>Where <paramref name="utc"/> sits in the configured week.</summary>
public enum SchedulePhase
{
    /// <summary>The schedule is off: every hour is a stream hour.</summary>
    AlwaysOn,

    /// <summary>The machine should be awake and the stack starting; the stream is not open yet.</summary>
    Warmup,

    /// <summary>Spectate, stream, and publication.</summary>
    Stream,

    /// <summary>The window has closed; uploads may drain, then the machine may sleep.</summary>
    Drain,

    /// <summary>Outside the stream, warmup, and drain. Spectate loads no replay.</summary>
    Off,
}

/// <summary>One reading of <see cref="BroadcastSchedule"/>.</summary>
public sealed record ScheduleReading(
    SchedulePhase Phase,
    DateTimeOffset Local,
    DateTimeOffset? WindowStart,
    DateTimeOffset? WindowEnd,
    DateTimeOffset? NextWarmup,
    string Detail
)
{
    public bool StreamOpen => Phase is SchedulePhase.AlwaysOn or SchedulePhase.Stream;

    public bool MachineShouldRun =>
        Phase
            is SchedulePhase.AlwaysOn
                or SchedulePhase.Warmup
                or SchedulePhase.Stream
                or SchedulePhase.Drain;
}

/// <summary>
/// The broadcast clock (#662). A night starts on a named day at <c>Start</c> and ends at
/// <c>End</c>, which may be the next morning. Publication uses the same window.
/// </summary>
public static class BroadcastSchedule
{
    public static bool Enabled(ScheduleSettings settings) => settings?.Enabled == true;

    public static TimeZoneInfo Zone(ScheduleSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings?.TimeZone))
        {
            return TimeZoneInfo.Local;
        }

        return TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone.Trim());
    }

    public static IReadOnlyList<string> Validate(ScheduleSettings settings)
    {
        var errors = new List<string>();
        if (settings == null || !settings.Enabled)
        {
            return errors;
        }

        try
        {
            Zone(settings);
        }
        catch (TimeZoneNotFoundException)
        {
            errors.Add("Schedule:TimeZone is not a Windows time zone id.");
        }
        catch (InvalidTimeZoneException)
        {
            errors.Add("Schedule:TimeZone is not a usable Windows time zone.");
        }

        if (settings.Start < TimeSpan.Zero || settings.Start >= TimeSpan.FromDays(1))
        {
            errors.Add("Schedule:Start must be a time of day.");
        }

        if (settings.End < TimeSpan.Zero || settings.End >= TimeSpan.FromDays(1))
        {
            errors.Add("Schedule:End must be a time of day.");
        }

        if (settings.Start == settings.End)
        {
            errors.Add("Schedule:Start and Schedule:End must differ.");
        }

        if (settings.Warmup < TimeSpan.Zero || settings.Warmup >= TimeSpan.FromHours(12))
        {
            errors.Add("Schedule:Warmup must be under 12 hours.");
        }

        if (settings.DrainLimit < TimeSpan.Zero)
        {
            errors.Add("Schedule:DrainLimit cannot be negative.");
        }

        if (Days(settings).Count == 0)
        {
            errors.Add("Schedule:Days names no day.");
        }

        return errors;
    }

    public static ScheduleReading Read(ScheduleSettings settings, DateTimeOffset utc)
    {
        settings ??= new ScheduleSettings();
        TimeZoneInfo zone;
        try
        {
            zone = Zone(settings);
        }
        catch (Exception)
        {
            zone = TimeZoneInfo.Local;
        }

        DateTimeOffset local = TimeZoneInfo.ConvertTime(utc, zone);
        if (!Enabled(settings) || Validate(settings).Count > 0)
        {
            return new ScheduleReading(
                SchedulePhase.AlwaysOn,
                local,
                null,
                null,
                null,
                Enabled(settings)
                    ? "Schedule is on but invalid, so the stream stays 24/7."
                    : "Schedule is off."
            );
        }

        HashSet<DayOfWeek> days = Days(settings);
        TimeSpan start = settings.Start;
        TimeSpan end = settings.End;
        TimeSpan warmup = settings.Warmup > TimeSpan.Zero ? settings.Warmup : TimeSpan.Zero;
        TimeSpan drain = settings.DrainLimit > TimeSpan.Zero ? settings.DrainLimit : TimeSpan.Zero;
        bool overnight = end <= start;

        if (
            TryWindow(
                local,
                zone,
                days,
                start,
                end,
                overnight,
                out DateTimeOffset windowStart,
                out DateTimeOffset windowEnd
            )
        )
        {
            return new ScheduleReading(
                SchedulePhase.Stream,
                local,
                windowStart,
                windowEnd,
                NextWarmup(local, zone, days, start, warmup),
                $"Stream window {windowStart:ddd HH:mm} to {windowEnd:ddd HH:mm}."
            );
        }

        DateTimeOffset? nextStart = NextWindowStart(local, zone, days, start);
        if (
            nextStart is DateTimeOffset warmupStart
            && local >= warmupStart - warmup
            && local < warmupStart
        )
        {
            return new ScheduleReading(
                SchedulePhase.Warmup,
                local,
                warmupStart,
                WindowEndFor(warmupStart, zone, end, overnight),
                warmupStart - warmup,
                $"Warmup until {warmupStart:ddd HH:mm}."
            );
        }

        DateTimeOffset? lastEnd = LastWindowEnd(local, zone, days, end, overnight);
        if (lastEnd is DateTimeOffset ended && local >= ended && local < ended + drain)
        {
            return new ScheduleReading(
                SchedulePhase.Drain,
                local,
                null,
                ended,
                NextWarmup(local, zone, days, start, warmup),
                $"Drain until {(ended + drain):ddd HH:mm}."
            );
        }

        DateTimeOffset? nextWarmup = NextWarmup(local, zone, days, start, warmup);
        return new ScheduleReading(
            SchedulePhase.Off,
            local,
            nextStart,
            nextStart is DateTimeOffset s ? WindowEndFor(s, zone, end, overnight) : null,
            nextWarmup,
            nextWarmup is DateTimeOffset wake
                ? $"Off until warmup {wake:ddd HH:mm}."
                : "Off: no next stream night."
        );
    }

    public static bool StreamOpen(ScheduleSettings settings, DateTimeOffset utc) =>
        Read(settings, utc).StreamOpen;

    public static bool AllowsPublish(ScheduleSettings settings, DateTimeOffset utc) =>
        StreamOpen(settings, utc);

    public static DateTimeOffset NextPublishAt(ScheduleSettings settings, DateTimeOffset utc)
    {
        ScheduleReading reading = Read(settings, utc);
        if (reading.StreamOpen)
        {
            return utc;
        }

        if (reading.WindowStart is DateTimeOffset start && start > utc)
        {
            return start;
        }

        return utc;
    }

    public static DateTimeOffset? NextWarmupAt(ScheduleSettings settings, DateTimeOffset utc)
    {
        if (!Enabled(settings) || Validate(settings).Count > 0)
        {
            return null;
        }

        TimeZoneInfo zone = Zone(settings);
        DateTimeOffset local = TimeZoneInfo.ConvertTime(utc, zone);
        TimeSpan warmup = settings.Warmup > TimeSpan.Zero ? settings.Warmup : TimeSpan.Zero;
        DateTimeOffset? wake = NextWarmup(local, zone, Days(settings), settings.Start, warmup);
        if (wake is DateTimeOffset at && at <= local)
        {
            DateTimeOffset? nextStart = NextWindowStart(
                local.AddMinutes(1),
                zone,
                Days(settings),
                settings.Start
            );
            return nextStart is DateTimeOffset start ? start - warmup : wake;
        }

        return wake;
    }

    private static HashSet<DayOfWeek> Days(ScheduleSettings settings)
    {
        IEnumerable<string> names = settings?.Days is { Count: > 0 } listed
            ? listed
            : ScheduleSettings.DefaultDays;
        var days = new HashSet<DayOfWeek>();
        foreach (string name in names)
        {
            if (Enum.TryParse(name?.Trim(), ignoreCase: true, out DayOfWeek day))
            {
                days.Add(day);
            }
        }

        return days;
    }

    private static bool TryWindow(
        DateTimeOffset local,
        TimeZoneInfo zone,
        HashSet<DayOfWeek> days,
        TimeSpan start,
        TimeSpan end,
        bool overnight,
        out DateTimeOffset windowStart,
        out DateTimeOffset windowEnd
    )
    {
        windowStart = default;
        windowEnd = default;
        TimeSpan tod = local.TimeOfDay;
        DateTime date = local.Date;

        if (!overnight)
        {
            if (days.Contains(local.DayOfWeek) && tod >= start && tod < end)
            {
                windowStart = At(zone, date, start);
                windowEnd = At(zone, date, end);
                return true;
            }

            return false;
        }

        if (tod >= start && days.Contains(local.DayOfWeek))
        {
            windowStart = At(zone, date, start);
            windowEnd = At(zone, date.AddDays(1), end);
            return true;
        }

        DateTime yesterday = date.AddDays(-1);
        if (tod < end && days.Contains(yesterday.DayOfWeek))
        {
            windowStart = At(zone, yesterday, start);
            windowEnd = At(zone, date, end);
            return true;
        }

        return false;
    }

    private static DateTimeOffset? NextWindowStart(
        DateTimeOffset local,
        TimeZoneInfo zone,
        HashSet<DayOfWeek> days,
        TimeSpan start
    )
    {
        for (int i = 0; i < 8; i++)
        {
            DateTime date = local.Date.AddDays(i);
            if (!days.Contains(date.DayOfWeek))
            {
                continue;
            }

            DateTimeOffset candidate = At(zone, date, start);
            if (candidate > local)
            {
                return candidate;
            }
        }

        return null;
    }

    private static DateTimeOffset? LastWindowEnd(
        DateTimeOffset local,
        TimeZoneInfo zone,
        HashSet<DayOfWeek> days,
        TimeSpan end,
        bool overnight
    )
    {
        for (int back = 0; back < 8; back++)
        {
            DateTime startDay = local.Date.AddDays(-back);
            if (!days.Contains(startDay.DayOfWeek))
            {
                continue;
            }

            DateTimeOffset ended = overnight
                ? At(zone, startDay.AddDays(1), end)
                : At(zone, startDay, end);
            if (ended <= local)
            {
                return ended;
            }
        }

        return null;
    }

    private static DateTimeOffset? NextWarmup(
        DateTimeOffset local,
        TimeZoneInfo zone,
        HashSet<DayOfWeek> days,
        TimeSpan start,
        TimeSpan warmup
    )
    {
        DateTimeOffset? nextStart = NextWindowStart(local, zone, days, start);
        return nextStart is DateTimeOffset startAt ? startAt - warmup : null;
    }

    private static DateTimeOffset WindowEndFor(
        DateTimeOffset windowStart,
        TimeZoneInfo zone,
        TimeSpan end,
        bool overnight
    ) => overnight ? At(zone, windowStart.Date.AddDays(1), end) : At(zone, windowStart.Date, end);

    private static DateTimeOffset At(TimeZoneInfo zone, DateTime date, TimeSpan time)
    {
        DateTime unspecified = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, zone.GetUtcOffset(unspecified));
    }
}
