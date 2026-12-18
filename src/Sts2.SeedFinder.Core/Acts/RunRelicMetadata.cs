namespace Sts2.SeedFinder.Core.Acts;

/// <summary>Shop eligibility and hook names read from the installed game's models.</summary>
public sealed record RunRelicMetadata(string Name,bool ShopAllowed,string[] Hooks,int MerchantCost=0)
{
    private static readonly Lazy<Dictionary<string,RunRelicMetadata>> Main=new(()=>Load(GameBranch.Main));
    private static readonly Lazy<Dictionary<string,RunRelicMetadata>> Beta=new(()=>Load(GameBranch.Beta));
    private static Dictionary<string,RunRelicMetadata> Load(GameBranch branch) =>
        RouteMetadata.Read<RunRelicMetadata[]>("RunRelicData",branch).ToDictionary(r=>GameHash.SnakeCase(r.Name));
    public static RunRelicMetadata? Find(GameRules rules,string slug) =>
        (rules.Branch==GameBranch.Main?Main:Beta).Value.GetValueOrDefault(slug);
    public bool HasPersistentRewardChanges => Hooks.Any(h=>h.Contains("Reward",StringComparison.Ordinal)
        || h.Contains("RewardOptions",StringComparison.Ordinal) || h.Contains("Merchant",StringComparison.Ordinal)
        || h.Contains("PotionReward",StringComparison.Ordinal) || h.Contains("GeneratedMap",StringComparison.Ordinal)
        || h.Contains("UnknownMapPoint",StringComparison.Ordinal) || h.Contains("Treasure",StringComparison.Ordinal)
        || h.Contains("Gold",StringComparison.Ordinal) || h=="ModifyOddsIncreaseForUnrolledRoomType");
    public bool ChangesBaseRewards => HasPersistentRewardChanges
        || Hooks.Contains("AfterObtained") && Name is not ("ArcaneScroll" or "HeftyTablet" or "MassiveScroll"
            or "LeadPaperweight" or "LostCoffer" or "Kaleidoscope" or "GoldenPearl" or "NutritiousOyster" or "NewLeaf");
}
