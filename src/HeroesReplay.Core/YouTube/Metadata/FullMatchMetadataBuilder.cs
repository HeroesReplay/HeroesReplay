using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HeroesReplay.Core.Analysis.Insights;
using HeroesReplay.Core.Analysis.Insights.Awards;
using HeroesReplay.Core.Analysis.Insights.Focused;
using HeroesReplay.Core.Analysis.Insights.Objectives;
using HeroesReplay.Core.Analysis.Insights.Players;
using HeroesReplay.Core.Clips;
using HeroesReplay.Core.HeroesData;
using HeroesReplay.Core.HeroesProfile;
using HeroesReplay.Core.MediaPolicy;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.YouTube.Metadata.Highlights;

namespace HeroesReplay.Core.YouTube.Metadata;

public sealed class FullMatchMetadataOptions
{
    public bool IncludeSpoilers { get; init; }
    public bool IncludeRequestAttribution { get; init; } = true;
    public string CategoryId { get; init; } = "20";
    public YouTubeTitleSettings Titles { get; init; }

    /// <summary>
    /// The marker the uploader puts before the title (<c>[TEST]</c>). A focus title leaves room
    /// for it, so the marked title still fits YouTube's 100 characters.
    /// </summary>
    public string TitleMarker { get; init; }
}

public sealed record FullMatchMetadataInput
{
    public int? ReplayId { get; init; }
    public DateTime? GameDateUtc { get; init; }
    public string GameVersion { get; init; }
    public string Map { get; init; }
    public string MapAlternativeName { get; init; }
    public string HeroesProfileMap { get; init; }
    public string GameMode { get; init; }
    public string Rank { get; init; }
    public double? AverageMmr { get; init; }
    public string FocusHero { get; init; }
    public IReadOnlyList<ReplayMediaPlayer> Roster { get; init; }
    public IReadOnlyList<Hero> HeroCatalog { get; init; }
    public bool RecordAndUpload { get; init; }
    public string RequestedBy { get; init; }

    /// <summary>True only when the reward named a player slot. A focus hero alone does not change the title.</summary>
    public bool NamedPlayer { get; init; }
    public IReadOnlyList<TeamKillClip> NotableEvents { get; init; }

    /// <summary>
    /// The cycle's focus pick (#433): the title leads with its build and hero
    /// (<c>Teleport Li-Ming gameplay</c>) and the description names it. Null for any other video;
    /// a viewer request never has one.
    /// </summary>
    public HeroFocusFacts HeroFocus { get; init; }

    /// <summary>The focus player's kills, deaths and assists (<c>12/0/9</c>), or null.</summary>
    public string HeroFocusKda { get; init; }

    /// <summary>
    /// The focus player's <c>Name#1234</c>, only so the roster can leave their name out. Never
    /// written anywhere.
    /// </summary>
    public string HeroFocusPlayer { get; init; }

    /// <summary>
    /// The gameplay player's mastery tier on their hero, from the replay (#603): 3 is hero level
    /// 50, 4 is 75, 5 is 100 or more. A hero gameplay title may say the level (#607). 0 when
    /// lower or unknown.
    /// </summary>
    public int HeroFocusMasteryTier { get; init; }

    /// <summary>Caller sets this only after completion and media validation. It is not inferred.</summary>
    public bool IsCompleteRecording { get; init; }
    public string Winner { get; init; }

    /// <summary>
    /// Heroes Profile hero statistics for the replay's patch and game type, or null. Only used
    /// when <c>YouTube:Titles:StatHooks:Enabled</c> is true.
    /// </summary>
    public HeroStatsSnapshot HeroStats { get; init; }

    /// <summary>
    /// The replay's match insights (#412), or null. Used only when
    /// <c>YouTube:Titles:Highlights:Enabled</c> is true.
    /// </summary>
    public MatchInsights Insights { get; init; }

    /// <summary>
    /// The players' Heroes Profile histories before the match (from the focus card), or empty.
    /// Used only when <c>YouTube:Titles:PlayerStories:Enabled</c> is true.
    /// </summary>
    public IReadOnlyList<PlayerStoryFacts> PlayerStories { get; init; }

    /// <summary>
    /// The heroes-data2 skin catalog, or null. Notable skins are listed under the talent builds,
    /// and a hero focus title names its hero's new skin (<c>YouTube:Titles:Skins</c>).
    /// </summary>
    public SkinCatalog Skins { get; init; }
}

