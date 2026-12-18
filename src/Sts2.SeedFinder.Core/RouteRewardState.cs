using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Map;

namespace Sts2.SeedFinder.Core;
internal sealed class UnsupportedRouteException(string message):Exception(message);

/// <summary>
/// Predicts base rewards along an actual path. Unrelated relics are skipped, potions are not
/// used, shops are not restocked, and reward-changing relic hooks are deliberately excluded.
/// Every branch owns its RNG counters and deques, including removals caused by shop stock.
/// </summary>
public sealed class RouteRewardState
{
    private readonly SearchCriteria _criteria;
    private readonly GameRules _rules;
    public CombatRewardState[] Rewards { get; private set; }
    private Rng[] _shops;
    private Rng _treasure;
    private UnknownRoomState _unknown;
    private bool _previousWasShop;
    private RouteBag _shared;
    private RouteBag[] _bags;
    private int _combats;
    /// <summary>Elites fought so far on this route.</summary>
    internal int Elites { get; private set; }
    public List<RunOccurrence> Occurrences { get; private set; } = [];
    public List<RunGoldIncome> GoldIncome { get; private set; } = [];
    public List<RunRelicRule> RelicRules { get; private set; } = [];
    public int[] Priors { get; }
    internal UnknownRoomState Unknown=>_unknown;
    internal bool PreviousWasShop=>_previousWasShop;
    internal int TreasureDraws=>_treasure.Counter;
    internal bool PersonalBagContains(int slot,string slug)=>_bags[slot].Contains(slug);
    internal int ShopsUntil(int slot,string slug)=>_bags[slot].ShopsUntil(slug);
    private int _shopVisits;
    private Rng? _beforeChestAwards;
    private List<PoolRelic> _chestOffers=[];
    private (int Act,int Row,int Column)? _chestLocation;

    /// <summary>The run's bags as they start out. Routes copy them, so one set serves them all.</summary>
    internal static (RouteBag Shared,RouteBag[] Players) Bags(ulong seed,SearchCriteria criteria)
    {
        var (shared,bags)=RunGenerator.RelicBags(seed,criteria);
        return (new(criteria.Rules,shared),bags.Select(b=>new RouteBag(criteria.Rules,b)).ToArray());
    }

    public RouteRewardState(ulong seed, SearchCriteria criteria, int[] priors) : this(seed,criteria,priors,Bags(seed,criteria)) { }
    internal RouteRewardState(ulong seed, SearchCriteria criteria, int[] priors, (RouteBag Shared,RouteBag[] Players) bags)
    {
        _criteria = criteria; _rules = criteria.Rules; Priors = priors;
        Rewards = Enumerable.Range(0,criteria.PlayerCount).Select(s=>new CombatRewardState(seed,s,priors[s])).ToArray();
        _shops = Enumerable.Range(0,criteria.PlayerCount).Select(s=>new Rng(unchecked(seed+(ulong)s),"shops")).ToArray();
        _treasure = new Rng(seed,"treasure_room_relics");
        _unknown=new UnknownRoomState(seed);
        for(int i=0;i<criteria.ExtraChestPicks*criteria.PlayerCount;i++) _treasure.NextFloat();
        _shared=bags.Shared.Clone(); _bags=Array.ConvertAll(bags.Players,b=>b.Clone());
    }

    public RouteRewardState Clone()
    {
        var result=(RouteRewardState)MemberwiseClone();
        result.Rewards=Rewards.Select(r=>r.Clone()).ToArray();
        result._shops=_shops.Select(r=>r.Clone()).ToArray();
        result._treasure=_treasure.Clone();
        result._unknown=_unknown.Clone();
        result._shared=_shared.Clone(); result._bags=Array.ConvertAll(_bags,b=>b.Clone());
        result.Occurrences=new(Occurrences);
        result.GoldIncome=new(GoldIncome);
        result.RelicRules=new(RelicRules);
        result._beforeChestAwards=_beforeChestAwards?.Clone();
        result._chestOffers=new(_chestOffers);
        return result;
    }

