using System.Diagnostics;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;

/// <summary>How long the GPU takes to join a search while that search is using the CPU.</summary>
static class WarmUpTiming
{
    public static void Run(string[] args)
    {
        var solo = new SearchCriteria { Context = new NeowContext { Rules = GameRules.Beta, PlayerCount = 1 }, Characters = [Character.Ironclad] };
        var c = args.Contains("neow") ? solo with { Relic = NeowRelics.Find("silken_tress") } : solo with { ShopRelicsWanted = [new(0, "orrery")], ChestRelicsWanted = [new(1, "vajra")] };
        int cores = args.Select(a => int.TryParse(a, out int n) ? n : 0).Max(); bool load = cores > 0;
        var w = Stopwatch.StartNew();
        using var planner = GpuSearchPlanner.CreateInBackground();
        using var stop = new CancellationTokenSource();
        var busy = load ? Task.Run(() => SeedSearcher.Search(c, 1000, 1_000_000_000, int.MaxValue, stop.Token, maxCores: cores).Count()) : Task.CompletedTask;
        long slowest = 0, started = 0;
        while (true)
        {
            long before = w.ElapsedMilliseconds;
            var plan = planner.PlanNow(c, 0, 1000, default, out _);
            slowest = Math.Max(slowest, w.ElapsedMilliseconds - before);
            if (started == 0 && planner.Status.Available) started = w.ElapsedMilliseconds;
            if (plan == GpuPlan.Ready) break;
            if (plan == GpuPlan.Declined) throw new Exception("declined " + planner.Status.Detail);
            Thread.Sleep(20);
        }
        Console.WriteLine($"cores={cores}: device {started} ms, ready {w.ElapsedMilliseconds} ms, slowest PlanNow {slowest} ms");
        stop.Cancel(); busy.Wait();
    }
}
