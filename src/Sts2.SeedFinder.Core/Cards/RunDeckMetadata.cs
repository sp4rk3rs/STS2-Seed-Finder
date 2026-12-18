namespace Sts2.SeedFinder.Core.Cards;

/// <summary>Only factual deck predicates used by the route solver; no game code or assets.</summary>
public sealed record DeckCardFacts(string Name,string Type,string Rarity,string[] Tags,string[] Keywords,
    string[] UpgradedKeywords)
{
    public string Slug=>CardCatalog.Slug(Name);
    public bool BasicStrike=>Rarity=="Basic" && Tags.Contains("Strike");
    public bool Removable=>!Keywords.Contains("Eternal");
    public bool Enchantable=>Type is not ("Curse" or "Status" or "Quest") && !Keywords.Contains("Unplayable");
    public bool Instinct=>Enchantable && Type=="Attack";
    public bool Goopy=>Enchantable && Tags.Contains("Defend");
}
public sealed record RunDeckMetadata(Dictionary<string,string[]> Starters,DeckCardFacts[] Cards)
{
    private static readonly Lazy<RunDeckMetadata> Main=new(()=>RouteMetadata.Read<RunDeckMetadata>("RunDeckData",GameBranch.Main));
    private static readonly Lazy<RunDeckMetadata> Beta=new(()=>RouteMetadata.Read<RunDeckMetadata>("RunDeckData",GameBranch.Beta));
    private static readonly Lazy<Dictionary<string,DeckCardFacts>> MainBySlug=new(()=>Main.Value.Cards.ToDictionary(c=>c.Slug));
    private static readonly Lazy<Dictionary<string,DeckCardFacts>> BetaBySlug=new(()=>Beta.Value.Cards.ToDictionary(c=>c.Slug));
    public static RunDeckMetadata For(GameRules rules)=>(rules.Branch==GameBranch.Main?Main:Beta).Value;
    public static DeckCardFacts Find(GameRules rules,string slug)=>
        (rules.Branch==GameBranch.Main?MainBySlug:BetaBySlug).Value.TryGetValue(slug,out var card)?card
        :throw new InvalidOperationException($"Missing deck facts for {slug} on {rules}.");
}
