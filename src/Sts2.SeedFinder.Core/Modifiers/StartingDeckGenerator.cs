using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;

namespace Sts2.SeedFinder.Core.Modifiers;

/// <summary>
/// Draft offers ten independent sets of three, using base encounter odds without changing pity.
/// Each set blacklists its own cards. Insanity makes thirty independent uniform draws.
/// Verified from the installed v0.111.0 modifier and card factory implementations.
/// </summary>
public static class StartingDeckGenerator
{
    public static CardEntry[] Pool(GameRules rules, RunModifier modifier, Character character,
        UnlockState? unlocks = null, bool isMultiplayer = true,
        IReadOnlyList<Character>? addedCharacters = null) => modifier switch
    {
        RunModifier.Draft => CardRewardGenerator.PoolFor(rules, character, unlocks, isMultiplayer, addedCharacters),
        RunModifier.Insanity => SpecializedPayload.Pool(rules, character, unlocks, isMultiplayer),
        _ => throw new ArgumentException("Starting deck prediction supports Draft and Insanity."),
    };

    public static CardEntry[][] Generate(GameRules rules, ulong seed, int slot, Character character, RunModifier modifier,
        int ascension = 0, UnlockState? unlocks = null, bool isMultiplayer = true, int priorDraws = 0,
        IReadOnlyList<Character>? addedCharacters = null)
    {
        var pool = Pool(rules, modifier, character, unlocks, isMultiplayer, addedCharacters);
        Span<int> drawn = stackalloc int[30];
        Fill(seed, slot, modifier, pool, PoolIndex.For(pool), ascension, priorDraws, drawn);
        int width = modifier == RunModifier.Draft ? 3 : 30;
        var offers = new CardEntry[30 / width][];
        for (int i = 0; i < offers.Length; i++)
        {
            offers[i] = new CardEntry[width];
            for (int j = 0; j < width; j++) offers[i][j] = pool[drawn[i * width + j]];
        }
        return offers;
    }

    internal static void Fill(ulong seed, int slot, RunModifier modifier, CardEntry[] pool,
        PoolIndex index, int ascension, int priorDraws, Span<int> drawn)
    {
        var rng = CardRewardGenerator.RewardsRng(seed, slot);
        for (int i = 0; i < priorDraws; i++) rng.NextFloat();
        if (modifier == RunModifier.Insanity)
        {
            for (int i = 0; i < 30; i++) drawn[i] = rng.NextInt(0, pool.Length);
            return;
        }
        float rareOdds = ascension >= CardRewardGenerator.Scarcity ? 0.0149f : 0.03f;
        for (int round = 0; round < 10; round++)
        {
            var offer = drawn.Slice(round * 3, 3);
            for (int i = 0; i < 3; i++)
            {
                float roll = rng.NextFloat();
                var rarity = roll < rareOdds ? CardRarity.Rare
                    : roll < rareOdds + 0.37f ? CardRarity.Uncommon : CardRarity.Common;
                rarity = CardRewardGenerator.NextAllowedRarity(rarity, index, pool, offer[..i]);
                int count = CardRewardGenerator.CountAvailable(index, pool, offer[..i], rarity);
                offer[i] = CardRewardGenerator.NthAvailable(index, pool, offer[..i], rarity, rng.NextInt(0, count));
            }
        }
    }
}

public sealed record StartingCardCriterion(int Slot, RunModifier Modifier, string Card, int Count = 1);

internal sealed class StartingCardPlan
{
    private sealed record Candidate(int Slot, RunModifier Modifier, CardEntry[] Pool, PoolIndex Index,
        int[] Wanted, int[] Counts, int[] Picks, int PriorDraws);
    private readonly Candidate[][] _groups;
    private readonly int _ascension;
    private readonly CardMatchMode _mode;

