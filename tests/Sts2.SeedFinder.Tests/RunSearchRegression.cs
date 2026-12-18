using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Web;

internal static class RunSearchRegression
{
    public static void Run()
    {
        void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS " + message); }
        var basis = new SearchCriteria { Context = new NeowContext { Rules=Branch.Rules,PlayerCount = 1 }, Characters = [Character.Ironclad] };
        var json = SearchHistory.CreateJsonOptions();
        for (ulong index = 0; index < 80; index++)
        {
            ulong seed = SeedCodec.RunSeedFromIndex(index * 7919);
            var first = CardRewardGenerator.FirstFight(Branch.Rules, seed, 0, Character.Ironclad, isMultiplayer: false);
            var card = first.Cards.First(c => c.Rarity == CardRarity.Common || c.Rarity == CardRarity.Uncommon);
            var c = basis with { RunItems = [new("card", card.Slug, 0)] };
            SeedSearcher.Validate(c);
            var witness = RunSearch.Find(seed, c) ?? throw new Exception("First normal reward not found");
            // Usually the first fight itself, but a seed whose only neutral Neow pick moves the
            // reward stream has to find the card later, possibly in another act.
            var acts = RunGenerator.SelectActs(Branch.Rules, seed, c.Unlocks, false);
            int currentAct = 0;
            var previous = ActMap.Generate(Branch.Rules, seed, 0, acts[0], false, 0, false).StartingMapPoint;
            foreach (var step in witness.Route)
            {
                if (step.Act != currentAct + 1)
                {
                    if (previous.PointType != MapPointType.Boss || step.Act != currentAct + 2) throw new Exception("Route changes act without its boss");
                    currentAct++;
                    previous = ActMap.Generate(Branch.Rules, seed, currentAct, acts[currentAct], false, 0, false).StartingMapPoint;
                    if (step.Row == 0) continue;
                }
                previous = previous.Children.Single(p => p.Coord.Row == step.Row && p.Coord.Col + 1 == step.Column);
                if (previous.PointType == MapPointType.Unknown) throw new Exception("Unmodelled unknown on witness route");
            }
            if (witness.Matches.Single().Item != card.Slug) throw new Exception("Wrong matched item");
            var roundTrip = JsonSerializer.Deserialize<SearchCriteria>(JsonSerializer.Serialize(c,json),json)!;
            if (RunSearch.Find(seed, roundTrip) is null) throw new Exception("JSON round trip lost match");
        }
        Check(true, "80 first-combat matches, graph-edge witnesses and saved criteria round trips");

        int conflicts = 0;
        for (ulong index = 0; index < 100 && conflicts < 12; index++)
        {
            ulong seed = SeedCodec.RunSeedFromIndex(index);
            var o = NeowGenerator.PredictAllOffers(seed, basis.Context)[0];
            var onlyNeow = new[] { o.Curse, o.Positive1, o.Positive2 }.Where(r =>
                RunSearch.RelicCatalog(Branch.Rules).Single(e => e.Item == r.Slug).Sources.SequenceEqual(new[] { "Neow" })).ToArray();
            if (onlyNeow.Length < 2) continue;
            var c = basis with { RunItems = onlyNeow.Take(2).Select(r => new RunItemCriterion("relic", r.Slug, 0)).ToArray() };
            if (RunSearch.Find(seed, c) is not null) throw new Exception("Mutually exclusive Neow options accepted");
            conflicts++;
        }
        Check(conflicts == 12, "12 seeds reject two mutually exclusive Neow selections for one player");
        var heftySeed=Enumerable.Range(0,100).Select(i=>SeedCodec.RunSeedFromIndex((ulong)i))
            .First(s=>NeowGenerator.PredictAllOffers(s,basis.Context)[0].Curse.Slug=="hefty_tablet");
        var hefty=NeowRunPayload.Generate(Branch.Rules, heftySeed,0,Character.Ironclad,"hefty_tablet",basis.Unlocks,false,0);
        var heftyQuery=basis with{RunSearchThroughAct=1,RunItems=hefty.Cards.Take(2).Select(x=>new RunItemCriterion("card",x.Slug,0)).ToArray(),NeowPicks=[new(0,"hefty_tablet")]};
        // At Neow only, Resolve must never count two cards from the one-pick offer.
        var direct=RunSearch.Find(heftySeed,heftyQuery);
        Check(direct is null || direct.Matches.Any(x=>x.Row>0),"Hefty Tablet cannot grant two mutually exclusive cards at Neow");

        // The first seed whose Ancient route goes through a New Leaf pick at Neow.
        ulong ancientSeed = 0; int act = 0; SearchCriteria ancientQuery = basis; RunSearchWitness? ancientWitness = null;
        for (ulong index = 0; index < 400 && ancientWitness is null; index++)
        {
            ancientSeed = SeedCodec.RunSeedFromIndex(index);
            var run = RunGenerator.GenerateRun(Branch.Rules, ancientSeed, basis.Unlocks, false, basis.Characters);
            act = Enumerable.Range(1,2).First(i => AncientOffers.TryParse(run.Acts[i].Ancient, out _));
            AncientOffers.TryParse(run.Acts[act].Ancient, out var ancient);
            var relic = AncientOffers.Predict(ancient, ancientSeed, 0, new AncientContext { Rules=Branch.Rules,ActIndex = act }).Options[0];
            ancientQuery = basis with { RunItems = [new("relic", AncientOffers.Slug(relic),0)], RunSearchMaxStates = 1000000 };
            if (RunSearch.Find(ancientSeed, ancientQuery) is { } hit && hit.Instructions.Any(i=>i.Contains("take New Leaf from Neow"))) ancientWitness = hit;
        }
        Check(ancientWitness is not null && ancientWitness.Matches[0].Act == act+1
            && ancientWitness.Route.Any(s=>s.Act==act+1 && s.Row==0 && s.Room=="Ancient")
            && ancientWitness.Route.Any(s=>s.Act==act && s.Room=="Boss"),
            "Ancient acquisition requires reaching its room through the preceding boss");
        Check(ancientWitness!.Instructions.Any(i=>i.Contains("take New Leaf from Neow"))
            && ancientWitness.PriorDraws.SequenceEqual(new[]{0}),
            "Ancient-only route retains its actual Neow scenario and reward offset");
        Check(RunSearch.Find(ancientSeed,ancientQuery with{RunSearchThroughAct=1}) is null,
            "Future Ancient offer cannot satisfy an acquisition in an earlier act");

        var query = Query.BuildCriteria(new QueryCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["players"]="1", ["characters"]="ironclad", ["unlocks"]="all",
            ["runItem"]="card:1:anger"
        })).Item1;
        Check(query.RunItems.Single() == new RunItemCriterion("card","anger",0), "API parses canonical run-source requirements");
        var unknownQuery=Query.BuildCriteria(new QueryCollection(new Dictionary<string,Microsoft.Extensions.Primitives.StringValues>
        { ["players"]="1",["characters"]="ironclad",["unlocks"]="all",["runItem"]="card:1:feed",["runUnknownRooms"]="1",["runFirstRun"]="1" })).Item1;
        var restoredUnknown=JsonSerializer.Deserialize<SearchCriteria>(JsonSerializer.Serialize(unknownQuery,json),json)!;
        Check(restoredUnknown.RunSearchUnknownRooms && restoredUnknown.RunSearchFirstRun,
            "Unknown-room scope and tutorial assumption survive API parsing and saved criteria");
        Check(JsonSerializer.Deserialize<SearchCriteria>(JsonSerializer.Serialize(basis,json),json)!.RunItems.Count == 0,
            "Legacy criteria default to no run-source filter");
        bool rejected = false;
        try { SeedSearcher.Validate(basis with { RunItems = [new("relic","unimplemented_event_relic",0)] }); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "Unsupported item fails visibly instead of returning an exhaustive-looking miss");
        var candidate = CardRewardGenerator.FirstFight(Branch.Rules, SeedCodec.RunSeedFromIndex(123),0,Character.Ironclad,isMultiplayer:false).Cards[0].Slug;
        // Exercise engine/filter parity over the complete range with a bounded Act 1
        // query. The separate route suite covers all-act traversal and exhaustion;
        // chest-owner combinations can legitimately exceed a three-act default cap.
        var filter = basis with { RunItems = [new("card",candidate,0)],RunSearchThroughAct=1 };
        var expected = Enumerable.Range(0,128).Where(i => RunSearch.Find(SeedCodec.RunSeedFromIndex((ulong)i),filter) is not null)
            .Select(i => SeedCodec.FromIndex((ulong)i)).ToHashSet();
        var actual = SeedSearcher.Search(filter,0,128,int.MaxValue).Select(h=>h.Seed).ToHashSet();
        Check(actual.SetEquals(expected), "Main CPU search applies the run-source filter across the complete range");
        var description = Predictions.Describe(Branch.Rules, SeedCodec.FromIndex(123),1,basis.Characters,runCriteria:filter);
        Check(description.RunSearch is not null && description.RunSearchStatus is not null, "Result API includes reproduction witness");
        var supported=new Sts2.SeedFinder.Core.Install.VerifiedBuild("v0.111.0",123,"test");
        bool wrongBuild=false;
        try {RunSearchBuildGuard.Validate(filter,new("v0.107.1",456,false),supported);}
        catch(ArgumentException ex){wrongBuild=ex.Message.Contains("v0.111.0") && ex.Message.Contains("v0.107.1");}
        Check(wrongBuild,"Run-source requests reject a demonstrated game-logic mismatch with both versions named");
        RunSearchBuildGuard.Validate(filter,new("v0.111.0",123,false),supported);
        RunSearchBuildGuard.Validate(filter,new("asset-only-version",123,false),supported);
        RunSearchBuildGuard.Validate(basis,new("v0.107.1",456,false),supported);
        Check(true,"Matching logic and legacy filters retain their established behavior");
    }
}
