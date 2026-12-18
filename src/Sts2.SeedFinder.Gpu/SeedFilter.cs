using System.Runtime.InteropServices;
using ILGPU;

namespace Sts2.SeedFinder.Gpu;

/// <summary>
/// Every stage's scalars, as one kernel argument.
///
/// Grouped rather than passed side by side because a kernel signature is a fixed budget: ILGPU
/// binds one generic delegate per arity, and each new stage would otherwise cost two more slots
/// and a new signature everywhere the kernel is loaded or launched. One struct per role means a
/// stage is added by adding a field.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SeedFilterParams
{
    public ActFilterParams Acts;
    public NeowPrefilterParams Neow;
    public CardFilterParams Cards;
    public RunFilterParams Run;
    public RelicPayloadParams Relics;
    public StartingFilterParams Starting;
    public ChestStreakParams ChestStreak;
}

/// <summary>Every stage's device arrays, as one kernel argument. See <see cref="SeedFilterParams"/>.</summary>
public readonly struct SeedFilterViews
{
    public readonly ActFilterView Acts;
    public readonly NeowPrefilterView Neow;
    public readonly CardPoolView Pools;
    public readonly CardCriteriaView Cards;
    public readonly RunFilterView Run;
    public readonly RelicPayloadView Relics;
    public readonly StartingFilterView Starting;

    public SeedFilterViews(
        ActFilterView acts,
        NeowPrefilterView neow,
        CardPoolView pools,
        CardCriteriaView cards,
        RunFilterView run,
        RelicPayloadView relics = default,
        StartingFilterView starting = default)
    {
        Acts = acts;
        Neow = neow;
        Pools = pools;
        Cards = cards;
        Run = run;
        Relics = relics;
        Starting = starting;
    }
}

/// <summary>
/// The one kernel a search launches: every stage that has been ported, in cost order, over one
/// pass of the seed space.
///
/// One pass rather than one kernel per stage, because the intermediate would dominate. A loose
/// Neow criterion passes about one seed in nine, so chaining two launches over a billion seeds
/// would mean writing roughly a hundred million indices to device memory purely so the next
/// launch could read them back. Fused, a thread hashes the seed once, keeps the run seed in a
/// register, and only reaches the expensive stage on the seeds that earned it.
///
/// Stages are ordered cheapest-first for the same reason <c>SeedSearcher</c> orders its criteria
/// that way: Neow settles a seed in one draw per player, cards cost a dozen or so plus a walk
/// over a pool, and run generation is several hundred sequential draws. Each stage is skipped
/// entirely when its <c>Active</c> flag is off, so a relic-only search never touches the card
/// code and a card-only search never touches Neow's.
/// </summary>
public static class SeedFilter
{
    /// <summary>Which stages a kernel contains. A stage left out is not compiled at all.</summary>
    private const int Streak = 1, Starting = 2, Copies = 4, Rest = 8;

    /// <summary>
    /// One thread walks <paramref name="outer"/> * 34 consecutive seeds, from a first index that is
    /// a multiple of that many.
    ///
    /// The alignment matters. Packing a seed string is twelve 64-bit divisions, needed only when
    /// the last digit wraps. Threads that start at arbitrary digits wrap at different moments, and
    /// since a group of lanes runs in step, nearly every seed then pays for somebody's packing.
    /// Aligned, they all pack once, together. Seeds outside the requested range are dropped when
    /// they match, so what is reported is still exactly that range.
    /// </summary>
    public static void Kernel(Index1D idx, ulong aligned, int outer, ulong start, ulong end, SeedFilterParams p,
        SeedFilterViews v, ArrayView<ulong> hits, ArrayView<int> counter)
        => KernelBody(idx, aligned, outer, start, end, p, v, hits, counter, Streak | Starting | Rest);

    public static void CopyKernel(Index1D idx, ulong aligned, int outer, ulong start, ulong end, SeedFilterParams p,
        SeedFilterViews v, ArrayView<ulong> hits, ArrayView<int> counter)
        => KernelBody(idx, aligned, outer, start, end, p, v, hits, counter, Streak | Starting | Copies | Rest);

    public static void StreakKernel(Index1D idx, ulong aligned, int outer, ulong start, ulong end, SeedFilterParams p,
        SeedFilterViews v, ArrayView<ulong> hits, ArrayView<int> counter)
        => KernelBody(idx, aligned, outer, start, end, p, v, hits, counter, Streak);

    public static void StartingKernel(Index1D idx, ulong aligned, int outer, ulong start, ulong end, SeedFilterParams p,
        SeedFilterViews v, ArrayView<ulong> hits, ArrayView<int> counter)
        => KernelBody(idx, aligned, outer, start, end, p, v, hits, counter, Starting);

