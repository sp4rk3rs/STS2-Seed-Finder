using System.Diagnostics;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Neow;

/// <summary>
/// Holds the total-chest search to a brute force that enumerates every path, because the search is
/// a dynamic program: it keeps only the best total for each room and ?-room count, and a wrong
/// dominance rule would quietly report "no route" for seeds that have one. Also checks that the
/// route it hands back is a real path whose chests count up to what was asked.
/// Usage: --chest-total [seeds=400]
/// </summary>
static class ChestTotalRegression
{
    public static void Run(string[] args)
    {
        int seeds = int.Parse(args.FirstOrDefault(a => a.StartsWith("seeds="))?[6..] ?? "400");
        var c = Criteria(1);
        int checkedSeeds = 0, withRoute = 0;
        var histogram = new Dictionary<int, int>();

        // ---- Act 1, against every path there is ------------------------------------------------
        for (int i = 0; i < seeds; i++)
        {
            ulong index = 517368648923238720UL + (ulong)i * 7919UL;
            ulong runSeed = SeedCodec.RunSeedFromIndex(index);
            int brute = BruteForce(runSeed, c);
            int found = Best(runSeed, c);
            if (brute != found)
                throw new Exception($"Act 1 seed {SeedCodec.FromIndex(index)}: every path gives at most {brute} chests, the search says {found}.");
            histogram[brute] = histogram.GetValueOrDefault(brute) + 1;
            checkedSeeds++;
            if (brute >= 2) withRoute++;
        }
        Console.WriteLine($"Act 1: {checkedSeeds} seeds agree with brute force over every path ({withRoute} could reach 2+).");
        Console.WriteLine("  best total per seed: " + string.Join(", ", histogram.OrderBy(k => k.Key).Select(k => $"{k.Key}x{k.Value}")));

        // ---- Three acts: the route it returns has to be real -------------------------------------
        var three = Criteria(3);
        int routes = 0;
        var totals = new Dictionary<int, int>();
        for (int i = 0; i < seeds; i++)
        {
            ulong index = 517368648923238720UL + (ulong)i * 7919UL;
            ulong runSeed = SeedCodec.RunSeedFromIndex(index);
            int best = Best(runSeed, three);
            totals[best] = totals.GetValueOrDefault(best) + 1;
            if (best < 2) continue;
            var witness = ChestTotal.Find(runSeed, three with { ChestTotal = best })
                ?? throw new Exception($"Seed {SeedCodec.FromIndex(index)}: reported {best} then found no route for it.");
            Verify(runSeed, three, witness, best, SeedCodec.FromIndex(index));
            routes++;
            // Asking for one more than the best must fail, or the best was not the best.
            if (best < ChestTotal.Most && ChestTotal.Find(runSeed, three with { ChestTotal = best + 1 }) is not null)
                throw new Exception($"Seed {SeedCodec.FromIndex(index)}: found {best + 1} chests after reporting {best} as the most.");
        }
        Console.WriteLine($"Three acts: {routes} routes checked room by room against a fresh simulation.");
        Console.WriteLine("  best total per seed: " + string.Join(", ", totals.OrderBy(k => k.Key).Select(k => $"{k.Key}x{k.Value}")));
        Console.WriteLine($"  most seen {totals.Keys.Max()}, cap is {ChestTotal.Most}");

        // ---- What it refuses ---------------------------------------------------------------------
        Refuses(three with { ChestTotal = 1 }, "between 2 and");
        Refuses(three with { ChestTotal = ChestTotal.Most + 1 }, "between 2 and");
        Refuses(three with { ChestTotal = 5, ChestStreak = 5 }, "not both");

        // ---- The GPU must not claim it can decide this ------------------------------------------
        // No kernel models a route, so a total-only search has to fall to the CPU whole. If a stage
        // ever did claim it, the search would quietly skip seeds it never looked at.
        using (var planner = Sts2.SeedFinder.Gpu.GpuSearchPlanner.Create())
        {
            if (planner.TryPlan(three with { ChestTotal = 8 }, 517368648923238720UL, 1_000_000, default, out _))
                throw new Exception("The GPU planner accepted a chests-in-total search; no kernel models one.");
            Console.WriteLine("Planner declines a total-only search, so every seed reaches the CPU check.");
        }

        // ---- Speed ---------------------------------------------------------------------------------
        foreach (int wanted in Levels(args))
        {
            var target = three with { ChestTotal = wanted };
            int hits = 0, scanned = int.Parse(args.FirstOrDefault(a => a.StartsWith("scan="))?[5..] ?? "2000");
            var clock = Stopwatch.StartNew();
            Parallel.For(0, scanned, _ => { });   // warm the pool
            Parallel.For(0, scanned, j =>
            {
                if (ChestTotal.Find(SeedCodec.RunSeedFromIndex(517368648923238720UL + (ulong)j), target) is not null)
                    Interlocked.Increment(ref hits);
            });
            Console.WriteLine($"{wanted,3} chests: {scanned / clock.Elapsed.TotalSeconds,10:N0} seeds/s, {100.0 * hits / scanned,6:F2}% match");
        }
        Console.WriteLine("chest-total regression PASS");
    }