public sealed class FullMatchMetadata
{
    public string TemplateVersion { get; init; }
    public string Title { get; init; }
    public string Description { get; init; }
    public IReadOnlyList<string> DescriptionLines { get; init; }
    public IReadOnlyList<string> Tags { get; init; }
    public int? ReplayId { get; init; }
    public string HeroesProfileUrl { get; init; }
    public string CategoryId { get; init; }
    public string Map { get; init; }
    public string GameMode { get; init; }
    public string Rank { get; init; }
    public int? AverageMmr { get; init; }
    public string FocusHero { get; init; }
    public bool ClaimsFullMatch { get; init; }
    public bool ClaimsPentakill { get; init; }
    public bool ClaimsTeamWipe { get; init; }
    public bool IncludesSpoiler { get; init; }

    /// <summary>
    /// The Heroes Profile statistics hook picked for the title's draft slot, or null. Its
    /// <c>Stats:</c> line and the attribution stay in the description even when a long title drops it.
    /// </summary>
    public string StatHook { get; init; }

    /// <summary>The title, when it carries a match highlight (#412) as its hook; else null.</summary>
    public string Highlight { get; init; }

    /// <summary>
    /// The description's first line (#601): <c>Match spectate: …</c> or <c>Li-Ming gameplay: …</c>.
    /// It is also <see cref="DescriptionLines"/>' first entry.
    /// </summary>
    public string ModeLine { get; init; }

    /// <summary>
    /// The player story picked from Heroes Profile match history, or null. Its <c>Story:</c> line
    /// stays in the description even when the title leads with something else.
    /// </summary>
    public string PlayerStory { get; init; }
}

public static class FullMatchMetadataBuilder
{
    public const string TemplateVersion = "14";
    public const int TitleMaxCharacters = 100;
    public const int DescriptionMaxCharacters = 5000;
    public const int TagMaxCharacters = 30;
    public const int TagsMaxCharacters = 500;

    private const string HeroesProfileUrlPrefix =
        "https://www.heroesprofile.com/Match/Single/?replayID=";

