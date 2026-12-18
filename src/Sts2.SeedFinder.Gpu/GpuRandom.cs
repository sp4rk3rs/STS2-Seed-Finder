using System.Runtime.CompilerServices;
using ILGPU;

namespace Sts2.SeedFinder.Gpu;

/// <summary>
/// The kernel-side <see cref="Core.MegaRandom"/> and <see cref="Core.Rng"/>, fused into one
/// mutable struct so a draw costs four registers and no indirection.
///
/// <c>Core.Rng</c> and <c>Core.MegaRandom</c> are both <c>sealed class</c>, which is right for
/// the reference implementation and impossible in a kernel: every construction would be a heap
/// allocation, and there is no heap. The behaviour is otherwise identical, and
/// <see cref="GpuVerify"/> asserts that draw for draw against the classes.
///
/// The draw counter <c>Rng</c> keeps is deliberately absent. The game serializes it and it
/// never affects a value, so carrying it here would cost a register per stream to reproduce
/// something no search can observe.
///
/// PROVENANCE / LICENSING
/// ----------------------
/// Same lineage as <c>Core/MegaRandom.cs</c>, and the notice below travels with the code
/// wherever it is re-expressed.
///
/// The xoshiro256** algorithm was written in 2018 by David Blackman and Sebastiano Vigna
/// (vigna@acm.org) and dedicated to the public domain under CC0:
/// http://creativecommons.org/publicdomain/zero/1.0/
///
/// The C# shape of this implementation (state layout, NextInner bounding, splitmix64
/// seeding) follows the Redzen library, which StS2 also derives from:
/// https://github.com/colgreen/Redzen/blob/main/Redzen/Random/Xoshiro256StarStarRandom.cs
///
///     Redzen code library.
///     Copyright 2015-2023 Colin D. Green (colin.green1@gmail.com)
///
///     This software is issued under the MIT License.
///
///     Permission is hereby granted, free of charge, to any person obtaining a copy
///     of this software and associated documentation files (the "Software"), to deal
///     in the Software without restriction, including without limitation the rights
///     to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
///     copies of the Software, and to permit persons to whom the Software is
///     furnished to do so, subject to the following conditions:
///
///     The above copyright notice and this permission notice shall be included in
///     all copies or substantial portions of the Software.
///
///     THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
///     IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
///     FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
///     AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
///     LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
///     OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
///     THE SOFTWARE.
/// </summary>
public struct GpuRandom
{
    /// <summary>2^-53. The game spells this constant out; it is what makes NextDouble exact.</summary>
    private const double IncrDouble = 1.1102230246251565E-16;

    private const float IncrFloat = 5.9604645E-08f;

    private ulong _s0, _s1, _s2, _s3;

