using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;

namespace Sts2.SeedFinder.Core;

/// <summary>
/// Finds a route that visits at least N treasure rooms in a row within one act: the act's fixed
/// treasure row plus ? rooms that resolve to treasure.
///
/// Whether the k-th ? of a run is a chest depends on one run-wide stream, on how many ? rooms were
/// visited before it, and on pity counters that restart each act. Shop odds come last in the game's
/// roll, so nothing a shop does can change whether a ? is a chest. That makes the whole question a
/// walk over the map counting ? rooms, with no need to simulate fights, rewards or events.
///
/// Juzu Bracelet takes fights out of ? rooms. A search that allows it has to show where the bracelet
/// comes from, and counts only ? chests rolled after it is in hand.
/// </summary>
public static class ChestStreak
{
    public const string Juzu = "juzu_bracelet";

    /// <summary>
    /// The longest streaks the rules allow. Without the bracelet each ? that is not a fight makes the
    /// next likelier to be one, so a tenth straight ? always is. With it, only Act 1's rows limit it.
    /// </summary>
    public static int Longest(bool juzu) => juzu ? 13 : 10;

    /// <summary>More ? rooms than any route through three acts can visit, so no chain is out of reach.</summary>
    public const int MaxRolls = 42;

    public static readonly ulong StreamHash = GameHash.Deterministic("unknown_map_point");

    public static readonly string[] Coverage =
    [
        "Counts consecutive rooms that are treasure: the fixed treasure row and ? rooms that resolve to treasure. A streak cannot continue into the next act.",
        "Every legal path through all three acts is checked, using the game's ?-room rolls, pity counters and act resets.",
        "Not covered: free map travel (Winged Boots, Flight), relics that replace or redraw a map (Golden Compass), quest cards that change ? rooms, or whether you survive the fights on the way.",
        "With Juzu Bracelet on, the bracelet must be obtainable on the same route before the streak's ? rooms: from a Small or Large Capsule at Neow, an elite, a chest or a shop you can afford. Routes that need an event before the bracelet, and a bracelet from inside Neow's Bones, are not checked.",
    ];

    /// <summary>Modifiers that redraw maps, free up travel, or change rewards or ? odds.</summary>
    private static bool Supports(RunModifier m) => m is not
        (RunModifier.Flight or RunModifier.BigGameHunter or RunModifier.DeadlyEvents or RunModifier.Vintage);

    public static void Validate(SearchCriteria c)
    {
        if (c.ChestStreak == 0) return;
        int longest = Longest(c.ChestStreakJuzu);
        if (c.ChestStreak < 2 || c.ChestStreak > longest)
            throw new ArgumentException(c.ChestStreakJuzu
                ? $"Chests in a row with Juzu Bracelet must be between 2 and {longest}."
                : $"Chests in a row must be between 2 and {longest}. More than {longest} needs Juzu Bracelet.");
        if (c.RunItems.Count > 0)
            throw new ArgumentException("Chests in a row cannot be combined with cards or relics across sources yet, because the two would not be checked on the same route. Remove one of them.");
        foreach (var bad in c.Modifiers.Where(m => !Supports(m)))
            throw new ArgumentException($"Chests in a row cannot be predicted with {RunModifiers.Display(bad)}, which changes the map, ? rooms or rewards.");
        if (c.ChestStreakJuzu && c.Modifiers.Any(m => m is not (RunModifier.Draft or RunModifier.Insanity or RunModifier.Specialized)))
            throw new ArgumentException("With Juzu Bracelet, chests in a row support only the Draft, Insanity and Specialized modifiers.");
        if (c.ChestStreakJuzu && c.ExtraChestPicks > 0)
            throw new ArgumentException("Chests in a row start from a new run. Remove the extra-chest offset.");
    }

    // ---- The cheap necessary test ----------------------------------------------------------------

    /// <summary>? chests needed in a row: the streak less the one fixed chest it can pass through.</summary>
    public static int RollsNeeded(int streak) => streak - 1;

