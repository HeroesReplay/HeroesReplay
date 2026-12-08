using System.Collections.Generic;
using HeroesReplay.Core.HeroesProfile.Interest;
using Xunit;

namespace HeroesReplay.Tests.Unit.HeroesProfile.Interest;

/// <summary>A replay's interest from its score screen alone (#510).</summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public class ReplayInterestTests
{
    private static readonly ReplayInterestSettings Settings = new();

    [Fact]
    public void ADeathlessCarry_Scores_AndNamesTheHero()
    {
        ReplayInterestScore score = ReplayInterest.Score(
            Game(20, new ReplayScoreLine(0, "Valla", 12, 0, 9, 21, 21, 3, 0)),
            null,
            Settings
        );

        Assert.Equal(Settings.DeathlessCarryPoints, score.Total);
        Assert.Equal(new[] { "deathless carry Valla 12/0/9" }, score.Reasons);
    }

    [Fact]
    public void AKillLeaderWithADeath_IsNotADeathlessCarry()
    {
        ReplayInterestScore score = ReplayInterest.Score(
            Game(20, new ReplayScoreLine(0, "Imperius", 12, 1, 11, 23, 12, 3, 0)),
            null,
            Settings
        );

        Assert.Equal(new[] { "kill leader Imperius 12/1/11" }, score.Reasons);
        Assert.Equal(Settings.KillLeaderPoints, score.Total);
    }

    [Fact]
    public void LengthStreakFireAndMultikills_AllCount()
    {
        ReplayInterestScore score = ReplayInterest.Score(
            Game(27, new ReplayScoreLine(0, "Azmodan", 5, 2, 14, 19, 26, 9, 430)),
            null,
            Settings
        );

        Assert.Equal(
            new[]
            {
                "26 takedown streak Azmodan",
                "430 s on fire Azmodan",
                "multikill 9 Azmodan",
                "long game 27 min",
            },
            score.Reasons
        );
        Assert.Equal(
            Settings.LongStreakPoints
                + Settings.OnFirePoints
                + Settings.MultikillsPoints
                + Settings.LongGamePoints,
            score.Total
        );
    }

    [Fact]
    public void AStomp_RanksBelowAnOrdinaryGame()
    {
        ReplayInterestScore stomp = ReplayInterest.Score(Game(11), null, Settings);
        ReplayInterestScore ordinary = ReplayInterest.Score(Game(18), null, Settings);

        Assert.Equal(new[] { "short game 11 min" }, stomp.Reasons);
        Assert.True(stomp.Total < ordinary.Total);
        Assert.Equal(0, ordinary.Total);
    }

    [Theory]
    [InlineData("Diamond 3", true)]
    [InlineData("Master", true)]
    [InlineData("Grandmaster", true)]
    [InlineData("Platinum 1", false)]
    [InlineData(null, false)]
    public void DiamondAndAbove_Count(string rank, bool counts)
    {
        ReplayInterestScore score = ReplayInterest.Score(Game(18), rank, Settings);

        Assert.Equal(counts ? Settings.HighRankPoints : 0, score.Total);
    }

    [Fact]
    public void AnExpertWhoPlayedWell_IsAGameplayScore_AndTheLevelAloneIsNot()
    {
        // Hero level 100 and 21 takedowns for 1 death, with the MVP award.
        ReplayInterestScore expert = ReplayInterest.Score(
            Game(
                20,
                new ReplayScoreLine(0, "Lúcio", 1, 1, 20, 21, 10, 0, 0, MasteryTier: 5, Mvp: true)
            ),
            null,
            Settings
        );
        ReplayInterestScore fed = ReplayInterest.Score(
            Game(20, new ReplayScoreLine(0, "Lúcio", 1, 6, 9, 10, 4, 0, 0, MasteryTier: 5)),
            null,
            Settings
        );
        ReplayInterestScore casual = ReplayInterest.Score(
            Game(20, new ReplayScoreLine(0, "Lúcio", 1, 1, 20, 21, 10, 0, 0, MasteryTier: 3)),
            null,
            Settings
        );

        Assert.Equal(new[] { "expert" }, expert.Signals);
        Assert.Equal(new[] { "expert Lúcio 1/1/20 at hero level 100+, MVP" }, expert.Reasons);
        Assert.Equal(Settings.ExpertPoints + Settings.ExpertMvpPoints, expert.Gameplay);
        Assert.Equal(0, expert.Match);
        Assert.Equal(expert.Gameplay, expert.Total);
        Assert.Equal(0, fed.Total);
        Assert.Equal(0, casual.Total);
    }

    [Fact]
    public void AContestedGame_IsAMatchScore_AndAOneSidedOneLosesPoints()
    {
        ReplayInterestScore contested = ReplayInterest.Score(
            Game(20) with
            {
                Experience = new ReplayExperience(20, 4, 0.22, 0.03),
            },
            null,
            Settings
        );
        ReplayInterestScore behind = ReplayInterest.Score(
            Game(20) with
            {
                Experience = new ReplayExperience(20, 1, 0.12, 0.15),
            },
            null,
            Settings
        );
        ReplayInterestScore oneSided = ReplayInterest.Score(
            Game(20) with
            {
                Experience = new ReplayExperience(20, 0, 0, 0.31),
            },
            null,
            Settings
        );

        Assert.Equal(new[] { "lead-changes", "comeback", "close-finish" }, contested.Signals);
        Assert.Equal(
            Settings.LeadChangesPoints + Settings.BigComebackPoints + Settings.CloseFinishPoints,
            contested.Match
        );
        Assert.Equal(0, contested.Gameplay);
        Assert.Equal(new[] { "winner 12% behind on experience" }, behind.Reasons);
        Assert.Equal(Settings.ComebackPoints, behind.Match);
        Assert.Equal(new[] { "one-sided" }, oneSided.Signals);
        Assert.Equal(Settings.OneSidedPoints, oneSided.Match);
    }

    [Fact]
    public void TheLeague_CountsInBothScores_AndOnceInTheTotal()
    {
        ReplayInterestScore score = ReplayInterest.Score(
            Game(20, new ReplayScoreLine(0, "Valla", 12, 0, 9, 21, 21, 3, 0)),
            "Master",
            Settings
        );

        Assert.Equal(Settings.DeathlessCarryPoints + Settings.HighRankPoints, score.Gameplay);
        Assert.Equal(Settings.HighRankPoints, score.Match);
        Assert.Equal(Settings.DeathlessCarryPoints + Settings.HighRankPoints, score.Total);
    }

    [Theory]
    [InlineData(
        new double[] { 1, 2, 3, 4.4, 5, 6, 7 },
        new double[] { 1, 2, 3, 4, 5.5, 6.5, 7.7 },
        1,
        1,
        0.0952,
        0.0952
    )]
    [InlineData(
        new double[] { 1, 2, 3, 4.4, 5, 6, 7 },
        new double[] { 1, 2, 3, 4, 5.5, 6.5, 7.7 },
        0,
        1,
        0.0952,
        0.0952
    )]
    [InlineData(
        new double[] { 1, 2, 3, 5, 6, 7, 8 },
        new double[] { 1, 2, 3, 4, 5, 6, 7 },
        0,
        0,
        0,
        0.1333
    )]
    public void Experience_CountsLeadChangesAndTheWinnersDeficit_FromTheFourthMinute(
        double[] blue,
        double[] red,
        int winner,
        int changes,
        double deficit,
        double gap
    )
    {
        ReplayExperience experience = ReplayExperience.From(blue, red, winner);

        Assert.Equal(new ReplayExperience(7, changes, deficit, gap), experience);
        Assert.Null(ReplayExperience.From(new double[] { 1, 2, 3 }, new double[] { 1, 2, 3 }, 0));
    }

    [Fact]
    public void NoScoreScreen_IsNoInterest()
    {
        Assert.Equal(ReplayInterestScore.None, ReplayInterest.Score(null, "Master", Settings));
    }

    /// <summary>Ten plain lines, the first replaced by <paramref name="star"/>.</summary>
    private static ReplayDetail Game(int minutes, ReplayScoreLine star = null)
    {
        var players = new List<ReplayScoreLine>
        {
            star ?? new ReplayScoreLine(0, "Hero0", 4, 4, 8, 12, 6, 2, 0),
        };
        for (int index = 1; index < 10; index++)
        {
            players.Add(
                new ReplayScoreLine(index < 5 ? 0 : 1, "Hero" + index, 4, 4, 8, 12, 6, 2, 0)
            );
        }

        return new ReplayDetail(1, minutes * 60, players);
    }
}
