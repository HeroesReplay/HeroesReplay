using System;
using System.Collections.Generic;

namespace HeroesReplay.Core.Schedule;

/// <summary>
/// When the stream, publication, and (optionally) the machine itself run (#662).
/// Off by default. Production turns it on: every evening, 18:00 to 02:00.
/// A night is named by the day it starts, so Sunday 18:00 runs into Monday 02:00.
/// </summary>
public class ScheduleSettings
{
    public const string SectionName = "Schedule";

    public static readonly TimeSpan DefaultStart = TimeSpan.FromHours(18);
    public static readonly TimeSpan DefaultEnd = TimeSpan.FromHours(2);
    public static readonly TimeSpan DefaultWarmup = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan DefaultDrainLimit = TimeSpan.FromMinutes(90);

    public static readonly string[] DefaultDays =
    {
        "Monday",
        "Tuesday",
        "Wednesday",
        "Thursday",
        "Friday",
        "Saturday",
        "Sunday",
    };

    /// <summary>False: the stream and publication stay 24/7, and the machine is not slept.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Windows time zone id. Empty uses the machine's local zone
    /// (<c>GMT Standard Time</c> on the stream PC).
    /// </summary>
    public string TimeZone { get; set; } = "";

    /// <summary>Days a stream night starts. Empty uses <see cref="DefaultDays"/>.</summary>
    public IList<string> Days { get; set; } = new List<string>(DefaultDays);

    /// <summary>Local time the stream window opens.</summary>
    public TimeSpan Start { get; set; } = DefaultStart;

    /// <summary>Local time the stream window closes. Before <see cref="Start"/> means overnight.</summary>
    public TimeSpan End { get; set; } = DefaultEnd;

    /// <summary>How long before <see cref="Start"/> the machine wakes and the stack starts.</summary>
    public TimeSpan Warmup { get; set; } = DefaultWarmup;

    /// <summary>
    /// After <see cref="End"/>, how long uploads may drain before the machine sleeps.
    /// A match already on screen still finishes first.
    /// </summary>
    public TimeSpan DrainLimit { get; set; } = DefaultDrainLimit;

    /// <summary>None, Sleep, or Hibernate. Sleep and Hibernate refuse unless the wake task is armed.</summary>
    public SchedulePowerMode Power { get; set; } = SchedulePowerMode.None;
}