    /// <summary>
    /// Whether the ?-room stream contains a chain long enough anywhere a route could use it. Never
    /// rejects a seed that matches, and rejects nearly all of the rest for about forty draws.
    ///
    /// A ? is a chest when its roll lands just above the fight odds. Those climb by 0.1 per ? until
    /// a fight, and the chest window is 0.02 wide again after each chest, so after the first chest
    /// each roll has to sit at the bottom of the next tenth. With the bracelet the fight odds are
    /// gone and each roll simply has to be under 0.02.
    /// </summary>
    public static bool CouldMatch(ulong runSeed, int rolls, bool juzu)
    {
        if (rolls < 2) return true;
        var rng = new MegaRandom(unchecked(runSeed + StreamHash));
        float previous = 2f;
        int length = 0, level = 0;
        for (int i = 0; i < MaxRolls; i++)
        {
            float roll = (float)rng.NextDouble();
            if (juzu)
            {
                if (roll > 0.0201f) length = 0;
                else if (length == 0 && previous <= 0.9f) length = 2;
                else length++;
            }
            else
            {
                int tenth = (int)(roll * 10f + 1e-3f);
                bool window = tenth >= 2 && roll * 10f - tenth <= 0.201f;
                if (window && length > 0 && tenth == level + 1) length++;
                else if (window && previous > (tenth - 1) * 0.1f - 1e-4f) length = 2;
                else length = 0;
                level = tenth;
            }
            if (length >= rolls) return true;
            previous = roll;
        }
        return false;
    }

    // ---- The exact walk ---------------------------------------------------------------------------

    private sealed record Node(MapPoint Point, int Rolls, int Streak, Node? Previous);
    private sealed record Entry(UnknownRoomState State, RunRouteStep[] Route);

    /// <summary>
    /// Walks one act from <paramref name="from"/>, keeping the best streak at each point for each
    /// number of ? rooms visited. Returns the streak's last room, and otherwise every way of
    /// reaching the boss.
    /// </summary>
    private static Node? Walk(MapPoint from, UnknownRoomState start, int streak, int wanted, bool juzu, bool firstRun,
        out Dictionary<int, Node> atBoss)
    {
        var rolling = start.Clone();
        var chests = new List<bool>();
        return Walk(from, streak, wanted, roll =>
        {
            while (chests.Count <= roll) chests.Add(rolling.Roll(false, firstRun, juzu) == MapPointType.Treasure);
            return chests[roll];
        }, out atBoss);
    }

    private static Node? Walk(MapPoint from, int streak, int wanted, Func<int, bool> IsChest, out Dictionary<int, Node> atBoss)
    {
        atBoss = [];
        var row = new Dictionary<(MapPoint, int), Node> { [(from, 0)] = new(from, 0, streak, null) };
        while (row.Count > 0)
        {
            var next = new Dictionary<(MapPoint, int), Node>();
            foreach (var node in row.Values)
            foreach (var child in node.Point.Children)
            {
                bool unknown = child.PointType == MapPointType.Unknown;
                bool chest = child.PointType == MapPointType.Treasure || unknown && IsChest(node.Rolls);
                var step = new Node(child, node.Rolls + (unknown ? 1 : 0), chest ? node.Streak + 1 : 0, node);
                if (step.Streak >= wanted) return step;
                if (child.PointType == MapPointType.Boss) { atBoss.TryAdd(step.Rolls, step); continue; }
                if (!next.TryGetValue((child, step.Rolls), out var known) || known.Streak < step.Streak)
                    next[(child, step.Rolls)] = step;
            }
            row = next;
        }
        return null;
    }

