using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HeroesReplay.Core.Configuration;
using HeroesReplay.Core.HeroesProfile;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.YouTube.Publication;
using HeroesReplay.Core.YouTube.Quota;
using HeroesReplay.Core.YouTube.Search;
using HeroesReplay.Core.YouTube.Views;
using Microsoft.Extensions.Logging;

namespace HeroesReplay.Core.YouTube.Playlists;

public sealed class YouTubePlaylistCache
{
    public Dictionary<string, string> PlaylistIds { get; set; } = new();
    public List<string> FiledVideoIds { get; set; } = new();
}

/// <summary>
/// What one library pass did. <see cref="Skipped"/> is set when the pass did not run.
/// </summary>
public sealed class YouTubeLibraryPass
{
    public string Skipped { get; set; }

    /// <summary>
    /// A short code for <see cref="Skipped"/>: <c>not-due</c>, <c>locked</c>, <c>paused</c>,
    /// <c>units-spent</c>, <c>no-consent</c>, or <c>no-data-directory</c>. Null when the pass ran.
    /// </summary>
    public string SkipCode { get; set; }

    /// <summary>When a skipped pass may run again, when the pass knows it. Null means one interval on.</summary>
    public DateTimeOffset? RetryAt { get; set; }
    public bool DryRun { get; set; }
    public int NewVideos { get; set; }
    public int Recorded { get; set; }
    public int Unresolved { get; set; }
    public int Filed { get; set; }
    public int UnitsSpent { get; set; }
    public IReadOnlyList<YouTubeLibraryItem> Planned { get; set; } =
        Array.Empty<YouTubeLibraryItem>();
}

public interface IYouTubeLibrary
{
    /// <summary>
    /// Runs the library pass. Without <paramref name="force"/> it returns at once when the
    /// last pass was inside <c>YouTube:LibraryInterval</c>.
    /// </summary>
    Task<YouTubeLibraryPass> RunOnceAsync(bool force, CancellationToken cancellationToken);

    /// <summary>
    /// The uploader's own pass. <paramref name="startup"/> runs it whatever the last pass time
    /// was. It never asks for consent: with no stored <c>{ChannelId}-library</c> consent it is
    /// skipped, because a background process must not open a browser on the stream PC.
    /// </summary>
    Task<YouTubeLibraryPass> RunInBackgroundAsync(
        bool startup,
        CancellationToken cancellationToken
    );
}

/// <summary>
/// The uploader's housekeeping. It lists the channel's uploads, records every video that
/// <c>Data\youtube-library.jsonl</c> does not have yet (Heroes Profile fills a missing map,
/// mode, rank, or build), adds the replay ids to the duplicate catalog, and files the record
/// into the playlist groups that <c>YouTube:Playlists</c> turns on (map, mode, rank, draft,
/// viewer review, hero gameplay). Each call reserves its units in <see cref="YouTubeQuotaUnits"/>
/// first and the pass stops when the day's library room is gone.
/// </summary>
public class YouTubeLibrary : IYouTubeLibrary
{
    public const string CacheFileName = "youtube-playlists.json";
    public const string DryRunFileName = "youtube-library-dry-run.json";
    public const string LockFileName = "youtube-library.lock";

    private const int FailuresBeforeStop = 3;

    private readonly ILogger<YouTubeLibrary> logger;
    private readonly AppSettings settings;
    private readonly IYouTubePlaylistClient playlists;
    private readonly IHeroesProfileService heroesProfile;

