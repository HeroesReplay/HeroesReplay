using System;
using System.Collections.Generic;
using System.Linq;
using HeroesReplay.Core.Analysis.Insights.Snapshot;

namespace HeroesReplay.Core.Analysis.Insights.Pirates;

/// <summary>
/// Finds a Juice Pirates game (<see cref="PirateInsights"/>): the structure-race cheese where Lt.
/// Morales flies the team onto enemy forts, keeps and the core with Medivac Dropship and Tyrael's
/// Sanctification keeps them alive while they burn the building. The heroes alone prove nothing:
/// a team qualifies only with Lt. Morales who took Medivac Dropship, Tyrael who took
/// Sanctification (<see cref="PirateInsightSettings.RequireSanctification"/>), at least
/// <see cref="PirateInsightSettings.MinRaids"/> raids, and a big share of the game's structure
/// damage (<see cref="PirateInsightSettings.MinStructureDamageShare"/>).
/// <para>
/// A dive: from gates open, sampled every <see cref="PirateInsightSettings.SampleEvery"/>, at least
/// <see cref="PirateInsightSettings.MinDivers"/> of the team's heroes within
/// <see cref="PirateInsightSettings.Radius"/> of an enemy fort, keep (still standing) or core, with
/// at most <see cref="PirateInsightSettings.MaxDefenders"/> enemy heroes there, for
/// <see cref="PirateInsightSettings.MinDiveSamples"/> samples in a row. Diving samples closer than
/// <see cref="PirateInsightSettings.DiveGap"/> are one dive. A normal late push brings defenders,
/// and a push after a won fight finds the defenders dead, so a dive also needs at least
/// <see cref="PirateInsightSettings.MinDefendersAlive"/> enemy heroes alive somewhere else.
/// </para>
/// <para>
/// A raid: a dive the Medivac flew in (a drop-off within
/// <see cref="PirateInsightSettings.DropRadius"/> of the building, at most
/// <see cref="PirateInsightSettings.DropLead"/> before or during the dive), with Lt. Morales and
/// Tyrael at the building, that destroys at least <see cref="PirateInsightSettings.MinRaidStructures"/>
/// towers, forts, keeps or the core. Walking up to a fort while the enemy takes an objective is a
/// push, not a raid: that named replay 66787940 and replay 67179716 (both Medivh games, with no
/// Medivac in them) Juice Pirates.
/// </para>
/// <para>
/// Sanctification's casts are not checked: the replay keeps no unit for it, only the ability
/// order, whose link changes with the build.
/// </para>
/// </summary>
public sealed class PirateAnalyzer : IInsightAnalyzer<PirateInsights>
{
    private const string Morales = "Lt. Morales";
    private const string Tyrael = "Tyrael";

    private readonly PirateInsightSettings settings;

    public PirateAnalyzer(PirateInsightSettings settings)
    {
        this.settings = settings ?? new PirateInsightSettings();
    }

    public PirateInsights Analyze(ReplaySnapshot snapshot)
    {
        if (
            snapshot?.Players == null
            || snapshot.Aram
            || snapshot.Positions == null
            || snapshot.Cores == null
            || snapshot.Cores.Count != 2
        )
        {
            return new PirateInsights();
        }

        PirateInsights best = null;
        for (int team = 0; team < 2; team++)
        {
            List<SnapshotPlayer> crew = snapshot
                .Players.Where(player => player.Team == team)
                .ToList();
            SnapshotPlayer carrier = crew.FirstOrDefault(player =>
                Is(player, Morales) && HasTalent(player, settings.MedivacTalent)
            );
            if (carrier == null)
            {
                continue;
            }

            SnapshotPlayer tyrael = crew.FirstOrDefault(player =>
                Is(player, Tyrael) && HasTalent(player, settings.SanctificationTalent)
            );
            List<PirateDive> log = Dives(snapshot, team, carrier.Index, tyrael?.Index);
            int raids = log.Count(dive => dive.Raid);
            if (
                best != null
                && (best.Raids > raids || (best.Raids == raids && best.Dives >= log.Count))
            )
            {
                continue;
            }

            double share = StructureDamageShare(snapshot, team);
            best = new PirateInsights
            {
                Pirates =
                    raids >= settings.MinRaids
                    && share >= settings.MinStructureDamageShare
                    && (tyrael != null || !settings.RequireSanctification),
                Team = team,
                Carrier = carrier.Hero.Name,
                Sanctification = tyrael != null,
                Heroes = crew.Select(player => player.Hero?.Name)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToArray(),
                MedivacDrops = (snapshot.MedivacDrops ?? Array.Empty<MedivacDrop>()).Count(drop =>
                    drop.Team == team
                ),
                Dives = log.Count,
                Raids = raids,
                DiveLog = log,
                StructureDamageShare = share,
                Sunk = snapshot.CoreLostBy == 1 - team,
            };
        }

        return best ?? new PirateInsights();
    }

