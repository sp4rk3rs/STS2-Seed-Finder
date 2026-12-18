namespace Sts2.SeedFinder.Core;

public sealed record RunGoldIncome(int Act,int Row,int Column,int Slot,int Amount,string? Item=null);
public sealed record RunGoldBudget(int Act,int Row,int Column,int Slot,int GoldBefore,int RequiredGold,int GoldAfter);

/// <summary>Checks required purchases in route order. No extra purchases or gold-generating actions.</summary>
public static class RouteGoldBudget
{
    public const int StartingGold=99;
    public static int StartingBalance(string? neowPick)=>neowPick switch
    {
        "golden_pearl"=>StartingGold+150,
        "cursed_pearl"=>StartingGold+333,
        "silken_tress"=>0,
        _=>StartingGold
    };

    public static bool TryCheck(int players,IReadOnlyList<RunRouteStep> route,IEnumerable<RunGoldIncome> income,
        IEnumerable<RunOccurrence> selected,IReadOnlyDictionary<int,string> neowPicks,out RunGoldBudget[] budget)
    {
        var balances=Enumerable.Range(0,players).Select(slot=>StartingBalance(neowPicks.GetValueOrDefault(slot))).ToArray();
        var selectedItems=selected.ToArray();
        var carried=income.ToArray();
        var acquired=RouteRelicEffects.AcquisitionIncome(selectedItems).Where(g=>!carried.Any(existing=>
            existing.Item==g.Item && existing.Act==g.Act && existing.Row==g.Row && existing.Column==g.Column && existing.Slot==g.Slot));
        var earned=carried.Concat(acquired).ToLookup(g=>(g.Act,g.Row,g.Column));
        var purchases=selectedItems.Where(m=>m.Source=="Shop").DistinctBy(m=>(m.Act,m.Row,m.Column,m.Slot,m.Kind,m.Item))
            .ToLookup(m=>(m.Act,m.Row,m.Column));
        var checks=new List<RunGoldBudget>();
        var visited=new HashSet<(int,int,int)>();
        foreach(var step in route)
        {
            var location=(step.Act,step.Row,step.Column); visited.Add(location);
            foreach(var gain in earned[location]) balances[gain.Slot]=checked(balances[gain.Slot]+gain.Amount);
            foreach(var basket in purchases[location].GroupBy(m=>m.Slot))
            {
                if(basket.Any(m=>m.GoldCost is null or <0)) {budget=[];return false;}
                int cost=basket.Sum(m=>m.GoldCost!.Value),slot=basket.Key;
                if(cost>balances[slot]) {budget=[];return false;}
                checks.Add(new(step.Act,step.Row,step.Column,slot,balances[slot],cost,balances[slot]-cost));
                balances[slot]-=cost;
            }
        }
        if(purchases.Any(group=>!visited.Contains(group.Key))) {budget=[];return false;}
        budget=checks.ToArray();return true;
    }
}
