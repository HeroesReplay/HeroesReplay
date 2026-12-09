using System;
using System.Collections.Generic;
using System.Linq;
using HeroesReplay.Core.Analysis.Insights.Comeback;
using HeroesReplay.Core.YouTube.Metadata.Highlights;
using Xunit;

namespace HeroesReplay.Tests.Unit.YouTube.Metadata.Highlights;

/// <summary>
/// A comeback's hook: many wordings and questions, picked by the replay id, the counted deficit
/// only when the replay proves it, and never a team, a hero or the result.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public class ComebackTitleTests
{
    private static readonly string[] NeverSaid =
    {
        "won",
        "wins",
        "win",
        "victory",
        "defeat",
        "lost",
        "loses",
        "blue",
        "red",
        " - ",
    };

    [Fact]
    public void EveryWording_IsDistinct_AndNamesNoTeamNoHeroAndNoResult()
    {
        string[] all = ComebackTitle.All().ToArray();

        Assert.True(all.Length >= 25, all.Length.ToString());
        Assert.Equal(all.Length, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(all, wording => wording.EndsWith('?'));
        foreach (string wording in all)
        {
            Assert.True(wording.Length <= 40, wording);
            foreach (string word in NeverSaid)
            {
                Assert.DoesNotMatch(
                    @"(^|\W)"
                        + System.Text.RegularExpressions.Regex.Escape(word.Trim())
                        + @"(\W|$)",
                    wording.ToLowerInvariant()
                );
            }
        }
    }

    [Fact]
    public void TheReplayId_PicksTheWording_TheSameEveryTime_AndTheChannelSeesMany()
    {
        var comeback = new ComebackInsights { Comeback = true, BuildingDeficit = 4 };
        var seen = new HashSet<string>();
        for (int id = 65550000; id < 65550100; id++)
        {
            IReadOnlyList<string> variants = ComebackTitle.Variants(comeback, id.ToString());

            Assert.Equal(variants, ComebackTitle.Variants(comeback, id.ToString()));
            Assert.Equal(ComebackTitle.Short, variants[^1]);
            seen.Add(variants[0]);
        }

        Assert.True(seen.Count >= 15, string.Join(" | ", seen));
    }

    [Fact]
    public void TheCountedDeficit_IsSaidOnlyWhenTheReplayProvesIt()
    {
        IReadOnlyList<string> buildings = ComebackTitle.Wordings(
            new ComebackInsights
            {
                Comeback = true,
                BuildingDeficit = 4,
                MaxLevelDeficit = 1,
            }
        );
        IReadOnlyList<string> levels = ComebackTitle.Wordings(
            new ComebackInsights
            {
                Comeback = true,
                BuildingDeficit = 2,
                MaxLevelDeficit = 3,
            }
        );

        Assert.Contains("Comeback from 4 buildings down", buildings);
        Assert.DoesNotContain(buildings, wording => wording.Contains("level"));
        Assert.Contains("Comeback from 3 levels down", levels);
        Assert.DoesNotContain(levels, wording => wording.Contains("building"));
        Assert.Equal(
            "comeback from 4 buildings down",
            ComebackTitle.Line(new ComebackInsights { Comeback = true, BuildingDeficit = 4 })
        );
        Assert.Equal(
            "comeback from 3 levels down",
            ComebackTitle.Line(new ComebackInsights { Comeback = true, MaxLevelDeficit = 3 })
        );
        Assert.Equal("comeback", ComebackTitle.Line(new ComebackInsights { Comeback = true }));
    }
}
