using System.Runtime.CompilerServices;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;

namespace Sts2.SeedFinder.Core;

/// <summary>
/// Totals that one route has to reach: at least N elites, at least G gold for one player, or both
/// on the same route. Also asked of the route <see cref="RunSearch"/> finds, when items are wanted too.
///
/// Elites depend on the map alone. A ? room never turns into one under the supported rules, so the
/// most a route can meet is a longest path, and what is still ahead of a room never depends on how
/// it was reached.
///
/// Gold needs the rewards stream. Every fight and chest takes its gold off the player's own stream,
/// and how many draws a fight costs depends on its potion roll, so two routes to the same room can
/// pay differently from there on. The walk keeps every distinct state per room, and for each state
/// only the routes that nothing else beats on both gold and elites.
/// </summary>
public static class RouteGoals
{
    public const int MostElites = 20;
    public const int MostGold = 5000;

    public static readonly string[] Coverage =
    [
        "One connected route through the acts searched has to reach every total asked for, together with any cards, relics or potions also wanted.",
        "Elites are counted from the map. A ? room never turns into an elite under the supported rules, so elites behind ? rooms are not missed.",
        "Gold is everything one player has received by that point of the route, before spending any: the starting 99, Golden Pearl, Cursed Pearl or Silken Tress from Neow, and the predicted gold from every fight and chest. The final act's boss pays nothing.",
        "Not counted: gold from events, Old Coin unless the route needs it, gold-making relics, cards and potions, or gold stolen and not won back. After an event room, or an Ancient with no neutral relic, later rewards can shift, so each fight and chest from there counts only the least it can pay. The total is then a guaranteed minimum.",
        "Not covered: free map travel, relics that redraw a map, quest cards, or whether you survive the fights on the way.",
    ];

    public static bool Wanted(SearchCriteria c) => c.EliteCount > 0 || c.GoldTotal > 0;

    private static bool KeepsMaps(RunModifier m) => m is not
        (RunModifier.Flight or RunModifier.BigGameHunter or RunModifier.DeadlyEvents or RunModifier.Vintage);

    public static void Validate(SearchCriteria c)
    {
        if (!Wanted(c)) return;
        if (c.EliteCount < 0 || c.EliteCount > MostElites)
            throw new ArgumentException($"Elites on one route must be between 1 and {MostElites}.");
        if (c.GoldTotal < 0 || c.GoldTotal > MostGold)
            throw new ArgumentException($"Gold total must be between 1 and {MostGold:N0}.");
        if (c.RunSearchThroughAct is < 1 or > 3) throw new ArgumentException("Routes must end at Act 1, 2 or 3.");
        if (c.ChestStreak > 0 || c.ChestTotal > 0)
            throw new ArgumentException("Elite count and gold total cannot be combined with chests in a row or in total yet, because they would not be checked on the same route. Remove one of them.");
        foreach (var bad in c.Modifiers.Where(m => !KeepsMaps(m)))
            throw new ArgumentException($"Elite count and gold total cannot be predicted with {RunModifiers.Display(bad)}, which changes the map, ? rooms or rewards.");
        if (c.GoldTotal == 0) return;
        if (c.GoldSlot < 0 || c.GoldSlot >= c.PlayerCount) throw new ArgumentException("Gold total must name a player in this lobby.");
        foreach (var bad in c.Modifiers.Where(m => !RunSearch.SupportsModifier(m)))
            throw new ArgumentException($"Gold total cannot be predicted with {RunModifiers.Display(bad)}. It supports only Draft, Insanity and Specialized.");
        if (c.ModifierRewardDraws() is null)
            throw new ArgumentException("Gold total cannot be predicted after a modifier with an unknown reward draw count.");
    }

    // ---- What is still ahead ----------------------------------------------------------------------

    /// <summary>The most any way on from each room could still add, the room itself not included.</summary>
    internal static Dictionary<MapPoint, int> Ahead(ActMap map, Func<MapPointType, int> worth)
    {
        var ahead = new Dictionary<MapPoint, int>();
        int From(MapPoint point)
        {
            if (ahead.TryGetValue(point, out int known)) return known;
            int best = 0;
            foreach (var child in point.Children) best = Math.Max(best, From(child) + worth(child.PointType));
            return ahead[point] = best;
        }
        From(map.StartingMapPoint);
        return ahead;
    }

