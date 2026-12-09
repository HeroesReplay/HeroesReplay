using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HeroesReplay.Core.YouTube.Metadata;

/// <summary>
/// The title of a hero gameplay video (#601), where the camera follows one hero for the whole
/// match (the cycle's focus pick, #433, or a viewer request that named a player):
/// <c>Li-Ming gameplay - Unkillable Teleport: 12/0/9 - [new skin] - Alterac Pass - Storm League -
/// Diamond - [draft note] - ReplayId</c>. The title opens with the hero's name, so no wording
/// names the hero again.
/// <para>
/// The hook is picked from <see cref="Lines"/>. Lines have tiers: the strongest fact the player's
/// score screen proves wins (<see cref="Facts"/>), and among that tier's lines the replay id picks
/// one, so the same replay always gets the same title while the channel does not repeat one
/// wording. No line says who won, and none claims more than its fact: "Unkillable" needs no
/// deaths, "dominates" needs many kills and at most one death.
/// </para>
/// <para>
/// A significant guide build is named in the wording (<c>Unkillable Teleport</c>). Over the limit the
/// draft note goes first, then the mode while a rank stays; then another wording of the same
/// fact, then the build, then a weaker fact's wording, then the skin, and last the score and the
/// rank.
/// </para>
/// </summary>
public static class HeroGameplayTitle
{
    /// <summary>
    /// The kind of video: the playlist, the tag and the views report's name for it. The title and
    /// the description name the hero instead (<see cref="Lead"/>).
    /// </summary>
    public const string Mode = "Hero gameplay";

    /// <summary>The title's first part, and the video tag people search by: <c>Li-Ming gameplay</c>.</summary>
    public static string Lead(string hero) => hero.Trim() + " gameplay";

    /// <summary>The video tag people search by: <c>Li-Ming gameplay</c>.</summary>
    public static string Tag(string hero) => Lead(hero);

    /// <summary>
    /// The build's short name from its label (<c>Teleport</c> from <c>Teleport Li-Ming</c>), or
    /// null when the label is the hero alone or names no build.
    /// </summary>
    internal static string BuildOf(string label, string hero)
    {
        if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(hero))
        {
            return null;
        }

