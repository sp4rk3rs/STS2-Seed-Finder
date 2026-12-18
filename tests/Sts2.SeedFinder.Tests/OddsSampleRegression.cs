using System.Diagnostics;
using System.Text.Json;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;
using Sts2.SeedFinder.Web;

/// <summary>
/// The background odds sample. --odds-sample checks it; --odds-speed [only=name] [seconds=20] measures how far
/// each kind of filter gets on this machine.
/// </summary>
static class OddsSampleRegression
{
    private static SearchCriteria Solo => new() { Context = new NeowContext { Rules = Branch.Rules, PlayerCount = 1 }, Characters = [Character.Defect] };

    private static (string Name, SearchCriteria C)[] Cases()
    {
        var pool = SpecializedPayload.Pool(Branch.Rules, Character.Defect, Solo.Unlocks, false);
        var cards = pool.Where(x => x.Rarity == CardRarity.Uncommon).Select(x => x.TypeName).ToArray();
        return
        [
            ("act1", Solo with { Act1 = "Overgrowth" }),
            ("cards3", Solo with { Cards = cards.Take(3).Select((x, i) => new CardCriterion(0, x, i + 1)).ToArray() }),
            ("cards5any", Solo with { CardOrder = CardOrder.Unordered, Cards = cards.Take(5).Select(x => new CardCriterion(0, x)).ToArray() }),
            ("boss", Solo with { Bosses = [new(3, "queen")] , Cards = cards.Take(2).Select((x, i) => new CardCriterion(0, x, i + 1)).ToArray() }),
            ("draft4", Solo with { Modifiers = [RunModifier.Draft], StartingCards = cards.Take(4).Select(x => new StartingCardCriterion(0, RunModifier.Draft, x)).ToArray() }),
            ("draft+spec", Solo with { Modifiers = [RunModifier.Draft, RunModifier.Specialized], Specialized = [new(0, cards[0])],
                StartingCards = cards.Take(2).Select(x => new StartingCardCriterion(0, RunModifier.Draft, x)).ToArray(), Act1 = "Overgrowth" }),
            ("streak4", Solo with { ChestStreak = 4 }),
            ("streak6", Solo with { ChestStreak = 6 }),
            ("total6", Solo with { ChestTotal = 6 }),
            ("elites12", Solo with { EliteCount = 12 }),
            ("gold1500", Solo with { GoldTotal = 1500 }),
        ];
    }

