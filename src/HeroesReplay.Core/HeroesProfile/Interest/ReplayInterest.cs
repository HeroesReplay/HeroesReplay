using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HeroesReplay.Core.MediaPolicy;

namespace HeroesReplay.Core.HeroesProfile.Interest;

/// <summary>
/// A candidate's points and the reasons behind them, for the log, and each reason's signal for
/// the report. <see cref="Gameplay"/> is how good a hero gameplay video its best player would make
/// (<c>deathless-carry</c>, <c>kill-leader</c>, <c>long-streak</c>, <c>on-fire</c>,
/// <c>multikills</c>, <c>expert</c>); <see cref="Match"/> how good a match spectate the game would
/// make (<c>lead-changes</c>, <c>comeback</c>, <c>close-finish</c>, <c>one-sided</c>,
/// <c>long-game</c>, <c>short-game</c>). <c>high-rank</c> counts in both, and once in
/// <see cref="Total"/> (#605).
/// </summary>
public sealed record ReplayInterestScore(
    int Total,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Signals,
    int Gameplay = 0,
    int Match = 0
)
{
    public static readonly ReplayInterestScore None = new(
        0,
        Array.Empty<string>(),
        Array.Empty<string>()
    );

    public override string ToString() =>
        Reasons.Count == 0
            ? $"{Total}"
            : $"{Total}, gameplay {Gameplay}, match {Match} ({string.Join(", ", Reasons)})";
}

