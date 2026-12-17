using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using HeroesReplay.Core.Status;
using Xunit;

namespace HeroesReplay.Tests.Unit.Status;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class SpectatorStatusStoreTests
{
    [Fact]
    public void Patch_RoundTripsThroughFile()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"heroesreplay-status-{Guid.NewGuid():N}.json"
        );
        try
        {
            var store = new SpectatorStatusStore(path);
            store.Patch(status =>
            {
                status.SpectatorRunning = true;
                status.Phase = "TimerDetected";
                status.Timer = "00:03:21";
                status.Map = "Cursed Hollow";
            });

            var read = store.Read();
            Assert.True(read.SpectatorRunning);
            Assert.Equal("TimerDetected", read.Phase);
            Assert.Equal("00:03:21", read.Timer);
            Assert.Equal("Cursed Hollow", read.Map);
            Assert.False(read.SnapshotStale);

            // The runtime spectate runs on (#462), in the file another process reads.
            Assert.Equal(RuntimeInformation.FrameworkDescription, read.DotnetRuntime);
            Assert.Contains(
                $"\"dotnetRuntime\": \"{RuntimeInformation.FrameworkDescription}\"",
                File.ReadAllText(path),
                StringComparison.Ordinal
            );
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Patch_RoundTripsMatchCompletion()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"heroesreplay-status-{Guid.NewGuid():N}.json"
        );
        try
        {
            var ended = new DateTimeOffset(2026, 9, 21, 19, 5, 0, TimeSpan.Zero);
            var store = new SpectatorStatusStore(path);
            store.Patch(status =>
            {
                status.Phase = "EndDetected";
                status.ReplayId = 65268379;
                status.CompletedAt = ended;
                status.CompletedReplayId = 65268379;
                status.CompletedWinnerTeam = 0;
            });

            var read = store.Read();
            Assert.Equal(ended, read.CompletedAt);
            Assert.Equal(65268379, read.CompletedReplayId);
            Assert.Equal(0, read.CompletedWinnerTeam);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Patch_ReplacesFileWhileAReaderHoldsIt()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"heroesreplay-status-{Guid.NewGuid():N}.json"
        );
        try
        {
            var store = new SpectatorStatusStore(path);
            store.Patch(status => status.Phase = "Loading");

            // The writer retries for about 3 s. It and the release run on their own threads, not
            // the thread pool: with the unit tests in parallel, a pool continuation that released
            // the file could start after the retries were spent (CI, 2026-12-16 and 12-17).
            var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Exception failure = null;
            var writer = new Thread(() =>
            {
                try
                {
                    store.Patch(status => status.Phase = "TimerDetected");
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            writer.Start();
            Thread.Sleep(200);
            held.Dispose();

            Assert.True(writer.Join(TimeSpan.FromSeconds(10)));
            Assert.Null(failure);
            Assert.Equal("TimerDetected", store.Read().Phase);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            if (File.Exists(path + ".tmp"))
            {
                File.Delete(path + ".tmp");
            }
        }
    }

    [Fact]
    public void PatchIfChanged_WritesOnlyWhenTheUpdateChangedAField()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"heroesreplay-status-{Guid.NewGuid():N}.json"
        );
        try
        {
            var store = new SpectatorStatusStore(path);
            Assert.True(
                store.PatchIfChanged(status =>
                {
                    status.ObsSceneActual = "game-scene";
                    return true;
                })
            );
            Assert.Equal("game-scene", store.Read().ObsSceneActual);
            File.Delete(path);

            Assert.False(store.PatchIfChanged(status => status.ObsSceneActual != "game-scene"));

            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Read_MissingFile_IsIdle()
    {
        var store = new SpectatorStatusStore(
            Path.Combine(Path.GetTempPath(), $"heroesreplay-missing-{Guid.NewGuid():N}.json")
        );
        var status = store.Read();
        Assert.False(status.SpectatorRunning);
        Assert.Equal("Idle", status.Phase);
    }
}
