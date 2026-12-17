using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HeroesReplay.Core.ServiceHost;

/// <summary>One process's private bytes (its commit charge) and working set.</summary>
public sealed record MachineProcessMemory
{
    public string Name { get; init; }
    public int Pid { get; init; }
    public long PrivateMegabytes { get; init; }
    public long WorkingSetMegabytes { get; init; }
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>The process's open handles, from the system process list (#550).</summary>
    public int Handles { get; init; }
}

/// <summary>What <see cref="MachineHealthProbe"/> read. Byte counts are zero when unreadable.</summary>
public sealed record MachineHealthSnapshot
{
    public long PhysicalTotalBytes { get; init; }
    public long PhysicalAvailableBytes { get; init; }
    public long CommitBytes { get; init; }
    public long CommitLimitBytes { get; init; }

    /// <summary>The kernel's paged and non-paged pools, which no process's private bytes hold (#550).</summary>
    public long KernelPagedBytes { get; init; }
    public long KernelNonpagedBytes { get; init; }
    public int AgentProcesses { get; init; }
    public int ConhostProcesses { get; init; }
    public int HeroesProcesses { get; init; }

    /// <summary>The <see cref="MachineHealthSettings.Watched"/> processes.</summary>
    public IReadOnlyList<MachineProcessMemory> Processes { get; init; } =
        Array.Empty<MachineProcessMemory>();

    /// <summary>
    /// Every process the probe read, whoever owns it. <see cref="MachineHealth.Evaluate"/> picks
    /// the top consumers from it.
    /// </summary>
    public IReadOnlyList<MachineProcessMemory> AllProcesses { get; init; } =
        Array.Empty<MachineProcessMemory>();
}

/// <summary>
/// The <c>machine</c> section of <c>services status</c>: memory, commit charge, and the process
/// counts that leak (#251), with a warning for each value above its limit.
/// </summary>
public sealed record MachineHealthReport
{
    /// <summary>False when any value is above its limit.</summary>
    public bool Ok { get; init; }
    public long PhysicalTotalMegabytes { get; init; }
    public long PhysicalUsedMegabytes { get; init; }
    public double PhysicalUsedPercent { get; init; }
    public long CommitMegabytes { get; init; }
    public long CommitLimitMegabytes { get; init; }
    public double CommitPercent { get; init; }
    public int AgentProcesses { get; init; }
    public int ConhostProcesses { get; init; }
    public int HeroesProcesses { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public IReadOnlyList<MachineProcessMemory> Processes { get; init; } =
        Array.Empty<MachineProcessMemory>();

    /// <summary>
    /// Only while physical memory or commit is above its limit: the processes that hold the most
    /// private bytes (commit), whoever owns them, largest first (#399). Empty otherwise. Report
    /// only: nothing reads it to stop or change a process.
    /// </summary>
    public IReadOnlyList<MachineProcessMemory> TopConsumers { get; init; } =
        Array.Empty<MachineProcessMemory>();

    /// <summary>
    /// Only while commit is above its limit: where the commit is (#550). Production ran for weeks
    /// at 90%+ with about 14 GB of commit no process's private bytes held. Null otherwise.
    /// </summary>
    public MachineCommitBreakdown CommitBreakdown { get; init; }

    /// <summary>
    /// Only while commit is above its limit: the processes with the most open handles, most first
    /// (#550: audiodg reached 103,000 on the stream PC). Report only.
    /// </summary>
    public IReadOnlyList<MachineProcessMemory> TopHandles { get; init; } =
        Array.Empty<MachineProcessMemory>();
}

/// <summary>
/// The commit charge split into what the probe can name: every process's private bytes, the
/// kernel's paged and non-paged pools, and the rest (pagefile-backed sections, shared GPU memory,
/// drivers), which no per-process figure shows.
/// </summary>
public sealed record MachineCommitBreakdown
{
    public long ProcessPrivateMegabytes { get; init; }
    public long KernelPagedMegabytes { get; init; }
    public long KernelNonpagedMegabytes { get; init; }
    public long UnattributedMegabytes { get; init; }
}

public static class MachineHealth
{
    private const long Megabyte = 1024 * 1024;

