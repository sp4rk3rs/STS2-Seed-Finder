using Sts2.SeedFinder.Core.Acts;

namespace Sts2.SeedFinder.Core;

public sealed record RunRelicRule(int Act,int Row,int Column,int Slot,string Item,string Disposition,string Reason,string Source="Elite combat");

/// <summary>
/// A deliberately small, audited set. These effects change combat stats/actions only;
/// Elite generation already removes the offered relic from personal and shared bags.
/// Chest claims require separate ownership branches and personal-bag removals.
/// </summary>
public static class RouteRelicPolicy
{
    private static readonly HashSet<string> OptionalEliteRelics=new(StringComparer.Ordinal)
    {
        "vajra","anchor","bag_of_preparation","oddly_smooth_stone","lantern",
        "pen_nib","bronze_scales","orichalcum","red_skull","akabeko"
    };
    public static bool CanTakeOptionalElite(GameRules rules,string slug)=>OptionalEliteRelics.Contains(slug)
        && RunRelicMetadata.Find(rules,slug)?.ChangesBaseRewards==false;
    public static bool CanClaimExtraChest(GameRules rules,string slug)=>CanTakeOptionalElite(rules,slug) || RouteRelicEffects.Carries(slug,"Chest");
}
