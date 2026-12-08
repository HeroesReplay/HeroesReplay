using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HeroesReplay.Core.Analysis.Insights.Focused;

namespace HeroesReplay.Core.YouTube.Metadata;

/// <summary>
/// The title of a match spectate video (#601), where the calculators' camera moves between all ten
/// heroes: <c>Match spectate - Leoric, Thrall &amp; Johanna - [hook] - [Ft. X] - Map - Mode - Rank -
/// [draft note] - ReplayId</c>. The heroes are the ones the camera followed most
/// (<see cref="ScreenTime"/>), so the title names who the video shows and never leads with one
/// hero's score. Over the limit the draft note goes first, then the new-hero part, then the mode
/// while a rank stays; then the hook's shorter wordings, the third hero, the hook, the rank, and
/// last the heroes.
/// </summary>
public static class MatchSpectateTitle
{
    public const string Mode = "Match spectate";

    /// <summary>The label of the description's screen time line.</summary>
    public const string ScreenTimeLabel = "Most screen time:";

    /// <summary>
    /// The heroes a title names, most followed first: the top two at
    /// <see cref="MatchSpectateTitleSettings.PairMinShare"/> of the camera or more, then others at
    /// <see cref="MatchSpectateTitleSettings.MinShare"/>, at most
    /// <see cref="MatchSpectateTitleSettings.MaxHeroes"/>. A hero both teams play is named once.
    /// </summary>
    public static IReadOnlyList<FocusShare> ScreenTime(
        FocusInsights focus,
        MatchSpectateTitleSettings settings
    )
    {
        settings ??= new MatchSpectateTitleSettings();
        var named = new List<FocusShare>();
        IEnumerable<FocusShare> shares = (focus?.Players ?? Array.Empty<FocusShare>())
            .Where(share => share != null && !string.IsNullOrWhiteSpace(share.Hero))
            .OrderByDescending(share => share.Share)
            .ThenBy(share => share.PlayerIndex);
        foreach (FocusShare share in shares)
        {
            if (named.Count >= Math.Max(0, settings.MaxHeroes))
            {
                break;
            }

            if (named.Any(known => HeroDraft.SameName(known.Hero, share.Hero)))
            {
                continue;
            }

            double floor = named.Count < 2 ? settings.PairMinShare : settings.MinShare;
            if (share.Share < floor)
            {
                break;
            }

            named.Add(share);
        }

        return named;
    }

    /// <summary><c>Leoric</c>, <c>Leoric &amp; Thrall</c>, <c>Leoric, Thrall &amp; Johanna</c>; null for none.</summary>
    public static string Names(IReadOnlyList<string> heroes)
    {
        List<string> names = (heroes ?? Array.Empty<string>())
            .Where(hero => !string.IsNullOrWhiteSpace(hero))
            .Select(hero => hero.Trim())
            .ToList();
        return names.Count switch
        {
            0 => null,
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " & " + names[^1],
        };
    }

    /// <summary>
    /// <c>Most screen time: Leoric 21%, Thrall 19%, Johanna 14%.</c> for the description; each
    /// share is rounded down, so the line never claims more than the camera gave. Null for none.
    /// </summary>
    public static string ScreenTimeLine(IReadOnlyList<FocusShare> named)
    {
        if (named == null || named.Count == 0)
        {
            return null;
        }

        return ScreenTimeLabel
            + " "
            + string.Join(
                ", ",
                named.Select(share =>
                    share.Hero.Trim()
                    + " "
                    + ((int)Math.Floor(share.Share * 100)).ToString(CultureInfo.InvariantCulture)
                    + "%"
                )
            )
            + ".";
    }

    /// <summary>
    /// The title, and in <paramref name="usedHook"/> the hook wording it kept (null when it kept
    /// none). <paramref name="hooks"/> are one hook's wordings, longest first.
    /// </summary>
    public static string Compose(
        int maxLength,
        IReadOnlyList<string> heroes,
        IReadOnlyList<string> hooks,
        string feature,
        string map,
        string mode,
        string rank,
        string draft,
        string replayId,
        out string usedHook
    )
    {
        usedHook = null;
        string all = Names(heroes);
        string pair = heroes != null && heroes.Count > 2 ? Names(heroes.Take(2).ToList()) : null;
        if (Blank(all) && Blank(map) && Blank(mode) && Blank(rank) && Blank(replayId))
        {
            return string.Empty;
        }

        string[] heroForms = new[] { all, pair }.Where(form => !Blank(form)).ToArray();
        if (heroForms.Length == 0)
        {
            heroForms = new string[] { null };
        }

        string[] wordings = (hooks ?? Array.Empty<string>())
            .Where(hook => !Blank(hook))
            .Select(hook => hook.Trim())
            .Distinct()
            .ToArray();

        foreach (string heroForm in heroForms)
        {
            foreach (string hook in wordings)
            {
                foreach (
                    string title in Ladder(
                        heroForm,
                        hook,
                        feature,
                        map,
                        mode,
                        rank,
                        draft,
                        replayId
                    )
                )
                {
                    if (title.Length <= maxLength)
                    {
                        usedHook = hook;
                        return title;
                    }
                }
            }
        }

        foreach (string heroForm in heroForms)
        {
            foreach (
                string title in Ladder(heroForm, null, feature, map, mode, rank, draft, replayId)
            )
            {
                if (title.Length <= maxLength)
                {
                    return title;
                }
            }
        }

        // The heroes outlive the rank and the mode: who the video shows says more than either.
        foreach (string heroForm in heroForms)
        {
            foreach (
                string title in new[]
                {
                    Join(Mode, heroForm, map, mode, replayId),
                    Join(Mode, heroForm, map, replayId),
                }
            )
            {
                if (title.Length <= maxLength)
                {
                    return title;
                }
            }
        }

        foreach (
            string title in new[]
            {
                Join(Mode, map, mode, rank, replayId),
                Join(Mode, map, mode, replayId),
                Join(Mode, map, replayId),
                Join(Mode, replayId),
            }
        )
        {
            if (title.Length <= maxLength)
            {
                return title;
            }
        }

        return Mode.Substring(0, Math.Min(Mode.Length, Math.Max(0, maxLength)));
    }

    /// <summary>One hero form and hook: the draft note goes, then the new hero, then the mode while a rank stays.</summary>
    private static IEnumerable<string> Ladder(
        string heroes,
        string hook,
        string feature,
        string map,
        string mode,
        string rank,
        string draft,
        string replayId
    )
    {
        yield return Join(Mode, heroes, hook, feature, map, mode, rank, draft, replayId);
        yield return Join(Mode, heroes, hook, feature, map, mode, rank, replayId);
        yield return Join(Mode, heroes, hook, map, mode, rank, replayId);
        if (!Blank(rank))
        {
            yield return Join(Mode, heroes, hook, map, rank, replayId);
        }
    }

    private static bool Blank(string text) => string.IsNullOrWhiteSpace(text);

    private static string Join(params string[] parts) =>
        string.Join(" - ", parts.Where(part => !Blank(part)).Select(part => part.Trim()));
}
