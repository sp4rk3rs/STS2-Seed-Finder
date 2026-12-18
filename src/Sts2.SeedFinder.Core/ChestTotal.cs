using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Modifiers;

namespace Sts2.SeedFinder.Core;

/// <summary>
/// Finds a route that visits at least N treasure rooms in TOTAL across the run: the three fixed
/// treasure rows plus every ? room on the way that resolves to treasure. The sibling of
/// <see cref="ChestStreak"/>, which asks for them consecutively within one act.
///
/// Same ground rules, and the same reason the question is a map walk rather than a simulated run:
/// whether the k-th ? room of a run is a chest depends only on how many ? rooms came before it and
/// on pity counters that reset each act, and shop odds come last in the game's roll, so nothing a
/// shop does can change it.
///
/// Two differences from a streak are what make this its own file. A total accumulates ACROSS acts,
/// so a route is only as good as its whole length, and a partial total has to be carried from one
/// act's boss into the next act's map. And a total has no cheap pre-test: seven chests in a row
/// means seven narrow windows in a row, which the ?-room stream alone can rule out for nearly every
/// seed, while chests spread over a run can be made up in any combination. So this search is paced
/// by map generation rather than by the stream, and runs thousands of seeds a second rather than
/// billions. It is also far likelier to match, which is what keeps it usable.
/// </summary>
public static class ChestTotal
{
    /// <summary>
    /// The most this search will accept being asked for, and well past what has been seen. Over
    /// 400,000 solo seeds through three acts (<c>--chest-total</c> in the tests): 8 matched 0.15% of
    /// seeds, 9 matched 0.01%, and 10 matched none. The cap is deliberately above that rather than
    /// at it, since a map that allows more is not impossible, only unobserved; nothing here assumes
    /// the measured ceiling is the real one.
    /// </summary>
    public const int Most = 12;

    public static readonly string[] Coverage =
    [
        "Counts every treasure room on one route through the acts searched: each act's fixed treasure row plus ? rooms that resolve to treasure.",
        "Every legal path is checked, using the game's ?-room rolls, pity counters and act resets. A partial total carries from one act to the next.",
        "Not covered: free map travel (Winged Boots, Flight), relics that replace or redraw a map (Golden Compass), quest cards that change ? rooms, or whether you survive the fights on the way.",
        "Juzu Bracelet is not modelled here. Without it a ? room can be a fight, which is what limits the total; a bracelet picked up on the way would allow more than this search reports.",
    ];

    /// <summary>Modifiers that redraw maps, free up travel, or change rewards or ? odds.</summary>
    private static bool Supports(RunModifier m) => m is not
        (RunModifier.Flight or RunModifier.BigGameHunter or RunModifier.DeadlyEvents or RunModifier.Vintage);

    public static void Validate(SearchCriteria c)
    {
        if (c.ChestTotal == 0) return;
        if (c.ChestTotal < 2 || c.ChestTotal > Most)
            throw new ArgumentException($"Chests in total must be between 2 and {Most}.");
        if (c.ChestStreak > 0)
            throw new ArgumentException("Ask for chests in a row or chests in total, not both: the two would not be checked on the same route.");
        if (c.RunItems.Count > 0)
            throw new ArgumentException("Chests in total cannot be combined with cards or relics across sources yet, because the two would not be checked on the same route. Remove one of them.");
        foreach (var bad in c.Modifiers.Where(m => !Supports(m)))
            throw new ArgumentException($"Chests in total cannot be predicted with {RunModifiers.Display(bad)}, which changes the map, ? rooms or rewards.");
    }

    /// <summary>How many acts this search walks. Shares the route search's control, as the streak does not.</summary>
    private static int ActsSearched(SearchCriteria c) => Math.Clamp(c.RunSearchThroughAct, 1, 3);

    // ---- The map bound ---------------------------------------------------------------------------

    /// <summary>
    /// The most treasure rooms one route through this map could possibly visit, if every ? room on it
    /// turned into a chest. Pure map structure, so it never turns away a seed that works, and it
    /// saves walking the ?-room rolls for maps that could not reach the target however they fell.
    /// </summary>
    public static int BestPossible(ActMap map)
    {
        var best = new Dictionary<MapPoint, int>();
        int most = 0;
        foreach (var point in map.GetAllMapPoints().OrderBy(p => p.Coord.Row))
        {
            int here = point.PointType is MapPointType.Unknown or MapPointType.Treasure ? 1 : 0;
            best[point] = here + point.Parents.Select(p => best.GetValueOrDefault(p)).DefaultIfEmpty(0).Max();
            most = Math.Max(most, best[point]);
        }
        return most;
    }

