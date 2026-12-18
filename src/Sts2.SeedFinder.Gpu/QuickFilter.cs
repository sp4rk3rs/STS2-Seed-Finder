using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ILGPU;

namespace Sts2.SeedFinder.Gpu;

[StructLayout(LayoutKind.Sequential)]
public struct QuickParams
{
    public ChestStreakParams Streak;

    public ulong UpFrontHash, TreasureHash, RewardsHash;
    public int OneDrawShuffle, PlayerCount;

    /// <summary>Treasure draws up to and including the last chest asked about.</summary>
    public int TreasureDraws;
    public int ChestCount, ShopCount, ShopAllMask;

    /// <summary>Which player.</summary>
    public int Slot;

    /// <summary>The rough outputs that could be the wanted card: from here, this many more.</summary>
    public uint RoughLow, RoughWidth;

    /// <summary>Draft: cards per rarity, then how the rarity roll splits.</summary>
    public int Rares, Uncommons, Commons;
    public float RareOdds, UncommonOdds;
    public uint RareScaled, UncommonScaled;
    public int Prior, Wanted, Copies;
}

/// <summary>
/// The first of two passes over the seed space: one selective test and nothing else. Survivors go
/// to a list, and the full filter runs on that list.
///
/// Two passes because lanes on a graphics card run in step. With every stage in one loop, a seed
/// that fails at once still waits for the neighbour that went on to the expensive stage, and with
/// dozens of neighbours somebody nearly always does. Within this pass the same problem is handled
/// by settling the cheapest question for 34 seeds, keeping the answers as bits, and then going back
/// over the ones left.
///
/// Like every stage here it may let through a seed that fails later, and never the reverse.
/// </summary>
public static class QuickFilter
{
    /// <summary>Integers per chest row: draws before its chest, rarity, deque size, where the relic
    /// starts, how much later than expected it may sit, jump table (or -1), draws before the shuffle.</summary>
    public const int ChestStride = 7;

    /// <summary>Integers per shop row: criterion, deque size, where the relic starts, the position
    /// it has to reach, jump table (or -1), draws before the shuffle.</summary>
    public const int ShopStride = 6;

    private const uint Half = 0x80000000u;
    private const uint EightyThree = 3564822855u;   // 0.83 * 2^32

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ChestRarity(ulong x) =>
        GpuRandom.Below(x, 0.5f, Half) ? 0 : GpuRandom.Below(x, 0.83f, EightyThree) ? 1 : 2;

    /// <summary>
    /// The rarities each chest rolls, two bits a draw, or -1 when some wanted relic's rarity is not
    /// in its chest. An award shuffle's draw is stored too and never read.
    /// </summary>
    private static long Rarities(ulong runSeed, QuickParams q, ArrayView<int> data)
    {
        var rng = GpuRandom.Named(runSeed, q.TreasureHash);
        long rolls = 0;
        for (int i = 0; i < q.TreasureDraws; i++) rolls |= (long)ChestRarity(rng.NextULong()) << (2 * i);
        for (int c = 0; c < q.ChestCount; c++)
        {
            int at = c * ChestStride, before = data[at], rarity = data[at + 1];
            bool found = false;
            for (int s = 0; s < q.PlayerCount; s++)
                if ((int)((rolls >> (2 * (before + s))) & 3) == rarity) found = true;
            if (!found) return -1;
        }
        return rolls;
    }

    /// <summary>
    /// Whether one entry of a list lands between two positions. A descending shuffle settles one
    /// position for good at each step, so this stops the moment the entry is settled, or when every
    /// position that would do has gone to something else.
    /// </summary>
    private static bool Lands(GpuRandom rng, int size, int pos, int low, int high)
    {
        for (int n = size - 1; n >= 1; n--)
        {
            if (n < low) return false;
            int k = rng.NextInt(n + 1);
            if (k == pos) return n <= high;
            if (pos == n) pos = k;
        }
        return low <= 0;
    }

