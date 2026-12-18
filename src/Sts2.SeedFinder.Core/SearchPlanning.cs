namespace Sts2.SeedFinder.Core;

public sealed record ScanPlan(int Matches, double Confidence, double ChanceLow, double ChanceHigh,
    double SeedsLow, double? SeedsHigh, bool FitsSeedSpace);

public sealed record ObservedOdds(double Checked, int Found, double? MeanSeeds,
    double ProbabilityLow, double ProbabilityHigh, double? MeanSeedsLow, double? MeanSeedsHigh,
    bool EnoughEvidence, string? Difference, string Note);

/// <summary>Small arithmetic-only calculations; never evaluate seeds or touch checkpoints.</summary>
public static class SearchPlanning
{
    public static ScanPlan Plan(double low, double high, int matches, double confidence, double count, double? space = null)
    {
        if (!double.IsFinite(low) || !double.IsFinite(high) || low < 0 || high > 1 || high <= 0 || low > high
            || matches is < 1 or > 10_000 || confidence is <= 0 or >= 1 || !double.IsFinite(confidence)
            || count < 0 || !double.IsFinite(count)) throw new ArgumentException("Invalid scan planning settings.");
        double fast = SeedsFor(high, matches, confidence);
        double? slow = low > 0 ? SeedsFor(low, matches, confidence) : null;
        return new(matches, confidence, Chance(count, low, matches), Chance(count, high, matches), fast, slow,
            slow.HasValue && double.IsFinite(slow.Value) && (!space.HasValue || slow <= space));
    }

    public static double Chance(double count, double probability, int matches)
    {
        count = Math.Floor(count);
        if (count < matches || probability <= 0) return 0;
        if (probability >= 1) return 1;
        if (matches == 1) return -Expm1(count * LogMiss(probability));
        // Rare-event Poisson limit avoids subtracting enormous log-gamma values. Its error is
        // negligible relative to the probability model's uncertainty at this threshold.
        if (probability < 1e-5) return ProbabilityMath.GammaP(matches, count * probability);
        return ProbabilityMath.BetaP(matches, count - matches + 1, probability);
    }

    public static double SeedsFor(double probability, int matches, double confidence)
    {
        if (probability >= 1) return matches;
        if (probability <= 0) throw new ArgumentException("A positive probability is needed to size a scan.");
        if (matches == 1) return Math.Ceiling(LogMiss(confidence) / LogMiss(probability));
        if (probability < 1e-5)
            return Math.Max(matches, Math.Ceiling(ProbabilityMath.GammaQuantile(matches, confidence) / probability));
        double lower = matches - 1, upper = Math.Ceiling(Math.Max(matches, matches / probability));
        while (Chance(upper, probability, matches) < confidence) upper *= 2;
        for (int i = 0; i < 80 && upper - lower > 1; i++)
        {
            double middle = Math.Floor(lower + (upper - lower) / 2);
            if (Chance(middle, probability, matches) >= confidence) upper = middle; else lower = middle;
        }
        return Math.Ceiling(upper);
    }

    public static ObservedOdds Observe(double count, int found, SearchOddsEstimate prediction)
    {
        if (count <= 0) return new(0, found, null, 0, 1, null, null, false, null, "No completed batches yet.");
        if (found < 0 || found > count) throw new ArgumentException("Match count exceeds checked seeds.");
        double low = 0, high;
        if (found == 0) high = -Expm1(Math.Log(0.05) / count);
        else
        {
            // Jeffreys-prior binomial posterior. Bayesian intervals remain meaningful when a
            // search stops after a result target; fixed-sample error bars do not account for that.
            double mean = (found + 0.5) / (count + 1);
            if (count >= 1e6 && mean < 1e-4)
            {
                low = ProbabilityMath.GammaQuantile(found + 0.5, .025) / (count + 1);
                high = ProbabilityMath.GammaQuantile(found + 0.5, .975) / (count + 1);
            }
            else if (count >= 1e6 && mean > .9999)
            {
                low = 1 - ProbabilityMath.GammaQuantile(count - found + .5, .975) / (count + 1);
                high = 1 - ProbabilityMath.GammaQuantile(count - found + .5, .025) / (count + 1);
            }
            else
            {
                low = ProbabilityMath.BetaQuantile(found + .5, count - found + .5, .025);
                high = ProbabilityMath.BetaQuantile(found + .5, count - found + .5, .975);
            }
        }
        bool enough = found >= 20;
        string? difference = !enough ? null
            : low > prediction.ProbabilityHigh * 3 ? "Matches are substantially more common than predicted."
            : prediction.ProbabilityLow > 0 && high < prediction.ProbabilityLow / 3 ? "Matches are substantially rarer than predicted." : null;
        return new(count, found, found > 0 ? count / found : null, low, high,
            1 / high, low > 0 ? 1 / low : null, enough, difference,
            found == 0 ? "No matches yet. The uncertainty range does not mean that matching seeds are impossible."
                : enough ? "95% Bayesian uncertainty range from completed batches; prediction and observations can differ."
                : "95% Bayesian uncertainty range. Fewer than 20 matches: too little evidence to flag a prediction mismatch.");
    }

