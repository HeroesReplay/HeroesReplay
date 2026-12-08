using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using HeroesReplay.Core.Shared;

namespace HeroesReplay.Core.YouTube.Views;

/// <summary>One video's view count and when the library pass read it.</summary>
public sealed class YouTubeViewCount
{
    public long Views { get; set; }

    public DateTimeOffset ReadAt { get; set; }
}

/// <summary>
/// <c>Data\youtube-views.json</c> (#608): each channel video's view count, by video id. It is its
/// own file, rewritten whole, because the library record is append-only and a count changes
/// every day. Only the library pass writes it, under the pass's lock.
/// </summary>
public sealed class YouTubeViewStore
{
    public const string FileName = "youtube-views.json";

    public Dictionary<string, YouTubeViewCount> Videos { get; set; } = new(StringComparer.Ordinal);

    public static string PathFor(string dataDirectory) =>
        string.IsNullOrWhiteSpace(dataDirectory) ? null : Path.Combine(dataDirectory, FileName);

    /// <summary>The stored counts, or an empty store for a missing or unreadable file.</summary>
    public static YouTubeViewStore Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new YouTubeViewStore();
        }

        try
        {
            YouTubeViewStore store = JsonSerializer.Deserialize(
                File.ReadAllText(path),
                YouTubeJsonContext.Default.YouTubeViewStore
            );
            if (store?.Videos == null)
            {
                return new YouTubeViewStore();
            }

            store.Videos = new Dictionary<string, YouTubeViewCount>(
                store.Videos,
                StringComparer.Ordinal
            );
            return store;
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            // The counts are read again on the next pass.
            return new YouTubeViewStore();
        }
    }

    public void Save(string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            DurableFile.Replace(
                path,
                JsonSerializer.Serialize(this, YouTubeJsonContext.Default.YouTubeViewStore)
            );
        }
    }
}
