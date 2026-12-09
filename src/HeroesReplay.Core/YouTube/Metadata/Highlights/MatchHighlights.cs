using System.Collections.Generic;
using System.Linq;
using HeroesReplay.Core.Analysis.Insights.Focused;

namespace HeroesReplay.Core.YouTube.Metadata.Highlights;

/// <summary>
/// Highlights about the match's shape (#412): a core race and a comeback. None names the
/// winner, and none calls out a team.
/// </summary>
public sealed class MatchHighlights : IHighlightSource
{
    public IEnumerable<Highlight> Find(HighlightContext context)
    {
        if (context.Insights.Finish.CoreRace)
        {
            yield return new Highlight(
                HighlightKind.CoreRace,
                null,
                new[] { "Core race finish" },
                "Core race"
            );
        }

        if (context.Insights.Comeback.Comeback)
        {
            yield return new Highlight(
                HighlightKind.Comeback,
                null,
                ComebackTitle.Variants(context.Insights.Comeback, context.ReplayId),
                "Comeback"
            );
        }

        if (context.Insights.Pirates?.Pirates == true)
        {
            yield return new Highlight(
                HighlightKind.JuicePirates,
                null,
                new[] { PirateTitle(context.Insights.Pirates), "Juice Pirates" },
                "Juice Pirates"
            );
        }

        // What the camera timeline and the score screen count (#606): each is a number read from
        // the replay, and none says who won.
        int minutes = context.Insights.Focus.MatchSeconds / 60;
        if (context.Settings.LongGameMinutes > 0 && minutes >= context.Settings.LongGameMinutes)
        {
            yield return new Highlight(
                HighlightKind.LongGame,
                null,
                new[] { LongGameTitle(minutes) },
                "Long game"
            );
        }

        int kills = context.Insights.Players.Lines.Sum(line => line.Kills);
        if (context.Settings.KillFestMinKills > 0 && kills >= context.Settings.KillFestMinKills)
        {
            yield return new Highlight(
                HighlightKind.KillFest,
                null,
                new[] { KillFestTitle(kills) },
                "Kill fest"
            );
        }

        FocusDuel duel = context.Insights.Focus.Duels.FirstOrDefault();
        if (
            duel != null
            && context.Settings.DuelMinSeconds > 0
            && duel.Seconds >= context.Settings.DuelMinSeconds
        )
        {
            yield return new Highlight(
                HighlightKind.SoloLaneDuel,
                null,
                new[]
                {
                    $"{duel.Hero} vs {duel.OtherHero} solo lane duel",
                    $"{duel.Hero} vs {duel.OtherHero} duel",
                },
                "Solo lane duel"
            );
        }
    }

    /// <summary><c>27-minute match</c>.</summary>
    public static string LongGameTitle(int minutes) => $"{minutes}-minute match";

    /// <summary><c>52-kill match</c>.</summary>
    public static string KillFestTitle(int kills) => $"{kills}-kill match";

    /// <summary><c>Juice Pirates: Lt. Morales flies the crew in</c>, or the Medivh version.</summary>
    public static string PirateTitle(Analysis.Insights.Pirates.PirateInsights pirates) =>
        pirates.Carrier switch
        {
            "Lt. Morales" => "Juice Pirates: Lt. Morales flies the crew in",
            "Medivh" => "Juice Pirates: Medivh portals the crew in",
            _ => "Juice Pirates",
        };
}
