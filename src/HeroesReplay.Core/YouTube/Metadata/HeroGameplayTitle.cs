using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HeroesReplay.Core.YouTube.Metadata;

/// <summary>
/// The title of a hero gameplay video (#601), where the camera follows one hero for the whole
/// match (the cycle's focus pick, #433, or a viewer request that named a player):
/// <c>Hero gameplay - Unkillable Teleport Li-Ming: 12/0/9 - [new skin] - Alterac Pass - Storm
/// League - Diamond - [draft note] - ReplayId</c>.
/// <para>
/// The hook is picked from <see cref="Lines"/>. Lines have tiers: the strongest fact the player's
/// score screen proves wins (<see cref="Facts"/>), and among that tier's lines the replay id picks
/// one, so the same replay always gets the same title while the channel does not repeat one
/// wording. No line says who won, and none claims more than its fact: "Unkillable" needs no
/// deaths, "dominates" needs many kills and at most one death.
/// </para>
/// <para>
/// A significant guide build is named with the hero (<c>Teleport Li-Ming</c>). Over the limit the
/// draft note goes first, then the mode while a rank stays; then another wording of the same
/// fact, then the build, then a weaker fact's wording, then the skin, and last the score and the
/// rank.
/// </para>
/// </summary>
public static class HeroGameplayTitle
{
    public const string Mode = "Hero gameplay";

    /// <summary>The video tag people search by: <c>Li-Ming gameplay</c>.</summary>
    public static string Tag(string hero) => hero.Trim() + " gameplay";

    public static string Compose(
        int maxLength,
        Facts facts,
        string skin,
        string map,
        string mode,
        string rank,
        string draft,
        string replayId
    )
    {
        if (facts == null || string.IsNullOrWhiteSpace(facts.Hero))
        {
            return null;
        }

        string hero = facts.Hero.Trim();
        string[] names = new[] { facts.Label, hero }
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct()
            .ToArray();
        (IReadOnlyList<Line> pool, IReadOnlyList<Line> weaker) = Order(facts, replayId);

        // A new skin is rare, so a title keeps it while any wording with the score fits beside
        // it. Then, without the skin: the strongest fact's wordings, with the build and then
        // without it, and the weaker facts' after them.
        bool hasSkin = !string.IsNullOrWhiteSpace(skin);
        foreach (bool keepSkin in hasSkin ? new[] { true, false } : new[] { false })
        {
            foreach (IReadOnlyList<Line> lines in new[] { pool, weaker })
            {
                foreach (string name in names)
                {
                    foreach (Line line in lines)
                    {
                        string hook =
                            keepSkin && line.Tier == BareTier
                                ? null
                                : Clean(line.Text(facts, name));
                        if (hook == null)
                        {
                            continue;
                        }

                        foreach (
                            string title in Ladder(
                                hook,
                                keepSkin ? skin : null,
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
                                return title;
                            }
                        }
                    }
                }
            }
        }

        foreach (
            string title in new[]
            {
                Join(Mode, hero, map, mode, rank, replayId),
                Join(Mode, hero, map, mode, replayId),
                Join(Mode, hero, map, replayId),
                Join(Mode, hero, replayId),
            }
        )
        {
            if (title.Length <= maxLength)
            {
                return title;
            }
        }

        return null;
    }

    /// <summary>
    /// The lines the facts prove: the strongest tier's, starting at the one the replay id picks,
    /// and the weaker tiers' after them.
    /// </summary>
    internal static (IReadOnlyList<Line> Pool, IReadOnlyList<Line> Weaker) Order(
        Facts facts,
        string replayId
    )
    {
        List<Line> eligible = Lines.Where(line => line.When(facts)).ToList();
        if (facts.Settings?.Hooks == false)
        {
            // The plain title: the first wording of the score, or the bare hero.
            eligible = eligible
                .Where(line => line.Tier >= PlainTier)
                .GroupBy(line => line.Tier)
                .Select(tier => tier.First())
                .ToList();
        }

        if (eligible.Count == 0)
        {
            return (Array.Empty<Line>(), Array.Empty<Line>());
        }

        // A wording about the player's expertise fits beside any fact, so it joins the strongest
        // tier's wordings (a negative tier) and the replay id picks among them all.
        int top = eligible.Where(line => line.Tier >= 0).Min(line => line.Tier);
        List<Line> pool = eligible.Where(line => line.Tier == top || line.Tier < 0).ToList();
        int start = (int)(
            ClipTitle.Hash((replayId ?? string.Empty) + ":" + facts.Hero) % (ulong)pool.Count
        );
        return (
            pool.Skip(start).Concat(pool.Take(start)).ToList(),
            eligible.Where(line => line.Tier > top).OrderBy(line => line.Tier).ToList()
        );
    }

