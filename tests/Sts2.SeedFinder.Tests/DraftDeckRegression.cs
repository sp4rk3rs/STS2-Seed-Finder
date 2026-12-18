using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;

internal static class DraftDeckRegression
{
    public static void Run()
    {
        void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
        var basis=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Defect],Modifiers=[RunModifier.Draft]};
        foreach(ulong seed in new ulong[]{0,79})
        foreach(var mode in new[]{CardMatchMode.All,CardMatchMode.Any})
        {
            var rounds=StartingDeckGenerator.Generate(Branch.Rules, seed,0,Character.Defect,RunModifier.Draft,isMultiplayer:false);
            var a=rounds[0][0].TypeName;var b=rounds[1].First(x=>x.TypeName!=a).TypeName;
            var third=rounds.SelectMany(x=>x).First(x=>x.TypeName!=a && x.TypeName!=b).TypeName;
            var c=basis with{StartingCards=[new(0,RunModifier.Draft,a,2),new(0,RunModifier.Draft,b),
                new(-1,RunModifier.Draft,b,2),new(-1,RunModifier.Draft,third)],StartingCardMatch=mode};
            var forced=new Dictionary<string,string>{{"draft:0:2",CardCatalog.Slug(rounds[2][0].TypeName)}};
            string Signature(DeckCardFacts[] deck,bool any)=>
                RouteDeckState.Context(Branch.Rules, deck,1,true).ToString()+"/"+any;
            var expected=new HashSet<string>();var chosen=new DeckCardFacts[10];
            void Brute(int round)
            {
                if(round==10)
                {
                    bool first=chosen.Count(x=>x.Name==a)>=2,second=chosen.Count(x=>x.Name==b)>=1;
                    bool anyFirst=chosen.Count(x=>x.Name==b)>=2,anySecond=chosen.Any(x=>x.Name==third);
                    if(mode==CardMatchMode.All?first&&second:first||second)
                        expected.Add(Signature(chosen,mode==CardMatchMode.All?anyFirst&&anySecond:anyFirst||anySecond));
                    return;
                }
                foreach(var card in rounds[round])
                {
                    if(forced.TryGetValue($"draft:0:{round}",out var required)&&CardCatalog.Slug(card.TypeName)!=required)continue;
                    chosen[round]=RunDeckMetadata.Find(Branch.Rules, CardCatalog.Slug(card.TypeName));Brute(round+1);
                }
            }
            Brute(0);
            var plans=RouteDeckState.InitialPlans(seed,c,0,new Dictionary<int,string>(),forced).ToArray();
            var actual=plans.Select(plan=>Signature(plan.Cards,plan.DraftAnyMatched)).ToHashSet();
            Check(actual.SetEquals(expected),$"Draft state merging equals exhaustive legal pick sequences: {seed}/{mode}");
            Check(plans.All(p=>p.Cards.Length==10 && p.Cards[2].Name==rounds[2][0].TypeName),"Every representative retains ten actual picks and the forced round");
        }
        var claws=basis with{StartingCards=[new(0,RunModifier.Draft,"Claw",10)],RunItems=[new("card","claw",0)]};
        var witness=RunSearch.Find(SeedCodec.RunSeed("8DZE46GEQP7L"),claws);
        Check(witness is not null && witness.Instructions.Count(x=>x.Contains("choose Claw in Draft round"))==10,
            "Ten-copy Claw Draft produces all ten concrete compatible choices");
        var roundsClaw=StartingDeckGenerator.Generate(Branch.Rules, SeedCodec.RunSeed("8DZE46GEQP7L"),0,Character.Defect,RunModifier.Draft,isMultiplayer:false);
        int conflict=Array.FindIndex(roundsClaw,r=>r.Any(x=>x.TypeName!="Claw"));
        var forceOther=new Dictionary<string,string>{{"draft:0:"+conflict,CardCatalog.Slug(roundsClaw[conflict].First(x=>x.TypeName!="Claw").TypeName)}};
        Check(!RouteDeckState.InitialPlans(SeedCodec.RunSeed("8DZE46GEQP7L"),claws,0,new Dictionary<int,string>(),forceOther).Any(),
            "Conflicting Draft choice cannot satisfy a ten-copy requirement");
        var coop=basis with{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=[Character.Ironclad,Character.Defect],
            StartingCards=[new(-1,RunModifier.Draft,"Claw") ]};
        ulong multiSeed=Enumerable.Range(0,64).Select(i=>SeedCodec.RunSeedFromIndex((ulong)i)).First(seed=>
            StartingDeckGenerator.Generate(Branch.Rules, seed,1,Character.Defect,RunModifier.Draft,isMultiplayer:true).SelectMany(x=>x).Any(x=>x.TypeName=="Claw"));
        string p1Card=CardCatalog.Slug(StartingDeckGenerator.Generate(Branch.Rules, multiSeed,0,Character.Ironclad,RunModifier.Draft,isMultiplayer:true)[0][0].TypeName);
        var together=RunSearch.Find(multiSeed,coop with{RunItems=[new("card",p1Card,0)]});
        Check(together is not null && together.Instructions.Any(x=>x.Contains("P2: at Neow, choose Claw in Draft round"))
            && together.Instructions.Count(x=>x.Contains("in Draft round"))>=20,
            "Any-player legacy requirement is satisfied by an actual compatible player deck");
        using var cancel=new CancellationTokenSource();cancel.Cancel();bool stopped=false;
        try{RouteDeckState.InitialPlans(0,basis,0,new Dictionary<int,string>(),new Dictionary<string,string>(),cancel.Token).ToArray();}
        catch(OperationCanceledException){stopped=true;}
        Check(stopped,"Draft choice construction honors cancellation");
    }
}
