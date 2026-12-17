using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HeroesReplay.CLI.Commands.Doctor;
using HeroesReplay.CLI.Output;
using HeroesReplay.Core.Configuration;
using HeroesReplay.Core.Doctor;
using HeroesReplay.Core.HeroesProfile;
using HeroesReplay.Core.SelfUpdate;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.Twitch;
using HeroesReplay.Tests.Unit.Support;
using Xunit;

namespace HeroesReplay.Tests.Unit.Doctor;

/// <summary>
/// <c>doctor</c> must be safe on the live stream PC while it streams (#634). Three guards, as
/// <c>ObsReadOnly</c> guards the OBS tools: no source file of the command calls anything that
/// writes, starts, stops, kills, or sends; it runs only the <c>check</c> targets that read; and a
/// whole run over a folder of the stack's files leaves every file as it was.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class DoctorReadOnlyTests : IDisposable
{
    /// <summary>Calls that change something. None may appear in doctor's own code.</summary>
    private static readonly Regex Mutating = new(
        string.Join(
            "|",
            @"\bFile\.(Write|Append|Delete|Move|Copy|Replace|Create|Open\b|SetLastWrite|SetAttributes|Encrypt)",
            @"\bDirectory\.(Create|Delete|Move)",
            @"\bDurableFile\.",
            @"FileMode\.(Create|CreateNew|Append|Truncate|OpenOrCreate)",
            @"FileAccess\.(Write|ReadWrite)",
            @"\.Kill\(",
            @"\bProcess\.Start\b",
            @"\.CloseMainWindow\(",
            @"\bOBSWebsocket\b",
            @"\b(StartStream|StopStream|StartRecord|StopRecord|SetCurrentProgramScene|SetCurrentProfile|SetCurrentSceneCollection)\b",
            @"writable:\s*true",
            @"\b(CreateSubKey|DeleteSubKey|DeleteValue|SetValue)\(",
            @"\.(Patch|PatchIfChanged|Save|MarkIdle|Arm|Disarm|Delete)\(",
            @"\b(PostAsync|PutAsync|PatchAsync|DeleteAsync|SendAsync)\b",
            @"\bServiceStopFile\.",
            @"\bServiceResetFile\.",
            @"\b(EventLogSession|ClearLog)\b",
            @"\bnew\s+(YouTubeQuotaUnits|InterruptedUploadRetries|RequestQueue)\(",
            @"\bObsCollection(Patcher|Rollback)\."
        ),
        RegexOptions.CultureInvariant
    );

    /// <summary>The <c>check</c> targets that connect, OCR, or spend API calls.</summary>
    private static readonly string[] UnsafeChecks =
    [
        "obs",
        "twitch",
        "heroesprofile",
        "battlenet",
        "timer",
        "client",
        "twitch-extension",
    ];

    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private readonly string root = Path.Combine(
        Path.GetTempPath(),
        "hr-doctor-readonly-" + Guid.NewGuid().ToString("N")
    );

    public DoctorReadOnlyTests() => Directory.CreateDirectory(root);

    public void Dispose() => TestTemp.Delete(root);

    [Fact]
    public void DoctorsOwnCode_CallsNothingThatChangesState()
    {
        string src = Path.Combine(RepoRoot(), "src");
        string[] files =
        [
            .. Directory.GetFiles(Path.Combine(src, "HeroesReplay.Core", "Doctor"), "*.cs"),
            .. Directory.GetFiles(
                Path.Combine(src, "HeroesReplay.CLI", "Commands", "Doctor"),
                "*.cs"
            ),
        ];
        Assert.True(files.Length >= 9, "Doctor's sources moved: " + string.Join(", ", files));

        List<string> hits = files
            .SelectMany(file =>
                File.ReadAllLines(file)
                    .Select((line, index) => (line, index))
                    .Where(item =>
                        !item.line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                    )
                    .Where(item => Mutating.IsMatch(item.line))
                    .Select(item =>
                        $"{Path.GetFileName(file)}:{item.index + 1}: {item.line.Trim()}"
                    )
            )
            .ToList();

        Assert.True(
            hits.Count == 0,
            "doctor must stay read-only:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, hits)
        );
    }

    [Theory]
    [InlineData("File.WriteAllText(path, text);")]
    [InlineData("using var s = new FileStream(path, FileMode.Create);")]
    [InlineData("obs.StopStream();")]
    [InlineData("Registry.LocalMachine.OpenSubKey(key, writable: true);")]
    [InlineData("store.Patch(status => status.Phase = \"x\");")]
    [InlineData("process.Kill(entireProcessTree: true);")]
    [InlineData("await http.PostAsync(url, body);")]
    [InlineData("var quota = new YouTubeQuotaUnits(data, settings);")]
    public void TheGuard_CatchesMutatingCalls(string line) => Assert.Matches(Mutating, line);

    [Fact]
    public void ItRunsOnlyTheCheckTargetsThatRead()
    {
        Assert.Empty(DoctorSources.CheckTargets.Intersect(UnsafeChecks));
        Assert.Equal(
            ["connectivity", "storage", "autostart", "ffmpeg", "runtime", "config"],
            DoctorSources.CheckTargets
        );
    }

    [Fact]
    public async Task AWholeRun_LeavesEveryFileAsItWas()
    {
        string data = Path.Combine(root, "Data");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(Path.Combine(data, "Standard"));
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(data, "Standard", "67000001.StormReplay"), "replay");
        File.WriteAllText(
            Path.Combine(data, "youtube-quota-units.json"),
            "{ \"QuotaDay\": \"2026-12-10T08:00:00+00:00\", \"UploadUnits\": 3200 }"
        );
        File.WriteAllText(
            Path.Combine(data, "youtube-upload-retries.json"),
            "{ \"a\": { \"Count\": 1 } }"
        );
        File.WriteAllText(Path.Combine(data, "publication-status.txt"), "pending=2\n");
        File.WriteAllText(Path.Combine(data, "requests.json"), "[]");
        File.WriteAllText(Path.Combine(data, "failed-requests.json"), "not json");
        File.WriteAllText(
            Path.Combine(logs, "youtube-2026-12-17.log"),
            "2026-12-17T11:00:00.000+00:00 ERR Up: Something failed.\n"
        );
        File.WriteAllText(Path.Combine(logs, "apply-release.log"), "Rolled back to v1 from x.\n");
        Dictionary<string, string> before = Snapshot(root);
        var asked = new List<string>();

        DoctorReport report = await DoctorRun.RunAsync(
            Fakes(data, logs, asked),
            CancellationToken.None
        );

        Assert.Equal(before, Snapshot(root));
        Assert.Equal(DoctorSources.CheckTargets.Order(), asked.Order());
        Assert.Equal(DoctorReport.Red, report.Verdict);
        Assert.Contains(report.Checks, c =>
            c.Code == DoctorCodes.RolesErrors && c.Status == DoctorCheck.Fail
        );
    }

    [Fact]
    public async Task SecretsInWhatItReads_AreMasked()
    {
        const string token = "super-secret-access-token-123";
        DoctorSources sources = Fakes(
            Path.Combine(root, "Data"),
            Path.Combine(root, "logs"),
            []
        ) with
        {
            Settings = () =>
                new AppSettings
                {
                    Location = new LocationSettings { DataDirectory = Path.Combine(root, "Data") },
                    Twitch = new TwitchSettings { AccessToken = token },
                },
            Check = (name, _) =>
                Task.FromResult(
                    new DoctorCheckResult(name, "fail", $"check.{name}.error", "token " + token)
                ),
        };

        DoctorReport report = await DoctorRun.RunAsync(sources, CancellationToken.None);
        string json = CliOutput.Serialize(DoctorCommand.Envelope(report));

        Assert.DoesNotContain(token, json, StringComparison.Ordinal);
        Assert.Contains(CliRedaction.Mask, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASlowSource_IsReportedUnread_NotWaitedOnForever()
    {
        DoctorSources sources = Fakes(
            Path.Combine(root, "Data"),
            Path.Combine(root, "logs"),
            []
        ) with
        {
            Settings = () =>
                new AppSettings
                {
                    Location = new LocationSettings { DataDirectory = Path.Combine(root, "Data") },
                    Doctor = new DoctorSettings { ReadTimeout = TimeSpan.FromMilliseconds(200) },
                },
            // A read that never answers, not even to its cancellation token.
            Release = _ => new TaskCompletionSource<ReleaseCheckResult>().Task,
        };

        DoctorReport report = await DoctorRun.RunAsync(sources, CancellationToken.None);

        DoctorCheck unread = report.Checks.Single(c => c.Code == DoctorCodes.MachineSources);
        Assert.Contains("update check", unread.Evidence);
    }

    [Fact]
    public async Task Json_IsTheSharedEnvelope_OkOnlyWhenGreen()
    {
        DoctorReport report = await DoctorRun.RunAsync(
            Fakes(Path.Combine(root, "Data"), Path.Combine(root, "logs"), []),
            CancellationToken.None
        );
        using var writer = new StringWriter();

        int code = await DoctorCommand.RunAsync(
            Fakes(Path.Combine(root, "Data"), Path.Combine(root, "logs"), []),
            CliOutputFormat.Json,
            writer,
            CancellationToken.None
        );

        using JsonDocument document = JsonDocument.Parse(writer.ToString());
        JsonElement json = document.RootElement;
        Assert.Equal(CliJson.SchemaVersion, json.GetProperty("schemaVersion").GetInt32());
        string verdict = json.GetProperty("details").GetProperty("verdict").GetString();
        Assert.Equal(verdict == DoctorReport.Green, json.GetProperty("ok").GetBoolean());
        Assert.Equal(DoctorReport.ExitCodeOf(verdict), code);
        Assert.StartsWith("doctor.", json.GetProperty("code").GetString());
        Assert.Equal(
            report.Checks.Count,
            json.GetProperty("details").GetProperty("checks").GetArrayLength()
        );
    }

    private DoctorSources Fakes(string data, string logs, List<string> asked) =>
        new()
        {
            Settings = () =>
                new AppSettings
                {
                    Location = new LocationSettings { DataDirectory = data },
                    HeroesProfileApi = new HeroesProfileApiSettings
                    {
                        StandardCacheDirectoryName = "Standard",
                    },
                    Twitch = new TwitchSettings
                    {
                        QueueFileName = "requests.json",
                        FailedFileName = "failed-requests.json",
                    },
                },
            Services = () => DoctorJudgeTests.Healthy().Services,
            Check = (name, _) =>
            {
                lock (asked)
                {
                    asked.Add(name);
                }

                return Task.FromResult(
                    new DoctorCheckResult(name, "ok", $"check.{name}.ok", "fine")
                );
            },
            Status = () => DoctorJudgeTests.Healthy().Status,
            Arm = () => DoctorJudgeTests.Healthy().Arm,
            Obs = () => DoctorJudgeTests.Healthy().Obs,
            Release = _ =>
                Task.FromResult(
                    new ReleaseCheckResult("v1", false, "v1", Now, ReleaseCheck.Current)
                ),
            SkippedReleases = () => [],
            Processes = () => DoctorJudgeTests.Healthy().Processes,
            Windows = new FakeWindows(),
            LogDirectory = () => logs,
            Time = new FixedTime(Now),
        };

    /// <summary>Every file under <paramref name="directory"/>: its size, write time and SHA-256.</summary>
    private static Dictionary<string, string> Snapshot(string directory) =>
        Directory
            .GetFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetRelativePath(directory, path),
                path =>
                {
                    var info = new FileInfo(path);
                    return $"{info.Length} {info.LastWriteTimeUtc:O} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}";
                }
            );

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "heroes-replay.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new InvalidOperationException("heroes-replay.slnx was not found.");
    }

    private sealed class FakeWindows : IWindowsHealthSource
    {
        public WindowsHealthSnapshot Read(DateTimeOffset since, TimeSpan timeout) =>
            DoctorJudgeTests.Healthy().Windows;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
