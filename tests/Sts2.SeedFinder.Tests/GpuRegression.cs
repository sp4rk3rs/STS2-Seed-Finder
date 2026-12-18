using ILGPU;
using ILGPU.Runtime;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;

static class GpuRegression
{
    public static void Run()
    {
        using var engine = GpuEngine.TryCreate(out var status) ?? throw new Exception(status.Detail);
        var primitive = GpuVerify.OnDevice(engine);
        if (!primitive.Passed) throw new Exception(primitive.Detail);
        Console.WriteLine("PASS " + primitive);
        VerifyDraftJump(engine);
        using var planner = GpuSearchPlanner.Create();
        if (!planner.Available) throw new Exception(planner.Status.Detail);
        var characters = new[] { Character.Ironclad, Character.Silent };
        var selected = characters.SelectMany((ch,slot) => CardCatalog.Offerable(Branch.Rules, ch).Where(c=>c.Rarity==CardRarity.Common)
            .Take(5).Select(c=>new CardCriterion(slot,c.TypeName))).ToArray();
        foreach (var order in new[] { CardOrder.Exact, CardOrder.Unordered })
        foreach (var match in new[] { CardMatchMode.All, CardMatchMode.Any })
        {
            var criteria = new SearchCriteria { Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2}, Characters=characters,
                Cards=match==CardMatchMode.All ? (order==CardOrder.Exact ? selected.Where((c,i)=>i%5<2).ToArray() : selected.Take(5).ToArray()) : selected,
                CardOrder=order, CardMatch=match };
            var check=GpuVerifyPlanner.Run(planner,criteria,1329023578038374493,100_000,$"{order}/{match}");
            if(!check.Passed) throw new Exception(check.Detail);
            Console.WriteLine("PASS " + check);
        }
        // Custom modifiers consume draws before fight 1. Both starting modes must remain safe
        // when the GPU filters rewards and the CPU checks the starting cards.
        foreach (var modifier in new[]{RunModifier.Draft,RunModifier.Insanity}) {
            var c=new SearchCriteria { Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2}, Characters=characters,
                Modifiers=[modifier], Cards=[selected[0]], CardOrder=CardOrder.Unordered,
                StartingCards=[new StartingCardCriterion(0,modifier,selected[0].Card)] };
            var check=GpuVerifyPlanner.Run(planner,c,1329023578038374493,100_000,modifier.ToString());
            if(!check.Passed)throw new Exception(check.Detail);
            Console.WriteLine("PASS "+check);
        }

        foreach(var modifier in new[]{RunModifier.Draft,RunModifier.Insanity})
        foreach(var mode in new[]{CardMatchMode.All,CardMatchMode.Any}) {
            var c=new SearchCriteria { Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2}, Characters=characters,
                Modifiers=[modifier,RunModifier.Specialized], Ascension=7,
                Specialized=[new SpecializedCriterion(0,selected[0].Card)],
                StartingCards=[new StartingCardCriterion(0,modifier,selected[1].Card),new StartingCardCriterion(0,modifier,selected[2].Card)],
                StartingCardMatch=mode };
            var check=GpuVerifyPlanner.Run(planner,c,1329023578038374493,100_000,$"starting only {modifier}/{mode} + Specialized A7");
            if(!check.Passed)throw new Exception(check.Detail);
            Console.WriteLine("PASS "+check);
        }
        var alternatives=CardCatalog.Offerable(Branch.Rules, Character.Defect,null,false).Take(40).ToArray();
        var broad=new SearchCriteria { Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1}, Characters=[Character.Defect],
            Modifiers=[RunModifier.Insanity], StartingCardMatch=CardMatchMode.Any,
            StartingCards=alternatives.Select(x=>new StartingCardCriterion(0,RunModifier.Insanity,x.TypeName)).ToArray() };
        var broadCheck=GpuVerifyPlanner.Run(planner,broad,1329023578038374493,10_000,"40 starting-card ANY alternatives");
        if(!broadCheck.Passed)throw new Exception(broadCheck.Detail);
        Console.WriteLine("PASS "+broadCheck);
        foreach(var modifier in new[]{RunModifier.Draft,RunModifier.Insanity})
        foreach(var mode in new[]{CardMatchMode.All,CardMatchMode.Any})
        {
            var c=new SearchCriteria {Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Defect],
                Modifiers=[modifier],StartingCardMatch=mode,
                StartingCards=[new(0,modifier,"Storm",2),new(0,modifier,"Overclock",3)]};
            var check=GpuVerifyPlanner.Run(planner,c,0,100_000,$"copies {modifier}/{mode}");
            if(!check.Passed)throw new Exception(check.Detail);Console.WriteLine("PASS "+check);
        }
        foreach(var mode in new[]{CardMatchMode.All,CardMatchMode.Any})
        {
            var c=new SearchCriteria {Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=characters,
                CardOrder=CardOrder.Unordered,CardMatch=mode,Cards=[new(0,selected[0].Card,1,2),new(1,selected[5].Card,1,2)]};
            var check=GpuVerifyPlanner.Run(planner,c,0,100_000,"reward copies "+mode);
            if(!check.Passed)throw new Exception(check.Detail);Console.WriteLine("PASS "+check);
        }
        var broadCopies=broad with {StartingCards=alternatives.Select(x=>new StartingCardCriterion(0,RunModifier.Insanity,x.TypeName,2)).ToArray()};
        var broadCopyCheck=GpuVerifyPlanner.Run(planner,broadCopies,0,10000,"40 two-copy ANY alternatives");
        if(!broadCopyCheck.Passed)throw new Exception(broadCopyCheck.Detail);Console.WriteLine("PASS "+broadCopyCheck);
    }

    private static void VerifyDraftJump(GpuEngine engine)
    {
        const int count = 65_536;
        var values = new ulong[count];
        var random = new Random(20261008);
        var bytes = new byte[8];
        for (int i = 0; i < count; i++)
        {
            random.NextBytes(bytes);
            values[i] = BitConverter.ToUInt64(bytes);
        }
        values[0] = 0;
        values[1] = ulong.MaxValue;
        for (int bit = 0; bit < 64; bit++) values[bit + 2] = 1UL << bit;

        var accelerator = engine.Accelerator;
        using var inputs = accelerator.Allocate1D<ulong>(count);
        using var output = accelerator.Allocate1D<ulong>(count);
        using var table = accelerator.Allocate1D<ulong>(DraftJump.Table.Length);
        inputs.CopyFromCPU(values);
        table.CopyFromCPU(DraftJump.Table);
        var kernel = accelerator.LoadAutoGroupedStreamKernel<Index1D, ArrayView<ulong>, ArrayView<ulong>, ArrayView<ulong>>(
            static (i, seeds, jump, result) => result[i] = DraftJump.Next(seeds[i], jump));
        kernel(count, inputs.View, table.View, output.View);
        accelerator.Synchronize();
        var actual = output.GetAsArray1D();
        for (int i = 0; i < count; i++)
        {
            var reference = new MegaRandom(values[i]);
            for (int draw = 0; draw < 60; draw++) reference.NextULong();
            ulong expected = reference.NextULong();
            if (actual[i] != expected)
                throw new Exception($"Draft jump seed {values[i]:X16}: {actual[i]:X16} != {expected:X16}");
        }
        Console.WriteLine($"PASS Draft jump: {count:N0} raw 64-bit outputs equal 60 sequential RNG advances");
    }
}