    private static double LogMiss(double p) => p < 1e-5 ? -p * (1 + p * (.5 + p / 3)) : Math.Log(1 - p);
    private static double Expm1(double x) => Math.Abs(x) < 1e-5 ? x * (1 + x * (.5 + x / 6)) : Math.Exp(x) - 1;
}

internal static class ProbabilityMath
{
    private static readonly double[] Lanczos = [676.5203681218851, -1259.1392167224028, 771.3234287776531,
        -176.6150291621406, 12.50734327868691, -.1385710952657201, 9.984369578019572e-6, 1.505632735149312e-7];

    private static double LogGamma(double z)
    {
        if (z < .5) return Math.Log(Math.PI) - Math.Log(Math.Sin(Math.PI * z)) - LogGamma(1 - z);
        z -= 1; double sum = .9999999999998099;
        for (int i = 0; i < Lanczos.Length; i++) sum += Lanczos[i] / (z + i + 1);
        double t = z + 7.5;
        return .9189385332046727 + (z + .5) * Math.Log(t) - t + Math.Log(sum);
    }

    public static double GammaP(double shape, double x)
    {
        if (x <= 0) return 0;
        if (!double.IsFinite(x) || x > shape + 100 * Math.Sqrt(shape) + 1000) return 1;
        double scale = Math.Exp(shape * Math.Log(x) - x - LogGamma(shape));
        if (x < shape + 1)
        {
            double term = 1 / shape, sum = term;
            for (int i = 1; i < 10_000; i++)
            { term *= x / (shape + i); sum += term; if (Math.Abs(term) < Math.Abs(sum) * 1e-14) break; }
            return Math.Clamp(scale * sum, 0, 1);
        }
        const double tiny = 1e-300;
        double b = x + 1 - shape, c = 1 / tiny, d = 1 / b, product = d;
        for (int i = 1; i < 10_000; i++)
        {
            double a = -i * (i - shape); b += 2;
            d = a * d + b; if (Math.Abs(d) < tiny) d = tiny;
            c = b + a / c; if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d; double change = d * c; product *= change;
            if (Math.Abs(change - 1) < 1e-14) break;
        }
        return Math.Clamp(1 - scale * product, 0, 1);
    }

    public static double GammaQuantile(double shape, double probability)
    {
        double lower = 0, upper = Math.Max(1, shape * 2 + 10);
        while (GammaP(shape, upper) < probability) upper *= 2;
        for (int i = 0; i < 80; i++)
        { double middle = (lower + upper) / 2; if (GammaP(shape, middle) < probability) lower = middle; else upper = middle; }
        return (lower + upper) / 2;
    }

    public static double BetaP(double a, double b, double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double scale = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1 - x));
        return Math.Clamp(x < (a + 1) / (a + b + 2)
            ? scale * Fraction(a, b, x) / a : 1 - scale * Fraction(b, a, 1 - x) / b, 0, 1);
    }

    public static double BetaQuantile(double a, double b, double probability)
    {
        double lower = 0, upper = 1;
        for (int i = 0; i < 80; i++)
        { double middle = (lower + upper) / 2; if (BetaP(a, b, middle) < probability) lower = middle; else upper = middle; }
        return (lower + upper) / 2;
    }

    private static double Fraction(double a, double b, double x)
    {
        const double tiny = 1e-300;
        double c = 1, d = 1 - (a + b) * x / (a + 1);
        if (Math.Abs(d) < tiny) d = tiny;
        d = 1 / d; double product = d;
        for (int i = 1; i <= 1000; i++)
        {
            double v = i * (b - i) * x / ((a + 2 * i - 1) * (a + 2 * i));
            d = 1 + v * d; if (Math.Abs(d) < tiny) d = tiny;
            c = 1 + v / c; if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d; product *= d * c;
            v = -(a + i) * (a + b + i) * x / ((a + 2 * i) * (a + 2 * i + 1));
            d = 1 + v * d; if (Math.Abs(d) < tiny) d = tiny;
            c = 1 + v / c; if (Math.Abs(c) < tiny) c = tiny;
            d = 1 / d; double change = d * c; product *= change;
            if (Math.Abs(change - 1) < 1e-14) break;
        }
        return product;
    }
}