    public YouTubeLibrary(
        ILogger<YouTubeLibrary> logger,
        AppSettings settings,
        IYouTubePlaylistClient playlists,
        IHeroesProfileService heroesProfile = null
    )
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.playlists = playlists ?? throw new ArgumentNullException(nameof(playlists));
        this.heroesProfile = heroesProfile;
    }

    /// <summary>
    /// Tests move the clock. Production reads the system clock.
    /// </summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>
    /// The pause between playlist writes. Tests record it instead of waiting.
    /// </summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    public Task<YouTubeLibraryPass> RunOnceAsync(bool force, CancellationToken cancellationToken) =>
        RunAsync(force, background: false, cancellationToken);

    public Task<YouTubeLibraryPass> RunInBackgroundAsync(
        bool startup,
        CancellationToken cancellationToken
    ) => RunAsync(force: startup, background: true, cancellationToken);

    /// <summary>
    /// How long the uploader's library loop waits after <paramref name="pass"/>: until the time a
    /// skipped pass named, otherwise one <c>LibraryInterval</c>. Never less than a minute.
    /// </summary>
    public static TimeSpan NextPassIn(
        YouTubeLibraryPass pass,
        TimeSpan interval,
        DateTimeOffset now
    )
    {
        TimeSpan minimum = TimeSpan.FromMinutes(1);
        TimeSpan wait =
            pass?.RetryAt is DateTimeOffset at && at > now
                ? at - now
                : (interval > TimeSpan.Zero ? interval : TimeSpan.FromHours(1));
        return wait < minimum ? minimum : wait;
    }

    private async Task<YouTubeLibraryPass> RunAsync(
        bool force,
        bool background,
        CancellationToken cancellationToken
    )
    {
        // A stop that already arrived must not stamp the pass time without a pass.
        cancellationToken.ThrowIfCancellationRequested();
        string data = settings.Location?.DataDirectory;
        if (string.IsNullOrWhiteSpace(data))
        {
            return Skip("no-data-directory", "Location:DataDirectory is not set", null);
        }

        DateTimeOffset now = Clock();
        var units = new YouTubeQuotaUnits(data, settings.YouTube);
        if (settings.YouTube?.DryRun != false)
        {
            return await DryRunAsync(data, units, now, cancellationToken).ConfigureAwait(false);
        }

        using FileStream held = DurableFile.TryLock(Path.Combine(data, LockFileName));
        if (held == null)
        {
            return Skip("locked", "another process is running the pass", null);
        }

        string indexPath = YouTubeUploadsIndex.PathFor(data);
        YouTubeUploadsIndex index = YouTubeUploadsIndex.Load(indexPath);
        if (!force && !index.IsDue(now, settings.YouTube.LibraryInterval))
        {
            DateTimeOffset due = index.LastRunAt.Value + settings.YouTube.LibraryInterval;
            return Skip(
                "not-due",
                $"the last pass ran at {index.LastRunAt:u}, inside YouTube:LibraryInterval {settings.YouTube.LibraryInterval}; the next is due at {due:u}",
                due,
                // `youtube library` without --once asks every minute; only the uploader's hourly loop says it.
                background ? LogLevel.Information : LogLevel.Debug
            );
        }

        YouTubeQuotaDay day = units.Read(now);
        if (YouTubeQuotaUnits.Paused(day, now))
        {
            return Skip(
                "paused",
                $"a quota response paused it until {day.LibraryPausedUntil:u}",
                day.LibraryPausedUntil
            );
        }

        if (units.LibraryRoom(day) < YouTubeQuotaUnits.List)
        {
            DateTimeOffset next = YouTubeQuotaUnits.NextQuotaDay(now);
            return Skip(
                "units-spent",
                $"today's library units are spent ({day.LibraryUnits} of YouTube:LibraryUnitsPerDay {settings.YouTube.LibraryUnitsPerDay}, pool {day.Total} of {settings.YouTube.DailyQuotaUnits} less {settings.YouTube.QuotaReserveUnits} held back); the room returns at {next:u}",
                next
            );
        }

        if (background && !await playlists.HasConsentAsync(cancellationToken).ConfigureAwait(false))
        {
            return Skip(
                "no-consent",
                $"no stored consent for {LibraryUser(settings)} (the full youtube scope). A background pass never opens a browser. Run `heroesreplay youtube library --once` once at this machine to grant it. Until then no scheduled upload is confirmed public and nothing is filed into playlists",
                null,
                LogLevel.Warning
            );
        }

        index.LastRunAt = now;
        index.Save(indexPath);
        var pass = new YouTubeLibraryPass();
        var budget = new Budget(units, Clock, pass);
        string recordPath = YouTubeLibraryRecord.PathFor(data);
        try
        {
            Dictionary<string, YouTubeLibraryVideo> record = YouTubeLibraryRecord.Read(recordPath);
            await ListUploadsAsync(index, record, recordPath, budget, pass, now, cancellationToken)
                .ConfigureAwait(false);
            await RefreshScheduledAsync(record, recordPath, budget, now, cancellationToken)
                .ConfigureAwait(false);
            await ResolveAsync(index, record, recordPath, pass, now, cancellationToken)
                .ConfigureAwait(false);
            index.Save(indexPath);
            await RefreshViewsAsync(record, data, budget, now, cancellationToken)
                .ConfigureAwait(false);

            YouTubePlaylistCache cache = LoadCache();
            pass.Planned = Pending(Plan(record), cache);
            await FileAsync(pass, cache, budget, cancellationToken, () => SaveCache(cache))
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (YouTubeListQuota.IsRefused(exception))
        {
            if (YouTubeListQuota.IsExhausted(exception))
            {
                DateTimeOffset resume = YouTubeListQuota.ResumeAt(Clock());
                units.PauseLibrary(resume, Clock());
                logger.LogWarning(
                    exception,
                    "YouTube quota is exhausted. The library pass waits until {ResumeAt:o}. Uploads continue.",
                    resume
                );
            }
            else
            {
                // The day's quota is still there. The next pass, one LibraryInterval on, carries on.
                logger.LogWarning(
                    exception,
                    "YouTube rate-limited the library pass. The day's quota is not spent, so nothing is paused. The next pass runs in {Interval}.",
                    settings.YouTube.LibraryInterval
                );
            }
        }
        finally
        {
            index.Save(indexPath);
        }

        logger.LogInformation(
            "YouTube library pass: {New} new channel video(s), {Recorded} recorded, {Unresolved} unresolved, {Filed} of {Planned} playlist inserts, {Units} units.",
            pass.NewVideos,
            pass.Recorded,
            pass.Unresolved,
            pass.Filed,
            pass.Planned.Count,
            pass.UnitsSpent
        );
        return pass;
    }

    /// <summary>
    /// The token store key of the library consent: <c>{ChannelId}-library</c>. The key is part of
    /// a file name, so it must not hold a colon: the earlier <c>{ChannelId}:library</c> became an NTFS
    /// alternate data stream of the upload token's file, and every upload token refresh rewrote
    /// that file and deleted the consent (production, 2026-10-07).
    /// </summary>
    public static string LibraryUser(AppSettings settings) =>
        string.IsNullOrWhiteSpace(settings?.YouTube?.ChannelId)
            ? "heroesreplay-library"
            : settings.YouTube.ChannelId + "-library";

    private YouTubeLibraryPass Skip(
        string code,
        string reason,
        DateTimeOffset? retryAt,
        LogLevel level = LogLevel.Information
    )
    {
        logger.Log(level, "YouTube library pass skipped: {Reason}.", reason);
        return new YouTubeLibraryPass
        {
            Skipped = reason,
            SkipCode = code,
            RetryAt = retryAt,
        };
    }

    /// <summary>
    /// A scheduled upload can fall past the uploads page the pass reads before it goes public.
    /// Recorded videos whose publish time has passed (within <see cref="ScheduledLookback"/>) and
    /// are not public yet get their privacy by id, 50 per call, so they are filed wherever they sit.
    /// </summary>
    internal static readonly TimeSpan ScheduledLookback = TimeSpan.FromDays(30);

    private async Task RefreshScheduledAsync(
        Dictionary<string, YouTubeLibraryVideo> record,
        string recordPath,
        Budget budget,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        List<YouTubeLibraryVideo> due = record
            .Values.Where(video =>
                video.PublishAt is DateTimeOffset at
                && at <= now
                && at >= now - ScheduledLookback
                && !string.Equals(video.PrivacyStatus, "public", StringComparison.Ordinal)
            )
            .OrderBy(video => video.PublishAt)
            .ToList();
        TimeSpan grace = PublicationTally.ConfirmGrace(settings.YouTube.LibraryInterval);
        var late = new List<string>();
        foreach (YouTubeLibraryVideo[] batch in due.Chunk(50))
        {
            if (!budget.TrySpend(YouTubeQuotaUnits.List))
            {
                return;
            }

            IReadOnlyDictionary<string, YouTubeVideoStatus> statuses = await playlists
                .StatusAsync(batch.Select(video => video.VideoId).ToList(), cancellationToken)
                .ConfigureAwait(false);
            foreach (YouTubeLibraryVideo video in batch)
            {
                statuses.TryGetValue(video.VideoId, out YouTubeVideoStatus status);
                string privacy = status?.PrivacyStatus;
                if (
                    !string.IsNullOrWhiteSpace(privacy)
                    && !string.Equals(video.PrivacyStatus, privacy, StringComparison.Ordinal)
                )
                {
                    video.PrivacyStatus = privacy;
                    YouTubeLibraryRecord.Append(recordPath, video);
                }

                if (
                    !string.Equals(privacy, "public", StringComparison.Ordinal)
                    && now - video.PublishAt.Value > grace
                )
                {
                    late.Add(DescribeLate(video, status));
                }
            }
        }

        if (late.Count > 0)
        {
            logger.LogWarning(
                "YouTube still reports {Count} scheduled video(s) not public more than {Grace} after their publish time: {Videos}. YouTube keeps every videos.insert from an unaudited API project private; if these show locked private in Studio, the Google project needs the YouTube API audit. A rejected or failed upload status means YouTube did not keep the video.",
                late.Count,
                grace,
                string.Join("; ", late.Take(10))
            );
        }
    }

    /// <summary>
    /// Reads the view count of public videos uploaded inside <c>YouTube:LibraryViewsWindow</c>
    /// whose count is missing or older than <c>LibraryViewsMaxAge</c> (#608): the ones never read
    /// first, then the oldest read, 50 a call, at most <c>LibraryViewCallsPerPass</c> calls. The
    /// counts go to <c>Data\youtube-views.json</c>; the record is not touched. A day's reads for
    /// 6,500 videos are about 130 units.
    /// </summary>
    private async Task RefreshViewsAsync(
        Dictionary<string, YouTubeLibraryVideo> record,
        string data,
        Budget budget,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        YouTubeSettings youtube = settings.YouTube;
        if (!youtube.LibraryViews || youtube.LibraryViewCallsPerPass <= 0)
        {
            return;
        }

        string path = YouTubeViewStore.PathFor(data);
        YouTubeViewStore store = YouTubeViewStore.Load(path);
        List<string> due = record
            .Values.Where(video =>
                string.Equals(video.PrivacyStatus, "public", StringComparison.Ordinal)
                && (video.UploadedAt ?? video.PublishAt) is DateTimeOffset uploaded
                && now - uploaded <= youtube.LibraryViewsWindow
                && (
                    !store.Videos.TryGetValue(video.VideoId, out YouTubeViewCount count)
                    || now - count.ReadAt >= youtube.LibraryViewsMaxAge
                )
            )
            .OrderBy(video =>
                store.Videos.TryGetValue(video.VideoId, out YouTubeViewCount count)
                    ? count.ReadAt
                    : DateTimeOffset.MinValue
            )
            .ThenBy(video => video.VideoId, StringComparer.Ordinal)
            .Select(video => video.VideoId)
            .Take(youtube.LibraryViewCallsPerPass * 50)
            .ToList();
        int read = 0;
        try
        {
            foreach (string[] batch in due.Chunk(50))
            {
                if (!budget.TrySpend(YouTubeQuotaUnits.List))
                {
                    break;
                }

                IReadOnlyDictionary<string, long> views = await playlists
                    .ViewsAsync(batch, cancellationToken)
                    .ConfigureAwait(false);
                foreach (KeyValuePair<string, long> video in views)
                {
                    store.Videos[video.Key] = new YouTubeViewCount
                    {
                        Views = video.Value,
                        ReadAt = now,
                    };
                    read++;
                }
            }
        }
        finally
        {
            // What was read before a quota refusal or a stop is kept.
            if (read > 0)
            {
                store.Save(path);
                logger.LogInformation(
                    "Read the view count of {Read} of {Due} video(s) due; {Known} known in {File}.",
                    read,
                    due.Count,
                    store.Videos.Count,
                    YouTubeViewStore.FileName
                );
            }
        }
    }

    private static string DescribeLate(YouTubeLibraryVideo video, YouTubeVideoStatus status)
    {
        if (status == null)
        {
            return video.VideoId + " (not returned: deleted, or not visible to this consent)";
        }

        var parts = new List<string>
        {
            status.PrivacyStatus ?? "no privacy",
            "upload " + (status.UploadStatus ?? "unknown"),
            status.PublishAt is DateTimeOffset at
                ? "publishAt " + at.ToString("u", System.Globalization.CultureInfo.InvariantCulture)
                : "no publishAt",
        };
        if (!string.IsNullOrWhiteSpace(status.RejectionReason))
        {
            parts.Add("rejected " + status.RejectionReason);
        }

        if (!string.IsNullOrWhiteSpace(status.FailureReason))
        {
            parts.Add("failed " + status.FailureReason);
        }

        return video.VideoId + " (" + string.Join(", ", parts) + ")";
    }

    private async Task ListUploadsAsync(
        YouTubeUploadsIndex index,
        Dictionary<string, YouTubeLibraryVideo> record,
        string recordPath,
        Budget budget,
        YouTubeLibraryPass pass,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(index.PlaylistId))
        {
            if (!budget.TrySpend(YouTubeQuotaUnits.List))
            {
                return;
            }

            index.PlaylistId = await playlists
                .UploadsPlaylistIdAsync(cancellationToken)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(index.PlaylistId))
            {
                logger.LogWarning(
                    "YouTube channel {Channel} has no uploads playlist.",
                    settings.YouTube?.ChannelId
                );
                return;
            }
        }

        // A new fact (the draft note, the named player) is read from every page once, so the
        // videos already in the record pick it up. That costs one unit per 50 videos.
        if (index.FactsVersion < YouTubeVideoFacts.Version)
        {
            index.ListedToEnd = false;
        }

        string catalog = YouTubeReplayCatalog.PathFor(settings.Location?.DataDirectory);
        var seen = new HashSet<string>(index.VideoIds, StringComparer.Ordinal);
        var waiting = index.Unresolved.ToDictionary(
            item => item.Video.VideoId,
            StringComparer.Ordinal
        );
        string pageToken = null;
        do
        {
            if (!budget.TrySpend(YouTubeQuotaUnits.List))
            {
                break;
            }

            YouTubeUploadsPage page = await playlists
                .UploadsAsync(index.PlaylistId, pageToken, cancellationToken)
                .ConfigureAwait(false);
            int newOnPage = 0;
            foreach (YouTubeUploadedVideo video in page?.Videos ?? [])
            {
                if (string.IsNullOrWhiteSpace(video?.VideoId))
                {
                    continue;
                }

                string videoId = video.VideoId.Trim();
                if (seen.Add(videoId))
                {
                    newOnPage++;
                }

                // A clip names its replay too, but only the full match keeps spectate away (#535).
                if (!YouTubeVideoFacts.IsClip(video.Description))
                {
                    foreach (int id in YouTubeReplayMatch.IdsIn(video.Title, video.Description))
                    {
                        YouTubeReplayCatalog.Remember(catalog, id);
                    }
                }

                Learn(video, videoId, record, recordPath, waiting, index, pass, now);
            }

            pass.NewVideos += newOnPage;
            pageToken = page?.NextPageToken;
            if (string.IsNullOrEmpty(pageToken))
            {
                index.ListedToEnd = true;
                index.FactsVersion = YouTubeVideoFacts.Version;
            }
            else if (newOnPage == 0 && index.ListedToEnd)
            {
                pageToken = null;
            }
        } while (!string.IsNullOrEmpty(pageToken));

        index.VideoIds = seen.ToList();
    }

    private static void Learn(
        YouTubeUploadedVideo video,
        string videoId,
        Dictionary<string, YouTubeLibraryVideo> record,
        string recordPath,
        Dictionary<string, YouTubeUnresolvedVideo> waiting,
        YouTubeUploadsIndex index,
        YouTubeLibraryPass pass,
        DateTimeOffset now
    )
    {
        string privacy = video.PrivacyStatus;
        YouTubeLibraryVideo facts = YouTubeVideoFacts.Read(
            videoId,
            video.Title,
            video.Description,
            privacy
        );
        if (record.TryGetValue(videoId, out YouTubeLibraryVideo known))
        {
            // A scheduled upload is recorded private and becomes public later.
            bool changed =
                !string.IsNullOrWhiteSpace(privacy)
                && !string.Equals(known.PrivacyStatus, privacy, StringComparison.Ordinal);
            if (changed)
            {
                known.PrivacyStatus = privacy;
            }

            // A line written before the record kept the draft note or the named player.
            if (YouTubeVideoFacts.Learn(known, facts) || changed)
            {
                YouTubeLibraryRecord.Append(recordPath, known);
            }

            return;
        }

        if (waiting.TryGetValue(videoId, out YouTubeUnresolvedVideo pending))
        {
            if (!string.IsNullOrWhiteSpace(privacy))
            {
                pending.Video.PrivacyStatus = privacy;
            }

            YouTubeVideoFacts.Learn(pending.Video, facts);
            return;
        }

        if (facts.IsResolved)
        {
            facts.UploadedAt = video.PublishedAt;
            YouTubeLibraryRecord.Append(recordPath, facts);
            record[videoId] = facts;
            pass.Recorded++;
            return;
        }

        facts.UploadedAt = video.PublishedAt;
        var unresolved = new YouTubeUnresolvedVideo { Video = facts, NextAttemptAt = now };
        index.Unresolved.Add(unresolved);
        waiting[videoId] = unresolved;
    }

    private async Task ResolveAsync(
        YouTubeUploadsIndex index,
        Dictionary<string, YouTubeLibraryVideo> record,
        string recordPath,
        YouTubeLibraryPass pass,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var waiting = new HashSet<string>(
            index.Unresolved.Select(item => item.Video.VideoId),
            StringComparer.Ordinal
        );
        foreach (YouTubeLibraryVideo video in record.Values)
        {
            // An inserted clip has no build. Heroes Profile has it.
            if (!video.IsResolved && video.ReplayId is > 0 && waiting.Add(video.VideoId))
            {
                index.Unresolved.Add(
                    new YouTubeUnresolvedVideo
                    {
                        Video = JsonSerializer.Deserialize(
                            JsonSerializer.Serialize(
                                video,
                                YouTubeJsonContext.Default.YouTubeLibraryVideo
                            ),
                            YouTubeJsonContext.Default.YouTubeLibraryVideo
                        ),
                        NextAttemptAt = now,
                    }
                );
            }
        }

        int limit = Math.Max(0, settings.YouTube?.LibraryLookupsPerPass ?? 0);
        int lookups = 0;
        foreach (YouTubeUnresolvedVideo item in index.Unresolved.ToList())
        {
            if (item.NextAttemptAt > now)
            {
                continue;
            }

            if (item.Video.ReplayId is not int replayId || replayId <= 0)
            {
                // No replay id in the title or description. Nothing can resolve it.
                item.NextAttemptAt = DateTimeOffset.MaxValue;
                continue;
            }

            if (heroesProfile == null || lookups >= limit)
            {
                break;
            }

            lookups++;
            try
            {
                HeroesProfileReplay replay = await heroesProfile
                    .GetReplayByIdAsync(replayId)
                    .ConfigureAwait(false);
                YouTubeVideoFacts.Fill(item.Video, replay);
                if (replay != null && YouTubeVideoFacts.NeedsRank(item.Video))
                {
                    await heroesProfile
                        .EnrichRankAsync(replay, cancellationToken)
                        .ConfigureAwait(false);
                    YouTubeVideoFacts.Fill(item.Video, replay);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "Could not look up replay {ReplayId} for YouTube video {VideoId}.",
                    replayId,
                    item.Video.VideoId
                );
            }

            if (item.Video.IsResolved)
            {
                YouTubeLibraryRecord.Append(recordPath, item.Video);
                record[item.Video.VideoId] = item.Video;
                index.Unresolved.Remove(item);
                pass.Recorded++;
                continue;
            }

            item.Attempts++;
            item.NextAttemptAt = now + YouTubeUploadsIndex.RetryAfter(item.Attempts);
            logger.LogInformation(
                "YouTube video {VideoId} (replay {ReplayId}) is not resolved. Next try {NextAttemptAt:o}.",
                item.Video.VideoId,
                replayId,
                item.NextAttemptAt
            );
        }

        pass.Unresolved = index.Unresolved.Count;
    }

    /// <summary>
    /// The record's resolved public videos, then each uploaded context entry the record does
    /// not have yet.
    /// </summary>
    private IReadOnlyList<YouTubeLibraryItem> Plan(
        IReadOnlyDictionary<string, YouTubeLibraryVideo> record
    )
    {
        var videos = record.Values.Where(video => video.IsResolved).ToList();
        foreach (YouTubeEntry entry in ReadUploadedEntries())
        {
            if (
                !string.IsNullOrWhiteSpace(entry.VideoId)
                && !record.ContainsKey(entry.VideoId.Trim())
            )
            {
                videos.Add(YouTubeLibraryRecord.FromEntry(entry, uploadedAt: null));
            }
        }

        return YouTubeLibraryPlanner.Plan(videos, settings.YouTube?.Playlists);
    }

    private static IReadOnlyList<YouTubeLibraryItem> Pending(
        IReadOnlyList<YouTubeLibraryItem> items,
        YouTubePlaylistCache cache
    )
    {
        var filed = new HashSet<string>(cache.FiledVideoIds ?? [], StringComparer.Ordinal);
        return items.Where(item => !filed.Contains(FiledKey(item))).ToList();
    }

    /// <summary>
    /// Files <see cref="YouTubeLibraryPass.Planned"/>. Items whose playlist already exists go
    /// first, so a backlog is never held behind playlist creation. Then at most
    /// <c>YouTube:LibraryMaxNewPlaylistsPerPass</c> playlists are created, the one the most
    /// items wait for first, each followed by its items. YouTube throttles <c>playlists.insert</c>
    /// on its own (a 429 while the day's quota is far from spent, production 2026-10-08): that
    /// ends the creates for this pass only, and the items still waiting stay planned.
    /// A throttled <c>playlistItems.insert</c> still ends the whole pass.
    /// </summary>
    private async Task FileAsync(
        YouTubeLibraryPass pass,
        YouTubePlaylistCache cache,
        Budget budget,
        CancellationToken cancellationToken,
        Action persist
    )
    {
        cache.PlaylistIds ??= new Dictionary<string, string>(StringComparer.Ordinal);
        cache.FiledVideoIds ??= new List<string>();
        IReadOnlyList<YouTubeLibraryItem> items = pass.Planned;
        var filed = new HashSet<string>(cache.FiledVideoIds, StringComparer.Ordinal);
        List<YouTubeLibraryItem> pending = items
            .Where(item =>
                !string.IsNullOrWhiteSpace(item?.VideoId)
                && !string.IsNullOrWhiteSpace(item.PlaylistTitle)
                && filed.Add(FiledKey(item))
            )
            .ToList();
        int failures = 0;
        bool wrote = false;

        // YouTube throttles playlist writes sent back to back, whatever quota is left.
        async Task SpaceWriteAsync()
        {
            TimeSpan spacing = settings.YouTube.LibraryWriteSpacing;
            if (wrote && spacing > TimeSpan.Zero)
            {
                await Delay(spacing, cancellationToken).ConfigureAwait(false);
            }

            wrote = true;
        }

        // False ends the filing: the day's units are spent, or too many failures in a row.
        // A throttled or exhausted insert is thrown to the pass, which ends it.
        async Task<bool> FileOneAsync(YouTubeLibraryItem item, string playlistId)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!budget.TrySpend(YouTubeQuotaUnits.PlaylistItemInsert))
            {
                return false;
            }

            await SpaceWriteAsync().ConfigureAwait(false);
            try
            {
                await playlists
                    .InsertAsync(playlistId, item.VideoId.Trim(), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (!YouTubeListQuota.IsRefused(exception))
            {
                logger.LogWarning(
                    exception,
                    "Could not file {VideoId} into {Playlist}.",
                    item.VideoId,
                    item.PlaylistTitle
                );
                return !Failed();
            }

            cache.FiledVideoIds.Add(FiledKey(item));
            pass.Filed++;
            failures = 0;
            persist();
            logger.LogInformation(
                "Filed {VideoId} into {Playlist}.",
                item.VideoId,
                item.PlaylistTitle
            );
            return true;
        }

        bool Failed()
        {
            failures++;
            if (failures < FailuresBeforeStop)
            {
                return false;
            }

            logger.LogWarning(
                "YouTube library filing stopped after {Failures} failures in a row.",
                failures
            );
            return true;
        }

        // A title missing from the cache may still be on the channel (created by a run whose
        // cache write was lost, or by hand): one playlists.list (mine) before any create.
        List<string> missing = pending
            .Select(item => item.PlaylistTitle)
            .Where(title => KnownPlaylist(cache, title) == null)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        bool stopped = false;
        if (missing.Count > 0)
        {
            stopped = !await ListPlaylistsAsync(cache, missing, budget, cancellationToken)
                .ConfigureAwait(false);
            persist();
        }

        // 1. Playlists that exist.
        foreach (YouTubeLibraryItem item in pending)
        {
            if (stopped)
            {
                break;
            }

            if (KnownPlaylist(cache, item.PlaylistTitle) is string playlistId)
            {
                stopped = !await FileOneAsync(item, playlistId).ConfigureAwait(false);
            }
        }

        // 2. New playlists: the one the most items wait for first, then the one with the
        // newest video (the plan is newest first, and GroupBy keeps that order on a tie).
        List<IGrouping<string, YouTubeLibraryItem>> create = pending
            .Where(item => KnownPlaylist(cache, item.PlaylistTitle) == null)
            .GroupBy(item => item.PlaylistTitle, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .ToList();
        int cap = Math.Max(0, settings.YouTube.LibraryMaxNewPlaylistsPerPass);
        int attempts = 0;
        Exception throttle = null;
        var waiting = new List<IGrouping<string, YouTubeLibraryItem>>();
        foreach (IGrouping<string, YouTubeLibraryItem> group in create)
        {
            if (stopped)
            {
                break;
            }

            if (throttle != null || attempts >= cap)
            {
                waiting.Add(group);
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!budget.TrySpend(YouTubeQuotaUnits.PlaylistInsert))
            {
                break;
            }

            attempts++;
            await SpaceWriteAsync().ConfigureAwait(false);
            string playlistId;
            try
            {
                playlistId = await playlists
                    .CreateAsync(group.Key, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
                when (YouTubeListQuota.Classify(exception) == YouTubeQuotaRefusal.RateLimited)
            {
                // Creation is throttled, not filing. Nothing is cached for this title.
                throttle = exception;
                waiting.Add(group);
                continue;
            }
            catch (Exception exception) when (!YouTubeListQuota.IsRefused(exception))
            {
                logger.LogWarning(
                    exception,
                    "Could not create YouTube playlist {Playlist}; {Count} insert(s) wait for it.",
                    group.Key,
                    group.Count()
                );
                stopped = Failed();
                continue;
            }

            if (string.IsNullOrWhiteSpace(playlistId))
            {
                logger.LogWarning(
                    "YouTube returned no id for the new playlist {Playlist}; {Count} insert(s) wait for it.",
                    group.Key,
                    group.Count()
                );
                stopped = Failed();
                continue;
            }

            cache.PlaylistIds[group.Key] = playlistId;
            persist();
            foreach (YouTubeLibraryItem item in group)
            {
                if (!await FileOneAsync(item, playlistId).ConfigureAwait(false))
                {
                    stopped = true;
                    break;
                }
            }
        }

        if (waiting.Count > 0)
        {
            int waitingItems = waiting.Sum(group => group.Count());
            string titles = DescribeWaiting(waiting);
            if (throttle != null)
            {
                logger.LogWarning(
                    "YouTube throttled playlist creation (playlists.insert): {Error} {Items} playlist insert(s) wait for {Count} new playlist(s): {Titles}. Filing into existing playlists went on ({Filed} filed this pass). The next pass tries the creates again in {Interval}.",
                    throttle.Message,
                    waitingItems,
                    waiting.Count,
                    titles,
                    pass.Filed,
                    settings.YouTube.LibraryInterval
                );
            }
            else
            {
                logger.LogInformation(
                    "{Items} playlist insert(s) wait for {Count} new playlist(s) past YouTube:LibraryMaxNewPlaylistsPerPass ({Cap}); later passes create them: {Titles}.",
                    waitingItems,
                    waiting.Count,
                    cap,
                    titles
                );
            }
        }

        if (budget.Spent)
        {
            logger.LogInformation(
                "YouTube library pass used its units for today. {Left} playlist insert(s) wait for a later pass.",
                items.Count - pass.Filed
            );
        }
    }

    private static string DescribeWaiting(
        IReadOnlyList<IGrouping<string, YouTubeLibraryItem>> waiting
    )
    {
        const int Shown = 10;
        string titles = string.Join(
            "; ",
            waiting.Take(Shown).Select(group => $"{group.Key} ({group.Count()})")
        );
        return waiting.Count > Shown ? $"{titles}; and {waiting.Count - Shown} more" : titles;
    }

    private static string KnownPlaylist(YouTubePlaylistCache cache, string title) =>
        cache.PlaylistIds.TryGetValue(title, out string id) && !string.IsNullOrWhiteSpace(id)
            ? id
            : null;

    /// <summary>
    /// Reads every page of the channel's playlists (<c>mine</c>, 1 unit per 50) into the cache.
    /// A <paramref name="wanted"/> title also matches a channel playlist that differs only in
    /// case or spacing, so the pass never creates a second playlist of the same name.
    /// </summary>
    private async Task<bool> ListPlaylistsAsync(
        YouTubePlaylistCache cache,
        IReadOnlyList<string> wanted,
        Budget budget,
        CancellationToken cancellationToken
    )
    {
        var listed = new List<YouTubePlaylist>();
        string pageToken = null;
        do
        {
            if (!budget.TrySpend(YouTubeQuotaUnits.List))
            {
                return false;
            }

            YouTubePlaylistsPage page = await playlists
                .PlaylistsAsync(pageToken, cancellationToken)
                .ConfigureAwait(false);
            foreach (YouTubePlaylist playlist in page?.Playlists ?? [])
            {
                if (
                    !string.IsNullOrWhiteSpace(playlist?.Title)
                    && !string.IsNullOrWhiteSpace(playlist.Id)
                )
                {
                    listed.Add(playlist);
                    cache.PlaylistIds.TryAdd(playlist.Title, playlist.Id);
                }
            }

            pageToken = page?.NextPageToken;
        } while (!string.IsNullOrEmpty(pageToken));

        foreach (string title in wanted)
        {
            if (KnownPlaylist(cache, title) != null)
            {
                continue;
            }

            YouTubePlaylist same = listed.FirstOrDefault(playlist =>
                string.Equals(
                    NormalTitle(playlist.Title),
                    NormalTitle(title),
                    StringComparison.OrdinalIgnoreCase
                )
            );
            if (same != null)
            {
                cache.PlaylistIds[title] = same.Id;
                logger.LogInformation(
                    "Filing {Playlist} into the channel's playlist {Title} ({PlaylistId}).",
                    title,
                    same.Title,
                    same.Id
                );
            }
        }

        foreach (
            IGrouping<string, YouTubePlaylist> twins in listed
                .GroupBy(playlist => NormalTitle(playlist.Title), StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
        )
        {
            logger.LogWarning(
                "The YouTube channel has {Count} playlists titled {Title} ({PlaylistIds}). The library pass files into {Used}; delete the others in YouTube Studio.",
                twins.Count(),
                twins.Key,
                string.Join(", ", twins.Select(playlist => playlist.Id)),
                KnownPlaylist(cache, twins.First().Title)
            );
        }

        return true;
    }

    private static string NormalTitle(string title) =>
        string.Join(
            ' ',
            (title ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
        );

    private async Task<YouTubeLibraryPass> DryRunAsync(
        string data,
        YouTubeQuotaUnits units,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        Dictionary<string, YouTubeLibraryVideo> record = YouTubeLibraryRecord.Read(
            YouTubeLibraryRecord.PathFor(data)
        );
        YouTubeUploadsIndex index = YouTubeUploadsIndex.Load(YouTubeUploadsIndex.PathFor(data));
        IReadOnlyList<YouTubeLibraryItem> items = Pending(Plan(record), LoadCache());
        YouTubeQuotaDay day = units.Read(now);
        var due = index.Unresolved.Where(item => item.NextAttemptAt <= now).ToList();
        string json = JsonSerializer.Serialize(
            new YouTubeLibraryDryRun(
                Simulated: true,
                Recorded: record.Count,
                Planned: items.Count,
                InsertUnits: items.Count * YouTubeQuotaUnits.PlaylistItemInsert,
                Playlists: items
                    .GroupBy(item => item.PlaylistTitle, StringComparer.Ordinal)
                    .Select(group => new YouTubeLibraryDryRunPlaylist(group.Key, group.Count()))
                    .ToList(),
                Items: items,
                Discovery: new YouTubeLibraryDryRunDiscovery(
                    WouldList: true,
                    UploadsPlaylistKnown: !string.IsNullOrWhiteSpace(index.PlaylistId),
                    ListedToEnd: index.ListedToEnd,
                    KnownVideos: index.VideoIds.Count,
                    Unresolved: index.Unresolved.Count,
                    HeroesProfileLookups: Math.Min(
                        due.Count,
                        Math.Max(0, settings.YouTube?.LibraryLookupsPerPass ?? 0)
                    ),
                    WouldResolve: due.Select(item => new YouTubeLibraryDryRunLookup(
                            item.Video.VideoId,
                            item.Video.ReplayId
                        ))
                        .ToList()
                ),
                Units: new YouTubeLibraryDryRunUnits(
                    day.QuotaDay,
                    day.UploadCalls,
                    day.LibraryUnits,
                    units.LibraryRoom(day)
                )
            ),
            YouTubeJsonContext.Indented.YouTubeLibraryDryRun
        );
        await File.WriteAllTextAsync(Path.Combine(data, DryRunFileName), json, cancellationToken)
            .ConfigureAwait(false);
        logger.LogInformation(
            "YouTube library dry-run planned {Count} playlist inserts from {Recorded} recorded videos. YouTube was not called.",
            items.Count,
            record.Count
        );
        return new YouTubeLibraryPass
        {
            DryRun = true,
            Planned = items,
            Unresolved = index.Unresolved.Count,
        };
    }

    private List<YouTubeEntry> ReadUploadedEntries()
    {
        var entries = new List<YouTubeEntry>();
        string contexts = settings.ContextsDirectory;
        if (string.IsNullOrWhiteSpace(contexts) || !Directory.Exists(contexts))
        {
            return entries;
        }

        string uploadedName = settings.YouTube?.EntryFileNameUploaded;
        if (string.IsNullOrWhiteSpace(uploadedName))
        {
            uploadedName = "youtube-entry-uploaded.json";
        }

        foreach (
            string path in Directory.EnumerateFiles(
                contexts,
                uploadedName,
                SearchOption.AllDirectories
            )
        )
        {
            try
            {
                YouTubeEntry entry = JsonSerializer.Deserialize(
                    File.ReadAllText(path),
                    YouTubeJsonContext.Default.YouTubeEntry
                );
                if (entry != null)
                {
                    entries.Add(entry);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException)
            {
                logger.LogWarning(exception, "Could not read YouTube entry {Path}.", path);
            }
        }

        return entries;
    }

    private YouTubePlaylistCache LoadCache()
    {
        string json = DurableFile.ReadOrAside(CachePath());
        if (string.IsNullOrWhiteSpace(json))
        {
            return new YouTubePlaylistCache();
        }

        try
        {
            return JsonSerializer.Deserialize(json, YouTubeJsonContext.Default.YouTubePlaylistCache)
                ?? new YouTubePlaylistCache();
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Ignoring unreadable playlist cache {Path}.", CachePath());
            DurableFile.Aside(CachePath());
            return new YouTubePlaylistCache();
        }
    }

    private void SaveCache(YouTubePlaylistCache cache) =>
        DurableFile.Replace(
            CachePath(),
            JsonSerializer.Serialize(cache, YouTubeJsonContext.Indented.YouTubePlaylistCache)
        );

    private string CachePath()
    {
        string directory = settings.Location?.DataDirectory;
        return string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, CacheFileName);
    }

    private static string FiledKey(YouTubeLibraryItem item) =>
        (item?.PlaylistTitle ?? string.Empty) + "\n" + (item?.VideoId?.Trim() ?? string.Empty);

    /// <summary>
    /// Reserves units in the shared ledger and counts them on the pass. Once a reservation
    /// fails, every later one in the pass fails too.
    /// </summary>
    private sealed class Budget(
        YouTubeQuotaUnits units,
        Func<DateTimeOffset> clock,
        YouTubeLibraryPass pass
    )
    {
        public bool Spent { get; private set; }

        public bool TrySpend(int cost)
        {
            if (Spent || !units.TrySpendLibrary(cost, clock()))
            {
                Spent = true;
                return false;
            }

            pass.UnitsSpent += cost;
            return true;
        }
    }
}
