using System;

namespace HeroesReplay.Core.Obs;

/// <summary>Whether Twitch shows the channel live: true, false, or null when it could not be asked.</summary>
public interface ITwitchStreamProbe
{
    /// <summary>Never throws: a failed or refused request is null.</summary>
    bool? IsLive();
}

/// <summary>
/// Compares what OBS says with what Twitch shows (#654). OBS's own reads cannot see a broadcast
/// Twitch ended while the RTMP socket stays open; Twitch can. While OBS reports the stream live,
/// Twitch is asked at most once per <c>OBS:TwitchLiveCheckInterval</c>. When it has said offline
/// for <c>OBS:TwitchOfflineAfter</c>, and the output has been live that long (Twitch takes a
/// moment to show a new broadcast), the stream is due a restart. An answer that could not be read
/// changes nothing. Not thread-safe: the watchdog's tick is the only caller.
/// </summary>
internal sealed class TwitchLiveWatch
{
    /// <summary>The cause code of a restart because Twitch shows the channel offline.</summary>
    public const string Code = ObsStreamHealth.NotOnTwitchCode;

    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DefaultOfflineAfter = TimeSpan.FromMinutes(5);

    private readonly ITwitchStreamProbe probe;
    private readonly TimeSpan interval;
    private readonly TimeSpan offlineAfter;
    private DateTimeOffset? askedAt;

    public TwitchLiveWatch(ITwitchStreamProbe probe, TimeSpan interval, TimeSpan offlineAfter)
    {
        this.probe = probe ?? throw new ArgumentNullException(nameof(probe));
        this.interval = interval > TimeSpan.Zero ? interval : DefaultInterval;
        this.offlineAfter = offlineAfter > TimeSpan.Zero ? offlineAfter : DefaultOfflineAfter;
    }

    public TimeSpan OfflineAfter => offlineAfter;

    /// <summary>The last answer Twitch gave; null before one, or after <see cref="Reset"/>.</summary>
    public bool? TwitchLive { get; private set; }

    /// <summary>Since when Twitch has said offline while OBS said live; null otherwise.</summary>
    public DateTimeOffset? OfflineSince { get; private set; }

    /// <summary>
    /// One watchdog tick with OBS's health. True when the stream is due a restart. Anything but a
    /// live output starts the watch over.
    /// </summary>
    public bool Observe(ObsStreamHealth health, DateTimeOffset now)
    {
        if (health?.IsLive != true)
        {
            Reset();
            return false;
        }

        if (askedAt is not DateTimeOffset asked || now - asked >= interval)
        {
            askedAt = now;
            bool? live = probe.IsLive();
            if (live == true)
            {
                OfflineSince = null;
            }
            else if (live == false)
            {
                OfflineSince ??= now;
            }

            if (live != null)
            {
                TwitchLive = live;
            }
        }

        return OfflineSince is DateTimeOffset since
            && now - since >= offlineAfter
            && (health.OutputDuration is not TimeSpan running || running >= offlineAfter);
    }

    /// <summary>A new output, or none: the next live output is watched from scratch.</summary>
    public void Reset()
    {
        askedAt = null;
        OfflineSince = null;
        TwitchLive = null;
    }
}
