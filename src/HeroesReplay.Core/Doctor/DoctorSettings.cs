using System;
using System.Collections.Generic;

namespace HeroesReplay.Core.Doctor;

/// <summary>
/// What <c>heroesreplay doctor</c> (#634) calls unhealthy, bound from the <c>Doctor</c> section.
/// The defaults are the baseline the daily production check measured on DESKTOP-8SJEK72 on
/// 2026-12-17 (v1.2.1, skill <c>prod-health-check</c>, Judge).
/// </summary>
public sealed class DoctorSettings
{
    public const string SectionName = "Doctor";

    /// <summary>How far back throughput, the role logs and the Windows events are read.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// How far back the log scan looks for a loop: the same message for the same id over
    /// <see cref="LoopMinSpan"/>. Longer than <see cref="Window"/>, so a day-long loop shows.
    /// </summary>
    public TimeSpan LoopLookback { get; set; } = TimeSpan.FromHours(48);

    /// <summary>A message for one id repeating over at least this long is a loop (AMBER).</summary>
    public TimeSpan LoopMinSpan { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// A loop needs at least this many lines: the YouTube loop of #633 wrote one every pass,
    /// hundreds a day, while a replay played again on another day writes a handful.
    /// </summary>
    public int LoopMinCount { get; set; } = 10;

    /// <summary>
    /// Log categories, by prefix, never keyed as a loop (#656). A library's request and IRC
    /// trace names the channel's constant broadcaster and bot user ids on every line, so a
    /// twitch role that ran a day looked like a loop. A loop is HeroesReplay repeating itself.
    /// </summary>
    public List<string> LoopIgnoreCategories { get; set; }

    /// <summary>The longest a whole run may take; each slow read gets a share of it.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The read-only OBS inspection and the GitHub release read each get this long.</summary>
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary><c>status.json</c> older than this is RED while spectate is expected.</summary>
    public TimeSpan StatusMaxAge { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary><c>supervisor.json</c> older than this is RED.</summary>
    public TimeSpan SupervisorMaxAge { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>A stream hold is AMBER, and RED once it is this old.</summary>
    public TimeSpan StreamHoldMaxAge { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Stream dropped frames above this share (percent) are RED.</summary>
    public double DroppedFramesPercent { get; set; } = 0.5;

    /// <summary>No new replay in <c>Data\Standard</c> for this long is RED.</summary>
    public TimeSpan DownloadMaxAge { get; set; } = TimeSpan.FromHours(3);

    /// <summary>Fewer spectate sessions than this in <see cref="Window"/> is RED.</summary>
    public int MinSpectateSessions { get; set; } = 30;

    /// <summary>More failed sessions in a row than this is RED.</summary>
    public int MaxFailedSessionsInRow { get; set; } = 3;

    /// <summary>Session outcomes that played a match.</summary>
    public List<string> SuccessfulOutcomes { get; set; }

    /// <summary>Session outcomes that count as a failed session.</summary>
    public List<string> FailedOutcomes { get; set; }

    /// <summary>No YouTube upload for this long is RED.</summary>
    public TimeSpan UploadMaxAge { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Commit charge at or above this percent is AMBER.</summary>
    public double CommitWarnPercent { get; set; } = 85;

    /// <summary>Commit charge at or above this percent is RED.</summary>
    public double CommitFailPercent { get; set; } = 95;

    /// <summary>A process outside HeroesReplay holding more private bytes than this is RED.</summary>
    public long ForeignProcessMegabytes { get; set; } = 4096;

    /// <summary>The processes the stack owns, never "outside" (no extension, any case).</summary>
    public List<string> StackProcesses { get; set; }

    /// <summary>A fixed volume with less free space than this is RED.</summary>
    public double DiskFreeGigabytes { get; set; } = 8;

    /// <summary>Uptime over this is AMBER.</summary>
    public TimeSpan UptimeWarn { get; set; } = TimeSpan.FromDays(30);

    /// <summary>A connected wired adapter slower than this (Mbps) is AMBER.</summary>
    public long LinkSpeedMbps { get; set; } = 1000;

    /// <summary>A newer release not installed this long after it was published is RED.</summary>
    public TimeSpan ReleaseGrace { get; set; } = TimeSpan.FromHours(24);

    /// <summary>More Battle.net <c>Agent.exe</c> than this is RED.</summary>
    public int MaxBattleNetAgents { get; set; } = 5;

    /// <summary>More Heroes of the Storm clients than this is RED.</summary>
    public int MaxHeroesClients { get; set; } = 1;

    /// <summary>
    /// The WRN lines a role writes on a normal day. More than <see cref="WarningBaselineFactor"/>
    /// times this in <see cref="Window"/> is AMBER.
    /// </summary>
    public Dictionary<string, int> WarningBaselines { get; set; }

    public double WarningBaselineFactor { get; set; } = 3;

    /// <summary>
    /// Text that makes a log line a supervisor or watchdog event (a restart, an adoption, an
    /// untracked kill, an OBS watchdog restart): any one in <see cref="Window"/> is RED.
    /// </summary>
    public List<string> EventMarkers { get; set; }

    /// <summary>ERR or CRT lines containing any of these are known and do not count.</summary>
    public List<string> KnownErrors { get; set; }

    /// <summary>How many repeated messages each role lists.</summary>
    public int TopMessages { get; set; } = 5;

    public static readonly IReadOnlyList<string> DefaultSuccessfulOutcomes =
    [
        "VerifiedCompleted",
        "AwardScreen",
    ];

    public static readonly IReadOnlyList<string> DefaultFailedOutcomes =
    [
        "ClientCrashed",
        "ClientHung",
        "LoadTimedOut",
        "MatchStalled",
        "Error",
    ];

    public static readonly IReadOnlyList<string> DefaultStackProcesses =
    [
        "heroesreplay",
        "obs64",
        "HeroesOfTheStorm_x64",
        "HeroesSwitcher_x64",
        "aspire-managed",
    ];

    public static readonly IReadOnlyDictionary<string, int> DefaultWarningBaselines =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["supervisor"] = 40,
            ["download"] = 15,
            ["twitch"] = 5,
            ["spectate"] = 10,
            ["youtube"] = 10,
        };

    public static readonly IReadOnlyList<string> DefaultLoopIgnoreCategories =
    [
        "TwitchLib",
        "System.",
        "Microsoft.",
    ];

    public static readonly IReadOnlyList<string> DefaultEventMarkers =
    [
        "[service.restart_budget_exhausted]",
        "[service.untracked_role_killed]",
        "[service.role_adopted]",
        "runtime_serviced",
        "[spectate.launch_stalled]",
        "[obs.process_missing]",
        "[obs.websocket_hung]",
        "[obs.watchdog_exhausted]",
    ];

    public IReadOnlyList<string> Successful => Or(SuccessfulOutcomes, DefaultSuccessfulOutcomes);

    public IReadOnlyList<string> Failed => Or(FailedOutcomes, DefaultFailedOutcomes);

    public IReadOnlyList<string> Stack => Or(StackProcesses, DefaultStackProcesses);

    public IReadOnlyList<string> Markers => Or(EventMarkers, DefaultEventMarkers);

    public IReadOnlyList<string> LoopIgnored =>
        Or(LoopIgnoreCategories, DefaultLoopIgnoreCategories);

    public IReadOnlyList<string> Known => KnownErrors ?? (IReadOnlyList<string>)[];

    public int BaselineFor(string role) =>
        WarningBaselines != null
        && WarningBaselines.TryGetValue(role ?? string.Empty, out int configured)
            ? configured
        : DefaultWarningBaselines.TryGetValue(role ?? string.Empty, out int baseline) ? baseline
        : 0;

    private static IReadOnlyList<string> Or(
        List<string> configured,
        IReadOnlyList<string> fallback
    ) => configured is { Count: > 0 } ? configured : fallback;
}
