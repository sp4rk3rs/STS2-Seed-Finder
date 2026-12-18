using Sts2.SeedFinder.Core.Cards;

namespace Sts2.SeedFinder.Core;

public sealed record RequirementImpact(string Change, double? FactorLow, double? FactorHigh,
    double MeanSeedsLow, double? MeanSeedsHigh, string? Note)
{
    /// <summary>The factor is exact arithmetic, so a better baseline moves the seed counts and not it.</summary>
    internal bool Paired { get; init; }
    /// <summary>Nothing was measured for this row.</summary>
    internal bool Unmeasured { get; init; }
}

internal static class RequirementInsights
{
    private sealed record Candidate(string Label, SearchCriteria Criteria, bool Custom);

    public static RequirementImpact[] Analyze(SearchCriteria c, SearchOddsEstimate baseline, CancellationToken ct)
    {
        var candidates = new List<Candidate>();
        foreach (var row in c.Specialized.Distinct())
            candidates.Add(new($"Accept any Specialized card for {Slot(row.Slot)} instead of {CardCatalog.Display(row.Card)}",
                c with { Specialized = c.Specialized.Where(x => x != row).ToArray() }, true));
        foreach (var row in c.StartingCards.Distinct())
        {
            candidates.Add(new($"Remove {Slot(row.Slot)} {row.Modifier}: {CardCatalog.Display(row.Card)}",
                c with { StartingCards = c.StartingCards.Where(x => x != row).ToArray() }, true));
            if(row.Count>1) candidates.Add(new($"Reduce {Slot(row.Slot)} {row.Modifier}: {CardCatalog.Display(row.Card)} from {row.Count} to {row.Count-1} copies",
                c with { StartingCards=c.StartingCards.Select(x=>x==row ? x with {Count=row.Count-1} : x).ToArray() },true));
        }
        if (c.StartingCards.Select(w=>w.Card).Distinct().Count() > 1 && c.StartingCardMatch == CardMatchMode.All)
            candidates.Add(new("Use ANY selected starting card instead of ALL", c with { StartingCardMatch = CardMatchMode.Any }, true));
        foreach (var row in c.Cards.Distinct())
        {
            candidates.Add(new($"Remove {Slot(row.Slot)} reward: {CardCatalog.Display(row.Card)} (fight {row.Fight})",
                c with { Cards = c.Cards.Where(x => x != row).ToArray() }, false));
            if(row.Count>1) candidates.Add(new($"Reduce {Slot(row.Slot)} reward: {CardCatalog.Display(row.Card)} from {row.Count} to {row.Count-1} copies",
                c with {Cards=c.Cards.Select(x=>x==row ? x with {Count=row.Count-1} : x).ToArray()},false));
        }
        foreach (var row in c.AllStar.Distinct())
            candidates.Add(new($"Remove {Slot(row.Slot)} All Star: {CardCatalog.Display(row.Card)}",
                c with { AllStar = c.AllStar.Where(x => x != row).ToArray() }, false));
        foreach (var row in c.Draft.Distinct())
            candidates.Add(new($"Remove {Slot(row.Slot)} Draft: {CardCatalog.Display(row.Card)}",
                c with { Draft = c.Draft.Where(x => x != row).ToArray() }, false));
        if (c.ChestStreak > 2)
            candidates.Add(new($"Ask for {c.ChestStreak - 1} chests in a row instead of {c.ChestStreak}", c with { ChestStreak = c.ChestStreak - 1 }, false));
        if (c.ChestTotal > 2)
            candidates.Add(new($"Ask for {c.ChestTotal - 1} chests in total instead of {c.ChestTotal}", c with { ChestTotal = c.ChestTotal - 1 }, false));
        if (c.EliteCount > 1)
            candidates.Add(new($"Ask for {c.EliteCount - 1} elites on one route instead of {c.EliteCount}", c with { EliteCount = c.EliteCount - 1 }, false));
        if (c.GoldTotal > 200)
            candidates.Add(new($"Ask for {c.GoldTotal - 100:N0} gold in total instead of {c.GoldTotal:N0}", c with { GoldTotal = c.GoldTotal - 100 }, false));
        if (c.Act1 is not null) candidates.Add(new("Allow either Act 1 map", c with { Act1 = null }, false));
        foreach (var row in c.NeowCriteria)
            candidates.Add(new("Remove " + row, c with { Relic = null, NeowRelicsWanted = c.NeowCriteria.Where(x => x != row).ToArray() }, false));
        foreach (var row in c.Ancients)
            candidates.Add(new("Remove " + row, c with { Ancients = c.Ancients.Where(x => x != row).ToArray() }, false));
        foreach (var row in c.Bosses)
            candidates.Add(new("Remove " + row, c with { Bosses = c.Bosses.Where(x => x != row).ToArray() }, false));
        foreach (var row in c.Events)
            candidates.Add(new("Remove " + row, c with { Events = c.Events.Where(x => x != row).ToArray() }, false));
        foreach (var row in c.ShopRelicsWanted)
            candidates.Add(new("Remove " + row, c with { ShopRelicsWanted = c.ShopRelicsWanted.Where(x => x != row).ToArray() }, false));
        foreach (var row in c.ChestRelicsWanted)
            candidates.Add(new("Remove " + row, c with { ChestRelicsWanted = c.ChestRelicsWanted.Where(x => x != row).ToArray() }, false));

        SearchOddsEstimate? customBaseline = candidates.Any(x => x.Custom) ? Basic(CustomOnly(c), ct) : null;
        var result = new List<RequirementImpact>();
        // Custom cards need only arithmetic. Additional filters require sampling, so cap their
        // sensitivity work while keeping all custom-card requirements visible.
        int sampled = 0;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (!candidate.Custom && sampled++ >= (c.RunItems.Count>0 || RouteGoals.Wanted(c) ? 3 : 12)) continue;
            try
            {
                if (candidate.Custom)
                {
                    var after = Basic(CustomOnly(candidate.Criteria), ct);
                    // Pair the same model policies before/after. Unchanged additional-filter
                    // factors cancel, so these comparisons need no repeated sample scans.
                    double a = after.ProbabilityLow / customBaseline!.ProbabilityLow;
                    double b = after.ProbabilityHigh / customBaseline.ProbabilityHigh;
                    double low = Math.Min(a, b), high = Math.Max(a, b);
                    result.Add(new(candidate.Label, low, high,
                        baseline.MeanSeedsLow * (customBaseline.ProbabilityHigh / after.ProbabilityHigh),
                        baseline.MeanSeedsHigh * (customBaseline.ProbabilityLow / after.ProbabilityLow),
                        "Seed-count comparison; changing requirements can also change scan speed.") { Paired = true });
                }
                else
                {
                    var after = Basic(candidate.Criteria, ct);
                    double low = after.ProbabilityLow / baseline.ProbabilityHigh;
                    double? high = baseline.ProbabilityLow > 0 ? after.ProbabilityHigh / baseline.ProbabilityLow : null;
                    result.Add(new(candidate.Label, low > 0 ? low : null, high,
                        after.MeanSeedsLow, after.MeanSeedsHigh,
                        low == 0 || high is null ? "Too few sample matches to measure the effect precisely." : "Approximate comparison from sampled odds."));
                }
            }
            catch (ArgumentException)
            {
                // Removing a payload/pick dependency can make an otherwise valid search's
                // hypothetical settings incoherent. Explain that row instead of failing all odds.
                result.Add(new(candidate.Label, null, null, baseline.MeanSeedsLow, baseline.MeanSeedsHigh,
                    "This change also needs another dependent requirement adjusted.") { Unmeasured = true });
            }
        }
        return Ranked(result);
    }

    /// <summary>The same comparisons against a better figure for the search itself.</summary>
    internal static RequirementImpact[] Rebase(RequirementImpact[] rows, SearchOddsEstimate now) =>
        Ranked(rows.Select(row =>
        {
            if (row.Unmeasured) return row with { MeanSeedsLow = now.MeanSeedsLow, MeanSeedsHigh = now.MeanSeedsHigh };
            if (row.Paired) return row with { MeanSeedsLow = now.MeanSeedsLow / row.FactorHigh!.Value,
                MeanSeedsHigh = now.MeanSeedsHigh / row.FactorLow!.Value };
            double? low = row.MeanSeedsHigh is { } most ? now.MeanSeedsLow / most : null;
            double? high = now.MeanSeedsHigh / row.MeanSeedsLow;
            return row with { FactorLow = low, FactorHigh = high,
                Note = low is null || high is null ? "Too few sample matches to measure the effect precisely." : "Approximate comparison from sampled odds." };
        }));

    private static RequirementImpact[] Ranked(IEnumerable<RequirementImpact> rows)
    {
        return rows.OrderByDescending(x => x.FactorLow.HasValue
            ? x.FactorHigh.HasValue ? Math.Sqrt(x.FactorLow.Value) * Math.Sqrt(x.FactorHigh.Value) : x.FactorLow.Value : 0).ToArray();
    }

    private static string Slot(int slot) => slot < 0 ? "any player" : $"P{slot + 1}";
    internal static SearchCriteria CustomOnly(SearchCriteria c) => c with { Relic = null, NeowRelicsWanted = [],
        AllStar = [], Draft = [], ChestStreak = 0, ChestStreakJuzu = false, ChestTotal = 0, EliteCount = 0, GoldTotal = 0, Act1 = null, Ancients = [], Bosses = [], Events = [], Cards = [], ShopRelicsWanted = [], ChestRelicsWanted = [] };
    internal static bool AsksNothing(SearchCriteria c) =>
        c.NeowCriteria.Count == 0 && c.Act1 is null && !c.NeedsRun && c.Cards.Count == 0
        && c.ShopRelicsWanted.Count == 0 && c.Specialized.Count == 0 && c.StartingCards.Count == 0
        && c.AllStar.Count == 0 && c.Draft.Count == 0 && c.ChestStreak == 0 && c.ChestTotal == 0 && !RouteGoals.Wanted(c);
    private static SearchOddsEstimate Basic(SearchCriteria c, CancellationToken ct) => AsksNothing(c)
        ? new("model", true, 1, 1, 1, 1, 1, 1, 0, 0, []) : SearchOddsPredictor.EstimateBasic(c, ct);
}