    private static int[] Levels(string[] args) =>
        (args.FirstOrDefault(a => a.StartsWith("levels="))?[7..] ?? "6,8,10,12").Split(',').Select(int.Parse).ToArray();

    private static SearchCriteria Criteria(int acts) => new()
    {
        Context = new NeowContext { Rules = Branch.Rules, PlayerCount = 1 },
        Characters = [Character.Ironclad], RunSearchThroughAct = acts, ChestTotal = 2,
    };

    /// <summary>The largest total the search will grant on this seed, by asking for each in turn.</summary>
    private static int Best(ulong runSeed, SearchCriteria c)
    {
        int best = 0;
        for (int wanted = 2; wanted <= ChestTotal.Most; wanted++)
        {
            if (ChestTotal.Find(runSeed, c with { ChestTotal = wanted }) is null) break;
            best = wanted;
        }
        return best;
    }

    /// <summary>Every path through act 1, counting treasure rooms, with no dominance anywhere.</summary>
    private static int BruteForce(ulong runSeed, SearchCriteria c)
    {
        var acts = RunGenerator.SelectActs(c.Rules, runSeed, c.Unlocks, c.IsMultiplayer);
        var map = ActMap.Generate(c.Rules, runSeed, 0, acts[0], c.IsMultiplayer, c.Ascension, false);
        var chests = Rolls(runSeed, c, 0);
        int most = 0;
        void Walk(MapPoint at, int rolls, int count)
        {
            most = Math.Max(most, count);
            foreach (var child in at.Children)
            {
                bool unknown = child.PointType == MapPointType.Unknown;
                bool chest = child.PointType == MapPointType.Treasure || unknown && chests[rolls];
                if (child.PointType == MapPointType.Boss) { most = Math.Max(most, count + (chest ? 1 : 0)); continue; }
                Walk(child, rolls + (unknown ? 1 : 0), count + (chest ? 1 : 0));
            }
        }
        Walk(map.StartingMapPoint, 0, 0);
        return most < 2 ? 0 : most;
    }

    /// <summary>Whether the k-th ? room of an act is a chest, read straight off the game's stream.</summary>
    private static bool[] Rolls(ulong runSeed, SearchCriteria c, int act)
    {
        var state = new UnknownRoomState(runSeed);
        state.EnterAct(act);
        return Enumerable.Range(0, 64).Select(_ => state.Roll(false, c.RunSearchFirstRun) == MapPointType.Treasure).ToArray();
    }

    /// <summary>
    /// The witness route, re-walked from scratch: every step a child of the one before it, every
    /// room named as a fresh ?-room simulation names it, and the chests adding up.
    /// </summary>
    private static void Verify(ulong runSeed, SearchCriteria c, RunSearchWitness witness, int wanted, string seed)
    {
        var acts = RunGenerator.SelectActs(c.Rules, runSeed, c.Unlocks, c.IsMultiplayer);
        var state = new UnknownRoomState(runSeed);
        int chests = 0;
        for (int act = 0; act < 3; act++)
        {
            var steps = witness.Route.Where(s => s.Act == act + 1).ToArray();
            if (steps.Length == 0) continue;
            var map = ActMap.Generate(c.Rules, runSeed, act, acts[act], c.IsMultiplayer, c.Ascension, act == 2 && c.Ascension >= 10);
            state.EnterAct(act);
            var at = map.StartingMapPoint;
            bool previousWasShop = false;
            foreach (var step in steps)
            {
                var child = at.Children.FirstOrDefault(p => p.Coord.Row == step.Row && p.Coord.Col + 1 == step.Column)
                    ?? throw new Exception($"Seed {seed}: act {step.Act} row {step.Row} column {step.Column} is not reachable from the room before it.");
                string room = child.PointType == MapPointType.Unknown
                    ? (state.Roll(UnknownRoomState.ShopBlocked(previousWasShop, child.Children), c.RunSearchFirstRun)?.ToString() ?? "Event")
                    : child.PointType.ToString();
                if (room != step.Room)
                    throw new Exception($"Seed {seed}: act {step.Act} row {step.Row} is {room}, the route says {step.Room}.");
                if (room == "Treasure") chests++;
                previousWasShop = room == "Shop";
                at = child;
            }
        }
        if (chests < wanted)
            throw new Exception($"Seed {seed}: route has {chests} chests, {wanted} were asked for.");
        if (witness.Matches.Length != chests)
            throw new Exception($"Seed {seed}: route has {chests} chests but reports {witness.Matches.Length}.");
    }

    private static void Refuses(SearchCriteria c, string expected)
    {
        try { SeedSearcher.Validate(c); }
        catch (ArgumentException ex) when (ex.Message.Contains(expected)) { return; }
        throw new Exception($"Expected a refusal containing '{expected}'.");
    }
}
