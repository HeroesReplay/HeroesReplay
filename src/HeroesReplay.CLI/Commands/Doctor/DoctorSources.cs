using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HeroesReplay.CLI.Commands.Check;
using HeroesReplay.CLI.Commands.Obs;
using HeroesReplay.CLI.Commands.Services;
using HeroesReplay.CLI.Commands.Update;
using HeroesReplay.CLI.Output;
using HeroesReplay.Core.Configuration;
using HeroesReplay.Core.Doctor;
using HeroesReplay.Core.GameClient;
using HeroesReplay.Core.Obs;
using HeroesReplay.Core.Obs.Inspection;
using HeroesReplay.Core.Requests;
using HeroesReplay.Core.SelfUpdate;
using HeroesReplay.Core.ServiceHost;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.Status;

namespace HeroesReplay.CLI.Commands.Doctor;

/// <summary>
/// Where one <c>doctor</c> run reads each fact (#634). <see cref="Default"/> is the machine's own
/// reads, each the one the named command makes (<c>services status</c>, <c>check</c>,
/// <c>obs status</c>, the read-only <c>obs inspect</c>, <c>update check</c>,
/// <c>MachineHealth</c>); tests replace any of them. None of them writes, starts, stops, or
/// spends quota.
/// </summary>
public sealed record DoctorSources
{
    /// <summary>
    /// The <c>check</c> targets doctor runs: each reads local state or makes one GET. Never
    /// <c>obs</c> (a full websocket client), <c>twitch</c>, <c>heroesprofile</c> (spends API calls),
    /// <c>battlenet</c> (OCR), <c>timer</c> or <c>client</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> CheckTargets =
    [
        "connectivity",
        "storage",
        "autostart",
        "ffmpeg",
        "runtime",
        "config",
    ];

