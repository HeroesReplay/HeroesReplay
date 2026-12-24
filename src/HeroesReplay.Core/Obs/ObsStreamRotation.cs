using System;

namespace HeroesReplay.Core.Obs;

/// <summary>
/// Twitch ends a broadcast at 48 hours (#654). OBS keeps the RTMP socket open and sends into a
/// broadcast that is no longer on air, so every OBS read still says live: on 2026-12-19 production
/// was off Twitch for 4.5 hours that way, and the archive before it was cut at 47h59m47s too. A
/// live output that has run <c>OBS:StreamRotateAfter</c> is stopped and started again between
/// replays (the spectator's scene is not the game scene); one that reaches
/// <c>OBS:StreamRotateBy</c> is restarted whatever is on air, since a short cut mid-match is
/// better than hours offline.
/// </summary>
internal static class ObsStreamRotation
{
    /// <summary>The cause code of a planned restart before Twitch's 48-hour cap.</summary>
    public const string Code = ObsStreamHealth.RotateCode;

    public static readonly TimeSpan DefaultRotateAfter = TimeSpan.FromHours(46);
    public static readonly TimeSpan DefaultRotateBy = TimeSpan.FromHours(47.5);

    /// <summary>
    /// True when the live output in <paramref name="health"/> is due its restart.
    /// <paramref name="gameSceneWanted"/> is whether the spectator wants the game scene on air (a
    /// match). A zero or negative threshold is off. An output whose duration OBS did not report
    /// is never due.
    /// </summary>
    public static bool Due(ObsStreamHealth health, OBSSettings settings, bool gameSceneWanted)
    {
        if (health?.IsLive != true || health.OutputDuration is not TimeSpan running)
        {
            return false;
        }

        TimeSpan by = settings?.StreamRotateBy ?? DefaultRotateBy;
        if (by > TimeSpan.Zero && running >= by)
        {
            return true;
        }

        TimeSpan after = settings?.StreamRotateAfter ?? DefaultRotateAfter;
        return after > TimeSpan.Zero && running >= after && !gameSceneWanted;
    }
}