    private static SearchOddsEstimate Follow(SearchHistory h, SearchCriteria c, double seconds, Action<SearchOddsEstimate>? each = null)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var e = h.SampleOdds(c, default);
            each?.Invoke(e);
            if (e.Sampling!.State is not ("running" or "paused") || clock.Elapsed.TotalSeconds > seconds) return e;
            Thread.Sleep(100);
        }
    }

    private static SearchHistory History(GpuSearchPlanner planner) =>
        new(Path.Combine(TestStorage.Root, "sts2-odds-test-" + Guid.NewGuid().ToString("N")), planner, "test");

    public static void Run()
    {
        void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
        using var planner = GpuSearchPlanner.Create();
        Console.WriteLine("Device: " + (planner.Available ? planner.Status.DeviceName : "none, CPU only"));
        var history = History(planner);
        var cases = Cases().ToDictionary(x => x.Name, x => x.C);
        ulong first = SearchOddsPredictor.SampleStart(SeedCodec.SpaceSize(12)!.Value, (ulong)OddsSampler.Goal);

        // The count has to be the search's own, whoever did the skipping.
        foreach (string name in new[] { "act1", "draft4", "draft+spec" })
        {
            var e = Follow(history, cases[name], 60); var s = e.Sampling!;
            Check(s.State == "enough" && s.Hits >= OddsSampler.EnoughHits, $"{name}: ends once the odds are settled ({s.Samples:N0} seeds, {s.Engine})");
            long part = Math.Min(s.Samples, 12_000_000);
            if (part == s.Samples)
                Check(SeedSearcher.Search(cases[name], first, (ulong)part, int.MaxValue).LongCount() == s.Hits, $"{name}: same matches as a plain CPU scan of the same seeds");
            Check(e.MeanSeedsHigh / e.MeanSeedsLow < 1.03, $"{name}: range is within a few percent");
            Check(history.QuickOdds(cases[name], default).Sampling!.State == "enough",
                $"{name}: choosing the same settings again keeps the measured odds");
        }

        // Against odds known exactly: one of n equally likely cards.
        var pool = SpecializedPayload.Pool(Branch.Rules, Character.Defect, Solo.Unlocks, false);
        var known = Solo with { Modifiers = [RunModifier.Specialized], Specialized = [new(0, pool[0].TypeName)] };
        var quick = SearchOddsPredictor.Estimate(known);
        Check(SearchOddsPredictor.PlanSample(known, quick, (ulong)OddsSampler.Goal) is null, "exact odds are left alone");
        var counted = SearchOddsPredictor.Refine(new OddsSamplePlan(known, 1, 1, quick, []), 2_000_000,
            SeedSearcher.Search(known, first, 2_000_000, int.MaxValue).LongCount());
        Check(counted.ProbabilityLow <= quick.ProbabilityLow * 1.01 && counted.ProbabilityHigh >= quick.ProbabilityLow * .99, "counted odds agree with exact odds");

        // Too rare to count whole: the cards stay arithmetic and only the rest is sampled.
        var rare = Solo with { Act1 = "Overgrowth", Modifiers = [RunModifier.Draft], StartingCards = pool.Where(x => x.Rarity == CardRarity.Rare).Take(7)
            .Select(x => new StartingCardCriterion(0, RunModifier.Draft, x.TypeName)).ToArray() };
        var rareQuick = SearchOddsPredictor.Estimate(rare);
        var plan = SearchOddsPredictor.PlanSample(rare, rareQuick, (ulong)OddsSampler.Goal)!;
        Check(plan.Criteria.StartingCards.Count == 0 && plan.Criteria.Modifiers.Contains(RunModifier.Draft) && !plan.Whole, "rare starting cards are multiplied in, not sampled");
        var rareNow = Follow(history, rare, 30);
        Check(rareNow.MeanSeedsLow >= rareQuick.MeanSeedsLow * .9 && rareNow.MeanSeedsHigh <= rareQuick.MeanSeedsHigh * 1.1, "and the result stays inside the quick range");

        var none = SearchOddsPredictor.Refine(new OddsSamplePlan(cases["cards5any"], 1, 1, quick, []), 1_000_000_000, 0);
        Check(none.ProbabilityLow == 0 && none.MeanSeedsHigh is null && none.MeanSeedsLow is > 3.3e8 and < 3.4e8, "no matches in a billion gives only a minimum");
        var one = SearchOddsPredictor.Refine(new OddsSamplePlan(cases["cards5any"], 1, 1, quick, []), 1_000_000_000, 1);
        Check(one.MeanSeedsLow < 1e9 && one.MeanSeedsHigh > 1e9, "one match in a billion gives a wide range around it");

        // A search never waits for, shares with, or is changed by a sample.
        var slow = cases["cards3"];
        history.SampleOdds(slow, default); Thread.Sleep(2500);
        long had = history.SampleOdds(slow, default).Sampling!.Samples;
        using var ui = JsonDocument.Parse("{}");
        var clock = Stopwatch.StartNew();
        string id = history.Create(cases["draft+spec"], ui.RootElement, null, 0, 3_000_000, 10_000);
        Check(clock.Elapsed.TotalSeconds < 2, $"a search starts {clock.Elapsed.TotalSeconds:F2}s into a running sample");
        bool refused = false;
        try { if (history.IsRunning) history.SampleOdds(slow, default); else refused = true; } catch (ArgumentException) { refused = true; }
        Check(refused, "no sample starts under a search");
        while (history.IsRunning) Thread.Sleep(20);
        Check(history.Read(id).Seeds.ToHashSet().SetEquals(SeedSearcher.Search(cases["draft+spec"], 0, 3_000_000, int.MaxValue).Select(x => x.Seed)),
            "that search finds exactly what it should");
        var back = history.SampleOdds(slow, default).Sampling!;
        Check(back.Samples >= had && back.State == "running", "the sample picks up where it stopped");
        history.QuickOdds(cases["total6"], default); history.SampleOdds(cases["total6"], default);
        Thread.Sleep(7000);
        var idle = history.QuickOdds(cases["total6"], default).Sampling!;
        Thread.Sleep(1000);
        Check(idle is { State: "paused", Samples: > 0, Seconds: < 7 } && history.QuickOdds(cases["total6"], default).Sampling!.Samples == idle.Samples,
            $"and stops when no page is asking ({idle.Seconds:F1}s)");
        Console.WriteLine("PASS odds sample suite");
    }

    public static void Speed(string[] args)
    {
        string Option(string name, string fallback) => args.FirstOrDefault(a => a.StartsWith(name + "="))?[(name.Length + 1)..] ?? fallback;
        string[] only = Option("only", "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        using var planner = GpuSearchPlanner.Create();
        var history = History(planner);
        Console.WriteLine("Device: " + planner.Status.DeviceName);
        var cases = Cases().ToList();
        string saved = Option("saved", "");
        if (saved != "")
            foreach (var file in Directory.GetFiles(saved, "*.json"))
                cases.Add((Path.GetFileName(file)[..8], SearchHistory.ReadSaved(File.ReadAllText(file), SearchHistory.CreateJsonOptions())!.Criteria));
        foreach (var (name, c) in cases)
        {
            if (only.Length > 0 && !only.Contains(name)) continue;
            try { SeedSearcher.Validate(c); } catch (ArgumentException ex) { Console.WriteLine($"{name} invalid: {ex.Message}"); continue; }
            var first = Stopwatch.StartNew();
            SearchOddsEstimate quick;
            try { quick = history.QuickOdds(c, default); } catch (ArgumentException ex) { Console.WriteLine($"{name}: {ex.Message}"); continue; }
            double took = first.Elapsed.TotalSeconds;
            var e = Follow(history, c, double.Parse(Option("seconds", "20")));
            history.StopSampling();
            var s = e.Sampling!;
            Console.WriteLine($"{name,-11} {s.State,-7} {s.Samples,13:N0} seeds {s.Hits,7:N0} hits {s.Seconds,6:F1}s {s.Engine} {s.Samples / Math.Max(s.Seconds, .001),13:N0}/s | quick {took:F1}s 1 in {quick.MeanSeedsLow:N0}-{quick.MeanSeedsHigh:N0} | now {e.Method} 1 in {e.MeanSeedsLow:N0}-{e.MeanSeedsHigh:N0}");
        }
    }
}
