using System.Runtime.InteropServices;

namespace Sts2.SeedFinder.Gpu;

[StructLayout(LayoutKind.Sequential)]
public struct ChestStreakParams
{
    public ulong StreamHash;
    public int Rolls;
    public int MaxRolls;
    public int Juzu;
    public int Active;
}

/// <summary>
/// The kernel side of <c>ChestStreak.CouldMatch</c>: about forty draws off one stream, which is
/// what makes a search for a one-in-a-billion streak practical. The CPU walks the survivors' maps.
/// </summary>
public static class ChestStreakFilter
{
    public static bool Matches(ulong runSeed, ChestStreakParams p) => MayMatch(runSeed, p) && MatchesExactly(runSeed, p);

    /// <summary>
    /// Passes everything <see cref="MatchesExactly"/> passes, plus about one seed in a thousand for
    /// a long streak, for a fraction of the work.
    ///
    /// A streak of n rolls has n - 1 in a row that each sit at the bottom of a tenth, one tenth
    /// apart. Any such run covers a spot where <c>Run</c> of them start at a multiple of
    /// <c>Stride</c>, so only those spots are looked at; the rolls between are stepped over without
    /// working out their values. The windows are slightly wider than the exact ones, in whole
    /// numbers, so rounding can only let a seed through to the exact test.
    /// </summary>
    /// <summary>
    /// A cheaper form of <see cref="MayMatch"/> for long streaks: looks for two neighbouring windows
    /// rather than three, at fixed places, with no branches that differ between lanes. Any run of
    /// n windows covers such a pair where the first sits at n - 2 plus a multiple of n - 1.
    ///
    /// <paramref name="stride"/> is n - 1. Passed apart from the settings so that a kernel can fix it
    /// when it is compiled, which lets the stepping between pairs be written out flat.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static bool PairCould(ulong runSeed, ChestStreakParams p, int stride)
    {
        // A window's width, and the slack under it, in units of a 2^32nd of a tenth.
        const uint width = 876173328u, slack = 6442451u;
        const uint tenth = 429496730u, spread = 90000000u, two = 857000000u;
        var rng = GpuRandom.Named(runSeed, p.StreamHash);
        bool found = false;
        for (int i = stride - 1; i + 1 < Core.ChestStreak.MaxRolls; i += stride)
        {
            // To the first of the pair, from the start or from the second of the last pair.
            for (int k = 0; k < stride - 1; k++) rng.Step();
            uint a = rng.RoughHigh();
            rng.Step();
            uint b = rng.RoughHigh();
            if (p.Juzu != 0)
                // Rough values near the top may stand for ones that wrapped round to nothing.
                found |= a + 128u <= 88300000u && b + 128u <= 88300000u;
            else
                // Both at the bottom of a tenth, the second a tenth further on, the first from 0.2 up.
                // What the top tenth loses by wrapping was no window to begin with.
                found |= a * 10u + slack <= width + 1000u && b * 10u + slack <= width + 1000u
                    && b - a - (tenth - spread) <= 2u * spread && a >= two;
        }
        return found;
    }

    internal static bool MayMatch(ulong runSeed, ChestStreakParams p)
    {
        int windows = p.Rolls - 1;
        int run = windows >= 4 ? 3 : windows >= 2 ? 2 : 1;
        int stride = windows - run + 1;
        var rng = GpuRandom.Named(runSeed, p.StreamHash);
        int next = 0, length = 0;
        uint level = 0;
        for (int i = 0; i < p.MaxRolls; i++)
        {
            if (i == next || length > 0)
            {
                ulong scaled = (ulong)rng.PeekHigh() * 10UL + 6442451UL;   // 0.0015 of a tenth's width
                uint tenth = (uint)(scaled >> 32);
                bool window = p.Juzu != 0 ? scaled <= 876173328UL : tenth >= 2 && (uint)scaled <= 876173328u;
                bool follows = window && (p.Juzu != 0 || tenth == level + 1);
                length = length > 0 && follows ? length + 1 : window && i == next ? 1 : 0;
                level = tenth;
                if (length >= run) return true;
            }
            if (i == next) next += stride;
            rng.Step();
        }
        return false;
    }

    private static bool MatchesExactly(ulong runSeed, ChestStreakParams p)
    {
        var rng = GpuRandom.Named(runSeed, p.StreamHash);
        float previous = 2f;
        int length = 0, level = 0;
        for (int i = 0; i < p.MaxRolls; i++)
        {
            float roll = rng.NextFloat();
            if (p.Juzu != 0)
            {
                if (roll > 0.0201f) length = 0;
                else if (length == 0 && previous <= 0.9f) length = 2;
                else length++;
            }
            else
            {
                int tenth = (int)(roll * 10f + 1e-3f);
                bool window = tenth >= 2 && roll * 10f - tenth <= 0.201f;
                if (window && length > 0 && tenth == level + 1) length++;
                else if (window && previous > (tenth - 1) * 0.1f - 1e-4f) length = 2;
                else length = 0;
                level = tenth;
            }
            if (length >= p.Rolls) return true;
            previous = roll;
        }
        return false;
    }
}
