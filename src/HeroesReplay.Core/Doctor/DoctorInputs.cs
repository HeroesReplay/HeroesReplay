using System;
using System.Collections.Generic;
using HeroesReplay.Core.Obs.Inspection;
using HeroesReplay.Core.SelfUpdate;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.Status;
using HeroesReplay.Core.YouTube.Quota;

namespace HeroesReplay.Core.Doctor;

/// <summary>
/// One <c>check &lt;target&gt;</c> result as <c>doctor</c> reads it: its status (ok, warn, fail),
/// stable code and detail, secrets already masked by the check.
/// </summary>
public sealed record DoctorCheckResult(string Name, string Status, string Code, string Detail);

/// <summary>
/// Everything one <c>doctor</c> run read, before it is judged. Each source is null when it could
/// not be read, with the reason in <see cref="Unread"/>; <see cref="DoctorJudge"/> never reads
/// anything itself, so a test builds this by hand.
/// </summary>
public sealed record DoctorInputs
{
    public DateTimeOffset Now { get; init; }
    public string Environment { get; init; }

    /// <summary><c>services status</c>: roles, heartbeats, budgets, cause codes, supervisor, machine.</summary>
    public ServiceStatusReport Services { get; init; }

    /// <summary><c>check connectivity</c>, <c>storage</c>, <c>autostart</c>, <c>ffmpeg</c>, <c>runtime</c>, <c>config</c>.</summary>
    public IReadOnlyList<DoctorCheckResult> ChecksRun { get; init; } = [];

    /// <summary><c>status.json</c> as spectate last wrote it, or null without one.</summary>
    public SpectatorStatus Status { get; init; }

    /// <summary>The stream arm and <c>OBS:StreamingEnabled</c> (<c>obs status</c>).</summary>
    public ObsStreamArmInfo Arm { get; init; }

    /// <summary>The read-only <c>obs inspect</c>; null when it was not run.</summary>
    public ObsInspection Obs { get; init; }

    /// <summary><c>update check</c>.</summary>
    public ReleaseCheckResult Release { get; init; }

    /// <summary>Tags on <c>updates\skipped-releases.txt</c>.</summary>
    public IReadOnlyCollection<string> SkippedReleases { get; init; } = [];

    public ReleaseLogActivity ReleaseLogs { get; init; }

    /// <summary>The machine snapshot with every process's private bytes (<c>MachineHealthProbe</c>).</summary>
    public MachineHealthSnapshot Processes { get; init; }

    public WindowsHealthSnapshot Windows { get; init; }

    public IReadOnlyList<RoleLogSummary> Logs { get; init; } = [];

    /// <summary><c>Data\Standard</c>.</summary>
    public ReplayFolderActivity Downloads { get; init; }

    /// <summary>
    /// <c>ClientUpdateWatch.Warning</c>: a Heroes build Battle.net has not installed for hours
    /// (#486), or null.
    /// </summary>
    public string ClientUpdate { get; init; }

    public YouTubeQuotaDay Quota { get; init; }
    public int? UploadRetries { get; init; }
    public IReadOnlyDictionary<string, string> Publication { get; init; } =
        new Dictionary<string, string>();

    /// <summary>Twitch requests waiting in <c>Data\requests.json</c>; null when unreadable.</summary>
    public int? RequestsWaiting { get; init; }

    /// <summary>Requests given up in the window (<c>failed-requests.json</c>).</summary>
    public int? RequestsFailed { get; init; }

    /// <summary>The sources that could not be read, and why.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}
