using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;

namespace Sts2.SeedFinder.Gpu;

[StructLayout(LayoutKind.Sequential)]
public struct StartingFilterParams
{
    public ulong RewardsNameHash;
    public float RareOdds;
    public uint RareScaled, UncommonScaled;
    public int PlayerCount;
    public int Active;
    public int HasCopies;
}

public readonly struct StartingFilterView(CardPoolView pools, ArrayView<int> data, ArrayView<ulong> jump)
{
    public readonly CardPoolView Pools = pools;
    public readonly ArrayView<int> Data = data;
    public readonly ArrayView<ulong> Jump = jump;
}

/// <summary>Starting-card prefilter. Draft checks presence; Core also checks one pick per round.</summary>
public static class StartingFilter
{
    // Data: [group count, slot table offset, group offsets...]. Slot rows are
    // [pool index, uniform-card offset, uniform-card count]. Group rows are
    // [mode (0 Specialized, 1 Draft, 2 Insanity, 3 OR alternatives), slot, prior draws,
    // expanded-copy count, ANY, mask/alternative table offset, counted].
    public static bool Matches(ulong seed, StartingFilterParams p, StartingFilterView v, bool copySupport = true)
    {
        for (int g = 0; g < v.Data[0]; g++)
        {
            int group = v.Data[2 + g], slot = v.Data[group + 1];
            bool found = false;
            for (int s = slot < 0 ? 0 : slot; s < (slot < 0 ? p.PlayerCount : slot + 1); s++)
            {
                if (copySupport && v.Data[group] == 3)
                {
                    for (int alternative = 0; alternative < v.Data[group + 3]; alternative++)
                        if (MatchesSlot(seed, s, v.Data[v.Data[group + 5] + alternative], p, v, true)) { found = true; break; }
                }
                else found = MatchesSlot(seed, s, group, p, v, copySupport);
                if (found) break;
            }
            if (!found) return false;
        }
        return true;
    }

    private static bool MatchesSlot(ulong seed, int slot, int group, StartingFilterParams p, StartingFilterView v, bool copySupport)
    {
        int mode = v.Data[group], wanted = v.Data[group + 3];
        bool any = v.Data[group + 4] != 0;
        bool copies = copySupport && v.Data[group + 6] != 0;
        int row = v.Data[1] + slot * 3, pool = v.Data[row];
        int poolBase = v.Pools.PoolBase[pool];
        if (mode == 0 && v.Data[group + 2] == 60)
        {
            ulong word=DraftJump.Next(unchecked(seed+(ulong)slot+p.RewardsNameHash),v.Jump);
            int pick=GpuRandom.Bounded(word,v.Data[row+2]);
            int type=v.Data[v.Data[row+1]+pick];
            return v.Data[v.Data[group+5]+type]!=0;
        }
        var rng = GpuRandom.Named(unchecked(seed + (ulong)slot), p.RewardsNameHash);
        rng.Burn(v.Data[group + 2]);
        // Draft gives one card a round, so ten rounds less the picks asked for is how many can miss.
        int spare = mode == 1 && !any ? 10 - wanted : 30;
        bool useful = true;
        int matched = 0, all = wanted == 32 ? -1 : (1 << wanted) - 1;
        var taken = default(CardFilter.TakenSet);
        for (int draw = 0; draw < (mode == 0 ? 1 : 30); draw++)
        {
            int type;
            if (mode == 1)
            {
                if (draw % 3 == 0)
                {
                    if (!useful && --spare < 0) return false;
                    useful = false;
                    taken = default;
                }
                ulong roll = rng.NextULong();
                int rarity = GpuRandom.Below(roll, p.RareOdds, p.RareScaled) ? 4
                    : GpuRandom.Below(roll, p.RareOdds + 0.37f, p.UncommonScaled) ? 3 : 2;
                rarity = CardFilter.NextAllowedRarity(v.Pools, pool, poolBase, rarity, in taken);
                int count = CardFilter.CountAvailable(v.Pools, pool, poolBase, rarity, in taken);
                if (count <= 0) return false;
                int pick = CardFilter.NthAvailable(v.Pools, pool, poolBase, rarity, rng.NextInt(0, count), in taken);
                type = v.Pools.TypeId[poolBase + pick];
                taken.Add(pick);
            }
            else
            {
                int count = v.Data[row + 2];
                if (count == 0) return false;
                type = v.Data[v.Data[row + 1] + rng.NextInt(0, count)];
            }
            int mask = v.Data[v.Data[group + 5] + type];
            if (mask != 0) useful = true;
            if (!copies && any && mask != 0) return true;
            if (copies)
            {
                int available = mask & ~matched;
                matched |= available & unchecked((int)(0u - (uint)available));
                if (any && mask != 0 && (matched & mask) == mask) return true;
            }
            else matched |= mask;
            if (!any && matched == all) return true;
        }
        return false;
    }
}

