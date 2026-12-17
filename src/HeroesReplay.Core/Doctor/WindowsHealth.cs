using System;
using System.Collections.Generic;

namespace HeroesReplay.Core.Doctor;

/// <summary>One fixed volume's space.</summary>
public sealed record WindowsVolume(string Name, double FreeGigabytes, double TotalGigabytes);

/// <summary>One network adapter that is up, with its link speed and the packets it dropped.</summary>
public sealed record WindowsAdapter(
    string Name,
    string Kind,
    long SpeedMbps,
    long ReceiveDiscards,
    long ReceiveErrors,
    long SendDiscards,
    long SendErrors
);

/// <summary>One Windows event: the log, its id, its source, when, and the first line of its text.</summary>
public sealed record WindowsEvent(
    string Log,
    int Id,
    string Provider,
    DateTimeOffset At,
    string Message
);

/// <summary>
/// What <c>doctor</c> reads from Windows (#634), all read-only: uptime, a pending reboot, the
/// fixed volumes, the network adapters, and the System and Application events in the window that
/// matter (restarts, unexpected shutdowns, bug checks, application crashes). A read that failed is
/// named in <see cref="Unreadable"/>, and its fields stay empty.
/// </summary>
public sealed record WindowsHealthSnapshot
{
    public TimeSpan? Uptime { get; init; }
    public IReadOnlyList<string> RebootPending { get; init; } = [];
    public IReadOnlyList<WindowsVolume> Volumes { get; init; } = [];
    public IReadOnlyList<WindowsAdapter> Adapters { get; init; } = [];
    public IReadOnlyList<WindowsEvent> Events { get; init; } = [];
    public IReadOnlyList<string> Unreadable { get; init; } = [];
}

/// <summary>The Windows reads behind <c>doctor</c>. Tests replace it; it never changes anything.</summary>
public interface IWindowsHealthSource
{
    WindowsHealthSnapshot Read(DateTimeOffset since, TimeSpan timeout);
}

/// <summary>Which event ids <c>doctor</c> reads and what each means.</summary>
public static class WindowsEvents
{
    public const string System = "System";
    public const string Application = "Application";

    /// <summary>A planned restart or shutdown (User32): who asked and why.</summary>
    public const int PlannedShutdown = 1074;

    /// <summary>The previous shutdown was unexpected (EventLog).</summary>
    public const int UnexpectedShutdown = 6008;

    /// <summary>The system rebooted without shutting down cleanly (Kernel-Power).</summary>
    public const int KernelPower = 41;

    /// <summary>A bug check (BugCheck), or Windows Error Reporting in the Application log.</summary>
    public const int BugCheckOrReport = 1001;

    /// <summary>Application Error: a process crashed.</summary>
    public const int ApplicationError = 1000;

    /// <summary>Application Hang.</summary>
    public const int ApplicationHang = 1002;

    /// <summary>.NET Runtime: an unhandled exception ended a process.</summary>
    public const int DotnetRuntime = 1026;

    public static readonly IReadOnlyList<int> SystemIds =
    [
        PlannedShutdown,
        UnexpectedShutdown,
        KernelPower,
        BugCheckOrReport,
    ];

    public static readonly IReadOnlyList<int> ApplicationIds =
    [
        ApplicationError,
        BugCheckOrReport,
        ApplicationHang,
        DotnetRuntime,
    ];

    /// <summary>The processes whose crash in the Application log matters.</summary>
    public static readonly IReadOnlyList<string> WatchedImages =
    [
        "heroesreplay",
        "obs64",
        "HeroesOfTheStorm_x64",
        "HeroesSwitcher_x64",
    ];
}