    /// <summary>Splitmix64, used only to expand a seed into xoshiro state.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Splitmix64(ref ulong x)
    {
        ulong n = (x += 11400714819323198485uL);
        n = (n ^ (n >> 30)) * 13787848793156543929uL;
        n = (n ^ (n >> 27)) * 10723151780598845931uL;
        return n ^ (n >> 31);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GpuRandom(ulong seed)
    {
        _s0 = Splitmix64(ref seed);
        _s1 = Splitmix64(ref seed);
        _s2 = Splitmix64(ref seed);
        _s3 = Splitmix64(ref seed);
    }

    /// <summary>
    /// The state after a fixed number of draws, as XOR contributions of each byte of the starting
    /// state: 8192 entries for each of the four words. A step is linear over XOR, so this is exact.
    /// </summary>
    public static ulong[] JumpTable(int draws)
    {
        var basis = new ulong[256 * 4];
        for (int bit = 0; bit < 256; bit++)
        {
            ulong one = 1UL << (bit & 63);
            var g = new GpuRandom
            {
                _s0 = bit / 64 == 0 ? one : 0, _s1 = bit / 64 == 1 ? one : 0,
                _s2 = bit / 64 == 2 ? one : 0, _s3 = bit / 64 == 3 ? one : 0,
            };
            for (int i = 0; i < draws; i++) g.Step();
            basis[bit * 4] = g._s0; basis[bit * 4 + 1] = g._s1; basis[bit * 4 + 2] = g._s2; basis[bit * 4 + 3] = g._s3;
        }
        var table = new ulong[4 * 8192];
        for (int word = 0; word < 4; word++)
        for (int chunk = 0; chunk < 32; chunk++)
        for (int value = 1; value < 256; value++)
        {
            int low = System.Numerics.BitOperations.TrailingZeroCount(value), at = word * 8192 + chunk * 256;
            table[at + value] = table[at + (value & (value - 1))] ^ basis[(chunk * 8 + low) * 4 + word];
        }
        return table;
    }

    /// <summary>
    /// A seeded stream moved on by table <paramref name="table"/>'s draws. Without
    /// <paramref name="whole"/> only the next output is right, for a quarter of the reading.
    /// </summary>
    public static GpuRandom Jumped(ulong seed, int table, bool whole, ArrayView<ulong> jump)
    {
        var from = new GpuRandom(seed);
        ulong t0 = 0, t1 = 0, t2 = 0, t3 = 0;
        int at = table * 32768;
        for (int i = 0; i < 8; i++)
        {
            int c0 = at + i * 256 + (int)((from._s0 >> (i * 8)) & 255);
            int c1 = at + 2048 + i * 256 + (int)((from._s1 >> (i * 8)) & 255);
            int c2 = at + 4096 + i * 256 + (int)((from._s2 >> (i * 8)) & 255);
            int c3 = at + 6144 + i * 256 + (int)((from._s3 >> (i * 8)) & 255);
            t1 ^= jump[8192 + c0] ^ jump[8192 + c1] ^ jump[8192 + c2] ^ jump[8192 + c3];
            if (!whole) continue;
            t0 ^= jump[c0] ^ jump[c1] ^ jump[c2] ^ jump[c3];
            t2 ^= jump[16384 + c0] ^ jump[16384 + c1] ^ jump[16384 + c2] ^ jump[16384 + c3];
            t3 ^= jump[24576 + c0] ^ jump[24576 + c1] ^ jump[24576 + c2] ^ jump[24576 + c3];
        }
        from._s0 = t0; from._s1 = t1; from._s2 = t2; from._s3 = t3;
        return from;
    }

    /// <summary>
    /// What <see cref="RoughHigh"/> would be after a table's draws, reading only the 32 bits that
    /// it needs. The table is <see cref="RoughTable"/>'s, at the start of <paramref name="data"/>.
    /// </summary>
    public static uint RoughJumped(ulong seed, ArrayView<int> data)
    {
        var from = new GpuRandom(seed);
        int x = 0;
        for (int i = 0; i < 8; i++)
            x ^= data[i * 256 + (int)((from._s0 >> (i * 8)) & 255)] ^ data[2048 + i * 256 + (int)((from._s1 >> (i * 8)) & 255)]
                ^ data[4096 + i * 256 + (int)((from._s2 >> (i * 8)) & 255)] ^ data[6144 + i * 256 + (int)((from._s3 >> (i * 8)) & 255)];
        return (uint)x * 45u;
    }

    public static int[] RoughTable(ulong[] jump, int word) =>
        Enumerable.Range(word, 8192).Select(i => unchecked((int)(uint)(jump[i] >> 25))).ToArray();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Rotl(ulong x, int r) => (x << r) | (x >> (64 - r));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong NextULongInner()
    {
        ulong s = _s0, s2 = _s1, s3 = _s2, s4 = _s3;
        ulong result = Rotl(s2 * 5, 7) * 9;
        ulong num = s2 << 17;
        s3 ^= s;
        s4 ^= s2;
        s2 ^= s3;
        s ^= s4;
        s3 ^= num;
        s4 = Rotl(s4, 45);
        _s0 = s; _s1 = s2; _s2 = s3; _s3 = s4;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong NextULong() => NextULongInner();

    /// <summary>The top half of the next output, without taking the draw.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint PeekHigh() => (uint)((Rotl(_s1 * 5, 7) * 9) >> 32);

    /// <summary>
    /// The top half of the next output to within <see cref="RoughError"/>, which it never exceeds.
    ///
    /// An output is rotl(5s, 7) * 9. Its top half depends on bits 25 to 56 of 5s, plus what carries
    /// in from below, so those bits of s times 45 miss it by at most the carries: 0 to 4 from the
    /// first product, times nine, plus 0 to 8 from the second.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint RoughHigh() => (uint)(_s1 >> 25) * 45u;

    /// <summary>The true top half is RoughHigh() plus something from 0 to this, wrapping.</summary>
    public const uint RoughError = 44;

    /// <summary>Takes a draw without working out its value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Step()
    {
        ulong t = _s1 << 17;
        _s2 ^= _s0; _s3 ^= _s1; _s1 ^= _s2; _s0 ^= _s3; _s2 ^= t;
        _s3 = Rotl(_s3, 45);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double NextDouble() => (NextULongInner() >> 11) * IncrDouble;

    /// <summary>
    /// The game derives bounded integers from the double rather than by rejection sampling,
    /// so this multiply-and-truncate has to be reproduced exactly. A "better" bounded draw
    /// would desync from the game on some fraction of seeds and the search would silently
    /// miss them. See <c>Core.MegaRandom.NextInner</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int NextInner(int maxValue) => Bounded(NextULongInner(), maxValue);

    /// <summary>
    /// <c>(int)((x &gt;&gt; 11) * 2^-53 * max)</c>, exactly, but almost always without doubles, which
    /// consumer graphics cards run at a sixteenth of the speed of integers or worse.
    ///
    /// The top 32 bits fix the answer unless what they leave out could carry it past the next whole
    /// number. That is checked, and those few draws (about max in four billion) take the original
    /// route, so the value is the game's on every input.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Bounded(ulong x, int maxValue)
    {
        ulong scaled = (ulong)(uint)(x >> 32) * (uint)maxValue;
        if ((uint)scaled >= 0xFFFFFFFFu - (uint)maxValue) return (int)((x >> 11) * IncrDouble * maxValue);
        return (int)(scaled >> 32);
    }

    /// <summary>
    /// <c>NextFloat() &lt; threshold</c> for an output already drawn, exactly. <paramref name="scaled"/>
    /// is the threshold times 2^32. Only a draw within rounding distance of it needs the real float.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Below(ulong x, float threshold, uint scaled)
    {
        uint high = (uint)(x >> 32);
        if (high - (scaled - 512u) <= 1024u) return (float)((x >> 11) * IncrDouble) < threshold;
        return high < scaled;
    }

    /// <summary><c>Rng.NextInt(max)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int NextInt(int maxExclusive) => NextInner(maxExclusive);

    /// <summary>
    /// <c>Rng.NextInt(min, max)</c>. The argument check the class does is dropped: kernels
    /// cannot throw, and every call site here is generated by our own code rather than a user.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int NextInt(int minInclusive, int maxExclusive) =>
        NextInner(maxExclusive - minInclusive) + minInclusive;

    /// <summary>
    /// <c>Rng.NextFloat()</c>, which goes through <c>NextDouble</c> and NOT
    /// <c>MegaRandom.NextFloat</c>. Both consume one draw but derive their value from
    /// different bits (&gt;&gt; 11 against &gt;&gt; 40), so the distinction is load-bearing.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextFloat() => (float)NextDouble();

    /// <summary>
    /// <c>Rng.NextBool()</c>, which is <c>Next(2) == 0</c>. Note this is not
    /// <c>MegaRandom.NextBool</c>, which tests the high bit instead and gives different answers.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool NextBool() => NextInner(2) == 0;

    /// <summary><c>Rng.NextItem</c>'s index, without needing the list.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int NextItemIndex(int count) => NextInner(count);

    /// <summary>Advance without using the values, for skipping over draws we do not model.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Burn(int draws)
    {
        for (int i = 0; i < draws; i++) NextULongInner();
    }

    /// <summary>
    /// <c>ListExtensions.UnstableShuffle</c>'s own stream (v0.113+): one draw off this one seeds
    /// a fresh generator, and the swaps are drawn from that. So a shuffle of any length costs
    /// its parent exactly one draw.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GpuRandom ShuffleStream() => new(NextULongInner());

    /// <summary>
    /// Where the entry at <paramref name="pos"/> of a <paramref name="length"/>-long list ends up
    /// after <c>UnstableShuffle</c> on this stream, without shuffling anything. The shuffle is a
    /// descending Fisher-Yates, so it is a sequence of swaps and one index can be followed through
    /// them.
    ///
    /// <paramref name="oneDraw"/> is <c>GameRules.OneDrawShuffle</c> as an int, since kernel
    /// parameters are plain values: non-zero (beta) runs the swaps on a stream seeded by this
    /// one's next draw, so this stream spends one draw; zero (main) runs them on this stream
    /// itself, length - 1 draws. Uniform across a launch, so the branch costs nothing.
    /// </summary>
    public int FollowShuffle(int length, int pos, int oneDraw)
    {
        if (oneDraw != 0)
        {
            var s = ShuffleStream();
            return s.FollowSwaps(length, pos);
        }
        return FollowSwaps(length, pos);
    }

    /// <summary>The swaps alone, drawn from this stream.</summary>
    private int FollowSwaps(int length, int pos)
    {
        for (int n = length - 1; n >= 1; n--)
        {
            int k = NextInt(n + 1);
            if (pos == k) pos = n;
            else if (pos == n) pos = k;
        }
        return pos;
    }

    /// <summary>Advances this stream exactly as a shuffle of <paramref name="length"/> would.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BurnShuffle(int length, int oneDraw)
    {
        if (oneDraw != 0) NextULongInner();
        else if (length > 1) Burn(length - 1);
    }

    /// <summary>
    /// The stream a shuffle's swaps are drawn from: a fresh one seeded off this one (beta), or
    /// this one itself (main). Returned by value, so on main the caller writes it back.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GpuRandom SwapStream(int oneDraw) => oneDraw != 0 ? ShuffleStream() : this;

    /// <summary>
    /// The game's named-generator constructor, <c>new Rng(seed, name)</c>, which derives a
    /// decorrelated stream as <c>seed + hash(name)</c>. Kernels have no strings, so the name
    /// is hashed host-side once and passed in as the constant it always was.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GpuRandom Named(ulong seed, ulong nameHash) => new(unchecked(seed + nameHash));
}
