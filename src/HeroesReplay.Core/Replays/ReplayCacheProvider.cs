using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Heroes.ReplayParser;
using HeroesReplay.Core.Configuration;
using HeroesReplay.Core.GameClient;
using HeroesReplay.Core.HeroesProfile;
using HeroesReplay.Core.HeroesProfile.Interest;
using HeroesReplay.Core.HeroFocus.Picking;
using HeroesReplay.Core.Obs;
using HeroesReplay.Core.Requests;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.Spectating.Session;
using HeroesReplay.Core.Telemetry;
using HeroesReplay.Core.YouTube.Metadata;
using Microsoft.Extensions.Logging;

namespace HeroesReplay.Core.Replays;

/// <summary>
/// Plays .StormReplay files already on disk. The downloader fills Data\Standard and Data\Requests.
/// A filename that only has a league name is looked up with Heroes Profile before the badge is shown.
/// </summary>
public sealed class ReplayCacheProvider : IReplayProvider
{
    private readonly ILogger<ReplayCacheProvider> logger;
    private readonly IReplayLoader loader;
    private readonly IReplayHelper replayHelper;
    private readonly IHeroesProfileService heroesProfile;
    private readonly CancellationTokenProvider tokenProvider;
    private readonly AppSettings settings;
    private readonly FocusPicker focus;
    private readonly HashSet<int> played = new();
    private Func<IReadOnlyList<string>> installedVersionSource;

    // Builds whose HeroesSwitcher download failed recently, read once per pick.
    private IReadOnlyList<string> heldBuilds = Array.Empty<string>();
    private readonly Dictionary<int, DateTimeOffset> deferredUntil = new();
    private readonly Dictionary<int, string> knownVersion = new();
    private readonly HashSet<int> announcedMissing = new();
    private readonly HashSet<int> belowFloorIds = new();
    private readonly Dictionary<int, int> requestDefers = new();
    private Func<DateTimeOffset> clock = () => DateTimeOffset.UtcNow;
    private int scanSkipped;
    private bool deferredDirty;
    private LoadedReplay staged;
    private int? heldBackId;
    private bool seeded;

    public bool ContinuesWhenEmpty => true;