    /// <summary>Branch compatible requested/audited chest claims, preserving exact owners and bag state.</summary>
    public IEnumerable<RouteRewardState> AfterChestAwards(Action? countChoiceState=null)
    {
        if(_beforeChestAwards is null || _chestLocation is not { } where) return [this];
        var awardRng=_beforeChestAwards;
        var assignments=new Dictionary<string,int>();
        var occupied=new HashSet<int>();
        IEnumerable<RouteRewardState> Assign(int index)
        {
            if(index==_chestOffers.Count)
            {
                countChoiceState?.Invoke();
                var variant=Clone(); variant._treasure=awardRng.Clone();
                variant.ShuffleUnclaimed(_chestOffers.Count-assignments.Count,assignments.Count>0);
                variant.Occurrences.RemoveAll(o=>o.Source=="Chest" && o.Act==where.Act && o.Row==where.Row
                    && (!assignments.TryGetValue(o.Item,out int owner) || owner!=o.Slot));
                foreach(var assignment in assignments)
                {
                    var claimedRelic=_chestOffers.Single(r=>r.Slug==assignment.Key);
                    variant._bags[assignment.Value].Remove(claimedRelic);
                    if(RouteRelicEffects.Carries(claimedRelic.Slug,"Chest"))
                        variant.GoldIncome.Add(new(where.Act,where.Row,where.Column,assignment.Value,RouteRelicEffects.OldCoinGold,claimedRelic.Slug));
                }
                foreach(var offered in _chestOffers)
                {
                    bool taken=assignments.TryGetValue(offered.Slug,out int owner);
                    variant.RelicRules.Add(new(where.Act,where.Row,where.Column,taken?owner:-1,offered.Slug,
                        taken?"Take":"Skip",taken
                            ?"This route requires the indicated chest owner to preserve later personal-bag state. Resolve without contests."
                            :"Leave this chest relic unclaimed; the route includes the resulting unclaimed-relic shuffle.","Chest"));
                }
                variant._beforeChestAwards=null; variant._chestOffers=[]; variant._chestLocation=null;
                yield return variant; yield break;
            }
            var relic=_chestOffers[index];
            // Taking an unmodelled effect may be a terminal match, but cannot seed a later
            // base-reward prediction. The caller already checks terminal matches before this.
            if(RunRelicMetadata.Find(_rules,relic.Slug)?.ChangesBaseRewards==false || RouteRelicEffects.Carries(relic.Slug,"Chest"))
                for(int slot=0;slot<_criteria.PlayerCount;slot++)
                {
                    if(occupied.Contains(slot) || !(Wanted("relic",relic.Slug,slot) || RouteRelicPolicy.CanClaimExtraChest(_rules,relic.Slug))) continue;
                    assignments[relic.Slug]=slot; occupied.Add(slot);
                    foreach(var value in Assign(index+1)) yield return value;
                    occupied.Remove(slot); assignments.Remove(relic.Slug);
                }
            foreach(var value in Assign(index+1)) yield return value;
        }
        return Assign(0);
    }

    /// <summary>
    /// State identity for collision-free merging of equivalent route prefixes. Every combat's gold
    /// is listed only once something on the route had to be bought at a certain point of it. Until
    /// then no purchase has happened and only <see cref="Gold"/> matters, which the caller compares
    /// separately so that a richer prefix can stand for a poorer one.
    /// </summary>
    internal RouteKey Key
    {
        get
        {
            var key=new List<ulong>(32){(ulong)(uint)_combats<<32|(uint)_shopVisits<<1|(_previousWasShop?1u:0u),(uint)_treasure.Counter};
            for(int i=0;i<Rewards.Length;i++)
            {
                var r=Rewards[i];
                key.Add((ulong)(uint)r.Draws<<32|(uint)_shops[i].Counter);
                key.Add((ulong)(uint)BitConverter.SingleToInt32Bits(r.RarityOffset)<<32|(uint)BitConverter.SingleToInt32Bits(r.PotionOdds));
            }
            _unknown.AddTo(key); _shared.AddTo(key);
            foreach(var bag in _bags) bag.AddTo(key);
            string text=Occurrences.Count==0?"":string.Join(';',Occurrences.Select(o=>$"{o.Kind}:{o.Item}:{o.Slot}:{o.Source}:{o.Act}:{o.Row}:{o.Column}:{o.GoldCost}:{o.Upgraded}"));
            if(HasShopOffer) text+="/gold:"+string.Join(';',GoldIncome.Select(g=>$"{g.Act}:{g.Row}:{g.Column}:{g.Slot}:{g.Amount}:{g.Item}"));
            return new(key.ToArray(),text);
        }
    }
    private bool HasShopOffer=>Occurrences.Exists(o=>o.Source=="Shop");

