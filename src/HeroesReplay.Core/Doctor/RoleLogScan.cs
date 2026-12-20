using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HeroesReplay.Core.ServiceHost.Logs;

namespace HeroesReplay.Core.Doctor;

/// <summary>A message, with ids and numbers collapsed, and how often it was written.</summary>
public sealed record LogMessageCount(string Level, string Message, int Count, DateTimeOffset Last);

/// <summary>The same message for the same id, written over <see cref="DoctorSettings.LoopMinSpan"/>.</summary>
public sealed record LogLoop(
    string Message,
    string Id,
    int Count,
    DateTimeOffset First,
    DateTimeOffset Last
);

/// <summary>One spectate session end (<c>Session outcome X for replay N.</c>).</summary>
public sealed record LogSession(DateTimeOffset At, string Outcome, int? ReplayId);

/// <summary>
/// One role's logs over the window (#634): how many WRN, ERR and CRT lines, the most repeated
/// WRN and ERR messages, loops, the event markers seen, and what the role's own lines say about
/// its throughput (spectate sessions, YouTube uploads).
/// </summary>
public sealed record RoleLogSummary
{
    public string Role { get; init; }
    public IReadOnlyList<string> Files { get; init; } = [];
    public int Lines { get; init; }
    public int Warnings { get; init; }
    public int Errors { get; init; }
    public int KnownErrors { get; init; }
    public IReadOnlyList<LogMessageCount> Top { get; init; } = [];
    public IReadOnlyList<LogMessageCount> ErrorMessages { get; init; } = [];
    public IReadOnlyList<LogLoop> Loops { get; init; } = [];
    public IReadOnlyDictionary<string, int> Markers { get; init; } = new Dictionary<string, int>();
    public IReadOnlyList<LogSession> Sessions { get; init; } = [];
    public int Uploads { get; init; }
    public DateTimeOffset? LastUpload { get; init; }
    public IReadOnlyList<string> Unreadable { get; init; } = [];
}

/// <summary>
/// Reads the role logs (<c>logs\&lt;role&gt;-&lt;date&gt;[.N].log</c>, <see cref="ServiceRoleLog"/>)
/// without changing them. A role writes its log while it runs, and a directory listing shows such a
/// file at 0 bytes, so every file is opened for reading with <see cref="FileShare.ReadWrite"/> and
/// read to its end, never judged by its length. Continuation lines (an exception's stack) are
/// part of the entry above them and are not counted.
/// </summary>
public static class RoleLogScan
{
    public static readonly IReadOnlyList<string> Roles =
    [
        "spectate",
        "download",
        "twitch",
        "youtube",
        ServiceRoleLog.SupervisorRole,
    ];

    private const int MaxMessageLength = 200;

