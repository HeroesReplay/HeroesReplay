using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HeroesReplay.Core.Doctor;
using HeroesReplay.Tests.Unit.Support;
using Xunit;

namespace HeroesReplay.Tests.Unit.Doctor;

/// <summary>
/// The role log scan behind <c>doctor</c> (#634), over a temp folder of logs in the role log
/// format (<c>ServiceRoleLogProvider.Format</c>).
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class RoleLogScanTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        "hr-doctor-logs-" + Guid.NewGuid().ToString("N")
    );

    public RoleLogScanTests() => Directory.CreateDirectory(directory);

    public void Dispose() => TestTemp.Delete(directory);

    [Fact]
    public void CountsWarningsAndErrors_InTheWindowOnly_AndGroupsRepeats()
    {
        Write(
            "download",
            Now,
            Line(Now.AddHours(-30), "WRN", "Old", "Replay 67000001 is 30 h old."),
            Line(Now.AddHours(-3), "WRN", "Download", "Replay 67000002 is 5 h old."),
            Line(Now.AddHours(-2), "WRN", "Download", "Replay 67000003 is 7 h old."),
            Line(Now.AddHours(-1), "ERR", "Download", "Download failed."),
            "   at Some.Stack.Frame() in file.cs:line 12",
            Line(Now.AddMinutes(-5), "INF", "Download", "Fine.")
        );

        RoleLogSummary log = RoleLogScan.ScanRole(directory, "download", Now, new DoctorSettings());

        Assert.Equal(2, log.Warnings);
        Assert.Equal(1, log.Errors);
        LogMessageCount top = log.Top.First();
        Assert.Equal("WRN", top.Level);
        Assert.Equal(2, top.Count);
        Assert.Equal("Replay # is # h old.", top.Message);
        Assert.Single(log.ErrorMessages, m => m.Message == "Download failed.");
    }

    [Fact]
    public void ReadsALogTheRoleStillHoldsOpenForWriting()
    {
        string path = Path.Combine(directory, "spectate-" + Day(Now) + ".log");
        using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        byte[] text = Encoding.UTF8.GetBytes(
            Line(
                Now.AddMinutes(-30),
                "INF",
                "HeroesReplay.Core.Spectating.Spectator",
                "Session outcome VerifiedCompleted for replay 67000010."
            )
                + Environment.NewLine
                + Line(
                    Now.AddMinutes(-2),
                    "INF",
                    "HeroesReplay.Core.Spectating.Spectator",
                    "Session outcome LoadTimedOut for replay 67000011."
                )
                + Environment.NewLine
        );
        writer.Write(text);
        writer.Flush();

        RoleLogSummary log = RoleLogScan.ScanRole(directory, "spectate", Now, new DoctorSettings());

        Assert.Empty(log.Unreadable);
        Assert.Equal(["VerifiedCompleted", "LoadTimedOut"], log.Sessions.Select(s => s.Outcome));
        Assert.Equal(67000011, log.Sessions[1].ReplayId);
    }

    [Fact]
    public void CountsYouTubeUploads()
    {
        Write(
            "youtube",
            Now,
            Line(
                Now.AddHours(-5),
                "INF",
                "HeroesReplay.Core.YouTube.YouTubeUploader",
                "YouTube upload complete id=abc"
            ),
            Line(
                Now.AddHours(-1),
                "INF",
                "HeroesReplay.Core.YouTube.YouTubeUploader",
                "YouTube upload complete id=def"
            )
        );

        RoleLogSummary log = RoleLogScan.ScanRole(directory, "youtube", Now, new DoctorSettings());

        Assert.Equal(2, log.Uploads);
        Assert.Equal(Now.AddHours(-1), log.LastUpload);
    }

    [Fact]
    public void FindsAMessageForTheSameIdRepeatingForOverADay_AcrossTwoFiles()
    {
        // The YouTube uploader's loop (#633): the same line for the same replay every pass.
        string message =
            "Replay 67000099 already has YouTube video x1 at private. It is not inserted again.";
        Write(
            "youtube",
            Now.AddDays(-1),
            [
                .. Enumerable
                    .Range(0, 6)
                    .Select(i => Line(Now.AddHours(-26 + i), "INF", "Up", message)),
            ]
        );
        Write(
            "youtube",
            Now,
            [
                .. Enumerable
                    .Range(0, 6)
                    .Select(i => Line(Now.AddHours(-6 + i), "INF", "Up", message)),
                Line(
                    Now.AddHours(-1),
                    "INF",
                    "Up",
                    "Replay 67000100 already has YouTube video x2 at private. It is not inserted again."
                ),
            ]
        );

        RoleLogSummary log = RoleLogScan.ScanRole(directory, "youtube", Now, new DoctorSettings());

        LogLoop loop = Assert.Single(log.Loops);
        Assert.Equal("67000099", loop.Id);
        Assert.Equal(12, loop.Count);
    }

    [Fact]
    public void TwitchLibTraceNamingTheChannelsConstantIds_IsNotALoop_ButOurOwnRepeatStillIs()
    {
        // #656: 200 TwitchLib request and IRC lines over 30 h, every one naming the broadcaster
        // id or the bot's user id, made doctor AMBER every day.
        string[] twitchLib =
        [
            .. Enumerable
                .Range(0, 200)
                .Select(i =>
                    Line(
                        Now.AddHours(-30).AddMinutes(i * 9),
                        "INF",
                        "TwitchLib.Api.Core.HttpCallHandlers.TwitchHttpClient",
                        i % 2 == 0
                            ? "GET https://api.twitch.tv/helix/predictions?broadcaster_id=487238352"
                            : "Response for predictions broadcaster 487238352: 200"
                    )
                ),
            .. Enumerable
                .Range(0, 40)
                .Select(i =>
                    Line(
                        Now.AddHours(-29).AddMinutes(i * 44),
                        "INF",
                        "TwitchLib.Client.TwitchClient",
                        "Received: @user-id=300374282 :tmi.twitch.tv USERSTATE #saltysadism"
                    )
                ),
        ];
        // #633's shape in the same role: one replay's line every pass for over a day.
        string[] ours =
        [
            .. Enumerable
                .Range(0, 12)
                .Select(i =>
                    Line(
                        Now.AddHours(-28 + i * 2.5),
                        "INF",
                        "HeroesReplay.Core.YouTube.YouTubeUploader",
                        "Replay 67000099 already has YouTube video x1 at private. It is not inserted again."
                    )
                ),
        ];
        Write("twitch", Now.AddDays(-1), [.. twitchLib, .. ours]);

        RoleLogSummary log = RoleLogScan.ScanRole(directory, "twitch", Now, new DoctorSettings());

        LogLoop loop = Assert.Single(log.Loops);
        Assert.Equal("67000099", loop.Id);
        Assert.Equal(12, loop.Count);
    }

    [Fact]
    public void LoopIgnoreCategories_ReplacesTheDefaults()
    {
        string message = "Broadcaster 487238352 predictions response.";
        Write(
            "twitch",
            Now,
            [
                .. Enumerable
                    .Range(0, 30)
                    .Select(i =>
                        Line(Now.AddHours(-30 + i), "INF", "TwitchLib.Api.Client", message)
                    ),
            ]
        );

        RoleLogSummary log = RoleLogScan.ScanRole(
            directory,
            "twitch",
            Now,
            new DoctorSettings { LoopIgnoreCategories = ["Other."] }
        );

        Assert.Equal("487238352", Assert.Single(log.Loops).Id);
    }

    [Fact]
    public void AReplayPlayedAgainOnAnotherDay_IsNotALoop()
    {
        string message = "Replay session 65550003 trace 4bf92f3577b34da6a3ce929d0e0e4736.";
        Write("spectate", Now.AddDays(-1), Line(Now.AddHours(-30), "INF", "Trace", message));
        Write(
            "spectate",
            Now,
            Line(Now.AddHours(-2), "INF", "Trace", message.Replace("4bf9", "9ac1")),
            Line(Now.AddHours(-1), "INF", "Trace", message.Replace("4bf9", "77d0"))
        );

        RoleLogSummary log = RoleLogScan.ScanRole(
            directory,
            "spectate",
            Now,
            new DoctorSettings { LoopLookback = TimeSpan.FromDays(3) }
        );

        Assert.Empty(log.Loops);
    }

    [Fact]
    public void CountsEventMarkers_AndLeavesKnownErrorsOut()
    {
        Write(
            "supervisor",
            Now,
            Line(
                Now.AddHours(-1),
                "WRN",
                "Supervisor",
                "spectate pid 5 already runs this install's `spectate heroesprofile` [service.role_adopted]. No restart budget was used."
            ),
            Line(Now.AddHours(-1), "ERR", "Supervisor", "A known harmless error.")
        );
        var settings = new DoctorSettings { KnownErrors = ["known harmless"] };

        RoleLogSummary log = RoleLogScan.ScanRole(directory, "supervisor", Now, settings);

        Assert.Equal(1, log.Markers["[service.role_adopted]"]);
        Assert.Equal(0, log.Errors);
        Assert.Equal(1, log.KnownErrors);
    }

    [Fact]
    public void ANewerPartFileIsRead_AndOtherRolesAreNot()
    {
        Write(
            "twitch",
            Now,
            Line(Now.AddHours(-1), "WRN", "Chat", "EventSub reward listener stopped. Reconnecting.")
        );
        File.WriteAllText(
            Path.Combine(directory, "twitch-" + Day(Now) + ".1.log"),
            Line(
                Now.AddMinutes(-30),
                "WRN",
                "Chat",
                "EventSub reward listener stopped. Reconnecting."
            ) + Environment.NewLine
        );
        Write("youtube", Now, Line(Now.AddHours(-1), "WRN", "Up", "Other role."));

        RoleLogSummary log = RoleLogScan.ScanRole(directory, "twitch", Now, new DoctorSettings());

        Assert.Equal(2, log.Warnings);
        Assert.Equal(2, log.Files.Count);
    }

    [Fact]
    public void NoLogs_IsAnEmptySummary()
    {
        IReadOnlyList<RoleLogSummary> logs = RoleLogScan.Scan(
            Path.Combine(directory, "missing"),
            Now,
            new DoctorSettings()
        );

        Assert.Equal(RoleLogScan.Roles, logs.Select(l => l.Role));
        Assert.All(logs, l => Assert.Equal(0, l.Lines));
    }

    [Theory]
    [InlineData("Replay 67000001 is 12 h old.", "Replay # is # h old.", "67000001")]
    [InlineData("pid 1234 took 3.5s", "pid # took #s", null)]
    [InlineData("trace 4bf92f3577b34da6a3ce929d0e0e4736 done", "trace <hex> done", null)]
    [InlineData(
        "attempt 0f8fad5b-d9cb-469f-a165-70867728950e failed",
        "attempt <guid> failed",
        null
    )]
    public void Normalize_CollapsesNumbersAndIds(string message, string normalized, string id)
    {
        Assert.Equal(normalized, RoleLogScan.Normalize(message));
        Assert.Equal(id, RoleLogScan.IdOf(message));
    }

    private void Write(string role, DateTimeOffset day, params string[] lines) =>
        File.AppendAllLines(Path.Combine(directory, $"{role}-{Day(day)}.log"), lines);

    private static string Day(DateTimeOffset at) =>
        at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Line(DateTimeOffset at, string level, string category, string message) =>
        at.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)
        + $" {level} {category}: {message}";
}