    /// <summary>What each player has earned so far, not counting the start of the run.</summary>
    internal int[] Gold
    {
        get
        {
            var gold=new int[Rewards.Length];
            if(!HasShopOffer) foreach(var gain in GoldIncome) gold[gain.Slot]+=gain.Amount;
            return gold;
        }
    }

    private bool Wanted(string kind,string slug,int slot) => _criteria.RunItems.Any(w=>w.Is(kind,slug,slot));
    private void Add(string kind,string slug,int slot,string source,MapPoint point,int act,string instruction,string? condition=null,int? goldCost=null,bool upgraded=false)
    {
        if(Wanted(kind,slug,slot)) Occurrences.Add(new(kind,slug,slot,source,act,point.Coord.Row,
            point.Coord.Col+1,instruction,condition,goldCost,upgraded));
    }

    private static PoolRelic? Pull(RouteBag bag,string rarity,bool back,bool shop=false)
    {
        if(!bag.Any(rarity))
            throw new UnsupportedRouteException("Relic-deque refresh after exhaustion is outside the current route policy.");
        foreach(string current in rarity switch {
            "Shop" => new[]{"Shop","Common","Uncommon","Rare"},
            "Common" => new[]{"Common","Uncommon","Rare"},
            "Uncommon" => new[]{"Uncommon","Rare"}, _ => new[]{rarity} })
            if(bag.TryTake(current,back,shop,out var relic)) return relic;
        return null;
    }
    /// <summary>
    /// The award phase shuffles whatever nobody claimed. A solo player who skips never reaches it,
    /// which costs nothing to say on main, where shuffling one relic draws nothing either, but on
    /// beta a claim costs the shuffle's one draw and a solo skip does not.
    /// </summary>
    private void ShuffleUnclaimed(int remaining,bool anyClaimed)
    {
        if(_criteria.PlayerCount==1 && !anyClaimed)return;
        _rules.BurnShuffle(_treasure,remaining);
    }
    private void RemoveShared(PoolRelic relic)=>_shared.Remove(relic);

    private const string ShopCondition="The offer is predicted; reaching the required gold balance is not simulated. Do not restock or take merchant-changing effects.";

    /// <summary>
    /// Five character cards by type, then two colorless by rarity. <paramref name="rolls"/> is the
    /// stream rarities and upgrades come off: the player's Rewards on main, Shops itself on beta.
    /// Picks and prices are always Shops. Beta chooses the sale card after stocking everything.
    /// </summary>
    private void StockCards(int slot,MapPoint point,int act,string location,Rng rolls,bool saleFirst)
    {
        var shops=_shops[slot];
        int sale=saleFirst?shops.NextInt(5):-1;
        var character=RunCardMetadata.For(_rules,_criteria.Characters[slot].ToString(),_criteria.UnlocksFor(slot),_criteria.IsMultiplayer);
        var colorless=RunCardMetadata.For(_rules,"Colorless",_criteria.UnlocksFor(slot),_criteria.IsMultiplayer);
        var offered=new HashSet<string>();
        var stock=new List<(RunCardMetadata Card,int BaseCost,int Price,bool Colorless)>(7);
        int Price(int baseCost)=>(int)MathF.Round(baseCost*shops.NextFloat(0.95f,1.05f));
        foreach(string type in new[]{"Attack","Attack","Skill","Skill","Power"})
        {
            float roll=rolls.NextFloat();
            float rare=(_criteria.Ascension>=7 ? 0.045f : 0.09f)+Rewards[slot].RarityOffset;
            string rarity=roll<rare ? "Rare" : roll<rare+0.37f ? "Uncommon" : "Common";
            var choices=character.Where(c=>c.Type==type && !offered.Contains(c.Name)).ToArray();
            for(int cycle=0;cycle<3 && !choices.Any(c=>c.Rarity==rarity);cycle++)
                rarity=rarity=="Common" ? "Uncommon" : rarity=="Uncommon" ? "Rare" : "Common";
            var pool=choices.Where(c=>c.Rarity==rarity).ToArray();
            if(pool.Length==0) throw new InvalidOperationException("No merchant card of the required type.");
            var card=pool[shops.NextInt(pool.Length)]; offered.Add(card.Name);
            rolls.NextFloat();
            int baseCost=rarity=="Rare"?150:rarity=="Uncommon"?75:50;
            int price=Price(baseCost);
            // SetOnSale calls CalcCost again, consuming one more Shops draw. On main that
            // extra draw shifts later card identities, not merely the displayed price.
            if(stock.Count==sale) price=Price(baseCost)/2;
            stock.Add((card,baseCost,price,false));
        }
        foreach(string rarity in new[]{"Uncommon","Rare"})
        {
            var pool=colorless.Where(c=>c.Rarity==rarity && !offered.Contains(c.Name)).ToArray();
            var card=pool[shops.NextInt(pool.Length)]; offered.Add(card.Name);
            rolls.NextFloat();
            int baseCost=(int)MathF.Round((rarity=="Rare"?150:75)*1.15f);
            stock.Add((card,baseCost,Price(baseCost),true));
        }
        if(!saleFirst)
        {
            sale=shops.NextInt(5);
            stock[sale]=stock[sale] with{Price=Price(stock[sale].BaseCost)/2};
        }
        foreach(var entry in stock)
            Add("card",entry.Card.Slug,slot,"Shop",point,act,
                $"{location}: at shop visit {_shopVisits}, P{slot+1} can buy {(entry.Colorless?"colorless card ":"")}{CardCatalog.Display(entry.Card.Name)} for {entry.Price} gold.",
                ShopCondition,entry.Price);
    }