    private static readonly Regex Entry = new(
        @"^(?<at>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?[+-]\d{2}:\d{2}) (?<level>TRC|DBG|INF|WRN|ERR|CRT) (?<category>[^:\[]+)(?:\[\d+\])?: (?<message>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex Guid = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    // A trace or span id: 16 or more hex digits with at least one letter and one digit.
    private static readonly Regex Hex = new(
        @"\b(?=[0-9a-fA-F]*[a-fA-F])(?=[0-9a-fA-F]*\d)[0-9a-fA-F]{16,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex Number = new(
        @"\d+(?:[.,:]\d+)*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex Id = new(
        @"(?<![\d.])\d{6,10}(?![\d.])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex SessionOutcome = new(
        @"^Session outcome (?<outcome>\w+) for replay (?<replay>\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private const string UploadComplete = "YouTube upload complete";

    public static IReadOnlyList<RoleLogSummary> Scan(
        string directory,
        DateTimeOffset now,
        DoctorSettings settings,
        IEnumerable<string> roles = null
    )
    {
        settings ??= new DoctorSettings();
        return (roles ?? Roles).Select(role => ScanRole(directory, role, now, settings)).ToList();
    }

    public static RoleLogSummary ScanRole(
        string directory,
        string role,
        DateTimeOffset now,
        DoctorSettings settings
    )
    {
        settings ??= new DoctorSettings();
        TimeSpan lookback =
            settings.LoopLookback > settings.Window ? settings.LoopLookback : settings.Window;
        DateTimeOffset windowStart = now - settings.Window;
        DateTimeOffset lookbackStart = now - lookback;
        DateOnly firstDay = DateOnly.FromDateTime(lookbackStart.UtcDateTime).AddDays(-1);
        List<ServiceRoleLogFile> files = ServiceRoleLog
            .Files(directory, role)
            .Where(file => file.Day >= firstDay)
            .OrderBy(file => file.Day)
            .ThenBy(file => file.Part)
            .ToList();

        var scan = new Accumulator(role, settings, windowStart);
        var unreadable = new List<string>();
        foreach (ServiceRoleLogFile file in files)
        {
            try
            {
                foreach (string line in ReadShared(file.Path))
                {
                    scan.Add(line, lookbackStart, now);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(Path.GetFileName(file.Path) + ": " + e.Message);
            }
        }

        return scan.Summary(files.Select(file => Path.GetFileName(file.Path)).ToList(), unreadable);
    }

    /// <summary>
    /// Every line of <paramref name="path"/>, opened so a writer (the role) and a rename (the next
    /// part) keep working: <see cref="FileShare.ReadWrite"/> and <see cref="FileShare.Delete"/>.
    /// </summary>
    public static IEnumerable<string> ReadShared(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is string line)
        {
            yield return line;
        }
    }

    /// <summary>The message with ids, numbers and GUIDs collapsed, so repeats group together.</summary>
    public static string Normalize(string message)
    {
        string text = Guid.Replace(message ?? string.Empty, "<guid>");
        text = Hex.Replace(text, "<hex>");
        text = Number.Replace(text, "#");
        return text.Length > MaxMessageLength ? text[..MaxMessageLength] + "…" : text;
    }

    /// <summary>The first replay-sized number (6 to 10 digits) in the message, or null.</summary>
    public static string IdOf(string message)
    {
        Match match = Id.Match(message ?? string.Empty);
        return match.Success ? match.Value : null;
    }

    private sealed class Accumulator(
        string role,
        DoctorSettings settings,
        DateTimeOffset windowStart
    )
    {
        private readonly Dictionary<
            (string Level, string Message),
            (int Count, DateTimeOffset Last)
        > repeats = new();
        private readonly Dictionary<
            (string Message, string Id),
            (int Count, DateTimeOffset First, DateTimeOffset Last)
        > ids = new();
        private readonly Dictionary<string, int> markers = new(StringComparer.Ordinal);
        private readonly List<LogSession> sessions = [];
        private int lines;
        private int warnings;
        private int errors;
        private int known;
        private int uploads;
        private DateTimeOffset? lastUpload;

        public void Add(string line, DateTimeOffset lookbackStart, DateTimeOffset now)
        {
            Match match = Entry.Match(line ?? string.Empty);
            if (
                !match.Success
                || !DateTimeOffset.TryParse(
                    match.Groups["at"].Value,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTimeOffset at
                )
                || at < lookbackStart
                || at > now.AddMinutes(5)
            )
            {
                return;
            }

            string level = match.Groups["level"].Value;
            string message = ServiceLogRedaction.Redact(match.Groups["message"].Value);
            string category = match.Groups["category"].Value.Trim();
            string normalized = Normalize(message);
            if (
                level is "INF" or "WRN" or "ERR" or "CRT"
                && !settings.LoopIgnored.Any(prefix =>
                    category.StartsWith(prefix, StringComparison.Ordinal)
                )
                && IdOf(message) is string id
            )
            {
                var key = (normalized, id);
                ids[key] = ids.TryGetValue(key, out var seen)
                    ? (seen.Count + 1, seen.First, at)
                    : (1, at, at);
            }

            if (at < windowStart)
            {
                return;
            }

            lines++;
            foreach (string marker in settings.Markers)
            {
                if (message.Contains(marker, StringComparison.Ordinal))
                {
                    markers[marker] = markers.GetValueOrDefault(marker) + 1;
                }
            }

            if (category.EndsWith("Spectator", StringComparison.Ordinal))
            {
                Match session = SessionOutcome.Match(message);
                if (session.Success)
                {
                    sessions.Add(
                        new LogSession(
                            at,
                            session.Groups["outcome"].Value,
                            int.TryParse(
                                session.Groups["replay"].Value,
                                NumberStyles.None,
                                CultureInfo.InvariantCulture,
                                out int replay
                            )
                                ? replay
                                : null
                        )
                    );
                }
            }

            if (message.StartsWith(UploadComplete, StringComparison.Ordinal))
            {
                uploads++;
                lastUpload = lastUpload is DateTimeOffset last && last > at ? last : at;
            }

            if (level is not ("WRN" or "ERR" or "CRT"))
            {
                return;
            }

            if (level == "WRN")
            {
                warnings++;
            }
            else if (settings.Known.Any(text => message.Contains(text, StringComparison.Ordinal)))
            {
                known++;
                return;
            }
            else
            {
                errors++;
            }

            var repeat = (level == "CRT" ? "ERR" : level, normalized);
            repeats[repeat] = repeats.TryGetValue(repeat, out var count)
                ? (count.Count + 1, at > count.Last ? at : count.Last)
                : (1, at);
        }

        public RoleLogSummary Summary(IReadOnlyList<string> files, IReadOnlyList<string> unreadable)
        {
            int top = Math.Max(0, settings.TopMessages);
            List<LogMessageCount> counted = repeats
                .Select(item => new LogMessageCount(
                    item.Key.Level,
                    item.Key.Message,
                    item.Value.Count,
                    item.Value.Last
                ))
                .OrderByDescending(item => item.Count)
                .ThenBy(item => item.Message, StringComparer.Ordinal)
                .ToList();
            return new RoleLogSummary
            {
                Role = role,
                Files = files,
                Lines = lines,
                Warnings = warnings,
                Errors = errors,
                KnownErrors = known,
                Top = counted.Take(top).ToList(),
                ErrorMessages = counted.Where(item => item.Level == "ERR").Take(top).ToList(),
                Loops = ids.Where(item =>
                        item.Value.Count >= Math.Max(2, settings.LoopMinCount)
                        && item.Value.Last - item.Value.First >= settings.LoopMinSpan
                    )
                    .Select(item => new LogLoop(
                        item.Key.Message,
                        item.Key.Id,
                        item.Value.Count,
                        item.Value.First,
                        item.Value.Last
                    ))
                    .OrderByDescending(loop => loop.Count)
                    .ThenBy(loop => loop.Id, StringComparer.Ordinal)
                    .Take(Math.Max(top, 1) * 4)
                    .ToList(),
                Markers = markers,
                Sessions = sessions.OrderBy(session => session.At).ToList(),
                Uploads = uploads,
                LastUpload = lastUpload,
                Unreadable = unreadable,
            };
        }
    }
}
