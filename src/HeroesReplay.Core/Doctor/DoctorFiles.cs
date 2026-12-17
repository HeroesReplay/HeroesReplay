using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HeroesReplay.Core.YouTube;
using HeroesReplay.Core.YouTube.Quota;

namespace HeroesReplay.Core.Doctor;

/// <summary>How many replays a folder gained in the window, and its newest one.</summary>
public sealed record ReplayFolderActivity(
    string Directory,
    bool Exists,
    int InWindow,
    DateTimeOffset? Newest
);

/// <summary>What the last <c>apply-release.ps1</c> run in the window said.</summary>
public sealed record ReleaseLogActivity(
    DateTimeOffset? LastRun,
    IReadOnlyList<string> Installed,
    IReadOnlyList<string> RolledBack
);

/// <summary>
/// The files <c>doctor</c> reads besides the status files, each opened for reading only (with
/// <see cref="FileShare.ReadWrite"/> so the writer keeps working), never locked, moved aside, or
/// rewritten. The roles' own readers can do any of those (the YouTube quota ledger rolls its day
/// and moves a corrupt file aside), so these read the bytes and parse them here.
/// </summary>
public static class DoctorFiles
{
    public const string ReplayPattern = "*.StormReplay";

    /// <summary>The replays <paramref name="directory"/> gained since <paramref name="since"/>.</summary>
    public static ReplayFolderActivity Replays(string directory, DateTimeOffset since)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return new ReplayFolderActivity(directory, false, 0, null);
        }

        var info = new DirectoryInfo(directory);
        int count = 0;
        DateTimeOffset? newest = null;
        foreach (FileInfo file in info.EnumerateFiles(ReplayPattern, SearchOption.TopDirectoryOnly))
        {
            DateTimeOffset at = new(file.LastWriteTimeUtc, TimeSpan.Zero);
            if (at >= since)
            {
                count++;
            }

            if (newest == null || at > newest)
            {
                newest = at;
            }
        }

        return new ReplayFolderActivity(directory, true, count, newest);
    }

    /// <summary>The whole file, read with a shared open; null when it is missing or unreadable.</summary>
    public static string ReadText(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary><c>Data\youtube-quota-units.json</c>, or null.</summary>
    public static YouTubeQuotaDay ReadQuota(string dataDirectory)
    {
        string json = ReadText(Combine(dataDirectory, YouTubeQuotaUnits.FileName));
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(json, YouTubeJsonContext.Default.YouTubeQuotaDay);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The attempts in <c>Data\youtube-upload-retries.json</c> (an object keyed by attempt id):
    /// 0 for <c>{}</c> or no file, null when it does not parse.
    /// </summary>
    public static int? CountRetries(string dataDirectory)
    {
        string json = ReadText(Combine(dataDirectory, "youtube-upload-retries.json"));
        if (string.IsNullOrWhiteSpace(json))
        {
            return 0;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().Count()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary><c>Data\publication-status.txt</c> as its <c>key=value</c> lines; empty without one.</summary>
    public static IReadOnlyDictionary<string, string> ReadPublication(string dataDirectory)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string text = ReadText(Combine(dataDirectory, "publication-status.txt"));
        foreach (
            string line in (text ?? string.Empty).Split(
                ['\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries
            )
        )
        {
            int equals = line.IndexOf('=');
            if (equals > 0)
            {
                values[line[..equals].Trim()] = line[(equals + 1)..].Trim();
            }
        }

        return values;
    }

    /// <summary>
    /// The <c>apply-release*.log</c> transcripts in <paramref name="logDirectory"/> written since
    /// <paramref name="since"/>: the healthy installs and the rollbacks they record.
    /// </summary>
    public static ReleaseLogActivity ReleaseLogs(string logDirectory, DateTimeOffset since)
    {
        var installed = new List<string>();
        var rolledBack = new List<string>();
        DateTimeOffset? last = null;
        if (string.IsNullOrWhiteSpace(logDirectory) || !Directory.Exists(logDirectory))
        {
            return new ReleaseLogActivity(null, installed, rolledBack);
        }

        foreach (
            FileInfo file in new DirectoryInfo(logDirectory)
                .EnumerateFiles("apply-release*.log")
                .Where(file => new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero) >= since)
        )
        {
            DateTimeOffset at = new(file.LastWriteTimeUtc, TimeSpan.Zero);
            last = last == null || at > last ? at : last;
            foreach (
                string line in (ReadText(file.FullName) ?? string.Empty).Split(
                    ['\r', '\n'],
                    StringSplitOptions.RemoveEmptyEntries
                )
            )
            {
                string text = line.Trim();
                if (text.StartsWith("Rolled back to ", StringComparison.Ordinal))
                {
                    rolledBack.Add(text);
                }
                else if (
                    text.StartsWith("Release ", StringComparison.Ordinal)
                    && text.Contains(" is healthy.", StringComparison.Ordinal)
                )
                {
                    installed.Add(text);
                }
            }
        }

        return new ReleaseLogActivity(last, installed, rolledBack);
    }

    private static string Combine(string directory, string name) =>
        string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, name);
}