    public static FullMatchMetadata Build(
        FullMatchMetadataInput input,
        FullMatchMetadataOptions options
    )
    {
        if (options == null)
        {
            options = new FullMatchMetadataOptions();
        }

        string category = Clean(options.CategoryId, 16) ?? "20";
        YouTubeTitleSettings titles = options.Titles ?? new YouTubeTitleSettings();
        if (input == null)
        {
            return Empty(category);
        }

        int? replayId = input.ReplayId is int id && id > 0 ? id : null;
        string replayText = replayId?.ToString(CultureInfo.InvariantCulture);
        string profileUrl = replayId == null ? null : HeroesProfileUrlPrefix + replayText;
        string map = EnglishMapNames.Prefer(
            input.HeroesProfileMap,
            input.Map,
            input.MapAlternativeName
        );
        map = Clean(map, 120);
        string mode = Clean(input.GameMode, 80);
        string rank = Clean(input.Rank, 40);
        string focus = Clean(input.FocusHero, 40);
        string build = Clean(input.GameVersion, 40);
        string requestor = options.IncludeRequestAttribution ? Clean(input.RequestedBy, 40) : null;
        if (!input.RecordAndUpload)
        {
            requestor = null;
        }

        TeamKillClip[] events = ReplayMediaEvidence.Accepted(input.NotableEvents);
        bool pentakill = ReplayMediaEvidence.HasKind(events, TeamKillClips.PentakillKind);
        bool teamWipe = ReplayMediaEvidence.AnyWipedTeam(events);
        int? mmr = RoundedMmr(input.AverageMmr);
        string describedWhen = DateLabel(input.GameDateUtc);
        string winner = options.IncludeSpoilers ? Clean(input.Winner, 80) : null;
        MatchDraft draft = MatchDraft.Read(input.HeroCatalog, input.Roster, titles);
        string featuredHero = HeroFeature.Select(
            titles,
            input.HeroCatalog,
            input.Roster,
            input.GameDateUtc
        );
        bool namedLead = input.NamedPlayer && titles.NamedPlayerTitles && focus != null;
        if (namedLead && featuredHero != null && HeroDraft.SameName(featuredHero, focus))
        {
            featuredHero = null;
        }

        // A hero gameplay video (#601): the cycle's focus pick (#433), else a request that named a
        // player. Its hero and score lead the title on their own: no feature, hook or highlight.
        HeroFocusFacts heroFocus = input.NamedPlayer ? null : input.HeroFocus;
        string focusHero = Clean(heroFocus?.Hero, 40);
        string focusBuild = Clean(heroFocus?.Build, 60);
        string focusRole = Clean(heroFocus?.Role, 40);
        string gameplayHero = focusHero ?? (namedLead ? focus : null);
        SkinSettings skinSettings = titles.Skins ?? new SkinSettings();
        ReplayMediaPlayer focusedPlayer =
            gameplayHero == null
                ? null
                : Focused(
                    input.Roster,
                    focusHero == null ? null : input.HeroFocusPlayer,
                    gameplayHero
                );
        string focusSkin = SkinLines.FocusTitle(
            focusedPlayer,
            input.Skins,
            input.GameDateUtc,
            skinSettings
        );
        HighlightContext highlights =
            titles.Highlights?.Enabled == true && input.Insights != null
                ? new HighlightContext(input.Insights, events, titles.Highlights, replayText)
                : null;
        PlayerLine gameplayLine =
            gameplayHero == null ? null : GameplayLine(input.Insights, focusedPlayer, gameplayHero);
        string focusLabel =
            focusHero != null
                ? (titles.Highlights ?? new HighlightSettings()).BuildLabel(focusBuild, focusHero)
            : gameplayLine != null ? highlights?.BuildLabel(gameplayLine.PlayerIndex, gameplayHero)
            : null;
        // The gameplay player's own history (#607): the one video where a story is about the hero
        // on screen. It can word the title, and its line goes in the description.
        PlayerStorySettings stories = titles.PlayerStories;
        PlayerStoryFacts gameplayStory =
            gameplayHero == null || stories?.Enabled != true
                ? null
                : GameplayStory(input.PlayerStories, focusedPlayer, gameplayHero);
        string gameplayTitle =
            gameplayHero == null
                ? null
                : HeroGameplayTitle.Compose(
                    TitleBudget(options.TitleMarker),
                    GameplayFacts(
                        gameplayHero,
                        focusLabel,
                        focusHero == null ? null : Clean(input.HeroFocusKda, 20),
                        gameplayLine,
                        input.Insights,
                        events,
                        input.HeroFocusMasteryTier,
                        PlayerStoryPicker.IsMain(gameplayStory, stories)
                            ? gameplayStory.CareerGames ?? 0
                            : 0,
                        PlayerStoryPicker.IsOneTrick(gameplayStory, stories),
                        titles
                    ),
                    focusSkin,
                    map,
                    mode,
                    rank,
                    draft.Title,
                    replayText
                );
        if (
            gameplayHero != null
            && featuredHero != null
            && HeroDraft.SameName(featuredHero, gameplayHero)
        )
        {
            featuredHero = null;
        }

        StatHook hook =
            draft.Title == null && gameplayTitle == null
                ? Hook(input, titles, map, mode, null, featuredHero)
                : null;
        string hookTitle = Clean(hook?.Title, 80);

        // A match spectate's story goes in the description only: its title names no one player's
        // story, and the camera does not follow them. A hero gameplay video's story is its own
        // player's.
        PlayerStory story =
            gameplayStory != null
                ? PlayerStoryPicker.Pick(
                    new[] { gameplayStory },
                    replayId,
                    Array.Empty<string>(),
                    stories
                )
            : gameplayTitle == null && stories?.Enabled == true
                ? PlayerStoryPicker.Pick(
                    input.PlayerStories,
                    replayId,
                    Named(featuredHero),
                    titles.PlayerStories
                )
            : null;
        string storyTitle = Clean(story?.Title, 80);
        string storyLine = storyTitle == null ? null : Clean(story.Line, 400);

        // A match spectate video (#601) names the heroes the camera followed most. Its hook is
        // about the match, or a kill feat of a hero the title names.
        IReadOnlyList<FocusShare> screenTime =
            highlights == null || gameplayTitle != null
                ? Array.Empty<FocusShare>()
                : MatchSpectateTitle.ScreenTime(input.Insights.Focus, titles.MatchSpectate);
        List<string> shown = screenTime.Select(share => share.Hero.Trim()).ToList();
        Highlight highlight =
            highlights == null || gameplayTitle != null
                ? null
                : HighlightPicker.Default.Pick(highlights, candidate =>
                    MatchHook(candidate, shown)
                );
        bool featureNamed =
            featuredHero != null
            && (
                shown.Any(hero => HeroDraft.SameName(hero, featuredHero))
                || (highlight != null && highlight.IsAbout(featuredHero))
            );
        string usedHook = null;
        string title = gameplayTitle
            ?? MatchSpectateTitle.Compose(
                TitleBudget(options.TitleMarker),
                shown,
                highlight?.Variants,
                featureNamed ? null : FeatureSegment(titles, featuredHero),
                map,
                mode,
                rank,
                draft.Title ?? hookTitle,
                replayText,
                out usedHook
            );
        if (usedHook == null)
        {
            highlight = null;
        }

        // The tags keep the match's best highlight, as the description lists it, whether or not
        // the title may carry it.
        Highlight tagged = highlight
            ?? (highlights == null ? null : HighlightPicker.Default.Pick(highlights));

        // Nothing known about the replay means nothing is claimed about the video either.
        var lines = new List<string>();
        string modeLine =
            title.Length == 0 ? null : ModeLine(gameplayTitle == null ? null : gameplayHero);
        AddLine(lines, modeLine);
        AddLine(lines, MatchSpectateTitle.ScreenTimeLine(screenTime));
        if (hookTitle != null || storyLine != null)
        {
            // Heroes Profile's terms: the attribution sits near the top, where YouTube shows it unfolded.
            lines.Add(StatHookPicker.Attribution);
        }

        if (input.IsCompleteRecording)
        {
            lines.Add(CompleteRecordingLine);
        }

        AddLine(lines, replayText == null ? null : "Replay ID: " + replayText);
        AddLine(lines, profileUrl == null ? null : "Heroes Profile: " + profileUrl);
        AddLine(lines, describedWhen == null ? null : "Date: " + describedWhen + " UTC");
        AddLine(lines, build == null ? null : "Build: " + build);
        AddLine(lines, map == null ? null : "Map: " + map);
        AddLine(lines, mode == null ? null : "Mode: " + mode);
        AddLine(lines, rank == null ? null : "Rank: " + rank);
        AddLine(lines, focus == null ? null : "Featured: " + focus);
        AddLine(lines, HeroFocusLine(focusHero, focusBuild, focusRole));
        AddLine(lines, draft.Line == null ? null : "Draft: " + draft.Line);
        AddLine(lines, featuredHero == null ? null : "Featuring: " + featuredHero);
        AddLine(lines, hookTitle == null ? null : Clean(hook.StatsLine, 400));
        AddLine(lines, storyLine);
        AddLine(
            lines,
            highlights == null ? Highlights(events) : HighlightLines.Highlights(highlights, events)
        );
        AddLine(lines, highlights == null ? null : HighlightLines.SoloLanes(highlights));
        AddLine(lines, highlights == null ? null : HighlightLines.Camps(highlights));
        AddLine(lines, requestor == null ? null : "Requested by: " + requestor);
        string resultLine = winner == null ? null : "Result: " + winner;
        AddLine(lines, resultLine);
        AddRoster(lines, input.Roster, heroFocus == null ? null : input.HeroFocusPlayer);
        if (highlights != null)
        {
            lines.AddRange(HighlightLines.TalentBuilds(highlights));
        }

        // Skins sit under the talent builds: they matter less, so they are cut first.
        lines.AddRange(
            SkinLines.Description(input.Roster, input.Skins, input.GameDateUtc, skinSettings)
        );

        IReadOnlyList<string> kept = FitLines(lines);
        string description = string.Join("\n", kept);
        string[] tags = Tags(
            map,
            mode,
            rank,
            focus,
            gameplayTitle == null
                ? Array.Empty<string>()
                : new[]
                {
                    gameplayHero,
                    HeroGameplayTitle.Tag(gameplayHero),
                    focusLabel,
                    focusRole,
                },
            SkinLines.Tags(
                input.Roster,
                focusedPlayer,
                input.Skins,
                input.GameDateUtc,
                skinSettings
            ),
            pentakill,
            teamWipe,
            replayId != null,
            modeLine == null ? null
                : gameplayTitle == null ? MatchSpectateTitle.Mode
                : HeroGameplayTitle.Mode,
            HighlightTags(draft.Labels, highlights, tagged).Concat(shown).ToList()
        );
        if (titles.GameName?.FullMatches == true)
        {
            title = titles.GameName.Append(title, TitleBudget(options.TitleMarker));
        }

        string combined = title + "\n" + description;
        return new FullMatchMetadata
        {
            TemplateVersion = TemplateVersion,
            Title = title,
            Description = description,
            DescriptionLines = kept,
            Tags = tags,
            ReplayId = replayId,
            HeroesProfileUrl = profileUrl,
            CategoryId = category,
            Map = map,
            GameMode = mode,
            Rank = rank,
            AverageMmr = mmr,
            FocusHero = focus,
            ClaimsFullMatch = input.IsCompleteRecording && Has(description, CompleteRecordingLine),
            ModeLine = modeLine,
            ClaimsPentakill = pentakill && Has(combined, "pentakill"),
            ClaimsTeamWipe = teamWipe && Has(combined, "team wipe"),
            IncludesSpoiler = resultLine != null && Has(description, resultLine),
            StatHook = hookTitle,
            Highlight = highlight == null ? null : title,
            PlayerStory = storyTitle,
        };
    }

