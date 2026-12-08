using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Heroes.ReplayParser;
using HeroesReplay.Core.HeroesData;
using HeroesReplay.Core.HeroFocus.Cards;
using HeroesReplay.HeroesProfile.Client.Replay.Item;
using Microsoft.Kiota.Abstractions.Serialization;

namespace HeroesReplay.Core.HeroesProfile.Interest;

/// <summary>
/// One player's score screen line (#510): the same values whether Heroes Profile's
/// <c>/replay/{id}</c> gave them before the download or a parsed replay's score screen did.
/// </summary>
/// <param name="Takedowns">Kills plus assists.</param>
/// <param name="HighestKillStreak">The most takedowns without dying.</param>
/// <param name="Multikill">The score screen's multikill value (Heroes Profile's <c>multikill</c>, <c>ScoreResult.Multikill</c>).</param>
/// <param name="SecondsOnFire">Seconds the player was on fire.</param>
/// <param name="MasteryTier">
/// How much the player has played the hero, as the game records it (#603, #605): 1 at hero level
/// 15, 2 at 25, 3 at 50, 4 at 75, 5 at 100 or more; 0 below 15 or unknown. Heroes Profile's
/// <c>hero_level</c> gives it as a bucket (<c>100+</c>), a replay as a mastery tier.
/// </param>
/// <param name="Mvp">The game's MVP award.</param>
public sealed record ReplayScoreLine(
    int Team,
    string Hero,
    int Kills,
    int Deaths,
    int Assists,
    int Takedowns,
    int HighestKillStreak,
    int Multikill,
    int SecondsOnFire,
    int MasteryTier = 0,
    bool Mvp = false
);

/// <summary>
/// How the two teams' experience ran through the match (#605), minute by minute, from Heroes
/// Profile's <c>experience_breakdown</c> or a replay's periodic experience. Counted from the
/// fourth minute, once both teams have soaked.
/// </summary>
/// <param name="Minutes">Minutes both teams have a total for.</param>
/// <param name="LeadChanges">Times the team with more experience changed.</param>
/// <param name="WinnerMaxDeficit">
/// The most the winning team was behind, as a share of the two teams' mean experience at that
/// minute: 0.2 is 20% behind. 0 when it never was, or when the winner is unknown.
/// </param>
/// <param name="FinalGap">The gap at the last minute, as the same share.</param>
public sealed record ReplayExperience(
    int Minutes,
    int LeadChanges,
    double WinnerMaxDeficit,
    double FinalGap
)
{
    /// <summary>The first minute counted: before it a lead is one wave of minions.</summary>
    public const int FirstMinute = 3;

    /// <summary>
    /// The shape of two teams' experience totals by minute, or null without three counted minutes.
    /// <paramref name="winner"/> is 0 or 1, or null when not known.
    /// </summary>
    public static ReplayExperience From(
        IReadOnlyList<double> blue,
        IReadOnlyList<double> red,
        int? winner
    )
    {
        int minutes = Math.Min(blue?.Count ?? 0, red?.Count ?? 0);
        if (minutes < FirstMinute + 3)
        {
            return null;
        }

        int changes = 0;
        int leader = 0;
        double deficit = 0;
        double gap = 0;
        for (int minute = FirstMinute; minute < minutes; minute++)
        {
            double mean = (blue[minute] + red[minute]) / 2;
            if (mean <= 0)
            {
                continue;
            }

            double lead = (blue[minute] - red[minute]) / mean;
            int ahead = Math.Sign(lead);
            if (ahead != 0 && leader != 0 && ahead != leader)
            {
                changes++;
            }

            if (ahead != 0)
            {
                leader = ahead;
            }

            // Blue's lead is Red's deficit: the winner's side of it is how far they were behind.
            double behind = winner switch
            {
                0 => -lead,
                1 => lead,
                _ => 0,
            };
            deficit = Math.Max(deficit, behind);
            gap = Math.Abs(lead);
        }

        return new ReplayExperience(minutes, changes, Math.Round(deficit, 4), Math.Round(gap, 4));
    }
}

