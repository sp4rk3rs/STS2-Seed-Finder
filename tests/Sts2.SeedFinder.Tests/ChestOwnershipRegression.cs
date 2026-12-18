using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Neow;

internal static class ChestOwnershipRegression
{
    public static RouteRewardState FollowWitness(RouteRewardState state,RunSearchWitness witness,int act,int row,int column)
    {
        bool Here(RunRelicRule rule)=>rule.Act==act && rule.Row==row && rule.Column==column;
        var expected=(witness.RelicRules ?? []).Where(Here).ToArray();
        return state.AfterChestAwards().Single(v=>v.RelicRules.Where(Here).SequenceEqual(expected));
    }

    public static void Run()
    {
        void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
        bool checkedChest=false;
        for(ulong seed=0;seed<32 && !checkedChest;seed++)
        {
            var c=new SearchCriteria {Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=[Character.Ironclad,Character.Defect],
                RunItems=ChestRelics.All(Branch.Rules).Select(r=>new RunItemCriterion("relic",r.Slug)).ToArray()};
            var state=new RouteRewardState(seed,c,[0,0]);
            state.Visit(new MapPoint(3,9){PointType=MapPointType.Treasure},0);
            var target=state.Occurrences.FirstOrDefault(o=>RunRelicMetadata.Find(Branch.Rules, o.Item)?.ChangesBaseRewards==false);
            if(target is null || !state.PersonalBagContains(0,target.Item) || !state.PersonalBagContains(1,target.Item))continue;
            var variants=state.AfterChestAwards().ToArray();
            var skip=variants.Single(v=>v.Occurrences.Count==0);
            var claim=variants.Single(v=>v.Occurrences.Count==1 && v.Occurrences[0].Item==target.Item && v.Occurrences[0].Slot==0);
            // Two rarity rolls, then the unclaimed shuffle: n-1 draws on main, one whatever is left on beta.
            Check(skip.TreasureDraws==3 && claim.TreasureDraws==2+Branch.Rules.ShuffleDraws(1),
                "Co-op chest awards consume the branch's unclaimed-list shuffle");
            Check(!claim.PersonalBagContains(0,target.Item) && claim.PersonalBagContains(1,target.Item)
                && skip.PersonalBagContains(0,target.Item),"Chest ownership removes the relic from only its recipient's bag and keeps sibling branches independent");
            checkedChest=true;
        }
        Check(checkedChest,"Multiplayer chest ownership and skip policies exercised");
        bool checkedExtraChest=false;
        for(ulong seed=0;seed<128 && !checkedExtraChest;seed++)
        {
            var c=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=[Character.Ironclad,Character.Defect],
                RunItems=[new("card","anger",0)]};
            var state=new RouteRewardState(seed,c,[0,0]);
            state.Visit(new MapPoint(2,9){PointType=MapPointType.Treasure},0);
            int branches=0;
            var variants=state.AfterChestAwards(()=>branches++).ToArray();
            var claim=variants.FirstOrDefault(v=>v.RelicRules.Any(r=>r.Disposition=="Take"
                && state.PersonalBagContains(0,r.Item) && state.PersonalBagContains(1,r.Item)));
            if(claim is null)continue;
            var rule=claim.RelicRules.First(r=>r.Disposition=="Take");
            var skip=variants.Single(v=>v.RelicRules.All(r=>r.Disposition=="Skip"));
            Check(branches==variants.Length && variants.All(v=>v.RelicRules.Where(r=>r.Disposition=="Take")
                .GroupBy(r=>r.Slot).All(g=>g.Count()==1)),"Every extra chest ownership branch is counted and players cannot take two relics");
            Check(RouteRelicPolicy.CanClaimExtraChest(Branch.Rules, rule.Item) && rule.Act==1 && rule.Row==9 && rule.Column==3
                && claim.Occurrences.All(o=>o.Source!="Chest"),"Unrequested audited chest claim is concrete without becoming a requested match");
            Check(!claim.PersonalBagContains(rule.Slot,rule.Item) && skip.PersonalBagContains(rule.Slot,rule.Item)
                && (claim.TreasureDraws<skip.TreasureDraws)==(Branch.Rules.Branch==GameBranch.Main) && claim.Key!=skip.Key,
                "Extra chest claims remove the owner's bag entry and preserve distinct shuffle/skip continuations");
            checkedExtraChest=true;
        }
        Check(checkedExtraChest,"Audited non-target chest acquisition and ownership branches exercised");
        Console.WriteLine($"Embedded {Branch.Rules.Version} chest components; no installed-game comparison.");
    }
}