    /// <summary>
    /// The composition labels, then the highlight's tag and, when it is about one hero with a
    /// strong build, that build with the hero (<c>Teleport Li-Ming</c>). They come last, so the
    /// 500-character budget drops them first.
    /// </summary>
    private static IReadOnlyList<string> HighlightTags(
        IReadOnlyList<string> labels,
        HighlightContext highlights,
        Highlight highlight
    )
    {
        var tags = new List<string>(labels ?? Array.Empty<string>());
        if (highlights == null || highlight == null)
        {
            return tags;
        }

        if (!string.IsNullOrWhiteSpace(highlight.Tag))
        {
            tags.Add(highlight.Tag);
        }

        if (highlight.Hero != null && highlights.LineFor(highlight.Hero) is { } line)
        {
            string build = highlights.BuildLabel(line.PlayerIndex, highlight.Hero);
            if (build != null)
            {
                tags.Add(build);
            }
        }

        return tags;
    }

    /// <summary>
    /// <c>Hero focus: Li-Ming (Teleport Build), Ranged Assassin</c>: the line the library reads a
    /// focus video's hero and role back from (<see cref="Playlists.YouTubeVideoFacts"/>).
    /// </summary>
    public static string HeroFocusLine(string hero, string build, string role)
    {
        if (string.IsNullOrWhiteSpace(hero))
        {
            return null;
        }

        string line = HeroFocusLabel + " " + hero.Trim();
        if (!string.IsNullOrWhiteSpace(build))
        {
            line += " (" + build.Trim() + ")";
        }

        return string.IsNullOrWhiteSpace(role) ? line : line + ", " + role.Trim();
    }

