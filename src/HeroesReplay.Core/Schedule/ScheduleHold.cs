using System;
using HeroesReplay.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace HeroesReplay.Core.Schedule;

/// <summary>
/// Spectate's side of the broadcast schedule. Outside the stream window no replay loads.
/// After the drain, when <c>Schedule:Power</c> is Sleep or Hibernate, spectate hands the
/// machine to <c>services schedule-sleep</c>.
/// </summary>
public sealed class ScheduleHold
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    private readonly ILogger logger;
    private readonly AppSettings settings;
    private readonly Func<DateTimeOffset> now;
    private readonly Func<bool> supervised;
    private readonly Action<string> startHelper;
    private readonly Action requestStop;

    public ScheduleHold(ILogger<ScheduleHold> logger, AppSettings settings)
        : this(
            logger,
            settings,
            () => DateTimeOffset.UtcNow,
            () => ServiceHost.ServiceSupervisorFile.IsRunning(),
            StartHelper,
            () => ServiceHost.ServiceStopFile.Request()
        ) { }

    internal ScheduleHold(
        ILogger logger,
        AppSettings settings,
        Func<DateTimeOffset> now,
        Func<bool> supervised,
        Action<string> startHelper,
        Action requestStop
    )
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.now = now ?? throw new ArgumentNullException(nameof(now));
        this.supervised = supervised ?? throw new ArgumentNullException(nameof(supervised));
        this.startHelper = startHelper ?? throw new ArgumentNullException(nameof(startHelper));
        this.requestStop = requestStop ?? throw new ArgumentNullException(nameof(requestStop));
    }

    public ScheduleReading Read() => BroadcastSchedule.Read(settings.Schedule, now());

    public bool StreamOpen() => Read().StreamOpen;

    /// <summary>True when spectate should not load a replay.</summary>
    public bool Holds()
    {
        ScheduleReading reading = Read();
        return BroadcastSchedule.Enabled(settings.Schedule) && !reading.StreamOpen;
    }

    /// <summary>
    /// True when the drain is over and the machine should sleep. A supervisor must be running
    /// so the wake task can start the stack again.
    /// </summary>
    public bool SleepDue()
    {
        if (!BroadcastSchedule.Enabled(settings.Schedule))
        {
            return false;
        }

        ScheduleSettings schedule = settings.Schedule ?? new ScheduleSettings();
        if (schedule.Power is not (SchedulePowerMode.Sleep or SchedulePowerMode.Hibernate))
        {
            return false;
        }

        ScheduleReading reading = Read();
        return reading.Phase == SchedulePhase.Off && supervised();
    }

    public bool HandOffSleep()
    {
        if (!SleepDue())
        {
            return false;
        }

        try
        {
            startHelper("services schedule-sleep --after-pid " + Environment.ProcessId);
        }
        catch (Exception e)
        {
            logger.LogWarning(
                e,
                "The broadcast schedule is off, but `services schedule-sleep` did not start. Spectate holds and tries again."
            );
            return false;
        }

        requestStop();
        logger.LogWarning(
            "The broadcast schedule is off. Spectate stops; `services schedule-sleep` drains, arms the wake timer, and puts the machine to {Power}.",
            settings.Schedule.Power
        );
        return true;
    }

    private static void StartHelper(string arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo
        {
            FileName = Environment.ProcessPath,
            Arguments = arguments,
            UseShellExecute = true,
        };
        System.Diagnostics.Process.Start(start);
    }
}
