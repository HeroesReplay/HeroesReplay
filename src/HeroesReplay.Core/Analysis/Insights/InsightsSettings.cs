using System;
using System.Linq;

namespace HeroesReplay.Core.Analysis.Insights;

/// <summary>
/// The thresholds behind the match insights (#412), bound at <c>Insights</c>. The defaults are
/// the values measured on 101 Storm League and Quick Match games of build 2.57.0.98304.
/// </summary>
public class InsightsSettings
{
    /// <summary>The unit names of a team's core: the King's Core, and Alterac Pass's two generals.</summary>
    public string[] CoreUnits { get; set; } = { "KingsCore", "VanndarStormpike", "DrekThar" };

    /// <summary>A hero position older than this is not used.</summary>
    public TimeSpan MaxPositionAge { get; set; } = TimeSpan.FromSeconds(4);

    public LaneInsightSettings Lanes { get; set; } = new();

    public StandoutSettings Standouts { get; set; } = new();

    public CampInsightSettings Camps { get; set; } = new();

    public FinishInsightSettings Finish { get; set; } = new();

    public ComebackInsightSettings Comeback { get; set; } = new();

    public BuildInsightSettings Builds { get; set; } = new();

    public BurstInsightSettings Bursts { get; set; } = new();

    public ObjectiveInsightSettings Objectives { get; set; } = new();

    public AwardInsightSettings Awards { get; set; } = new();

    public BossFightInsightSettings Bosses { get; set; } = new();

    public BStepInsightSettings BSteps { get; set; } = new();

    public PirateInsightSettings Pirates { get; set; } = new();
}

/// <summary>
/// Juice Pirates (<c>Insights:Pirates</c>): Lt. Morales flies the team onto enemy forts, keeps and
/// the core with Medivac Dropship, Tyrael's Sanctification keeps them alive, and they burn the
/// building while the defenders are elsewhere. A dive (several pirates at an enemy fort, keep or
/// core with nobody home) is only a raid when the Medivac set them down there, Morales and Tyrael
/// are in it, and buildings fall: a team walking up to a fort while the enemy takes an objective
/// is ordinary macro (replays 66787940 and 67179716 were called Juice Pirates for Medivh being in
/// the game and such pushes). Medivh's portals are not Juice Pirates.
/// </summary>
public class PirateInsightSettings
{
    /// <summary>The talent id Lt. Morales must have taken to count as a carrier.</summary>
    public string MedivacTalent { get; set; } = "MedivacDropship";

    /// <summary>Tyrael's heroic: the pirates' invulnerability while they burn the building.</summary>
    public string SanctificationTalent { get; set; } = "Sanctification";

    /// <summary>
    /// The pirate team needs Tyrael with <see cref="SanctificationTalent"/>, in its raids: Morales
    /// with Medivac and no Sanctification is a Medivac, not the comp.
    /// </summary>
    public bool RequireSanctification { get; set; } = true;

    /// <summary>How close to the dived building the Medivac sets the crew down.</summary>
    public double DropRadius { get; set; } = 25;