    public const string HeroFocusLabel = "Hero focus:";

    /// <summary>YouTube's 100 characters, less the marker and its space.</summary>
    private static int TitleBudget(string marker) =>
        string.IsNullOrWhiteSpace(marker)
            ? TitleMaxCharacters
            : TitleMaxCharacters - marker.Trim().Length - 1;

    /// <summary>
    /// The description's first line (#601): which of the two kinds of video this is, and what the
    /// camera does in it.
    /// </summary>
    public static string ModeLine(string gameplayHero) =>
        string.IsNullOrWhiteSpace(gameplayHero)
            ? MatchSpectateTitle.Mode
                + ": the camera follows the action across all ten heroes, not one player."
            : HeroGameplayTitle.Lead(gameplayHero)
                + ": the camera follows "
                + gameplayHero.Trim()
                + " for the whole match, and shows the rest of the game only while "
                + gameplayHero.Trim()
                + " is dead.";

    /// <summary>The line of a recording that ran from the start of the match to its end.</summary>
    public const string CompleteRecordingLine = "Complete match recording.";

    /// <summary>
    /// A match spectate title's hook: a highlight about the match, or a pentakill or repeated
    /// triple kills of a hero the title already names for their screen time. One hero's score,
    /// award or MVP never leads a video the camera did not give them.
    /// </summary>
    private static bool MatchHook(Highlight candidate, IReadOnlyList<string> shown) =>
        candidate.Hero == null
        || (
            candidate.Kind is HighlightKind.Pentakill or HighlightKind.TripleKill
            && shown.Any(hero => HeroDraft.SameName(hero, candidate.Hero))
        );

    /// <summary>
    /// The gameplay hero's score line in the insights: the one on the focused player's team, or the
    /// only one on that hero.
    /// </summary>
    private static PlayerLine GameplayLine(
        MatchInsights insights,
        ReplayMediaPlayer player,
        string hero
    )
    {
        if (insights?.Players?.Lines == null)
        {
            return null;
        }

        List<PlayerLine> lines = insights
            .Players.Lines.Where(line =>
                !line.IsAi
                && HeroDraft.SameName(line.Hero, hero)
                && (player == null || line.Team == player.Team)
            )
            .ToList();
        return lines.Count == 1 ? lines[0] : null;
    }

