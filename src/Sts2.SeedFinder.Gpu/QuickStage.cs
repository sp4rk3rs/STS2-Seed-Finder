using ILGPU;
using ILGPU.Runtime;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;

namespace Sts2.SeedFinder.Gpu;

/// <summary>What the first pass tests. One kernel per kind, so each stays small.</summary>
internal enum QuickKind { Relics, Specialized, Draft, Streak }

/// <summary>One search's first pass: which kernel, its settings and its tables. See <see cref="QuickFilter"/>.</summary>
internal sealed class QuickStage : IDisposable
{
    public required QuickKind Kind { get; init; }
    public required QuickParams Params { get; init; }

    /// <summary>The first pass settles every shop relic, and nothing needs a run generated.</summary>
    public bool SettlesRun { get; init; }

    /// <summary>A Draft test to run on what this pass leaves, before the full filter.</summary>
    public QuickStage? Then { get; private set; }

    private readonly MemoryBuffer1D<int, Stride1D.Dense> _data;
    private readonly MemoryBuffer1D<ulong, Stride1D.Dense> _jump;
    public ArrayView<int> Data => _data.View;
    public ArrayView<ulong> Jump => _jump.View;

    private QuickStage(GpuEngine engine, int[] data, ulong[] jump)
    {
        _data = engine.Accelerator.Allocate1D(data.Length == 0 ? new int[1] : data);
        _jump = engine.Accelerator.Allocate1D(jump.Length == 0 ? new ulong[1] : jump);
    }

    public void Dispose() { _data.Dispose(); _jump.Dispose(); Then?.Dispose(); }

    /// <summary>The most selective test for its cost that this search has, or null for none.</summary>
    public static QuickStage? TryCreate(GpuEngine engine, SearchCriteria c, GpuStartingStage? starting, ChestStreakParams streak)
    {
        // Wanting most of the Draft's ten rounds rejects a seed in a round or two, which beats rolling
        // a single chest, though not two. What is left is few enough for the CPU to check the chest.
        if (c.StartingCards.Sum(w => w.Count) >= 8 && c.ChestRelicsWanted.Count < 2 && c.Specialized.Count == 0 && c.ShopRelicsWanted.Count == 0)
            if (Draft(engine, c, starting) is { } draft) return draft;
        if ((Relics(engine, c) ?? Specialized(engine, c)) is { } first)
        {
            first.Then = Draft(engine, c, starting);
            return first;
        }
        if (streak.Active != 0)
            return new QuickStage(engine, [], []) { Kind = QuickKind.Streak, Params = new QuickParams { Streak = streak } };
        return Draft(engine, c, starting);
    }

    private static QuickStage? Relics(GpuEngine engine, SearchCriteria c)
    {
        if (c.ChestRelicsWanted.Count == 0 && c.ShopRelicsWanted.Count == 0) return null;
        if (c.Characters.Count != c.PlayerCount || c.ShopRelicsWanted.Count > 30) return null;
        var rules = c.Rules;
        int perChest = c.PlayerCount + (rules.ChestAwardShuffles ? 1 : 0);
        int draws = c.ChestRelicsWanted.Count == 0 ? 0
            : (c.ExtraChestPicks + c.ChestRelicsWanted.Max(w => w.Act) - 1) * perChest + c.PlayerCount;
        if (draws > 31) return null;

        var tables = new List<int>();
        int TableFor(int before)
        {
            if (before < 24) return -1;
            if (!tables.Contains(before)) tables.Add(before);
            return tables.IndexOf(before);
        }
        var data = new List<int>();
        bool pandora = RunModifiers.RemovesPandorasBox(c.Modifiers);
        var deques = RunGenerator.SharedDeques(rules, c.Characters, c.Unlocks, c.PlayerUnlocks);
        foreach (var want in c.ChestRelicsWanted)
        {
            if (ChestRelics.Find(rules, want.Relic) is not { } relic || !deques.TryGetValue(relic.Rarity, out var deque)) return null;
            int from = deque.Relics.ToList().FindIndex(r => r.Slug == want.Relic);
            if (from < 0) return null;
            int late = c.ChestRelicsWanted.Where(w => w.Act == want.Act).Max(w => w.Tolerance);
            // Relics that leave the deque without being picked can sit ahead of this one.
            if (pandora && deque.Relics.Any(r => r.Name == "PandorasBox")) late++;
            if (want.Act >= 3) late += deque.Relics.Count(r => ChestRelics.DroppedAtAct3Chest.Contains(r.Name));
            data.AddRange([(c.ExtraChestPicks + want.Act - 1) * perChest,
                relic.Rarity == "Common" ? 0 : relic.Rarity == "Uncommon" ? 1 : 2,
                deque.Relics.Count, from, late, TableFor(deque.DrawsBefore), deque.DrawsBefore]);
        }
        int shops = 0;
        if (c.ShopRelicsWanted.Count > 0)
        {
            var shopDeques = RunGenerator.ShopDeques(rules, c.Characters, c.Unlocks, c.PlayerUnlocks);
            for (int w = 0; w < c.ShopRelicsWanted.Count; w++)
            for (int slot = 0; slot < shopDeques.Length; slot++)
            {
                var want = c.ShopRelicsWanted[w];
                if (want.Slot >= 0 && want.Slot != slot || shopDeques[slot] is not { } deque) continue;
                int from = deque.Relics.ToList().FindIndex(r => string.Equals(r.Slug, want.Relic, StringComparison.OrdinalIgnoreCase));
                int position = deque.Relics.Count - 1 - want.Visit;
                if (from < 0 || position < 0) continue;
                data.AddRange([w, deque.Relics.Count, from, position, TableFor(deque.DrawsBefore), deque.DrawsBefore]);
                shops++;
            }
        }
        return new QuickStage(engine, data.ToArray(), tables.SelectMany(GpuRandom.JumpTable).ToArray())
        {
            Kind = QuickKind.Relics,
            SettlesRun = c.Ancients.Count == 0 && c.Bosses.Count == 0 && c.Events.Count == 0,
            Params = new QuickParams
            {
                UpFrontHash = GameHash.Deterministic(GameHash.SnakeCase("UpFront")),
                TreasureHash = GameHash.Deterministic(GameHash.SnakeCase("TreasureRoomRelics")),
                OneDrawShuffle = rules.OneDrawShuffle ? 1 : 0, PlayerCount = c.PlayerCount, TreasureDraws = draws,
                ChestCount = c.ChestRelicsWanted.Count, ShopCount = shops, ShopAllMask = (1 << c.ShopRelicsWanted.Count) - 1,
            },
        };
    }