    public Func<AppSettings> Settings { get; init; }
    public Func<ServiceStatusReport> Services { get; init; }
    public Func<string, CancellationToken, Task<DoctorCheckResult>> Check { get; init; }
    public Func<SpectatorStatus> Status { get; init; }
    public Func<ObsStreamArmInfo> Arm { get; init; }
    public Func<ObsInspection> Obs { get; init; }
    public Func<CancellationToken, Task<ReleaseCheckResult>> Release { get; init; }
    public Func<IReadOnlyCollection<string>> SkippedReleases { get; init; }
    public Func<MachineHealthSnapshot> Processes { get; init; }
    public IWindowsHealthSource Windows { get; init; }
    public Func<string> LogDirectory { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;

    public static DoctorSources Default { get; } =
        new()
        {
            Settings = ServiceCollectionExtensions.LoadOfflineSettings,
            Services = ServicesCommand.ReadStatusReport,
            Check = RunCheckAsync,
            Status = () => new SpectatorStatusStore().TryReadShared(),
            Arm = ReadArm,
            Obs = InspectObs,
            Release = UpdateCommand.ReadReleaseAsync,
            SkippedReleases = () => ReleaseSkipList.Load().Tags,
            Processes = () =>
                MachineHealthProbe.Read(ServiceCollectionExtensions.LoadMachineHealthSettings()),
            Windows = new WindowsHealthSource(),
            LogDirectory = () =>
                ServiceCollectionExtensions.LoadServiceLogSettings().ResolvedDirectory,
        };

    private static async Task<DoctorCheckResult> RunCheckAsync(
        string name,
        CancellationToken cancellationToken
    )
    {
        CheckCommand.CheckResult result = await CheckCommand
            .RunTargetAsync(name, cancellationToken)
            .ConfigureAwait(false);
        CheckEntry entry = CheckEntry.From(result);
        return new DoctorCheckResult(entry.Name, entry.Status, entry.Code, entry.Detail);
    }

    private static ObsStreamArmInfo ReadArm()
    {
        var arm = new ObsStreamArm();
        return ObsCommand
            .ReadStatus(arm.IsArmed(), arm.FilePath, ServiceCollectionExtensions.LoadObsSettings)
            .Details?.StreamArm;
    }

    /// <summary><c>obs inspect</c>: one session of <see cref="ObsReadOnly"/> Get requests.</summary>
    private static ObsInspection InspectObs()
    {
        ObsLiveReadResult<ObsInspection> run = ObsLiveRead.Run(
            new ObsWebsocketReadSessionFactory(),
            ServiceCollectionExtensions.LoadObsInspectionSettings,
            ObsInspector.Inspect
        );
        return run.Value ?? ObsInspector.Unavailable(run.Settings, run.Code, run.Message);
    }
}

/// <summary>
/// One <c>doctor</c> run: read every source (the slow ones in parallel, each under
/// <see cref="DoctorSettings.ReadTimeout"/>), judge them (<see cref="DoctorJudge"/>), and mask
/// every secret in what is printed.
/// </summary>
public static class DoctorRun
{
    public static async Task<DoctorReport> RunAsync(
        DoctorSources sources,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(sources);
        var watch = Stopwatch.StartNew();
        var unread = new List<string>();
        AppSettings settings = Read("settings", unread, sources.Settings) ?? new AppSettings();
        DoctorSettings doctor = settings.Doctor ?? new DoctorSettings();
        var redaction = new CliRedaction();
        redaction.Remember(settings);
        DateTimeOffset now = sources.Time.GetUtcNow();
        DateTimeOffset since = now - doctor.Window;
        using var total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        total.CancelAfter(doctor.Timeout);

        MachineHealthSnapshot processes = Read("processes", unread, sources.Processes);
        bool obsRunning = processes?.AllProcesses.Any(p =>
            string.Equals(p?.Name, "obs64", StringComparison.OrdinalIgnoreCase)
        )
            ?? true;

        Task<IReadOnlyList<DoctorCheckResult>> checks = RunChecksAsync(
            sources,
            doctor.ReadTimeout,
            unread,
            total.Token
        );
        Task<ReleaseCheckResult> release = Bounded(
            "update check",
            unread,
            doctor.ReadTimeout,
            token => sources.Release?.Invoke(token) ?? Task.FromResult<ReleaseCheckResult>(null),
            total.Token
        );
        Task<ObsInspection> obs = obsRunning
            ? Bounded(
                "obs inspect",
                unread,
                doctor.ReadTimeout,
                _ => Task.Run(() => sources.Obs?.Invoke()),
                total.Token
            )
            : Task.FromResult<ObsInspection>(null);
        Task<WindowsHealthSnapshot> windows = Task.Run(
            () => sources.Windows?.Read(since, doctor.ReadTimeout),
            total.Token
        );

        string logs = Read("log directory", unread, sources.LogDirectory);
        string data = settings.Location?.DataDirectory;
        string queue = Combine(data, settings.Twitch?.QueueFileName);
        string failed = Combine(data, settings.Twitch?.FailedFileName);
        IReadOnlyList<RewardQueueItem> waiting =
            queue == null ? null : RequestQueue.Snapshot(queue);
        IReadOnlyList<RewardQueueItem> failures =
            failed == null ? null : RequestQueue.Snapshot(failed);

        var inputs = new DoctorInputs
        {
            Now = now,
            Environment = CliJson.CurrentEnvironment(),
            Services = Read("services status", unread, sources.Services),
            Status = Read("status.json", unread, sources.Status),
            Arm = Read("obs status", unread, sources.Arm),
            SkippedReleases = Read("skipped releases", unread, sources.SkippedReleases) ?? [],
            ReleaseLogs = Read("apply-release logs", unread, () =>
                DoctorFiles.ReleaseLogs(logs, since)
            ),
            Processes = processes,
            Logs = Read("role logs", unread, () => RoleLogScan.Scan(logs, now, doctor)) ?? [],
            Downloads = Read("Data\\Standard", unread, () =>
                DoctorFiles.Replays(data == null ? null : settings.StandardReplayCachePath, since)
            ),
            ClientUpdate = Read("client update", unread, () =>
                ClientUpdateWatch.Warning(
                    ClientUpdateWatch.Read(data),
                    InstalledClientCatalog.FileVersions(settings.Location?.GameInstallDirectory),
                    now
                )
            ),
            Quota = Read("youtube quota", unread, () => DoctorFiles.ReadQuota(data)),
            UploadRetries = DoctorFiles.CountRetries(data),
            Publication = Read("publication status", unread, () =>
                DoctorFiles.ReadPublication(data)
            ),
            RequestsWaiting = waiting?.Count,
            RequestsFailed =
                failures == null
                    ? null
                    : RequestQueue.RecentFailures(failures, now, doctor.Window, int.MaxValue).Count,
            ChecksRun = await checks.ConfigureAwait(false),
            Release = await release.ConfigureAwait(false),
            Obs = await obs.ConfigureAwait(false),
            Windows = await Await("windows", unread, windows).ConfigureAwait(false),
        };
        inputs = inputs with { Unread = unread };

        DoctorReport report = DoctorJudge.Evaluate(inputs, doctor);
        List<DoctorCheck> checksOut = report.Checks.ToList();
        if (unread.Count > 0)
        {
            checksOut.Add(
                new DoctorCheck(
                    "machine",
                    "sources",
                    DoctorCodes.MachineSources,
                    DoctorCheck.Warn,
                    $"{unread.Count} source(s) could not be read.",
                    string.Join("; ", unread)
                )
            );
        }

        return report with
        {
            Verdict = DoctorReport.VerdictOf(checksOut),
            Machine = Environment.MachineName,
            Version = ReleaseInstall.ReadVersion(Path.GetDirectoryName(Environment.ProcessPath)),
            ElapsedSeconds = Math.Round(watch.Elapsed.TotalSeconds, 1),
            Checks = checksOut
                .Select(check =>
                    check with
                    {
                        Summary = redaction.Redact(check.Summary),
                        Evidence = redaction.Redact(check.Evidence),
                    }
                )
                .ToList(),
            Logs = report
                .Logs.Select(log =>
                    log with
                    {
                        Top = log
                            .Top.Select(m => m with { Message = redaction.Redact(m.Message) })
                            .ToList(),
                        ErrorMessages = log
                            .ErrorMessages.Select(m =>
                                m with
                                {
                                    Message = redaction.Redact(m.Message),
                                }
                            )
                            .ToList(),
                        Loops = log
                            .Loops.Select(m => m with { Message = redaction.Redact(m.Message) })
                            .ToList(),
                    }
                )
                .ToList(),
        };
    }