    /// <summary>
    /// What a hero gameplay title may say: the player's score (the insights' line, else the focus
    /// pick's <c>12/0/9</c>), and with insights the MVP award, the damage share, pentakills,
    /// repeated triple kills, a standout award and the objective standout.
    /// </summary>
    private static HeroGameplayTitle.Facts GameplayFacts(
        string hero,
        string label,
        string kda,
        PlayerLine line,
        MatchInsights insights,
        IReadOnlyList<TeamKillClip> events,
        int masteryTier,
        int careerGames,
        bool oneTrick,
        YouTubeTitleSettings titles
    )
    {
        int[] score = line != null ? new[] { line.Kills, line.Deaths, line.Assists } : Score(kda);
        int bursts =
            line == null
                ? 0
                : insights
                    .Bursts.Players.Where(player => player.PlayerIndex == line.PlayerIndex)
                    .Sum(player => player.Bursts.Count);
        PlayerAward award =
            line == null
                ? null
                : insights.Awards.Awards.FirstOrDefault(candidate =>
                    candidate.PlayerIndex == line.PlayerIndex
                );
        ObjectiveInsights objective = line == null ? null : insights.Objectives;
        bool leads =
            objective is { Standout: true, Leader: not null, Label: not null }
            && objective.Leader.PlayerIndex == line.PlayerIndex;
        return new HeroGameplayTitle.Facts
        {
            Settings = titles.HeroGameplay ?? new HeroGameplayTitleSettings(),
            Hero = hero,
            Label = label,
            HasScore = score != null,
            Kills = score?[0] ?? 0,
            Deaths = score?[1] ?? 0,
            Assists = score?[2] ?? 0,
            Mvp = line?.Mvp == true,
            DamageShare = line?.HeroDamageShare ?? 0,
            Pentakills = events.Count(clip =>
                clip.Kind == TeamKillClips.PentakillKind && HeroDraft.SameName(clip.Hero, hero)
            ),
            TripleKills =
                bursts >= Math.Max(2, titles.Highlights?.TripleKillMinBursts ?? 2) ? bursts : 0,
            Feat =
                award == null ? null
                : award.Kind == AwardKind.HatTrick ? "a hat trick"
                : FeatHighlights.Count(award),
            MasteryTier = masteryTier,
            CareerGames = careerGames,
            OneTrick = oneTrick,
            Objective = leads
                ? FeatHighlights.Share(objective.Leader.Share) + " of " + objective.Label
                : null,
        };
    }

