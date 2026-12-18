namespace Sts2.SeedFinder.Core.Cards;

/// <summary>Resolve pools, groups and card ids once per search, not once per seed.</summary>
internal sealed class CardMatchPlan
{
    private sealed record SlotPlan(int Slot, CardEntry[] Pool, PoolIndex Index, int[] Wanted,
        int[] Fights, int[] Counts, bool ScrollBoxes);
    private readonly SlotPlan[][] _groups;
    private readonly SearchCriteria _criteria;
    private readonly int _deepest;
    private readonly int[] _baseDraws;
    private readonly IReadOnlyList<int> _bonesSlots;

    public CardMatchPlan(SearchCriteria criteria)
        : this(criteria, criteria.RewardPriorDraws(), criteria.BonesPickSlots()) { }

    /// <summary>
    /// <paramref name="baseDraws"/> is what each Neow pick costs on every seed; the players in
    /// <paramref name="bonesSlots"/> have a per-seed cost added on top.
    /// </summary>
    public CardMatchPlan(SearchCriteria criteria, int[] baseDraws, IReadOnlyList<int> bonesSlots)
    {
        _criteria = criteria;
        _baseDraws = baseDraws;
        _bonesSlots = bonesSlots;
        _deepest = SeedSearcher.DeepestFight(criteria);
        // Exact "any player" requirements may be met by different players, as before.
        var groups = criteria.Cards.GroupBy(c => (c.Slot,
            Separate: criteria.CardOrder == CardOrder.Exact && c.Slot < 0 && criteria.CardMatch == CardMatchMode.All
                ? c.Card + ":" + c.Fight : ""));
        _groups = groups.Select(group =>
        {
            var wants = criteria.CardOrder == CardOrder.Unordered
                ? group.GroupBy(w => w.Card).Select(g => g.OrderByDescending(w => w.Count).First()).ToArray()
                : group.Distinct().ToArray();
            var slots = group.Key.Slot >= 0 ? new[] { group.Key.Slot } : Enumerable.Range(0, criteria.PlayerCount);
            return slots.Select(slot =>
            {
                var pool = CardRewardGenerator.PoolFor(criteria.Rules, criteria.Characters[slot],
                    criteria.UnlocksFor(slot), criteria.IsMultiplayer, criteria.AddedCardPoolsFor(slot));
                var index = PoolIndex.For(pool);
                var ids = wants.Select(w => Array.FindIndex(pool, p => p.TypeName == w.Card))
                    .Select(i => i < 0 ? -1 : index.TypeIds[i]).ToArray();
                var fights = criteria.CardOrder == CardOrder.AnyPermutation
                    ? SeedSearcher.AnyOrderFights(wants) : wants.Select(w => w.Fight).ToArray();
                return new SlotPlan(slot, pool, index, ids, fights, wants.Select(w => w.Count).ToArray(),
                    criteria.NeowPicks.Any(p=>p.Slot==slot && p.RelicSlug=="scroll_boxes")
                    && !criteria.NeowCriteria.Any(n=>n.Cards.Count>0 && n.ResolveSlots(criteria.PlayerCount).Contains(slot)));
            }).ToArray();
        }).ToArray();
    }

    public bool Matches(ulong seed)
    {
        if (_groups.Length == 0) return true;

        // A seed whose Bones cost the claim order would decide has no single answer for that
        // player's fights, so it cannot match a card asked of them.
        var prior = _bonesSlots.Count == 0 ? _baseDraws
            : _criteria.RewardPriorDrawsFor(seed, _baseDraws, _bonesSlots);
        if (prior is null) return false;

        Span<int> offered = stackalloc int[4 * CardRewardGenerator.MaxPredictableFight * 3];
        int generated = 0;
        foreach (var group in _groups)
        {
            bool matched = false;
            foreach (var slot in group)
            {
                var cards = offered.Slice(slot.Slot * 9, _deepest * 3);
                if ((generated & (1 << slot.Slot)) == 0)
                {
                    CardRewardGenerator.FillHallway(seed, slot.Slot, slot.Pool, slot.Index,
                        _deepest, _criteria.Ascension, slot.ScrollBoxes
                            ? NeowRunPayload.Generate(_criteria.Rules,seed,slot.Slot,_criteria.Characters[slot.Slot],"scroll_boxes",
                                _criteria.UnlocksFor(slot.Slot),_criteria.IsMultiplayer,_criteria.Ascension).Draws : prior[slot.Slot], cards);
                    generated |= 1 << slot.Slot;
                }
                if (_criteria.CardOrder == CardOrder.AnyPermutation && _criteria.CardMatch == CardMatchMode.All)
                    matched = Place(cards, slot.Wanted, slot.Fights, 0, 0);
                else
                {
                    bool any = _criteria.CardMatch == CardMatchMode.Any;
                    matched = !any;
                    for (int i = 0; i < slot.Wanted.Length; i++)
                    {
                        var window = _criteria.CardOrder == CardOrder.Exact
                            ? cards.Slice((slot.Fights[i] - 1) * 3, 3) : cards;
                        bool contains = slot.Wanted[i] >= 0 && (slot.Counts[i] == 1 ? window.Contains(slot.Wanted[i])
                            : Copies(window, slot.Wanted[i]) >= slot.Counts[i]);
                        if (contains == any) { matched = any; break; }
                    }
                }
                if (matched) break;
            }
            if (!matched) return false;
        }
        return true;
    }

    private static bool Place(ReadOnlySpan<int> cards, int[] wanted, int[] fights, int next, int used)
    {
        if (next == wanted.Length) return true;
        for (int i = 0; i < fights.Length; i++)
            if ((used & (1 << i)) == 0 && cards.Slice((fights[i] - 1) * 3, 3).Contains(wanted[next])
                && Place(cards, wanted, fights, next + 1, used | (1 << i))) return true;
        return false;
    }

    private static int Copies(ReadOnlySpan<int> cards, int wanted)
    { int count = 0; foreach (int card in cards) if (card == wanted) count++; return count; }
}