    internal static int[] Later(ActMap[] maps, Dictionary<MapPoint, int>[] ahead)
    {
        var later = new int[maps.Length];
        for (int act = maps.Length - 2; act >= 0; act--) later[act] = later[act + 1] + ahead[act + 1][maps[act + 1].StartingMapPoint];
        return later;
    }

    private static int IsElite(MapPointType type) => type == MapPointType.Elite ? 1 : 0;
    internal static Dictionary<MapPoint, int>[] ElitesAhead(ActMap[] maps) => maps.Select(m => Ahead(m, IsElite)).ToArray();

    private static ActMap[] Maps(ulong seed, SearchCriteria c)
    {
        var acts = RunGenerator.SelectActs(c.Rules, seed, c.Unlocks, c.IsMultiplayer);
        return Enumerable.Range(0, c.RunSearchThroughAct).Select(act => ActMap.Generate(c.Rules, seed, act, acts[act],
            c.IsMultiplayer, c.Ascension, act == 2 && c.Ascension >= 10)).ToArray();
    }

    /// <summary>The most elites one route can meet on this seed, through the acts searched.</summary>
    public static int MostElitesOn(ulong seed, SearchCriteria c) =>
        Maps(seed, c).Sum(m => Ahead(m, IsElite)[m.StartingMapPoint]);

    // ---- The gold stream --------------------------------------------------------------------------

    /// <summary>
    /// One player's rewards stream read by position, so a route only has to remember how many draws
    /// it has made. Every draw takes one step whatever it is asked for, so a copy of the stream per
    /// kind of question stays in step with the real one.
    /// </summary>
    private sealed class Stream(ulong seed, int slot, int ascension)
    {
        private sealed class Lane(Rng rng, Func<Rng, float> read)
        {
            private readonly List<float> _values = [];
            public float this[int draw]
            {
                get { while (_values.Count <= draw) _values.Add(read(rng)); return _values[draw]; }
            }
        }
        private static int Less(int gold, int ascension) => ascension >= 3 ? (int)(gold * .75) : gold;
        private Rng Start() => CardRewardGenerator.RewardsRng(seed, slot);
        private Lane? _roll, _monster, _elite, _chest;
        public float Roll(int draw) => (_roll ??= new(Start(), r => r.NextFloat()))[draw];
        public int Gold(MapPointType room, int draw) => room switch
        {
            MapPointType.Monster => (int)(_monster ??= new(Start(), r => r.NextInt(Less(10, ascension), Less(20, ascension) + 1)))[draw],
            MapPointType.Elite => (int)(_elite ??= new(Start(), r => r.NextInt(Less(35, ascension), Less(45, ascension) + 1)))[draw],
            MapPointType.Treasure => (int)(_chest ??= new(Start(), r => ChestGold(r, ascension)))[draw],
            _ => Less(100, ascension),
        };
        public static int Least(MapPointType room, int ascension) => room switch
        {
            MapPointType.Monster => Less(10, ascension),
            MapPointType.Elite => Less(35, ascension),
            MapPointType.Treasure => Less(42, ascension),
            _ => Less(100, ascension),
        };
        public static int Most(MapPointType room, int ascension) => room switch
        {
            MapPointType.Monster => Less(20, ascension),
            MapPointType.Elite => Less(45, ascension),
            MapPointType.Treasure or MapPointType.Unknown => Less(52, ascension),
            MapPointType.Boss => Less(100, ascension),
            _ => 0,
        };
    }

    /// <summary><c>OneOffSynchronizer.DoTreasureRoomRewards</c>: each player's own gold from a chest, one draw.</summary>
    internal static int ChestGold(Rng rewards, int ascension)
    {
        int gold = rewards.NextInt(42, 53);
        return ascension >= 3 ? (int)(gold * .75) : gold;
    }

    /// <summary>Stands in for the number of draws once something unpredictable may have used the stream.</summary>
    private const int Unsure = -1;

    /// <param name="Draws">Rewards draws made so far, or <see cref="Unsure"/>.</param>
    private sealed record Node(int Act, MapPoint Point, MapPointType? Room, int Draws, float Odds, UnknownRoomState Unknown,
        bool AfterShop, int Gold, int Elites, Node? Previous);