    /// <summary>The stream a shuffle's swaps come off, reached by table rather than by stepping.</summary>
    private static GpuRandom SwapStream(ulong named, int table, int before, int oneDraw, ArrayView<ulong> jump)
    {
        if (table < 0)
        {
            var rng = new GpuRandom(named);
            for (int i = 0; i < before; i++) rng.Step();
            return rng.SwapStream(oneDraw);
        }
        return GpuRandom.Jumped(named, table, oneDraw == 0, jump).SwapStream(oneDraw);
    }

    private static bool RelicsLand(ulong runSeed, long rolls, QuickParams q, ArrayView<int> data, ArrayView<ulong> jump)
    {
        ulong named = unchecked(runSeed + q.UpFrontHash);
        int shops = q.ChestCount * ChestStride, satisfied = 0;
        for (int i = 0; i < q.ShopCount; i++)
        {
            int at = shops + i * ShopStride, bit = 1 << data[at];
            if ((satisfied & bit) != 0) continue;
            int size = data[at + 1], from = data[at + 2], want = data[at + 3], table = data[at + 4];
            bool ok;
            if (want == size - 1 && table >= 0 && q.OneDrawShuffle == 0)
                // The first shop takes what the shuffle's very first draw settles.
                ok = GpuRandom.Bounded(GpuRandom.Jumped(named, table, false, jump).NextULong(), size) == from;
            else
                ok = Lands(SwapStream(named, table, data[at + 5], q.OneDrawShuffle, jump), size, from, want, want);
            if (ok) satisfied |= bit;
        }
        if (satisfied != q.ShopAllMask) return false;

        for (int c = 0; c < q.ChestCount; c++)
        {
            int at = c * ChestStride, before = data[at], rarity = data[at + 1];
            // Every earlier pick of this rarity took the front of the same deque.
            int taken = 0, here = 0;
            for (int i = 0; i < before; i++)
                if ((int)((rolls >> (2 * i)) & 3) == rarity) taken++;
            for (int s = 0; s < q.PlayerCount; s++)
                if ((int)((rolls >> (2 * (before + s))) & 3) == rarity) here++;
            // On beta an award shuffle's draw sits among the earlier picks and may be counted as
            // one, so the lowest position cannot be relied on there.
            if (!Lands(SwapStream(named, data[at + 5], data[at + 6], q.OneDrawShuffle, jump), data[at + 2], data[at + 3],
                    q.OneDrawShuffle != 0 ? 0 : taken, taken + here - 1 + data[at + 4])) return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Emit(ulong index, ulong start, ulong end, ArrayView<ulong> hits, ArrayView<int> counter)
    {
        if (index < start || index >= end) return;
        int pos = Atomic.Add(ref counter[0], 1);
        if (pos < hits.Length) hits[pos] = index;
    }

    /// <summary>A block's last two characters are packed as '0', so a digit is an offset from that.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Digit(int d) => (uint)(GpuSeedString.DigitToAscii(d) - 48);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Lowest(ulong mask) =>
        (uint)mask != 0 ? IntrinsicMath.BitOperations.TrailingZeroCount((uint)mask)
            : 32 + IntrinsicMath.BitOperations.TrailingZeroCount((uint)(mask >> 32));

    public static void RelicKernel(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<int> data, ArrayView<ulong> jump, ArrayView<ulong> hits, ArrayView<int> counter)
    {
        ulong first = aligned + (ulong)idx.X * (ulong)(rows * GpuSeedString.Radix);
        GpuSeedString.Pack(first, out ulong lo, out uint hi);
        ulong prefix = GpuHash.Prefix(lo);
        for (int a = 0; a < rows; a++)
        {
            uint word = hi + (Digit(a) << 16);
            ulong mask = 0;
            for (int b = 0; b < GpuSeedString.Radix; b++)
                if (q.ChestCount == 0 || Rarities(GpuHash.Finish(prefix, word + (Digit(b) << 24)), q, data) >= 0) mask |= 1UL << b;
            while (mask != 0)
            {
                int b = Lowest(mask);
                mask &= mask - 1;
                ulong runSeed = GpuHash.Finish(prefix, word + (Digit(b) << 24));
                long rolls = q.ChestCount == 0 ? 0 : Rarities(runSeed, q, data);
                if (RelicsLand(runSeed, rolls, q, data, jump))
                    Emit(first + (ulong)(a * GpuSeedString.Radix + b), start, end, hits, counter);
            }
        }
    }

    public static void SpecializedKernel(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<int> data, ArrayView<ulong> jump, ArrayView<ulong> hits, ArrayView<int> counter)
    {
        ulong first = aligned + (ulong)idx.X * (ulong)(rows * GpuSeedString.Radix);
        GpuSeedString.Pack(first, out ulong lo, out uint hi);
        ulong prefix = GpuHash.Prefix(lo);
        for (int a = 0; a < rows; a++)
        for (int b = 0; b < GpuSeedString.Radix; b++)
        {
            ulong runSeed = GpuHash.Finish(prefix, hi + (Digit(a) << 16) + (Digit(b) << 24));
            uint high = GpuRandom.RoughJumped(unchecked(runSeed + (ulong)q.Slot + q.RewardsHash), data);
            if (high - q.RoughLow <= q.RoughWidth) Emit(first + (ulong)(a * GpuSeedString.Radix + b), start, end, hits, counter);
        }
    }

    // The distance between the places looked at is fixed when the kernel is compiled.
    public static void Streak3Kernel(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<int> data, ArrayView<ulong> jump, ArrayView<ulong> hits, ArrayView<int> counter)
        => StreakBody(idx, aligned, rows, start, end, q, hits, counter, 3);

    public static void Streak4Kernel(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<int> data, ArrayView<ulong> jump, ArrayView<ulong> hits, ArrayView<int> counter)
        => StreakBody(idx, aligned, rows, start, end, q, hits, counter, 4);

    public static void Streak5Kernel(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<int> data, ArrayView<ulong> jump, ArrayView<ulong> hits, ArrayView<int> counter)
        => StreakBody(idx, aligned, rows, start, end, q, hits, counter, 5);

    public static void Streak6Kernel(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<int> data, ArrayView<ulong> jump, ArrayView<ulong> hits, ArrayView<int> counter)
        => StreakBody(idx, aligned, rows, start, end, q, hits, counter, 6);

    public static void StreakKernel(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<int> data, ArrayView<ulong> jump, ArrayView<ulong> hits, ArrayView<int> counter)
        => StreakBody(idx, aligned, rows, start, end, q, hits, counter, q.Streak.Rolls - 2);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StreakBody(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<ulong> hits, ArrayView<int> counter, int stride)
    {
        ulong first = aligned + (ulong)idx.X * (ulong)(rows * GpuSeedString.Radix);
        GpuSeedString.Pack(first, out ulong lo, out uint hi);
        ulong prefix = GpuHash.Prefix(lo);
        for (int a = 0; a < rows; a++)
        {
            uint word = hi + (Digit(a) << 16);
            ulong mask = 0;
            for (int b = 0; b < GpuSeedString.Radix; b++)
                if (stride < 2 || ChestStreakFilter.PairCould(GpuHash.Finish(prefix, word + (Digit(b) << 24)), q.Streak, stride)) mask |= 1UL << b;
            while (mask != 0)
            {
                int b = Lowest(mask);
                mask &= mask - 1;
                if (ChestStreakFilter.MayMatch(GpuHash.Finish(prefix, word + (Digit(b) << 24)), q.Streak))
                    Emit(first + (ulong)(a * GpuSeedString.Radix + b), start, end, hits, counter);
            }
        }
    }

    /// <summary>
    /// The first <paramref name="rounds"/> Draft rounds of three different cards each. Returns
    /// whether the wanted cards can still all be collected: a round gives one card, so the rounds
    /// offering something wanted, plus those still to come, have to be at least as many as the
    /// cards wanted.
    /// </summary>
    private static bool DraftCould(ulong runSeed, QuickParams q, ArrayView<int> masks, int rounds)
    {
        var rng = GpuRandom.Named(unchecked(runSeed + (ulong)q.Slot), q.RewardsHash);
        for (int i = 0; i < q.Prior; i++) rng.Step();
        int spare = 10 - q.Wanted, matched = 0, all = (1 << q.Wanted) - 1;
        for (int round = 0; round < rounds; round++)
        {
            int r0 = -1, i0 = 0, r1 = -1, i1 = 0, any = 0;
            for (int card = 0; card < 3; card++)
            {
                ulong x = rng.NextULong();
                int rarity = GpuRandom.Below(x, q.RareOdds, q.RareScaled) ? 0
                    : GpuRandom.Below(x, q.UncommonOdds, q.UncommonScaled) ? 1 : 2;
                int size = rarity == 0 ? q.Rares : rarity == 1 ? q.Uncommons : q.Commons;
                int at = rarity == 0 ? 0 : rarity == 1 ? q.Rares : q.Rares + q.Uncommons;
                bool s0 = rarity == r0, s1 = rarity == r1;
                int pick = rng.NextInt(size - (s0 ? 1 : 0) - (s1 ? 1 : 0));
                // Step over the cards this round has already shown, lowest first.
                int low = s0 ? i0 : 1 << 20, high = s1 ? i1 : 1 << 20;
                if (low > high) { int t = low; low = high; high = t; }
                if (pick >= low) pick++;
                if (pick >= high) pick++;
                if (card == 0) { r0 = rarity; i0 = pick; } else { r1 = rarity; i1 = pick; }
                int mask = masks[at + pick];
                any |= mask;
                if (q.Copies != 0)
                {
                    int available = mask & ~matched;
                    matched |= available & unchecked((int)(0u - (uint)available));
                }
                else matched |= mask;
            }
            if (any == 0 && --spare < 0) return false;
        }
        return rounds < 10 || matched == all;
    }

    /// <summary>The Draft test over the survivors of another first pass.</summary>
    public static void DraftListKernel(Index1D idx, ArrayView<ulong> list, QuickParams q, ArrayView<int> data,
        ArrayView<ulong> hits, ArrayView<int> counter)
    {
        ulong index = list[idx];
        if (DraftCould(GpuSeedString.RunSeed(index), q, data, 10)) Emit(index, index, index + 1, hits, counter);
    }

    public static void DraftKernel(Index1D idx, ulong aligned, int rows, ulong start, ulong end, QuickParams q,
        ArrayView<int> data, ArrayView<ulong> jump, ArrayView<ulong> hits, ArrayView<int> counter)
    {
        ulong first = aligned + (ulong)idx.X * (ulong)(rows * GpuSeedString.Radix);
        GpuSeedString.Pack(first, out ulong lo, out uint hi);
        ulong prefix = GpuHash.Prefix(lo);
        int opening = IntrinsicMath.Min(11 - q.Wanted, 10);   // the fewest rounds that can rule a seed out
        for (int a = 0; a < rows; a++)
        {
            uint word = hi + (Digit(a) << 16);
            ulong mask = 0;
            for (int b = 0; b < GpuSeedString.Radix; b++)
                if (DraftCould(GpuHash.Finish(prefix, word + (Digit(b) << 24)), q, data, opening)) mask |= 1UL << b;
            while (mask != 0)
            {
                int b = Lowest(mask);
                mask &= mask - 1;
                if (DraftCould(GpuHash.Finish(prefix, word + (Digit(b) << 24)), q, data, 10))
                    Emit(first + (ulong)(a * GpuSeedString.Radix + b), start, end, hits, counter);
            }
        }
    }
}
