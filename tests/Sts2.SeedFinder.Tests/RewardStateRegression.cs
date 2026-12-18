using System.Reflection;
using System.Runtime.Loader;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Install;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Neow;

internal static class RewardStateRegression
{
    public static void Run()
    {
        void Check(bool ok,string name) { if(!ok) throw new Exception(name); Console.WriteLine("PASS "+name); }
        var rng=new Rng(12345,"rewards"); for(int i=0;i<13;i++) rng.NextFloat();
        var copy=rng.Clone(); for(int i=0;i<1000;i++) if(rng.NextFloat()!=copy.NextFloat()) throw new Exception("RNG clone");
        copy.NextFloat(); Check(rng.Counter+1==copy.Counter,"RNG clones preserve values and then advance independently");
        foreach(var character in Branch.Rules.Characters)
        foreach(bool multiplayer in new[]{true,false})
        foreach(int ascension in new[]{0,7})
        for(ulong seed=0;seed<12;seed++)
        {
            var state=new CombatRewardState(seed*7919,1,3);
            var expected=CardRewardGenerator.Hallway(Branch.Rules, seed*7919,1,character,8,ascension,isMultiplayer:multiplayer,priorDraws:3);
            foreach(var fight in expected.Fights)
            {
                var actual=state.Next(Branch.Rules,MapPointType.Monster,character,0,ascension,new(),multiplayer,out _);
                if(actual.HasPotion!=fight.HasPotion || !actual.Cards.SequenceEqual(fight.Cards)) throw new Exception("Incremental normal combat drift");
            }
        }
        Check(true,"Incremental normal rewards agree with established hallway predictor: all characters, modes and A0/A7");

        string dll=GameInstall.AssemblyPath(GameInstall.Find())!;
        AssemblyLoadContext.Default.Resolving+=(context,name)=> {
            string dependency=Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");
            return File.Exists(dependency)?context.LoadFromAssemblyPath(dependency):null;
        };
        var game=AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
        var randomType=game.GetTypes().Single(t=>t.FullName=="MegaCrit.Sts2.Core.Random.Rng");
        var floatMethod=randomType.GetMethod("NextFloat",[typeof(float),typeof(float)])!;
        var intMethod=randomType.GetMethod("NextInt",[typeof(int),typeof(int)])!;
        var relicFactory=game.GetTypes().Single(t=>t.Name=="RelicFactory");
        var relicRoll=relicFactory.GetMethod("RollRarity",[randomType])!;
        var sequence=new[]{MapPointType.Monster,MapPointType.Elite,MapPointType.Monster,MapPointType.Elite,MapPointType.Boss,MapPointType.Monster};
        foreach(var character in Branch.Rules.Characters)
        for(ulong number=0;number<24;number++)
        {
            ulong seed=number*31337;
            var actualRng=Activator.CreateInstance(randomType,[seed,"rewards"])!;
            var state=new CombatRewardState(seed,0,0); float potionOdds=.4f,offset=-.05f;
            float Float()=>(float)floatMethod.Invoke(actualRng,[0f,1f])!;
            int Int(int maximum)=>(int)intMethod.Invoke(actualRng,[0,maximum])!;
            var pool=CardRewardGenerator.PoolFor(Branch.Rules, character,isMultiplayer:false);
            // One continuous game RNG/pity chain across acts, including boss rewards.
            foreach(int actIndex in Enumerable.Range(0,3))
            foreach(var room in sequence)
            {
                bool potion=Float()<potionOdds+(room==MapPointType.Elite?.125f:0);
                potionOdds+=potion?-.1f:.1f; Float(); if(potion) {Float();Float();}
                var names=new List<string>();
                var upgrades=new List<bool>();
                for(int card=0;card<3;card++)
                {
                    // The game's CardRarityOdds.Roll method initializes its Godot logger and
                    // cannot execute headless. Use the documented thresholds and real game RNG,
                    // with independent LINQ pool filtering instead of the production pool index.
                    float roll=Float(),rare=(room==MapPointType.Boss?1f:room==MapPointType.Elite?.1f:.03f)
                        +(room==MapPointType.Boss?0f:offset);
                    float uncommon=room==MapPointType.Boss?0f:room==MapPointType.Elite?.4f:.37f;
                    var rarity=roll<rare?CardRarity.Rare:roll<rare+uncommon?CardRarity.Uncommon:CardRarity.Common;
                    offset=rarity==CardRarity.Rare?-.05f:Math.Min(.4f,offset+.01f);
                    var options=pool.Where(c=>c.Rarity==rarity && !names.Contains(c.TypeName)).ToArray();
                    names.Add(options[Int(options.Length)].TypeName);
                    upgrades.Add(Float()<=(rarity==CardRarity.Rare?0f:actIndex*.25f));
                }
                string? relic=room==MapPointType.Elite?relicRoll.Invoke(null,[actualRng])!.ToString():null;
                var reward=state.Next(Branch.Rules,room,character,actIndex,0,new(),false,out string? actualRelic);
                if(reward.HasPotion!=potion || !names.SequenceEqual(reward.Cards.Select(c=>c.TypeName))
                    || !upgrades.SequenceEqual(reward.Cards.Select(c=>c.Upgraded)) || relic!=actualRelic)
                    throw new Exception($"Mixed combat differs from real game RNG/rarity methods: {character}/{number}/act{actIndex+1}/{room}");
            }
        }
        Check(true,"Continuous three-act normal/elite/boss chain: real game RNG and relic rarity, independent card identity and upgrade reference");

        for(ulong seed=0;seed<24;seed++)
        {
            var criteria=new SearchCriteria { Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=[Character.Ironclad,Character.Defect] };
            var bags=RunGenerator.RelicBags(seed,criteria);
            var run=RunGenerator.GenerateRun(Branch.Rules, seed,criteria.Unlocks,true,criteria.Characters,withShopRelics:true,withChestRelics:true);
            for(int slot=0;slot<2;slot++)
                if(!bags.Players[slot]["Shop"].AsEnumerable().Reverse().Select(r=>r.Slug)
                    .SequenceEqual(run.ShopRelics![slot].Select(r=>r.Slug))) throw new Exception("Bag shuffle drift");
            var chests=ChestRelics.Generate(Branch.Rules, seed,2,bags.Shared.ToDictionary(k=>k.Key,k=>(IReadOnlyList<PoolRelic>)k.Value));
            if(!chests.ExpectedIn(1).SequenceEqual(run.Chests!.ExpectedIn(1))) throw new Exception("Shared bag drift");
        }
        Check(true,"Full bag materialization agrees with established shop and chest sequences for 24 co-op seeds");
        Check(RunCardMetadata.All(Branch.Rules).Count==(Branch.Rules.Branch==GameBranch.Main?519:611) && RunCardMetadata.For(Branch.Rules, "Colorless",new(),false).Length>40,
            "Embedded card metadata includes colorless pool and unlock gates");
        Check(RunRelicMetadata.Find(Branch.Rules, "old_coin")?.ShopAllowed==false && RunRelicMetadata.Find(Branch.Rules, "prayer_wheel")?.ChangesBaseRewards==true,
            "Relic metadata excludes forbidden shop stock and detects reward-changing effects");
        foreach(string relic in new[]{"vajra","anchor","bag_of_preparation","oddly_smooth_stone","lantern","pen_nib","bronze_scales","orichalcum","red_skull","akabeko"})
            Check(RouteRelicPolicy.CanTakeOptionalElite(Branch.Rules, relic),"Audited optional elite acquisition: "+relic);
        Check(!RouteRelicPolicy.CanTakeOptionalElite(Branch.Rules, "old_coin") && !RouteRelicPolicy.CanTakeOptionalElite(Branch.Rules, "prayer_wheel"),
            "Optional elite policy excludes income and reward effects");
        bool optionalElite=false;
        for(ulong seed=0;seed<80 && !optionalElite;seed++)
        {
            var c=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=[Character.Ironclad,Character.Defect]};
            var s=new RouteRewardState(seed,c,[0,0]);
            s.Visit(new MapPoint(2,7){PointType=MapPointType.Elite},0);
            if(!s.RelicRules.Any(r=>r.Disposition=="Optional"))continue;
            var rule=s.RelicRules.First(r=>r.Disposition=="Optional");
            Check(rule is {Act:1,Row:7,Column:3} && rule.Slot is 0 or 1 && !s.PersonalBagContains(rule.Slot,rule.Item),
                "Elite optional owner/location is exact; its personal bag removal already happened at generation");
            var clone=s.Clone();clone.RelicRules.Clear();
            Check(s.RelicRules.Count==2,"Sibling relic-rule ledgers are independent");optionalElite=true;
        }
        Check(optionalElite,"Generated co-op elite exercises optional relic policy");
        foreach(var character in Branch.Rules.Characters)
        for(ulong number=0;number<8;number++)
        {
            ulong seed=number*7919;
            var cardPool=RunCardMetadata.For(Branch.Rules, character.ToString(),new(),false);
            var colorless=RunCardMetadata.For(Branch.Rules, "Colorless",new(),false);
            var allRelics=Branch.Rules.Relics.SharedRelics.Concat(Branch.Rules.Relics.RelicsFor(character)).ToArray();
            var c=new SearchCriteria {Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[character],
                RunItems=cardPool.Concat(colorless).Select(card=>new RunItemCriterion("card",card.Slug,0))
                    .Concat(allRelics.Select(relic=>new RunItemCriterion("relic",relic.Slug,0))).ToArray()};
            var simulation=new RouteRewardState(seed,c,[0]);
            var rewardRng=Activator.CreateInstance(randomType,[seed,"rewards"])!;
            var shopRng=Activator.CreateInstance(randomType,[seed,"shops"])!;
            float F(object r,float min=0,float max=1)=>(float)floatMethod.Invoke(r,[min,max])!;
            int I(object r,int n)=>(int)intMethod.Invoke(r,[0,n])!;
            var bag=RunGenerator.RelicBags(seed,c).Players[0];
            for(int visit=0;visit<2;visit++)
            {
                // Main rolls rarities on the rewards stream and stocks cards, relics, potions. Beta
                // does everything on the shops stream: relics, potions, cards, and the sale last.
                bool beta=Branch.Rules.Branch==GameBranch.Beta; var rolls=beta?shopRng:rewardRng;
                var expectedRelics=new List<(string,int)>();
                void Relics()
                {
                    var rarities=new[]{relicRoll.Invoke(null,[rolls])!.ToString()!,relicRoll.Invoke(null,[rolls])!.ToString()!,"Shop"};
                    foreach(string rarity in rarities)
                    {
                        var chosen=bag[rarity].Last(r=>RunRelicMetadata.Find(Branch.Rules, r.Slug)!.ShopAllowed);
                        bag[rarity].Remove(chosen);
                        int price=(int)Math.Round(RunRelicMetadata.Find(Branch.Rules, chosen.Slug)!.MerchantCost*F(shopRng,.85f,1.15f));
                        expectedRelics.Add((chosen.Slug,price));
                    }
                }
                void Potions(){for(int burn=0;burn<9;burn++) F(shopRng);}
                if(beta){Relics();Potions();}
                var expectedCards=new List<(string,int)>(); var baseCosts=new List<int>(); int sale=beta?-1:I(shopRng,5);
                var already=new HashSet<string>();
                string[] types=["Attack","Attack","Skill","Skill","Power"];
                for(int index=0;index<5;index++)
                {
                    float roll=F(rolls),rare=.09f-.05f;
                    string rarity=roll<rare?"Rare":roll<rare+.37f?"Uncommon":"Common";
                    var valid=cardPool.Where(card=>card.Type==types[index] && !already.Contains(card.Name)).ToArray();
                    for(int cycle=0;cycle<3 && !valid.Any(card=>card.Rarity==rarity);cycle++)
                        rarity=rarity=="Rare"?"Common":rarity=="Common"?"Uncommon":"Rare";
                    var candidates=valid.Where(card=>card.Rarity==rarity).ToArray();
                    var chosen=candidates[I(shopRng,candidates.Length)]; already.Add(chosen.Name); F(rolls);
                    baseCosts.Add(rarity=="Rare"?150:rarity=="Uncommon"?75:50);
                    int price=(int)MathF.Round((rarity=="Rare"?150:rarity=="Uncommon"?75:50)*F(shopRng,.95f,1.05f));
                    if(index==sale) price=(int)MathF.Round((rarity=="Rare"?150:rarity=="Uncommon"?75:50)*F(shopRng,.95f,1.05f))/2;
                    expectedCards.Add((chosen.Slug,price));
                }
                foreach(string rarity in new[]{"Uncommon","Rare"})
                {
                    var candidates=colorless.Where(card=>card.Rarity==rarity && !already.Contains(card.Name)).ToArray();
                    var chosen=candidates[I(shopRng,candidates.Length)]; already.Add(chosen.Name); F(rolls);
                    int price=(int)MathF.Round(MathF.Round((rarity=="Rare"?150:75)*1.15f)*F(shopRng,.95f,1.05f));
                    expectedCards.Add((chosen.Slug,price));
                }
                if(beta)
                {
                    sale=I(shopRng,5);
                    expectedCards[sale]=(expectedCards[sale].Item1,(int)MathF.Round(baseCosts[sale]*F(shopRng,.95f,1.05f))/2);
                }
                else {Relics();Potions();}
                var point=new MapPoint(2,visit*2+2){PointType=MapPointType.Shop}; simulation.Visit(point,0);
                var actual=simulation.Occurrences.Where(o=>o.Row==point.Coord.Row && o.Source=="Shop").ToArray();
                if(!actual.Where(o=>o.Kind=="card").Select(o=>(o.Item,o.GoldCost??0)).SequenceEqual(expectedCards)
                    || !actual.Where(o=>o.Kind=="relic").Select(o=>(o.Item,o.GoldCost??0)).SequenceEqual(expectedRelics))
                    throw new Exception($"Shop differs from real game RNG reference: {character}/{number}/{visit}");
            }
        }
        Check(true,"Two full shops across every character: seven cards, three relics, exact prices and sale recalculation vs real game RNG");
        ChestOwnershipRegression.Run();
        int clawShortcuts=0; ulong? shortcutSeed=null;
        for(ulong seed=0;seed<512;seed++)
        {
            var actual=Activator.CreateInstance(randomType,[seed,"rewards"])!;
            int Int(int max)=>(int)intMethod.Invoke(actual,[0,max])!;
            var pool=CardRewardGenerator.PoolFor(Branch.Rules, Character.Defect);
            var used=new HashSet<string>(); var expected=new List<(string,int)>(); int draws=0;
            for(int bundle=0;bundle<2;bundle++)
            {
                draws++;
                if(Int(100)==0)
                {
                    clawShortcuts++;
                    shortcutSeed??=seed;
                    for(int card=0;card<3;card++) expected.Add(("claw",bundle));
                    continue;
                }
                foreach(var rarity in new[]{CardRarity.Common,CardRarity.Common,CardRarity.Uncommon})
                {
                    var available=pool.Where(c=>c.Rarity==rarity && !used.Contains(c.TypeName)).ToArray();
                    var chosen=available[Int(available.Length)];used.Add(chosen.TypeName);draws++;
                    expected.Add((CardCatalog.Slug(chosen.TypeName),bundle));
                }
            }
            var output=NeowRunPayload.Generate(Branch.Rules, seed,0,Character.Defect,"scroll_boxes",new(),true,0);
            if(output.Draws!=draws || !output.Cards.Select(c=>(c.Slug,int.Parse(c.ChoiceValue!))).SequenceEqual(expected))
                throw new Exception("Scroll Boxes differs from game RNG reference");
            var c=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Defect],NeowPicks=[new(0,"scroll_boxes")]};
            if(NeowRunPayload.PriorDraws(seed,c)[0]!=draws)throw new Exception("Variable Scroll Boxes offset lost");
        }
        Check(clawShortcuts>0,"512 Scroll Boxes cases agree with game RNG, including variable all-Claw draw costs");
        if(shortcutSeed is { } special)
        {
            int draws=NeowRunPayload.Generate(Branch.Rules, special,0,Character.Defect,"scroll_boxes",new(),false,0).Draws;
            var actual=CardRewardGenerator.FirstFight(Branch.Rules, special,0,Character.Defect,priorDraws:draws,isMultiplayer:false);
            var incorrect=CardRewardGenerator.FirstFight(Branch.Rules, special,0,Character.Defect,priorDraws:8,isMultiplayer:false);
            var exclusive=actual.Cards.First(card=>!incorrect.Cards.Any(other=>other.TypeName==card.TypeName));
            var c=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Defect],
                NeowPicks=[new(0,"scroll_boxes")],Cards=[new(0,exclusive.TypeName)]};
            Check(new CardMatchPlan(c).Matches(special),"Existing combat-card searches use the actual Scroll Boxes offset on an all-Claw seed");
        }
        foreach(string slug in new[]{"massive_scroll","lead_paperweight","lost_coffer"})
        foreach(int ascension in new[]{0,7})
        for(ulong seed=0;seed<16;seed++)
        {
            var output=NeowRunPayload.Generate(Branch.Rules, seed,0,Character.Ironclad,slug,new(),true,ascension);
            var payloadRng=Activator.CreateInstance(randomType,[seed,"rewards"])!;
            float Float()=>(float)floatMethod.Invoke(payloadRng,[0f,1f])!;
            var own=RunCardMetadata.For(Branch.Rules, "Ironclad",new(),true);var colorless=RunCardMetadata.For(Branch.Rules, "Colorless",new(),true);
            var pool=slug=="massive_scroll"?own.Concat(colorless).Where(card=>card.Mode=="MultiplayerOnly").ToArray():slug=="lead_paperweight"?colorless:own;
            var expected=new List<string>();var seen=new HashSet<string>();
            for(int i=0;i<(slug=="lead_paperweight"?2:3);i++)
            {
                float roll=Float(),rare=ascension>=7?.0149f:.03f;
                string rarity=roll<rare?"Rare":roll<rare+.37f?"Uncommon":"Common";
                for(int loop=0;loop<3 && !pool.Any(card=>card.Rarity==rarity && !seen.Contains(card.Name));loop++)
                    rarity=rarity=="Rare"?"Common":rarity=="Common"?"Uncommon":"Rare";
                var options=pool.Where(card=>card.Rarity==rarity && !seen.Contains(card.Name)).ToArray();
                int index=(int)intMethod.Invoke(payloadRng,[0,options.Length])!;
                expected.Add(options[index].Slug);seen.Add(options[index].Name);Float();
            }
            if(!expected.SequenceEqual(output.Cards.Select(card=>card.Slug)) || output.Draws!=(slug=="lead_paperweight"?6:slug=="lost_coffer"?11:9))
                throw new Exception("Additional Neow payload differs from game RNG reference");
        }
        Check(true,"Massive Scroll, Lead Paperweight and Lost Coffer offers match game RNG at A0/A7");
    }
}
