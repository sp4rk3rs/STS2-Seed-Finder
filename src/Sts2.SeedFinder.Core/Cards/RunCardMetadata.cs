using Sts2.SeedFinder.Core.Acts;

namespace Sts2.SeedFinder.Core.Cards;

/// <summary>Factual card types and colorless pool order exported from the installed game.</summary>
public sealed record RunCardMetadata(string Pool, string Name, string Rarity, string Mode, string Type, string[] Epochs)
{
    public string Slug => CardCatalog.Slug(Name);
    private static readonly Lazy<RunCardMetadata[]> Main = new(() => RouteMetadata.Read<RunCardMetadata[]>("RunCardData", GameBranch.Main));
    private static readonly Lazy<RunCardMetadata[]> Beta = new(() => RouteMetadata.Read<RunCardMetadata[]>("RunCardData", GameBranch.Beta));
    public static IReadOnlyList<RunCardMetadata> All(GameRules rules) => (rules.Branch == GameBranch.Main ? Main : Beta).Value;
    public static RunCardMetadata[] For(GameRules rules, string pool, UnlockState unlocks, bool multiplayer) => All(rules)
        .Where(c => c.Pool == pool && c.Rarity is "Common" or "Uncommon" or "Rare")
        .Where(c => c.Mode != (multiplayer ? "SingleplayerOnly" : "MultiplayerOnly"))
        .Where(c => c.Epochs.All(unlocks.IsEpochRevealed)).ToArray();
}