    private static async Task<IReadOnlyList<DoctorCheckResult>> RunChecksAsync(
        DoctorSources sources,
        TimeSpan timeout,
        List<string> unread,
        CancellationToken cancellationToken
    )
    {
        if (sources.Check == null)
        {
            return [];
        }

        DoctorCheckResult[] results = await Task.WhenAll(
                DoctorSources.CheckTargets.Select(name =>
                    Bounded(
                        "check " + name,
                        unread,
                        timeout,
                        token => sources.Check(name, token),
                        cancellationToken
                    )
                )
            )
            .ConfigureAwait(false);
        return results.Where(result => result != null).ToList();
    }

    /// <summary>
    /// <paramref name="read"/> under <paramref name="timeout"/>: null, and a line in
    /// <paramref name="unread"/>, when it throws or does not answer in time.
    /// </summary>
    private static async Task<T> Bounded<T>(
        string name,
        List<string> unread,
        TimeSpan timeout,
        Func<CancellationToken, Task<T>> read,
        CancellationToken cancellationToken
    )
        where T : class
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(timeout);
        try
        {
            Task<T> task = read(source.Token);
            Task done = await Task.WhenAny(task, Task.Delay(timeout, cancellationToken))
                .ConfigureAwait(false);
            if (done == task)
            {
                return await task.ConfigureAwait(false);
            }

            Add(unread, $"{name}: no answer in {timeout.TotalSeconds:0} s");
            return null;
        }
        catch (Exception e)
        {
            Add(unread, $"{name}: {e.Message}");
            return null;
        }
    }

    private static async Task<T> Await<T>(string name, List<string> unread, Task<T> task)
        where T : class
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Add(unread, $"{name}: {e.Message}");
            return null;
        }
    }

    private static T Read<T>(string name, List<string> unread, Func<T> read)
        where T : class
    {
        if (read == null)
        {
            return null;
        }

        try
        {
            return read();
        }
        catch (Exception e)
        {
            Add(unread, $"{name}: {e.Message}");
            return null;
        }
    }

    private static void Add(List<string> unread, string line)
    {
        lock (unread)
        {
            unread.Add(line);
        }
    }

    private static string Combine(string directory, string name) =>
        string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(name)
            ? null
            : Path.Combine(directory, name);
}
