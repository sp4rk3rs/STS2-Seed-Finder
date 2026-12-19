using System.Diagnostics;
using System.Text.Json;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;
using Sts2.SeedFinder.Web;

/// <summary>
/// Searches that begin with no GPU and get one part way. Each must find exactly the seeds of one
/// plain CPU scan, and must really have changed over in the middle, or it proves nothing.
/// </summary>
static class HandoverRegression
{
    public static void Run()
    {
        // A handover needs a GPU to hand over to. Without one there is nothing to test.
        using (var probe = GpuSearchPlanner.Create())
            if (!probe.Available) { Console.WriteLine("SKIP handover, no usable GPU: " + probe.Status.Detail); return; }
        var solo = new SearchCriteria { Context = new NeowContext { Rules = Branch.Rules, PlayerCount = 1 }, Characters = [Character.Ironclad] };
        const ulong start = 1329023578038374493;
        // Each range takes the CPU seconds, so that there is something left to hand over.
        (string Name, SearchCriteria C, ulong Count)[] cases =
        [
            ("shop + chest", solo with { ShopRelicsWanted = [new(0, "orrery")], ChestRelicsWanted = [new(1, "vajra")] }, 2_500_000),
            ("streak", solo with { ChestStreak = 5 }, 40_000_000),
            ("Neow + card", solo with { Relic = NeowRelics.Find("silken_tress"), Cards = [new(0, "Anger"), new(0, "Inflame", 2)] }, 6_000_000),
        ];
        // The first planner is cold: its device is still being found when the first search begins.
        using var planner = GpuSearchPlanner.CreateInBackground();
        bool cold = true;
        foreach (var (name, c, count) in cases)
        {
            var clock = Stopwatch.StartNew();
            var whole = Set(SeedSearcher.Search(c, start, count, int.MaxValue));

            if (!cold)
            {
                // Compiled ahead, so that the search changes over as soon as it is allowed to.
                planner.TryPlan(c, start, 1000, default, out var few);
                SeedSearcher.Search(c, start, 1000, int.MaxValue, candidateIndices: few).Count();
            }
            var search = new StagedSearch(new Lazy<GpuSearchPlanner>(planner));
            clock.Restart(); double first = 0; var got = new List<string>();
            foreach (var hit in search.Run(c, start, count, int.MaxValue))
            { if (got.Count == 0) first = clock.Elapsed.TotalMilliseconds; got.Add(hit.Seed); }
            double all = clock.Elapsed.TotalSeconds;
            Same(name, got, whole);
            if (search.HandedOverAt is not { } at || at == start) throw new Exception($"{name}: never changed over in {count:N0} seeds, {all:N1} s");
            Console.WriteLine($"PASS {name}{(cold ? ", cold start" : "")}: {got.Count:N0} seeds in {count:N0}, all {all:N1} s; first match {first:N0} ms, GPU from seed {at - start:N0}");
            cold = false;

            // The same through saved searches, which hand over between batches.
            string dir = Path.Combine(TestStorage.Root, "handover-" + Guid.NewGuid().ToString("N"));
            var history = new SearchHistory(dir, planner, "test");
            string id = history.Create(c, JsonDocument.Parse("{}").RootElement, null, start, count, 10_000);
            bool onCpu = false; int pauses = 0;
            while (true)
            {
                Thread.Sleep(60);
                history.Pause(id); while (history.IsRunning) Thread.Sleep(2);
                var now = history.Read(id);
                if (now.Error is { } error) throw new Exception(error);
                if (now.Next > start && now.Engine == "CPU") onCpu = true;
                if (now.Next >= now.End) break;
                history.Resume(id); pauses++;
            }
            var final = history.Read(id);
            Same(name + ", saved", final.Seeds, whole);
            if (!onCpu || !final.Engine.StartsWith("GPU")) throw new Exception($"{name}: saved search never changed over ({final.Engine})");
            Console.WriteLine($"PASS {name}, saved search: {pauses} pauses, CPU then GPU, same seeds");
            try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // A result limit must hold across the pieces, and a search with no kernel must still finish.
        int limited = new StagedSearch(new Lazy<GpuSearchPlanner>(planner)).Run(cases[1].C, start, 50_000_000, 7).Count();
        if (limited != 7) throw new Exception($"asked for 7, got {limited}");
        var boxes = solo with { Relic = NeowRelics.Find("silken_tress"), Cards = [new(0, "Anger")], NeowPicks = [new(0, "scroll_boxes")] };
        var declined = new StagedSearch(new Lazy<GpuSearchPlanner>(planner));
        Same("declined", declined.Run(boxes, start, 600_000, int.MaxValue).Select(h => h.Seed).ToList(),
            Set(SeedSearcher.Search(boxes, start, 600_000, int.MaxValue)));
        if (!declined.Declined || declined.HandedOverAt is not null) throw new Exception("scroll boxes went to the GPU");
        Console.WriteLine("PASS result limit, and criteria the GPU declines");
    }

    private static HashSet<string> Set(IEnumerable<SeedHit> hits) => hits.Select(h => h.Seed).ToHashSet();

    private static void Same(string name, IReadOnlyCollection<string> got, HashSet<string> whole)
    {
        if (whole.Count == 0) throw new Exception(name + ": proves nothing, no seeds match");
        if (got.Count != whole.Count || !whole.SetEquals(got)) throw new Exception($"{name}: {got.Count} seeds against {whole.Count}");
    }
}
