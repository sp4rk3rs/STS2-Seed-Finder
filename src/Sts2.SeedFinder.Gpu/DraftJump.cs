using ILGPU;
using System.Numerics;

namespace Sts2.SeedFinder.Gpu;

/// <summary>
/// Xoshiro's state transition is linear over XOR. A table maps each initial state byte
/// to its contribution to s1 after 60 steps. Only s1 is needed for Specialized's next draw.
/// This skips Draft's 60 discarded draws without approximating the RNG.
/// </summary>
public static class DraftJump
{
    public static readonly ulong[] Table = Build();

    private static ulong[] Build()
    {
        var table=new ulong[32*256];
        for(int chunk=0;chunk<32;chunk++)
        for(int value=0;value<256;value++)
        {
            ulong part=(ulong)value<<((chunk%8)*8);
            ulong a=chunk/8==0 ? part:0, b=chunk/8==1 ? part:0,
                  c=chunk/8==2 ? part:0, d=chunk/8==3 ? part:0;
            for(int n=0;n<60;n++)
            {
                ulong t=b<<17;
                c^=a;d^=b;b^=c;a^=d;c^=t;d=BitOperations.RotateLeft(d,45);
            }
            table[chunk*256+value]=b;
        }
        return table;
    }

    public static ulong Next(ulong namedSeed, ArrayView<ulong> table)
    {
        ulong a=GpuRandom.Splitmix64(ref namedSeed), b=GpuRandom.Splitmix64(ref namedSeed),
              c=GpuRandom.Splitmix64(ref namedSeed), d=GpuRandom.Splitmix64(ref namedSeed);
        ulong state=0;
        for(int i=0;i<8;i++)
        {
            int offset=i*256, shift=i*8;
            state ^= table[offset+(int)((a>>shift)&255)]
                ^ table[2048+offset+(int)((b>>shift)&255)]
                ^ table[4096+offset+(int)((c>>shift)&255)]
                ^ table[6144+offset+(int)((d>>shift)&255)];
        }
        ulong product=state*5;
        return ((product<<7)|(product>>57))*9;
    }
}