    public ReplayCacheProvider(
        ILogger<ReplayCacheProvider> logger,
        IReplayLoader loader,
        IReplayHelper replayHelper,
        IHeroesProfileService heroesProfile,
        CancellationTokenProvider tokenProvider,
        AppSettings settings,
        FocusPicker focus = null
    )
    {
        this.focus = focus;
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.loader = loader ?? throw new ArgumentNullException(nameof(loader));
        this.replayHelper = replayHelper ?? throw new ArgumentNullException(nameof(replayHelper));
        this.heroesProfile = heroesProfile
            ?? throw new ArgumentNullException(nameof(heroesProfile));
        this.tokenProvider = tokenProvider
            ?? throw new ArgumentNullException(nameof(tokenProvider));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    internal void UseInstalledVersions(Func<IReadOnlyList<string>> source)
    {
        installedVersionSource = source;
    }

    internal void UseClock(Func<DateTimeOffset> source)
    {
        clock = source ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<LoadedReplay> TryLoadNextReplayAsync()
    {
        using Activity activity = HeroesReplayTelemetry.StartSpan("heroesreplay.replay.load");
        activity?.SetTag("replay.source", "cache");
        if (staged != null && !IsHeld(staged.ReplayId))
        {
            LoadedReplay ready = staged;
            staged = null;
            ReleaseExpiredDefers();
            HeroesReplayTelemetry.TagReplay(
                activity,
                ready.FileInfo?.FullName,
                ready.Replay?.Map,
                ready.ReplayId,
                ready.Replay?.ReplayVersion
            );
            return ready;
        }

        Seed();
        ReleaseExpiredDefers();
        IReadOnlyList<string> installed =
            installedVersionSource != null
                ? installedVersionSource()
                : InstalledClientCatalog.FileVersions(settings.Location?.GameInstallDirectory);
        heldBuilds = ClientDownloadHold.ActiveIn(
            settings.Location?.DataDirectory,
            clock(),
            settings.Spectate?.BuildDownloadHold ?? TimeSpan.Zero
        );
        scanSkipped = 0;
        deferredDirty = false;

        List<FileInfo> candidates = Directory
            .EnumerateFiles(
                settings.StandardReplayCachePath,
                "*.StormReplay",
                SearchOption.TopDirectoryOnly
            )
            .Concat(
                Directory.EnumerateFiles(
                    settings.RequestedReplayCachePath,
                    "*.StormReplay",
                    SearchOption.TopDirectoryOnly
                )
            )
            .Select(path => new FileInfo(path))
            .Where(file =>
                replayHelper.TryGetReplayId(file.Name, out int id)
                && !played.Contains(id)
                && !IsHeld(id)
            )
            .OrderBy(file => IsRequest(file) ? 0 : 1)
            // Requests play first come, first served. Ordinary replays play newest first: the
            // current patch's replays are the highest ids, and an old cached backlog (builds that
            // could not launch before) must not play ahead of them.
            .ThenBy(file =>
            {
                replayHelper.TryGetReplayId(file.Name, out int id);
                return IsRequest(file) ? (long)id : -(long)id;
            })
            .ToList();

        List<FileInfo> fresh = new();
        List<FileInfo> older = new();
        foreach (FileInfo candidate in candidates)
        {
            replayHelper.TryGetReplayId(candidate.Name, out int id);
            if (belowFloorIds.Contains(id))
            {
                older.Add(candidate);
            }
            else
            {
                fresh.Add(candidate);
            }
        }

        older.Sort(
            (left, right) =>
            {
                replayHelper.TryGetReplayId(right.Name, out int rightId);
                replayHelper.TryGetReplayId(left.Name, out int leftId);
                return rightId.CompareTo(leftId);
            }
        );

        FocusPlan focusPlan = PlanFocus(fresh);
        fresh = OrderForFocus(fresh, focusPlan);
        LoadedReplay chosen = await TakeFirstLaunchableAsync(
                fresh,
                installed,
                activity,
                true,
                focusPlan
            )
            .ConfigureAwait(false);
        if (chosen == null)
        {
            chosen = await TakeFirstLaunchableAsync(older, installed, activity, false, focusPlan)
                .ConfigureAwait(false);
        }

        if (deferredDirty)
        {
            WriteDefers();
        }

        LogSkippedMissing(scanSkipped);
        if (chosen == null)
        {
            activity?.SetTag("replay.empty", true);
        }

        return chosen;
    }

    private async Task<LoadedReplay> TakeFirstLaunchableAsync(
        List<FileInfo> files,
        IReadOnlyList<string> installed,
        Activity activity,
        bool deferWhenMissing,
        FocusPlan focusPlan
    )
    {
        foreach (FileInfo next in files)
        {
            replayHelper.TryGetReplayId(next.Name, out int replayId);
            if (
                knownVersion.TryGetValue(replayId, out string cachedVersion)
                && !ReplayQueuePick.CanLaunch(cachedVersion, installed, heldBuilds)
            )
            {
                if (deferWhenMissing)
                {
                    NoteMissing(replayId);
                }
                else if (announcedMissing.Add(replayId))
                {
                    scanSkipped++;
                }

                continue;
            }

            Replay replay = await loader.LoadAsync(next.FullName).ConfigureAwait(false);
            if (replay == null)
            {
                if (WorkEnvelope.AfterUnreadable() == WorkState.Quarantined)
                {
                    played.Add(replayId);
                    AppendQuarantine(replayId);
                    logger.LogWarning(
                        "Replay {ReplayId} could not be parsed. It is quarantined and is not marked spectated.",
                        replayId
                    );
                }

                continue;
            }

            knownVersion[replayId] = replay.ReplayVersion ?? string.Empty;
            if (!ReplayQueuePick.CanLaunch(replay.ReplayVersion, installed, heldBuilds))
            {
                if (deferWhenMissing)
                {
                    NoteMissing(replayId);
                }
                else if (announcedMissing.Add(replayId))
                {
                    scanSkipped++;
                }

                continue;
            }

            string leasePath = ReplayLease.PathFor(settings.Location?.DataDirectory, replayId);
            if (!ReplayLease.Take(leasePath, replayId))
            {
                logger.LogWarning("Replay {ReplayId} was not leased. It stays queued.", replayId);
                continue;
            }

            played.Add(replayId);
            HeroesReplayTelemetry.TagReplay(
                activity,
                next.FullName,
                replay.Map,
                replayId,
                replay.ReplayVersion
            );
            // The request is found by replay id, so a copy in Data\Standard or a file whose
            // sidecar is missing still plays as the viewer's request (#165, #166).
            RewardQueueItem request = CachedRequestReward.Read(next.FullName)
                ?? CachedRequestReward.FindById(settings.RequestedReplayCachePath, replayId);
            if (request?.Request != null)
            {
                logger.LogInformation(
                    "Playing requested replay {ReplayId} for {Login} ({Reward}, redemption {RedemptionId}) from {Path}",
                    replayId,
                    request.Request.Login,
                    request.Request.RewardTitle,
                    request.Request.RedemptionId,
                    next.FullName
                );
            }
            else if (IsRequest(next))
            {
                logger.LogWarning(
                    "Playing replay {ReplayId} from {Path}. No request was found for it, so it plays as an ordinary replay.",
                    replayId,
                    next.FullName
                );
            }
            else
            {
                logger.LogInformation(
                    "Playing cached replay {ReplayId} from {Path}",
                    replayId,
                    next.FullName
                );
            }

            HeroesProfileReplay profile = RankFromFile(next.Name, replayId, replay.Map);
            if (profile != null)
            {
                await heroesProfile
                    .EnrichRankAsync(profile, tokenProvider.Token)
                    .ConfigureAwait(false);
            }

            return new LoadedReplay
            {
                FileInfo = next,
                Replay = replay,
                ReplayId = replayId,
                RewardQueueItem = request,
                HeroesProfileReplay = profile ?? request?.HeroesProfileReplay,
                FocusPick = AttachFocus(
                    replayId,
                    replay,
                    request?.Request != null || IsRequest(next),
                    focusPlan
                ),
                PlayerStories = PlayerStorySource.For(settings, replayId),
            };
        }

        return null;
    }

    private void NoteMissing(int replayId)
    {
        if (!played.Add(replayId))
        {
            return;
        }

        deferredUntil[replayId] = clock().Add(ReplayRetryPlan.DeferFor);
        deferredDirty = true;
        if (announcedMissing.Add(replayId))
        {
            scanSkipped++;
        }
    }

    private void LogSkippedMissing(int newlySkipped)
    {
        if (newlySkipped <= 0)
        {
            return;
        }

        logger.LogInformation(
            "Skipped {Count} replay(s) whose Heroes build is not installed and cannot be downloaded now (newer than the current patch, or held after a failed download). They stay queued. The waiting scene was not used.",
            newlySkipped
        );
    }

    public void Requeue(LoadedReplay replay)
    {
        if (replay?.ReplayId is not int replayId || replayId <= 0)
        {
            return;
        }

        played.Remove(replayId);
        if (heldBackId == replayId)
        {
            heldBackId = null;
        }

        string path = PlayedPath();
        if (File.Exists(path))
        {
            string[] kept = File.ReadAllLines(path)
                .Where(line => line.Trim() != replayId.ToString())
                .ToArray();
            File.WriteAllLines(path, kept);
        }

        staged = replay;
        logger.LogInformation("Returned replay {ReplayId} to the front of the cache.", replayId);
    }

    public void Defer(LoadedReplay replay)
    {
        if (replay?.ReplayId is not int replayId || replayId <= 0)
        {
            return;
        }

        if (staged?.ReplayId == replayId)
        {
            staged = null;
        }

        bool requested = replay.RewardQueueItem?.Request != null || IsRequest(replay.FileInfo);
        requestDefers.TryGetValue(replayId, out int earlier);
        if (requested)
        {
            requestDefers[replayId] = earlier + 1;
        }

        played.Add(replayId);
        deferredUntil[replayId] = clock().Add(ReplayRetryPlan.DeferWindow(requested, earlier));
        WriteDefers();
        FocusSafely(
            () => focus.Abandon(replay.FocusPick, "its replay was deferred"),
            replay.FocusPick != null
        );
        if (requested)
        {
            // The request file and its sidecar stay in Data\Requests, so the link and the lease
            // come back with the replay. The redemption stays UNFULFILLED until it plays.
            logger.LogInformation(
                "Deferred requested replay {ReplayId} until {Until:o} (miss {Miss}). It is not marked spectated, its redemption stays unfulfilled, and it plays again ahead of ordinary replays.",
                replayId,
                deferredUntil[replayId],
                earlier + 1
            );
            return;
        }

        logger.LogInformation(
            "Deferred replay {ReplayId} until {Until:o}. It is not marked spectated.",
            replayId,
            deferredUntil[replayId]
        );
    }

    /// <summary>
    /// A replay whose match stalls (a desync) does so on every try, so it joins the quarantine
    /// with the unreadable ones and never comes back. A viewer request is deferred instead, so its
    /// redemption keeps its usual retries.
    /// </summary>
    public void Quarantine(LoadedReplay replay)
    {
        if (replay?.ReplayId is not int replayId || replayId <= 0)
        {
            return;
        }

        if (replay.RewardQueueItem?.Request != null || IsRequest(replay.FileInfo))
        {
            Defer(replay);
            return;
        }

        if (staged?.ReplayId == replayId)
        {
            staged = null;
        }

        if (heldBackId == replayId)
        {
            heldBackId = null;
        }

        played.Add(replayId);
        if (deferredUntil.Remove(replayId))
        {
            WriteDefers();
        }

        AppendQuarantine(replayId);
        FocusSafely(
            () => focus.Abandon(replay.FocusPick, "its replay was quarantined"),
            replay.FocusPick != null
        );
        logger.LogWarning(
            "Replay {ReplayId} is quarantined: its match stalled. It will not play again and is not marked spectated.",
            replayId
        );
    }

    public void MarkSpectated(LoadedReplay replay)
    {
        if (replay?.ReplayId is not int replayId || replayId <= 0)
        {
            return;
        }

        played.Add(replayId);
        requestDefers.Remove(replayId);
        AppendPlayed(replayId);
        FocusSafely(
            () =>
                focus.Played(
                    replayId,
                    replay.FocusPick,
                    replay.RewardQueueItem?.Request != null || IsRequest(replay.FileInfo)
                ),
            true
        );
        if (staged?.ReplayId == replayId)
        {
            staged = null;
        }

        if (heldBackId == replayId)
        {
            heldBackId = null;
        }
    }

    public void HoldBack(int replayId)
    {
        if (replayId > 0)
        {
            heldBackId = replayId;
        }
    }

    /// <summary>
    /// The focus side of this pick (#433): due or not, the waiting Standard replays ranked, and a
    /// pick made before a restart. A waiting viewer request leaves the focus for a later pick.
    /// </summary>
    private FocusPlan PlanFocus(List<FileInfo> fresh)
    {
        if (focus?.Enabled != true)
        {
            return FocusPlan.Off;
        }

        var waiting = new List<int>();
        bool requestWaiting = false;
        foreach (FileInfo file in fresh)
        {
            if (IsRequest(file))
            {
                requestWaiting = true;
            }
            else if (replayHelper.TryGetReplayId(file.Name, out int id))
            {
                waiting.Add(id);
            }
        }

        FocusPlan plan = FocusPlan.Off;
        FocusSafely(() => plan = focus.Plan(waiting, requestWaiting), true);
        return plan;
    }

    /// <summary>
    /// Requests stay first. Then the Notable replays still inside their window (#510), the one
    /// whose window closes first first, so a pentakill is not lost behind newer games. Then the
    /// plan's replays in its order (a kept pick, then the ranked focus candidates), then the rest,
    /// the best match score first (#615), and the reserved standouts last, so an ordinary pick
    /// takes one only when nothing else can launch.
    /// </summary>
    private List<FileInfo> OrderForFocus(List<FileInfo> fresh, FocusPlan plan)
    {
        if (focus?.Enabled != true)
        {
            return fresh;
        }

        var reservedAt = new Dictionary<int, int>();
        for (int index = 0; index < plan.Reserved.Count; index++)
        {
            reservedAt.TryAdd(plan.Reserved[index], index);
        }

        var position = new Dictionary<int, int>();
        for (int index = 0; index < plan.Order.Count; index++)
        {
            position.TryAdd(plan.Order[index], index);
        }

        var notableAt = new Dictionary<int, int>();
        for (int index = 0; index < plan.Notable.Count; index++)
        {
            notableAt.TryAdd(plan.Notable[index], index);
        }

        var ordered = new List<FileInfo>();
        var notable = new List<(int Position, FileInfo File)>();
        var focused = new List<(int Position, FileInfo File)>();
        var rest = new List<(int Id, FileInfo File)>();
        var reserved = new List<(int Position, FileInfo File)>();
        foreach (FileInfo file in fresh)
        {
            replayHelper.TryGetReplayId(file.Name, out int id);
            if (IsRequest(file))
            {
                ordered.Add(file);
            }
            else if (notableAt.TryGetValue(id, out int first))
            {
                notable.Add((first, file));
            }
            else if (position.TryGetValue(id, out int at))
            {
                focused.Add((at, file));
            }
            else if (reservedAt.TryGetValue(id, out int held))
            {
                reserved.Add((held, file));
            }
            else
            {
                rest.Add((id, file));
            }
        }

        if (notable.Count > 0)
        {
            logger.LogInformation(
                "Notable replays play first while inside their window: {Notable}.",
                string.Join(
                    ", ",
                    notable.OrderBy(pair => pair.Position).Select(pair => pair.File.Name)
                )
            );
        }

        ordered.AddRange(notable.OrderBy(pair => pair.Position).Select(pair => pair.File));
        ordered.AddRange(focused.OrderBy(pair => pair.Position).Select(pair => pair.File));
        ordered.AddRange(ByMatchScore(rest));
        if (reserved.Count > 0)
        {
            List<FileInfo> held = reserved
                .OrderBy(pair => pair.Position)
                .Select(pair => pair.File)
                .ToList();
            ordered.AddRange(held);
            logger.LogInformation(
                "Held back from this ordinary pick for the next focus slots: {Reserved}.",
                string.Join(
                    ", ",
                    held.Select(file =>
                        replayHelper.TryGetReplayId(file.Name, out int id)
                            ? id.ToString(CultureInfo.InvariantCulture)
                            : file.Name
                    )
                )
            );
        }

        return ordered;
    }

    /// <summary>
    /// The ordinary replays, the best match score the download role kept beside them first
    /// (#615), so a match spectate slot gets the closest game waiting and not just the newest.
    /// A replay without a score (downloaded before, a focus target) counts as 0; equal scores
    /// keep their order, newest first.
    /// </summary>
    private List<FileInfo> ByMatchScore(List<(int Id, FileInfo File)> rest)
    {
        IReadOnlyDictionary<int, int> scores = CachedReplayInterest.MatchScores(
            rest.Select(pair => (pair.Id, pair.File.FullName))
        );
        if (scores.Count == 0)
        {
            return rest.Select(pair => pair.File).ToList();
        }

        List<(int Id, FileInfo File)> ordered = rest.OrderByDescending(pair =>
                scores.TryGetValue(pair.Id, out int match) ? match : 0
            )
            .ToList();
        logger.LogInformation(
            "Ordinary replays by match score: {Scores}.",
            string.Join(
                ", ",
                ordered.Select(pair =>
                    scores.TryGetValue(pair.Id, out int match)
                        ? $"{pair.Id} ({match})"
                        : $"{pair.Id} (no score)"
                )
            )
        );
        return ordered.Select(pair => pair.File).ToList();
    }

    private FocusPick AttachFocus(int replayId, Replay replay, bool requested, FocusPlan plan)
    {
        FocusPick pick = null;
        FocusSafely(
            () => pick = focus.Attach(replayId, replay, requested, plan),
            focus?.Enabled == true
        );
        return pick;
    }

    /// <summary>A focus failure (the ledger locked or unreadable) never stops a pick or a play.</summary>
    private void FocusSafely(Action action, bool applies)
    {
        if (focus?.Enabled != true || !applies)
        {
            return;
        }

        try
        {
            action();
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or TimeoutException)
        {
            logger.LogWarning(
                e,
                "The focus ledger {Path} could not be read or written. This pick goes on without a focus change.",
                focus.LedgerPath
            );
        }
    }

    private bool IsHeld(int? replayId)
    {
        return replayId is int id && heldBackId is int held && id == held;
    }

    private void Seed()
    {
        Directory.CreateDirectory(settings.StandardReplayCachePath);
        Directory.CreateDirectory(settings.RequestedReplayCachePath);
        string path = PlayedPath();
        if (!seeded)
        {
            if (File.Exists(path))
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    if (int.TryParse(line, out int id))
                    {
                        played.Add(id);
                    }
                }
            }
            else
            {
                foreach (
                    string file in Directory.EnumerateFiles(
                        settings.StandardReplayCachePath,
                        "*.StormReplay"
                    )
                )
                {
                    if (replayHelper.TryGetReplayId(Path.GetFileName(file), out int id))
                    {
                        played.Add(id);
                    }
                }

                File.WriteAllLines(path, played.Select(id => id.ToString()));
                logger.LogInformation(
                    "Seeded {Count} existing cache replays as already played.",
                    played.Count
                );
            }

            LoadDefers();
            LoadQuarantine();
            LoadBelowFloor();
            seeded = true;
        }
    }