    // ---- The exact walk ---------------------------------------------------------------------------

    private sealed record Node(MapPoint Point, int Rolls, int Count, Node? Previous);

    /// <summary>One way of arriving at an act: the ?-room state, the route so far and its chests.</summary>
    private sealed record Entry(UnknownRoomState State, RunRouteStep[] Route, int Count);

    /// <summary>
    /// Walks one act from <paramref name="from"/>, keeping the best total at each point for each
    /// number of ? rooms visited, and stopping the moment <paramref name="wanted"/> is reached.
    /// Otherwise returns every way of reaching the boss, best total per ?-room count.
    ///
    /// Keeping only the best total per (point, ? rooms) is exact rather than greedy: what the rest of
    /// the route can add depends on the room and on which rolls are left, never on how the chests so
    /// far were collected.
    /// </summary>
    private static Node? Walk(MapPoint from, UnknownRoomState start, int count, int wanted, bool firstRun,
        out Dictionary<int, Node> atBoss)
    {
        var rolling = start.Clone();
        var chests = new List<bool>();
        bool IsChest(int roll)
        {
            // Shop blocking cannot change a treasure outcome, so the rolls are shared across routes.
            while (chests.Count <= roll) chests.Add(rolling.Roll(false, firstRun) == MapPointType.Treasure);
            return chests[roll];
        }

        atBoss = [];
        var row = new Dictionary<(MapPoint, int), Node> { [(from, 0)] = new(from, 0, count, null) };
        while (row.Count > 0)
        {
            var next = new Dictionary<(MapPoint, int), Node>();
            foreach (var node in row.Values)
            foreach (var child in node.Point.Children)
            {
                bool unknown = child.PointType == MapPointType.Unknown;
                bool chest = child.PointType == MapPointType.Treasure || unknown && IsChest(node.Rolls);
                var step = new Node(child, node.Rolls + (unknown ? 1 : 0), node.Count + (chest ? 1 : 0), node);
                if (step.Count >= wanted) return step;
                if (child.PointType == MapPointType.Boss)
                {
                    if (!atBoss.TryGetValue(step.Rolls, out var known) || known.Count < step.Count) atBoss[step.Rolls] = step;
                    continue;
                }
                if (!next.TryGetValue((child, step.Rolls), out var seen) || seen.Count < step.Count)
                    next[(child, step.Rolls)] = step;
            }
            row = next;
        }
        return null;
    }

    /// <summary>Replays a path with the full rules, shops included, to say what each room turns out to be.</summary>
    private static RunRouteStep[] Replay(int act, Node end, UnknownRoomState start, bool previousWasShop, bool firstRun,
        out UnknownRoomState after)
    {
        var path = new List<MapPoint>();
        for (Node node = end; node.Previous is { } previous; node = previous) path.Add(node.Point);
        path.Reverse();
        after = start.Clone();
        var steps = new List<RunRouteStep>();
        foreach (var point in path)
        {
            bool unknown = point.PointType == MapPointType.Unknown;
            // Same arguments as RouteRewardState.Visit, so the two name the same rooms.
            MapPointType? room = unknown
                ? after.Roll(UnknownRoomState.ShopBlocked(previousWasShop, point.Children), firstRun) : point.PointType;
            previousWasShop = room == MapPointType.Shop;
            steps.Add(new(act + 1, point.Coord.Row, point.Coord.Col + 1, room?.ToString() ?? "Event", unknown));
        }
        return steps.ToArray();
    }

    private static ActMap[] Maps(ulong seed, SearchCriteria c)
    {
        var acts = RunGenerator.SelectActs(c.Rules, seed, c.Unlocks, c.IsMultiplayer);
        return Enumerable.Range(0, Math.Min(ActsSearched(c), acts.Length))
            .Select(act => ActMap.Generate(c.Rules, seed, act, acts[act],
                c.IsMultiplayer, c.Ascension, act == 2 && c.Ascension >= 10)).ToArray();
    }

