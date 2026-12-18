using System.Diagnostics;
using ILGPU;
using ILGPU.Runtime;
using Sts2.SeedFinder.Gpu;

/// <summary>
/// The hardware ceiling, measured rather than argued: kernels that do a search's unavoidable work
/// and nothing else. "hash" packs the seed string and hashes it, which every search must do. The
/// numbered ones add that many RNG draws off one named stream, which is what a streak or a Draft
/// test spends nearly all of its time on. A real search can never beat the matching line here, so
/// these say how much room is left rather than how much is wanted. Usage: --ceiling
/// </summary>
static class CeilingBench
{
    public static void Run()
    {
        using var engine = GpuEngine.TryCreate(out var status) ?? throw new Exception(status.Detail);
        Console.WriteLine($"Device: {status.DeviceName} ({status.Detail})");
        var acc = engine.Accelerator;
        using var counter = acc.Allocate1D<int>(1);
        counter.MemSetToZero();   // allocation does not zero, so an unzeroed read means nothing

        // Per launch: one index per row of 34 consecutive seeds, matching the real kernels.
        const int rows = 1 << 20;
        const long seeds = (long)rows * GpuSeedString.Radix;

        var hash = acc.LoadAutoGroupedStreamKernel<Index1D, ulong, ArrayView<int>>(HashKernel);
        var draws = new (int Draws, Action<Index1D, ulong, ArrayView<int>> Kernel)[]
        {
            (8, acc.LoadAutoGroupedStreamKernel<Index1D, ulong, ArrayView<int>>(static (i, a, c) => DrawBody(i, a, c, 8))),
            (16, acc.LoadAutoGroupedStreamKernel<Index1D, ulong, ArrayView<int>>(static (i, a, c) => DrawBody(i, a, c, 16))),
            (24, acc.LoadAutoGroupedStreamKernel<Index1D, ulong, ArrayView<int>>(static (i, a, c) => DrawBody(i, a, c, 24))),
            (40, acc.LoadAutoGroupedStreamKernel<Index1D, ulong, ArrayView<int>>(static (i, a, c) => DrawBody(i, a, c, 40))),
        };

        double Time(Action<Index1D, ulong, ArrayView<int>> kernel)
        {
            for (int warm = 0; warm < 2; warm++) { kernel(rows, 0, counter.View); acc.Synchronize(); }
            // Each launch is waited for: queueing is almost free, so an unsynchronised loop just
            // builds a backlog and times the queueing instead of the work.
            var clock = Stopwatch.StartNew();
            int launches = 0;
            while (clock.Elapsed.TotalSeconds < 2)
            {
                kernel(rows, (ulong)launches * seeds, counter.View);
                acc.Synchronize();
                launches++;
            }
            return launches * seeds / clock.Elapsed.TotalSeconds;
        }

        Console.WriteLine($"hash only          {Time(hash),16:N0} seeds/s");
        foreach (var (n, kernel) in draws)
            Console.WriteLine($"hash + {n,2} draws    {Time(kernel),16:N0} seeds/s");
        Console.WriteLine($"counter {counter.GetAsArray1D()[0]} (0 expected; it exists so nothing is optimised away)");
    }

    private static void HashKernel(Index1D idx, ulong aligned, ArrayView<int> counter)
    {
        ulong first = aligned + (ulong)idx.X * GpuSeedString.Radix;
        GpuSeedString.Pack(first, out ulong lo, out uint hi);
        ulong prefix = GpuHash.Prefix(lo);
        ulong sink = 0;
        for (int b = 0; b < GpuSeedString.Radix; b++)
            sink ^= GpuHash.Finish(prefix, hi + ((uint)(GpuSeedString.DigitToAscii(b) - 48) << 24));
        if (sink == 1UL) Atomic.Add(ref counter[0], 1);
    }

    private static void DrawBody(Index1D idx, ulong aligned, ArrayView<int> counter, int draws)
    {
        ulong first = aligned + (ulong)idx.X * GpuSeedString.Radix;
        GpuSeedString.Pack(first, out ulong lo, out uint hi);
        ulong prefix = GpuHash.Prefix(lo);
        ulong sink = 0;
        for (int b = 0; b < GpuSeedString.Radix; b++)
        {
            ulong runSeed = GpuHash.Finish(prefix, hi + ((uint)(GpuSeedString.DigitToAscii(b) - 48) << 24));
            var rng = GpuRandom.Named(runSeed, 0x9E3779B97F4A7C15UL);
            for (int i = 0; i < draws; i++) { sink ^= rng.RoughHigh(); rng.Step(); }
        }
        if (sink == 1UL) Atomic.Add(ref counter[0], 1);
    }
}
