using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;

namespace Sts2.SeedFinder.Core;

public sealed record SearchOddsEstimate(
    string Method, bool Complete, double ProbabilityLow, double ProbabilityHigh,
    double MeanSeedsLow, double? MeanSeedsHigh, double Seeds95Low, double? Seeds95High,
    int Samples, int Hits, string[] Notes)
{
    public double? SeedSpace { get; init; }
    public string? SeedSpaceExact { get; init; }
    public RequirementImpact[] Impacts { get; init; } = [];
    /// <summary>How fast this search is expected to run here, or null before anything has been measured.</summary>
    public double? SeedsPerSecond { get; init; }
    /// <summary>The large background sample this came from, or null for the quick first figure.</summary>
    public OddsSampling? Sampling { get; init; }
}

/// <summary>
/// Planning estimates, separate from the search hot path. Custom modes use pool probabilities;
/// other criteria use a small CPU sample of the complete predicate, without inventing a rate
/// when there are no hits. RNG draws and player streams are treated as independent random draws.
/// </summary>
public static class SearchOddsPredictor
{
    public static SearchOddsEstimate Estimate(SearchCriteria c, CancellationToken cancellationToken = default)
    {
        var estimate = EstimateBasic(c, cancellationToken);
        return estimate with { Impacts = RequirementInsights.Analyze(c, estimate, cancellationToken) };
    }

    /// <summary>
    /// Where every sample starts. Fixed and well inside the space, so repeated edits give the same
    /// figure without sampling the start of a user's actual saved range.
    /// </summary>
    public static ulong SampleStart(ulong space, ulong count) => Math.Min(1329023578038374493UL, space - count);

    /// <summary>
    /// What to count in a sample of <paramref name="goal"/> seeds to improve on
    /// <paramref name="quick"/>, or null when there is nothing to gain: the figure is already exact
    /// arithmetic, or it is arithmetic for something too rare to see in that many seeds.
    /// </summary>
    public static OddsSamplePlan? PlanSample(SearchCriteria c, SearchOddsEstimate quick, ulong goal, CancellationToken ct = default)
    {
        if (quick.Method == "model" && quick.ProbabilityHigh <= quick.ProbabilityLow * 1.02) return null;
        var whole = new OddsSamplePlan(c, 1, 1, quick, []);
        bool modelled = c.StartingCards.Count > 0 || c.Specialized.Count > 0 || c.ChestStreak > 0;
        // Counting the search itself needs no assumption about how its parts go together.
        if (!modelled || quick.ProbabilityLow * goal >= 100) return whole;
        var rest = c with { StartingCards = [], Specialized = [], ChestStreak = 0, ChestStreakJuzu = false };
        // A streak that needs the bracelet has no arithmetic for getting it, only a count can tell.
        if (c.ChestStreakJuzu) return whole;
        if (RequirementInsights.AsksNothing(rest)) return null;
        var model = Calculate(RequirementInsights.CustomOnly(c) with { RunItems = [], ChestStreak = c.ChestStreak }, ct);
        return new(rest, model.ProbabilityLow, model.ProbabilityHigh, quick,
            [.. model.Notes, "Starting cards or chest streaks this rare are worked out, not counted. The other filters were counted in the sample, and the two are multiplied as if independent."]);
    }

    /// <summary>The estimate that <paramref name="hits"/> matches in <paramref name="samples"/> seeds gives.</summary>
    public static SearchOddsEstimate Refine(OddsSamplePlan plan, long samples, long hits)
    {
        var (low, high) = Interval(samples, hits);
        string counted = hits == 0
            ? $"No matches in {samples:N0} sampled seeds, so the odds are rarer than that can measure. Only the least number of seeds to expect is shown."
            : $"Counted by running the real check on {samples:N0} seeds. The range is the 95% statistical uncertainty of that count. It is not a countdown or a guarantee.";
        var result = Result(plan.Whole ? "sample" : "model+sample", true, low * plan.FactorLow, high * plan.FactorHigh,
            (int)samples, (int)hits, [.. plan.Notes, counted]);
        return result with
        {
            SeedSpace = plan.Quick.SeedSpace, SeedSpaceExact = plan.Quick.SeedSpaceExact,
            SeedsPerSecond = plan.Quick.SeedsPerSecond,
            Impacts = RequirementInsights.Rebase(plan.Quick.Impacts, result),
        };
    }