internal sealed class GpuStartingStage : IDisposable
{
    private sealed record Group(int Mode, int Slot, int Prior, bool Any, string[] Cards, int[] Counts);
    private readonly GpuCardPools _pools;
    private readonly MemoryBuffer1D<int, Stride1D.Dense> _data;
    private readonly MemoryBuffer1D<ulong, Stride1D.Dense> _jump;
    public StartingFilterParams Parameters { get; }
    public StartingFilterView View => new(_pools.View, _data.View, _jump.View);

    private GpuStartingStage(GpuEngine engine, SearchCriteria c)
    {
        _pools = new GpuCardPools(engine.Accelerator, c.Rules, c.Characters, c.UnlocksBySlot(), c.IsMultiplayer,
            c.CharacterCardPools);
        // Specialized is cheap and selective, even though Draft consumes its draws first.
        var groups = c.Specialized.Select(w => new Group(0, w.Slot,
            RunModifiers.PriorRewardDraws(RunModifier.Specialized,c.Modifiers)!.Value,
            false, [w.Card], [1])).ToList();
        groups.AddRange(c.StartingCards.GroupBy(w=>(w.Slot,w.Modifier)).Select(g => {
            var wants=g.GroupBy(w=>w.Card).Select(x=>x.OrderByDescending(w=>w.Count).First()).ToArray();
            return new Group(g.Key.Modifier==RunModifier.Draft ? 1 : 2, g.Key.Slot,
                RunModifiers.PriorRewardDraws(g.Key.Modifier,c.Modifiers)!.Value,
                c.StartingCardMatch==CardMatchMode.Any, wants.Select(w=>w.Card).ToArray(), wants.Select(w=>w.Count).ToArray());
        }));
        int slotTable = 2 + groups.Count;
        var data = Enumerable.Repeat(0, slotTable + c.PlayerCount * 3).ToList();
        data[0] = groups.Count; data[1] = slotTable;
        for (int slot=0;slot<c.PlayerCount;slot++)
        {
            var uniform = SpecializedPayload.Pool(c.Rules,c.Characters[slot],c.UnlocksFor(slot),c.IsMultiplayer);
            data[slotTable+slot*3] = _pools.PoolOfSlot[slot];
            data[slotTable+slot*3+1] = data.Count;
            data[slotTable+slot*3+2] = uniform.Length;
            data.AddRange(uniform.Select(card=>_pools.TypeIdOf(card.TypeName)));
        }
        int typeCount = c.Characters.SelectMany((ch,slot) =>
            CardRewardGenerator.PoolFor(c.Rules,ch,c.UnlocksFor(slot),c.IsMultiplayer,c.AddedCardPoolsFor(slot)))
            .Select(card=>_pools.TypeIdOf(card.TypeName)).Max()+1;
        int Upload(Group g)
        {
            int offset=data.Count;
            bool copies=g.Counts.Any(n=>n>1);
            int masks=offset+7;
            if (copies && g.Any && g.Counts.Sum()>32)
            {
                // OR the alternatives rather than truncating a mask or using a CPU fallback.
                data.AddRange([3,g.Slot,0,g.Cards.Length,0,masks,0]);
                data.AddRange(new int[g.Cards.Length]);
                for(int w=0;w<g.Cards.Length;w++)
                    data[masks+w]=Upload(new Group(g.Mode,g.Slot,g.Prior,false,[g.Cards[w]],[g.Counts[w]]));
                return offset;
            }
            data.AddRange([g.Mode,g.Slot,g.Prior,copies ? g.Counts.Sum() : g.Cards.Length,g.Any ? 1 : 0,masks,copies ? 1 : 0]);
            var table=new int[typeCount];
            int bit=0;
            for(int w=0;w<g.Cards.Length;w++)
            {
                int type=_pools.TypeIdOf(g.Cards[w]);
                for(int copy=0;copy<g.Counts[w];copy++,bit++)
                    if(type>=0)table[type]|=g.Any && !copies ? 1 : unchecked((int)(1u<<bit));
            }
            data.AddRange(table);
            return offset;
        }
        for (int i=0;i<groups.Count;i++) data[2+i]=Upload(groups[i]);
        _data=engine.Accelerator.Allocate1D(data.ToArray());
        _jump=engine.Accelerator.Allocate1D(groups.Any(g=>g.Mode==0 && g.Prior==60) ? DraftJump.Table : new ulong[1]);
        float rare=c.Ascension>=7 ? 0.0149f : 0.03f;
        Parameters=new StartingFilterParams { Active=1, PlayerCount=c.PlayerCount, HasCopies=c.StartingCards.Any(w=>w.Count>1) ? 1 : 0,
            RewardsNameHash=GameHash.Deterministic("rewards"), RareOdds=rare,
            RareScaled=(uint)(rare*4294967296.0), UncommonScaled=(uint)((rare+0.37f)*4294967296.0) };
    }