    private static double StructureDamageShare(ReplaySnapshot snapshot, int team)
    {
        double ours = snapshot
            .Players.Where(player => player.Team == team)
            .Sum(player => (double)(player.Score?.StructureDamage ?? 0));
        double all = snapshot.Players.Sum(player => (double)(player.Score?.StructureDamage ?? 0));
        return all <= 0 ? 0 : ours / all;
    }

    private List<PirateDive> Dives(ReplaySnapshot snapshot, int team, int carrier, int? tyrael)
    {
        int enemy = 1 - team;
        int[] attackers = snapshot
            .Players.Where(p => p.Team == team)
            .Select(p => p.Index)
            .ToArray();
        int[] defenders = snapshot
            .Players.Where(p => p.Team == enemy)
            .Select(p => p.Index)
            .ToArray();
        List<Town> towns = (snapshot.Towns ?? Array.Empty<Town>())
            .Where(town => town.Team == enemy)
            .ToList();
        MapPoint core = snapshot.Cores[enemy];

        var windows = new List<Window>();
        Window open = null;
        int streak = 0;
        TimeSpan step =
            settings.SampleEvery <= TimeSpan.Zero ? TimeSpan.FromSeconds(2) : settings.SampleEvery;
        for (TimeSpan time = snapshot.GatesOpen; time <= snapshot.End; time += step)
        {
            // A push after a won fight also finds an empty base, but the defenders are dead. A
            // backdoor happens while they are alive and somewhere else.
            int alive = defenders.Count(index => snapshot.Positions.TryGet(index, time, out _));
            MapPoint? target =
                alive >= settings.MinDefendersAlive
                    ? Targets(snapshot, towns, core, time)
                        .Cast<MapPoint?>()
                        .FirstOrDefault(point =>
                            Near(snapshot, attackers, point.Value, time, settings.Radius)
                                >= settings.MinDivers
                            && Near(snapshot, defenders, point.Value, time, settings.Radius)
                                <= settings.MaxDefenders
                        )
                    : null;
            if (target == null)
            {
                streak = 0;
                continue;
            }

            streak++;
            int divers = Near(snapshot, attackers, target.Value, time, settings.Radius);
            bool carrierHere = At(snapshot, carrier, target.Value, time);
            bool tyraelHere = tyrael is int index && At(snapshot, index, target.Value, time);
            bool dropHere = Dropped(snapshot, team, target.Value, time);
            if (open != null && time - open.End < settings.DiveGap)
            {
                // Still the same dive (or a new streak close enough to be part of it).
                open.End = time;
                open.Divers = Math.Max(open.Divers, divers);
                open.Carrier |= carrierHere;
                open.Tyrael |= tyraelHere;
                open.Medivac |= dropHere;
                open.Targets.Add(target.Value);
                continue;
            }

            if (streak < settings.MinDiveSamples)
            {
                continue;
            }

            TimeSpan start = time - step * (settings.MinDiveSamples - 1);
            open = new Window
            {
                Start = start,
                End = time,
                Divers = divers,
                Carrier = carrierHere,
                Tyrael = tyraelHere,
                Medivac = dropHere,
            };
            open.Targets.Add(target.Value);
            windows.Add(open);
        }

        return windows
            .Select(window =>
            {
                int structures = Structures(snapshot, attackers, enemy, core, window);
                bool raid =
                    window.Medivac
                    && window.Carrier
                    && (window.Tyrael || !settings.RequireSanctification)
                    && structures >= settings.MinRaidStructures;
                return new PirateDive(
                    window.Start,
                    window.End,
                    window.Divers,
                    window.Carrier,
                    structures,
                    raid
                )
                {
                    Medivac = window.Medivac,
                    Tyrael = window.Tyrael,
                };
            })
            .ToList();
    }

