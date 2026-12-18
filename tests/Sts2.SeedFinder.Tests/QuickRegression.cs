using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;

/// <summary>The GPU's integer draws and first passes, held to the original arithmetic and the CPU search.</summary>
static class QuickRegression
{
    public static void Run()
    {
        Arithmetic();
        using var planner = GpuSearchPlanner.Create();
        if (!planner.Available) throw new Exception(planner.Status.Detail);
        const ulong start = 1329023578038374493;
        void Same(SearchCriteria c, ulong seeds, string name)
        {
            SeedSearcher.Validate(c);
            var check = GpuVerifyPlanner.Run(planner, c, start, seeds, name);
            if (!check.Passed) throw new Exception(name + ": " + check.Detail);
            Console.WriteLine("PASS " + check);
        }
        SearchCriteria Party(params Character[] who) => new()
        {
            Context = new NeowContext { Rules = Branch.Rules, PlayerCount = who.Length }, Characters = who,
        };
        var solo = Party(Character.Ironclad);
        var pair = Party(Character.Silent, Character.Defect);
        var chest = ChestRelics.All(Branch.Rules).Where(r => !ChestRelics.DroppedAtAct3Chest.Contains(r.Name)).ToArray();
        string Of(string rarity, int n) => chest.Where(r => r.Rarity == rarity).ElementAt(n).Slug;

        foreach (var party in new[] { solo, pair })
        foreach (int act in new[] { 1, 2, 3 })
        foreach (string rarity in new[] { "Common", "Uncommon", "Rare" })
            Same(party with { ChestRelicsWanted = [new(act, Of(rarity, act + 2))] }, 60_000, $"chest act {act} {rarity} x{party.PlayerCount}");
        foreach (int act in new[] { 1, 2, 3 })
            Same(solo with { ChestRelicsWanted = [new(act, Of("Common", 1), 2)] }, 60_000, $"chest act {act} tolerance 2");
        Same(solo with { ExtraChestPicks = 1, ChestRelicsWanted = [new(2, Of("Uncommon", 1))] }, 60_000, "chest after an extra pick");
        Same(solo with { Modifiers = [RunModifier.Draft], ChestRelicsWanted = [new(1, Of("Rare", 1))] }, 60_000, "chest with Pandora's Box removed");
        Same(solo with { ChestRelicsWanted = [new(1, Of("Common", 2)), new(2, Of("Common", 5))] }, 1_000_000, "two chests, one deque");
        Same(pair with { ChestRelicsWanted = [new(1, Of("Common", 2)), new(1, Of("Uncommon", 5))] }, 600_000, "two relics in one chest");

        var shop = ShopRelics.For(Branch.Rules, [Character.Silent]).ToArray();
        foreach (int visit in new[] { 0, 1, 2, 4 })
        {
            Same(Party(Character.Silent) with { ShopRelicsWanted = [new(0, shop[3].Slug, visit)] }, 60_000, $"shop visit {visit}");
            Same(pair with { ShopRelicsWanted = [new(-1, shop[^2].Slug, visit)] }, 60_000, $"shop visit {visit}, any player");
        }
        Same(Party(Character.Silent) with { ShopRelicsWanted = [new(0, shop[3].Slug, 1)], ChestRelicsWanted = [new(1, Of("Common", 2))],
            Bosses = [new(3, "QueenBoss", true)] }, 600_000, "shop, chest and boss");

        var pool = CardCatalog.Offerable(Branch.Rules, Character.Ironclad, null, false).ToArray();
        string Card(CardRarity rarity, int n) => pool.Where(c => c.Rarity == rarity).ElementAt(n).TypeName;
        StartingCardCriterion Want(string card, int count = 1) => new(0, RunModifier.Draft, card, count);
        foreach (int ascension in new[] { 0, 7 })
        {
            var draft = solo with { Modifiers = [RunModifier.Draft], Ascension = ascension };
            Same(draft with { StartingCards = [Want(Card(CardRarity.Common, 2), 4)] }, 400_000, $"Draft four copies A{ascension}");
            Same(draft with { StartingCards = [Want(Card(CardRarity.Common, 2)), Want(Card(CardRarity.Uncommon, 4)), Want(Card(CardRarity.Rare, 1))] },
                400_000, $"Draft one of each rarity A{ascension}");
            Same(draft with { StartingCards = [Want(Card(CardRarity.Common, 1), 2), Want(Card(CardRarity.Common, 3), 2), Want(Card(CardRarity.Common, 5))] },
                600_000, $"Draft mixed copies A{ascension}");
            Same(draft with { StartingCards = Enumerable.Range(0, 7).Select(i => Want(Card(CardRarity.Common, i))).ToArray() },
                1_500_000, $"Draft seven commons A{ascension}");
            Same(draft with { StartingCards = [Want(Card(CardRarity.Common, 2), 2)], ChestRelicsWanted = [new(1, Of("Common", 2))] },
                600_000, $"Draft and chest A{ascension}");
        }
        foreach (int length in new[] { 4, 5, 6 })
            // Bracelet streaks are compared in --chest-streak: some of their routes pass the CPU's state limit.
            Same(solo with { ChestStreak = length }, length == 6 ? 12_000_000ul : 1_000_000ul, $"chest streak {length}");
        // Long streaks are too rare for finished matches to prove much, so compare what the filter keeps
        // with the CPU's own streak rule, seed by seed.
        foreach (int length in new[] { 5, 6, 7, 8 })
        foreach (bool bracelet in new[] { false, true })
        {
            ulong seeds = length < 7 ? 20_000_000ul : 300_000_000ul;
            planner.TryPlan(solo with { ChestStreak = length, ChestStreakJuzu = bracelet }, start, seeds, default, out var kept);
            var gpu = kept!.ToArray();
            var cpu = new System.Collections.Concurrent.ConcurrentBag<ulong>();
            int rolls = ChestStreak.RollsNeeded(length);
            Parallel.For(0L, (long)seeds, i =>
            {
                if (ChestStreak.CouldMatch(SeedCodec.RunSeedFromIndex(start + (ulong)i), rolls, bracelet)) cpu.Add(start + (ulong)i);
            });
            if (!gpu.SequenceEqual(cpu.Order())) throw new Exception($"streak {length} {bracelet}: GPU {gpu.Length}, CPU {cpu.Count}");
            Console.WriteLine($"PASS streak {length} bracelet {bracelet}: GPU and CPU keep the same {gpu.Length:N0} of {seeds:N0} seeds");
        }
        foreach (int ascension in new[] { 0, 7 })
        foreach (string special in new[] { pool[0].TypeName, pool[^1].TypeName, Card(CardRarity.Uncommon, 3) })
            Same(solo with { Modifiers = [RunModifier.Draft, RunModifier.Specialized], Ascension = ascension, Specialized = [new(0, special)],
                StartingCards = [Want(Card(CardRarity.Common, 2), 2)] }, 400_000, $"Specialized {special} and Draft A{ascension}");
        Console.WriteLine("ALL FIRST-PASS CHECKS PASSED");
    }

