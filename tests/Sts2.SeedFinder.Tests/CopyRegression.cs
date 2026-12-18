using System.Text.Json;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;

static class CopyRegression
{
    public static void Run()
    {
        void Check(bool ok,string name) {if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
        void Near(double a,double b,string name)=>Check(Math.Abs(a/b-1)<1e-9,name);
        bool DraftOracle(int[] offers,int[] targets,int[] counts)
        {
            var states=new HashSet<int>{0};var strides=new int[counts.Length];int stride=1,goal=0;
            for(int i=0;i<counts.Length;i++){strides[i]=stride;goal+=counts[i]*stride;stride*=counts[i]+1;}
            for(int r=0;r<10;r++)
            {
                var next=new HashSet<int>(states);
                foreach(int state in states) foreach(int card in offers.Skip(r*3).Take(3))
                for(int i=0;i<targets.Length;i++) if(card==targets[i] && state/strides[i]%(counts[i]+1)<counts[i])
                    next.Add(state+strides[i]);
                states=next;
            }
            return states.Contains(goal);
        }
        var random=new Random(20261008);int[] wanted=[1,2,3],counts=[2,1,2],expanded=[1,1,2,3,3];
        for(int trial=0;trial<2000;trial++)
        {
            var offers=new int[30];
            for(int r=0;r<10;r++)
            {var roundPool=Enumerable.Range(0,12).OrderBy(_=>random.Next()).Take(3).ToArray();roundPool.CopyTo(offers,r*3);}
            if(StartingCardPlan.MatchesCards(offers,wanted,counts,expanded,true,CardMatchMode.All)!=DraftOracle(offers,wanted,counts))
                throw new Exception("Repeated Draft matching vs independent reachable-deck DP");
        }
        Check(true,"2,000 repeated Draft requirements vs reachable-deck oracle");
        var collision=Enumerable.Repeat(99,30).ToArray();collision[0]=1;collision[1]=2;collision[3]=1;
        Check(!StartingCardPlan.MatchesCards(collision,[1,2],[2,1],[1,1,2],true,CardMatchMode.All),"two copies cannot reuse a round needed by another card");
        collision[6]=2;
        Check(StartingCardPlan.MatchesCards(collision,[1,2],[2,1],[1,1,2],true,CardMatchMode.All),"repeated Draft copies can be picked in separate rounds");
        Check(!StartingCardPlan.MatchesCards([1,2,99],[1,2],[2,2],[1,1,2,2],false,CardMatchMode.Any),"ANY requires full count of an alternative");
        Check(StartingCardPlan.MatchesCards([1,1,99],[1,2],[2,2],[1,1,2,2],false,CardMatchMode.Any),"ANY accepts one fulfilled copy count");
        int success=0,total=0;
        for(int code=0;code<15625;code++)
        {
            int value=code,a=0,b=0;
            for(int draw=0;draw<6;draw++){int card=value%5;value/=5;if(card==0)a++;if(card==1)b++;}
            if(a>=3||b>=2)success++;total++;
        }
        Near(CopyOdds.Uniform(5,[3,2],6,CardMatchMode.Any),success/(double)total,"uniform ANY copy probability vs all 15,625 decks");
        Near(CopyOdds.Uniform(5,[2,1],3,CardMatchMode.All),3d/125,"uniform ALL copies vs multinomial formula");
        Near(CopyOdds.Uniform(80,[30],30,CardMatchMode.All),Math.Pow(1d/80,30),"30 identical copies remain measurable at extreme rarity");
        Near(CopyOdds.Uniform(80,[30],30,CardMatchMode.Any),Math.Pow(1d/80,30),"tiny ANY probability does not cancel to zero");
        var basis=new SearchCriteria {Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Defect]};
        var pool=StartingDeckGenerator.Pool(Branch.Rules, RunModifier.Draft,Character.Defect,isMultiplayer:false);
        int uncommons=pool.Count(x=>x.Rarity==CardRarity.Uncommon);
        var draft=basis with {Modifiers=[RunModifier.Draft],StartingCards=[new(0,RunModifier.Draft,"Storm",3)]};
        var odds=SearchOddsPredictor.Estimate(draft);
        double perRound=3d*(double).37f/uncommons;
        Near(odds.ProbabilityLow,SearchPlanning.Chance(10,perRound,3),"three Draft copies vs binomial round count");
        Near(odds.ProbabilityHigh,odds.ProbabilityLow,"single repeated Draft type has exact model range");
        Check(odds.Impacts.Any(x=>x.Change.Contains("from 3 to 2 copies") && x.FactorLow>1),"difficulty preview includes reducing one copy");
        var insanity=draft with {Modifiers=[RunModifier.Insanity],StartingCards=[new(0,RunModifier.Insanity,"Storm",3)]};
        int uniformPool=SpecializedPayload.Pool(Branch.Rules, Character.Defect,basis.Unlocks,false).Length;
        double insanityActual=SearchOddsPredictor.Estimate(insanity).ProbabilityLow,insanityExpected=SearchPlanning.Chance(30,1d/uniformPool,3);
        Near(insanityActual,insanityExpected,"Insanity copy prediction matches binomial draws");
        var legacy=JsonSerializer.Deserialize<StartingCardCriterion>("{\"Slot\":0,\"Modifier\":0,\"Card\":\"Storm\"}")!;
        Check(legacy.Count==1,"old saved starting-card criteria default to one copy");
        var legacyReward=JsonSerializer.Deserialize<CardCriterion>("{\"Slot\":0,\"Card\":\"Storm\",\"Fight\":1}")!;
        Check(legacyReward.Count==1,"old reward criteria default to one copy");
        foreach(var modifier in new[]{RunModifier.Draft,RunModifier.Insanity})
        foreach(var mode in new[]{CardMatchMode.All,CardMatchMode.Any})
        {
            var c=basis with {Modifiers=[modifier],StartingCardMatch=mode,
                StartingCards=[new(0,modifier,"Storm",2),new(0,modifier,"Overclock",2)]};
            var actual=SeedSearcher.Search(c,0,20000,int.MaxValue).Select(h=>h.Seed).ToHashSet();
            var expected=new HashSet<string>();
            for(ulong i=0;i<20000;i++)
            {
                var deck=StartingDeckGenerator.Generate(Branch.Rules, SeedCodec.RunSeedFromIndex(i),0,Character.Defect,modifier,isMultiplayer:false);
                int a=deck.Sum(round=>round.Count(x=>x.TypeName=="Storm")),b=deck.Sum(round=>round.Count(x=>x.TypeName=="Overclock"));
                if(mode==CardMatchMode.All ? a>=2 && b>=2 : a>=2 || b>=2)
                {
                    if(modifier==RunModifier.Draft && mode==CardMatchMode.All)
                    {
                        var matrix=deck.SelectMany(round=>round.Select(x=>x.TypeName=="Storm"?1:x.TypeName=="Overclock"?2:99)).ToArray();
                        if(!DraftOracle(matrix,[1,2],[2,2]))continue;
                    }
                    expected.Add(SeedCodec.FromIndex(i));
                }
            }
            Check(actual.SetEquals(expected),$"{modifier}/{mode} copies vs displayed decks on 20,000 seeds ({actual.Count} hits)");
        }
        foreach(var mode in new[]{CardMatchMode.All,CardMatchMode.Any})
        {
            var c=basis with {CardOrder=CardOrder.Unordered,CardMatch=mode,Cards=[new(0,"BallLightning",1,2),new(0,"Barrage",1,2)]};
            var actual=SeedSearcher.Search(c,0,20000,int.MaxValue).Select(h=>h.Seed).ToHashSet();
            var expected=new HashSet<string>();
            for(ulong i=0;i<20000;i++)
            {
                var offered=CardRewardGenerator.Hallway(Branch.Rules, SeedCodec.RunSeedFromIndex(i),0,Character.Defect,3,isMultiplayer:false)
                    .Fights.SelectMany(x=>x.Cards).ToArray();
                bool a=offered.Count(x=>x.TypeName=="BallLightning")>=2,b=offered.Count(x=>x.TypeName=="Barrage")>=2;
                if(mode==CardMatchMode.All ? a&&b : a||b)expected.Add(SeedCodec.FromIndex(i));
            }
            Check(actual.SetEquals(expected),$"reward {mode} copies vs display on 20,000 seeds ({actual.Count} hits)");
            Check(actual.Count>0,$"reward {mode} copy comparison includes positive matches");
        }
        bool rejected=false;
        try{SeedSearcher.Validate(draft with {StartingCards=[new(0,RunModifier.Draft,"Storm",6),new(0,RunModifier.Draft,"Overclock",5)]});}
        catch(ArgumentException){rejected=true;}
        Check(rejected,"Draft rejects more than ten total requested copies");
        Console.WriteLine("PASS copy regression suite");
    }
}
