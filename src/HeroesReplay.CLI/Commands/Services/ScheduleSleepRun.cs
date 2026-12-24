using System;
using HeroesReplay.Core.Schedule;

namespace HeroesReplay.CLI.Commands.Services;

/// <summary>
/// <c>services schedule-sleep</c>: after the stream window, stop the stack, arm the wake
/// task, then sleep or hibernate. Never sleeps unless the wake task is registered.
/// </summary>
public sealed class ScheduleSleepRun
{
    public ScheduleSettings Settings { get; init; } = new();
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    public Func<int, TimeSpan, bool> WaitForExit { get; init; }
    public Func<ServiceMachineShutdownResult> StopStackAndObs { get; init; }
    public Func<DateTimeOffset, bool> ArmWake { get; init; }
    public Func<SchedulePowerMode, bool> Sleep { get; init; }
    public Action<string> Write { get; init; } = Console.WriteLine;

    public int Run(int afterPid)
    {
        if (afterPid > 0)
        {
            bool exited = WaitForExit?.Invoke(afterPid, TimeSpan.FromMinutes(3)) ?? true;
            Write(
                exited
                    ? $"Spectate pid {afterPid} exited."
                    : $"Spectate pid {afterPid} is still running. services stop stops it."
            );
        }

        ServiceMachineShutdownResult stopped = StopStackAndObs?.Invoke();
        if (stopped != null && stopped.ExitCode != 0)
        {
            Write("The stack did not close cleanly. The machine stays awake.");
            return 1;
        }

        if (Settings.Power is not (SchedulePowerMode.Sleep or SchedulePowerMode.Hibernate))
        {
            Write("Schedule:Power is None. The machine stays awake.");
            return 0;
        }

        DateTimeOffset? wake = BroadcastSchedule.NextWarmupAt(Settings, Now());
        if (wake is not DateTimeOffset wakeAt)
        {
            Write("No next warmup is scheduled. The machine stays awake.");
            return 1;
        }

        if (ArmWake?.Invoke(wakeAt) != true)
        {
            Write($"The wake task could not be armed for {wakeAt:u}. The machine stays awake.");
            return 1;
        }

        Write($"Wake armed for {wakeAt:u}. Putting the machine to {Settings.Power}.");
        return Sleep?.Invoke(Settings.Power) == true ? 0 : 1;
    }
}
