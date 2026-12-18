using System.Diagnostics;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;

/// <summary>Where the wait before a first match goes, in one long-lived process as the web server is.</summary>
static class StartupBench
{
    public static void Run()
    {
        var w = Stopwatch.StartNew();
        using (var engine = GpuEngine.TryCreate(out var status))
        {
            Console.WriteLine($"engine {w.ElapsedMilliseconds} ms ({status.DeviceName})");
            w.Restart(); GpuVerify.OnDevice(engine!); Console.WriteLine($"self-test {w.ElapsedMilliseconds} ms");
        }
        w.Restart();
        using var planner = GpuSearchPlanner.Create();
        Console.WriteLine($"second planner create {w.ElapsedMilliseconds} ms");
        var solo = new SearchCriteria { Context = new NeowContext { Rules = GameRules.Beta, PlayerCount = 1 }, Characters = [Character.Ironclad] };
        (string, SearchCriteria)[] kinds =
        [
            ("shop", solo with { ShopRelicsWanted = [new(0, "orrery")] }),
            ("card", solo with { Cards = [new(0, "Anger")] }),
            ("neow", solo with { Relic = NeowRelics.Find("silken_tress") }),
            ("chest", solo with { ChestRelicsWanted = [new(1, "vajra")] }),
            ("streak5", solo with { ChestStreak = 5 }),
        ];
        foreach (var (name, c) in kinds)
        for (int round = 1; round <= 2; round++)
        {
            w.Restart();
            bool gpu = planner.TryPlan(c, 1_000_000, 4_000_000, default, out var kept);
            long plan = w.ElapsedMilliseconds;
            SeedSearcher.Search(c, 1_000_000, 4_000_000, 1, default, kept).Count();
            long first = w.ElapsedMilliseconds;
            w.Restart(); SeedSearcher.Search(c, 1_000_000, 4_000_000, 1).Count();
            Console.WriteLine($"{name} round {round}: gpu={gpu} plan {plan} ms, first match {first} ms, plain CPU first match {w.ElapsedMilliseconds} ms");
        }
    }
}
