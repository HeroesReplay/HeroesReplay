using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace HeroesReplay.Core.HeroesProfile.Interest;

/// <summary>
/// Why the download role picked a replay, kept beside it (#615): the pick it was (a hero gameplay
/// pick, a match spectate pick, or a plain pick with focus replays off) and its two scores. The
/// spectator reads the match score to give a match spectate slot the closest game waiting.
/// </summary>
public sealed record ReplayInterestRecord(
    int ReplayId,
    string Kind,
    int Total,
    int Gameplay,
    int Match,
    DateTimeOffset ScoredAtUtc
);

/// <summary>
/// The <c>.interest.json</c> sidecar of a downloaded replay in <c>Data\Standard</c>. Written
/// before the replay file appears, removed with a download that failed, and pruned by the
/// <c>replay-cache</c> pass once its replay is gone.
/// </summary>
public static class CachedReplayInterest
{
    public const string Extension = ".interest.json";

    private static readonly HeroesProfileJsonContext Json = new(
        new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        }
    );

    public static string PathFor(string replayPath)
    {
        return string.IsNullOrWhiteSpace(replayPath)
            ? null
            : Path.ChangeExtension(replayPath, Extension);
    }

    public static void Write(string replayPath, ReplayInterestRecord record)
    {
        string path = PathFor(replayPath);
        if (path == null || record == null)
        {
            return;
        }

        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(record, Json.ReplayInterestRecord));
        File.Move(temp, path, overwrite: true);
    }

    public static void Delete(string replayPath)
    {
        string path = PathFor(replayPath);
        if (path != null && File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public static ReplayInterestRecord Read(string replayPath)
    {
        string path = PathFor(replayPath);
        if (path == null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), Json.ReplayInterestRecord);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The match score of each replay in <paramref name="replayPaths"/> that has a readable
    /// sidecar, by replay id. A replay without one (downloaded before #615, a focus target, or
    /// interest off) is not in it.
    /// </summary>
    public static IReadOnlyDictionary<int, int> MatchScores(
        IEnumerable<(int ReplayId, string Path)> replayPaths
    )
    {
        var scores = new Dictionary<int, int>();
        foreach ((int id, string path) in replayPaths)
        {
            ReplayInterestRecord record = Read(path);
            if (record != null && (record.ReplayId == 0 || record.ReplayId == id))
            {
                scores[id] = record.Match;
            }
        }

        return scores;
    }
}
