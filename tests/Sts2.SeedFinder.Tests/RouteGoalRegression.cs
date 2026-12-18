using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Web;

/// <summary>
/// Holds elite count, gold total, potion drops and floor limits to a brute force that walks every
/// Act 1 path through <see cref="RouteRewardState"/>, the model the card and relic routes use, and
/// re-walks three-act routes room by room. The search itself is a dynamic program with its own copy
/// of the draws, so neither side can hide a mistake in the other.
/// Usage: --route-goals [seeds=60]
/// </summary>
static class RouteGoalRegression
{
    private sealed record Reach(int Gold, int Elites);

    public static void Run(string[] args)
    {
        int seeds = int.Parse(args.FirstOrDefault(a => a.StartsWith("seeds="))?[6..] ?? "60");
        foreach (int ascension in new[] { 0, 10 })
        {
            var one = Criteria(1, ascension);
            var bests = new SortedDictionary<int, int>(); int low = int.MaxValue, high = 0, pairs = 0;
            var gate = new object();
            Parallel.For(0, seeds, i =>
            {
                ulong seed = Seed(i); string name = $"A{ascension} seed {SeedCodec.FromIndex(Index(i))}";
                // Elites alone: every path on the map, whatever its ? rooms turn out to be.
                int most = MapElites(seed, one);
                if (RouteGoals.MostElitesOn(seed, one) != most) throw new Exception($"{name}: most elites disagree.");
                if (most > 0 && RouteGoals.Find(seed, one with { EliteCount = most }) is not { } elite) throw new Exception($"{name}: {most} elites exist, none found.");
                if (RouteGoals.Find(seed, one with { EliteCount = most + 1 }) is not null) throw new Exception($"{name}: found more elites than any path has.");

                var reach = Everything(seed, one);
                int top = 0, tried = 0;
                for (int elites = 0; elites <= most; elites++)
                {
                    int best = reach.Where(r => r.Elites >= elites).Max(r => r.Gold);
                    top = Math.Max(top, best);
                    var want = one with { EliteCount = elites, GoldTotal = best };
                    var found = RouteGoals.Find(seed, want) ?? throw new Exception($"{name}: {best} gold with {elites} elites exists, none found.");
                    Verify(seed, want, found, name);
                    if (RouteGoals.Find(seed, want with { GoldTotal = best + 1 }) is not null)
                        throw new Exception($"{name}: every path gives at most {best} gold with {elites} elites, the search claims more.");
                    tried++;
                }
                lock (gate) { bests[most] = bests.GetValueOrDefault(most) + 1; low = Math.Min(low, top); high = Math.Max(high, top); pairs += tried; }
            });
            Console.WriteLine($"PASS A{ascension} Act 1: {seeds} seeds, {pairs} elite/gold limits agree with every path. Most gold {low}-{high}; most elites "
                + string.Join(", ", bests.Select(b => $"{b.Key}x{b.Value}")));
        }

        // ---- Three acts ------------------------------------------------------------------------------
        int routes = 0; var total = new SortedDictionary<int, int>(); var sync = new object(); var rich = new List<int>();
        Parallel.For(0, seeds, i =>
        {
            var three = Criteria(3, i % 2 == 0 ? 0 : 10); ulong seed = Seed(i); string name = $"three-act seed {SeedCodec.FromIndex(Index(i))}";
            int most = RouteGoals.MostElitesOn(seed, three);
            Verify(seed, three with { EliteCount = most }, RouteGoals.Find(seed, three with { EliteCount = most })!, name);
            if (RouteGoals.Find(seed, three with { EliteCount = most + 1 }) is not null) throw new Exception($"{name}: one elite too many.");
            foreach (int gold in new[] { 400, 800, 1100 })
            {
                var want = three with { GoldTotal = gold, EliteCount = Math.Max(0, most - 3) };
                if (RouteGoals.Find(seed, want) is not { } found) continue;
                Verify(seed, want, found, name); Interlocked.Increment(ref routes);
                lock (sync) rich.Add(gold);
            }
            lock (sync) total[most] = total.GetValueOrDefault(most) + 1;
        });
        Console.WriteLine($"PASS three acts: {routes} gold routes re-walked; matches by gold {string.Join(", ", rich.GroupBy(g => g).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"))}; most elites "
            + string.Join(", ", total.Select(t => $"{t.Key}x{t.Value}")));

        // ---- Potions and floors ------------------------------------------------------------------------
        int limits = 0, never = 0;
        Parallel.For(0, Math.Min(seeds, 40), i =>
        {
            ulong seed = Seed(i); string name = $"seed {SeedCodec.FromIndex(Index(i))}"; bool rooms = i % 2 == 1;
            var one = Criteria(1, 0) with { RunSearchUnknownRooms = rooms, RunSearchMaxStates = 1_000_000 };
            var potions = RunPotionMetadata.For(Branch.Rules, Character.Ironclad, one.Unlocks).Select(p => p.Slug).ToArray();
            var cards = RunCardMetadata.For(Branch.Rules, "Ironclad", one.Unlocks, false).Where(x => x.Rarity == "Common").Select(x => x.Slug).ToArray();
            foreach (var want in new RunItemCriterion[] { new("potion", "any"), new("potion", potions[i % potions.Length], 0),
                new("potion", potions[(i * 7 + 3) % potions.Length], 0), new("card", cards[i % cards.Length], 0) })
            {
                var asked = one with { RunItems = [want] };
                int first = EarliestFloor(seed, asked, want);
                // Cards can also come from Neow itself, which is floor 1 and not part of the walk.
                if (want.Kind == "card" && RunSearch.Find(seed, asked with { RunItems = [want with { ByFloor = 1 }] }) is not null) continue;
                if (first == int.MaxValue)
                {
                    if (RunSearch.Find(seed, asked) is { } odd && odd.Matches.Single().Source != "Shop") throw new Exception($"{name}: {want.Item} found where no path has one.");
                    Interlocked.Increment(ref never); continue;
                }
                var hit = RunSearch.Find(seed, asked with { RunItems = [want with { ByFloor = first }] })
                    ?? throw new Exception($"{name}: {want.Kind} {want.Item} is on floor {first}, not found by then.");
                // A shop sells the card earlier than any fight drops it, which the brute force leaves out.
                if (hit.Matches.Single().Source == "Shop") continue;
                if (hit.Matches.Single().Row + 1 != first) throw new Exception($"{name}: {want.Item} from {hit.Matches.Single().Source} found on floor {hit.Matches.Single().Row + 1}, not {first}. {string.Join(" | ", hit.Instructions.Where(i => i.Contains("Neow")))}");
                if (first > 1 && RunSearch.Find(seed, asked with { RunItems = [want with { ByFloor = first - 1 }] }) is { } early && early.Matches.Single().Source != "Shop")
                    throw new Exception($"{name}: {want.Item} claimed before floor {first}.");
                if (RunSearch.Find(seed, asked) is null) throw new Exception($"{name}: {want.Item} lost without a floor limit.");
                Interlocked.Increment(ref limits);
            }
        });
        Console.WriteLine($"PASS {limits} earliest floors for potions and cards agree with every path, {never} absent ones stay absent");

        int floors = 0;
        for (int i = 0; i < 12; i++)
        {
            var acts = RunGenerator.SelectActs(Branch.Rules, Seed(i), Criteria(3, 0).Unlocks, false);
            if (RunSearch.FloorsBefore(acts, 0, false) != 0 || RunSearch.FloorsBefore(acts, 1, false) != acts[0].GetNumberOfRooms(false) + 2) throw new Exception("Floor numbering");
            floors++;
        }
        Console.WriteLine($"PASS floor numbering on {floors} seeds");

        // ---- Everything on one route -------------------------------------------------------------------
        int joint = 0, asked2 = 0;
        Parallel.For(0, Math.Min(seeds, 30), i =>
        {
            ulong seed = Seed(i); var c = Criteria(2, 0) with { RunSearchMaxStates = 1_000_000,
                RunItems = [new("potion", "any", 0, 10), new("potion", "any", 0, 25)], EliteCount = 3, GoldTotal = 450 };
            Interlocked.Increment(ref asked2);
            if (RunSearch.Find(seed, c) is not { } found) return;
            Interlocked.Increment(ref joint);
            Verify(seed, c, found, $"joint seed {SeedCodec.FromIndex(Index(i))}");
            var drops = found.Matches.Where(m => m.Kind == "potion").ToArray();
            if (drops.Length != 2 || drops.Distinct().Count() != 2) throw new Exception("Two potion rows were met by one drop.");
        });
        if (joint == 0) throw new Exception("No joint route found, so nothing was checked.");
        Console.WriteLine($"PASS two potions by a floor, 3 elites and 450 gold on one route: {joint} of {asked2} seeds, each re-walked");

        // ---- Co-op ---------------------------------------------------------------------------------------
        int coop = 0;
        for (int i = 0; i < 12; i++)
        {
            var c = Criteria(1, 0) with { Context = new NeowContext { Rules = Branch.Rules, PlayerCount = 2 }, Characters = [Character.Ironclad, Character.Silent], GoldSlot = 1, GoldTotal = 250 };
            SeedSearcher.Validate(c);
            if (RouteGoals.Find(Seed(i), c) is not { } found) continue;
            Verify(Seed(i), c, found, "co-op"); coop++;
        }
        Console.WriteLine($"PASS co-op gold for player 2: {coop} routes re-walked");

        // ---- Web query, saved file and refusals -------------------------------------------------------------
        var query = new QueryCollection(QueryHelpers.ParseQuery("players=1&char=Ironclad&branch=" + Branch.Rules.Slug
            + "&runItem=potion:1:any:12&runItem=potion:1:any:12&runItem=potion:any:any&eliteCount=4&goldTotal=700&goldPlayer=1&runThroughAct=2"));
        var (parsed, _, _) = Query.BuildCriteria(query, null);
        if (parsed is not { EliteCount: 4, GoldTotal: 700, GoldSlot: 0, RunSearchThroughAct: 2 } || parsed.RunItems.Count != 3
            || parsed.RunItems[0] != new RunItemCriterion("potion", "any", 0, 12)) throw new Exception("Query parsing");
        var json = SearchHistory.CreateJsonOptions();
        var saved = JsonSerializer.Deserialize<SearchCriteria>(JsonSerializer.Serialize(parsed, json), json)!;
        if (saved.EliteCount != 4 || saved.GoldTotal != 700 || !saved.RunItems.SequenceEqual(parsed.RunItems)) throw new Exception("Saved criteria lost a goal");
        // A file saved before these existed.
        var old = JsonSerializer.Deserialize<RunItemCriterion>("""{"kind":"card","item":"anger","slot":0}""", json);
        if (old != new RunItemCriterion("card", "anger", 0)) throw new Exception("Old run item");
        Console.WriteLine("PASS query parsing and saved criteria");

        var basis = Criteria(3, 0);
        Refuses(basis with { EliteCount = RouteGoals.MostElites + 1 }, "between 1 and");
        Refuses(basis with { GoldTotal = RouteGoals.MostGold + 1 }, "between 1 and");
        Refuses(basis with { EliteCount = 3, ChestTotal = 5 }, "cannot be combined");
        Refuses(basis with { EliteCount = 3, Modifiers = [RunModifier.BigGameHunter] }, "cannot be predicted");
        Refuses(basis with { GoldTotal = 300, GoldSlot = 2 }, "name a player");
        Refuses(basis with { RunItems = [new("potion", "poison_potion", 0)] }, "cannot drop");
        Refuses(basis with { RunItems = [new("potion", "any", 0, 99)] }, "floor limit");
        Console.WriteLine("PASS refusals");

        using (var planner = Sts2.SeedFinder.Gpu.GpuSearchPlanner.Create())
            if (planner.TryPlan(basis with { EliteCount = 5 }, 517368648923238720UL, 1_000_000, default, out _))
                throw new Exception("The GPU planner claimed an elite-only search.");
        Console.WriteLine("PASS planner leaves elite-only searches to the CPU");

        // ---- Speed -------------------------------------------------------------------------------------------
        foreach (var (label, c) in new[] {
            ("10 elites", basis with { EliteCount = 10 }), ("14 elites", basis with { EliteCount = 14 }), ("900 gold", basis with { GoldTotal = 900 }), ("1300 gold", basis with { GoldTotal = 1300 }),
            ("any potion by floor 5", basis with { RunItems = [new("potion", "any", 0, 5)] }), ("fire potion by floor 10", basis with { RunItems = [new("potion", "fire_potion", 0, 10)] }),
            ("8 elites and 900 gold", basis with { EliteCount = 8, GoldTotal = 900 }) })
        {
            SeedSearcher.Validate(c);
            var clock = Stopwatch.StartNew(); int hits = 0; long scanned = 0;
            while (clock.Elapsed.TotalSeconds < 2)
            {
                hits += SeedSearcher.Search(c, 517368648923238720UL + (ulong)scanned, 2000, int.MaxValue).Count(); scanned += 2000;
            }
            Console.WriteLine($"{label,-26}{scanned / clock.Elapsed.TotalSeconds,12:N0} seeds/s {100.0 * hits / scanned,8:F2}% match");
        }
        Console.WriteLine("route-goals regression PASS");
    }

    private static ulong Index(int i) => 517368648923238720UL + (ulong)i * 7919UL;
    private static ulong Seed(int i) => SeedCodec.RunSeedFromIndex(Index(i));

    private static SearchCriteria Criteria(int acts, int ascension) => new()
    {
        Context = new NeowContext { Rules = Branch.Rules, PlayerCount = 1 },
        Characters = [Character.Ironclad], RunSearchThroughAct = acts, Ascension = ascension,
    };

    private static ActMap Map(ulong seed, SearchCriteria c, int act) => ActMap.Generate(c.Rules, seed, act,
        RunGenerator.SelectActs(c.Rules, seed, c.Unlocks, c.IsMultiplayer)[act], c.IsMultiplayer, c.Ascension, act == 2 && c.Ascension >= 10);

    private static int MapElites(ulong seed, SearchCriteria c)
    {
        int From(MapPoint p) => p.Children.Select(x => From(x) + (x.PointType == MapPointType.Elite ? 1 : 0)).DefaultIfEmpty(0).Max();
        return From(Map(seed, c, 0).StartingMapPoint);
    }

    /// <summary>Each Neow option that leaves later rewards predictable: its draws and the gold it leaves.</summary>
    private static IEnumerable<(int Draws, int Gold)> Openings(ulong seed, SearchCriteria c)
    {
        var offer = NeowGenerator.PredictAllOffers(seed, c.Context)[0];
        foreach (var relic in new[] { offer.Curse, offer.Positive1, offer.Positive2 })
        {
            if (!RunSearch.SafeNeow(c.Rules, relic.Slug)) continue;
            int draws = NeowRunPayload.Supports(relic.Slug)
                ? NeowRunPayload.Generate(c.Rules, seed, 0, c.Characters[0], relic.Slug, c.Unlocks, false, c.Ascension).Draws
                : CardRewardGenerator.NeowRewardDrawCost(relic.Slug, c.Characters[0]);
            if (draws >= 0) yield return (draws, relic.Slug switch { "golden_pearl" => 249, "cursed_pearl" => 432, "silken_tress" => 0, _ => 99 });
        }
    }

    /// <summary>Every room of every path, as gold received by then and the elites a path through it can still total.</summary>
    private static List<Reach> Everything(ulong seed, SearchCriteria c)
    {
        var map = Map(seed, c, 0); var all = new HashSet<Reach>();
        int Ahead(MapPoint p) => p.Children.Select(x => Ahead(x) + (x.PointType == MapPointType.Elite ? 1 : 0)).DefaultIfEmpty(0).Max();
        var ahead = map.StartingMapPoint.Children.ToDictionary(p => p, Ahead);
        int AheadOf(MapPoint p) => ahead.TryGetValue(p, out int known) ? known : ahead[p] = Ahead(p);
        foreach (var (draws, start) in Openings(seed, c))
        {
            // Past an event only the rooms are known, and what each pays at least.
            void Blind(MapPoint at, UnknownRoomState unknown, bool shop, int gold, int elites)
            {
                all.Add(new(gold, elites + AheadOf(at)));
                foreach (var child in at.Children)
                {
                    var rolls = unknown.Clone();
                    var room = child.PointType == MapPointType.Unknown ? rolls.Roll(UnknownRoomState.ShopBlocked(shop, child.Children), false) : child.PointType;
                    Blind(child, rolls, room == MapPointType.Shop, gold + Least(room, c.Ascension), elites + (room == MapPointType.Elite ? 1 : 0));
                }
            }
            void Walk(MapPoint at, RouteRewardState state)
            {
                int gold = start + state.GoldIncome.Where(g => g.Item is null).Sum(g => g.Amount);
                all.Add(new(gold, state.Elites + AheadOf(at)));
                foreach (var child in at.Children)
                {
                    var next = state.Clone();
                    try { next.Visit(child, 0); } catch (UnsupportedRouteException) { Blind(child, next.Unknown.Clone(), false, gold, state.Elites); continue; }
                    Walk(child, next);
                }
            }
            Walk(map.StartingMapPoint, new RouteRewardState(seed, c with { RunSearchUnknownRooms = true }, [draws]));
        }
        return [.. all];
    }

    private static int Least(MapPointType? room, int ascension) => (room, ascension >= 3) switch
    {
        (MapPointType.Monster, false) => 10, (MapPointType.Monster, true) => 7,
        (MapPointType.Elite, false) => 35, (MapPointType.Elite, true) => 26,
        (MapPointType.Treasure, false) => 42, (MapPointType.Treasure, true) => 31,
        (MapPointType.Boss, false) => 100, (MapPointType.Boss, true) => 75,
        _ => 0,
    };

    private static int EarliestFloor(ulong seed, SearchCriteria c, RunItemCriterion want)
    {
        var map = Map(seed, c, 0); int best = int.MaxValue;
        foreach (var (draws, _) in Openings(seed, c))
        {
            void Walk(MapPoint at, RouteRewardState state)
            {
                if (at.Coord.Row + 1 >= best) return;
                foreach (var child in at.Children)
                {
                    var next = state.Clone();
                    try { next.Visit(child, 0); } catch (UnsupportedRouteException) { continue; }
                    // Whether a shop can be paid for is the gold budget's business, so shops are left to it.
                    if (next.Occurrences.Any(o => want.Is(o.Kind, o.Item, o.Slot) && o.Source != "Shop")) { best = Math.Min(best, child.Coord.Row + 1); continue; }
                    Walk(child, next);
                }
            }
            Walk(map.StartingMapPoint, new RouteRewardState(seed, c with { RunItems = [want with { ByFloor = 0 }] }, [draws]));
        }
        return best;
    }

    /// <summary>Re-walks a route from scratch: connected, rooms named right, elites and gold adding up.</summary>
    private static void Verify(ulong seed, SearchCriteria c, RunSearchWitness found, string name)
    {
        // A route that got its items first stays sure through an Ancient without saying so there.
        if (c.RunItems.Count == 0) { Verify(seed, c, found, name, true); return; }
        try { Verify(seed, c, found, name, false); }
        catch (Exception) when (found.Instructions.Any(i => i.Contains("at least"))) { Verify(seed, c, found, name, true); }
    }

    private static void Verify(ulong seed, SearchCriteria c, RunSearchWitness found, string name, bool silentAncientIsUnsure)
    {
        var totals = new List<string>();
        int elites = 0, gold = 0, sure = 0; UnknownRoomState? blind = null; bool shop = false; bool paid = c.GoldTotal == 0;
        // Old Coin is only counted when the route says to take it.
        bool coin = found.Instructions.Any(i => i.Contains("must take Old Coin"));
        RouteRewardState? state = null;
        if (!paid)
        {
            var offer = NeowGenerator.PredictAllOffers(seed, c.Context)[c.GoldSlot];
            var pick = new[] { offer.Curse, offer.Positive1, offer.Positive2 }.FirstOrDefault(r => found.Instructions.Any(i => i.StartsWith($"P{c.GoldSlot + 1}: take {r.Name} from Neow")))
                ?? (found.Pick(c.GoldSlot) is { } slug ? new[] { offer.Curse, offer.Positive1, offer.Positive2 }.First(r => r.Slug == slug) : throw new Exception($"{name}: the route does not say what to take from Neow."));
            gold = pick.Slug switch { "golden_pearl" => 249, "cursed_pearl" => 432, "silken_tress" => 0, _ => 99 };
            state = new RouteRewardState(seed, c with { RunSearchUnknownRooms = true }, found.PriorDraws);
            paid = gold >= c.GoldTotal && found.Instructions.Any(i => i.Contains($"{gold:N0} gold from the start of the run"));
        }
        int Income() => state!.GoldIncome.Where(g => g.Slot == c.GoldSlot && (g.Item is null || coin)).Sum(g => g.Amount);
        for (int act = 0; act < 3; act++)
        {
            var at = Map(seed, c, act).StartingMapPoint;
            foreach (var step in found.Route.Where(s => s.Act == act + 1))
            {
                if (step.Row == 0)
                {
                    if (c.GoldTotal == 0) continue;
                    // A route that stays sure names the relics to take here.
                    if (blind is null && !found.Instructions.Any(i => i.StartsWith($"At Act {act + 1}'s ")) && silentAncientIsUnsure) { blind = state!.Unknown.Clone(); sure = gold + Income(); }
                    if (blind is null) state!.Visit(at, act); else blind.EnterAct(act);
                    shop = false; continue;
                }
                at = at.Children.FirstOrDefault(p => p.Coord.Row == step.Row && p.Coord.Col + 1 == step.Column) ?? throw new Exception($"{name}: route is not connected at act {step.Act} row {step.Row}.");
                if (at.PointType == MapPointType.Elite) elites++;
                if (c.GoldTotal == 0) continue;
                string room; int now;
                if (blind is null)
                {
                    int before = gold + Income();
                    try { room = state!.Visit(at, act).ToString(); now = gold + Income(); }
                    catch (UnsupportedRouteException) { blind = state!.Unknown.Clone(); sure = now = before; room = "Event"; }
                }
                else
                {
                    var became = at.PointType == MapPointType.Unknown ? blind.Roll(UnknownRoomState.ShopBlocked(shop, at.Children), false) : at.PointType;
                    room = became?.ToString() ?? "Event"; now = sure += act == 2 && became == MapPointType.Boss ? 0 : Least(became, c.Ascension);
                }
                shop = room == "Shop";
                if (room != step.Room) throw new Exception($"{name}: act {step.Act} row {step.Row} is {room}, not {step.Room}.");
                totals.Add($"{step.Act}/{step.Row}:{room}:{now}");
                if (now < c.GoldTotal) continue;
                // With items it reports the total at the last item, which can be past the first room that had enough.
                paid |= found.Instructions.Any(i => i.Contains($"{now:N0} gold by Act {step.Act}, row {step.Row},"));
            }
        }
        if (elites < c.EliteCount) throw new Exception($"{name}: {elites} elites on a route for {c.EliteCount}.");
        if (found.Matches.Count(m => m.Kind == "elite") != (c.EliteCount > 0 ? elites : 0)) throw new Exception($"{name}: elites misreported.");
        if (!paid) throw new Exception($"{name}: the route never reaches {c.GoldTotal} gold where it says: {string.Join(" | ", found.Instructions.Take(2))} [{string.Join(" ", totals)}] pick {found.Pick(c.GoldSlot)} priors {string.Join(",", found.PriorDraws)} {string.Join(" | ", found.Instructions.Where(i => i.Contains("Neow") || i.Contains("Old Coin")))}");
    }

    private static void Refuses(SearchCriteria c, string expected)
    {
        try { SeedSearcher.Validate(c); }
        catch (ArgumentException ex) when (ex.Message.Contains(expected)) { return; }
        throw new Exception($"Expected a refusal containing '{expected}'.");
    }
}