    /// <summary>Replays a path with the full rules, shops included, to say what each room turns out to be.</summary>
    private static RunRouteStep[] Replay(int act, Node end, UnknownRoomState start, bool previousWasShop, bool juzu,
        bool firstRun, out UnknownRoomState after)
    {
        var path = new List<MapPoint>();
        Node node = end;
        for (; node.Previous is { } previous; node = previous) path.Add(node.Point);
        path.Reverse();
        after = start.Clone();
        var steps = new List<RunRouteStep>();
        foreach (var point in path)
        {
            bool unknown = point.PointType == MapPointType.Unknown;
            // Same arguments as RouteRewardState.Visit, so the two name the same rooms.
            MapPointType? room = unknown
                ? after.Roll(UnknownRoomState.ShopBlocked(previousWasShop, point.Children), firstRun, juzu) : point.PointType;
            previousWasShop = room == MapPointType.Shop;
            steps.Add(new(act + 1, point.Coord.Row, point.Coord.Col + 1, room?.ToString() ?? "Event", unknown));
        }
        return steps.ToArray();
    }

    /// <summary>
    /// The quick test again with the real pity counters, for an act starting after any number of ?
    /// rooms. Still far cheaper than one map, and it turns away nearly everything the quick test lets by.
    /// </summary>
    private static bool ChainExists(ulong seed, int rolls, bool firstRun)
    {
        if (rolls < 1) return true;
        var actStart = new UnknownRoomState(seed);
        for (int skipped = 0; skipped <= MaxRolls - rolls; skipped++)
        {
            // A new number each time, because entering the act it is already in resets nothing.
            actStart.EnterAct(skipped);
            var state = actStart.Clone();
            int length = 0;
            for (int i = skipped; i < MaxRolls && length < rolls; i++)
                length = state.Roll(false, firstRun) == MapPointType.Treasure ? length + 1 : 0;
            if (length >= rolls) return true;
            actStart.Roll(false, firstRun);
        }
        return false;
    }

    /// <summary>
    /// The last act whose map could hold the streak if the bracelet's arrival cost nothing, or -1.
    /// When the bracelet arrives only changes how far the chest odds have climbed, and they climb by
    /// 0.02 a room at most, so this never turns away a seed that works. It saves the far slower
    /// search for a bracelet on maps that could not use one.
    /// </summary>
    private static int LastActWithBracelet(ulong seed, ActMap[] maps, int wanted)
    {
        var rng = new MegaRandom(unchecked(seed + StreamHash));
        var rolls = Enumerable.Range(0, 64).Select(_ => (float)rng.NextDouble()).ToArray();
        var visited = new HashSet<int> { 0 };
        int last = -1;
        for (int act = 0; act < maps.Length; act++)
        {
            var next = new HashSet<int>();
            foreach (int before in visited)
            {
                if (Walk(maps[act].StartingMapPoint, 0, wanted, roll => rolls[before + roll] <= 0.02f * (roll + 1) + 1e-3f, out _) is not null)
                    last = act;
                Walk(maps[act].StartingMapPoint, 0, int.MaxValue, _ => false, out var ends);
                next.UnionWith(ends.Keys.Select(n => before + n));
            }
            visited = next;
        }
        return last;
    }

    private static ActMap[] Maps(ulong seed, SearchCriteria c)
    {
        var acts = RunGenerator.SelectActs(c.Rules, seed, c.Unlocks, c.IsMultiplayer);
        return Enumerable.Range(0, acts.Length).Select(act => ActMap.Generate(c.Rules, seed, act, acts[act],
            c.IsMultiplayer, c.Ascension, act == 2 && c.Ascension >= 10)).ToArray();
    }

    /// <summary>Longest run of fixed-treasure and ? rooms on this map: what the best luck could make of it.</summary>
    public static int LongestPossible(ActMap map)
    {
        var best = new Dictionary<MapPoint, int>();
        int longest = 0;
        foreach (var point in map.GetAllMapPoints().OrderBy(p => p.Coord.Row))
        {
            if (point.PointType is not (MapPointType.Unknown or MapPointType.Treasure)) continue;
            best[point] = 1 + point.Parents.Select(p => best.GetValueOrDefault(p)).DefaultIfEmpty(0).Max();
            longest = Math.Max(longest, best[point]);
        }
        return longest;
    }