    public static void StartingCopyKernel(Index1D idx, ulong aligned, int outer, ulong start, ulong end, SeedFilterParams p,
        SeedFilterViews v, ArrayView<ulong> hits, ArrayView<int> counter)
        => KernelBody(idx, aligned, outer, start, end, p, v, hits, counter, Starting | Copies);

    /// <summary>The full filter over a list of indices, which is what a first pass leaves.</summary>
    public static void ListKernel(Index1D idx, ArrayView<ulong> list, SeedFilterParams p, SeedFilterViews v,
        ArrayView<ulong> hits, ArrayView<int> counter)
    {
        ulong index = list[idx], runSeed = GpuSeedString.RunSeed(index);
        if (p.ChestStreak.Active != 0 && !ChestStreakFilter.Matches(runSeed, p.ChestStreak)) return;
        if (p.Acts.Active != 0 && !ActFilter.MatchesRunSeed(runSeed, p.Acts, v.Acts)) return;
        if (p.Neow.Active != 0 && !NeowPrefilter.MatchesRunSeed(runSeed, p.Neow, v.Neow)) return;
        if (p.Relics.Active != 0 && !RelicPayloadFilter.Matches(runSeed, p.Relics, v.Relics)) return;
        if (p.Starting.Active != 0 && !StartingFilter.Matches(runSeed, p.Starting, v.Starting)) return;
        if (p.Cards.Active != 0 && !CardFilter.Matches(runSeed, p.Cards, v.Pools, v.Cards, true)) return;
        if (p.Run.Active != 0 && !RunFilter.Matches(runSeed, p.Run, v.Run)) return;
        int pos = Atomic.Add(ref counter[0], 1);
        if (pos < hits.Length) hits[pos] = index;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static void KernelBody(Index1D idx, ulong aligned, int outer, ulong start, ulong end, SeedFilterParams p,
        SeedFilterViews v, ArrayView<ulong> hits, ArrayView<int> counter, int stages)
    {
        ulong first = aligned + (ulong)idx.X * (ulong)(outer * GpuSeedString.Radix);
        GpuSeedString.Pack(first, out ulong lo, out uint hi);
        ulong prefix = GpuHash.Prefix(lo);

        for (int a = 0; a < outer; a++)
        for (int b = 0; b < GpuSeedString.Radix; b++)
        {
            // The block starts with these digits at zero, so each is an offset from '0'. With a
            // single outer step the eleventh character stays whatever Pack made it.
            uint word = hi + ((uint)(GpuSeedString.DigitToAscii(a) - 48) << 16)
                           + ((uint)(GpuSeedString.DigitToAscii(b) - 48) << 24);
            ulong runSeed = GpuHash.Finish(prefix, word);

            if ((stages & Streak) != 0 && p.ChestStreak.Active != 0 && !ChestStreakFilter.Matches(runSeed, p.ChestStreak)) continue;

            if ((stages & Rest) != 0)
            {
                // Acts first: three draws and an array lookup, and it gates the criteria that would
                // otherwise need full run generation.
                if (p.Acts.Active != 0 && !ActFilter.MatchesRunSeed(runSeed, p.Acts, v.Acts)) continue;
                if (p.Neow.Active != 0 && !NeowPrefilter.MatchesRunSeed(runSeed, p.Neow, v.Neow)) continue;

                // What a capsule or Neow's Bones hands over: a draw or two, then for a capsule a
                // burn through the bag shuffles that is still far short of run generation.
                if (p.Relics.Active != 0 && !RelicPayloadFilter.Matches(runSeed, p.Relics, v.Relics)) continue;
            }

            if ((stages & Starting) != 0 && p.Starting.Active != 0
                && !StartingFilter.Matches(runSeed, p.Starting, v.Starting, (stages & Copies) != 0)) continue;

            if ((stages & Rest) != 0)
            {
                if (p.Cards.Active != 0 && !CardFilter.Matches(runSeed, p.Cards, v.Pools, v.Cards, (stages & Copies) != 0)) continue;

                // Last, and by a wide margin the most expensive: several hundred sequential draws
                // that no amount of cleverness can skip, since the Act 3 boss is at the far end of
                // one stream. Every cheaper stage above exists to keep seeds away from it.
                if (p.Run.Active != 0 && !RunFilter.Matches(runSeed, p.Run, v.Run)) continue;
            }

            ulong index = first + (ulong)(a * GpuSeedString.Radix + b);
            if (index < start || index >= end) continue;

            // Sparse by construction, so an atomic append costs far less than writing a flag per
            // seed and scanning it back on the host.
            int pos = Atomic.Add(ref counter[0], 1);
            if (pos < hits.Length) hits[pos] = index;
        }
    }
}
