using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HeroesReplay.Core.Analysis.Insights;
using HeroesReplay.Core.Analysis.Insights.Comeback;

namespace HeroesReplay.Core.YouTube.Metadata.Highlights;

/// <summary>
/// The wordings of a comeback hook: synonyms, questions about the turning point, and the counted
/// deficit (<c>Comeback from 4 buildings down</c>). The replay id picks one, so a replay always
/// gets the same title while the channel does not repeat one wording. None names a team or a hero:
/// the hero who drove a comeback is on the team that won, so naming them would give the result
/// away.
/// </summary>
public static class ComebackTitle
{
    /// <summary>The shortest wording, kept when a long title has no room for the picked one.</summary>
    public const string Short = "Comeback";

    /// <summary>Wordings that need only the comeback itself.</summary>
    public static readonly IReadOnlyList<string> Plain = new[]
    {
        "Insane comeback",
        "Crazy comeback",
        "Wild comeback",
        "Huge comeback",
        "Never surrender",
        "Never give up",
        "Back from the brink",
        "Down but not out",
        "Against all odds",
        "It's never over",
        "Don't count them out",
        "Team redeemed",
        "Redemption arc",
        "Complete turnaround",
        "They thought they'd never make it",
        "Where was the turning point?",
        "Where was the pivot?",
        "Which moment turned it?",
        "Which fight turned the game?",
        "Can you spot the turning point?",
        "How did this turn around?",
        "Is it ever really over?",
    };

    /// <summary>All the wordings this comeback proves: the plain ones and its counted deficits.</summary>
    public static IReadOnlyList<string> Wordings(ComebackInsights comeback)
    {
        var wordings = new List<string>(Plain);
        if (comeback == null)
        {
            return wordings;
        }

        if (Buildings(comeback))
        {
            string buildings = Count(comeback.BuildingDeficit, "building");
            wordings.Add($"Comeback from {buildings} down");
            wordings.Add($"{buildings} down, never surrender");
        }

        if (Levels(comeback))
        {
            string levels = Count(comeback.MaxLevelDeficit, "level");
            wordings.Add($"Comeback from {levels} down");
            wordings.Add($"{levels} behind, then the turnaround");
        }

        return wordings;
    }

    /// <summary>
    /// The hook's variants, longest first as a title shortens them: the wording the replay id
    /// picks, then each shorter wording after it in the pool's order (so a long title still gets
    /// a varied hook), then <see cref="Short"/>.
    /// </summary>
    public static IReadOnlyList<string> Variants(ComebackInsights comeback, string replayId)
    {
        IReadOnlyList<string> wordings = Wordings(comeback);
        int start = (int)(
            ClipTitle.Hash("comeback:" + (replayId ?? string.Empty)) % (ulong)wordings.Count
        );
        var variants = new List<string> { wordings[start] };
        foreach (string wording in wordings.Skip(start + 1).Concat(wordings.Take(start)))
        {
            if (wording.Length < variants[^1].Length)
            {
                variants.Add(wording);
            }
        }

        if (variants[^1] != Short)
        {
            variants.Add(Short);
        }

        return variants;
    }

    /// <summary>
    /// The description's words for it: the counted deficit when there is one, else
    /// <c>comeback</c>.
    /// </summary>
    public static string Line(ComebackInsights comeback) =>
        Buildings(comeback) ? $"comeback from {Count(comeback.BuildingDeficit, "building")} down"
        : Levels(comeback) ? $"comeback from {Count(comeback.MaxLevelDeficit, "level")} down"
        : "comeback";

    /// <summary>
    /// The counted deficit is said only when it reaches the default bar of a comeback (3), so a
    /// title never leads with a small number.
    /// </summary>
    private static bool Buildings(ComebackInsights comeback) =>
        comeback != null && comeback.BuildingDeficit >= Defaults.MinBuildingDeficit;

    private static bool Levels(ComebackInsights comeback) =>
        comeback != null && comeback.MaxLevelDeficit >= Defaults.MinLevelDeficit;

    private static readonly ComebackInsightSettings Defaults = new();

    private static string Count(int count, string noun) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? "" : "s");

    /// <summary>Every wording, for the tests: the plain ones and each counted form.</summary>
    internal static IEnumerable<string> All() =>
        Wordings(
                new ComebackInsights
                {
                    Comeback = true,
                    BuildingDeficit = 4,
                    MaxLevelDeficit = 3,
                }
            )
            .Distinct();
}
