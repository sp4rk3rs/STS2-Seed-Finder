using Sts2.SeedFinder.Core.Map;

namespace Sts2.SeedFinder.Core;

/// <summary>Base unknown-room odds, with independent run RNG and act-local pity.</summary>
public sealed class UnknownRoomState
{
    private Rng _random;
    private int _act=-1,_visited;
    public float Monster {get;private set;}=.1f;
    public float Elite {get;private set;}=-1f;
    public float Treasure {get;private set;}=.02f;
    public float Shop {get;private set;}=.03f;
    public int Visited=>_visited;
    public UnknownRoomState(ulong seed)=>_random=new Rng(seed,"unknown_map_point");
    public UnknownRoomState Clone(){var copy=(UnknownRoomState)MemberwiseClone();copy._random=_random.Clone();return copy;}
    public string Key=>$"{_act},{_visited},{_random.Counter},{BitConverter.SingleToInt32Bits(Monster)},{BitConverter.SingleToInt32Bits(Elite)},{BitConverter.SingleToInt32Bits(Treasure)},{BitConverter.SingleToInt32Bits(Shop)}";
    internal void AddTo(List<ulong> key)
    {
        key.Add((ulong)(uint)_act<<32|(uint)_visited);key.Add((ulong)(uint)_random.Counter<<32|(uint)BitConverter.SingleToInt32Bits(Monster));
        key.Add((ulong)(uint)BitConverter.SingleToInt32Bits(Elite)<<32|(uint)BitConverter.SingleToInt32Bits(Treasure));
        key.Add((uint)BitConverter.SingleToInt32Bits(Shop));
    }
    public void EnterAct(int act)
    {
        if(act==_act)return;
        _act=act;Monster=.1f;Elite=-1f;Treasure=.02f;Shop=.03f;
    }
    public static bool ShopBlocked(bool previousWasShop,IReadOnlyList<MapPoint> children)=>previousWasShop
        || children.Count>0 && children.All(p=>p.PointType==MapPointType.Shop);
    /// <returns>Null denotes an Event outcome, whose choices are not supported yet.</returns>
    /// <param name="juzu">Juzu Bracelet removes fights and elites from the roll, so their odds neither apply nor grow.</param>
    public MapPointType? Roll(bool shopBlocked,bool firstProfileRun=false,bool juzu=false)
    {
        int previous=_visited++;
        if(firstProfileRun && previous<3)return previous<2?null:MapPointType.Monster;
        float roll=_random.NextFloat(),sum=juzu?0f:Monster;
        MapPointType? result=!juzu&&roll<=sum?MapPointType.Monster:null;
        if(result is null)
        {
            // Elite odds are disabled under supported modifiers. Retain the actual
            // negative counter progression in state rather than treating it as zero.
            if(!juzu&&Elite>=0){sum+=Elite;if(roll<=sum)result=MapPointType.Elite;}
            if(result is null){sum+=Treasure;if(roll<=sum)result=MapPointType.Treasure;}
            if(result is null && !shopBlocked){sum+=Shop;if(roll<=sum)result=MapPointType.Shop;}
        }
        if(!juzu)Monster=result==MapPointType.Monster ? .1f : Monster+.1f;
        if(!juzu)Elite=result==MapPointType.Elite ? -1f : Elite-1f;
        Treasure=result==MapPointType.Treasure ? .02f : Treasure+.02f;
        if(!shopBlocked)Shop=result==MapPointType.Shop ? .03f : Shop+.03f;
        return result;
    }
}