    private readonly record struct NodeKey(MapPoint Point, int Draws, int Odds, int Visited, int Monster, int Treasure, int Shop, bool AfterShop);
    private static NodeKey KeyOf(Node n) => new(n.Point, n.Draws, BitConverter.SingleToInt32Bits(n.Odds), n.Unknown.Visited,
        BitConverter.SingleToInt32Bits(n.Unknown.Monster), BitConverter.SingleToInt32Bits(n.Unknown.Treasure),
        BitConverter.SingleToInt32Bits(n.Unknown.Shop), n.AfterShop);

    /// <summary>What the rest of a run is walked from, and what has been collected on the way there.</summary>
    internal sealed record Start(int Act, MapPoint Point, int Draws, float Odds, UnknownRoomState Unknown, bool AfterShop, int Gold, int Elites);

    /// <summary>
    /// Walks on from a room until every total is met. Null when no route gets there. The route that
    /// comes back starts with the room after <paramref name="start"/>.
    /// </summary>
    private static Node? Walk(ulong seed, SearchCriteria c, ActMap[] maps, Start start, Func<int, bool> ancientAllows,
        bool unknownRooms, CancellationToken ct)
    {
        var elites = ElitesAhead(maps);
        var laterElites = Later(maps, elites);
        bool Met(Node n) => n.Gold >= c.GoldTotal && n.Elites + elites[n.Act][n.Point] + laterElites[n.Act] >= c.EliteCount;
        var first = new Node(start.Act, start.Point, null, start.Draws, start.Odds, start.Unknown, start.AfterShop, start.Gold, start.Elites, null);
        if (first.Elites + elites[first.Act][first.Point] + laterElites[first.Act] < c.EliteCount) return null;
        if (Met(first)) return Finish(first);

        var gold = maps.Select((m, act) => Ahead(m, t => act == 2 && t == MapPointType.Boss ? 0 : Stream.Most(t, c.Ascension))).ToArray();
        var laterGold = Later(maps, gold);
        bool Hopeless(Node n) => n.Gold + gold[n.Act][n.Point] + laterGold[n.Act] < c.GoldTotal
            || n.Elites + elites[n.Act][n.Point] + laterElites[n.Act] < c.EliteCount;
        if (Hopeless(first)) return null;

        var stream = new Stream(seed, c.GoldSlot, c.Ascension);
        var layer = new List<Node> { first };
        while (layer.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var next = new Dictionary<NodeKey, List<Node>>();
            void Keep(Node n)
            {
                if (Hopeless(n)) return;
                if (!next.TryGetValue(KeyOf(n), out var same)) { next[KeyOf(n)] = [n]; return; }
                foreach (var other in same) if (other.Gold >= n.Gold && other.Elites >= n.Elites) return;
                same.RemoveAll(other => n.Gold >= other.Gold && n.Elites >= other.Elites);
                same.Add(n);
            }
            foreach (var node in layer)
            {
                if (node.Point.Children.Count == 0)
                {
                    // Past the act's last boss, if there is another act to go to.
                    int act = node.Act + 1;
                    if (act >= maps.Length) continue;
                    bool sure = node.Draws != Unsure && ancientAllows(act);
                    var unknown = node.Unknown.Clone(); unknown.EnterAct(act);
                    Keep(new(act, maps[act].StartingMapPoint, MapPointType.Ancient, sure ? node.Draws : Unsure, sure ? node.Odds : 0, unknown, false, node.Gold, node.Elites, node));
                    continue;
                }
                foreach (var child in node.Point.Children)
                {
                    var unknown = node.Unknown; MapPointType room = child.PointType;
                    if (room == MapPointType.Unknown)
                    {
                        if (!unknownRooms) continue;
                        unknown = unknown.Clone();
                        if (unknown.Roll(UnknownRoomState.ShopBlocked(node.AfterShop, child.Children), c.RunSearchFirstRun) is not { } became)
                        {
                            // An event. Whatever is chosen there, fights and chests keep their minimum pay.
                            Keep(new(node.Act, child, null, Unsure, 0, unknown, false, node.Gold, node.Elites, node));
                            continue;
                        }
                        room = became;
                    }
                    var step = Enter(node, child, room, unknown, stream, c);
                    if (Met(step)) return Finish(step);
                    Keep(step);
                }
            }
            layer = next.Values.SelectMany(n => n).ToList();
        }
        return null;

        // The gold is in. Any elites still wanted are a matter of following the map to them.
        Node Finish(Node n)
        {
            var unknown = n.Unknown.Clone();
            while (n.Elites < c.EliteCount)
            {
                if (n.Point.Children.Count == 0)
                {
                    unknown.EnterAct(n.Act + 1);
                    n = n with { Act = n.Act + 1, Point = maps[n.Act + 1].StartingMapPoint, Room = MapPointType.Ancient, AfterShop = false, Previous = n };
                    continue;
                }
                var child = n.Point.Children.MaxBy(p => elites[n.Act][p] + IsElite(p.PointType))!;
                MapPointType? room = child.PointType == MapPointType.Unknown
                    ? unknown.Roll(UnknownRoomState.ShopBlocked(n.AfterShop, child.Children), c.RunSearchFirstRun) : child.PointType;
                n = n with { Point = child, Room = room, AfterShop = room == MapPointType.Shop, Elites = n.Elites + IsElite(child.PointType), Previous = n };
            }
            return n;
        }
    }