    public static MachineHealthReport Evaluate(
        MachineHealthSnapshot snapshot,
        MachineHealthSettings settings
    )
    {
        snapshot ??= new MachineHealthSnapshot();
        settings ??= new MachineHealthSettings();
        long physicalUsed = Math.Max(
            0,
            snapshot.PhysicalTotalBytes - snapshot.PhysicalAvailableBytes
        );
        double physicalPercent = Percent(physicalUsed, snapshot.PhysicalTotalBytes);
        double commitPercent = Percent(snapshot.CommitBytes, snapshot.CommitLimitBytes);
        var warnings = new List<string>();
        bool memoryHigh =
            snapshot.PhysicalTotalBytes > 0 && physicalPercent > settings.MemoryWarnPercent;
        bool commitHigh =
            snapshot.CommitLimitBytes > 0 && commitPercent > settings.CommitWarnPercent;
        if (memoryHigh)
        {
            warnings.Add(
                $"Physical memory is {Format(physicalPercent)}% in use ({Gigabytes(physicalUsed)} of {Gigabytes(snapshot.PhysicalTotalBytes)} GB), above {Format(settings.MemoryWarnPercent)}%."
            );
        }

        if (commitHigh)
        {
            warnings.Add(
                $"Commit charge is {Format(commitPercent)}% of the limit ({Gigabytes(snapshot.CommitBytes)} of {Gigabytes(snapshot.CommitLimitBytes)} GB), above {Format(settings.CommitWarnPercent)}%."
            );
        }

        if (snapshot.AgentProcesses > settings.AgentWarnCount)
        {
            warnings.Add(
                $"{snapshot.AgentProcesses} Battle.net Agent.exe processes are running, above {settings.AgentWarnCount}. Spectate reaps leftovers before each Battle.net launch (BattleNetAgents:Enabled)."
            );
        }

        if (snapshot.ConhostProcesses > settings.ConhostWarnCount)
        {
            warnings.Add(
                $"{snapshot.ConhostProcesses} conhost.exe processes are running, above {settings.ConhostWarnCount}."
            );
        }

        if (snapshot.HeroesProcesses > settings.HeroesWarnCount)
        {
            warnings.Add(
                $"{snapshot.HeroesProcesses} HeroesOfTheStorm_x64.exe processes are running, above {settings.HeroesWarnCount}."
            );
        }

        return new MachineHealthReport
        {
            Ok = warnings.Count == 0,
            PhysicalTotalMegabytes = snapshot.PhysicalTotalBytes / Megabyte,
            PhysicalUsedMegabytes = physicalUsed / Megabyte,
            PhysicalUsedPercent = Math.Round(physicalPercent, 1),
            CommitMegabytes = snapshot.CommitBytes / Megabyte,
            CommitLimitMegabytes = snapshot.CommitLimitBytes / Megabyte,
            CommitPercent = Math.Round(commitPercent, 1),
            AgentProcesses = snapshot.AgentProcesses,
            ConhostProcesses = snapshot.ConhostProcesses,
            HeroesProcesses = snapshot.HeroesProcesses,
            Warnings = warnings,
            Processes = snapshot.Processes ?? Array.Empty<MachineProcessMemory>(),
            TopConsumers =
                memoryHigh || commitHigh
                    ? TopConsumers(snapshot.AllProcesses, settings.TopConsumerCount)
                    : Array.Empty<MachineProcessMemory>(),
            CommitBreakdown = commitHigh ? Breakdown(snapshot) : null,
            TopHandles = commitHigh
                ? TopHandleHolders(snapshot.AllProcesses, settings.TopConsumerCount)
                : Array.Empty<MachineProcessMemory>(),
        };
    }

    /// <summary>The commit charge split into process private bytes, the kernel pools, and the rest.</summary>
    public static MachineCommitBreakdown Breakdown(MachineHealthSnapshot snapshot)
    {
        long processes = (snapshot?.AllProcesses ?? Array.Empty<MachineProcessMemory>())
            .Where(process => process != null && process.Pid > 0)
            .Sum(process => process.PrivateMegabytes);
        long paged = (snapshot?.KernelPagedBytes ?? 0) / Megabyte;
        long nonpaged = (snapshot?.KernelNonpagedBytes ?? 0) / Megabyte;
        long commit = (snapshot?.CommitBytes ?? 0) / Megabyte;
        return new MachineCommitBreakdown
        {
            ProcessPrivateMegabytes = processes,
            KernelPagedMegabytes = paged,
            KernelNonpagedMegabytes = nonpaged,
            UnattributedMegabytes = Math.Max(0, commit - processes - paged - nonpaged),
        };
    }

