using System.Diagnostics;
using Sts2.SeedFinder.Core;

namespace Sts2.SeedFinder.Gpu;

/// <summary>
/// One search that starts on the CPU at once and moves to the GPU if it is still going when the
/// GPU can take it.
///
/// Finding a device and compiling kernels takes seconds, and a common match is found on the CPU in
/// milliseconds. Nothing tells the two kinds of search apart more cheaply than trying, so every
/// search opens on the CPU and what it finds there decides whether a GPU is worth preparing.
///
/// The range is cut at the handover and neither side sees the other's part, so a search still
/// examines every seed exactly once.
/// </summary>
/// <param name="planner">Created only if a search turns out to need it.</param>
public sealed class StagedSearch(Lazy<GpuSearchPlanner> planner)
{
    /// <summary>How long a search has the CPU even when a GPU is ready. The easiest are over by then.</summary>
    private const double CpuFirstSeconds = 0.2;

    /// <summary>How long before a GPU that is not ready starts being prepared.</summary>
    private const double PrepareAfterSeconds = 1;

    /// <summary>About what preparing one takes. A search with less than this left stays where it is.</summary>
    private const double WarmUpSeconds = 8;

    /// <summary>
    /// Cores left to the search while the GPU is prepared. Compiling is the bottleneck then and a
    /// search on every core made it three times slower, which costs a rare search far more than
    /// the few seeds the CPU would have checked meanwhile.
    /// </summary>
    private const int CoresWhileWarming = 2;

    /// <summary>The first index the GPU took, or null while the CPU has done it all.</summary>
    public ulong? HandedOverAt { get; private set; }

    /// <summary>These criteria have no GPU filter, or there is no usable GPU.</summary>
    public bool Declined { get; private set; }

    /// <summary>The CPU time a search still needs, going by what it has done so far.</summary>
    public static double SecondsLeft(double seconds, ulong seeds, int found, ulong seedsLeft, int wanted)
    {
        if (seeds == 0) return double.MaxValue;
        double range = seconds / seeds * seedsLeft;
        return found == 0 ? range : Math.Min(range, seconds / found * wanted);
    }

    /// <summary>What runs the next batch, and on how many cores (null for all of them).</summary>
    public static (GpuPlan Plan, int? Cores) Next(
        GpuSearchPlanner planner, SearchCriteria criteria, ulong start, ulong count, double secondsSoFar, double secondsLeft,
        CancellationToken cancellationToken, SearchProgress? progress, out IEnumerable<ulong>? candidates)
    {
        candidates = null;
        if (secondsSoFar < CpuFirstSeconds) return (GpuPlan.Warming, null);
        bool worthIt = secondsSoFar >= PrepareAfterSeconds && secondsLeft > WarmUpSeconds;
        var plan = planner.PlanNow(criteria, start, count, cancellationToken, out candidates, progress, prepare: worthIt);
        return (plan, plan == GpuPlan.Warming && worthIt ? Math.Min(CoresWhileWarming, Environment.ProcessorCount) : null);
    }

    public IEnumerable<SeedHit> Run(
        SearchCriteria criteria, ulong start, ulong count, int maxResults,
        CancellationToken cancellationToken = default, SearchProgress? progress = null)
    {
        SeedSearcher.Validate(criteria);
        var clock = Stopwatch.StartNew();
        ulong next = start, left = count, size = 4096;
        int wanted = maxResults;
        while (left > 0 && wanted > 0 && !cancellationToken.IsCancellationRequested)
        {
            ulong span = Math.Min(size, left);
            IEnumerable<ulong>? candidates = null;
            int? cores = null;
            double soFar = clock.Elapsed.TotalSeconds, toGo = SecondsLeft(soFar, next - start, maxResults - wanted, left, wanted);
            if (planner.IsValueCreated || soFar >= PrepareAfterSeconds && toGo > WarmUpSeconds)
            {
                (var plan, cores) = Next(planner.Value, criteria, next, left, soFar, toGo, cancellationToken, progress, out candidates);
                if (plan == GpuPlan.Ready) HandedOverAt = next;
                if (plan == GpuPlan.Declined) Declined = true;
                // Either way there is nothing more to wait for: one scan does the rest.
                if (plan != GpuPlan.Warming) span = left;
            }

            double began = clock.Elapsed.TotalSeconds;
            foreach (var hit in SeedSearcher.Search(criteria, next, span, wanted, cancellationToken, candidates, progress, cores))
            {
                wanted--;
                yield return hit;
            }
            next += span;
            left -= span;

            // A fifth of a second at a time: long enough to keep every core busy, short enough that
            // a GPU which has become ready is not left waiting.
            double seconds = Math.Max(clock.Elapsed.TotalSeconds - began, 1e-4);
            size = (ulong)Math.Clamp(span * 0.2 / seconds, 4096, span * 4.0);
        }
    }
}
