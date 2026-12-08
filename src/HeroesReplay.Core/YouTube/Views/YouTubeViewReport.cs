using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HeroesReplay.Core.YouTube.Metadata;
using HeroesReplay.Core.YouTube.Playlists;

namespace HeroesReplay.Core.YouTube.Views;

/// <summary>One group of videos in the report: how many have a count, and how their views spread.</summary>
public sealed record YouTubeViewGroup(
    string Name,
    int Videos,
    long Views,
    double Mean,
    long Median
);

/// <summary>
/// What the channel's videos were watched, by kind (#608): match spectate, hero gameplay and
/// clips, then each kind by the week it was uploaded, and hero gameplay by hero. It reads only the
/// library record and the stored view counts; a video without a count is left out and counted
/// as such.
/// </summary>
public sealed class YouTubeViewReport
{
    public const string Clips = "Clips";

    public IReadOnlyList<YouTubeViewGroup> Kinds { get; init; } = Array.Empty<YouTubeViewGroup>();

    /// <summary>Each kind by upload week (the Monday, UTC), newest week first.</summary>
    public IReadOnlyList<YouTubeViewGroup> Weeks { get; init; } = Array.Empty<YouTubeViewGroup>();

    /// <summary>Hero gameplay by hero, most watched on average first, for heroes with enough videos.</summary>
    public IReadOnlyList<YouTubeViewGroup> Heroes { get; init; } = Array.Empty<YouTubeViewGroup>();

    /// <summary>Public videos in the record.</summary>
    public int PublicVideos { get; init; }

    /// <summary>Public videos with no view count read yet.</summary>
    public int Uncounted { get; init; }

    public DateTimeOffset? OldestRead { get; init; }

    public DateTimeOffset? NewestRead { get; init; }

    /// <summary>The kind of video a record line is: a clip, hero gameplay (a focus pick or a request that named a player), or a match spectate.</summary>
    public static string KindOf(YouTubeLibraryVideo video) =>
        video.IsClip ? Clips
        : !string.IsNullOrWhiteSpace(video.HeroFocus) || !string.IsNullOrWhiteSpace(video.FocusHero)
            ? HeroGameplayTitle.Mode
        : MatchSpectateTitle.Mode;

    public static YouTubeViewReport Build(
        IEnumerable<YouTubeLibraryVideo> record,
        YouTubeViewStore views,
        int weeks = 8,
        int minHeroVideos = 3
    )
    {
        views ??= new YouTubeViewStore();
        List<YouTubeLibraryVideo> visible = (record ?? Array.Empty<YouTubeLibraryVideo>())
            .Where(video =>
                !string.IsNullOrWhiteSpace(video?.VideoId)
                && string.Equals(video.PrivacyStatus, "public", StringComparison.OrdinalIgnoreCase)
            )
            .ToList();
        List<(YouTubeLibraryVideo Video, YouTubeViewCount Count)> counted = visible
            .Where(video => views.Videos.ContainsKey(video.VideoId))
            .Select(video => (video, views.Videos[video.VideoId]))
            .ToList();

        string[] order = { MatchSpectateTitle.Mode, HeroGameplayTitle.Mode, Clips };
        List<YouTubeViewGroup> kinds = order
            .Select(kind =>
                Group(kind, counted.Where(row => KindOf(row.Video) == kind).Select(Views))
            )
            .Where(group => group.Videos > 0)
            .ToList();

        List<YouTubeViewGroup> byWeek = counted
            .Where(row => row.Video.UploadedAt != null)
            .GroupBy(row => (Week: Monday(row.Video.UploadedAt.Value), Kind: KindOf(row.Video)))
            .OrderByDescending(group => group.Key.Week)
            .ThenBy(group => Array.IndexOf(order, group.Key.Kind))
            .Select(group =>
                Group(
                    group.Key.Week.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        + " "
                        + group.Key.Kind,
                    group.Select(Views)
                )
            )
            .Take(Math.Max(0, weeks) * order.Length)
            .ToList();

        List<YouTubeViewGroup> heroes = counted
            .Where(row => KindOf(row.Video) == HeroGameplayTitle.Mode)
            .GroupBy(
                row => (row.Video.HeroFocus ?? row.Video.FocusHero).Trim(),
                StringComparer.OrdinalIgnoreCase
            )
            .Where(group => group.Count() >= Math.Max(1, minHeroVideos))
            .Select(group => Group(group.Key, group.Select(Views)))
            .OrderByDescending(group => group.Mean)
            .ThenBy(group => group.Name, StringComparer.Ordinal)
            .ToList();

        return new YouTubeViewReport
        {
            Kinds = kinds,
            Weeks = byWeek,
            Heroes = heroes,
            PublicVideos = visible.Count,
            Uncounted = visible.Count - counted.Count,
            OldestRead = counted.Count == 0 ? null : counted.Min(row => row.Count.ReadAt),
            NewestRead = counted.Count == 0 ? null : counted.Max(row => row.Count.ReadAt),
        };
    }

    public string Text()
    {
        var text = new StringBuilder();
        text.AppendLine(
            $"Public videos: {PublicVideos}, {PublicVideos - Uncounted} with a view count, {Uncounted} not read yet."
        );
        if (OldestRead is DateTimeOffset oldest && NewestRead is DateTimeOffset newest)
        {
            text.AppendLine($"Counts read between {oldest:u} and {newest:u}.");
        }

        if (Kinds.Count == 0)
        {
            text.AppendLine(
                "No view counts yet. The library pass reads them (YouTube:LibraryViews), a day's worth at a time."
            );
            return text.ToString().TrimEnd();
        }

        Table(text, "By kind of video", Kinds);
        Table(text, "By upload week (Monday, UTC)", Weeks);
        Table(text, "Hero gameplay by hero", Heroes);
        return text.ToString().TrimEnd();
    }

    private static void Table(
        StringBuilder text,
        string heading,
        IReadOnlyList<YouTubeViewGroup> rows
    )
    {
        if (rows.Count == 0)
        {
            return;
        }

        int width = Math.Max(4, rows.Max(row => row.Name.Length));
        text.AppendLine();
        text.AppendLine(heading + ":");
        text.AppendLine(
            $"  {"".PadRight(width)}  {"videos", 7}  {"views", 9}  {"mean", 8}  {"median", 7}"
        );
        foreach (YouTubeViewGroup row in rows)
        {
            text.AppendLine(
                string.Format(
                    CultureInfo.InvariantCulture,
                    "  {0}  {1,7}  {2,9}  {3,8:0.0}  {4,7}",
                    row.Name.PadRight(width),
                    row.Videos,
                    row.Views,
                    row.Mean,
                    row.Median
                )
            );
        }
    }

    private static long Views((YouTubeLibraryVideo Video, YouTubeViewCount Count) row) =>
        row.Count.Views;

    private static YouTubeViewGroup Group(string name, IEnumerable<long> values)
    {
        long[] sorted = values.OrderBy(value => value).ToArray();
        return sorted.Length == 0
            ? new YouTubeViewGroup(name, 0, 0, 0, 0)
            : new YouTubeViewGroup(
                name,
                sorted.Length,
                sorted.Sum(),
                Math.Round(sorted.Average(), 1),
                sorted[sorted.Length / 2]
            );
    }

    private static DateTime Monday(DateTimeOffset uploaded)
    {
        DateTime day = uploaded.UtcDateTime.Date;
        return day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
    }
}
