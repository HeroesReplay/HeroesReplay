using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Heroes.ReplayParser;
using HeroesReplay.Core.Builds.Matching;
using HeroesReplay.Core.Builds.Played;
using HeroesReplay.Core.Builds.Reference;
using HeroesReplay.Core.Clips;
using HeroesReplay.Core.HeroesData;
using HeroesReplay.Core.MediaPolicy;
using HeroesReplay.Core.Obs;
using HeroesReplay.Core.Shared;
using HeroesReplay.Core.YouTube.Metadata;

namespace HeroesReplay.Core.HeroFocus.Cards;

/// <summary>
/// What the replay file alone does not say: its Heroes Profile id, rank and average MMR, and the
/// map name Heroes Profile gives it. Any of them may be missing.
/// </summary>
public sealed record FocusReplayFacts(
    string Key,
    int? ReplayId = null,
    string File = null,
    string Rank = null,
    double? AverageMmr = null,
    string HeroesProfileMap = null
)
{
    /// <summary>
    /// The facts in a replay file's name: its Heroes Profile id when the name starts with one
    /// (<c>65550003_Storm League_Diamond 3_…</c>, the download cache's form) and the rank after
    /// it; else the key is the name without its extension.
    /// </summary>
    public static FocusReplayFacts FromFile(string path)
    {
        string name = Path.GetFileName(path);
        string stem = Path.GetFileNameWithoutExtension(path);
        string first = stem.Split('_')[0];
        int? id =
            int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)
            && parsed > 0
                ? parsed
                : null;
        return new FocusReplayFacts(
            id?.ToString(CultureInfo.InvariantCulture) ?? stem,
            id,
            name,
            RankImage.RankFromCacheFileName(name)
        );
    }
}

/// <summary>
/// Reads a parsed replay (events and statistics on) into a <see cref="FocusCard"/> (#433): each
/// player's catalog hero, role, score screen, awards, closest guide build, and both teams'
/// composition labels. Heroes come from the catalog by their spawned unit, so names are English
/// whatever the replay's game language.
/// </summary>
public sealed class FocusCardBuilder
{
    private readonly IGuideCatalog guides;
    private readonly BuildMatcher matcher;
    private readonly YouTubeTitleSettings titles;

    public FocusCardBuilder(
        IGuideCatalog guides,
        BuildMatcher matcher = null,
        YouTubeTitleSettings titles = null
    )
    {
        this.guides = guides ?? throw new ArgumentNullException(nameof(guides));
        this.matcher = matcher ?? new BuildMatcher();
        this.titles = titles ?? new YouTubeTitleSettings();
    }

    public FocusCard Build(
        Replay replay,
        IReadOnlyList<Hero> catalog,
        FocusReplayFacts facts,
        DateTime nowUtc
    )
    {
        if (replay == null)
        {
            throw new ArgumentNullException(nameof(replay));
        }

        if (string.IsNullOrWhiteSpace(facts?.Key))
        {
            throw new ArgumentException("A card needs a key.", nameof(facts));
        }

        catalog ??= Array.Empty<Hero>();
        bool aram = replay.GameMode == GameMode.ARAM;
        var seats = (replay.Players ?? Array.Empty<Player>())
            .Select((player, index) => (Player: player, Index: index))
            .Where(seat => seat.Player != null && seat.Player.PlayerType != PlayerType.Spectator)
            .Select(seat =>
                (seat.Player, seat.Index, Hero: PlayedHero.Find(catalog, replay, seat.Player))
            )
            .ToList();

        IReadOnlyList<ReplayMediaPlayer> roster = seats
            .Select(seat => new ReplayMediaPlayer
            {
                Team = seat.Player.Team,
                Hero = seat.Hero?.Name,
                IsAi = seat.Player.PlayerType == PlayerType.Computer,
            })
            .ToList();
        var comps = new Dictionary<int, List<string>>
        {
            [0] = Comp(catalog, roster, 0),
            [1] = Comp(catalog, roster, 1),
        };

        int? winner = seats.FirstOrDefault(seat => seat.Player.IsWinner).Player?.Team;
        Player regional = seats
            .Select(seat => seat.Player)
            .FirstOrDefault(player =>
                player.PlayerType == PlayerType.Human && player.BattleNetRegionId > 0
            );

        return new FocusCard
        {
            Key = facts.Key.Trim(),
            ReplayId = facts.ReplayId,
            File = facts.File,
            Map = EnglishMapNames.Prefer(
                facts.HeroesProfileMap,
                replay.Map,
                replay.MapAlternativeName
            ),
            GameMode = replay.GameMode.ToString(),
            Rank = string.IsNullOrWhiteSpace(facts.Rank) ? null : facts.Rank.Trim(),
            AverageMmr = facts.AverageMmr,
            Region = RegionName(regional?.BattleNetRegionId ?? 0),
            GameVersion = replay.ReplayVersion,
            GameDateUtc =
                replay.Timestamp == default
                    ? null
                    : DateTime.SpecifyKind(replay.Timestamp, DateTimeKind.Utc),
            LengthSeconds = Math.Round(replay.ReplayLength.TotalSeconds),
            WinnerTeam = winner,
            GuideCheckedAt = CheckedAt(guides),
            BuiltAtUtc = nowUtc,
            Players = seats
                .Select(seat => Player(seat.Player, seat.Index, seat.Hero, winner, aram, comps))
                .ToList(),
            Notable = Notable(replay, catalog),
        };
    }