    /// <summary>The same draws as <see cref="RouteRewardState.Visit"/>, for one player and without naming what they bring.</summary>
    private static Node Enter(Node from, MapPoint point, MapPointType room, UnknownRoomState unknown, Stream stream, SearchCriteria c)
    {
        int draws = from.Draws, gold = from.Gold; float odds = from.Odds;
        if (draws == Unsure)
        {
            if (room is MapPointType.Monster or MapPointType.Elite or MapPointType.Treasure || room == MapPointType.Boss && from.Act != 2)
                gold += Stream.Least(room, c.Ascension);
            return new(from.Act, point, room, Unsure, 0, unknown, room == MapPointType.Shop, gold, from.Elites + IsElite(room), from);
        }
        switch (room)
        {
            case MapPointType.Monster or MapPointType.Elite or MapPointType.Boss when !(room == MapPointType.Boss && from.Act == 2):
                bool potion = stream.Roll(draws) < odds + (room == MapPointType.Elite ? 0.125f : 0f);
                odds += potion ? -0.1f : 0.1f;
                gold += stream.Gold(room, draws + 1);
                draws += 2 + (potion ? 2 : 0) + 9 + (room == MapPointType.Elite ? 1 : 0);
                break;
            case MapPointType.Treasure:
                gold += stream.Gold(room, draws);
                draws++;
                break;
            case MapPointType.Shop:
                // Stocking reads this stream on main only: two per character card, one per colorless, two relic rarities.
                if (!c.Rules.MerchantOnShops) draws += MainShopDraws;
                break;
        }
        return new(from.Act, point, room, draws, odds, unknown, room == MapPointType.Shop, gold, from.Elites + IsElite(room), from);
    }
    private const int MainShopDraws = 14;

    // ---- Standalone -------------------------------------------------------------------------------

    /// <summary>What the gold player can take at Neow without spoiling the prediction, and what it does to it.</summary>
    private static IEnumerable<(int Draws, int Gold, NeowRelic? Pick, bool Curse)> Openings(ulong seed, SearchCriteria c)
    {
        int slot = c.GoldSlot;
        var priors = NeowRunPayload.PriorDraws(seed, c);
        if (c.Modifiers.Count > 0) { yield return (priors[slot], RouteGoldBudget.StartingGold, null, false); yield break; }
        string? pinned = c.NeowPicks.Where(p => p.Slot == slot).Select(p => p.RelicSlug).FirstOrDefault()
            ?? c.NeowCriteria.Where(n => n.HasPayload && n.Requirement != SlotRequirement.Any && n.ResolveSlots(c.PlayerCount).Contains(slot))
                .Select(n => n.Relic.Slug).FirstOrDefault();
        var offer = NeowGenerator.PredictAllOffers(seed, c.Context)[slot];
        foreach (var relic in new[] { offer.Curse, offer.Positive1, offer.Positive2 }
            .OrderByDescending(r => RouteGoldBudget.StartingBalance(r.Slug)))
        {
            if (pinned is not null && relic.Slug != pinned || !RunSearch.SafeNeow(c.Rules, relic.Slug)) continue;
            int draws = NeowRunPayload.Supports(relic.Slug)
                ? NeowRunPayload.Generate(c.Rules, seed, slot, c.Characters[slot], relic.Slug, c.UnlocksFor(slot), c.IsMultiplayer, c.Ascension).Draws
                : CardRewardGenerator.NeowRewardDrawCost(relic.Slug, c.Characters[slot]);
            if (draws >= 0) yield return (draws, RouteGoldBudget.StartingBalance(relic.Slug), relic, relic == offer.Curse);
        }
    }