    /// <summary>One hook: the draft note goes, then the mode while a rank stays.</summary>
    private static IEnumerable<string> Ladder(
        string hook,
        string skin,
        string map,
        string mode,
        string rank,
        string draft,
        string replayId
    )
    {
        yield return Join(Mode, hook, skin, map, mode, rank, draft, replayId);
        yield return Join(Mode, hook, skin, map, mode, rank, replayId);
        if (!string.IsNullOrWhiteSpace(rank))
        {
            yield return Join(Mode, hook, skin, map, rank, replayId);
        }
    }

    /// <summary>
    /// A hook the title can use: never a ` - ` (the title's separator) and never all digits, which
    /// the replay id reader would take for the id (<c>YouTubeReplayMatch.TryReadTitleId</c>).
    /// </summary>
    private static string Clean(string hook)
    {
        if (string.IsNullOrWhiteSpace(hook))
        {
            return null;
        }

        string text = hook.Trim();
        return text.Contains(" - ", StringComparison.Ordinal) || text.All(char.IsDigit)
            ? null
            : text;
    }

    private static string Join(params string[] parts) =>
        string.Join(
            " - ",
            parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part.Trim())
        );

    /// <summary>What the lines may say about the focused player, read once.</summary>
    public sealed class Facts
    {
        public HeroGameplayTitleSettings Settings { get; init; } = new();

        public string Hero { get; init; }

        /// <summary>The hero with its build's short name (<c>Teleport Li-Ming</c>), or null.</summary>
        public string Label { get; init; }

        /// <summary>The score screen is known. Without it only the bare hero is written.</summary>
        public bool HasScore { get; init; }

        public int Kills { get; init; }

        public int Deaths { get; init; }

        public int Assists { get; init; }

        /// <summary>The game's MVP award.</summary>
        public bool Mvp { get; init; }

        /// <summary>The player's share of their team's hero damage, 0 to 1; 0 when unknown.</summary>
        public double DamageShare { get; init; }

        /// <summary>The player's own pentakills.</summary>
        public int Pentakills { get; init; }

        /// <summary>The player's triple kills, when there are enough of them to title (#512); else 0.</summary>
        public int TripleKills { get; init; }

        /// <summary>A standout award with its count: <c>9 clutch heals</c>, <c>a hat trick</c>. Null for none.</summary>
        public string Feat { get; init; }

        /// <summary>The map objective's standout share: <c>52% of Immortal damage</c>. Null for none.</summary>
        public string Objective { get; init; }

        /// <summary>
        /// The player's mastery tier on the hero, from the replay (#603): 3 is hero level 50, 4 is
        /// 75 and 5 is 100 or more. 0 when lower or unknown.
        /// </summary>
        public int MasteryTier { get; init; }

        /// <summary>
        /// The player's Storm League games on the hero, from their Heroes Profile record, when
        /// there are enough to call them a main (<c>PlayerStories:MainMinCareerGames</c>); else 0.
        /// </summary>
        public int CareerGames { get; init; }

        /// <summary>The hero is most of the player's recent games (<c>PlayerStories:OneTrickMinShare</c>).</summary>
        public bool OneTrick { get; init; }

        /// <summary><c>100+</c>, <c>75+</c> or <c>50+</c>: the hero level the mastery tier proves.</summary>
        public string HeroLevel =>
            MasteryTier switch
            {
                >= 5 => "100+",
                4 => "75+",
                3 => "50+",
                _ => null,
            };

        /// <summary>Kills/deaths/assists as the score screen writes them: <c>12/0/9</c>.</summary>
        public string Score => $"{Kills}/{Deaths}/{Assists}";

        public int Takedowns => Kills + Assists;

        public double Ratio => (double)Takedowns / Math.Max(1, Deaths);

        public bool DeathlessCarry =>
            HasScore && Deaths == 0 && Kills >= Settings.DeathlessCarryKills;

        public bool Dominant =>
            HasScore && Kills >= Settings.DominantKills && Deaths <= Settings.DominantMaxDeaths;

        public bool Deathless =>
            HasScore && Deaths == 0 && Takedowns >= Settings.DeathlessTakedowns;

        public bool ManyKills => HasScore && Kills >= Settings.ManyKills;

        public bool ManyAssists =>
            HasScore && Assists >= Settings.ManyAssists && Deaths <= Settings.ManyAssistsMaxDeaths;

        public bool HeavyDamage => HasScore && DamageShare >= Settings.DamageShare;

        public bool Strong =>
            HasScore && Takedowns >= Settings.StrongTakedowns && Ratio >= Settings.StrongRatio;

        /// <summary><c>38%</c>, rounded down so a title never claims more than the score screen holds.</summary>
        public string DamagePercent =>
            ((int)Math.Floor(DamageShare * 100)).ToString(CultureInfo.InvariantCulture) + "%";

        /// <summary><c>1 death</c>, <c>0 deaths</c>.</summary>
        public string DeathCount => Deaths == 1 ? "1 death" : $"{Deaths} deaths";

        /// <summary>The feat with a capital first letter, to start a title part: <c>A hat trick</c>.</summary>
        public string FeatLead =>
            string.IsNullOrEmpty(Feat) ? Feat : char.ToUpperInvariant(Feat[0]) + Feat.Substring(1);
    }

    /// <summary>
    /// One wording. <see cref="Tier"/> 0 is the strongest fact. <see cref="Text"/> takes the facts
    /// and the name to write: the hero with its build, or the hero alone.
    /// </summary>
    public sealed class Line
    {
        public Line(int tier, Func<Facts, bool> when, Func<Facts, string, string> text)
        {
            Tier = tier;
            When = when;
            Text = text;
        }

        public int Tier { get; }

        public Func<Facts, bool> When { get; }

        public Func<Facts, string, string> Text { get; }
    }

    public const int PentakillTier = 0;
    public const int DeathlessCarryTier = 1;
    public const int DominantTier = 2;
    public const int TripleKillTier = 3;
    public const int MvpTier = 4;
    public const int FeatTier = 5;
    public const int DeathlessTier = 6;
    public const int KillsTier = 7;
    public const int AssistsTier = 8;
    public const int DamageTier = 9;
    public const int StrongTier = 10;
    public const int PlainTier = 11;
    public const int BareTier = 12;

    /// <summary>A wording about the player's expertise: it joins whichever tier is strongest (#607).</summary>
    public const int ExpertTier = -1;

    public static readonly IReadOnlyList<Line> Lines = BuildLines();

    private static List<Line> BuildLines()
    {
        var lines = new List<Line>();
        void Add(int tier, Func<Facts, bool> when, params Func<Facts, string, string>[] texts)
        {
            foreach (Func<Facts, string, string> text in texts)
            {
                lines.Add(new Line(tier, when, text));
            }
        }

        // The player's own pentakill: the announcer calls five a Mega Kill.
        Add(
            PentakillTier,
            f => f.HasScore && f.Pentakills > 0,
            (f, n) => $"{n} PENTAKILL game: {f.Score}",
            (f, n) => $"Pentakill {n}: {f.Score}",
            (f, n) => $"{n} gets the pentakill: {f.Score}",
            (f, n) => $"Five down for {n}: pentakill game, {f.Score}",
            (f, n) => $"{n} lands a pentakill: {f.Score}",
            (f, n) => $"MEGA KILL! {n} pentakill game, {f.Score}",
            (f, n) => $"The pentakill game: {n}, {f.Score}",
            (f, n) => $"{n} takes all five: pentakill, {f.Score}"
        );

        // No deaths and many kills.
        Add(
            DeathlessCarryTier,
            f => f.DeathlessCarry,
            (f, n) => $"Unkillable {n}: {f.Score}",
            (f, n) => $"Deathless {n} dominates: {f.Score}",
            (f, n) => $"{n} can't be killed: {f.Score}",
            (f, n) => $"Flawless {n}: {f.Score}",
            (f, n) => $"Untouchable {n}: {f.Score}",
            (f, n) => $"{n} runs the game deathless: {f.Score}",
            (f, n) => $"Zero deaths, {f.Kills} kills: {n}",
            (f, n) => $"{n} dominates without dying: {f.Score}",
            (f, n) => $"Nobody kills this {n}: {f.Score}",
            (f, n) => $"{n} takes over and never dies: {f.Score}",
            (f, n) => $"{f.Kills} kills, no deaths: {n} dominates",
            (f, n) => $"{n} goes deathless: {f.Score}"
        );
        Add(
            DeathlessCarryTier,
            f => f.DeathlessCarry && f.Mvp,
            (f, n) => $"Deathless MVP {n}: {f.Score}",
            (f, n) => $"Unkillable MVP {n}: {f.Score}",
            (f, n) => $"MVP {n} never dies: {f.Score}"
        );

        // Many kills and at most one death.
        Add(
            DominantTier,
            f => f.Dominant,
            (f, n) => $"{n} dominates: {f.Score}",
            (f, n) => $"{n} takes over: {f.Score}",
            (f, n) => $"{n} on a rampage: {f.Score}",
            (f, n) => $"Unstoppable {n}: {f.Score}",
            (f, n) => $"{n} runs riot: {f.Score}",
            (f, n) => $"{n} goes off: {f.Score}",
            (f, n) => $"{n} pops off: {f.Score}",
            (f, n) => $"Dominant {n}: {f.Score}",
            (f, n) => $"{n} in total control: {f.Score}",
            (f, n) => $"{f.Kills} kills, {f.DeathCount}: {n} dominates",
            (f, n) => $"{n} owns the lobby: {f.Score}",
            (f, n) => $"Monster game from {n}: {f.Score}"
        );
        Add(
            DominantTier,
            f => f.Dominant && f.Mvp,
            (f, n) => $"MVP {n} dominates: {f.Score}",
            (f, n) => $"Dominant MVP {n}: {f.Score}"
        );

        // Repeated triple kills (one alone is never titled, #512).
        Add(
            TripleKillTier,
            f => f.HasScore && f.TripleKills > 1,
            (f, n) => $"{n} lands {f.TripleKills} triple kills: {f.Score}",
            (f, n) => $"{f.TripleKills} triple kills for {n}: {f.Score}",
            (f, n) => $"{n} with {f.TripleKills} triple kills: {f.Score}",
            (f, n) => $"Triple kill, again: {n} lands {f.TripleKills}, {f.Score}",
            (f, n) => $"{n} keeps landing triple kills: {f.TripleKills} of them"
        );

        // The game's own MVP award.
        Add(
            MvpTier,
            f => f.HasScore && f.Mvp,
            (f, n) => $"MVP {n}: {f.Score}",
            (f, n) => $"{n} earns MVP: {f.Score}",
            (f, n) => $"MVP game from {n}: {f.Score}",
            (f, n) => $"MVP performance: {n}, {f.Score}",
            (f, n) => $"{n} takes MVP: {f.Score}",
            (f, n) => $"The MVP: {n}, {f.Score}",
            (f, n) => $"{n}, the game's MVP: {f.Score}",
            (f, n) => $"{n} with the MVP game: {f.Score}",
            (f, n) => $"Match MVP {n}: {f.Score}",
            (f, n) => $"How to earn MVP on {n}: {f.Score}"
        );

        // A standout award with its count, or the map objective's standout.
        Add(
            FeatTier,
            f => f.HasScore && !string.IsNullOrWhiteSpace(f.Feat),
            (f, n) => $"{n} with {f.Feat}: {f.Score}",
            (f, n) => $"{f.FeatLead} for {n}: {f.Score}",
            (f, n) => $"{n}: {f.Feat}, {f.Score}",
            (f, n) => $"{f.FeatLead}: {n}, {f.Score}"
        );
        Add(
            FeatTier,
            f => f.HasScore && !string.IsNullOrWhiteSpace(f.Objective),
            (f, n) => $"{n} owns the objective: {f.Objective}",
            (f, n) => $"{n} with {f.Objective}",
            (f, n) => $"{f.Objective}: {n}, {f.Score}",
            (f, n) => $"Objective monster {n}: {f.Objective}"
        );

        // No deaths, with fewer kills than a carry.
        Add(
            DeathlessTier,
            f => f.Deathless,
            (f, n) => $"Deathless {n}: {f.Score}",
            (f, n) => $"{n} never dies: {f.Score}",
            (f, n) => $"No deaths for {n}: {f.Score}",
            (f, n) => $"{n} stays alive all game: {f.Score}",
            (f, n) => $"Zero deaths: {n}, {f.Score}",
            (f, n) => $"{n} without a single death: {f.Score}",
            (f, n) => $"Can't catch this {n}: {f.Score}",
            (f, n) => $"Untouched {n}: {f.Score}",
            (f, n) => $"{n} refuses to die: {f.Score}",
            (f, n) => $"A clean sheet for {n}: {f.Score}"
        );

        // Many kills.
        Add(
            KillsTier,
            f => f.ManyKills,
            (f, n) => $"{n} racks up {f.Kills} kills: {f.Score}",
            (f, n) => $"{f.Kills}-kill {n}: {f.Score}",
            (f, n) => $"{f.Kills} kills for {n}: {f.Score}",
            (f, n) => $"{n} on the hunt: {f.Score}",
            (f, n) => $"{n} feasts: {f.Score}",
            (f, n) => $"{n} piles up {f.Kills} kills",
            (f, n) => $"Kill after kill for {n}: {f.Score}",
            (f, n) => $"{n} collects {f.Kills} kills: {f.Score}"
        );

        // Many assists and few deaths: the tanks' and healers' good games.
        Add(
            AssistsTier,
            f => f.ManyAssists,
            (f, n) => $"{n} in every fight: {f.Score}",
            (f, n) => $"{f.Assists} assists: {n} is everywhere",
            (f, n) => $"{n} has a hand in {f.Takedowns} kills: {f.Score}",
            (f, n) => $"{n} everywhere at once: {f.Score}",
            (f, n) => $"{f.Takedowns} takedowns for {n}: {f.Score}",
            (f, n) => $"Team player {n}: {f.Score}",
            (f, n) => $"{n} holds the team together: {f.Score}",
            (f, n) => $"Always there: {n}, {f.Score}"
        );

        // A large share of the team's hero damage.
        Add(
            DamageTier,
            f => f.HeavyDamage,
            (f, n) => $"{n} deals {f.DamagePercent} of the team's hero damage",
            (f, n) => $"{f.DamagePercent} of the team's damage: {n}, {f.Score}",
            (f, n) => $"Damage machine {n}: {f.Score}",
            (f, n) => $"{n} pours on the damage: {f.Score}",
            (f, n) => $"{n} tops the damage: {f.DamagePercent} of the team's",
            (f, n) => $"{n} carries the damage: {f.Score}"
        );

        // A good ratio of kills and assists to deaths.
        Add(
            StrongTier,
            f => f.Strong,
            (f, n) => $"{n} in control: {f.Score}",
            (f, n) => $"Clean {n} game: {f.Score}",
            (f, n) => $"{n} clinic: {f.Score}",
            (f, n) => $"{n} masterclass: {f.Score}",
            (f, n) => $"Strong {n} game: {f.Score}",
            (f, n) => $"{n} in command: {f.Score}",
            (f, n) => $"{n} shows how it's done: {f.Score}",
            (f, n) => $"Sharp {n}: {f.Score}",
            (f, n) => $"Textbook {n}: {f.Score}",
            (f, n) => $"{n} in fine form: {f.Score}",
            (f, n) => $"Smooth {n} game: {f.Score}",
            (f, n) => $"{n} makes it look easy: {f.Score}"
        );

        // Any game with a score.
        Add(
            PlainTier,
            f => f.HasScore,
            (f, n) => $"{n} {f.Score}",
            (f, n) => $"{n}: {f.Score}",
            (f, n) => $"{n} in action: {f.Score}",
            (f, n) => $"A game of {n}: {f.Score}",
            (f, n) => $"{n} from start to finish: {f.Score}",
            (f, n) => $"Watch {n}: {f.Score}",
            (f, n) => $"{n} all game long: {f.Score}",
            (f, n) => $"Every minute of {n}: {f.Score}"
        );

        // How much the player has played the hero. The hero level is the replay's own; the games
        // and the one-trick are the player's Heroes Profile history from before the match.
        Add(
            ExpertTier,
            f => f.HasScore && f.HeroLevel != null,
            (f, n) => $"Level {f.HeroLevel} {n}: {f.Score}",
            (f, n) => $"Hero level {f.HeroLevel} {n}: {f.Score}",
            (f, n) => $"{n} at hero level {f.HeroLevel}: {f.Score}",
            (f, n) => $"A level {f.HeroLevel} {n} at work: {f.Score}",
            (f, n) => $"What a level {f.HeroLevel} {n} looks like: {f.Score}",
            (f, n) => $"Veteran {n}, hero level {f.HeroLevel}: {f.Score}"
        );
        Add(
            ExpertTier,
            f => f.HasScore && f.CareerGames > 0,
            (f, n) => $"{f.CareerGames}-game {n} main: {f.Score}",
            (f, n) => $"{f.CareerGames} games of {n}: {f.Score}",
            (f, n) => $"{n} specialist, {f.CareerGames} games in: {f.Score}",
            (f, n) => $"{f.CareerGames} games deep on {n}: {f.Score}"
        );
        Add(
            ExpertTier,
            f => f.HasScore && f.OneTrick,
            (f, n) => $"{n} one-trick: {f.Score}",
            (f, n) => $"The {n} one-trick: {f.Score}",
            (f, n) => $"{n} or nothing: {f.Score}"
        );

        Add(BareTier, _ => true, (_, n) => n);
        return lines;
    }
}