    /// <summary>Three relics off the back of the player's own bag. Both rarity rolls come before either pull.</summary>
    private void StockRelics(int slot,MapPoint point,int act,string location,Rng rolls)
    {
        var shops=_shops[slot];
        var rarities=new[]{ChestRelics.RollRarity(rolls.NextFloat()),ChestRelics.RollRarity(rolls.NextFloat()),"Shop"};
        for(int entry=0;entry<rarities.Length;entry++)
        {
            var relic=Pull(_bags[slot],rarities[entry],true,true); float priceRoll=shops.NextFloat(0.85f,1.15f);
            if(relic is not { } value) continue;
            int baseCost=RunRelicMetadata.Find(_rules,value.Slug)!.MerchantCost;
            int? price=baseCost>0 ? (int)Math.Round(baseCost*priceRoll) : null;
            RemoveShared(value);
            Add("relic",value.Slug,slot,"Shop",point,act,
                $"{location}: at shop visit {_shopVisits}, P{slot+1} can buy {ShopRelics.TitleCase(value.Slug)} from relic slot {entry+1}"
                    +(price is null?".":$" for {price} gold."),
                ShopCondition,price);
        }
    }

    public MapPointType Visit(MapPoint point,int actIndex)
    {
        _unknown.EnterAct(actIndex);
        if(point.PointType==MapPointType.Unknown)
        {
            if(!_criteria.RunSearchUnknownRooms)throw new UnsupportedRouteException("Unknown-room traversal is disabled.");
            var outcome=_unknown.Roll(UnknownRoomState.ShopBlocked(_previousWasShop,point.Children),_criteria.RunSearchFirstRun);
            if(outcome is null)throw new UnsupportedRouteException("Unknown room resolves to an Event; event choices are not implemented.");
            point=new MapPoint(point.Coord.Col,point.Coord.Row){PointType=outcome.Value};
        }
        _previousWasShop=point.PointType==MapPointType.Shop;
        int act=actIndex+1;
        if(actIndex==2 && point.Coord.Row>=_rules.Acts.ByIndex[2][0].GetNumberOfRooms(_criteria.IsMultiplayer)+1-7)
        {
            _shared.DropForAct3();
            foreach(var bag in _bags) bag.DropForAct3();
        }
        string location=$"Act {act}, row {point.Coord.Row}, column {point.Coord.Col+1}";
        if(point.PointType is MapPointType.Monster or MapPointType.Elite or MapPointType.Boss)
        {
            _combats+=1<<(actIndex*8);
            if(point.PointType==MapPointType.Elite) Elites++;
            // The final act's boss gives no normal reward set.
            if(point.PointType==MapPointType.Boss && actIndex==2) return point.PointType;
            for(int slot=0;slot<_criteria.PlayerCount;slot++)
            {
                var reward=Rewards[slot].Next(_rules,point.PointType,_criteria.Characters[slot],actIndex,
                    _criteria.Ascension,_criteria.UnlocksFor(slot),_criteria.IsMultiplayer,out string? rarity);
                GoldIncome.Add(new(act,point.Coord.Row,point.Coord.Col+1,slot,Rewards[slot].LastGold));
                string source=point.PointType==MapPointType.Monster ? "Normal combat" : point.PointType==MapPointType.Elite ? "Elite combat" : "Boss combat";
                foreach(var card in reward.Cards)
                    Add("card",card.Slug,slot,source,point,act,
                        $"{location}: P{slot+1} takes {CardCatalog.Display(card.TypeName)} from the {source.ToLowerInvariant()} reward.",upgraded:card.Upgraded);
                if(Rewards[slot].LastPotion is { } potion)
                    Add("potion",potion.Slug,slot,source,point,act,
                        $"{location}: P{slot+1} takes {potion.Title} from the {source.ToLowerInvariant()} reward.");
                if(rarity is not null && Pull(_bags[slot],rarity,false) is { } relic)
                {
                    RemoveShared(relic);
                    bool optional=RouteRelicPolicy.CanTakeOptionalElite(_rules,relic.Slug);
                    bool funds=RouteRelicEffects.Carries(relic.Slug,"Elite combat");
                    if(funds)GoldIncome.Add(new(act,point.Coord.Row,point.Coord.Col+1,slot,RouteRelicEffects.OldCoinGold,relic.Slug));
                    RelicRules.Add(new(act,point.Coord.Row,point.Coord.Col+1,slot,relic.Slug,
                        funds?"Take":optional?"Optional":"Skip",funds
                            ?"Grants 300 gold to this player here; included in later checked purchase budgets."
                            :optional
                            ?"Taking or skipping this audited combat-only elite relic preserves tracked rewards, bags, prices, gold and deck predicates. Combat survival remains unverified."
                            :"Its acquisition effects are not supported as an optional choice before later predictions."));
                    Add("relic",relic.Slug,slot,"Elite combat",point,act,
                        $"{location}: P{slot+1} takes {ShopRelics.TitleCase(relic.Slug)} from the elite reward.");
                }
            }
        }
        else if(point.PointType==MapPointType.Shop)
        {
            _shopVisits++;
            for(int slot=0;slot<_criteria.PlayerCount;slot++)
            {
                if(_rules.MerchantOnShops)
                {
                    var shops=_shops[slot];
                    StockRelics(slot,point,act,location,shops);
                    // All three potions are created before any is priced: three times rarity and
                    // pick, then three prices. Nothing branches, so the order does not show.
                    for(int i=0;i<9;i++) shops.NextFloat();
                    StockCards(slot,point,act,location,shops,saleFirst:false);
                }
                else
                {
                    StockCards(slot,point,act,location,Rewards[slot].Random,saleFirst:true);
                    StockRelics(slot,point,act,location,Rewards[slot].Random);
                    // Three potions each take rarity + pick, then a price draw.
                    for(int i=0;i<9;i++) _shops[slot].NextFloat();
                }
            }
        }
        else if(point.PointType==MapPointType.Treasure)
        {
            _chestOffers=[]; _chestLocation=(act,point.Coord.Row,point.Coord.Col+1);
            // Every player also gets gold of their own from a chest, one draw off their Rewards stream.
            // It moves every later fight's rewards, so it has to be taken whoever claims the relics.
            for(int slot=0;slot<_criteria.PlayerCount;slot++)
                GoldIncome.Add(new(act,point.Coord.Row,point.Coord.Col+1,slot,RouteGoals.ChestGold(Rewards[slot].Random,_criteria.Ascension)));
            for(int offer=0;offer<_criteria.PlayerCount;offer++)
            {
                var relic=Pull(_shared,ChestRelics.RollRarity(_treasure.NextFloat()),false);
                if(relic is not { } r) continue;
                _chestOffers.Add(r);
                for(int slot=0;slot<_criteria.PlayerCount;slot++)
                    Add("relic",r.Slug,slot,"Chest",point,act,
                        $"{location}: assign {ShopRelics.TitleCase(r.Slug)} to P{slot+1}.","Use distinct player assignments without contests.");
            }
            _beforeChestAwards=_treasure.Clone();
            // This policy explicitly skips every non-target chest. In co-op, the unclaimed
            // list is shuffled before all players' explicit skips are resolved.
            ShuffleUnclaimed(_chestOffers.Count,false);
        }
        else if(point.PointType is not (MapPointType.RestSite or MapPointType.Ancient))
            throw new ArgumentException("This room type needs an event/unknown-room handler.");
        return point.PointType;
    }
}