    public static RunSearchWitness? Find(ulong seed, SearchCriteria c, CancellationToken cancellationToken = default)
    {
        if (c.ChestStreak == 0 || !CouldMatch(seed, RollsNeeded(c.ChestStreak), c.ChestStreakJuzu)) return null;
        if (!c.ChestStreakJuzu && !ChainExists(seed, RollsNeeded(c.ChestStreak), c.RunSearchFirstRun)) return null;
        var maps = Maps(seed, c);
        int lastAct = Array.FindLastIndex(maps, m => LongestPossible(m) >= c.ChestStreak);
        if (lastAct >= 0 && c.ChestStreakJuzu) lastAct = LastActWithBracelet(seed, maps, c.ChestStreak);
        if (lastAct < 0) return null;

        var start = new UnknownRoomState(seed);
        start.EnterAct(0);
        if (!c.ChestStreakJuzu)
            return From(c, maps, 0, maps[0].StartingMapPoint, start, 0, false, lastAct, [], [], [], cancellationToken);

        // A capsule at Neow puts the bracelet in hand before the first room.
        foreach (var (slot, capsule) in JuzuCapsules(seed, c))
        {
            string text = $"P{slot + 1}: take {capsule.Name} from Neow. It gives Juzu Bracelet.";
            var match = new RunOccurrence("relic", Juzu, slot, $"Neow / {capsule.Name}", 1, 0, 4, text);
            if (From(c, maps, 0, maps[0].StartingMapPoint, start, 0, false, lastAct, [], [match], [text], cancellationToken) is { } hit)
                return hit;
        }

        // Otherwise it has to be picked up along the way. The route search finds every place a
        // route could get it, and the rest of the run is walked from there.
        var getJuzu = c with
        {
            ChestStreak = 0, ChestStreakJuzu = false, RunItems = [new("relic", Juzu)], RunSearchUnknownRooms = true,
            RunSearchThroughAct = lastAct + 1, RunSearchMaxStates = Math.Max(c.RunSearchMaxStates, 250_000),
        };
        return RunSearch.Find(seed, getJuzu, null, cancellationToken, (found, act, point, state) =>
        {
            // A fixed chest that gives the bracelet is the streak's first room.
            int streak = point.PointType == MapPointType.Treasure ? 1 : 0;
            return From(c, maps, act, SamePoint(maps[act], point), state.Unknown.Clone(), streak, state.PreviousWasShop, lastAct,
                found.Route, found.Matches, found.Instructions, cancellationToken) is { } hit
                ? hit with { PriorDraws = found.PriorDraws, GoldBudget = found.GoldBudget,
                    DeckChecks = found.DeckChecks, RelicRules = found.RelicRules }
                : null;
        });
    }

    /// <summary>The route search builds its own copy of the map; this is the same room on ours.</summary>
    private static MapPoint SamePoint(ActMap map, MapPoint point) =>
        map.GetAllMapPoints().FirstOrDefault(p => p.Coord == point.Coord) ?? map.BossMapPoint;

    private static IEnumerable<(int Slot, NeowRelic Capsule)> JuzuCapsules(ulong seed, SearchCriteria c)
    {
        if (c.Modifiers.Count > 0) yield break;
        var offers = NeowGenerator.PredictAllOffers(seed, c.Context);
        for (int slot = 0; slot < offers.Length; slot++)
            foreach (var relic in new[] { offers[slot].Curse, offers[slot].Positive1, offers[slot].Positive2 })
            {
                if (NeowRelicPayload.ShapeOf(relic.Slug) != RelicPayloadShape.Capsule) continue;
                if (c.NeowPicks.Any(p => p.Slot == slot && p.RelicSlug != relic.Slug)) continue;
                if (NeowRelicPayload.Capsule(c.Rules, seed, slot, c.Characters, c.Unlocks, c.PlayerUnlocks, relic.Slug)
                    .Any(r => r.Slug == Juzu)) yield return (slot, relic);
            }
    }