    /// <summary>The <paramref name="count"/> processes with the most open handles, most first.</summary>
    public static IReadOnlyList<MachineProcessMemory> TopHandleHolders(
        IEnumerable<MachineProcessMemory> processes,
        int count
    )
    {
        if (processes == null || count <= 0)
        {
            return Array.Empty<MachineProcessMemory>();
        }

        return processes
            .Where(process => process != null && process.Pid > 0 && process.Handles > 0)
            .OrderByDescending(process => process.Handles)
            .ThenBy(process => process.Pid)
            .Take(count)
            .ToList();
    }

    /// <summary>
    /// "commit 35800 MB: 17700 MB process private bytes, 1530 MB paged pool, 780 MB non-paged
    /// pool, 15790 MB in no process (sections, GPU memory, drivers)".
    /// </summary>
    public static string DescribeCommit(MachineCommitBreakdown breakdown, long commitMegabytes) =>
        breakdown == null
            ? string.Empty
            : $"commit {commitMegabytes} MB: {breakdown.ProcessPrivateMegabytes} MB process private bytes, {breakdown.KernelPagedMegabytes} MB paged pool, {breakdown.KernelNonpagedMegabytes} MB non-paged pool, {breakdown.UnattributedMegabytes} MB in no process (sections, GPU memory, drivers)";

    /// <summary>"audiodg pid 6240: 103700 handles, started 2026-10-07 08:01" (local time).</summary>
    public static string DescribeHandles(MachineProcessMemory process)
    {
        if (process == null)
        {
            return string.Empty;
        }

        string started = process.StartedAt is DateTimeOffset at
            ? $", started {at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}"
            : string.Empty;
        return $"{process.Name} pid {process.Pid}: {process.Handles} handles{started}";
    }

    /// <summary>
    /// The <paramref name="count"/> processes with the most private bytes, largest first. A tie
    /// goes to the larger working set, then the lower pid. A process without a pid (the idle
    /// process) is not one.
    /// </summary>
    public static IReadOnlyList<MachineProcessMemory> TopConsumers(
        IEnumerable<MachineProcessMemory> processes,
        int count
    )
    {
        if (processes == null || count <= 0)
        {
            return Array.Empty<MachineProcessMemory>();
        }

        return processes
            .Where(process => process != null && process.Pid > 0)
            .OrderByDescending(process => process.PrivateMegabytes)
            .ThenByDescending(process => process.WorkingSetMegabytes)
            .ThenBy(process => process.Pid)
            .Take(count)
            .ToList();
    }

    /// <summary>One line for <c>services status</c> and the supervisor log.</summary>
    public static string Describe(MachineHealthReport report) =>
        report == null
            ? "unreadable"
            : $"memory {Format(report.PhysicalUsedPercent)}% ({report.PhysicalUsedMegabytes} of {report.PhysicalTotalMegabytes} MB), commit {Format(report.CommitPercent)}% ({report.CommitMegabytes} of {report.CommitLimitMegabytes} MB), Agent.exe {report.AgentProcesses}, conhost.exe {report.ConhostProcesses}, HeroesOfTheStorm_x64.exe {report.HeroesProcesses}";

    /// <summary>
    /// "msedge pid 18080: 13188 MB private, 10 MB working set, started 2026-10-08 11:52" (local
    /// time).
    /// </summary>
    public static string DescribeProcess(MachineProcessMemory process)
    {
        if (process == null)
        {
            return string.Empty;
        }

        string started = process.StartedAt is DateTimeOffset at
            ? $", started {at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}"
            : string.Empty;
        return $"{process.Name} pid {process.Pid}: {process.PrivateMegabytes} MB private, {process.WorkingSetMegabytes} MB working set{started}";
    }

    private static double Percent(long part, long whole) => whole > 0 ? 100.0 * part / whole : 0;

    private static string Format(double value) =>
        Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Gigabytes(long bytes) =>
        (bytes / (1024.0 * Megabyte)).ToString("0.0", CultureInfo.InvariantCulture);
}
