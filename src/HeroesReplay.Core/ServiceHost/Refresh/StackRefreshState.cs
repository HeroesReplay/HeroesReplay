using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using HeroesReplay.Core.Shared;

namespace HeroesReplay.Core.ServiceHost.Refresh;

/// <summary>How the last stack refresh ended.</summary>
public enum StackRefreshOutcome
{
    /// <summary>Spectate handed off; <c>services refresh</c> has not finished yet (or died).</summary>
    Started,

    /// <summary>Everything stopped, closed, and the stack was started again.</summary>
    Refreshed,

    /// <summary>The stack was started again, but something did not stop or close cleanly.</summary>
    Partial,

    /// <summary>The stack could not be started again.</summary>
    Failed,
}

/// <summary>
/// <c>%LOCALAPPDATA%\HeroesReplay\stack-refresh.json</c>: when the stack was last refreshed and
/// how it went. <see cref="BaselineUtc"/> is when a machine first saw the schedule with nothing to
/// count from (no refresh, no OBS).
/// </summary>
public sealed record StackRefreshState
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HeroesReplay",
            "stack-refresh.json"
        );

    public DateTimeOffset? BaselineUtc { get; init; }
    public DateTimeOffset? LastAttemptUtc { get; init; }
    public DateTimeOffset? LastRefreshUtc { get; init; }
    public StackRefreshOutcome? LastOutcome { get; init; }
    public string LastReason { get; init; }
    public string LastDetail { get; init; }
    public string ObsVersionBefore { get; init; }
    public string ObsVersionAfter { get; init; }

    public static StackRefreshState Load(string path = null)
    {
        string json = DurableFile.ReadOrAside(path ?? DefaultPath);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new StackRefreshState();
        }

        try
        {
            return JsonSerializer.Deserialize<StackRefreshState>(json, Options)
                ?? new StackRefreshState();
        }
        catch (JsonException)
        {
            return new StackRefreshState();
        }
    }

    public void Save(string path = null) =>
        DurableFile.Replace(path ?? DefaultPath, JsonSerializer.Serialize(this, Options));
}
