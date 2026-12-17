using System;
using System.Collections.Generic;
using System.Linq;

namespace HeroesReplay.Core.Doctor;

/// <summary>One <c>doctor</c> check: <c>ok</c>, <c>warn</c> (AMBER) or <c>fail</c> (RED).</summary>
public sealed record DoctorCheck(
    string Area,
    string Name,
    string Code,
    string Status,
    string Summary,
    string Evidence = null
)
{
    public const string Ok = "ok";
    public const string Warn = "warn";
    public const string Fail = "fail";
}

/// <summary>The numbers a person reads first, from the checks' sources.</summary>
public sealed record DoctorMetrics
{
    public double? CommitPercent { get; init; }
    public int? SpectateSessions { get; init; }
    public int? FailedSessions { get; init; }
    public int? Downloads { get; init; }
    public int? Uploads { get; init; }
    public double? DiskFreeGigabytes { get; init; }
    public double? UptimeHours { get; init; }
    public double? DroppedFramesPercent { get; init; }
    public string StreamState { get; init; }
    public int? RolesReady { get; init; }
    public int? RolesExpected { get; init; }
}

/// <summary>
/// <c>heroesreplay doctor</c>'s details (#634): the verdict (GREEN, AMBER, RED), each check, and
/// the headline numbers. <see cref="WindowHours"/> is how far back throughput and the logs go.
/// </summary>
public sealed record DoctorReport
{
    public const string Green = "GREEN";
    public const string Amber = "AMBER";
    public const string Red = "RED";

    public string Verdict { get; init; }
    public DateTimeOffset CheckedAt { get; init; }
    public string Machine { get; init; }
    public string Version { get; init; }
    public double WindowHours { get; init; }
    public double ElapsedSeconds { get; init; }
    public DoctorMetrics Metrics { get; init; } = new();
    public IReadOnlyList<DoctorCheck> Checks { get; init; } = [];
    public IReadOnlyList<RoleLogSummary> Logs { get; init; } = [];

    /// <summary>RED when a check failed, AMBER when one warned, else GREEN.</summary>
    public static string VerdictOf(IEnumerable<DoctorCheck> checks)
    {
        List<DoctorCheck> all = checks?.ToList() ?? [];
        return all.Any(check => check.Status == DoctorCheck.Fail) ? Red
            : all.Any(check => check.Status == DoctorCheck.Warn) ? Amber
            : Green;
    }

    /// <summary>0 for GREEN, 1 for AMBER, 2 for RED.</summary>
    public static int ExitCodeOf(string verdict) =>
        verdict switch
        {
            Green => 0,
            Amber => 1,
            _ => 2,
        };
}
