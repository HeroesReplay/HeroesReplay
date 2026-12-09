using System;
using System.Collections.Generic;
using System.Linq;
using Heroes.ReplayParser;
using HeroesReplay.Core.HeroesProfile;
using HeroesReplay.Core.HeroFocus.Picking;
using HeroesReplay.Core.Replays;
using HeroesReplay.Core.Requests;
using HeroesReplay.Core.YouTube;
using HeroesReplay.Core.YouTube.Metadata;
using HeroesReplay.Core.YouTube.Search;
using Xunit;

namespace HeroesReplay.Tests.Unit.YouTube.Metadata;

/// <summary>
/// A hero gameplay video's title, description and tags (#433, #601): the hero's gameplay first
/// (<c>Li-Ming gameplay</c>), then a hook that may name the build, never the hero again, and says
/// only what the player's score proves, the
/// <c>Hero focus:</c> line, never <c>Featured:</c>, and room for the <c>[TEST]</c> marker.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public class HeroGameplayTitleTests
{
    private static readonly string[] NeverSaid =
    {
        "full match",
        "full game",
        "won",
        "wins",
        "winning",
        "victory",
        "defeat",
        "loses",
        "lost",
        "insane",
        "best ever",
        "carries the team",
        "carries the game",
    };

    [Fact]
    public void NoLine_NamesTheHeroAgain_NorTheSeparatorOrTheResult()
    {
        HeroGameplayTitle.Facts facts = Everything();
        foreach (HeroGameplayTitle.Line line in HeroGameplayTitle.Lines)
        foreach (string build in new[] { "Teleport", null })
        {
            string text = line.Text(facts, build);
            if (text == null)
            {
                Assert.Equal(HeroGameplayTitle.BareTier, line.Tier);
                continue;
            }

            Assert.DoesNotContain("Li-Ming", text, StringComparison.Ordinal);
            Assert.DoesNotContain(" - ", text, StringComparison.Ordinal);
            Assert.False(text.All(char.IsDigit), text);
            foreach (string word in NeverSaid)
            {
                Assert.DoesNotMatch(@"\b" + word + @"\b", text.ToLowerInvariant());
            }
        }
    }

    [Fact]
    public void TheWordings_AreMany_AndNoTwoReadTheSame()
    {
        HeroGameplayTitle.Facts facts = Everything();
        string[] texts = HeroGameplayTitle
            .Lines.Select(line => line.Text(facts, null))
            .Where(text => text != null)
            .ToArray();

        Assert.True(texts.Length >= 100, texts.Length.ToString());
        Assert.Equal(texts.Length, texts.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (
            IGrouping<int, HeroGameplayTitle.Line> tier in HeroGameplayTitle
                .Lines.Where(line => line.Tier < HeroGameplayTitle.BareTier)
                .GroupBy(line => line.Tier)
        )
        {
            Assert.True(tier.Count() >= 5, "tier " + tier.Key);
        }
    }

    [Theory]
    [InlineData(12, 0, 9, false, HeroGameplayTitle.DeathlessCarryTier)]
    [InlineData(8, 0, 2, false, HeroGameplayTitle.DeathlessCarryTier)]
    [InlineData(14, 1, 6, false, HeroGameplayTitle.DominantTier)]
    [InlineData(6, 0, 6, true, HeroGameplayTitle.MvpTier)]
    [InlineData(6, 0, 6, false, HeroGameplayTitle.DeathlessTier)]
    [InlineData(11, 4, 3, false, HeroGameplayTitle.KillsTier)]
    [InlineData(2, 3, 18, false, HeroGameplayTitle.AssistsTier)]
    [InlineData(5, 2, 9, false, HeroGameplayTitle.StrongTier)]
    [InlineData(3, 7, 4, false, HeroGameplayTitle.PlainTier)]
    public void TheStrongestFactTheScoreProves_PicksTheTier(
        int kills,
        int deaths,
        int assists,
        bool mvp,
        int tier
    )
    {
        HeroGameplayTitle.Facts facts = Facts(kills, deaths, assists, mvp: mvp);

        (IReadOnlyList<HeroGameplayTitle.Line> pool, _) = HeroGameplayTitle.Order(
            facts,
            "65550003"
        );

        Assert.All(pool, line => Assert.Equal(tier, line.Tier));
        Assert.NotEmpty(pool);
    }

    [Fact]
    public void OtherFacts_PickTheirTiers_AndAFactTheScoreLacksIsNeverSaid()
    {
        Assert.Equal(HeroGameplayTitle.PentakillTier, Top(Facts(9, 3, 4, pentakills: 1)));
        Assert.Equal(HeroGameplayTitle.TripleKillTier, Top(Facts(9, 3, 4, tripleKills: 2)));
        Assert.Equal(HeroGameplayTitle.FeatTier, Top(Facts(1, 3, 9, feat: "9 clutch heals")));
        Assert.Equal(
            HeroGameplayTitle.FeatTier,
            Top(Facts(3, 5, 4, objective: "52% of Immortal damage"))
        );
        Assert.Equal(HeroGameplayTitle.DamageTier, Top(Facts(4, 6, 3, damageShare: 0.38)));
        Assert.Equal(HeroGameplayTitle.BareTier, Top(new HeroGameplayTitle.Facts { Hero = "X" }));

        // 6/0/6 is deathless, but not a carry, not dominant and not an MVP.
        (
            IReadOnlyList<HeroGameplayTitle.Line> pool,
            IReadOnlyList<HeroGameplayTitle.Line> weaker
        ) = HeroGameplayTitle.Order(Facts(6, 0, 6), "65550003");
        foreach (HeroGameplayTitle.Line line in pool.Concat(weaker))
        {
            string text = line.Text(Facts(6, 0, 6), null);
            Assert.DoesNotContain("MVP", text, StringComparison.Ordinal);
            Assert.DoesNotContain("dominat", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Unkillable", text, StringComparison.Ordinal);
            Assert.DoesNotContain("pentakill", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void TheReplayId_PicksTheWording_TheSameEveryTime_AndTheChannelDoesNotRepeatOne()
    {
        HeroGameplayTitle.Facts facts = Facts(12, 0, 9, label: "Teleport Li-Ming");
        var seen = new HashSet<string>();
        for (int id = 65550000; id < 65550040; id++)
        {
            string title = Title(facts, id.ToString());

            Assert.Equal(title, Title(facts, id.ToString()));
            Assert.StartsWith("Li-Ming gameplay - ", title);
            Assert.Equal(
                title.IndexOf("Li-Ming", StringComparison.Ordinal),
                title.LastIndexOf("Li-Ming", StringComparison.Ordinal)
            );
            Assert.True(YouTubeReplayMatch.TryReadTitleId(title, out int read), title);
            Assert.Equal(id, read);
            seen.Add(title.Split(" - ")[1]);
        }

        Assert.True(seen.Count >= 8, string.Join(" | ", seen));
    }

    [Theory]
    [InlineData(
        200,
        "Li-Ming gameplay - Teleport build: 12/0/9 - Moophisto skin - Alterac Pass - Storm League - Diamond - Double healer - 65550003"
    )]
    [InlineData(
        110,
        "Li-Ming gameplay - Teleport build: 12/0/9 - Moophisto skin - Alterac Pass - Storm League - Diamond - 65550003"
    )]
    [InlineData(
        95,
        "Li-Ming gameplay - Teleport build: 12/0/9 - Moophisto skin - Alterac Pass - Diamond - 65550003"
    )]
    [InlineData(
        80,
        "Li-Ming gameplay - 12/0/9 - Moophisto skin - Alterac Pass - Diamond - 65550003"
    )]
    [InlineData(65, "Li-Ming gameplay - 12/0/9 - Alterac Pass - Diamond - 65550003")]
    [InlineData(60, "Li-Ming gameplay - Alterac Pass - Storm League - 65550003")]
    [InlineData(55, "Li-Ming gameplay - Alterac Pass - 65550003")]
    [InlineData(40, "Li-Ming gameplay - 65550003")]
    [InlineData(20, null)]
    public void OverTheLimit_TheDraftGoesFirst_ThenTheMode_TheBuild_TheSkin_AndTheScore(
        int limit,
        string expected
    )
    {
        Assert.Equal(
            expected,
            HeroGameplayTitle.Compose(
                limit,
                Facts(12, 0, 9, label: "Teleport Li-Ming", hooks: false),
                "Moophisto skin",
                "Alterac Pass",
                "Storm League",
                "Diamond",
                "Double healer",
                "65550003"
            )
        );
    }

    [Fact]
    public void TheLongestTitle_WithTheTestMarker_FitsYouTube_ForEveryWording()
    {
        for (int id = 65550000; id < 65550040; id++)
        {
            LoadedReplay loaded = Focused(
                "The Lost Vikings",
                "Ranged Assassin",
                "Play Me a Long Hymn of Vikings Build",
                map: "Tomb of the Spider Queen",
                rank: "Grandmaster"
            );
            loaded.ReplayId = id;
            loaded.HeroesProfileReplay.Id = id;
            YouTubeEntry entry = YouTubeEntryBuilder.Create(
                loaded,
                new YouTubeSettings { TitlePrefix = "[TEST]", PrivacyStatus = "private" }
            );

            Assert.StartsWith("[TEST] The Lost Vikings gameplay - ", entry.Title);
            Assert.Contains("The Lost Vikings", entry.Title, StringComparison.Ordinal);
            Assert.Contains("Tomb of the Spider Queen", entry.Title, StringComparison.Ordinal);
            Assert.True(
                entry.Title.Length <= FullMatchMetadataBuilder.TitleMaxCharacters,
                entry.Title
            );
            Assert.True(YouTubeReplayMatch.TryReadTitleId(entry.Title, out int read), entry.Title);
            Assert.Equal(id, read);
        }
    }

    [Fact]
    public void TheDescription_SaysTheMode_NamesTheFocus_AndNeverAViewerReview()
    {
        YouTubeEntry entry = YouTubeEntryBuilder.Create(
            Focused("Li-Ming", "Ranged Assassin", "Teleport Build"),
            new YouTubeSettings { PrivacyStatus = "public" }
        );

        Assert.Equal(Title(Facts(12, 0, 9, label: "Teleport Li-Ming"), "65550003"), entry.Title);
        Assert.Equal(
            "Li-Ming gameplay: the camera follows Li-Ming for the whole match, and shows the rest of the game only while Li-Ming is dead.",
            entry.DescriptionLines[0]
        );
        Assert.Equal("Twitch: https://twitch.tv/saltysadism", entry.DescriptionLines[1]);
        Assert.Contains(
            "Hero focus: Li-Ming (Teleport Build), Ranged Assassin",
            entry.DescriptionLines
        );
        Assert.DoesNotContain(entry.DescriptionLines, line =>
            line.StartsWith("Featured:", StringComparison.Ordinal)
            || line.StartsWith("Most screen time:", StringComparison.Ordinal)
        );
        Assert.Equal(
            new[] { "Li-Ming", "Li-Ming gameplay", "Teleport Li-Ming", "Ranged Assassin" },
            entry.Tags.Skip(3).Take(4)
        );
        Assert.Contains("Hero gameplay", entry.Tags);
        Assert.DoesNotContain("Match spectate", entry.Tags);
        Assert.Equal(FullMatchMetadataBuilder.TemplateVersion, entry.TemplateVersion);
    }

    [Fact]
    public void TheRoster_NamesTheFocusedHero_WithoutItsPlayer()
    {
        LoadedReplay focused = Focused("Li-Ming", "Ranged Assassin", "Teleport Build");
        YouTubeEntry focus = YouTubeEntryBuilder.Create(
            focused,
            new YouTubeSettings { PrivacyStatus = "public" }
        );
        focused.FocusPick = null;
        YouTubeEntry ordinary = YouTubeEntryBuilder.Create(
            focused,
            new YouTubeSettings { PrivacyStatus = "public" }
        );

        Assert.Equal(
            "Blue: Li-Ming, Hero1 (Other1), Hero2 (Other2), Hero3 (Other3), Hero4 (Other4)",
            focus.DescriptionLines.Single(line =>
                line.StartsWith("Blue: ", StringComparison.Ordinal)
            )
        );
        Assert.DoesNotContain(focus.DescriptionLines, line =>
            line.Contains("Star", StringComparison.Ordinal)
        );
        Assert.Contains(ordinary.DescriptionLines, line =>
            line.StartsWith("Blue: Li-Ming (Star), ", StringComparison.Ordinal)
        );
        Assert.StartsWith("Match spectate - ", ordinary.Title);
    }

    [Fact]
    public void APlainBuild_LeavesTheHeroAlone_AndTheLineStillNamesIt()
    {
        YouTubeEntry entry = YouTubeEntryBuilder.Create(
            Focused("Rexxar", "Bruiser", "Basic Attacks Build"),
            new YouTubeSettings { PrivacyStatus = "public" }
        );

        Assert.Equal(Title(Facts(12, 0, 9, hero: "Rexxar"), "65550003"), entry.Title);
        Assert.DoesNotContain("Basic Attacks", entry.Title, StringComparison.Ordinal);
        Assert.Contains(
            "Hero focus: Rexxar (Basic Attacks Build), Bruiser",
            entry.DescriptionLines
        );
        Assert.DoesNotContain("Basic Attacks Rexxar", entry.Tags);
    }

    [Fact]
    public void AViewerRequestThatNamesAPlayer_IsHeroGameplayToo_WithItsFeaturedLine()
    {
        LoadedReplay request = Focused("Li-Ming", "Ranged Assassin", "Teleport Build");
        request.RewardQueueItem = new RewardQueueItem
        {
            Request = new RewardRequest { Login = "viewer", BattleTag = "Star#1234" },
        };

        YouTubeEntry entry = YouTubeEntryBuilder.Create(
            request,
            new YouTubeSettings { PrivacyStatus = "public" }
        );

        Assert.Equal(
            "Li-Ming gameplay - Alterac Pass - Storm League - Diamond - 65550003",
            entry.Title
        );
        Assert.StartsWith(
            "Li-Ming gameplay: the camera follows Li-Ming ",
            entry.DescriptionLines[0]
        );
        Assert.Contains("Featured: Li-Ming", entry.DescriptionLines);
        Assert.DoesNotContain(entry.DescriptionLines, line =>
            line.StartsWith("Hero focus:", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Expertise_JoinsTheStrongestFactsWordings_AndIsNeverSaidWithoutItsFact()
    {
        HeroGameplayTitle.Facts expert = Facts(
            12,
            0,
            9,
            masteryTier: 5,
            careerGames: 600,
            oneTrick: true
        );
        (IReadOnlyList<HeroGameplayTitle.Line> pool, _) = HeroGameplayTitle.Order(
            expert,
            "65550003"
        );
        string[] texts = pool.Select(line => line.Text(expert, null)).ToArray();

        Assert.Contains("Level 100+: 12/0/9", texts);
        Assert.Contains("600-game main: 12/0/9", texts);
        Assert.Contains("One-trick: 12/0/9", texts);
        Assert.Contains("Unkillable: 12/0/9", texts);
        Assert.All(pool, line =>
            Assert.True(
                line.Tier is HeroGameplayTitle.ExpertTier or HeroGameplayTitle.DeathlessCarryTier
            )
        );

        // Hero level 25 (tier 2) is not said, and neither are games or a one-trick nobody read.
        HeroGameplayTitle.Facts casual = Facts(12, 0, 9, masteryTier: 2);
        (
            IReadOnlyList<HeroGameplayTitle.Line> plain,
            IReadOnlyList<HeroGameplayTitle.Line> weaker
        ) = HeroGameplayTitle.Order(casual, "65550003");
        Assert.DoesNotContain(plain.Concat(weaker), line =>
            line.Tier == HeroGameplayTitle.ExpertTier
        );
        Assert.Equal("75+", Facts(1, 1, 1, masteryTier: 4).HeroLevel);
        Assert.Equal("50+", Facts(1, 1, 1, masteryTier: 3).HeroLevel);
        Assert.Null(Facts(1, 1, 1, masteryTier: 2).HeroLevel);
    }

    private static int Top(HeroGameplayTitle.Facts facts) =>
        HeroGameplayTitle.Order(facts, "65550003").Pool[0].Tier;

    private static string Title(HeroGameplayTitle.Facts facts, string replayId) =>
        HeroGameplayTitle.Compose(
            100,
            facts,
            null,
            "Alterac Pass",
            "Storm League",
            "Diamond",
            null,
            replayId
        );

    private static HeroGameplayTitle.Facts Facts(
        int kills,
        int deaths,
        int assists,
        string hero = "Li-Ming",
        string label = null,
        bool mvp = false,
        bool hooks = true,
        int pentakills = 0,
        int tripleKills = 0,
        string feat = null,
        string objective = null,
        double damageShare = 0,
        int masteryTier = 0,
        int careerGames = 0,
        bool oneTrick = false
    ) =>
        new()
        {
            Settings = new HeroGameplayTitleSettings { Hooks = hooks },
            Hero = hero,
            Label = label,
            HasScore = true,
            Kills = kills,
            Deaths = deaths,
            Assists = assists,
            Mvp = mvp,
            Pentakills = pentakills,
            TripleKills = tripleKills,
            Feat = feat,
            Objective = objective,
            DamageShare = damageShare,
            MasteryTier = masteryTier,
            CareerGames = careerGames,
            OneTrick = oneTrick,
        };

    /// <summary>Facts every line's condition holds for, so each line's text can be read.</summary>
    private static HeroGameplayTitle.Facts Everything() =>
        Facts(
            12,
            0,
            17,
            mvp: true,
            pentakills: 1,
            tripleKills: 2,
            feat: "9 clutch heals",
            objective: "52% of Immortal damage",
            damageShare: 0.4,
            masteryTier: 5,
            careerGames: 600,
            oneTrick: true
        );

    private static LoadedReplay Focused(
        string hero,
        string role,
        string build,
        string map = "Alterac Pass",
        string rank = "Diamond"
    )
    {
        Player[] players = Enumerable
            .Range(0, 10)
            .Select(index => new Player
            {
                Name = index == 0 ? "Star" : "Other" + index,
                Character = index == 0 ? hero : "Hero" + index,
                BattleTag = index == 0 ? 1234 : 2000 + index,
                Team = index < 5 ? 0 : 1,
                PlayerType = PlayerType.Human,
                ScoreResult = new ScoreResult
                {
                    SoloKills = index == 0 ? 12 : 1,
                    Deaths = index == 0 ? 0 : 3,
                    Assists = index == 0 ? 9 : 2,
                },
            })
            .ToArray();
        return new LoadedReplay
        {
            ReplayId = 65550003,
            Replay = new Replay { Players = players },
            HeroesProfileReplay = new HeroesProfileReplay
            {
                Id = 65550003,
                Map = map,
                GameType = "Storm League",
                Rank = rank,
            },
            FocusPick = new FocusPick(
                65550003,
                "65550003",
                0,
                "Star#1234",
                hero,
                "Attr",
                role,
                build
            ),
        };
    }
}
