using System.Text.Json;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;
using Sts2.SeedFinder.Web;

static class PlanningRegression
{
    public static void Run()
    {
        void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
        void Near(double actual, double expected, string name, double tolerance = 1e-9)
            => Check(double.IsFinite(actual) && Math.Abs(actual - expected) <= tolerance, name);
        double Binomial(int n, double p, int k)
        {
            double sum = 0;
            for (int j = k; j <= n; j++)
            {
                double choose = 1;
                for (int i = 1; i <= j; i++) choose *= (n - i + 1d) / i;
                sum += choose * Math.Pow(p, j) * Math.Pow(1 - p, n - j);
            }
            return sum;
        }
        double Poisson(double lambda, int k)
        {
            double term = Math.Exp(-lambda), sum = term;
            for (int i = 1; i < k; i++) { term *= lambda / i; sum += term; }
            return 1 - sum;
        }
        Near(SearchPlanning.Chance(20, .1, 3), Binomial(20, .1, 3), "binomial tail vs independent enumeration");
        Near(SearchPlanning.Chance(20, .5, 10), Binomial(20, .5, 10), "balanced binomial tail");
        foreach (var p in new[] { .01, .2, .9 })
        foreach (var k in new[] { 1, 2, 25 })
        foreach (var q in new[] { .5, .95, .99 })
        {
            double n = SearchPlanning.SeedsFor(p, k, q);
            Check(SearchPlanning.Chance(n, p, k) >= q - 1e-12 && SearchPlanning.Chance(n - 1, p, k) < q + 1e-12,
                $"minimal scan for p={p}, target={k}, chance={q}");
        }
        Near(SearchPlanning.Chance(5e9, 1e-9, 2), Poisson(5, 2), "rare two-match scan vs Poisson sum");
        Near(SearchPlanning.Chance(30e9, 1e-9, 25), Poisson(30, 25), "rare 25-match scan vs Poisson sum");
        foreach (int k in new[] { 1, 25, 10000 })
        {
            double n = SearchPlanning.SeedsFor(1e-12, k, .95);
            Near(SearchPlanning.Chance(n, 1e-12, k), .95, "rare-event quantile target " + k, 1e-8);
        }
        Check(SearchPlanning.SeedsFor(1, 25, .99) == 25 && SearchPlanning.Chance(24, 1, 25) == 0,
            "certain matches still require target seed count");
        var plan = SearchPlanning.Plan(1e-9, 2e-9, 25, .95, 30e9, 1e18);
        Check(plan.SeedsHigh > 25e9 && plan.SeedsLow < plan.SeedsHigh && plan.ChanceHigh > plan.ChanceLow && plan.FitsSeedSpace,
            "multiple-result sizing uses target and conservative odds");
        Check(SearchPlanning.Plan(0, .001, 2, .95, 1000).SeedsHigh is null,
            "unknown low probability cannot produce guaranteed scan size");
        Check(!SearchPlanning.Plan(1e-30, 1e-30, 25, .95, 1000, 1e18).FitsSeedSpace,
            "rare plan beyond seed space flagged");
        Near(ProbabilityMath.BetaP(2, 2, .3), 3 * .3 * .3 - 2 * .3 * .3 * .3, "beta CDF vs polynomial");
        Near(ProbabilityMath.BetaQuantile(.5, .5, .025), Math.Pow(Math.Sin(Math.PI * .025 / 2), 2), "beta quantile vs arcsine law");

        var prediction = new SearchOddsEstimate("model", true, 1e-9, 2e-9, .5e9, 1e9, 1.5e9, 3e9, 0, 0, []);
        var empty = SearchPlanning.Observe(1e9, 0, prediction);
        Check(empty.ProbabilityLow == 0 && empty.ProbabilityHigh > 0 && empty.MeanSeedsHigh is null && empty.Difference is null,
            "no matches means uncertainty, not impossible odds");
        var lucky = SearchPlanning.Observe(100, 1, prediction);
        Check(!lucky.EnoughEvidence && lucky.Difference is null && lucky.ProbabilityHigh > lucky.ProbabilityLow,
            "early lucky hit does not flag model mismatch");
        var typical = SearchPlanning.Observe(20e9, 25, prediction);
        Check(typical.EnoughEvidence && typical.Difference is null && typical.ProbabilityLow < 1.25e-9 && typical.ProbabilityHigh > 1.25e-9,
            "observed odds align with prediction");
        Check(SearchPlanning.Observe(1e6, 25, prediction).Difference?.Contains("more common") == true,
            "well-supported common matches flag difference");
        Check(SearchPlanning.Observe(1e12, 25, prediction).Difference?.Contains("rarer") == true,
            "well-supported rare matches flag difference");
        var many = SearchPlanning.Observe(200e9, 250, prediction);
        Check(many.ProbabilityHigh - many.ProbabilityLow < typical.ProbabilityHigh - typical.ProbabilityLow,
            "uncertainty shrinks with more evidence");
        var dense = SearchPlanning.Observe(10_000_000, 5_000_000,
            prediction with { ProbabilityLow = .5, ProbabilityHigh = .5 });
        Check(dense.ProbabilityLow < .5 && dense.ProbabilityHigh > .5 && dense.Difference is null,
            "large dense batch posterior remains stable");

        var cards = new[] { "Storm", "Subroutine", "Overclock", "EchoForm", "DoubleEnergy", "Tempest", "Thunder", "CreativeAi" };
        var criteria = new SearchCriteria { Context = new NeowContext { Rules=Branch.Rules,PlayerCount = 1 }, Characters = [Character.Defect],
            Modifiers = [RunModifier.Draft, RunModifier.Specialized], Specialized = [new(0, "Voltaic")],
            StartingCards = cards.Select(x => new StartingCardCriterion(0, RunModifier.Draft, x)).ToArray() };
        var estimate = SearchOddsPredictor.Estimate(criteria);
        int poolCount = SpecializedPayload.Pool(Branch.Rules, Character.Defect, criteria.Unlocks, false).Length;
        var specialized = estimate.Impacts.Single(x => x.Change.StartsWith("Accept any Specialized"));
        Near(specialized.FactorLow!.Value, poolCount, "Specialized impact equals unlocked pool size");
        Near(specialized.FactorHigh!.Value, poolCount, "Specialized impact upper bound");
        var rare = estimate.Impacts.Single(x => x.Change.EndsWith("Echo Form"));
        var uncommon = estimate.Impacts.Single(x => x.Change.EndsWith("Storm"));
        Check(rare.FactorLow > uncommon.FactorLow, "rare Draft card contributes more difficulty");
        Check(estimate.Impacts[0].Change.StartsWith("Use ANY"), "ALL to ANY improvement ranked first");
        var any = SearchOddsPredictor.Estimate(criteria with { StartingCardMatch = CardMatchMode.Any });
        Near(estimate.Impacts[0].MeanSeedsLow, any.MeanSeedsLow, "ANY preview mean agrees with independent changed-query estimate", 1e-7);
        Near(estimate.Impacts[0].MeanSeedsHigh!.Value, any.MeanSeedsHigh!.Value, "ANY preview upper mean agrees with changed-query estimate", 1e-7);
        Check(any.Impacts.Where(x => x.Change.StartsWith("Remove")).All(x => x.FactorHigh < 1),
            "removing an ANY alternative increases difficulty");
        Check(criteria.StartingCards.Count == 8 && criteria.Specialized.Count == 1 && criteria.StartingCardMatch == CardMatchMode.All,
            "insights never mutate criteria");

        // A small CPU search verifies changed range/target persistence independently of the GPU.
        Environment.SetEnvironmentVariable("STS2_GPU", "off");
        using var planner = GpuSearchPlanner.Create();
        string dir = Path.Combine(TestStorage.Root, "sts2-planning-test-" + Guid.NewGuid().ToString("N"));
        using var ui = JsonDocument.Parse("{}");
        var history = new SearchHistory(dir, planner, "test");
        var easy = criteria with { StartingCards = [], Modifiers = [RunModifier.Specialized] };
        string id = history.Create(easy, ui.RootElement, "plan resume test", 0, 10000, 1);
        void Wait(SearchHistory h)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (h.IsRunning) { if (DateTime.UtcNow > deadline) throw new Exception("Search timeout"); Thread.Sleep(10); }
            if (h.Read(id).Error is {} error) throw new Exception(error);
        }
        Wait(history);
        var before = history.Read(id);
        Check(before.Next < before.End && before.Seeds.Length > 0, "result target leaves unchecked range");
        history.Resume(id, 10000, 2, true); Wait(history);
        var after = history.Read(id);
        Check(after.End == before.Next + 10000 && after.Target == before.Seeds.Length + 2 && after.ResultsPerRun == 2,
            "explicit replan starts new range at saved cursor even with same count");
        Check(after.Seeds.Take(before.Seeds.Length).SequenceEqual(before.Seeds)
            && after.Seeds.Distinct().Count() == after.Seeds.Length, "resume retains matches without duplicates");
        var restored = new SearchHistory(dir, planner, "test");
        restored.Resume(id, 100, 10000); Wait(restored);
        var final = restored.Read(id);
        Check(final.End == after.Next + 100 && final.Next == final.End && final.ScanCount == 100,
            "new scan count persisted and exhausted from next unchecked seed");
        Check(final.Seeds.ToHashSet().SetEquals(SeedSearcher.Search(easy, 0, final.Next, int.MaxValue).Select(x => x.Seed)),
            "replanned search equals uninterrupted scan of contiguous checked range");
        Console.WriteLine("PASS planning regression suite. Test checkpoint directory: " + dir);
    }
}