/// <summary>
/// How interesting a replay looks from Heroes Profile's <c>/replay/{id}</c> alone (#510, #605),
/// before it is downloaded, in two scores. The gameplay score is about its best player: a
/// standout carry, a long takedown streak, a long time on fire, many multi-kills, and a player
/// with a high hero level who played well. The match score is about the game: how the two teams'
/// experience ran (lead changes, how far the winner was behind, how close it ended), its length,
/// and its league. Every signal is a fact in the answer; nothing is estimated. The points only
/// rank one page's candidates against each other, and nothing read here reaches a title: the
/// winner picks the replay, it is never named.
/// </summary>
public static class ReplayInterest
{
    public static ReplayInterestScore Score(
        ReplayDetail detail,
        string rank,
        ReplayInterestSettings settings
    )
    {
        settings ??= new ReplayInterestSettings();
        if (detail?.Players == null || detail.Players.Count == 0)
        {
            return ReplayInterestScore.None;
        }

        int gameplay = 0;
        int match = 0;
        int shared = 0;
        var reasons = new List<string>();
        var signals = new List<string>();
        void Add(int points, string signal, string reason, bool aboutPlayer)
        {
            if (points == 0)
            {
                return;
            }

            if (aboutPlayer)
            {
                gameplay += points;
            }
            else
            {
                match += points;
            }

            signals.Add(signal);
            reasons.Add(reason);
        }

        ReplayScoreLine carry = Best(
            detail.Players.Where(line =>
                line.Deaths == 0 && line.Kills >= settings.DeathlessCarryKills
            )
        );
        if (carry != null)
        {
            Add(
                settings.DeathlessCarryPoints,
                "deathless-carry",
                "deathless carry " + Line(carry),
                aboutPlayer: true
            );
        }

        ReplayScoreLine leader = Best(
            detail.Players.Where(line =>
                line.Kills >= settings.KillLeaderKills && line.Deaths <= 1 && line != carry
            )
        );
        if (leader != null)
        {
            Add(
                settings.KillLeaderPoints,
                "kill-leader",
                "kill leader " + Line(leader),
                aboutPlayer: true
            );
        }

        ReplayScoreLine streak = detail
            .Players.Where(line => line.HighestKillStreak >= settings.LongStreak)
            .OrderByDescending(line => line.HighestKillStreak)
            .FirstOrDefault();
        if (streak != null)
        {
            Add(
                settings.LongStreakPoints,
                "long-streak",
                $"{streak.HighestKillStreak} takedown streak {streak.Hero}",
                aboutPlayer: true
            );
        }

        ReplayScoreLine fire = detail
            .Players.Where(line => line.SecondsOnFire >= settings.OnFireSeconds)
            .OrderByDescending(line => line.SecondsOnFire)
            .FirstOrDefault();
        if (fire != null)
        {
            Add(
                settings.OnFirePoints,
                "on-fire",
                $"{fire.SecondsOnFire} s on fire {fire.Hero}",
                aboutPlayer: true
            );
        }

        ReplayScoreLine multikills = detail
            .Players.Where(line =>
                settings.MultikillsAt > 0 && line.Multikill >= settings.MultikillsAt
            )
            .OrderByDescending(line => line.Multikill)
            .FirstOrDefault();
        if (multikills != null)
        {
            Add(
                settings.MultikillsPoints,
                "multikills",
                $"multikill {multikills.Multikill} {multikills.Hero}",
                aboutPlayer: true
            );
        }

        // Hyper-expertise (#605): a player the game itself records at a high hero level, who also
        // played well. The level alone is common; the two together are a hero gameplay video.
        ReplayScoreLine expert = detail
            .Players.Where(line =>
                settings.ExpertMasteryTier > 0
                && line.MasteryTier >= settings.ExpertMasteryTier
                && line.Takedowns >= settings.ExpertTakedowns
                && line.Takedowns >= settings.ExpertRatio * Math.Max(1, line.Deaths)
            )
            .OrderByDescending(line => line.MasteryTier)
            .ThenByDescending(line => (double)line.Takedowns / Math.Max(1, line.Deaths))
            .FirstOrDefault();
        if (expert != null)
        {
            Add(
                settings.ExpertPoints + (expert.Mvp ? settings.ExpertMvpPoints : 0),
                "expert",
                $"expert {Line(expert)} at hero level {HeroLevel(expert.MasteryTier)}"
                    + (expert.Mvp ? ", MVP" : string.Empty),
                aboutPlayer: true
            );
        }

        if (detail.Experience is { } experience)
        {
            if (settings.LeadChanges > 0 && experience.LeadChanges >= settings.LeadChanges)
            {
                Add(
                    settings.LeadChangesPoints,
                    "lead-changes",
                    $"{experience.LeadChanges} lead changes",
                    aboutPlayer: false
                );
            }

            if (experience.WinnerMaxDeficit >= settings.BigComebackDeficit)
            {
                Add(
                    settings.BigComebackPoints,
                    "comeback",
                    $"winner {Percent(experience.WinnerMaxDeficit)} behind on experience",
                    aboutPlayer: false
                );
            }
            else if (experience.WinnerMaxDeficit >= settings.ComebackDeficit)
            {
                Add(
                    settings.ComebackPoints,
                    "comeback",
                    $"winner {Percent(experience.WinnerMaxDeficit)} behind on experience",
                    aboutPlayer: false
                );
            }

            if (experience.FinalGap < settings.CloseFinishGap)
            {
                Add(
                    settings.CloseFinishPoints,
                    "close-finish",
                    $"{Percent(experience.FinalGap)} apart at the end",
                    aboutPlayer: false
                );
            }
            else if (experience.FinalGap >= settings.OneSidedGap && experience.LeadChanges == 0)
            {
                Add(
                    settings.OneSidedPoints,
                    "one-sided",
                    $"one-sided, {Percent(experience.FinalGap)} apart and no lead change",
                    aboutPlayer: false
                );
            }
        }

        if (detail.LengthSeconds is int seconds && seconds > 0)
        {
            TimeSpan length = TimeSpan.FromSeconds(seconds);
            if (length >= settings.LongGame)
            {
                Add(
                    settings.LongGamePoints,
                    "long-game",
                    $"long game {(int)length.TotalMinutes} min",
                    aboutPlayer: false
                );
            }
            else if (length < settings.ShortGame)
            {
                Add(
                    settings.ShortGamePoints,
                    "short-game",
                    $"short game {(int)length.TotalMinutes} min",
                    aboutPlayer: false
                );
            }
        }

        // The league counts for either kind of video, and once in the total.
        if (
            settings.HighRankPoints != 0
            && ReplayMediaRanks.Index(rank) is int league
            && ReplayMediaRanks.Index(settings.HighRank) is int floor
            && league >= floor
        )
        {
            shared = settings.HighRankPoints;
            signals.Add("high-rank");
            reasons.Add(rank.Trim());
        }

        return new ReplayInterestScore(
            gameplay + match + shared,
            reasons,
            signals,
            gameplay + shared,
            match + shared
        );
    }

    private static ReplayScoreLine Best(IEnumerable<ReplayScoreLine> lines) =>
        lines.OrderByDescending(line => line.Kills).ThenBy(line => line.Deaths).FirstOrDefault();

    private static string Line(ReplayScoreLine line) =>
        $"{line.Hero} {line.Kills}/{line.Deaths}/{line.Assists}";

    private static string HeroLevel(int tier) =>
        tier switch
        {
            >= 5 => "100+",
            4 => "75+",
            3 => "50+",
            2 => "25+",
            _ => "15+",
        };

    private static string Percent(double share) =>
        ((int)Math.Round(share * 100)).ToString(CultureInfo.InvariantCulture) + "%";
}
