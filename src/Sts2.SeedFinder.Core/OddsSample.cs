namespace Sts2.SeedFinder.Core;

/// <summary>
/// What a large sample should count for one search, and what the count is multiplied by.
/// <paramref name="Criteria"/> is normally the whole search, with both factors 1. Starting cards or
/// a chest streak too rare to turn up even in the large sample are left out of it and carried as
/// the factor their own arithmetic gives.
/// </summary>
public sealed record OddsSamplePlan(SearchCriteria Criteria, double FactorLow, double FactorHigh,
    SearchOddsEstimate Quick, string[] Notes)
{
    public bool Whole => FactorLow == 1 && FactorHigh == 1;
}

/// <summary>How far the large sample behind an estimate has got.</summary>
/// <param name="State">"running", "paused" while something else has the computer, or why it ended:
/// "exact" when there was nothing to count, "failed", "full", "enough" matches for a close figure, or "time" for settings too slow to check in full.</param>
public sealed record OddsSampling(long Samples, long Goal, long Hits, string State, double Seconds, string Engine);
