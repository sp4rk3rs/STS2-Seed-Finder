using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;

static class PredictorRegression
{
    public static void Run()
    {
        void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
        void Near(double actual, double expected, string name) => Check(Math.Abs(actual / expected - 1) < 1e-10, name);
        var basis = new SearchCriteria { Context = new NeowContext { Rules=Branch.Rules,PlayerCount = 1 }, Characters = [Character.Defect] };
        var pool = SpecializedPayload.Pool(Branch.Rules, Character.Defect, basis.Unlocks, false);
        int n = pool.Length;
        var insanity = basis with { Modifiers = [RunModifier.Insanity],
            StartingCards = [new(0, RunModifier.Insanity, pool[0].TypeName)] };
        var single = SearchOddsPredictor.Estimate(insanity);
        Near(single.ProbabilityLow, 1 - Math.Pow(1 - 1d/n, 30), "one Insanity card probability");
        var pair = insanity with { StartingCards = pool.Take(2).Select(x => new StartingCardCriterion(0, RunModifier.Insanity, x.TypeName)).ToArray() };
        Near(SearchOddsPredictor.Estimate(pair).ProbabilityLow,
            1 - 2 * Math.Pow(1 - 1d/n, 30) + Math.Pow(1 - 2d/n, 30), "two Insanity cards vs inclusion-exclusion");
        Near(SearchOddsPredictor.Estimate(pair with { StartingCardMatch = CardMatchMode.Any }).ProbabilityLow,
            1 - Math.Pow(1 - 2d/n, 30), "Insanity ANY");
        var thirty = insanity with { StartingCards = pool.Take(30).Select(x => new StartingCardCriterion(0, RunModifier.Insanity, x.TypeName)).ToArray() };
        double exact = 1; for (int i = 1; i <= 30; i++) exact *= i / (double)n;
        var rare = SearchOddsPredictor.Estimate(thirty);
        Near(rare.ProbabilityLow, exact, "30 distinct Insanity cards vs 30! / N^30");
        Check(double.IsFinite(rare.MeanSeedsLow) && rare.MeanSeedsLow > rare.SeedSpace, "tiny probability remains finite and exceeds seed space");
        Near(SearchOddsPredictor.Estimate(insanity with { StartingCards = [insanity.StartingCards[0], insanity.StartingCards[0]] }).ProbabilityLow,
            single.ProbabilityLow, "duplicate selections do not demand duplicate copies");

        var specialized = basis with { Modifiers = [RunModifier.Specialized], Specialized = [new(0, "Voltaic")] };
        Near(SearchOddsPredictor.Estimate(specialized).ProbabilityLow, 1d/n, "Specialized uses uniform pool odds");
        var combined = insanity with { Modifiers = [RunModifier.Insanity, RunModifier.Specialized], Specialized = specialized.Specialized };
        Near(SearchOddsPredictor.Estimate(combined).ProbabilityLow, single.ProbabilityLow / n, "combined modifiers multiply draw estimates");

        var draftCards = new[] { "Storm", "Subroutine", "Overclock", "EchoForm", "DoubleEnergy", "Tempest", "Thunder", "CreativeAi" };
        var draft = basis with { Modifiers = [RunModifier.Draft, RunModifier.Specialized], Specialized = specialized.Specialized,
            StartingCards = draftCards.Select(x => new StartingCardCriterion(0, RunModifier.Draft, x)).ToArray() };
        var estimate = SearchOddsPredictor.Estimate(draft);
        Check(estimate.Complete && estimate.ProbabilityLow > 0 && estimate.ProbabilityHigh >= estimate.ProbabilityLow,
            "Draft estimate has ordered positive range");
        Check(estimate.MeanSeedsLow > 1e9 && estimate.MeanSeedsHigh < 20e9, "eight-card Defect model in plausible billion-seed range");
        Check(SearchOddsPredictor.Estimate(draft with { Ascension = 7 }).ProbabilityHigh < estimate.ProbabilityHigh,
            "A7 rarity reduces rare-heavy Draft probability");
        var oneDraft = draft with { Specialized = [], StartingCards = [new(0,RunModifier.Draft,"Storm")] };
        int uncommonCount = pool.Count(card => card.Rarity == CardRarity.Uncommon);
        Near(SearchOddsPredictor.Estimate(oneDraft).ProbabilityLow,
            1 - Math.Pow(1 - 3d * (double)0.37f / uncommonCount, 10),
            "single Draft probability vs independent per-round symmetry formula");
        Near(SearchOddsPredictor.Estimate(oneDraft).ProbabilityLow,
            SearchOddsPredictor.Estimate(oneDraft with { StartingCardMatch = CardMatchMode.Any }).ProbabilityHigh,
            "one Draft card ALL and ANY agree");
        var extra = SearchOddsPredictor.Estimate(draft with { Cards = [new(0,"Storm",3)] });
        Check(extra.Complete && extra.Method == "model+sample" && extra.Samples == 4096
            && extra.ProbabilityHigh < estimate.ProbabilityHigh,
            "additional fight filters are sampled after the modifier draws and included in odds");
        var empirical = SearchOddsPredictor.Estimate(basis with { Act1 = "Overgrowth" });
        Check(empirical.Method == "sample" && empirical.Samples == 4096 && empirical.ProbabilityLow < .5 && empirical.ProbabilityHigh > .5,
            "full-predicate sampling captures Act 1 odds");
        var scarce = SearchOddsPredictor.Estimate(basis with { CardOrder = CardOrder.Unordered,
            Cards = pool.Where(x => x.Rarity == CardRarity.Uncommon).Take(8).Select(x => new CardCriterion(0,x.TypeName)).ToArray() });
        Check(scarce.Hits == 0 && scarce.ProbabilityLow == 0 && scarce.MeanSeedsHigh is null && scarce.ProbabilityHigh > 0,
            "zero sample matches report uncertainty instead of a fabricated odds floor");
        var multiplayer = specialized with { Context = new NeowContext { Rules=Branch.Rules,PlayerCount = 2 },
            Characters = [Character.Defect,Character.Defect], Specialized = [new(-1,"Voltaic")] };
        int mpPool = SpecializedPayload.Pool(Branch.Rules, Character.Defect, basis.Unlocks, true).Length;
        Near(SearchOddsPredictor.Estimate(multiplayer).ProbabilityLow, 1 - Math.Pow(1 - 1d/mpPool,2),
            "any-player Specialized uses union odds");
        Console.WriteLine($"Defect Draft + Voltaic model: 1 in {estimate.MeanSeedsLow:N0}–{estimate.MeanSeedsHigh:N0}; 95% scan {estimate.Seeds95Low:N0}–{estimate.Seeds95High:N0}");
        Console.WriteLine("PASS predictor regression suite");
    }
}