    /// <summary>Walks from one room to the end of <paramref name="lastAct"/>, looking for the streak in each act.</summary>
    private static RunSearchWitness? From(SearchCriteria c, ActMap[] maps, int firstAct, MapPoint from,
        UnknownRoomState start, int streak, bool afterShop, int lastAct,
        RunRouteStep[] route, RunOccurrence[] matches, string[] instructions, CancellationToken cancellationToken)
    {
        bool juzu = c.ChestStreakJuzu;
        var entries = new List<Entry> { new(start, route) };
        for (int act = firstAct; act <= lastAct; act++)
        {
            bool first = act == firstAct;
            var point = first ? from : maps[act].StartingMapPoint;
            var next = new Dictionary<int, Entry>();
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entry.State.EnterAct(act);
                var end = Walk(point, entry.State, first ? streak : 0, c.ChestStreak, juzu, c.RunSearchFirstRun, out var boss);
                // A bracelet from the boss itself leaves nothing of this act to walk.
                if (first && point.PointType == MapPointType.Boss) boss[0] = new(point, 0, 0, null);
                if (end is not null)
                {
                    var steps = Replay(act, end, entry.State, first && afterShop, juzu, c.RunSearchFirstRun, out _);
                    return Witness(c, [.. entry.Route, .. steps], matches, instructions);
                }
                if (act == lastAct) continue;
                foreach (var (rolls, node) in boss)
                {
                    // Only how many ? rooms were visited carries into the next act.
                    if (next.ContainsKey(entry.State.Visited + rolls)) continue;
                    var steps = Replay(act, node, entry.State, first && afterShop, juzu, c.RunSearchFirstRun, out var after);
                    next[after.Visited] = new(after, [.. entry.Route, .. steps]);
                }
            }
            entries = next.Values.ToList();
        }
        return null;
    }

    private static RunSearchWitness Witness(SearchCriteria c, RunRouteStep[] route, RunOccurrence[] matches, string[] instructions)
    {
        int act = route[^1].Act;
        int length = route.Reverse().TakeWhile(s => s.Act == act && s.Room == "Treasure").Count();
        var streak = route[^length..];
        var lines = new List<string>
        {
            $"{length} chests in a row in Act {act}, rows {streak[0].Row} to {streak[^1].Row}: "
                + string.Join(", ", streak.Select(s => $"row {s.Row} column {s.Column} ({(s.FromUnknown ? "?" : "chest")})")) + ".",
            "Visit exactly the rooms on this route. Every ? room you visit uses up one roll, so adding or skipping one changes all later ? rooms.",
            c.ChestStreakJuzu
                ? "Once you have Juzu Bracelet, ? rooms can no longer be fights. Keep it for the rest of the route."
                : "Do not pick up Juzu Bracelet before the streak. It changes what ? rooms become.",
        };
        if (!c.RunSearchFirstRun)
            lines.Add("This assumes a profile that has already started a run. A brand new profile's first three ? rooms are fixed by the tutorial.");
        lines.AddRange(instructions);
        var chests = streak.Select((s, i) => new RunOccurrence("chest", "treasure", 0, "Chest", s.Act, s.Row, s.Column,
            $"Act {s.Act}, row {s.Row}, column {s.Column}: chest {i + 1} of {length}{(s.FromUnknown ? ", from a ? room" : "")}."));
        return new([.. matches, .. chests], route, lines.ToArray(), Coverage, []);
    }

    // ---- Odds --------------------------------------------------------------------------------------

    /// <summary>
    /// Expected matches per seed, from real maps and the ?-room probabilities. Rare streaks never show
    /// up in a sample of whole seeds, but the maps and the rolls are independent, so the maps can be
    /// sampled and the rolls worked out. Counts every place a streak could start, and one set of rolls
    /// can serve several, so for short streaks this overstates the chance by up to about 1.8 times. Assumes the bracelet is already in hand when it is allowed.
    /// </summary>
    public static double Probability(SearchCriteria c, CancellationToken cancellationToken = default, int samples = 1200)
    {
        var chain = ChainOdds(RollsNeeded(c.ChestStreak), c.ChestStreakJuzu);
        double total = 0;
        var gate = new Lock();
        // Maps with room for a long streak are rare, so this takes many to settle.
        Parallel.For(0, samples, new ParallelOptions { CancellationToken = cancellationToken }, i =>
        {
            double here = 0;
            var visited = new HashSet<int> { 0 };
            foreach (var map in Maps(SeedCodec.RunSeedFromIndex((ulong)i * 2654435761UL), c))
            {
                var starts = ChainStarts(map, c.ChestStreak, out var ends);
                // Arriving with a different number of ? rooms behind you reads different rolls.
                here += visited.Count * starts.Sum(n => chain[n]);
                visited = visited.SelectMany(v => ends.Select(e => v + e)).ToHashSet();
            }
            lock (gate) total += here;
        });
        return Math.Min(1, total / samples);
    }

    /// <summary>The numbers of ? rooms after which this map lets a long enough run of ? rooms begin.</summary>
    private static HashSet<int> ChainStarts(ActMap map, int wanted, out HashSet<int> ends)
    {
        var starts = new HashSet<int>();
        ends = [];
        // Before counts ? rooms ahead of the current run, Run its own, and Length includes the chest.
        var row = new HashSet<(MapPoint Point, int Before, int Run, int Length)> { (map.StartingMapPoint, 0, 0, 0) };
        while (row.Count > 0)
        {
            var next = new HashSet<(MapPoint, int, int, int)>();
            foreach (var at in row)
            foreach (var child in at.Point.Children)
            {
                if (child.PointType == MapPointType.Boss) { ends.Add(at.Before + at.Run); continue; }
                if (child.PointType is MapPointType.Unknown or MapPointType.Treasure)
                {
                    int q = child.PointType == MapPointType.Unknown ? 1 : 0;
                    if (at.Length + 1 >= wanted) starts.Add(at.Before);
                    next.Add((child, at.Before, at.Run + q, at.Length + 1));
                    // The run may also begin at this room, leaving out the ones before it.
                    next.Add((child, at.Before + at.Run, q, 1));
                }
                else next.Add((child, at.Before + at.Run, 0, 0));
            }
            row = next;
        }
        return starts;
    }

    /// <summary>Odds of <paramref name="rolls"/> straight ? chests starting after n ? rooms in this act.</summary>
    private static double[] ChainOdds(int rolls, bool juzu)
    {
        var result = new double[MaxRolls];
        var states = new Dictionary<(int Fight, int Chest), double> { [(1, 1)] = 1 };
        for (int n = 0; n < result.Length; n++)
        {
            var next = new Dictionary<(int, int), double>();
            foreach (var ((fight, chest), weight) in states)
            {
                double fightOdds = juzu ? 0 : Math.Min(1, fight * 0.1);
                double chestOdds = Math.Min(1 - fightOdds, chest * 0.02);
                // After the first chest every window is 0.02 wide, while there is still room for one.
                if (juzu || fight + rolls - 1 <= 9) result[n] += weight * chestOdds * Math.Pow(0.02, rolls - 1);
                void Add((int, int) key, double p) { if (p > 0) next[key] = next.GetValueOrDefault(key) + weight * p; }
                Add((1, chest + 1), fightOdds);
                Add((juzu ? 1 : fight + 1, 1), chestOdds);
                Add((juzu ? 1 : fight + 1, chest + 1), 1 - fightOdds - chestOdds);
            }
            states = next;
        }
        return result;
    }
}
