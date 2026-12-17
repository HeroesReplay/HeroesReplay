using System;
using System.Collections.Generic;
using System.Linq;
using HeroesReplay.Core.Analysis.Insights;
using HeroesReplay.Core.Analysis.Insights.Pirates;
using HeroesReplay.Core.Analysis.Insights.Snapshot;
using Xunit;

namespace HeroesReplay.Tests.Unit.Analysis.Insights.Pirates;

/// <summary>
/// Juice Pirates: Lt. Morales flies the team onto enemy buildings with Medivac Dropship, Tyrael
/// with Sanctification in the raid, again and again, going structure to structure while the enemy
/// is elsewhere, on a team that does most of the game's building damage. The heroes alone are not
/// enough.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public class PirateAnalyzerTests
{
    private static readonly MapPoint RedKeep = new(160, 110);
    private static readonly MapPoint Mid = new(125, 110);

    [Fact]
    public void MedivacRaids_WithSanctification_AreJuicePirates()
    {
        PirateInsights pirates = Analyze(Crew(), Dives());

        Assert.True(pirates.Pirates);
        Assert.Equal(0, pirates.Team);
        Assert.Equal("Lt. Morales", pirates.Carrier);
        Assert.True(pirates.Sanctification);
        Assert.Equal(5, pirates.Raids);
        Assert.All(pirates.DiveLog, dive =>
            Assert.True(dive.Carrier && dive.Medivac && dive.Tyrael)
        );
        Assert.Contains("Tyrael", pirates.Heroes);
    }

    [Fact]
    public void MoralesWithoutMedivac_IsNotACarrier()
    {
        PirateInsights pirates = Analyze(Crew(medivac: false), Dives());

        Assert.False(pirates.Pirates);
        Assert.Null(pirates.Carrier);
    }

    [Fact]
    public void MedivacRaids_WithoutSanctification_AreNotJuicePirates()
    {
        PirateInsights pirates = Analyze(Crew(sanctification: false), Dives());

        Assert.False(pirates.Pirates);
        Assert.False(pirates.Sanctification);
        Assert.Equal(0, pirates.Raids);
    }

    [Fact]
    public void MedivacRaids_WithoutTyrael_AreNotJuicePirates()
    {
        SnapshotPlayer[] crew = Crew()
            .Select(player =>
                player.Index == 1 ? InsightFixtures.Player(1, 0, "Raynor", Siege) : player
            )
            .ToArray();

        Assert.False(Analyze(crew, Dives()).Pirates);
    }

    [Fact]
    public void RaidsTyraelIsNotIn_DoNotCount()
    {
        PirateInsights pirates = Analyze(Crew(), Dives(), tyraelPath: _ => Mid);

        Assert.False(pirates.Pirates);
        Assert.True(pirates.Dives >= 2);
        Assert.Equal(0, pirates.Raids);
    }

    /// <summary>
    /// Replay 67179716: the team walked up to a fort while the enemy took a shrine and buildings
    /// fell, but nobody flew in. A push is not a raid.
    /// </summary>
    [Fact]
    public void DivesWithoutAMedivacDrop_AreNotRaids()
    {
        PirateInsights pirates = Analyze(Crew(), Dives(), drops: Array.Empty<MedivacDrop>());

        Assert.False(pirates.Pirates);
        Assert.True(pirates.Dives >= 2);
        Assert.Equal(0, pirates.Raids);
        Assert.All(pirates.DiveLog, dive => Assert.False(dive.Medivac));
    }

    [Fact]
    public void AMedivacDropFarFromTheBuilding_DoesNotCount()
    {
        MedivacDrop[] elsewhere = Drops()
            .Select(drop => drop with { Point = InsightFixtures.BlueCore })
            .ToArray();

        Assert.Equal(0, Analyze(Crew(), Dives(), drops: elsewhere).Raids);
    }

    /// <summary>
    /// Replays 66787940 and 67179716 were Medivh games named Juice Pirates for fort pushes. Medivh's
    /// portals are not the comp: without Lt. Morales there is no carrier.
    /// </summary>
    [Fact]
    public void AMedivhTeam_IsNeverJuicePirates()
    {
        SnapshotPlayer[] crew = Crew()
            .Select(player =>
                player.Index == 0 ? InsightFixtures.Player(0, 0, "Medivh", Siege) : player
            )
            .ToArray();

        PirateInsights pirates = Analyze(crew, Dives());

        Assert.False(pirates.Pirates);
        Assert.Null(pirates.Carrier);
        Assert.Equal(0, pirates.Dives);
    }

    [Fact]
    public void ADefendedBase_IsAPush_NotAPirateDive()
    {
        Assert.False(Analyze(Crew(), Dives(), defendersHome: true).Pirates);
    }

    [Fact]
    public void AnEmptyBase_BecauseTheDefendersAreDead_IsAPush()
    {
        var positions = new ScriptedPositions();
        foreach (SnapshotPlayer player in Crew())
        {
            positions.Path(player.Index, player.Team == 0 ? Dives() : _ => null);
        }

        PirateInsights pirates = new PirateAnalyzer(new PirateInsightSettings()).Analyze(
            Snapshot(Crew(), positions, Buildings(), Drops())
        );

        Assert.False(pirates.Pirates);
        Assert.Equal(0, pirates.Dives);
    }

    [Fact]
    public void OneRaid_IsNotEnough()
    {
        Func<TimeSpan, MapPoint?> once = time =>
            time >= TimeSpan.FromMinutes(3) && time < TimeSpan.FromMinutes(4) ? RedKeep : Mid;
        Assert.False(Analyze(Crew(), once).Pirates);
    }

    /// <summary>
    /// Replay 66787940: three heroes at an enemy fort while the enemy was elsewhere, but no
    /// buildings fell to it. A macro push is not a backdoor.
    /// </summary>
    [Fact]
    public void DivesThatDestroyNoBuildings_AreNotRaids()
    {
        PirateInsights pirates = Analyze(Crew(), Dives(), buildings: Array.Empty<StructureLoss>());

        Assert.False(pirates.Pirates);
        Assert.True(pirates.Dives >= 2);
        Assert.Equal(0, pirates.Raids);
    }

    [Fact]
    public void RaidsByATeamWithLittleBuildingDamage_AreNotJuicePirates()
    {
        SnapshotPlayer[] crew = Crew()
            .Select(player =>
                player with
                {
                    Score = new PlayerScore
                    {
                        StructureDamage = player.Team == 0 ? 10_000 : 40_000,
                    },
                }
            )
            .ToArray();

        PirateInsights pirates = Analyze(crew, Dives());

        Assert.True(pirates.Raids >= 2);
        Assert.Equal(0.2, pirates.StructureDamageShare, 3);
        Assert.False(pirates.Pirates);
    }

    [Fact]
    public void BuildingsTheDefendersFinishOff_DoNotCount()
    {
        IReadOnlyList<StructureLoss> denied = Buildings()
            .Select(loss => loss with { KillerIndex = 5 })
            .ToArray();

        Assert.Equal(0, Analyze(Crew(), Dives(), buildings: denied).Raids);
    }

    private static readonly PlayerScore Siege = new() { StructureDamage = 30_000 };

    /// <summary>Five dives on Red's middle keep, a minute each, every four minutes.</summary>
    private static Func<TimeSpan, MapPoint?> Dives() =>
        time => time.TotalMinutes % 4 is >= 3 and < 4 ? RedKeep : Mid;

    /// <summary>The Medivac sets the crew down beside Red's middle keep as each dive starts.</summary>
    private static IReadOnlyList<MedivacDrop> Drops() =>
        Enumerable
            .Range(0, 5)
            .Select(dive => new MedivacDrop(
                0,
                TimeSpan.FromMinutes(dive * 4 + 3),
                new MapPoint(158, 108)
            ))
            .ToArray();

    /// <summary>Two buildings fall around Red's middle keep in each dive, last hit by the pirates.</summary>
    private static IReadOnlyList<StructureLoss> Buildings() =>
        Enumerable
            .Range(0, 5)
            .SelectMany(dive =>
                new[]
                {
                    new StructureLoss(
                        1,
                        TimeSpan.FromMinutes(dive * 4 + 3.3),
                        new MapPoint(165, 115),
                        2
                    ),
                    new StructureLoss(
                        1,
                        TimeSpan.FromMinutes(dive * 4 + 3.6),
                        new MapPoint(165, 105),
                        -1
                    ),
                }
            )
            .ToArray();

    private static SnapshotPlayer[] Crew(bool medivac = true, bool sanctification = true)
    {
        SnapshotPlayer morales = InsightFixtures.Player(0, 0, "Lt. Morales", Siege) with
        {
            Talents = medivac
                ? new[] { "MedicHeroicAbilityMedivacDropship" }
                : new[] { "MedicHeroicAbilityStimDrone" },
        };
        SnapshotPlayer tyrael = InsightFixtures.Player(1, 0, "Tyrael", Siege) with
        {
            Talents = sanctification
                ? new[] { "TyraelHeroicAbilitySanctification" }
                : new[] { "TyraelHeroicAbilityJudgment" },
        };
        return new[]
        {
            morales,
            tyrael,
            InsightFixtures.Player(2, 0, "Raynor", Siege),
            InsightFixtures.Player(3, 0, "Gul'dan", Siege),
            InsightFixtures.Player(4, 0, "Artanis", Siege),
            InsightFixtures.Player(5, 1, "Muradin"),
            InsightFixtures.Player(6, 1, "Jaina"),
            InsightFixtures.Player(7, 1, "Uther"),
            InsightFixtures.Player(8, 1, "Valla"),
            InsightFixtures.Player(9, 1, "Diablo"),
        };
    }

    private static ReplaySnapshot Snapshot(
        SnapshotPlayer[] players,
        IHeroPositions positions,
        IReadOnlyList<StructureLoss> buildings,
        IReadOnlyList<MedivacDrop> drops
    ) =>
        InsightFixtures.Snapshot(players, positions) with
        {
            StructureLosses = buildings,
            MedivacDrops = drops,
        };

    private static PirateInsights Analyze(
        SnapshotPlayer[] players,
        Func<TimeSpan, MapPoint?> divePath,
        bool defendersHome = false,
        IReadOnlyList<StructureLoss> buildings = null,
        IReadOnlyList<MedivacDrop> drops = null,
        Func<TimeSpan, MapPoint?> tyraelPath = null
    )
    {
        var positions = new ScriptedPositions();
        foreach (SnapshotPlayer player in players)
        {
            positions.Path(
                player.Index,
                player.Team == 1 ? _ => defendersHome ? RedKeep : InsightFixtures.BlueCore
                    : player.Index == 1 && tyraelPath != null ? tyraelPath
                    : divePath
            );
        }

        return new PirateAnalyzer(new PirateInsightSettings()).Analyze(
            Snapshot(players, positions, buildings ?? Buildings(), drops ?? Drops())
        );
    }
}