    public static RunSearchWitness? Find(ulong seed, SearchCriteria c, CancellationToken cancellationToken = default)
    {
        if (c.ChestTotal == 0) return null;
        var maps = Maps(seed, c);
        // Cheapest first: if every ? room on the best path of every act turned into a chest and that
        // still fell short, no walk can help.
        if (maps.Sum(BestPossible) < c.ChestTotal) return null;

        var state = new UnknownRoomState(seed);
        var entries = new List<Entry> { new(state, [], 0) };
        for (int act = 0; act < maps.Length; act++)
        {
            var next = new Dictionary<int, Entry>();
            int remaining = maps.Skip(act + 1).Sum(BestPossible);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entry.State.EnterAct(act);
                var end = Walk(maps[act].StartingMapPoint, entry.State, entry.Count, c.ChestTotal, c.RunSearchFirstRun, out var boss);
                if (end is not null)
                {
                    var steps = Replay(act, end, entry.State, false, c.RunSearchFirstRun, out _);
                    return Witness(c, [.. entry.Route, .. steps]);
                }
                if (act == maps.Length - 1) continue;
                foreach (var (rolls, node) in boss)
                {
                    // Only how many ? rooms were visited carries into the next act, so two routes that
                    // used the same number of rolls are interchangeable from here: keep the richer one.
                    if (node.Count + remaining < c.ChestTotal) continue;
                    var steps = Replay(act, node, entry.State, false, c.RunSearchFirstRun, out var after);
                    if (next.TryGetValue(after.Visited, out var known) && known.Count >= node.Count) continue;
                    next[after.Visited] = new(after, [.. entry.Route, .. steps], node.Count);
                }
            }
            entries = next.Values.ToList();
        }
        return null;
    }

    private static RunSearchWitness Witness(SearchCriteria c, RunRouteStep[] route)
    {
        var chests = route.Where(s => s.Room == "Treasure").ToArray();
        var byAct = chests.GroupBy(s => s.Act).Select(g => $"Act {g.Key}: {g.Count()}");
        var lines = new List<string>
        {
            $"{chests.Length} chests in total on this route ({string.Join(", ", byAct)}): "
                + string.Join(", ", chests.Select(s => $"Act {s.Act} row {s.Row} column {s.Column} ({(s.FromUnknown ? "?" : "chest")})")) + ".",
            "Visit exactly the rooms on this route. Every ? room you visit uses up one roll, so adding or skipping one changes all later ? rooms.",
            "Do not pick up Juzu Bracelet before the end of the route. It changes what ? rooms become.",
        };
        if (!c.RunSearchFirstRun)
            lines.Add("This assumes a profile that has already started a run. A brand new profile's first three ? rooms are fixed by the tutorial.");
        var found = chests.Select((s, i) => new RunOccurrence("chest", "treasure", 0, "Chest", s.Act, s.Row, s.Column,
            $"Act {s.Act}, row {s.Row}, column {s.Column}: chest {i + 1} of {chests.Length}{(s.FromUnknown ? ", from a ? room" : "")}."));
        return new([.. found], route, lines.ToArray(), Coverage, []);
    }

    // ---- Odds --------------------------------------------------------------------------------------

    /// <summary>
    /// Expected share of seeds that match, by sampling whole seeds rather than by working the odds
    /// out. Unlike a streak, a total is common enough that a sample finds matches, and the map and
    /// the ?-room stream interact too much for a closed form to be worth trusting.
    /// </summary>
    public static double Probability(SearchCriteria c, CancellationToken cancellationToken = default, int samples = 400)
    {
        int hits = 0;
        Parallel.For(0, samples, new ParallelOptions { CancellationToken = cancellationToken }, i =>
        {
            if (Find(SeedCodec.RunSeedFromIndex((ulong)i * 2654435761UL), c, cancellationToken) is not null)
                Interlocked.Increment(ref hits);
        });
        return (double)hits / samples;
    }

    /// <summary>
    /// The best total this seed's maps allow, or 0 if none is reachable. Used to report what a seed
    /// can do and to measure what to let people ask for; not part of a search.
    /// </summary>
    public static int Best(ulong seed, SearchCriteria c, CancellationToken cancellationToken = default)
    {
        int best = 0;
        for (int wanted = Math.Max(2, best + 1); wanted <= Most; wanted++)
        {
            if (Find(seed, c with { ChestTotal = wanted }, cancellationToken) is null) break;
            best = wanted;
        }
        return best;
    }
}
