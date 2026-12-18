namespace Sts2.SeedFinder.Core;

/// <summary>Acquisition effects explicitly supported beyond passive reward/bag behavior.</summary>
public static class RouteRelicEffects
{
    public const int OldCoinGold=300;
    public static bool Carries(string item,string source)=>item=="old_coin" && source is "Elite combat" or "Chest";
    public static IEnumerable<RunGoldIncome> AcquisitionIncome(IEnumerable<RunOccurrence> selected)=>selected
        .Where(o=>o.Kind=="relic" && Carries(o.Item,o.Source))
        .DistinctBy(o=>(o.Act,o.Row,o.Column,o.Slot,o.Item,o.Source))
        .Select(o=>new RunGoldIncome(o.Act,o.Row,o.Column,o.Slot,OldCoinGold,o.Item));
}