    /// <summary>
    /// The pentakills the media policy will count when the replay launches (#510), from the same
    /// units it reads (<see cref="ReplayMediaFacts"/>).
    /// </summary>
    private static List<FocusCardNotable> Notable(Replay replay, IReadOnlyList<Hero> catalog) =>
        ReplayMediaEvidence
            .Accepted(TeamKillClips.Select(TeamKillDeaths.FromReplay(replay, catalog)))
            .Select(clip => new FocusCardNotable
            {
                Kind = clip.Kind,
                Hero = clip.Hero,
                Second = clip.FirstDeathSecond,
                WipedTeam = clip.WipedTeam,
            })
            .ToList();

    /// <summary>The talent-build reference's check date, as a card keeps it (<c>2026-10-12</c>).</summary>
    public static string CheckedAt(IGuideCatalog guides) =>
        guides?.Reference?.CheckedAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>NA, EU, KR or CN for a Battle.net region id; null for PTR or an unknown one.</summary>
    public static string RegionName(int regionId) =>
        regionId switch
        {
            1 => "NA",
            2 => "EU",
            3 => "KR",
            5 => "CN",
            _ => null,
        };

    private FocusCardPlayer Player(
        Player player,
        int index,
        Hero hero,
        int? winner,
        bool aram,
        IReadOnlyDictionary<int, List<string>> comps
    )
    {
        bool ai = player.PlayerType == PlayerType.Computer;
        return new FocusCardPlayer
        {
            Index = index,
            Team = player.Team,
            Won = winner != null ? winner == player.Team : player.IsWinner,
            IsAi = ai,
            Name = string.IsNullOrWhiteSpace(player.Name) ? null : player.Name.Trim(),
            BattleTag = player.BattleTag,
            RegionId = player.BattleNetRegionId,
            Hero = hero?.Name,
            AttributeId = hero?.AttributeId,
            UnitId = hero?.UnitId,
            Role = hero?.Role,
            HeroLevel = ai ? 0 : Math.Max(0, player.CharacterLevel),
            MasteryTier = ai ? 0 : MasteryTier(player, hero),
            Stats = ScoreStats.Read(player.ScoreResult),
            Awards = ScoreStats.Awards(player.ScoreResult),
            Build = ai || hero == null ? null : BuildOf(hero, player, aram),
            AllyComp = comps.TryGetValue(player.Team, out List<string> ally) ? ally : new(),
            EnemyComp = comps.TryGetValue(1 - player.Team, out List<string> enemy) ? enemy : new(),
        };
    }

    /// <summary>
    /// The replay's mastery tier for the hero the player is on (1 at hero level 15, up to 5 at
    /// level 100), or 0: the replay lists a tier only for the player's heroes at level 15 or more.
    /// </summary>
    internal static int MasteryTier(Player player, Hero hero)
    {
        foreach (HeroMasteryTier tier in player.HeroMasteryTiers ?? new List<HeroMasteryTier>())
        {
            if (
                tier != null
                && !string.IsNullOrWhiteSpace(tier.HeroAttributeId)
                && (
                    string.Equals(
                        tier.HeroAttributeId,
                        player.HeroAttributeId,
                        StringComparison.OrdinalIgnoreCase
                    )
                    || string.Equals(
                        tier.HeroAttributeId,
                        hero?.AttributeId,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
            )
            {
                return Math.Clamp(tier.TierLevel, 0, 5);
            }
        }

        return 0;
    }

    private FocusCardBuild BuildOf(Hero hero, Player player, bool aram)
    {
        BuildMatch match = matcher.Match(PlayedBuilds.Read(hero, player), guides.Find(hero), aram);
        return match == null
            ? null
            : new FocusCardBuild
            {
                Name = match.Best.Build.Name,
                Tag = match.Best.Build.Tag,
                Score = Math.Round(match.Best.Score, 3),
                Ambiguous = match.Ambiguous,
                Tiers = match.Best.Tiers,
            };
    }

    private List<string> Comp(
        IReadOnlyList<Hero> catalog,
        IReadOnlyList<ReplayMediaPlayer> roster,
        int team
    ) => TeamComposition.Labels(catalog, roster, team, titles).Select(label => label.Key).ToList();
}
