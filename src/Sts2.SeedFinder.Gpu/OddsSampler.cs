using System.Diagnostics;
using Sts2.SeedFinder.Core;

namespace Sts2.SeedFinder.Gpu;

/// <summary>
/// Counts matches in a billion seeds behind the page, so that an estimate which opened on a few
/// thousand becomes a measured one.
///
/// Every seed counted goes through the search's own check; the GPU only skips those it can rule out,
/// exactly as in a search. It ends early once there are enough matches that more would not change
/// the figure shown, or when the settings are too slow to check that many.
///
/// It is the least important thing the computer is doing. It works only while a page keeps asking
/// for it, leaves half the cores alone, and <see cref="Stop"/> clears it away before a search.
/// </summary>
public sealed class OddsSampler(GpuSearchPlanner planner)
{
    public const long Goal = 1_000_000_000;

    /// <summary>Puts the 95% range within about 1% either side, finer than the two digits shown.</summary>
    public const long EnoughHits = 40_000;

    /// <summary>Working time for one search's sample. Filters with no GPU test would take days for a billion.</summary>
    public const double MostSeconds = 120;

    /// <summary>How long after the last request it keeps going. A background tab asks once a second.</summary>
    private const double UnwatchedSeconds = 5;

    private const int Remembered = 64;

    private sealed class Entry(SearchOddsEstimate quick, OddsSamplePlan? plan)
    {
        public readonly SearchOddsEstimate Quick = quick;
        public readonly OddsSamplePlan? Plan = plan;
        public long Samples, Hits;
        public double Seconds;
        public string? Ended = plan is null ? "exact" : null;
        public string Engine = "CPU";
        public long Touched;
    }

    private readonly object _gate = new(), _stopping = new();
    private readonly Dictionary<string, Entry> _entries = [];
    private Entry? _current;
    private Task _worker = Task.CompletedTask;
    private CancellationTokenSource? _stop;

    /// <summary>Remember the quick figure for <paramref name="key"/>, which its sample starts from.</summary>
    public void Open(string key, SearchCriteria criteria, SearchOddsEstimate quick)
    {
        var entry = new Entry(quick, SearchOddsPredictor.PlanSample(criteria, quick, Goal)) { Touched = Stopwatch.GetTimestamp() };
        lock (_gate)
        {
            if (_entries.ContainsKey(key)) return;
            if (_entries.Count >= Remembered)
                _entries.Remove(_entries.Where(e => e.Value != _current).MinBy(e => e.Value.Touched).Key);
            _entries[key] = entry;
        }
    }

    /// <summary>
    /// The best estimate so far for <paramref name="key"/>, starting its sample or keeping it going.
    /// Null if <see cref="Open"/> has not been called for it, or that was long ago.
    /// </summary>
    public SearchOddsEstimate? Continue(string key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry)) return null;
            Interlocked.Exchange(ref entry.Touched, Stopwatch.GetTimestamp());
            if (entry.Ended is null && _worker.IsCompleted)
            {
                _current = entry;
                _stop = new CancellationTokenSource();
                var token = _stop.Token;
                _worker = Task.Factory.StartNew(() => Work(entry, token), CancellationToken.None,
                    TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            return Estimate(entry);
        }
    }

    /// <summary>The best estimate so far for <paramref name="key"/> without starting anything, or null.</summary>
    public SearchOddsEstimate? Known(string key)
    {
        lock (_gate) return _entries.TryGetValue(key, out var entry) ? Estimate(entry) : null;
    }

    /// <summary>Stop and wait until the device and cores are free. What was counted is kept.</summary>
    public void Stop()
    {
        // One at a time, so nobody is told it has stopped while another caller still waits for it.
        lock (_stopping)
        {
            Task worker;
            lock (_gate) { _stop?.Cancel(); worker = _worker; }
            worker.Wait();
        }
    }

    private SearchOddsEstimate Estimate(Entry e)
    {
        var sampling = new OddsSampling(e.Samples, Goal, e.Hits,
            e.Ended ?? (e == _current && !_worker.IsCompleted ? "running" : "paused"), e.Seconds, e.Engine);
        // The quick figure stands until this has looked at more than it did.
        var estimate = e.Plan is not null && e.Samples > e.Quick.Samples
            ? SearchOddsPredictor.Refine(e.Plan, e.Samples, e.Hits) : e.Quick;
        // A search has every core where this had half, so it goes at least as fast.
        double? speed = e.Plan?.Whole == true && e.Seconds >= 1 ? e.Samples / e.Seconds : null;
        if (speed > (estimate.SeedsPerSecond ?? 0)) estimate = estimate with { SeedsPerSecond = speed };
        return estimate with { Sampling = sampling };
    }

    private void Work(Entry e, CancellationToken stop)
    {
        try
        {
            var criteria = e.Plan!.Criteria;
            ulong first = SearchOddsPredictor.SampleStart(SeedCodec.SpaceSize(criteria.SeedLength)!.Value, (ulong)Goal);
            int half = Math.Max(1, Environment.ProcessorCount / 2);
            double size = 4096;
            while (e.Ended is null && !stop.IsCancellationRequested)
            {
                if (Stopwatch.GetElapsedTime(Interlocked.Read(ref e.Touched)).TotalSeconds > UnwatchedSeconds) return;
                long span = Math.Min((long)size, Goal - e.Samples);
                ulong start = first + (ulong)e.Samples;
                var watch = Stopwatch.StartNew();
                // The CPU opens, as in a search: anything common is settled before a kernel is ready.
                IEnumerable<ulong>? candidates = null;
                var plan = e.Seconds < 0.5 ? GpuPlan.Warming
                    : planner.PlanNow(criteria, start, (ulong)span, CancellationToken.None, out candidates);
                int cores = plan == GpuPlan.Warming && e.Seconds >= 0.5 ? Math.Min(2, half) : half;
                long hits = SeedSearcher.Search(criteria, start, (ulong)span, int.MaxValue, stop, candidates, maxCores: cores).LongCount();
                // A cancelled scan ends quietly and short, so what it found counts for nothing.
                if (stop.IsCancellationRequested) return;
                double seconds = watch.Elapsed.TotalSeconds;
                lock (_gate)
                {
                    e.Samples += span; e.Hits += hits; e.Seconds += seconds;
                    e.Engine = plan == GpuPlan.Ready ? "GPU" : "CPU";
                    e.Ended = e.Samples >= Goal ? "full" : e.Hits >= EnoughHits ? "enough" : e.Seconds >= MostSeconds ? "time" : null;
                }
                // Half a second at a time, and no further past the last match needed than it must go.
                double byHits = e.Hits == 0 ? Goal : 1.1 * (EnoughHits - e.Hits) * e.Samples / e.Hits;
                size = Math.Clamp(Math.Min(span * 0.5 / Math.Max(seconds, 0.001), byHits), 64, span * 16.0);
            }
        }
        catch (Exception ex)
        {
            // The figure so far is still sound. Trying again would fail again.
            Console.Error.WriteLine("Odds sample stopped: " + ex.Message);
            lock (_gate) e.Ended = "failed";
        }
    }
}