    /// <summary>
    /// The gameplay player's history among the replay's: the one on their team and hero, or the
    /// only one on that hero.
    /// </summary>
    private static PlayerStoryFacts GameplayStory(
        IReadOnlyList<PlayerStoryFacts> players,
        ReplayMediaPlayer focused,
        string hero
    )
    {
        List<PlayerStoryFacts> matches = (players ?? Array.Empty<PlayerStoryFacts>())
            .Where(player =>
                player?.History?.IsKnown == true
                && HeroDraft.SameName(player.Hero, hero)
                && (focused == null || player.Team == focused.Team)
            )
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary><c>12/0/9</c> as kills, deaths and assists, or null.</summary>
    private static int[] Score(string kda)
    {
        string[] parts = (kda ?? string.Empty).Split('/');
        var score = new int[3];
        if (parts.Length != 3)
        {
            return null;
        }

        for (int i = 0; i < 3; i++)
        {
            if (
                !int.TryParse(
                    parts[i].Trim(),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out score[i]
                )
            )
            {
                return null;
            }
        }

        return score;
    }

    /// <summary>
    /// The statistics hook for the draft slot when the match has no draft note, or null. The title
    /// never names a hero twice, so the named player and the featured hero are skipped.
    /// </summary>
    private static StatHook Hook(
        FullMatchMetadataInput input,
        YouTubeTitleSettings titles,
        string map,
        string mode,
        string namedFocus,
        string featuredHero
    )
    {
        if (titles.StatHooks?.Enabled != true || input.HeroStats == null)
        {
            return null;
        }

        var named = new List<string>();
        if (namedFocus != null)
        {
            named.Add(namedFocus);
        }

        if (featuredHero != null)
        {
            named.Add(featuredHero);
        }

        return StatHookPicker.Pick(
            input.HeroStats,
            input.HeroCatalog,
            input.Roster,
            map,
            named,
            titles.StatHooks,
            mode,
            input.ReplayId ?? 0
        );
    }

    private static IReadOnlyCollection<string> Named(params string[] heroes) =>
        heroes.Where(hero => !string.IsNullOrWhiteSpace(hero)).ToList();

    private static FullMatchMetadata Empty(string category)
    {
        return new FullMatchMetadata
        {
            TemplateVersion = TemplateVersion,
            Title = string.Empty,
            Description = string.Empty,
            DescriptionLines = Array.Empty<string>(),
            Tags = Array.Empty<string>(),
            CategoryId = category,
            ClaimsFullMatch = false,
            ClaimsPentakill = false,
            ClaimsTeamWipe = false,
            IncludesSpoiler = false,
        };
    }

    private static string FeatureSegment(YouTubeTitleSettings titles, string hero)
    {
        if (string.IsNullOrWhiteSpace(hero))
        {
            return null;
        }

        string prefix =
            titles == null || string.IsNullOrWhiteSpace(titles.FeaturePrefix)
                ? "Ft."
                : titles.FeaturePrefix.Trim();
        return prefix + " " + hero.Trim();
    }

    private static string Highlights(IReadOnlyList<TeamKillClip> events)
    {
        if (events == null || events.Count == 0)
        {
            return null;
        }

        var parts = new List<string>();
        int limit = Math.Min(events.Count, 8);
        for (int i = 0; i < limit; i++)
        {
            TeamKillClip clip = events[i];
            string kind = clip.WipedTeam ? "pentakill (team wipe)" : "pentakill";
            string hero = Clean(clip.Hero, 40);
            parts.Add(hero == null ? kind : hero + " " + kind);
        }

        return "Highlights: " + string.Join("; ", parts);
    }

    /// <summary>
    /// Each team's heroes with their players' names. A focus video (#433) names its focused hero
    /// without the player: the video never says who it follows.
    /// </summary>
    private static void AddRoster(
        List<string> lines,
        IReadOnlyList<ReplayMediaPlayer> roster,
        string unnamed
    )
    {
        AddLine(lines, RosterLine("Blue", roster, 0, unnamed));
        AddLine(lines, RosterLine("Red", roster, 1, unnamed));
    }

    private static string RosterLine(
        string teamName,
        IReadOnlyList<ReplayMediaPlayer> roster,
        int team,
        string unnamed
    )
    {
        if (roster == null)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (ReplayMediaPlayer player in roster)
        {
            if (player == null || player.Team != team)
            {
                continue;
            }

            string described = IsPlayer(player, unnamed)
                ? Clean(player.Hero, 40)
                : Describe(player);
            if (!string.IsNullOrWhiteSpace(described))
            {
                parts.Add(described);
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        return teamName + ": " + string.Join(", ", parts);
    }

    /// <summary>
    /// The focus video's player: the roster entry with the pick's <c>Name#1234</c>, else the only
    /// one on the focus hero.
    /// </summary>
    private static ReplayMediaPlayer Focused(
        IReadOnlyList<ReplayMediaPlayer> roster,
        string battleTag,
        string hero
    )
    {
        if (roster == null)
        {
            return null;
        }

        ReplayMediaPlayer onHero = null;
        int heroCount = 0;
        foreach (ReplayMediaPlayer player in roster)
        {
            if (player == null)
            {
                continue;
            }

            if (IsPlayer(player, battleTag))
            {
                return player;
            }

            if (HeroDraft.SameName(player.Hero, hero))
            {
                onHero = player;
                heroCount++;
            }
        }

        return heroCount == 1 ? onHero : null;
    }

    /// <summary>The roster player is <paramref name="battleTag"/> (<c>Name#1234</c>).</summary>
    private static bool IsPlayer(ReplayMediaPlayer player, string battleTag) =>
        !string.IsNullOrWhiteSpace(battleTag)
        && !player.IsAi
        && !string.IsNullOrWhiteSpace(player.Name)
        && string.Equals(
            player.Name.Trim() + "#" + player.BattleTag,
            battleTag.Trim(),
            StringComparison.OrdinalIgnoreCase
        );

    private static string Describe(ReplayMediaPlayer player)
    {
        string hero = Clean(player.Hero, 40);
        if (player.IsAi)
        {
            return hero == null ? "AI" : hero + " (AI)";
        }

        string account = Account(player);
        if (hero != null && account != null)
        {
            return hero + " (" + account + ")";
        }

        return hero ?? account;
    }

    /// <summary>
    /// The display name without the BattleTag number. YouTube turns <c>#1234</c> in a description into a hashtag.
    /// </summary>
    private static string Account(ReplayMediaPlayer player)
    {
        string name = Clean(player.Name, 40);
        int hash = name?.IndexOf('#') ?? -1;
        return hash < 0 ? name : Clean(name.Substring(0, hash), 40);
    }

    private static string[] Tags(
        string map,
        string mode,
        string rank,
        string focus,
        IReadOnlyList<string> heroFocus,
        IReadOnlyList<string> skins,
        bool pentakill,
        bool teamWipe,
        bool replayKnown,
        string videoMode,
        IReadOnlyList<string> compositions
    )
    {
        var tags = new List<string>();
        AddTag(tags, map);
        AddTag(tags, mode);
        AddTag(tags, ReplayMediaRanks.Display(rank));
        AddTag(tags, focus);
        foreach (string tag in heroFocus)
        {
            AddTag(tags, tag);
        }

        foreach (string tag in skins)
        {
            AddTag(tags, tag);
        }

        if (pentakill)
        {
            AddTag(tags, "Pentakill");
        }

        if (teamWipe)
        {
            AddTag(tags, "Team wipe");
        }

        if (tags.Count > 0 || replayKnown)
        {
            AddTag(tags, "Heroes of the Storm");
            AddTag(tags, videoMode);
        }

        // One tag per composition label, then the highlight's tags and the heroes a match spectate
        // title names. They come last, so the 500-character budget drops them first.
        if (compositions != null)
        {
            foreach (string label in compositions)
            {
                AddTag(tags, label);
            }
        }

        while (tags.Count > 0 && string.Join(",", tags).Length > TagsMaxCharacters)
        {
            tags.RemoveAt(tags.Count - 1);
        }

        return tags.ToArray();
    }

    private static void AddTag(List<string> tags, string value)
    {
        string clean = Clean(value, TagMaxCharacters);
        if (clean == null)
        {
            return;
        }

        clean = clean.Replace(",", string.Empty).Trim();
        if (clean.Length == 0)
        {
            return;
        }

        if (clean.Length > TagMaxCharacters)
        {
            clean = clean.Substring(0, TagMaxCharacters).TrimEnd();
        }

        foreach (string tag in tags)
        {
            if (string.Equals(tag, clean, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        tags.Add(clean);
    }

    private static IReadOnlyList<string> FitLines(List<string> lines)
    {
        while (lines.Count > 1 && JoinLength(lines) > DescriptionMaxCharacters)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        if (lines.Count == 1 && lines[0].Length > DescriptionMaxCharacters)
        {
            lines[0] = lines[0].Substring(0, DescriptionMaxCharacters);
        }

        return lines.ToArray();
    }

    private static int JoinLength(List<string> lines)
    {
        int length = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                length++;
            }

            length += lines[i].Length;
        }

        return length;
    }

    private static void AddLine(List<string> lines, string line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            lines.Add(line);
        }
    }

    private static int? RoundedMmr(double? mmr)
    {
        if (mmr is not double value || double.IsNaN(value) || double.IsInfinity(value) || value < 0)
        {
            return null;
        }

        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        if (rounded > int.MaxValue)
        {
            return int.MaxValue;
        }

        return (int)rounded;
    }

    private static string DateLabel(DateTime? gameDate)
    {
        if (gameDate is not DateTime value || value.Kind == DateTimeKind.Local)
        {
            return null;
        }

        return value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    private static bool Has(string text, string phrase)
    {
        return text != null
            && phrase != null
            && text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static string Clean(string value, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || max <= 0)
        {
            return null;
        }

        var chars = new char[value.Length];
        int count = 0;
        bool pendingSpace = false;
        foreach (char character in value.Trim())
        {
            if (character == '<' || character == '>')
            {
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (count == 0 || pendingSpace)
                {
                    continue;
                }

                chars[count++] = ' ';
                pendingSpace = true;
                continue;
            }

            chars[count++] = character;
            pendingSpace = false;
            if (count >= max)
            {
                break;
            }
        }

        if (count == 0)
        {
            return null;
        }

        if (chars[count - 1] == ' ')
        {
            count--;
        }

        return count == 0 ? null : new string(chars, 0, count);
    }
}
