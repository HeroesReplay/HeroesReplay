using System;
using System.IO;
using HeroesReplay.CLI.Commands.YouTube.Commands;
using HeroesReplay.Core.YouTube.Playlists;
using HeroesReplay.Core.YouTube.Views;
using Xunit;

namespace HeroesReplay.Tests.Smoke;

/// <summary><c>youtube views</c> (#608): a read-only report over two files.</summary>
[Trait(TestCategories.Category, TestCategories.Smoke)]
public class YouTubeViewsCommandTests
{
    [Fact]
    public void Run_PrintsViewsByKind_FromTheRecordAndTheStoredCounts()
    {
        string folder = Path.Combine(
            Path.GetTempPath(),
            "hr-views-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(folder);
        try
        {
            string library = YouTubeLibraryRecord.PathFor(folder);
            YouTubeLibraryRecord.Append(library, Video("match-1", null));
            YouTubeLibraryRecord.Append(library, Video("gameplay-1", "Li-Ming"));
            var store = new YouTubeViewStore();
            store.Videos["match-1"] = Count(40);
            store.Videos["gameplay-1"] = Count(310);
            string views = YouTubeViewStore.PathFor(folder);
            store.Save(views);
            using var console = new StringWriter();

            int exit = ViewsCommand.Run(library, views, weeks: 8, heroVideos: 1, console);

            string text = console.ToString();
            Assert.Equal(0, exit);
            Assert.Contains("Public videos: 2, 2 with a view count, 0 not read yet.", text);
            Assert.Contains("By kind of video:", text);
            Assert.Contains("Match spectate", text);
            Assert.Contains("Hero gameplay", text);
            Assert.Contains("Li-Ming", text);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Run_WithoutTheFiles_SaysNoCountsWereRead()
    {
        string folder = Path.Combine(
            Path.GetTempPath(),
            "hr-views-" + Guid.NewGuid().ToString("N")
        );
        using var console = new StringWriter();

        int exit = ViewsCommand.Run(
            Path.Combine(folder, "youtube-library.jsonl"),
            Path.Combine(folder, "youtube-views.json"),
            weeks: 8,
            heroVideos: 3,
            console
        );

        Assert.Equal(0, exit);
        Assert.Contains("No view counts yet.", console.ToString());
    }

    private static YouTubeViewCount Count(long views) =>
        new() { Views = views, ReadAt = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero) };

    private static YouTubeLibraryVideo Video(string id, string heroFocus) =>
        new()
        {
            VideoId = id,
            Kind = YouTubeLibraryRecord.Full,
            Map = "Cursed Hollow",
            Mode = "Storm League",
            GameVersion = "2.57.1.98858",
            PrivacyStatus = "public",
            UploadedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
            HeroFocus = heroFocus,
        };
}
