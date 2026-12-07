using System;

namespace HeroesReplay.Core.ServiceHost.Refresh;

/// <summary>
/// The scheduled stack refresh (<c>StackRefresh</c> section): about once a
/// <see cref="Interval"/>, between replays, spectate hands the machine to
/// <c>services refresh</c>, which stops the stack, closes OBS (and the Aspire dashboard), can
/// update OBS through an elevated task, and starts everything again, so long-running software
/// that leaks gets a fresh process. Off by default; on in prod.
/// </summary>
public sealed class StackRefreshSettings
{
    public const string SectionName = "StackRefresh";
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromDays(30);
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromDays(1);
    public static readonly TimeSpan DefaultObsUpdateTimeout = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DefaultSpectateExitWait = TimeSpan.FromMinutes(3);
    public const string DefaultObsUpdateTaskName = "HeroesReplay-obs-update";

    public bool Enabled { get; set; }

    /// <summary>How long since the last refresh (or since OBS started) before the next one.</summary>
    public TimeSpan Interval { get; set; } = DefaultInterval;

    /// <summary>After a refresh that did not finish cleanly, how long before it is tried again.</summary>
    public TimeSpan RetryAfter { get; set; } = DefaultRetryAfter;

    /// <summary>Close OBS (its stream and recording stopped first) and let spectate start it again.</summary>
    public bool RestartObs { get; set; } = true;

    /// <summary>Stop the Aspire dashboard; the supervisor's dashboard watchdog starts it again.</summary>
    public bool RestartDashboard { get; set; } = true;

    /// <summary>
    /// The elevated scheduled task that updates OBS while it is closed
    /// (<c>services install-obs-update-task</c>, run once as administrator). Empty: OBS is not
    /// updated. Only run when <see cref="RestartObs"/> closed OBS.
    /// </summary>
    public string ObsUpdateTask { get; set; } = string.Empty;

    /// <summary>How long the refresh waits for the OBS update task before it starts the stack anyway.</summary>
    public TimeSpan ObsUpdateTimeout { get; set; } = DefaultObsUpdateTimeout;

    /// <summary>How long the refresh waits for the spectate that handed off to exit.</summary>
    public TimeSpan SpectateExitWait { get; set; } = DefaultSpectateExitWait;
}