    public StartingCardPlan(SearchCriteria c)
    {
        _ascension = c.Ascension;
        _mode = c.StartingCardMatch;
        _groups = c.StartingCards.GroupBy(w => (w.Slot, w.Modifier)).Select(group =>
        {
            var slots = group.Key.Slot < 0 ? Enumerable.Range(0, c.PlayerCount) : new[] { group.Key.Slot };
            return slots.Select(slot =>
            {
                var pool = StartingDeckGenerator.Pool(c.Rules, group.Key.Modifier, c.Characters[slot],
                    c.UnlocksFor(slot), c.IsMultiplayer, c.AddedCardPoolsFor(slot));
                var index = PoolIndex.For(pool);
                var wants = group.GroupBy(w => w.Card).Select(g => g.OrderByDescending(w => w.Count).First()).ToArray();
                var wanted = wants.Select(w => Array.FindIndex(pool, x => x.TypeName == w.Card))
                    .Select(i => i < 0 ? -1 : index.TypeIds[i]).ToArray();
                var counts = wants.Select(w => w.Count).ToArray();
                var picks = wanted.SelectMany((id, i) => Enumerable.Repeat(id, counts[i])).ToArray();
                return new Candidate(slot, group.Key.Modifier, pool, index, wanted, counts, picks,
                    RunModifiers.PriorRewardDraws(group.Key.Modifier, c.Modifiers) ?? 0);
            }).ToArray();
        }).ToArray();
    }

    public bool Matches(ulong seed)
    {
        Span<int> cards = stackalloc int[30];
        foreach (var group in _groups)
        {
            bool ok = false;
            foreach (var c in group)
            {
                StartingDeckGenerator.Fill(seed, c.Slot, c.Modifier, c.Pool, c.Index, _ascension, c.PriorDraws, cards);
                for (int i = 0; i < cards.Length; i++) cards[i] = c.Index.TypeIds[cards[i]];
                ok = MatchesCards(cards, c.Wanted, c.Counts, c.Picks, c.Modifier == RunModifier.Draft, _mode);
                if (ok) break;
            }
            if (!ok) return false;
        }
        return true;
    }

    // For Draft, ALL means the requested cards can actually be picked: one choice per round.
    internal static bool MatchesCards(ReadOnlySpan<int> cards, ReadOnlySpan<int> wanted, bool draft, CardMatchMode mode)
        => MatchesCards(cards, wanted, Enumerable.Repeat(1, wanted.Length).ToArray(), wanted, draft, mode);

    internal static bool MatchesCards(ReadOnlySpan<int> cards, ReadOnlySpan<int> wanted, ReadOnlySpan<int> counts,
        ReadOnlySpan<int> picks, bool draft, CardMatchMode mode)
    {
        for (int i = 0; i < wanted.Length; i++)
        {
            int copies = 0;
            if (wanted[i] >= 0)
            {
                if (counts[i] == 1) copies = cards.Contains(wanted[i]) ? 1 : 0;
                else if (draft)
                { for (int round = 0; round < 10; round++) if (cards.Slice(round * 3, 3).Contains(wanted[i])) copies++; }
                else foreach (int card in cards) if (card == wanted[i]) copies++;
            }
            bool enough = copies >= counts[i];
            if (mode == CardMatchMode.Any && enough) return true;
            if (mode == CardMatchMode.All && !enough) return false;
        }
        if (mode == CardMatchMode.Any) return false;
        if (!draft) return true;
        if (picks.Length > 10) return false;
        Span<int> owner = stackalloc int[10];
        owner.Fill(-1);
        for (int i = 0; i < picks.Length; i++)
        {
            int visited = 0;
            if (!Assign(i, cards, picks, owner, ref visited)) return false;
        }
        return true;
    }

    private static bool Assign(int pick, ReadOnlySpan<int> cards, ReadOnlySpan<int> wanted, Span<int> owner, ref int visited)
    {
        for (int round = 0; round < 10; round++)
        {
            int bit = 1 << round;
            if ((visited & bit) != 0 || !cards.Slice(round * 3, 3).Contains(wanted[pick])) continue;
            visited |= bit;
            if (owner[round] < 0 || Assign(owner[round], cards, wanted, owner, ref visited))
            {
                owner[round] = pick;
                return true;
            }
        }
        return false;
    }
}
