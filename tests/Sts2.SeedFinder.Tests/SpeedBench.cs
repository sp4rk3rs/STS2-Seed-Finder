using System.Diagnostics;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Gpu;
using Sts2.SeedFinder.Web;

/// <summary>
/// Seeds per second on real saved searches, through the same planner and CPU check the app uses.
/// Prints a fingerprint of the matches and the candidate count, so two builds can be compared for
/// identical results. Usage: --bench [directory of saved searches] [only=id-prefix] [seconds=2]
/// </summary>
static class SpeedBench
{
    public static void Run(string[] args)
    {
        string directory = args.SkipWhile(a => a != "--bench").Skip(1).FirstOrDefault(a => !a.Contains('=') && !a.StartsWith("--"))
            ?? throw new ArgumentException("Give a directory of saved searches.");
        string Option(string name, string fallback) =>
            args.FirstOrDefault(a => a.StartsWith(name + "="))?[(name.Length + 1)..] ?? fallback;
        double target = double.Parse(Option("seconds", "2"));
        string[] only = Option("only", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        ulong fixedCount = ulong.Parse(Option("count", "0"));
        using var planner = GpuSearchPlanner.Create();
        Console.WriteLine($"Device: {planner.Status.DeviceName}");
        foreach (var file in Directory.GetFiles(directory, "*.json").Order())
        {
            string id = Path.GetFileName(file)[..8];
            if (only.Length > 0 && !only.Any(id.StartsWith)) continue;
            var saved = SearchHistory.ReadSaved(File.ReadAllText(file), SearchHistory.CreateJsonOptions())!;
            var c = saved.Criteria;
            try { SeedSearcher.Validate(c); } catch (ArgumentException ex) { Console.WriteLine($"{id} invalid: {ex.Message}"); continue; }
            const ulong start = 517368648923238720;
            if (args.Contains("--app"))
            {
                // The app's own loop: batches, checkpoints to disk, everything a running search pays.
                string temp = Path.Combine(TestStorage.Root, "bench-" + Guid.NewGuid().ToString("N"));
                var history = new SearchHistory(temp, planner, "test");
                string job = history.Create(c, System.Text.Json.JsonDocument.Parse("{}").RootElement, null, start, 1UL << 50, 10000);
                while (history.Read(job).Next - start < 1_000_000_000 && history.IsRunning) Thread.Sleep(50);   // compiled and up to speed
                ulong before = history.Read(job).Next; var clock = Stopwatch.StartNew();
                Thread.Sleep((int)(target * 1000));
                var now = history.Read(job); double seconds = clock.Elapsed.TotalSeconds;
                Console.WriteLine($"{id} app {(now.Next - before) / seconds,14:N0} seeds/s  found={now.Seeds.Length} status={now.Status} {now.Error}  {Describe(c)}");
                history.Pause(job);
                while (history.IsRunning) Thread.Sleep(20);
                Directory.Delete(temp, true);
                continue;
            }
            if (args.Contains("--phases"))
            {
                // Single-threaded time per seed in each part of a route search.
                var run = new Stopwatch(); var maps = new Stopwatch(); var find = new Stopwatch(); var state = new Stopwatch();
                int seeds = 3000; int hits = 0; double worst = 0;
                for (int i = -1500; i < seeds; i++)
                {
                    if (i == 0) { run.Reset(); maps.Reset(); find.Reset(); state.Reset(); worst = 0; hits = 0; }
                    ulong seed = SeedCodec.RunSeedFromIndex(start + (ulong)(i + 1500));
                    run.Start();
                    var made = Sts2.SeedFinder.Core.Acts.RunGenerator.GenerateRun(c.Rules, seed, c.Unlocks, c.IsMultiplayer, c.Characters,
                        ascension: c.Ascension, withShopRelics: true, playerUnlocks: c.PlayerUnlocks, withChestRelics: true);
                    run.Stop(); maps.Start();
                    for (int act = 0; act < c.RunSearchThroughAct; act++)
                        Sts2.SeedFinder.Core.Map.ActMap.Generate(c.Rules, seed, act, made.Acts[act].Act, c.IsMultiplayer, c.Ascension, false);
                    maps.Stop(); state.Start();
                    _ = new RouteRewardState(seed, c, new int[c.PlayerCount]);
                    state.Stop();
                    var one = Stopwatch.StartNew(); find.Start();
                    if (RunSearch.Find(seed, c, made) is not null) hits++;
                    find.Stop(); worst = Math.Max(worst, one.Elapsed.TotalMilliseconds);
                }
                Console.WriteLine($"{id} ms/seed: run {run.Elapsed.TotalMilliseconds / seeds:F3}, maps {maps.Elapsed.TotalMilliseconds / seeds:F3}, state {state.Elapsed.TotalMilliseconds / seeds:F3}, find {find.Elapsed.TotalMilliseconds / seeds:F3} (worst {worst:F1}), hits {hits}");
                continue;
            }
            if (args.Contains("--overhead"))
            {
                // What a batch costs before it has looked at anything.
                var clock = new Stopwatch(); double plan = 0;
                for (int i = 0; i < 60; i++)
                {
                    if (i == 10) { clock.Start(); plan = 0; }
                    var part = Stopwatch.StartNew();
                    planner.TryPlan(c, start, 1, default, out var one);
                    plan += part.Elapsed.TotalMilliseconds;
                    foreach (var _ in one!) { }
                }
                Console.WriteLine($"{id} per batch: {clock.Elapsed.TotalMilliseconds / 50:F2} ms, of which planning {plan / 50:F2} ms");
                continue;
            }
            (double Seconds, int Hits, ulong Print, bool Gpu) Once(ulong count)
            {
                var watch = Stopwatch.StartNew();
                bool gpu = planner.TryPlan(c, start, count, default, out var candidates);
                ulong print = 0; int hits = 0;
                foreach (var hit in SeedSearcher.Search(c, start, count, int.MaxValue, candidateIndices: candidates))
                { print ^= GameHash.Deterministic(hit.Seed) * 0x9E3779B97F4A7C15UL; hits++; }
                return (watch.Elapsed.TotalSeconds, hits, print, gpu);
            }
            // Grow until one run takes a useful part of the target, then repeat that size.
            Once(64);   // compiles the kernel
            ulong n = fixedCount > 0 ? fixedCount : 64;
            var r = Once(n);
            // Launch sizes are still being learned on the first long run, so size from the second.
            for (int settled = 0; fixedCount == 0 && settled < 3 && n < 1UL << 42;)
            {
                if (r.Seconds >= target / 2) settled++;
                n = (ulong)Math.Max(64, n * Math.Clamp(target / Math.Max(r.Seconds, 1e-4), 0.5, 32)); r = Once(n);
            }
            var runs = new[] { r, Once(n), Once(n) };
            if (runs.Any(x => x.Print != r.Print || x.Hits != r.Hits)) throw new Exception("Results changed between runs");
            double median = runs.Select(x => x.Seconds).Order().ElementAt(1);
            Console.WriteLine($"{id} {(r.Gpu ? "GPU" : "CPU")} {n / median,14:N0} seeds/s  count={n} hits={r.Hits} print={r.Print:X16}  {Describe(c)}");
        }
    }

    private static string Describe(SearchCriteria c)
    {
        var parts = new List<string>();
        if (c.ChestStreak > 0) parts.Add($"streak {c.ChestStreak}{(c.ChestStreakJuzu ? " bracelet" : "")}");
        if (c.StartingCards.Count > 0) parts.Add("start " + string.Join("+", c.StartingCards.Select(x => $"{x.Card}x{x.Count}")));
        if (c.Specialized.Count > 0) parts.Add("specialized");
        if (c.Ancients.Count > 0) parts.Add("ancient");
        if (c.Bosses.Count > 0) parts.Add("boss");
        if (c.ShopRelicsWanted.Count > 0) parts.Add("shop");
        if (c.ChestRelicsWanted.Count > 0) parts.Add("chest relic");
        if (c.RunItems.Count > 0) parts.Add("route items " + string.Join("+", c.RunItems.Select(x => x.Item)));
        return string.Join(", ", parts);
    }
}
