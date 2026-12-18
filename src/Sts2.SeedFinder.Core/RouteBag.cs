using Sts2.SeedFinder.Core.Acts;

namespace Sts2.SeedFinder.Core;

/// <summary>
/// One relic bag along a route. The shuffled order never changes after the start of a run, only
/// what is left of it, so every branch shares the order and owns one bit per relic.
/// </summary>
internal sealed class RouteBag
{
    private sealed class Deck
    {
        public required PoolRelic[] Order;
        public UInt128 Shop, DroppedInAct3;
    }

    private readonly Dictionary<string,int> _index;
    private readonly Deck[] _decks;
    private readonly UInt128[] _left;

    public RouteBag(GameRules rules, Dictionary<string,List<PoolRelic>> bag)
    {
        _index=new(StringComparer.Ordinal); _decks=new Deck[bag.Count]; _left=new UInt128[bag.Count];
        int at=0;
        foreach(var (rarity,relics) in bag)
        {
            if(relics.Count>127) throw new InvalidOperationException("A relic deque outgrew its bits.");
            var deck=new Deck{Order=relics.ToArray()};
            for(int i=0;i<deck.Order.Length;i++)
            {
                var relic=deck.Order[i];
                if(RunRelicMetadata.Find(rules,relic.Slug)?.ShopAllowed==true) deck.Shop|=UInt128.One<<i;
                if(ChestRelics.DroppedAtAct3Chest.Contains(relic.Name) || relic.Name=="DragonFruit") deck.DroppedInAct3|=UInt128.One<<i;
            }
            _index[rarity]=at; _decks[at]=deck; _left[at]=(UInt128.One<<deck.Order.Length)-1; at++;
        }
    }
    private RouteBag(RouteBag from) { _index=from._index; _decks=from._decks; _left=(UInt128[])from._left.Clone(); }
    public RouteBag Clone()=>new(this);

    public bool Any(string rarity)=>_index.TryGetValue(rarity,out int at) && _left[at]!=0;

    /// <summary>Takes from the front or the back, or returns false when nothing there qualifies.</summary>
    public bool TryTake(string rarity,bool back,bool shop,out PoolRelic relic)
    {
        relic=default;
        if(!_index.TryGetValue(rarity,out int at)) return false;
        var open=shop?_left[at]&_decks[at].Shop:_left[at];
        if(open==0) return false;
        int i=back?127-(int)UInt128.LeadingZeroCount(open):(int)UInt128.TrailingZeroCount(open);
        relic=_decks[at].Order[i]; _left[at]&=~(UInt128.One<<i);
        return true;
    }

    public void Remove(PoolRelic relic)
    {
        if(!_index.TryGetValue(relic.Rarity,out int at)) return;
        var order=_decks[at].Order;
        for(int i=0;i<order.Length;i++) if(order[i].Name==relic.Name) _left[at]&=~(UInt128.One<<i);
    }

    public void DropForAct3() { for(int i=0;i<_left.Length;i++) _left[i]&=~_decks[i].DroppedInAct3; }

    public bool Contains(string slug)
    {
        for(int d=0;d<_decks.Length;d++)
        for(int i=0;i<_decks[d].Order.Length;i++)
            if(_decks[d].Order[i].Slug==slug && (_left[d]>>i&1)!=0) return true;
        return false;
    }

    /// <summary>
    /// The fewest more shops before the third slot could hold this relic, which every shop takes one
    /// from the back for. Relics that Act 3 may yet drop are not counted as being in the way.
    /// Int32.MaxValue when it is gone or no shop sells it.
    /// </summary>
    public int ShopsUntil(string slug)
    {
        if(!_index.TryGetValue("Shop",out int at)) return int.MaxValue;
        var deck=_decks[at];
        int i=Array.FindIndex(deck.Order,r=>r.Slug==slug);
        if(i<0 || (_left[at]&deck.Shop&(UInt128.One<<i))==0) return int.MaxValue;
        var behind=(_left[at]&deck.Shop&~deck.DroppedInAct3)>>(i+1);
        return 1+(int)UInt128.PopCount(behind);
    }

    public void AddTo(List<ulong> key)
    {
        foreach(var left in _left) { key.Add((ulong)left); key.Add((ulong)(left>>64)); }
    }
}

/// <summary>Everything that decides what a route can still meet, compared exactly.</summary>
internal sealed class RouteKey(ulong[] words,string text) : IEquatable<RouteKey>
{
    private readonly int _hash=Hash(words,text);
    private static int Hash(ulong[] words,string text)
    {
        var hash=new HashCode();
        foreach(ulong word in words) hash.Add(word);
        hash.Add(text,StringComparer.Ordinal);
        return hash.ToHashCode();
    }
    private ulong[] Words=>words;
    private string Text=>text;
    public bool Equals(RouteKey? other)=>other is not null && _hash==other._hash && words.AsSpan().SequenceEqual(other.Words) && text==other.Text;
    public override bool Equals(object? other)=>Equals(other as RouteKey);
    public override int GetHashCode()=>_hash;
}