    private static void Arithmetic()
    {
        var random = new Random(20261217);
        static int Plain(ulong x, int max) => (int)((x >> 11) * 1.1102230246251565E-16 * max);
        long near = 0;
        for (int i = 0; i < 20_000_000; i++)
        {
            var g = new GpuRandom((ulong)random.NextInt64());
            if (unchecked(g.PeekHigh() - g.RoughHigh()) > GpuRandom.RoughError) throw new Exception("RoughHigh error bound");
            near++;
        }
        void Both(ulong x, int max)
        {
            if (GpuRandom.Bounded(x, max) != Plain(x, max)) throw new Exception($"Bounded({x},{max})");
            near++;
        }
        for (int max = 1; max <= 600; max++)
        for (int k = 0; k <= max; k++)
        {
            // Both sides of every point where the answer changes, where rounding could matter.
            ulong edge = (ulong)((UInt128)k * ((UInt128)1 << 64) / (UInt128)max - (UInt128)(k == max ? 1 : 0));
            for (int d = -40; d <= 40; d++)
            {
                Both(unchecked(edge + (ulong)(long)d), max);
                Both(unchecked(edge + (ulong)((long)d << 11)), max);
                Both(unchecked(edge + (ulong)((long)d << 32)), max);
            }
        }
        for (int i = 0; i < 20_000_000; i++) Both((ulong)random.NextInt64() << 1 ^ (ulong)random.NextInt64(), random.Next(1, 600));
        foreach (float t in new[] { 0.0149f, 0.03f, 0.0149f + 0.37f, 0.03f + 0.37f, 0.5f, 0.83f })
        {
            uint scaled = t == 0.5f ? 0x80000000u : (uint)(t * 4294967296.0);
            if (t == 0.83f) scaled = 3564822855u;
            void Less(ulong x)
            {
                if (GpuRandom.Below(x, t, scaled) != (float)((x >> 11) * 1.1102230246251565E-16) < t) throw new Exception($"Below({x},{t})");
                near++;
            }
            for (long d = -2_000_000; d <= 2_000_000; d++) Less(unchecked(((ulong)scaled << 32) + (ulong)(d << 21)));
            for (int i = 0; i < 5_000_000; i++) Less((ulong)random.NextInt64() << 1);
        }
        Console.WriteLine($"PASS integer draws equal the original double arithmetic on {near:N0} inputs, edges included");
    }
}