    /// <summary>
    /// How long before a diving sample the Medivac may have set down (the dive counts from its
    /// third sample).
    /// </summary>
    public TimeSpan DropLead { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How close to an enemy fort, keep or core a hero counts as in the base.</summary>
    public double Radius { get; set; } = 15;

    public int MinDivers { get; set; } = 3;

    /// <summary>A dive needs the base nearly empty: at most this many enemy heroes there.</summary>
    public int MaxDefenders { get; set; } = 1;

    /// <summary>
    /// And at least this many enemy heroes alive (elsewhere): an empty base after a won teamfight
    /// is a push, not a backdoor. Without it 19 of 1,757 corpus games were flagged, mostly normal
    /// comps finishing a fight.
    /// </summary>
    public int MinDefendersAlive { get; set; } = 4;

    public TimeSpan SampleEvery { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Samples in a row the dive must last (3 at 2 s is about 5 seconds).</summary>
    public int MinDiveSamples { get; set; } = 3;

    /// <summary>Dives closer together than this are one dive.</summary>
    public TimeSpan DiveGap { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// A building counts for a dive when a pirate hero is this close to it as it falls, and no
    /// enemy of the pirates landed the last hit (a pirate or a minion did).
    /// </summary>
    public double StructureRadius { get; set; } = 25;

    /// <summary>Buildings that fall this long after the dive's last sample still count for it.</summary>
    public TimeSpan RaidGrace { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Structure to structure: a dive is a raid when the pirates destroy at least this many towers,
    /// forts or keeps during it.
    /// </summary>
    public int MinRaidStructures { get; set; } = 2;

    /// <summary>One raid can be a lucky push; pirates do it again and again.</summary>
    public int MinRaids { get; set; } = 2;

    /// <summary>
    /// A building-damage team: the pirates' share of both teams' structure damage on the score
    /// screen must be at least this.
    /// </summary>
    public double MinStructureDamageShare { get; set; } = 0.5;
}

/// <summary>
/// Bstepping: a player starts their Hearthstone and cancels it with a move order, again and again,
/// so their hero steps back and forth with the recall flashing; bad manners, usually aimed at an
/// enemy. Measured on the prod-2026-10-25 corpus (build 2.57): a real bstep cycles every 0.13 to
/// 0.5 s, a hero that hearths and walks off for a reason cancels once, and a hero that cancels the
/// channel with an ability does it seconds apart.
/// </summary>
public class BStepInsightSettings
{
    /// <summary>
    /// The Hearthstone's ability link by build: the same table as
    /// <c>AbilityDetection:Hearth</c> (<c>AbilityDetector</c>).
    /// </summary>
    public AbilityBuild[] HearthLinks { get; set; } =
        {
            new() { AbilityLink = 200, LessThanBuild = 61872 },
            new()
            {
                AbilityLink = 119,
                GreaterEqualBuild = 61872,
                LessThanBuild = 68740,
            },
            new()
            {
                AbilityLink = 116,
                GreaterEqualBuild = 68740,
                LessThanBuild = 70682,
            },
            new()
            {
                AbilityLink = 112,
                GreaterEqualBuild = 70682,
                LessThanBuild = 77525,
            },
            new()
            {
                AbilityLink = 114,
                GreaterEqualBuild = 77525,
                LessThanBuild = 79033,
            },
            new() { AbilityLink = 115, GreaterEqualBuild = 79033 },
        };

    /// <summary>A move this soon after the Hearthstone started cancels it as a bstep.</summary>
    public double MaxCancelSeconds { get; set; } = 1.0;

    /// <summary>The next bstep starts at most this long after the last one.</summary>
    public double MaxGapSeconds { get; set; } = 1.0;

    /// <summary>
    /// A bstep needs at least this many Hearthstone starts, each cancelled by a move. On 300 games,
    /// 1,084 hearth cancels stood alone and 50 came in pairs (a double tap), then the count drops
    /// to a handful each at 3, 4, 5 and up to 64: three is already on purpose.
    /// </summary>
    public int MinCycles { get; set; } = 3;

    /// <summary>
    /// Bursts of bstepping by one player at most this many seconds apart are one bstep: a player
    /// stops to look around and starts again (Anub'arak in 65269873, eleven bursts in 50 s).
    /// </summary>
    public double MergeSeconds { get; set; } = 4;

    /// <summary>A hero death this long before the bstep started links it to the bstep.</summary>
    public int DeathBeforeSeconds { get; set; } = 10;

    /// <summary>A hero death this long after the bstep ended links it to the bstep.</summary>
    public int DeathAfterSeconds { get; set; } = 10;

    /// <summary>
    /// A death this close (map units) to the bstepping hero links it, whoever died: a little
    /// wider than the screen's half width (<c>Clips:CameraViewHalfWidth</c>, 12). The bstepper's
    /// own death, and a death they were credited with, link wherever they happened.
    /// </summary>
    public double DeathRadius { get; set; } = 15;

    /// <summary>The Hearthstone's link in <paramref name="build"/>, or null when the table has none.</summary>
    public int? HearthLink(int build)
    {
        foreach (AbilityBuild entry in HearthLinks ?? Array.Empty<AbilityBuild>())
        {
            if (
                entry != null
                && AbilityDetector.IsBuildInRange(
                    build,
                    entry.GreaterEqualBuild,
                    entry.LessThanBuild
                )
            )
            {
                return entry.AbilityLink;
            }
        }

        return null;
    }
}

/// <summary>
/// The fight at the pit before each boss capture (#528), read from hero positions. A pit boss is
/// about 9 map units across its attackers (<c>Spectate:MaxDistanceToBoss</c>); a fight spills a
/// little wider.
/// </summary>
public class BossFightInsightSettings
{
    /// <summary>A hero this close to the camp is at the pit.</summary>
    public double Radius { get; set; } = 12;

    /// <summary>The fight is looked for at most this long before the capture.</summary>
    public int MaxFightSeconds { get; set; } = 90;

    /// <summary>The fight goes on across this many seconds with no hero at the pit.</summary>
    public int GapSeconds { get; set; } = 4;

    /// <summary>A team has a group at the pit with this many heroes: most of the team.</summary>
    public int MinGroup { get; set; } = 3;

    /// <summary>
    /// A team started the boss when its group was at the pit at least this long before the other
    /// team's first hero. A steal by position and a defended boss both need it.
    /// </summary>
    public int MinLeadSeconds { get; set; } = 5;

    /// <summary>A steal by position: the team that started it had a group at the pit at least this many seconds.</summary>
    public int StealMinGroupSeconds { get; set; } = 8;

    /// <summary>
    /// A steal by position: the capture came at most this long after the starting team's last hero
    /// left the pit or died there. Later, the boss had reset (it heals once its attackers leave)
    /// and the capturing team took it from fresh: denied, not stolen.
    /// </summary>
    public int StealMaxCaptureDelaySeconds { get; set; } = 15;

    /// <summary>
    /// A steal by position: the capturing team was at the pit at most this many times as long as
    /// the starting team. Longer, and it did the work itself: denied, not stolen.
    /// </summary>
    public double StealMaxPresenceRatio { get; set; } = 1.5;

    /// <summary>Defended: both teams had a group at the pit together at least this many seconds.</summary>
    public int ContestMinSeconds { get; set; } = 6;

    /// <summary>And at least this many heroes died at the pit.</summary>
    public int ContestMinDeaths { get; set; } = 3;

    /// <summary>A hero who died this close to the camp died at the pit.</summary>
    public double DeathRadius { get; set; } = 18;

    /// <summary>A death this long after the capture still counts: the fight goes on for a moment.</summary>
    public int DeathGraceSeconds { get; set; } = 3;

    /// <summary>A pit is on a team's side when it is nearer that team's core by this ratio.</summary>
    public double SideRatio { get; set; } = 0.85;
}

/// <summary>
/// An insane comeback: the team whose core stood at the end had lost clearly more buildings
/// (towers, forts and keeps) than the team whose core fell, or trailed by levels during the match.
/// </summary>
public class ComebackInsightSettings
{
    /// <summary>The surviving team lost at least this many more towers, forts and keeps.</summary>
    public int MinBuildingDeficit { get; set; } = 3;

    /// <summary>
    /// Or the surviving team was this many levels behind at some point. Two levels happen in 14% of
    /// games (a level-up a few seconds apart counts), so it takes three: with 3 buildings, 21 of 545
    /// games (4%).
    /// </summary>
    public int MinLevelDeficit { get; set; } = 3;

    /// <summary>Team levels are compared this often from gates open to the core.</summary>
    public TimeSpan SampleEvery { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Who soaks a side lane while the laning lasts. The window runs from gates open plus
/// <see cref="WindowStart"/> to the first team's level 10 (median 6.1 minutes after gates),
/// capped at <see cref="WindowCap"/>; after that 5v5 grouping hides the solo laner.
/// </summary>
public class LaneInsightSettings
{
    public TimeSpan WindowStart { get; set; } = TimeSpan.FromSeconds(45);

    public TimeSpan WindowCap { get; set; } = TimeSpan.FromMinutes(8);

    public TimeSpan SampleEvery { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Samples this close to the player's own core (at base) are skipped.</summary>
    public double BaseRadius { get; set; } = 22;

    /// <summary>A player is alone when no living teammate is this close.</summary>
    public double AloneRadius { get; set; } = 30;

    /// <summary>A soaker spends at least this share of their samples in one side lane.</summary>
    public double SoakerLaneShare { get; set; } = 0.45;

    /// <summary>A soaker is alone at least this share of their samples.</summary>
    public double SoakerAlone { get; set; } = 0.35;

    /// <summary>A player needs this many samples in the window to be judged.</summary>
    public int MinSamples { get; set; } = 30;

    /// <summary>Heroes never named as a solo laner: Abathur hats lanes from wherever he hides.</summary>
    public string[] ExcludedHeroes { get; set; } = { "Abathur" };
}

/// <summary>Positive individual performances only (#412): no call-out for a struggling player.</summary>
public class StandoutSettings
{
    /// <summary>No deaths and at least this many kills.</summary>
    public int DeathlessMinKills { get; set; } = 8;

    public int KillLeaderMinKills { get; set; } = 10;

    public int KillLeaderMaxDeaths { get; set; } = 1;

    /// <summary>At least this many kills, and <see cref="TeamKillFactor"/> times every teammate's.</summary>
    public int TeamKillMinKills { get; set; } = 8;

    public double TeamKillFactor { get; set; } = 2;
}

public class CampInsightSettings
{
    /// <summary>A camp is on a team's side when it is nearer that team's core by at least this ratio.</summary>
    public double SideRatio { get; set; } = 0.85;

    /// <summary>A drought: a team took at most this many camps.</summary>
    public int DroughtMaxCaptures { get; set; } = 1;

    /// <summary>A drought needs a match at least this long after gates open.</summary>
    public TimeSpan DroughtMinLength { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// A core race: both teams lost keeps, and the team whose core fell still had heroes at the
/// other core in the final moments. Core health is not in the replay, so this is inferred.
/// </summary>
public class FinishInsightSettings
{
    public int MinKeepsLostEach { get; set; } = 1;

    public double CoreRadius { get; set; } = 30;

    public TimeSpan FinalWindow { get; set; } = TimeSpan.FromSeconds(60);

    public int MinAttackers { get; set; } = 2;
}

/// <summary>How a player's talents are matched to a guide build.</summary>
public class BuildInsightSettings
{
    public int MinTiers { get; set; } = 4;

    public double SituationalWeight { get; set; } = 0.5;

    public double AmbiguityMargin { get; set; } = 0.10;
}

/// <summary>A kill burst (#512): one player's hero killing blows, the clips' triple kill (#511).</summary>
public class BurstInsightSettings
{
    public int MinimumKills { get; set; } = KillBursts.MinimumKills;

    /// <summary>Every blow of a burst falls within this many seconds of its first.</summary>
    public int SpanSeconds { get; set; } = KillBursts.SpanSeconds;
}

/// <summary>
/// The map objective's leader (#512). Each map names its score-screen value, the game's award for
/// it, and the title wording. Maps with no value in the Storm League corpus are left out: Alterac
/// Pass (its cage interrupts are a few per game), Garden of Terror and Volskaya Foundry (their
/// values are always zero).
/// </summary>
public class ObjectiveInsightSettings
{
    public static readonly ObjectiveMap[] DefaultMaps =
    {
        new(
            "Battlefield of Eternity",
            "DamageDoneToImmortal",
            "MostImmortalDamage",
            "Immortal damage"
        ),
        new("Braxis Holdout", "DamageDoneToZerg", "MostDamageDoneToZerg", "Zerg damage"),
        new("Cursed Hollow", "CurseDamageDone", "MostCurseDamageDone", "curse damage"),
        new(
            "Dragon Shire",
            "DragonShrinesCaptured",
            "MostDragonShrinesCaptured",
            "shrine captures"
        ),
        new("Haunted Mines", "MinesSkullsCollected", "MostSkullsCollected", "skulls"),
        new(
            "Infernal Shrines",
            "DamageDoneToShrineMinions",
            "MostDamageToMinions",
            "shrine minion damage"
        ),
        new("Sky Temple", "TimeInTemple", "MostTimeInTemple", "temple time"),
        new("Tomb of the Spider Queen", "GemsTurnedIn", "MostGemsTurnedIn", "gems"),
        new("Towers of Doom", "AltarDamageDone", "MostAltarDamage", "altar damage"),
    };

    /// <summary>Null means <see cref="DefaultMaps"/>.</summary>
    public ObjectiveMap[] Maps { get; set; }

    /// <summary>A standout has at least this share of every player's total.</summary>
    public double MinShare { get; set; } = 0.4;

    /// <summary>And at least this many times the next player's value.</summary>
    public double MinLead { get; set; } = 2;

    /// <summary>And the game's own objective award.</summary>
    public bool RequireAward { get; set; } = true;

    public ObjectiveMap For(string map) =>
        string.IsNullOrWhiteSpace(map)
            ? null
            : (Maps ?? DefaultMaps).FirstOrDefault(entry =>
                string.Equals(entry.Map, map, StringComparison.OrdinalIgnoreCase)
            );
}

/// <summary>A map's objective value: <c>Player.MiscellaneousScoreResultEventDictionary</c> key, award and title wording.</summary>
public class ObjectiveMap
{
    public ObjectiveMap() { }

    public ObjectiveMap(string map, string value, string award, string label)
    {
        Map = map;
        Value = value;
        Award = award;
        Label = label;
    }

    public string Map { get; set; }

    public string Value { get; set; }

    public string Award { get; set; }

    public string Label { get; set; }
}

/// <summary>
/// An award stands out (#512) when the player has it and its count reaches the threshold; zero
/// turns that kind off. The game gives most players one award, so the award alone is common.
/// </summary>
public class AwardInsightSettings
{
    /// <summary>The game's Hat Trick on its own: once in 1,975 Storm League games.</summary>
    public bool HatTrick { get; set; } = true;

    /// <summary>Clutch Healer with at least this many clutch heals: 32 of 1,975 Storm League games.</summary>
    public int ClutchHeals { get; set; } = 8;

    /// <summary>Avenger (most vengeances) with at least this many vengeances: 3 of 1,975.</summary>
    public int Vengeances { get; set; } = 5;

    /// <summary>Escape Artist (most escapes) with at least this many escapes: 7 of 1,975.</summary>
    public int Escapes { get; set; } = 6;
}
