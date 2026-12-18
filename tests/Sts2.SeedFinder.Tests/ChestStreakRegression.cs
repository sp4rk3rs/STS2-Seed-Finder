using System.Diagnostics;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;

internal static class ChestStreakRegression
{
    /// <summary>The longest streak on any path, by trying every path room by room with no shortcuts.</summary>
    private static int BruteForce(ulong seed, SearchCriteria c, bool juzu)
    {
        var acts = RunGenerator.SelectActs(c.Rules, seed, c.Unlocks, c.IsMultiplayer);
        var entries = new Dictionary<int, UnknownRoomState> { [0] = new(seed) };
        int longest = 0;
        for (int act = 0; act < acts.Length; act++)
        {
            var map = ActMap.Generate(c.Rules, seed, act, acts[act], c.IsMultiplayer, c.Ascension, act == 2 && c.Ascension >= 10);
            var next = new Dictionary<int, UnknownRoomState>();
            // Paths that agree on all of this have the same future, so only exact repeats are skipped.
            var tried = new HashSet<(MapPoint, int, int, bool)>();
            void Step(MapPoint at, UnknownRoomState state, int streak, bool shop)
            {
                if (!tried.Add((at, state.Visited, streak, shop))) return;
                foreach (var child in at.Children)
                {
                    if (child.PointType == MapPointType.Boss) { next.TryAdd(state.Visited, state); continue; }
                    var after = state; MapPointType? room = child.PointType;
                    if (room == MapPointType.Unknown)
                    { after = state.Clone(); room = after.Roll(UnknownRoomState.ShopBlocked(shop, child.Children), false, juzu); }
                    int now = room == MapPointType.Treasure ? streak + 1 : 0;
                    longest = Math.Max(longest, now);
                    Step(child, after, now, room == MapPointType.Shop);
                }
            }
            foreach (var entry in entries.Values) { tried.Clear(); var state = entry.Clone(); state.EnterAct(act); Step(map.StartingMapPoint, state, 0, false); }
            entries = next;
        }
        return longest;
    }

