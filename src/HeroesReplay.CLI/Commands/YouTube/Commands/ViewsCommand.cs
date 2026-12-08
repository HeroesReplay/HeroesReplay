using System.CommandLine;
using System.IO;
using HeroesReplay.Core.Configuration;
using HeroesReplay.Core.YouTube.Playlists;
using HeroesReplay.Core.YouTube.Views;

namespace HeroesReplay.CLI.Commands.YouTube.Commands;

/// <summary>
/// How the channel's videos were watched, by kind (#608), from the library record and the view
/// counts the library pass keeps. It calls nothing.
/// </summary>
public class ViewsCommand : Command
{
    public ViewsCommand()
        : base(
            "views",
            "Report how the channel's public videos were watched, by kind of video (match spectate, hero gameplay, clips), then each kind by upload week, and hero gameplay by hero. Reads Data\\youtube-library.jsonl and the view counts the library pass keeps in Data\\youtube-views.json (YouTube:LibraryViews). Read-only: it does not call YouTube."
        )
    {
        var weeksOption = new Option<int>("--weeks")
        {
            Description = "Upload weeks to list for each kind.",
            DefaultValueFactory = _ => 8,
        };
        var heroVideosOption = new Option<int>("--hero-videos")
        {
            Description = "Hero gameplay videos a hero needs to be listed.",
            DefaultValueFactory = _ => 3,
        };
        var libraryOption = new Option<string>("--library")
        {
            Description = "The YouTube library record. Default Data\\youtube-library.jsonl.",
        };
        var viewsOption = new Option<string>("--views")
        {
            Description = "The view counts. Default Data\\youtube-views.json.",
        };
        Options.Add(weeksOption);
        Options.Add(heroVideosOption);
        Options.Add(libraryOption);
        Options.Add(viewsOption);

        SetAction(parseResult =>
        {
            AppSettings settings = ServiceCollectionExtensions.LoadOfflineSettings();
            string data = settings.Location?.DataDirectory;
            return Run(
                parseResult.GetValue(libraryOption) ?? YouTubeLibraryRecord.PathFor(data),
                parseResult.GetValue(viewsOption) ?? YouTubeViewStore.PathFor(data),
                parseResult.GetValue(weeksOption),
                parseResult.GetValue(heroVideosOption),
                parseResult.InvocationConfiguration.Output
            );
        });
    }

    public static int Run(
        string libraryPath,
        string viewsPath,
        int weeks,
        int heroVideos,
        TextWriter output
    )
    {
        YouTubeViewReport report = YouTubeViewReport.Build(
            YouTubeLibraryRecord.Read(libraryPath).Values,
            YouTubeViewStore.Load(viewsPath),
            weeks,
            heroVideos
        );
        output.WriteLine(report.Text());
        return 0;
    }
}