    private static QuickStage? Specialized(GpuEngine engine, SearchCriteria c)
    {
        if (c.Specialized.Count == 0 || c.Characters.Count != c.PlayerCount || c.SpecializedPriorDraws() != 60) return null;
        int slot = c.Specialized[0].Slot;
        if (slot < 0) { if (c.PlayerCount > 1) return null; slot = 0; }
        var pool = SpecializedPayload.Pool(c.Rules, c.Characters[slot], c.UnlocksFor(slot), c.IsMultiplayer);
        int at = Array.FindIndex(pool, card => card.TypeName == c.Specialized[0].Card);
        if (at < 0) return null;
        ulong low = ((ulong)at << 32) / (ulong)pool.Length, high = (((ulong)at + 1) << 32) / (ulong)pool.Length;
        return new QuickStage(engine, GpuRandom.RoughTable(DraftJump.Table, 0), [])
        {
            Kind = QuickKind.Specialized,
            Params = new QuickParams { RewardsHash = GameHash.Deterministic("rewards"), Slot = slot,
                RoughLow = unchecked((uint)low - GpuRandom.RoughError - 2), RoughWidth = (uint)(high - low) + GpuRandom.RoughError + 4 },
        };
    }

    private static QuickStage? Draft(GpuEngine engine, SearchCriteria c, GpuStartingStage? starting)
    {
        if (starting is null || c.StartingCards.Count == 0 || c.StartingCardMatch != CardMatchMode.All) return null;
        int slot = c.StartingCards[0].Slot;
        if (c.StartingCards.Any(w => w.Modifier != RunModifier.Draft || w.Slot != slot)) return null;
        if (slot < 0) { if (c.PlayerCount > 1) return null; slot = 0; }
        var wants = c.StartingCards.GroupBy(w => w.Card).Select(g => (Card: g.Key, Count: g.Max(w => w.Count))).ToArray();
        int wanted = wants.Sum(w => w.Count);
        if (wanted > 10 || starting.DraftGroups(slot) is not { } groups) return null;
        int bit = 0;
        var bits = new Dictionary<int, int>();
        foreach (var (card, count) in wants)
        {
            int id = starting.TypeIdOf(card), mask = 0;
            if (id < 0) return null;
            for (int i = 0; i < count; i++) mask |= 1 << bit++;
            bits[id] = mask;
        }
        float rare = c.Ascension >= 7 ? 0.0149f : 0.03f, uncommon = rare + 0.37f;
        return new QuickStage(engine, groups.SelectMany(g => g).Select(id => bits.GetValueOrDefault(id)).ToArray(), [])
        {
            Kind = QuickKind.Draft,
            Params = new QuickParams
            {
                RewardsHash = GameHash.Deterministic("rewards"), Slot = slot, Wanted = wanted,
                Copies = wants.Any(w => w.Count > 1) ? 1 : 0,
                Prior = RunModifiers.PriorRewardDraws(RunModifier.Draft, c.Modifiers)!.Value,
                Rares = groups[0].Length, Uncommons = groups[1].Length, Commons = groups[2].Length,
                RareOdds = rare, UncommonOdds = uncommon,
                RareScaled = (uint)(rare * 4294967296.0), UncommonScaled = (uint)(uncommon * 4294967296.0),
            },
        };
    }
}