        string text = label.Trim();
        string suffix = " " + hero.Trim();
        return text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? text.Substring(0, text.Length - suffix.Length).Trim() is { Length: > 0 } build
                ? build
                : null
            : null;
    }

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
        string lead = Lead(hero);
        string build = BuildOf(facts.Label, hero);
        string[] builds = build == null ? new string[] { null } : new[] { build, null };
        (IReadOnlyList<Line> pool, IReadOnlyList<Line> weaker) = Order(facts, replayId);

        // A new skin is rare, so a title keeps it while any wording with the score fits beside
        // it. Then, without the skin: the strongest fact's wordings, with the build and then
        // without it, and the weaker facts' after them.
        bool hasSkin = !string.IsNullOrWhiteSpace(skin);
        foreach (bool keepSkin in hasSkin ? new[] { true, false } : new[] { false })
        {
            foreach (IReadOnlyList<Line> lines in new[] { pool, weaker })
            {
                foreach (string name in builds)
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
                                lead,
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
                Join(lead, map, mode, rank, replayId),
                Join(lead, map, mode, replayId),
                Join(lead, map, replayId),
                Join(lead, replayId),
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
        string lead,
        string hook,
        string skin,
        string map,
        string mode,
        string rank,
        string draft,
        string replayId
    )
    {
        yield return Join(lead, hook, skin, map, mode, rank, draft, replayId);
        yield return Join(lead, hook, skin, map, mode, rank, replayId);
        if (!string.IsNullOrWhiteSpace(rank))
        {
            yield return Join(lead, hook, skin, map, rank, replayId);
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
    /// and the build's short name (<c>Teleport</c>), or null to write it without a build. The title
    /// already opens with the hero, so a wording never names the hero.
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

    /// <summary><c>Teleport </c> before a noun, or nothing without a build.</summary>
    private static string Pre(string build) => build == null ? string.Empty : build + " ";

    /// <summary><c> Teleport</c> after a word, or nothing without a build.</summary>
    private static string Post(string build) => build == null ? string.Empty : " " + build;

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
            (f, b) => $"{Pre(b)}PENTAKILL game: {f.Score}",
            (f, b) => $"Pentakill{Post(b)}: {f.Score}",
            (f, b) => $"Gets the pentakill: {f.Score}",
            (f, b) => $"Five down: pentakill game, {f.Score}",
            (f, b) => $"Lands a pentakill: {f.Score}",
            (f, b) => $"MEGA KILL! {Pre(b)}pentakill game, {f.Score}",
            (f, b) => $"The pentakill game: {f.Score}",
            (f, b) => $"Takes all five: pentakill, {f.Score}"
        );

        // No deaths and many kills.
        Add(
            DeathlessCarryTier,
            f => f.DeathlessCarry,
            (f, b) => $"Unkillable{Post(b)}: {f.Score}",
            (f, b) => $"Deathless and dominant: {f.Score}",
            (f, b) => $"Can't be killed: {f.Score}",
            (f, b) => $"Flawless{Post(b)}: {f.Score}",
            (f, b) => $"Untouchable{Post(b)}: {f.Score}",
            (f, b) => $"Runs the game deathless: {f.Score}",
            (f, b) => $"Zero deaths, {f.Kills} kills",
            (f, b) => $"Dominates without dying: {f.Score}",
            (f, b) => $"Nobody gets the kill: {f.Score}",
            (f, b) => $"Takes over and never dies: {f.Score}",
            (f, b) => $"{f.Kills} kills, no deaths: total domination",
            (f, b) => $"Goes deathless: {f.Score}"
        );
        Add(
            DeathlessCarryTier,
            f => f.DeathlessCarry && f.Mvp,
            (f, b) => $"Deathless {Pre(b)}MVP: {f.Score}",
            (f, b) => $"Unkillable {Pre(b)}MVP: {f.Score}",
            (f, b) => $"MVP who never dies: {f.Score}"
        );

        // Many kills and at most one death.
        Add(
            DominantTier,
            f => f.Dominant,
            (f, b) => $"Dominates: {f.Score}",
            (f, b) => $"Takes over: {f.Score}",
            (f, b) => $"On a rampage: {f.Score}",
            (f, b) => $"Unstoppable{Post(b)}: {f.Score}",
            (f, b) => $"Runs riot: {f.Score}",
            (f, b) => $"Goes off: {f.Score}",
            (f, b) => $"Pops off: {f.Score}",
            (f, b) => $"Dominant {Pre(b)}game: {f.Score}",
            (f, b) => $"In total control: {f.Score}",
            (f, b) => $"{f.Kills} kills, {f.DeathCount}: dominates",
            (f, b) => $"Owns the lobby: {f.Score}",
            (f, b) => $"Monster {Pre(b)}game: {f.Score}"
        );
        Add(
            DominantTier,
            f => f.Dominant && f.Mvp,
            (f, b) => $"The MVP dominates: {f.Score}",
            (f, b) => $"Dominant {Pre(b)}MVP: {f.Score}"
        );

        // Repeated triple kills (one alone is never titled, #512).
        Add(
            TripleKillTier,
            f => f.HasScore && f.TripleKills > 1,
            (f, b) => $"Lands {f.TripleKills} triple kills: {f.Score}",
            (f, b) => $"{f.TripleKills} triple kills in one game: {f.Score}",
            (f, b) => $"Triple kill after triple kill: {f.Score}",
            (f, b) => $"Triple kill, again: {f.TripleKills} of them, {f.Score}",
            (f, b) => $"Keeps landing triple kills: {f.TripleKills} of them"
        );

        // The game's own MVP award.
        Add(
            MvpTier,
            f => f.HasScore && f.Mvp,
            (f, b) => $"{Pre(b)}MVP: {f.Score}",
            (f, b) => $"Earns MVP: {f.Score}",
            (f, b) => $"MVP game: {f.Score}",
            (f, b) => $"MVP performance: {f.Score}",
            (f, b) => $"Takes MVP: {f.Score}",
            (f, b) => $"The MVP: {f.Score}",
            (f, b) => $"The game's MVP: {f.Score}",
            (f, b) => $"The {Pre(b)}MVP game: {f.Score}",
            (f, b) => $"Match MVP: {f.Score}",
            (f, b) => $"How to earn MVP: {f.Score}"
        );

        // A standout award with its count, or the map objective's standout.
        Add(
            FeatTier,
            f => f.HasScore && !string.IsNullOrWhiteSpace(f.Feat),
            (f, b) => $"With {f.Feat}: {f.Score}",
            (f, b) => $"{f.FeatLead}: {f.Score}",
            (f, b) => $"{f.FeatLead} in one game: {f.Score}",
            (f, b) => $"Earns {f.Feat}: {f.Score}"
        );
        Add(
            FeatTier,
            f => f.HasScore && !string.IsNullOrWhiteSpace(f.Objective),
            (f, b) => $"Owns the objective: {f.Objective}",
            (f, b) => $"With {f.Objective}",
            (f, b) => $"{f.Objective}: {f.Score}",
            (f, b) => $"Objective monster: {f.Objective}"
        );

        // No deaths, with fewer kills than a carry.
        Add(
            DeathlessTier,
            f => f.Deathless,
            (f, b) => $"Deathless{Post(b)}: {f.Score}",
            (f, b) => $"Never dies: {f.Score}",
            (f, b) => $"No deaths: {f.Score}",
            (f, b) => $"Stays alive all game: {f.Score}",
            (f, b) => $"Zero deaths all game: {f.Score}",
            (f, b) => $"Without a single death: {f.Score}",
            (f, b) => $"Can't be caught: {f.Score}",
            (f, b) => $"Untouched{Post(b)}: {f.Score}",
            (f, b) => $"Refuses to die: {f.Score}",
            (f, b) => $"A clean sheet: {f.Score}"
        );

        // Many kills.
        Add(
            KillsTier,
            f => f.ManyKills,
            (f, b) => $"Racks up {f.Kills} kills: {f.Score}",
            (f, b) => $"{f.Kills}-kill {Pre(b)}game: {f.Score}",
            (f, b) => $"{f.Kills} kills: {f.Score}",
            (f, b) => $"On the hunt: {f.Score}",
            (f, b) => $"Feasts: {f.Score}",
            (f, b) => $"Piles up {f.Kills} kills",
            (f, b) => $"Kill after kill: {f.Score}",
            (f, b) => $"Collects {f.Kills} kills: {f.Score}"
        );

        // Many assists and few deaths: the tanks' and healers' good games.
        Add(
            AssistsTier,
            f => f.ManyAssists,
            (f, b) => $"In every fight: {f.Score}",
            (f, b) => $"{f.Assists} assists: always in the fight",
            (f, b) => $"A hand in {f.Takedowns} kills: {f.Score}",
            (f, b) => $"Everywhere at once: {f.Score}",
            (f, b) => $"{f.Takedowns} takedowns: {f.Score}",
            (f, b) => $"Team player: {f.Score}",
            (f, b) => $"Holds the team together: {f.Score}",
            (f, b) => $"Always there: {f.Score}"
        );

        // A large share of the team's hero damage.
        Add(
            DamageTier,
            f => f.HeavyDamage,
            (f, b) => $"Deals {f.DamagePercent} of the team's hero damage",
            (f, b) => $"{f.DamagePercent} of the team's damage: {f.Score}",
            (f, b) => $"Damage machine{Post(b)}: {f.Score}",
            (f, b) => $"Pours on the damage: {f.Score}",
            (f, b) => $"Tops the damage: {f.DamagePercent} of the team's",
            (f, b) => $"Carries the damage: {f.Score}"
        );

        // A good ratio of kills and assists to deaths.
        Add(
            StrongTier,
            f => f.Strong,
            (f, b) => $"In control: {f.Score}",
            (f, b) => $"Clean {Pre(b)}game: {f.Score}",
            (f, b) => $"A {Pre(b)}clinic: {f.Score}",
            (f, b) => $"A {Pre(b)}masterclass: {f.Score}",
            (f, b) => $"Strong {Pre(b)}game: {f.Score}",
            (f, b) => $"In command: {f.Score}",
            (f, b) => $"Shows how it's done: {f.Score}",
            (f, b) => $"Sharp{Post(b)}: {f.Score}",
            (f, b) => $"Textbook {Pre(b)}game: {f.Score}",
            (f, b) => $"In fine form: {f.Score}",
            (f, b) => $"Smooth {Pre(b)}game: {f.Score}",
            (f, b) => $"Makes it look easy: {f.Score}"
        );

        // Any game with a score.
        Add(
            PlainTier,
            f => f.HasScore,
            (f, b) => b == null ? f.Score : $"{b} build: {f.Score}",
            (f, b) => $"In action: {f.Score}",
            (f, b) => $"Start to finish: {f.Score}",
            (f, b) => $"Watch and learn: {f.Score}",
            (f, b) => $"All game long: {f.Score}",
            (f, b) => $"Every minute: {f.Score}",
            (f, b) => $"The whole match: {f.Score}",
            (f, b) => $"One game, one hero: {f.Score}"
        );

        // How much the player has played the hero. The hero level is the replay's own; the games
        // and the one-trick are the player's Heroes Profile history from before the match.
        Add(
            ExpertTier,
            f => f.HasScore && f.HeroLevel != null,
            (f, b) => $"Level {f.HeroLevel}: {f.Score}",
            (f, b) => $"Hero level {f.HeroLevel}{Post(b)}: {f.Score}",
            (f, b) => $"At hero level {f.HeroLevel}: {f.Score}",
            (f, b) => $"A level {f.HeroLevel} player at work: {f.Score}",
            (f, b) => $"What level {f.HeroLevel} looks like: {f.Score}",
            (f, b) => $"Veteran, hero level {f.HeroLevel}: {f.Score}"
        );
        Add(
            ExpertTier,
            f => f.HasScore && f.CareerGames > 0,
            (f, b) => $"{f.CareerGames}-game main: {f.Score}",
            (f, b) => $"{f.CareerGames} games in: {f.Score}",
            (f, b) => $"Specialist, {f.CareerGames} games in: {f.Score}",
            (f, b) => $"{f.CareerGames} games deep: {f.Score}"
        );
        Add(
            ExpertTier,
            f => f.HasScore && f.OneTrick,
            (f, b) => $"One-trick: {f.Score}",
            (f, b) => $"The one-trick: {f.Score}",
            (f, b) => $"Plays nothing else: {f.Score}"
        );

        // No score: the build alone, else the title is the hero's gameplay with the map.
        Add(BareTier, _ => true, (_, b) => b == null ? null : b + " build");
        return lines;
    }
}
