using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Map;

namespace Sts2.SeedFinder.Core.Cards;

/// <summary>Player reward stream and its two pity counters, carried across room types.</summary>
public sealed class CombatRewardState
{
    public Rng Random { get; private set; }
    public float RarityOffset = CardRewardGenerator.BaseRarityOffset;
    public float PotionOdds = CardRewardGenerator.BasePotionRewardOdds;
    public int Draws => Random.Counter;
    public int LastGold { get; internal set; }
    /// <summary>The potion the last fight dropped, or null when it dropped none.</summary>
    public RunPotionMetadata? LastPotion { get; internal set; }

    public CombatRewardState(ulong seed, int slot, int priorDraws)
    {
        if (priorDraws < 0) throw new ArgumentException("Unknown Neow reward-stream offset.");
        Random = CardRewardGenerator.RewardsRng(seed, slot);
        for (int i = 0; i < priorDraws; i++) Random.NextFloat();
    }

    public CombatRewardState Clone() => new(Random.Clone(), RarityOffset, PotionOdds) {LastGold=LastGold,LastPotion=LastPotion};
    private CombatRewardState(Rng random, float rarity, float potion)
    { Random = random; RarityOffset = rarity; PotionOdds = potion; }

    public FirstFightReward Next(GameRules rules, MapPointType room, Character character, int actIndex, int ascension,
        UnlockState unlocks, bool multiplayer, out string? relicRarity) =>
        CardRewardGenerator.NextCombat(rules, this, room, character, actIndex, ascension, unlocks, multiplayer, out relicRarity);
}
