using System;
using System.IO;
using HeroesReplay.Core.Doctor;
using HeroesReplay.Core.YouTube.Quota;
using HeroesReplay.Tests.Unit.Support;
using Xunit;

namespace HeroesReplay.Tests.Unit.Doctor;

/// <summary><c>doctor</c>'s file reads (#634), over a temp folder.</summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class DoctorFilesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        "hr-doctor-files-" + Guid.NewGuid().ToString("N")
    );

    public DoctorFilesTests() => Directory.CreateDirectory(directory);

    public void Dispose() => TestTemp.Delete(directory);

    [Fact]
    public void Replays_CountsTheWindowAndFindsTheNewest()
    {
        Replay("1.StormReplay", Now.AddHours(-30));
        Replay("2.StormReplay", Now.AddHours(-3));
        Replay("3.StormReplay", Now.AddMinutes(-10));
        Replay("notes.txt", Now);

        ReplayFolderActivity activity = DoctorFiles.Replays(directory, Now.AddHours(-24));

        Assert.True(activity.Exists);
        Assert.Equal(2, activity.InWindow);
        Assert.Equal(Now.AddMinutes(-10), activity.Newest);
        Assert.False(DoctorFiles.Replays(Path.Combine(directory, "none"), Now).Exists);
    }

    [Fact]
    public void Quota_ReadsThePause()
    {
        File.WriteAllText(
            Path.Combine(directory, YouTubeQuotaUnits.FileName),
            "{ \"QuotaDay\": \"2026-12-17T08:00:00+00:00\", \"UploadCalls\": 12, \"UploadsPausedUntil\": \"2026-12-17T20:00:00+00:00\" }"
        );

        YouTubeQuotaDay day = DoctorFiles.ReadQuota(directory);

        Assert.Equal(12, day.UploadCalls);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 17, 20, 0, 0, TimeSpan.Zero),
            day.UploadsPausedUntil
        );
    }

    [Fact]
    public void Retries_CountsAttempts()
    {
        Assert.Equal(0, DoctorFiles.CountRetries(directory));
        string path = Path.Combine(directory, "youtube-upload-retries.json");
        File.WriteAllText(path, "{}");
        Assert.Equal(0, DoctorFiles.CountRetries(directory));
        File.WriteAllText(path, "{ \"a\": { \"Count\": 1 }, \"b\": { \"Count\": 2 } }");
        Assert.Equal(2, DoctorFiles.CountRetries(directory));
        File.WriteAllText(path, "not json");
        Assert.Null(DoctorFiles.CountRetries(directory));
    }

    [Fact]
    public void Publication_ReadsKeyValueLines()
    {
        File.WriteAllText(
            Path.Combine(directory, "publication-status.txt"),
            "pending=58\nstuck-private=1\ncandidates=a,b\n"
        );

        var values = DoctorFiles.ReadPublication(directory);

        Assert.Equal("58", values["pending"]);
        Assert.Equal("1", values["stuck-private"]);
    }

    [Fact]
    public void ReleaseLogs_FindRollbacksAndInstalls_InTheWindow()
    {
        string log = Path.Combine(directory, "apply-release.log");
        File.WriteAllText(
            log,
            "Release v1.2.2 is healthy. C:\\app.previous now holds it as the rollback.\r\nRolled back to v1.2.1 from C:\\app.previous. Release v1.2.2 is skipped until it is removed.\r\n"
        );
        File.SetLastWriteTimeUtc(log, Now.AddHours(-2).UtcDateTime);

        ReleaseLogActivity recent = DoctorFiles.ReleaseLogs(directory, Now.AddHours(-24));
        ReleaseLogActivity old = DoctorFiles.ReleaseLogs(directory, Now.AddHours(-1));

        Assert.Single(recent.RolledBack);
        Assert.Single(recent.Installed);
        Assert.Empty(old.RolledBack);
    }

    private void Replay(string name, DateTimeOffset at)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, "x");
        File.SetLastWriteTimeUtc(path, at.UtcDateTime);
    }
}
