using System;
using System.IO;
using System.Linq;
using HeroesReplay.Core.YouTube.Playlists;
using HeroesReplay.Core.YouTube.Views;
using Xunit;

namespace HeroesReplay.Tests.Unit.YouTube.Views;

/// <summary>
/// The view report (#608): what each kind of video was watched, from the library record and the
/// stored counts.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public class YouTubeViewReportTests
{
    private static readonly DateTimeOffset Read = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Kinds_AreMatchSpectateHeroGameplayAndClips_WithMeanAndMedian()
    {
        YouTubeLibraryVideo[] record =
        {
            Video("m1", uploaded: "2026-12-01"),
            Video("m2", uploaded: "2026-12-02"),
            Video("m3", uploaded: "2026-11-24"),
            Video("g1", uploaded: "2026-12-01", heroFocus: "Li-Ming"),
            Video("g2", uploaded: "2026-12-03", heroFocus: "Li-Ming"),
            Video("g3", uploaded: "2026-12-03", heroFocus: "li-ming"),
            Video("g4", uploaded: "2026-12-03", request: "Illidan"),
            Video("c1", uploaded: "2026-12-02", clip: true),
            Video("private", uploaded: "2026-12-02", privacy: "private"),
            Video("unread", uploaded: "2026-12-02"),
        };
        YouTubeViewStore views = Views(
            ("m1", 10),
            ("m2", 30),
            ("m3", 200),
            ("g1", 100),
            ("g2", 300),
            ("g3", 500),
            ("g4", 50),
            ("c1", 1000),
            ("private", 7)
        );

        YouTubeViewReport report = YouTubeViewReport.Build(record, views);

        Assert.Equal(
            new[]
            {
                new YouTubeViewGroup("Match spectate", 3, 240, 80, 30),
                new YouTubeViewGroup("Hero gameplay", 4, 950, 237.5, 300),
                new YouTubeViewGroup("Clips", 1, 1000, 1000, 1000),
            },
            report.Kinds
        );
        Assert.Equal(9, report.PublicVideos);
        Assert.Equal(1, report.Uncounted);
        Assert.Equal(Read, report.NewestRead);

        // The newest week first, the kinds in the same order inside it.
        Assert.Equal(
            new[]
            {
                "2026-11-30 Match spectate",
                "2026-11-30 Hero gameplay",
                "2026-11-30 Clips",
                "2026-11-23 Match spectate",
            },
            report.Weeks.Select(week => week.Name)
        );
        Assert.Equal(
            new YouTubeViewGroup("2026-11-30 Match spectate", 2, 40, 20, 30),
            report.Weeks[0]
        );

        // Li-Ming has three videos, whatever the case; one Illidan request is too few to list.
        YouTubeViewGroup hero = Assert.Single(report.Heroes);
        Assert.Equal(new YouTubeViewGroup("Li-Ming", 3, 900, 300, 300), hero);
    }

    [Fact]
    public void Text_SaysSo_WhenNoCountHasBeenRead()
    {
        string text = YouTubeViewReport
            .Build(new[] { Video("m1", uploaded: "2026-12-01") }, new YouTubeViewStore())
            .Text();

        Assert.Contains("Public videos: 1, 0 with a view count, 1 not read yet.", text);
        Assert.Contains("No view counts yet.", text);
    }

    [Fact]
    public void Text_ListsEachTable()
    {
        string text = YouTubeViewReport
            .Build(
                new[]
                {
                    Video("m1", uploaded: "2026-12-01"),
                    Video("c1", "2026-12-01", clip: true),
                },
                Views(("m1", 12), ("c1", 40))
            )
            .Text();

        Assert.Contains("By kind of video:", text);
        Assert.Contains("Match spectate", text);
        Assert.Contains("By upload week (Monday, UTC):", text);
        Assert.DoesNotContain("Hero gameplay by hero:", text);
    }

    [Fact]
    public void TheStore_RoundTrips_AndAnUnreadableFileIsEmpty()
    {
        string folder = Path.Combine(
            Path.GetTempPath(),
            "hr-views-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(folder);
        try
        {
            string path = YouTubeViewStore.PathFor(folder);
            Views(("m1", 12)).Save(path);

            YouTubeViewStore loaded = YouTubeViewStore.Load(path);
            Assert.Equal(12, loaded.Videos["m1"].Views);
            Assert.Equal(Read, loaded.Videos["m1"].ReadAt);

            File.WriteAllText(path, "{ not json");
            Assert.Empty(YouTubeViewStore.Load(path).Videos);
            Assert.Empty(YouTubeViewStore.Load(Path.Combine(folder, "missing.json")).Videos);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static YouTubeViewStore Views(params (string Id, long Views)[] counts)
    {
        var store = new YouTubeViewStore();
        foreach ((string id, long views) in counts)
        {
            store.Videos[id] = new YouTubeViewCount { Views = views, ReadAt = Read };
        }

        return store;
    }

    private static YouTubeLibraryVideo Video(
        string id,
        string uploaded,
        string heroFocus = null,
        string request = null,
        bool clip = false,
        string privacy = "public"
    ) =>
        new()
        {
            VideoId = id,
            Kind = clip ? YouTubeLibraryRecord.Clip : YouTubeLibraryRecord.Full,
            PrivacyStatus = privacy,
            UploadedAt = DateTimeOffset.Parse(uploaded + "T10:00:00Z"),
            HeroFocus = heroFocus,
            FocusHero = request,
        };
}