    public int TypeIdOf(string card) => _pools.TypeIdOf(card);

    /// <summary>
    /// A player's Draft pool as card ids: rares, uncommons, commons, each in drawing order. Null
    /// when a rarity is too small to fill a round or a card is listed twice, where a round's later
    /// cards need the general walk.
    /// </summary>
    public int[][]? DraftGroups(int slot)
    {
        var view=_pools.View;
        int[] type=view.TypeId.GetAsArray(), group=view.Group.GetAsArray(), start=view.GroupStart.GetAsArray(),
            count=view.GroupCount.GetAsArray(), bases=view.PoolBase.GetAsArray();
        int pool=_pools.PoolOfSlot[slot];
        var result=new[]{4,3,2}.Select(rarity=>
        {
            int at=pool*GpuCardPools.RarityCount+rarity;
            return Enumerable.Range(start[at],count[at]).Select(i=>type[bases[pool]+group[i]]).ToArray();
        }).ToArray();
        var ids=result.SelectMany(g=>g).ToArray();
        return result.Any(g=>g.Length<3) || ids.Distinct().Count()!=ids.Length ? null : result;
    }

    public static GpuStartingStage? TryCreate(GpuEngine engine, SearchCriteria c)
    {
        if(c.StartingCards.Count==0 && c.Specialized.Count==0) return null;
        if(c.Characters.Count!=c.PlayerCount) return null;
        if(c.Specialized.Count>0 && RunModifiers.PriorRewardDraws(RunModifier.Specialized,c.Modifiers) is null) return null;
        if(c.StartingCards.Any(w=>RunModifiers.PriorRewardDraws(w.Modifier,c.Modifiers) is null)) return null;
        return new GpuStartingStage(engine,c);
    }
    public void Dispose() { _data.Dispose(); _jump.Dispose(); _pools.Dispose(); }
}
