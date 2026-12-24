using System;
using System.Globalization;
using System.Text.Json;

namespace HeroesReplay.Core.SelfUpdate;

/// <summary>
/// <c>update check</c>'s answer, which <c>doctor</c> (#634) reads too: the installed version, the
/// latest release's tag and when it was published, and how the two compare
/// (<see cref="ReleaseCheck"/>'s states).
/// </summary>
public sealed record ReleaseCheckResult(
    string Installed,
    bool SourceBuild,
    string Latest,
    DateTimeOffset? PublishedAt,
    string State,
    string Error = null
);

public static class ReleaseCheck
{
    /// <summary>The latest release is the installed one.</summary>
    public const string Current = "current";

    /// <summary>A newer release is available.</summary>
    public const string Newer = "newer";

    /// <summary>The latest release is older than this install (installed only with AllowDowngrade).</summary>
    public const string Older = "older";

    /// <summary>The latest release has no <see cref="ReleaseSettings.DefaultAssetName"/>.</summary>
    public const string NoAsset = "no_asset";

    /// <summary>The latest release could not be read.</summary>
    public const string Unread = "unread";

    /// <summary>The GitHub API URL of the latest release.</summary>
    public static string LatestUrl(string repository = null) =>
        $"https://api.github.com/repos/{repository ?? ReleaseSettings.DefaultRepository}/releases/latest";

    /// <summary>Compares <paramref name="installed"/> with the latest release's JSON.</summary>
    public static ReleaseCheckResult Evaluate(
        string installed,
        bool sourceBuild,
        string latestJson,
        string assetName = null
    )
    {
        assetName ??= ReleaseSettings.DefaultAssetName;
        ReleaseOffer? offer;
        DateTimeOffset? published;
        try
        {
            offer = GitHubReleaseJson.Read(latestJson, assetName, localVersion: "\0");
            published = PublishedAt(latestJson);
        }
        catch (JsonException e)
        {
            return Failed(installed, sourceBuild, e.Message);
        }

        if (offer is not ReleaseOffer found)
        {
            return new ReleaseCheckResult(installed, sourceBuild, null, published, NoAsset);
        }

        string state =
            string.Equals(found.Version, installed, StringComparison.OrdinalIgnoreCase) ? Current
            : GitHubReleaseJson.Read(latestJson, assetName, installed) == null ? Older
            : Newer;
        return new ReleaseCheckResult(installed, sourceBuild, found.Version, published, state);
    }

    public static ReleaseCheckResult Failed(string installed, bool sourceBuild, string error) =>
        new(installed, sourceBuild, null, null, Unread, error);

    /// <summary>The error <c>update check</c> and <c>doctor</c> show while GitHub's rate limit holds (#650).</summary>
    public static string RateLimitedMessage(DateTimeOffset reset) =>
        $"GitHub API rate limit reached; it resets at {reset.ToUniversalTime().ToString("u", CultureInfo.InvariantCulture)}.";

    private static DateTimeOffset? PublishedAt(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(json);
        return
            document.RootElement.TryGetProperty("published_at", out JsonElement element)
            && element.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(
                element.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out DateTimeOffset at
            )
            ? at
            : null;
    }
}