    public static void Run()
    {
        void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
        // Searches saved by the v0.111 builds carry a 40-epoch code, and must still load.
        var old = Sts2.SeedFinder.Core.Saves.UnlockCode.Decode("40-ffefffbfff");
        Check(old is not null && string.Join(", ", Sts2.SeedFinder.Core.Saves.UnlockCode.Missing(old)) == "Ironclad 7, Regent 7",
            "An unlock code saved before v0.115 means the same thing");
        foreach (int players in new[] { 1, 2 })
        {
            var basis = new SearchCriteria { Context = new NeowContext { Rules = Branch.Rules, PlayerCount = players },
                Characters = new[] { Character.Ironclad, Character.Silent }.Take(players).ToArray(), ChestStreak = 2 };
            var seen = new int[14];
            for (ulong index = 0; index < 600; index++)
            {
                ulong seed = SeedCodec.RunSeedFromIndex(index * 104729);
                int longest = BruteForce(seed, basis, false); seen[longest]++;
                for (int want = 2; want <= 3; want++)
                {
                    var hit = ChestStreak.Find(seed, basis with { ChestStreak = want });
                    if (hit is not null != longest >= want) throw new Exception($"Streak {want} on {index}: search {hit is not null}, every path {longest}");
                    if (hit is null) continue;
                    var tail = hit.Route.Reverse().TakeWhile(s => s.Room == "Treasure" && s.Act == hit.Route[^1].Act).ToArray();
                    if (tail.Length < want) throw new Exception("Witness route is shorter than its streak");
                }
                int withJuzu = BruteForce(seed, basis, true);
                for (int want = 3; want <= withJuzu; want++)
                    if (!ChestStreak.CouldMatch(seed, ChestStreak.RollsNeeded(want), true)) throw new Exception("Quick test rejected a bracelet streak");
            }
            Check(seen[2] > 0 && seen[1] > 0, $"{players}P: 600 seeds agree with trying every path (longest streaks seen: {string.Join(", ", seen.Select((n, i) => (n, i)).Where(x => x.n > 0).Select(x => $"{x.i}: {x.n}"))})");
        }

        var solo = new SearchCriteria { Context = new NeowContext { Rules = Branch.Rules, PlayerCount = 1 }, Characters = [Character.Ironclad] };
        using (var planner = GpuSearchPlanner.Create())
        {
            if (!planner.Available) Console.WriteLine("SKIP GPU comparison: " + planner.Status.DeviceName);
            else foreach (bool juzu in new[] { false, true })
            foreach (int want in new[] { 4, 5 })
            {
                const ulong start = 987654321012UL, count = 3_000_000;
                var c = solo with { ChestStreak = want, ChestStreakJuzu = juzu };
                if (!planner.TryPlan(c, start, count, default, out var candidates)) throw new Exception("GPU declined a streak search");
                var device = candidates!.ToHashSet();
                var cpu = new HashSet<ulong>();
                for (ulong i = start; i < start + count; i++)
                    if (ChestStreak.CouldMatch(SeedCodec.RunSeedFromIndex(i), ChestStreak.RollsNeeded(want), juzu)) cpu.Add(i);
                Check(cpu.Count > 0 && device.SetEquals(cpu), $"GPU and CPU keep the same {cpu.Count:N0} of 3,000,000 seeds (streak {want}, bracelet {juzu})");
            }

            foreach (var (want, count) in new[] { (4, 2_000_000UL) })
            {
                var c = solo with { ChestStreak = want };
                planner.TryPlan(c, 5000, count, default, out var candidates);
                int hits = SeedSearcher.Search(c, 5000, count, int.MaxValue, candidateIndices: candidates).Count();
                double expected = ChestStreak.Probability(c) * count;
                Check(hits > 20 && hits > expected / 2 && hits < expected * 1.5, $"Streak {want}: {hits} seeds found, within the odds estimate of {expected / 2:N0} to {expected * 1.5:N0}");
            }

            var withBracelet = solo with { ChestStreak = 4, ChestStreakJuzu = true };
            planner.TryPlan(withBracelet, 0, 30_000_000, default, out var juzuCandidates);
            var watch = Stopwatch.StartNew(); using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var found = SeedSearcher.Search(withBracelet, 0, 30_000_000, 3, limit.Token, candidateIndices: juzuCandidates).ToArray();
            Check(found.Length > 0, $"Bracelet streaks found: {string.Join(", ", found.Select(f => f.Seed))} in {watch.Elapsed.TotalSeconds:N1}s");
            foreach (var hit in found)
            {
                var witness = ChestStreak.Find(SeedCodec.RunSeed(hit.Seed), withBracelet)!;
                var bracelet = witness.Matches.First(m => m.Item == ChestStreak.Juzu);
                var chests = witness.Matches.Where(m => m.Kind == "chest").ToArray();
                // Any ? chest in the streak comes strictly after the bracelet.
                var rolled = witness.Route.Where(s => s.FromUnknown && chests.Any(m => m.Act == s.Act && m.Row == s.Row)).ToArray();
                if (rolled.Any(s => (s.Act, s.Row).CompareTo((bracelet.Act, bracelet.Row)) <= 0)) throw new Exception("Bracelet arrives too late");
                if (witness.Route.Any(s => s.FromUnknown && s.Room == "Monster" && (s.Act, s.Row).CompareTo((bracelet.Act, bracelet.Row)) > 0))
                    throw new Exception("A ? room became a fight with the bracelet in hand");
                Console.WriteLine($"  {hit.Seed}: {bracelet.Source}, act {bracelet.Act} row {bracelet.Row}; {witness.Instructions[0]}");
            }
            Check(true, "Every bracelet route gets the bracelet before its ? chests");
        }

        foreach (var (bad, why) in new[] { (solo with { ChestStreak = 11 }, "Juzu"), (solo with { ChestStreak = 14, ChestStreakJuzu = true }, "13"),
            (solo with { ChestStreak = 5, RunItems = [new("card", "anger", 0)] }, "combined") })
        {
            string message = "";
            try { SeedSearcher.Validate(bad); } catch (ArgumentException ex) { message = ex.Message; }
            Check(message.Contains(why), "Refused with a reason: " + message);
        }
        SeedSearcher.Validate(solo with { ChestStreak = 10 }); SeedSearcher.Validate(solo with { ChestStreak = 13, ChestStreakJuzu = true });
    }
}