    /// <summary>
    /// The Ancient relics the gold player can take on the way into an act without changing later
    /// rewards, or null when some deck could be offered none. Generated only once a route needs one.
    /// </summary>
    private static Func<int, string?> AncientChoices(ulong seed, SearchCriteria c, GeneratedRun? run)
    {
        var known = new Dictionary<int, string?>();
        return act =>
        {
            if (known.TryGetValue(act, out var text)) return text;
            run ??= RunGenerator.GenerateRun(c.Rules, seed, c.Unlocks, c.IsMultiplayer, c.Characters, ascension: c.Ascension,
                playerUnlocks: c.PlayerUnlocks, removePandorasBox: RunModifiers.RemovesPandorasBox(c.Modifiers));
            if (!AncientOffers.TryParse(run.Acts[act].Ancient, out var ancient)) return known[act] = null;
            var context = new AncientContext { Rules = c.Rules, ActIndex = act, DeckClearedByModifier = RunModifiers.RemovesPandorasBox(c.Modifiers) };
            var safe = new List<string>();
            foreach (var branch in AncientOffers.ExactBranches(ancient, seed, c.GoldSlot, context))
            {
                var here = branch.Offer.Options.Where(r => RunRelicMetadata.Find(c.Rules, AncientOffers.Slug(r))?.ChangesBaseRewards == false).ToArray();
                if (here.Length == 0) return known[act] = null;
                safe.AddRange(here);
            }
            return known[act] = $"At Act {act + 1}'s {ancient}, P{c.GoldSlot + 1} takes whichever of these is offered: "
                + string.Join(", ", safe.Distinct().Select(AncientOffers.Display)) + ". The others change later rewards.";
        };
    }

    public static RunSearchWitness? Find(ulong seed, SearchCriteria c, GeneratedRun? run = null, CancellationToken cancellationToken = default)
    {
        if (!Wanted(c)) return null;
        var maps = Maps(seed, c);
        var unknown = new UnknownRoomState(seed); unknown.EnterAct(0);
        if (c.GoldTotal == 0)
        {
            var at = new Start(0, maps[0].StartingMapPoint, 0, 0, unknown, false, 0, 0);
            return Walk(seed, c, maps, at, _ => true, true, cancellationToken) is { } end ? Witness(c, end, null, []) : null;
        }
        var ancients = AncientChoices(seed, c, run);
        foreach (var opening in Openings(seed, c))
        {
            var at = new Start(0, maps[0].StartingMapPoint, opening.Draws, CardRewardGenerator.BasePotionRewardOdds, unknown, false, opening.Gold, 0);
            if (Walk(seed, c, maps, at, act => ancients(act) is not null, true, cancellationToken) is not { } end) continue;
            var lines = new List<string>();
            if (opening.Pick is { } pick)
                lines.Add($"P{c.GoldSlot + 1}: take {pick.Name} from Neow{(opening.Curse ? " and accept its curse" : "")}."
                    + (opening.Gold != RouteGoldBudget.StartingGold ? $" That leaves {opening.Gold} gold to start with." : ""));
            lines.AddRange(SureActs(end).Where(a => a > 0).Select(a => ancients(a)).OfType<string>());
            return Witness(c, end, null, lines) with { PriorDraws = Enumerable.Range(0, c.PlayerCount)
                .Select(s => s == c.GoldSlot ? opening.Draws : NeowRunPayload.PriorDraws(seed, c)[s]).ToArray() };
        }
        return null;
    }

    /// <summary>The acts entered while the exact rewards still mattered.</summary>
    private static IEnumerable<int> SureActs(Node end)
    {
        var acts = new SortedSet<int>();
        for (var n = end; n is not null; n = n.Previous) if (n.Draws != Unsure) acts.Add(n.Act);
        return acts;
    }

    // ---- After a route that gets items ------------------------------------------------------------