    /// <summary>
    /// The team's Medivac set down within <see cref="PirateInsightSettings.DropRadius"/> of the
    /// target in the <see cref="PirateInsightSettings.DropLead"/> before this sample.
    /// </summary>
    private bool Dropped(ReplaySnapshot snapshot, int team, MapPoint target, TimeSpan time) =>
        (snapshot.MedivacDrops ?? Array.Empty<MedivacDrop>()).Any(drop =>
            drop.Team == team
            && drop.Time <= time
            && drop.Time >= time - settings.DropLead
            && drop.Point.DistanceTo(target) <= settings.DropRadius
        );

    private bool At(ReplaySnapshot snapshot, int player, MapPoint target, TimeSpan time) =>
        snapshot.Positions.TryGet(player, time, out MapPoint at)
        && at.DistanceTo(target) <= settings.StructureRadius;

    /// <summary>
    /// The enemy towers, forts and keeps that fell during the dive with a pirate hero close by and
    /// no last hit from the defenders' side, and the core when it fell to the dive.
    /// </summary>
    private int Structures(
        ReplaySnapshot snapshot,
        int[] attackers,
        int enemy,
        MapPoint core,
        Window window
    )
    {
        TimeSpan from = window.Start - settings.SampleEvery;
        TimeSpan to = window.End + settings.RaidGrace;
        int buildings = (snapshot.StructureLosses ?? Array.Empty<StructureLoss>()).Count(loss =>
            loss.Team == enemy
            && loss.Time >= from
            && loss.Time <= to
            && (loss.KillerIndex < 0 || attackers.Contains(loss.KillerIndex))
            && (
                attackers.Contains(loss.KillerIndex)
                || Near(snapshot, attackers, loss.Point, loss.Time, settings.StructureRadius) > 0
            )
        );
        bool sunk =
            snapshot.CoreLostBy == enemy
            && snapshot.End >= from
            && snapshot.End <= to
            && window.Targets.Any(target => target.DistanceTo(core) <= settings.Radius);
        return buildings + (sunk ? 1 : 0);
    }

    private static IEnumerable<MapPoint> Targets(
        ReplaySnapshot snapshot,
        IReadOnlyList<Town> towns,
        MapPoint core,
        TimeSpan time
    )
    {
        foreach (Town town in towns)
        {
            bool fallen = (snapshot.TownLosses ?? Array.Empty<TownLoss>()).Any(loss =>
                loss.TownId == town.Id && loss.Time <= time
            );
            if (!fallen)
            {
                yield return town.Point;
            }
        }

        yield return core;
    }

    private static int Near(
        ReplaySnapshot snapshot,
        IEnumerable<int> players,
        MapPoint target,
        TimeSpan time,
        double radius
    ) =>
        players.Count(index =>
            snapshot.Positions.TryGet(index, time, out MapPoint point)
            && point.DistanceTo(target) <= radius
        );

    private static bool Is(SnapshotPlayer player, string hero) =>
        string.Equals(player?.Hero?.Name, hero, StringComparison.OrdinalIgnoreCase);

    private static bool HasTalent(SnapshotPlayer player, string talent) =>
        !string.IsNullOrWhiteSpace(talent)
        && (player.Talents ?? Array.Empty<string>()).Any(name =>
            name != null && name.Contains(talent, StringComparison.OrdinalIgnoreCase)
        );

    private sealed class Window
    {
        public TimeSpan Start { get; set; }
        public TimeSpan End { get; set; }
        public int Divers { get; set; }
        public bool Carrier { get; set; }
        public bool Tyrael { get; set; }
        public bool Medivac { get; set; }
        public List<MapPoint> Targets { get; } = new();
    }
}