    /// <summary>
    /// The id reaches the disk before this returns, so a kill or a power cut during the report
    /// scenes that follow cannot play the replay again.
    /// </summary>
    private void AppendPlayed(int replayId)
    {
        using var stream = new FileStream(
            PlayedPath(),
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read
        );
        stream.Write(Encoding.UTF8.GetBytes(replayId + Environment.NewLine));
        stream.Flush(flushToDisk: true);
    }

    private void AppendQuarantine(int replayId)
    {
        Directory.CreateDirectory(settings.Location.DataDirectory);
        File.AppendAllText(QuarantinePath(), replayId + Environment.NewLine);
    }

    private void LoadBelowFloor()
    {
        string path = BelowFloorPath();
        if (!File.Exists(path))
        {
            return;
        }

        foreach (string line in File.ReadAllLines(path))
        {
            if (int.TryParse(line, out int id))
            {
                belowFloorIds.Add(id);
            }
        }
    }

    private void LoadQuarantine()
    {
        string path = QuarantinePath();
        if (!File.Exists(path))
        {
            return;
        }

        foreach (string line in File.ReadAllLines(path))
        {
            if (int.TryParse(line, out int id))
            {
                played.Add(id);
            }
        }
    }

    private void LoadDefers()
    {
        string path = DeferPath();
        if (!File.Exists(path))
        {
            return;
        }

        foreach (string line in File.ReadAllLines(path))
        {
            string[] parts = line.Split(' ');
            if (parts.Length < 2 || !int.TryParse(parts[0], out int id))
            {
                continue;
            }

            if (!long.TryParse(parts[1], out long unix))
            {
                continue;
            }

            deferredUntil[id] = DateTimeOffset.FromUnixTimeSeconds(unix);
            played.Add(id);
        }
    }

