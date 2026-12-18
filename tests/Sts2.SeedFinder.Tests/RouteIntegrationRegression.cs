using System.Diagnostics;
using System.Text.Json;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;
using Sts2.SeedFinder.Web;

internal static class RouteIntegrationRegression
{
    public static void Run()
    {
        void Check(bool ok,string text) { if(!ok) throw new Exception(text); Console.WriteLine("PASS "+text); }
        var basis=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Ironclad]};
        // Preserve the withdrawn fixture as a negative: its exact no-pet Pael
        // offer has no supported neutral pick. A grouped deck-state label once
        // admitted a different offer and made this route appear feasible.
        bool main=Branch.Rules.Branch==GameBranch.Main;
        ulong withdrawn=SeedCodec.RunSeedFromIndex(6);
        if(main)
        {
        var pael=AncientOffers.Predict(Ancient.Pael,withdrawn,0,new AncientContext{Rules=Branch.Rules,ActIndex=1});
        Check(pael.Options.SequenceEqual(new[]{"PaelsHorn","PaelsTooth","PaelsLegion"})
            && pael.Options.All(r=>RunRelicMetadata.Find(Branch.Rules, AncientOffers.Slug(r))!.ChangesBaseRewards),
            "Withdrawn seed 6 has no supported neutral Pael choice in the exact baseline context");
        Check(RunSearch.Find(withdrawn,basis with{RunItems=[new("relic","bellows",0)],RunSearchMaxStates=250000}) is null,
            "Withdrawn Bellows route remains rejected");
        }

        // Do not assume an arbitrary midpoint in the Rare deque is reachable.
        // Fixed positive with both Ancient offers pinned below, legal-edge replay,
        // room-by-room state replay, and an Act-1-only negative.
        {
            var fixture=main ? (Index:0ul,Item:"festive_popper",Row:11,Column:3,Act2:Ancient.Pael,Pick2:"PaelsTears",Act3:Ancient.Vakuu,Pick3:"MusicBox")
                : (Index:9ul,Item:"kunai",Row:12,Column:7,Act2:Ancient.Orobas,Pick2:"RadiantPearl",Act3:Ancient.Vakuu,Pick3:"ChoicesParadox");
            ulong seed=SeedCodec.RunSeedFromIndex(fixture.Index);
            var c=basis with{RunItems=[new("relic",fixture.Item,0)],RunSearchMaxStates=250000};
            Check(RunSearch.Find(seed,c with{RunSearchThroughAct=1}) is null,"Cross-act fixture is absent in Act 1");
            var full=RunSearch.Find(seed,c) ?? throw new Exception("Missing cross-act fixture");
            Check(full.Matches.Single() is {Act:3,Source:"Elite combat"} found && found.Row==fixture.Row && found.Column==fixture.Column,"Fixed Act 3 acquisition coordinates");
            Check(AncientOffers.Predict(fixture.Act2,seed,0,new AncientContext{Rules=Branch.Rules,ActIndex=1}).Options.Contains(fixture.Pick2)
                && AncientOffers.Predict(fixture.Act3,seed,0,new AncientContext{Rules=Branch.Rules,ActIndex=2}).Options.Contains(fixture.Pick3)
                && full.Instructions.Any(i=>i.Contains(ShopRelics.TitleCase(AncientOffers.Slug(fixture.Pick2))) && i.Contains("Required deck condition"))
                && full.Instructions.Any(i=>i.Contains(ShopRelics.TitleCase(AncientOffers.Slug(fixture.Pick3)))),"Both required Ancient picks are actually offered with exact conditions");
            var run=RunGenerator.GenerateRun(Branch.Rules, seed,c.Unlocks,false,c.Characters);
            int currentAct=0;
            var map=ActMap.Generate(Branch.Rules, seed,0,run.Acts[0].Act,false,0,false);
            var previous=map.StartingMapPoint;
            var replay=new RouteRewardState(seed,c,full.PriorDraws);
            foreach(var step in full.Route)
            {
                if(step.Act!=currentAct+1)
                {
                    Check(previous.PointType==MapPointType.Boss,"Cross-act route transitions from a boss");
                    currentAct=step.Act-1;map=ActMap.Generate(Branch.Rules, seed,currentAct,run.Acts[currentAct].Act,false,0,false);
                    previous=map.StartingMapPoint;
                    if(step.Row==0){replay.Visit(previous,currentAct);continue;}
                }
                previous=previous.Children.Single(p=>p.Coord.Row==step.Row && p.Coord.Col+1==step.Column);
                Check(previous.PointType!=MapPointType.Unknown,"Replay excludes unsupported unknown rooms");
                replay.Visit(previous,currentAct);
                if(previous.PointType==MapPointType.Treasure)replay=ChestOwnershipRegression.FollowWitness(replay,full,step.Act,step.Row,step.Column);
            }
            Check(replay.Occurrences.Any(o=>o.Item==fixture.Item && o.Act==3 && o.Row==fixture.Row),
                "Room-by-room reward and bag replay reproduces the cross-act acquisition");
        }

        var difficult=basis with{RunItems=CardCatalog.Offerable(Branch.Rules, Character.Ironclad).Where(c=>c.Rarity==CardRarity.Rare)
            .Take(12).Select(c=>new RunItemCriterion("card",CardCatalog.Slug(c.TypeName),0)).ToArray(),RunSearchMaxStates=1000000};
        // Cancelled before the call rather than by a timer during it. This fixture used to take
        // about 300 ms, so a 10 ms timer landed inside the walk; it now takes about 4 ms, and the
        // timer version asserted nothing but that the machine was slow. Cancellation ARRIVING
        // mid-walk is covered by PauseRegression, which pauses real searches thousands of seeds in.
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();
            bool stopped=false;
            try { RunSearch.Find(SeedCodec.RunSeedFromIndex(31),difficult,cancellationToken:cancel.Token); }
            catch(OperationCanceledException){stopped=true;}
            Check(stopped,"Cancellation stops a route search instead of being ignored");
        }
        bool limited=false;
        try {RunSearch.Find(SeedCodec.RunSeedFromIndex(31),difficult with{RunSearchMaxStates=1});}
        catch(ArgumentException ex){limited=ex.Message.Contains("unchecked routes");}
        Check(limited,"Complexity exhaustion reports an incomplete search instead of a false negative");

        string? oldGpu=Environment.GetEnvironmentVariable("STS2_GPU");Environment.SetEnvironmentVariable("STS2_GPU","off");
        try
        {
            using var planner=GpuSearchPlanner.Create();
            string directory=Path.Combine(TestStorage.Root,"route-resume-"+Guid.NewGuid().ToString("N"));
            var c=basis with{RunItems=[new("relic","golden_pearl",0)]};
            using var ui=JsonDocument.Parse("{}");
            var store=new SearchHistory(directory,planner,"test");
            string id=store.Create(c,ui.RootElement,"route checkpoint",0,512,10000);
            store.Pause(id);
            var clock=Stopwatch.StartNew();
            while(store.Read(id).Status is "running" or "stopping" && clock.ElapsedMilliseconds<10000) Thread.Sleep(20);
            Check(store.Read(id).Status=="paused","Expensive-search pause becomes durable");
            var restored=new SearchHistory(directory,planner,"test");restored.Resume(id);
            clock.Restart();
            while(restored.Read(id).Status is "running" or "stopping" && clock.ElapsedMilliseconds<20000) Thread.Sleep(20);
            var data=restored.Read(id);
            var expected=SeedSearcher.Search(c,0,512,int.MaxValue).Select(h=>h.Seed).ToHashSet();
            Check(data.Next==512 && data.Seeds.ToHashSet().SetEquals(expected),"Cancelled-batch pause/reload/resume equals an uninterrupted range");
        }
        finally{Environment.SetEnvironmentVariable("STS2_GPU",oldGpu);}
    }
}
