using Sts2.SeedFinder.Core.Acts;

namespace Sts2.SeedFinder.Core.Cards;

/// <summary>Factual potion pools, in the game's order, exported from the installed game.</summary>
public sealed record RunPotionMetadata(string Pool, string Name, string Rarity, string[] Epochs)
{
    public string Slug => CardCatalog.Slug(Name);
    /// <summary>The name as the game writes it. Type names carry no apostrophes.</summary>
    public string Title => Name switch
    {
        "GamblersBrew" => "Gambler's Brew", "SoldiersStew" => "Soldier's Stew",
        "MazalethsGift" => "Mazaleth's Gift", "KingsCourage" => "King's Courage",
        "Clarity" => "Clarity Extract",
        _ => CardCatalog.Display(Name).Replace(" Of ", " of ").Replace(" The ", " the ").Replace(" In A", " in a "),
    };
    private static readonly Lazy<RunPotionMetadata[]> Main = new(() => RouteMetadata.Read<RunPotionMetadata[]>("RunPotionData", GameBranch.Main));
    private static readonly Lazy<RunPotionMetadata[]> Beta = new(() => RouteMetadata.Read<RunPotionMetadata[]>("RunPotionData", GameBranch.Beta));
    public static IReadOnlyList<RunPotionMetadata> All(GameRules rules) => (rules.Branch == GameBranch.Main ? Main : Beta).Value;

    private sealed record PoolCache(GameRules Rules, Character Character, UnlockState Unlocks, RunPotionMetadata[] Pool);
    [ThreadStatic] private static PoolCache?[]? _pools;

    /// <summary>What a fight can drop for this character: their own potions first, then the shared ones.</summary>
    public static RunPotionMetadata[] For(GameRules rules, Character character, UnlockState unlocks)
    {
        var cache = _pools ??= new PoolCache?[16];
        ref var hit = ref cache[(int)character & 15];
        if (hit is { } h && ReferenceEquals(h.Rules, rules) && h.Character == character && ReferenceEquals(h.Unlocks, unlocks)) return h.Pool;
        string own = character.ToString();
        var open = All(rules).Where(p => p.Epochs.All(unlocks.IsEpochRevealed)).ToArray();
        RunPotionMetadata[] pool = [.. open.Where(p => p.Pool == own), .. open.Where(p => p.Pool == "Shared")];
        hit = new(rules, character, unlocks, pool);
        return pool;
    }

    /// <summary><c>PotionFactory.CreateRandomPotions</c> for one potion: a rarity roll, then a pick. Always two draws.</summary>
    public static RunPotionMetadata? Roll(Rng rng, RunPotionMetadata[] pool)
    {
        float roll = rng.NextFloat();
        string rarity = roll <= 0.1f ? "Rare" : roll <= 0.35f ? "Uncommon" : "Common";
        int count = pool.Count(p => p.Rarity == rarity);
        if (count == 0) { rng.NextFloat(); return null; }
        int pick = rng.NextInt(count);
        foreach (var potion in pool)
            if (potion.Rarity == rarity && pick-- == 0) return potion;
        return null;
    }
}