    /// <summary>Checks the rest of a run against the totals, from the room where <see cref="RunSearch"/> found the last item.</summary>
    internal static RunSearchWitness? Continue(ulong seed, SearchCriteria c, GeneratedRun run, ActMap[] maps, RunSearchWitness found,
        int act, MapPoint? point, RouteRewardState? state, CancellationToken ct)
    {
        int slot = c.GoldSlot;
        var ancients = c.GoldTotal > 0 ? AncientChoices(seed, c, run) : _ => "";
        Start start;
        if (state is null)
        {
            var unknown = new UnknownRoomState(seed); unknown.EnterAct(0);
            start = new(0, maps[0].StartingMapPoint, found.PriorDraws.ElementAtOrDefault(slot), CardRewardGenerator.BasePotionRewardOdds,
                unknown, false, RouteGoldBudget.StartingBalance(found.Pick(slot)), 0);
        }
        else
            start = new(act, point!, state.Rewards[slot].Draws, state.Rewards[slot].PotionOdds, state.Unknown.Clone(), state.PreviousWasShop,
                RouteGoldBudget.StartingBalance(found.Pick(slot)) + state.GoldIncome.Where(g => g.Slot == slot).Sum(g => g.Amount), state.Elites);
        if (Walk(seed, c, maps, start, a => ancients(a) is not null, c.RunSearchUnknownRooms, ct) is not { } end) return null;
        var lines = c.GoldTotal > 0 ? SureActs(end).Where(a => a > act).Select(a => ancients(a)).OfType<string>().ToList() : [];
        return Witness(c, end, found, lines);
    }

    // ---- Saying so --------------------------------------------------------------------------------

    private static RunSearchWitness Witness(SearchCriteria c, Node end, RunSearchWitness? found, List<string> lines)
    {
        var nodes = new List<Node>(); var start = end;
        for (; start.Previous is not null; start = start.Previous) nodes.Add(start);
        nodes.Reverse();
        RunRouteStep[] route = [.. found?.Route ?? [], .. nodes.Select(n => new RunRouteStep(n.Act + 1, n.Point.Coord.Row, n.Point.Coord.Col + 1,
            n.Room?.ToString() ?? "Event", n.Point.PointType == MapPointType.Unknown))];
        var matches = new List<RunOccurrence>(found?.Matches ?? []);
        var summary = new List<string>();
        if (c.EliteCount > 0)
        {
            var elites = route.Where(s => s.Room == "Elite").ToArray();
            summary.Add($"{elites.Length} elites on this route ({string.Join(", ", elites.GroupBy(s => s.Act).Select(g => $"Act {g.Key}: {g.Count()}"))}).");
            matches.AddRange(elites.Select((s, i) => new RunOccurrence("elite", "elite", 0, "Elite count", s.Act, s.Row, s.Column,
                $"Act {s.Act}, row {s.Row}, column {s.Column}: elite {i + 1} of {elites.Length}.")));
        }
        if (c.GoldTotal > 0)
        {
            // Where the total was passed, which can be before the last elite.
            var at = start.Gold >= c.GoldTotal ? null : nodes.First(n => n.Gold >= c.GoldTotal);
            int gold = at?.Gold ?? start.Gold; string least = at?.Draws == Unsure ? "at least " : "";
            var step = at is null ? found?.Route.LastOrDefault() : new RunRouteStep(at.Act + 1, at.Point.Coord.Row, at.Point.Coord.Col + 1, "");
            string where = step is null ? "from the start of the run" : $"by Act {step.Act}, row {step.Row}";
            summary.Add($"P{c.GoldSlot + 1} has received {least}{gold:N0} gold {where}, before spending any.");
            matches.Add(new("gold", "gold", c.GoldSlot, "Gold total", step?.Act ?? 1, step?.Row ?? 0, step?.Column ?? 4,
                $"{(step is null ? "" : $"Act {step.Act}, row {step.Row}, column {step.Column}: ")}P{c.GoldSlot + 1} reaches {least}{gold:N0} gold in total.", Upgraded: false));
            if (least != "") lines.Add("After the first event room, or an Ancient with no neutral relic, this counts only the least each fight and chest can pay, so expect more. Do not take anything that stops you gaining gold.");
            lines.Add("Win every fight before enemies escape and collect all the gold, including each chest's. The total counts gold received, so spending it does not matter.");
        }
        if (nodes.Any(n => n.Point.PointType == MapPointType.Unknown))
        {
            lines.Add("Visit exactly the rooms on this route. Every ? room you visit uses up one roll, so adding or skipping one changes all later ? rooms.");
            if (!c.RunSearchFirstRun)
                lines.Add("This assumes a profile that has already started a run. A brand new profile's first three ? rooms are fixed by the tutorial.");
        }
        string[] instructions = [.. summary, .. found?.Instructions ?? [], .. lines];
        return found is null ? new([.. matches], route, instructions, Coverage, [])
            : found with { Matches = [.. matches], Route = route, Instructions = instructions, Coverage = [.. found.Coverage, .. Coverage] };
    }
}