/// <summary>A replay's players, length, winner and experience, as <see cref="ReplayInterest"/> scores them (#510, #605).</summary>
public sealed record ReplayDetail(
    int ReplayId,
    int? LengthSeconds,
    IReadOnlyList<ReplayScoreLine> Players,
    ReplayExperience Experience = null
)
{
    /// <summary>
    /// Heroes Profile's <c>/replay/{id}</c> answer: <c>players</c> is one array per team of
    /// player objects, each with <c>team</c>, <c>hero.name</c>, <c>hero_level</c>,
    /// <c>match_award.title</c> and a <c>score</c> object (<c>kills</c>, <c>deaths</c>,
    /// <c>assists</c>, <c>takedowns</c>, <c>highest_kill_streak</c>, <c>multikill</c>,
    /// <c>time_on_fire</c> in seconds), <c>game_length</c> is in seconds, <c>winner</c> is the
    /// winning team, and <c>experience_breakdown.data</c> is one entry per team with a
    /// <c>TotalXP</c> for each minute (checked on 66231266, 2026-10-25, and 66934053,
    /// 2026-12-08). Null without players.
    /// </summary>
    public static ReplayDetail From(int replayId, WithReplayGetResponse response)
    {
        var players = new List<ReplayScoreLine>();
        Collect(response?.Players, players);
        return players.Count == 0
            ? null
            : new ReplayDetail(
                replayId,
                response.GameLength,
                players,
                ExperienceOf(response.ExperienceBreakdown, response.Winner)
            );
    }

    /// <summary>The same values from a parsed replay's score screen (statistics on), for offline reports.</summary>
    public static ReplayDetail FromReplay(
        int replayId,
        Replay replay,
        IReadOnlyList<Shared.Hero> catalog = null
    )
    {
        List<ReplayScoreLine> players = (replay?.Players ?? Array.Empty<Player>())
            .Where(player =>
                player?.ScoreResult != null && player.PlayerType != PlayerType.Spectator
            )
            .Select(player => new ReplayScoreLine(
                player.Team,
                PlayedHero.Name(catalog, replay, player) ?? player.Character,
                player.ScoreResult.SoloKills,
                player.ScoreResult.Deaths,
                player.ScoreResult.Assists,
                player.ScoreResult.Takedowns,
                player.ScoreResult.HighestKillStreak,
                player.ScoreResult.Multikill,
                (int)(player.ScoreResult.OnFireTimeonFire?.TotalSeconds ?? 0),
                FocusCardBuilder.MasteryTier(player, null),
                player.ScoreResult.MatchAwards?.Contains(MatchAwardType.MVP) == true
            ))
            .ToList();
        if (players.Count == 0)
        {
            return null;
        }

        int? winner = replay.Players.FirstOrDefault(player => player?.IsWinner == true)?.Team;
        return new ReplayDetail(
            replayId,
            (int)replay.ReplayLength.TotalSeconds,
            players,
            ReplayExperience.From(Totals(replay, 0), Totals(replay, 1), winner)
        );
    }

    /// <summary>One team's experience total at each minute, from the replay's periodic breakdown.</summary>
    private static List<double> Totals(Replay replay, int team) =>
        replay.TeamPeriodicXPBreakdown != null
        && team < replay.TeamPeriodicXPBreakdown.Length
        && replay.TeamPeriodicXPBreakdown[team] != null
            ? replay
                .TeamPeriodicXPBreakdown[team]
                .Where(minute => minute != null)
                .Select(minute => (double)minute.TotalXP)
                .ToList()
            : new List<double>();

    private static ReplayExperience ExperienceOf(UntypedNode breakdown, int? winner)
    {
        if (
            breakdown is not UntypedObject wrapper
            || !wrapper.GetValue().TryGetValue("data", out UntypedNode teamsNode)
            || teamsNode is not UntypedArray teams
        )
        {
            return null;
        }

        var totals = new Dictionary<int, List<double>>();
        foreach (UntypedNode teamNode in teams.GetValue())
        {
            if (
                teamNode is not UntypedObject team
                || !team.GetValue().TryGetValue("data", out UntypedNode rowsNode)
                || rowsNode is not UntypedArray rows
            )
            {
                continue;
            }

            var series = new List<double>();
            foreach (UntypedNode rowNode in rows.GetValue())
            {
                if (rowNode is UntypedObject row)
                {
                    series.Add(Number(row.GetValue(), "TotalXP"));
                }
            }

            totals[Number(team.GetValue(), "team")] = series;
        }

        return
            totals.TryGetValue(0, out List<double> blue)
            && totals.TryGetValue(1, out List<double> red)
            ? ReplayExperience.From(blue, red, winner is 0 or 1 ? winner : null)
            : null;
    }

    private static void Collect(UntypedNode node, List<ReplayScoreLine> players)
    {
        if (node is UntypedArray array)
        {
            foreach (UntypedNode child in array.GetValue())
            {
                Collect(child, players);
            }

            return;
        }

        if (node is not UntypedObject obj)
        {
            return;
        }

        IDictionary<string, UntypedNode> fields = obj.GetValue();
        if (
            !fields.TryGetValue("score", out UntypedNode scoreNode)
            || scoreNode is not UntypedObject
        )
        {
            return;
        }

        IDictionary<string, UntypedNode> score = ((UntypedObject)scoreNode).GetValue();
        string hero =
            fields.TryGetValue("hero", out UntypedNode heroNode)
            && heroNode is UntypedObject heroObj
                ? Text(heroObj.GetValue(), "name")
                : null;
        string award =
            fields.TryGetValue("match_award", out UntypedNode awardNode)
            && awardNode is UntypedObject awardObj
                ? Text(awardObj.GetValue(), "title")
                : null;
        players.Add(
            new ReplayScoreLine(
                Number(fields, "team"),
                hero,
                Number(score, "kills"),
                Number(score, "deaths"),
                Number(score, "assists"),
                Number(score, "takedowns"),
                Number(score, "highest_kill_streak"),
                Number(score, "multikill"),
                Number(score, "time_on_fire"),
                MasteryTierOf(HeroLevel(fields)),
                string.Equals(award, "MVP", StringComparison.OrdinalIgnoreCase)
            )
        );
    }

    /// <summary>
    /// Heroes Profile's <c>hero_level</c> as a mastery tier: <c>100+</c> is 5, <c>75-100</c> 4,
    /// <c>50-75</c> 3, <c>25-50</c> 2, <c>15-25</c> 1, and a level below 15 (a bare number) 0.
    /// </summary>
    public static int MasteryTierOf(string heroLevel)
    {
        string text = (heroLevel ?? string.Empty).Trim();
        int cut = text.IndexOfAny(new[] { '-', '+' });
        string first = cut < 0 ? text : text.Substring(0, cut);
        return int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out int level)
            ? level switch
            {
                >= 100 => 5,
                >= 75 => 4,
                >= 50 => 3,
                >= 25 => 2,
                >= 15 => 1,
                _ => 0,
            }
            : 0;
    }

    /// <summary><c>hero_level</c> as text, whether Heroes Profile sent a bucket or a number.</summary>
    private static string HeroLevel(IDictionary<string, UntypedNode> fields) =>
        !fields.TryGetValue("hero_level", out UntypedNode node) ? null
        : node is UntypedString text ? text.GetValue()
        : Number(fields, "hero_level").ToString(CultureInfo.InvariantCulture);

    private static string Text(IDictionary<string, UntypedNode> fields, string key) =>
        fields.TryGetValue(key, out UntypedNode node) && node is UntypedString text
            ? text.GetValue()
            : null;

    private static int Number(IDictionary<string, UntypedNode> fields, string key)
    {
        if (!fields.TryGetValue(key, out UntypedNode node))
        {
            return 0;
        }

        return node switch
        {
            UntypedInteger integer => integer.GetValue(),
            UntypedLong number => (int)number.GetValue(),
            UntypedDouble number => (int)number.GetValue(),
            UntypedFloat number => (int)number.GetValue(),
            UntypedString text
                when int.TryParse(
                    text.GetValue(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int parsed
                ) => parsed,
            _ => 0,
        };
    }
}