    private void WriteDefers()
    {
        Directory.CreateDirectory(settings.Location.DataDirectory);
        string[] lines = deferredUntil
            .OrderBy(pair => pair.Key)
            .Select(pair => pair.Key + " " + pair.Value.ToUnixTimeSeconds())
            .ToArray();
        File.WriteAllLines(DeferPath(), lines);
    }

    private void ReleaseExpiredDefers()
    {
        DateTimeOffset now = clock();
        List<int> due = deferredUntil
            .Where(pair => pair.Value <= now)
            .Select(pair => pair.Key)
            .ToList();
        if (due.Count == 0)
        {
            return;
        }

        foreach (int id in due)
        {
            deferredUntil.Remove(id);
            played.Remove(id);
            logger.LogInformation("Replay {ReplayId} is eligible again after its deferral.", id);
        }

        WriteDefers();
    }

    private static HeroesProfileReplay RankFromFile(string fileName, int replayId, string map)
    {
        string rank = RankImage.RankFromCacheFileName(fileName);
        string gameType = GameTypeFromCacheFileName(fileName);
        if (rank == null && !HeroesProfileRankEnricher.IsStormLeague(gameType))
        {
            return null;
        }

        return new HeroesProfileReplay
        {
            Id = replayId,
            Rank = rank,
            Map = map,
            GameType = gameType,
        };
    }

    private static string GameTypeFromCacheFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string name = Path.GetFileName(fileName);
        int dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            name = name.Substring(0, dot);
        }

        string[] parts = name.Split('_');
        return parts.Length >= 2 ? parts[1] : null;
    }

    private bool IsRequest(FileInfo file)
    {
        string directory = file?.DirectoryName;
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        return string.Equals(
            Path.GetFullPath(directory),
            Path.GetFullPath(settings.RequestedReplayCachePath),
            StringComparison.OrdinalIgnoreCase
        );
    }

    private string PlayedPath() =>
        Path.Combine(settings.Location.DataDirectory, SpectateQueue.SpectatedFileName);

    private string DeferPath() =>
        Path.Combine(settings.Location.DataDirectory, SpectateQueue.DeferredFileName);

    private string QuarantinePath() =>
        Path.Combine(settings.Location.DataDirectory, SpectateQueue.QuarantineFileName);

    private string BelowFloorPath() =>
        Path.Combine(settings.Location.DataDirectory, SpectateQueue.BelowFloorFileName);
}
