using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using HeroesReplay.Core.HeroesProfile;
using HeroesReplay.Core.Shared;

namespace HeroesReplay.Core.GameClient;

/// <summary>
/// A Heroes build newer than the installed current patch, seen in Heroes Profile's replay list
/// (#486). Battle.net normally installs a new patch by itself; until it does, every replay on
/// that build is skipped (HeroesReplay never clicks Update), so a client stuck behind the patch
/// slowly empties the queue of current games.
/// </summary>
public sealed record ClientUpdatePending
{
    public string Build { get; init; }
    public string InstalledBuild { get; init; }
    public DateTimeOffset FirstSeenUtc { get; init; }
    public DateTimeOffset LastSeenUtc { get; init; }
}

/// <summary>
/// The download role notes the newest listed build that is newer than the installed current
/// patch in <c>Data\client-update-pending.json</c>, and removes the file once the install caught
/// up or the list no longer shows a newer build. <c>check client</c> (and so <c>doctor</c>) warns
/// while one has been pending past <see cref="WarnAfter"/>. Read-only towards the client:
/// nothing here launches, updates or clicks anything.
/// </summary>
public static class ClientUpdateWatch
{
    public const string FileName = "client-update-pending.json";

    /// <summary>How long Battle.net gets to install a new patch before a check warns.</summary>
    public static readonly TimeSpan WarnAfter = TimeSpan.FromHours(3);

    /// <summary>A note not refreshed for this long is stale (the download role stopped listing).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(1);

    private static readonly GameClientJsonContext Json = new(
        new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        }
    );

    public static string FilePath(string dataDirectory) =>
        string.IsNullOrWhiteSpace(dataDirectory)
            ? null
            : Path.Combine(dataDirectory.Trim(), FileName);

    /// <summary>
    /// The newest of <paramref name="listedVersions"/> that is newer than every installed build,
    /// or null. With no installed build read, nothing is newer.
    /// </summary>
    public static string NewerThanInstalled(
        IEnumerable<string> listedVersions,
        IEnumerable<string> installedFileVersions
    )
    {
        string installed = Newest(installedFileVersions);
        if (installed == null || listedVersions == null)
        {
            return null;
        }

        string newer = null;
        foreach (string listed in listedVersions)
        {
            string version = ReplayClientRoute.Normalize(listed);
            if (
                version.Length == 0
                || ReplayClientRoute.SameBuild(version, installed)
                || !GameVersionOrder.IsAtLeast(version, installed)
            )
            {
                continue;
            }

            if (newer == null || GameVersionOrder.IsAtLeast(version, newer))
            {
                newer = version;
            }
        }

        return newer;
    }

    /// <summary>The newest installed build, or null when none was read.</summary>
    public static string Newest(IEnumerable<string> installedFileVersions)
    {
        string newest = null;
        foreach (string version in installedFileVersions ?? Array.Empty<string>())
        {
            string normalized = ReplayClientRoute.Normalize(version);
            if (normalized.Length == 0)
            {
                continue;
            }

            if (newest == null || GameVersionOrder.IsAtLeast(normalized, newest))
            {
                newest = normalized;
            }
        }

        return newest;
    }

    /// <summary>
    /// Records one listing page. <paramref name="newerBuild"/> (from
    /// <see cref="NewerThanInstalled"/>) starts the note or refreshes it; a page without one (an
    /// older page while the list catches up) leaves it alone. The note goes once the installed
    /// client is no longer older than its build. Returns the note when a build is pending, and
    /// whether it is a build not noted before (the caller logs that once).
    /// </summary>
    public static (ClientUpdatePending Pending, bool IsNew) Note(
        string dataDirectory,
        string newerBuild,
        IEnumerable<string> installedFileVersions,
        DateTimeOffset utcNow
    )
    {
        string path = FilePath(dataDirectory);
        if (path == null)
        {
            return (null, false);
        }

        ClientUpdatePending previous = Read(dataDirectory);
        if (
            previous != null
            && NewerThanInstalled(new[] { previous.Build }, installedFileVersions) == null
        )
        {
            File.Delete(path);
            previous = null;
        }

        if (newerBuild == null)
        {
            return (previous, false);
        }

        // Keep the newest build pending, and when it began.
        bool isNew = previous == null || !GameVersionOrder.IsAtLeast(previous.Build, newerBuild);
        var pending = new ClientUpdatePending
        {
            Build = isNew ? newerBuild : previous.Build,
            InstalledBuild = Newest(installedFileVersions),
            FirstSeenUtc = previous?.FirstSeenUtc ?? utcNow,
            LastSeenUtc = utcNow,
        };
        DurableFile.Replace(path, JsonSerializer.Serialize(pending, Json.ClientUpdatePending));
        return (pending, isNew);
    }

    public static ClientUpdatePending Read(string dataDirectory)
    {
        string path = FilePath(dataDirectory);
        if (path == null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), Json.ClientUpdatePending);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The warning for a check, or null: a build has been pending past <see cref="WarnAfter"/>,
    /// the note is fresh, and the installed client is still older than it.
    /// </summary>
    public static string Warning(
        ClientUpdatePending pending,
        IEnumerable<string> installedFileVersions,
        DateTimeOffset utcNow
    )
    {
        if (
            pending?.Build == null
            || utcNow - pending.LastSeenUtc > StaleAfter
            || utcNow - pending.FirstSeenUtc < WarnAfter
            || NewerThanInstalled(new[] { pending.Build }, installedFileVersions) == null
        )
        {
            return null;
        }

        double hours = Math.Round((utcNow - pending.FirstSeenUtc).TotalHours, 1);
        return $"Heroes Profile has listed replays on {pending.Build} for {hours} h, newer than the installed current patch {Newest(installedFileVersions)}. Battle.net has not updated Heroes of the Storm, so those replays are skipped. Open Battle.net and let it update the game; HeroesReplay never clicks Update.";
    }
}