    internal static SearchOddsEstimate EstimateBasic(SearchCriteria c, CancellationToken cancellationToken)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var estimate = Calculate(c, cancellationToken);
        return estimate with { SeedsPerSecond = estimate.Samples > 0 ? estimate.Samples / Math.Max(watch.Elapsed.TotalSeconds, 1e-3) : null,
            SeedSpace = (double?)SeedCodec.SpaceSize(c.SeedLength),
            SeedSpaceExact = SeedCodec.SpaceSize(c.SeedLength)?.ToString() };
    }

    private static SearchOddsEstimate Calculate(SearchCriteria c, CancellationToken cancellationToken)
    {
        SeedSearcher.Validate(c);
        if (c.ChestStreak > 0) return Streak(c, cancellationToken);
        if (c.ChestTotal > 0) return Total(c, cancellationToken);
        bool custom = c.StartingCards.Count > 0 || c.Specialized.Count > 0;
        if (!custom) return Sample(c, cancellationToken);

        double low = 1, high = 1;
        var notes = new List<string>();
        if (c.Specialized.Where(w => w.Slot >= 0).GroupBy(w => w.Slot)
            .Any(g => g.Select(w => w.Card).Distinct().Count() > 1))
            throw new ArgumentException("Specialized gives only one card type per player. These requirements conflict.");
        foreach (var group in c.StartingCards.GroupBy(w => (w.Slot, w.Modifier)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wants = group.GroupBy(w=>w.Card).Select(g=>g.OrderByDescending(w=>w.Count).First()).ToArray();
            var wanted = wants.Select(w=>w.Card).ToArray();
            var odds = Slots(c, group.Key.Slot, slot =>
            {
                // Draft rolls the whole reward pool by rarity, so nothing Basic or Ancient can land.
                var pool = StartingDeckGenerator.Pool(c.Rules, group.Key.Modifier, c.Characters[slot],
                        c.UnlocksFor(slot), c.IsMultiplayer, c.AddedCardPoolsFor(slot))
                    .Where(x => x.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare).ToArray();
                var available = wanted.Where(w => pool.Any(card => card.TypeName == w)).ToArray();
                var counts = available.Select(card=>wants.First(w=>w.Card==card).Count).ToArray();
                if (c.StartingCardMatch == CardMatchMode.All && available.Length != wanted.Length) return (0d, 0d);
                if (group.Key.Modifier == RunModifier.Insanity)
                {
                    double p = counts.Any(n=>n>1) ? CopyOdds.Uniform(pool.Length,counts,30,c.StartingCardMatch)
                        : Uniform(pool.Length, available.Length, 30, c.StartingCardMatch);
                    return (p, p);
                }
                int[] sizes = [pool.Count(x => x.Rarity == CardRarity.Common),
                    pool.Count(x => x.Rarity == CardRarity.Uncommon), pool.Count(x => x.Rarity == CardRarity.Rare)];
                int[] targets = [available.Count(w => pool.First(x => x.TypeName == w).Rarity == CardRarity.Common),
                    available.Count(w => pool.First(x => x.TypeName == w).Rarity == CardRarity.Uncommon),
                    available.Count(w => pool.First(x => x.TypeName == w).Rarity == CardRarity.Rare)];
                return counts.Any(n=>n>1) ? CopyOdds.Draft(sizes,
                    available.Select(w=>(int)pool.First(x=>x.TypeName==w).Rarity-(int)CardRarity.Common).ToArray(),
                    counts,c.Ascension,c.StartingCardMatch) : Draft(sizes, targets, c.Ascension, c.StartingCardMatch);
            });
            low *= odds.Low; high *= odds.High;
        }
        foreach (var want in c.Specialized.Distinct())
        {
            var odds = Slots(c, want.Slot, slot =>
            {
                var pool = SpecializedPayload.Pool(c.Rules, c.Characters[slot], c.UnlocksFor(slot), c.IsMultiplayer);
                double p = pool.Any(x => x.TypeName == want.Card) ? 1d / pool.Length : 0;
                return (p, p);
            });
            low *= odds.Low; high *= odds.High;
        }
        bool onlyCustom = c.Act1 is null && c.NeowCriteria.Count == 0 && c.Cards.Count == 0
            && c.AllStar.Count == 0 && c.Draft.Count == 0
            && !c.NeedsRun && c.ShopRelicsWanted.Count == 0 && c.ChestRelicsWanted.Count == 0 && !RouteGoals.Wanted(c);
        if (c.StartingCards.Any(w => w.Modifier == RunModifier.Draft))
            notes.Add("Draft allows one pick per round. The range reflects uncertainty about which offered cards can be picked together.");
        if (c.StartingCards.Any(w=>w.Count>1))
            notes.Add("Copy counts are minimums. ALL needs every requested copy; ANY needs one selected card's full count. Draft copies must be available in different rounds.");
        notes.Add("Model estimate, assuming random independent RNG draws and player streams. Shared or overlapping requirements can affect the odds. It is not a countdown or a guarantee.");
        if (onlyCustom) return Result("model", true, low, high, 0, 0, notes.ToArray());
        // Additional criteria are sampled together to preserve their mutual dependencies.
        // Keep modifiers and prior-draw assumptions: later rewards must still start after Draft.
        var residual = Sample(c with { StartingCards = [], Specialized = [] }, cancellationToken);
        notes.Add("Additional filters are estimated together from a small sample, then combined with the starting-card model assuming independence. Correlations can change the result.");
        if (residual.Hits == 0)
            notes.Add("No sample seeds met the additional filters. The full match rate is too rare to measure reliably; only optimistic seed-count limits are shown.");
        return Result("model+sample", true, low * residual.ProbabilityLow, high * residual.ProbabilityHigh,
            residual.Samples, residual.Hits, notes.ToArray());
    }

    private static SearchOddsEstimate Streak(SearchCriteria c, CancellationToken ct)
    {
        double p = ChestStreak.Probability(c, ct);
        if (p <= 0) throw new ArgumentException("No sampled map has enough ? rooms in a row for this many chests.");
        var notes = new List<string> { "Worked out from sampled maps and the game's ?-room odds, because streaks are too rare to sample directly. It is not a countdown or a guarantee." };
        // Overlap pulls the figure up and rare maps make it uneven, so it is shown as a range.
        double low = p / 2, high = Math.Min(1, p * 2);
        if (c.ChestStreakJuzu)
        {
            low = 0;
            notes.Add("This treats Juzu Bracelet as already in hand. Getting it in time is a further requirement, so expect to need many more seeds than shown.");
        }
        var rest = c with { ChestStreak = 0, ChestStreakJuzu = false };
        if (RequirementInsights.AsksNothing(rest)) return Result("model", true, low, high, 0, 0, notes.ToArray());
        var others = Calculate(rest, ct);
        notes.AddRange(others.Notes);
        return Result("model+sample", true, low * others.ProbabilityLow, high * others.ProbabilityHigh, others.Samples, others.Hits, notes.ToArray());
    }

    /// <summary>
    /// Totals are common enough to sample whole seeds, so this counts matches rather than working
    /// the odds out. The range is the sample's own uncertainty, not a model's.
    /// </summary>
    private static SearchOddsEstimate Total(SearchCriteria c, CancellationToken ct)
    {
        const int samples = 400;
        double p = ChestTotal.Probability(c, ct, samples);
        int hits = (int)Math.Round(p * samples);
        var notes = new List<string> { "Measured by walking the routes of sampled seeds, not modelled. It is not a countdown or a guarantee." };
        if (hits == 0)
            notes.Add("No sampled seed reached this many chests, so the rate is below roughly one in " + samples + ". Only optimistic seed-count limits are shown.");
        // A count out of a few hundred: widen by its own sampling error, generously at the low end.
        double spread = Math.Sqrt(Math.Max(hits, 1)) / samples;
        double low = Math.Max(0, p - 2 * spread), high = Math.Min(1, p + 2 * spread);
        var rest = c with { ChestTotal = 0 };
        if (RequirementInsights.AsksNothing(rest)) return Result("sample", true, low, high, samples, hits, notes.ToArray());
        var others = Calculate(rest, ct);
        notes.AddRange(others.Notes);
        return Result("sample", true, low * others.ProbabilityLow, high * others.ProbabilityHigh, others.Samples, others.Hits, notes.ToArray());
    }

    private static (double Low, double High) Slots(SearchCriteria c, int slot,
        Func<int, (double Low, double High)> probability)
    {
        if (slot >= 0) return probability(slot);
        // Avoid cancellation for extremely small probabilities.
        if (c.PlayerCount == 1) return probability(0);
        double low = 0, high = 0;
        for (int s = 0; s < c.PlayerCount; s++)
        {
            var p = probability(s);
            low += (1 - low) * p.Low; high += (1 - high) * p.High;
        }
        return (low, high);
    }

    internal static double Uniform(int pool, int wanted, int draws, CardMatchMode mode)
    {
        if (wanted == 0 || pool == 0) return 0;
        if (mode == CardMatchMode.Any) return AtLeastOne(wanted / (double)pool, draws);
        if (wanted > draws || wanted > pool) return 0;
        // DP counts distinct requested types seen. Positive terms remain accurate for tiny rates.
        var p = new double[wanted + 1]; p[0] = 1;
        for (int draw = 0; draw < draws; draw++)
        {
            var next = new double[p.Length];
            for (int seen = 0; seen <= wanted; seen++)
            {
                double newCard = (wanted - seen) / (double)pool;
                next[seen] += p[seen] * (1 - newCard);
                if (seen < wanted) next[seen + 1] += p[seen] * newCard;
            }
            p = next;
        }
        return p[wanted];
    }

    private static (double Low, double High) Draft(int[] sizes, int[] targets, int ascension, CardMatchMode mode)
    {
        double rare = ascension >= CardRewardGenerator.Scarcity ? 0.0149f : 0.03f;
        double[] weights = [1 - rare - 0.37f, 0.37f, rare];
        // The current pools always have more than three entries of every rarity.
        // Apply the game's wrapping fallback if an unlocked pool lacks a rarity entirely.
        for (int r = 0; r < 3; r++) if (sizes[r] == 0 && weights[r] > 0)
        {
            for (int step = 1; step <= 3; step++)
            {
                int to = (r + step) % 3;
                if (sizes[to] == 0) continue;
                weights[to] += weights[r]; weights[r] = 0; break;
            }
        }

        double Avoid(int common, int uncommon, int rares)
        {
            int[] missing = [common, uncommon, rares], taken = [0, 0, 0];
            double Walk(int draw)
            {
                if (draw == 3) return 1;
                double sum = 0;
                for (int r = 0; r < 3; r++)
                {
                    int left = sizes[r] - taken[r];
                    if (left <= 0) continue;
                    double chance = weights[r] * (left - missing[r]) / left;
                    if (chance <= 0) continue;
                    taken[r]++; sum += chance * Walk(draw + 1); taken[r]--;
                }
                return Math.Clamp(sum, 0, 1);
            }
            return Walk(0);
        }

        int total = targets.Sum();
        if (total == 0) return (0, 0);
        if (mode == CardMatchMode.Any)
        {
            double p = AtLeastOne(1 - Avoid(targets[0], targets[1], targets[2]), 10);
            return (p, p);
        }
        if (total > 10) return (0, 0);
        // Always pick a remaining requested rare if offered, otherwise uncommon, then common.
        // This policy is achievable, so its success probability cannot exceed optimal picking.
        var states = new Dictionary<(int C, int U, int R), double> { [(targets[0], targets[1], targets[2])] = 1 };
        var transition = new Dictionary<(int C, int U, int R), double[]>();
        for (int round = 0; round < 10; round++)
        {
            var next = new Dictionary<(int C, int U, int R), double>();
            foreach (var (state, value) in states)
            {
                var (common, uncommon, rares) = state;
                if (!transition.TryGetValue(state, out var chance))
                {
                    double none = Avoid(common, uncommon, rares), noRare = Avoid(0, 0, rares), noRareOrUncommon = Avoid(0, uncommon, rares);
                    transition[state] = chance = [none, Math.Max(0, 1 - noRare),
                        Math.Max(0, noRare - noRareOrUncommon), Math.Max(0, noRareOrUncommon - none)];
                }
                void Add((int C, int U, int R) key, double weight)
                { if (weight > 0) next[key] = next.GetValueOrDefault(key) + value * weight; }
                Add(state, chance[0]);
                if (rares > 0) Add((common, uncommon, rares - 1), chance[1]);
                if (uncommon > 0) Add((common, uncommon - 1, rares), chance[2]);
                if (common > 0) Add((common - 1, uncommon, rares), chance[3]);
            }
            states = next;
        }
        double lower = states.GetValueOrDefault((0, 0, 0));
        // Union bound over injective assignments of selected cards to the ten rounds.
        double upper = 1;
        for (int i = 0; i < total; i++) upper *= 10 - i;
        double marginalLimit = 1;
        for (int r = 0; r < 3; r++)
        {
            int[] single = [0, 0, 0]; single[r] = 1;
            double offered = 1 - Avoid(single[0], single[1], single[2]);
            upper *= Math.Pow(offered, targets[r]);
            if (targets[r] > 0) marginalLimit = Math.Min(marginalLimit, AtLeastOne(offered, 10));
        }
        upper = Math.Min(upper, marginalLimit);
        return (lower, Math.Clamp(Math.Max(lower, upper), 0, 1));
    }

    private static SearchOddsEstimate Sample(SearchCriteria c, CancellationToken ct)
    {
        ulong space = SeedCodec.SpaceSize(c.SeedLength) ?? throw new ArgumentException("Seed space is too large to estimate.");
        int count = (int)Math.Min(c.RunItems.Count>0 ? 128UL : c.GoldTotal>0 ? 512UL : 4096UL, space);
        ulong start = SampleStart(space, (ulong)count);
        int hits = SeedSearcher.Search(c, start, (ulong)count, int.MaxValue, cancellationToken: ct).Count();
        ct.ThrowIfCancellationRequested();
        var (low, high) = Interval(count, hits);
        return Result("sample", true, low, high, count, hits,
            [hits == 0 ? $"No matches in the {count:N0}-seed sample. The full search may still find seeds; this sample cannot measure very rare requirements. Only an optimistic seed-count limit is shown."
                : "Sample estimate with a 95% statistical interval. Rare searches need more evidence; this is not a countdown or a guarantee."]);
    }

    /// <summary>The 95% range for a rate seen as <paramref name="hits"/> in <paramref name="count"/>.</summary>
    private static (double Low, double High) Interval(long count, long hits)
    {
        if (hits == 0) return (0, AtLeastOne(1 - Math.Pow(0.05, 1d / count), 1));
        const double z = 1.959963984540054;
        double n = count, p = hits / n, denominator = 1 + z * z / n;
        double centre = (p + z * z / (2 * n)) / denominator;
        double margin = z * Math.Sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / denominator;
        return (Math.Max(0, centre - margin), Math.Min(1, centre + margin));
    }

    private static SearchOddsEstimate Result(string method, bool complete, double low, double high, int samples, int hits, string[] notes)
    {
        if (high <= 0) throw new ArgumentException("These starting-card requirements cannot be satisfied together.");
        return new(method, complete, low, high, 1 / high, low > 0 ? 1 / low : null,
            Seeds95(high), low > 0 ? Seeds95(low) : null, samples, hits, notes);
    }

    private static double Seeds95(double probability) => probability >= 1 ? 1
        : Math.Ceiling(probability < 1e-6 ? Math.Log(20) / probability : Math.Log(0.05) / Math.Log(1 - probability));

    private static double AtLeastOne(double p, int draws)
    {
        double result = 0;
        for (int i = 0; i < draws; i++) result += (1 - result) * p;
        return result;
    }
}
