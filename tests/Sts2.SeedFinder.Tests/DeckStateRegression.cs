using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Install;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;

internal static class DeckStateRegression
{
    public static void Run()
    {
        void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
        var path=GameInstall.AssemblyPath(GameInstall.Find())!;
        AssemblyLoadContext.Default.Resolving+=(context,name)=>{
            string dll=Path.Combine(Path.GetDirectoryName(path)!,name.Name+".dll");
            return File.Exists(dll)?context.LoadFromAssemblyPath(dll):null;};
        var game=AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        var modelDb=game.GetType("MegaCrit.Sts2.Core.Models.ModelDb")!;
        var modelBase=game.GetType("MegaCrit.Sts2.Core.Models.AbstractModel")!;
        var inject=modelDb.GetMethod("Inject")!;
        foreach(var type in game.GetTypes().Where(t=>!t.IsAbstract && modelBase.IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes)is not null))
            try{inject.Invoke(null,[type]);}catch(TargetInvocationException){}
        object Get(string method,string name)=>modelDb.GetMethods().First(m=>m.Name==method && m.IsGenericMethod)
            .MakeGenericMethod(game.GetTypes().Single(t=>t.Name==name)).Invoke(null,null)!;
        string[] Many(object model,string property)=>((IEnumerable)model.GetType().GetProperty(property)!.GetValue(model)!).Cast<object>().Select(x=>x.ToString()!).ToArray();
        var instinct=Get("Enchantment","Instinct");var swift=Get("Enchantment","Swift");var goopy=Get("Enchantment","Goopy");
        foreach(var facts in RunDeckMetadata.For(Branch.Rules).Cards)
        {
            // The installed game is the beta branch. A card it changed since main cannot vouch for main.
            if(RunDeckMetadata.Find(GameRules.Beta,facts.Slug) is not {} installed || installed.Type!=facts.Type
                || !installed.Keywords.SequenceEqual(facts.Keywords)) {Console.WriteLine("SKIP changed since main: "+facts.Name);continue;}
            var card=Get("Card",facts.Name);
            bool Can(object enchantment)=>(bool)enchantment.GetType().GetMethod("CanEnchant")!.Invoke(enchantment,[card])! && !Many(card,"Keywords").Contains("Unplayable");
            Check(facts.Instinct==Can(instinct) && facts.Enchantable==Can(swift) && facts.Goopy==Can(goopy)
                && facts.Removable==(bool)card.GetType().GetProperty("IsRemovable")!.GetValue(card)!,"Game deck predicates: "+facts.Name);
            var upgraded=facts with{Keywords=facts.UpgradedKeywords};
            card=card.GetType().GetMethod("ToMutable")!.Invoke(card,null)!;
            if((int)card.GetType().GetProperty("MaxUpgradeLevel")!.GetValue(card)!>0)
                {
                var upgrade=card.GetType().GetMethod("UpgradeInternal")!;
                upgrade.Invoke(card,BindingFlags.OptionalParamBinding,null,upgrade.GetParameters().Select(_=>Type.Missing).ToArray(),null);
            }
            Check(upgraded.Instinct==facts.Instinct && upgraded.Enchantable==facts.Enchantable
                && upgraded.Goopy==facts.Goopy && upgraded.Removable==facts.Removable
                && upgraded.Instinct==Can(instinct) && upgraded.Enchantable==Can(swift) && upgraded.Goopy==Can(goopy),
                "Upgrades preserve tracked Ancient predicates: "+facts.Name);
        }
        foreach(var character in Branch.Rules.Characters)
        {
            var model=Get("Character",character.ToString());
            var actual=((IEnumerable)model.GetType().GetProperty("StartingDeck")!.GetValue(model)!).Cast<object>().Select(c=>CardCatalog.Slug(c.GetType().Name));
            Check(actual.SequenceEqual(RunDeckMetadata.For(Branch.Rules).Starters[character.ToString()]),"Starting deck: "+character);
        }
        var oldCoin=Get("Relic","OldCoin");
        var variables=((IEnumerable)oldCoin.GetType().GetProperty("CanonicalVars",BindingFlags.NonPublic|BindingFlags.Instance)!
            .GetValue(oldCoin)!).Cast<object>().ToArray();
        Check(Convert.ToInt32(variables.Single().GetType().GetProperty("BaseValue")!.GetValue(variables.Single()))==RouteRelicEffects.OldCoinGold,
            "Old Coin acquisition amount agrees with the game's factual GoldVar");
        var basis=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Ironclad]};
        var picks=new Dictionary<int,string>();var choices=new Dictionary<string,string>();
        var standard=RouteDeckState.InitialPlans(0,basis,0,picks,choices).Single();
        var baseline=RouteDeckState.Context(Branch.Rules, standard.Cards,1,false);
        Check(baseline.DeckHasBasicStrike && baseline.DeckHasThreeGoopyCards && baseline.ArchaicToothAvailable,"Standard Ironclad deck supports baseline predicates");
        var trims=RouteDeckState.InitialPlans(0,basis,0,new Dictionary<int,string>{{0,"precarious_shears"}},choices).ToArray();
        Check(trims.Any(p=>!RouteDeckState.Context(Branch.Rules, p.Cards,1,false).DeckHasThreeGoopyCards)
            && trims.Any(p=>!RouteDeckState.Context(Branch.Rules, p.Cards,1,false).ArchaicToothAvailable),"Removal choices can invalidate Goopy or transcendence availability");
        var insane=RouteDeckState.InitialPlans(0,basis with{Modifiers=[RunModifier.Insanity]},0,picks,choices).Single();
        Check(insane.Cards.Length==30 && !RouteDeckState.Context(Branch.Rules, insane.Cards,1,true).DeckHasBasicStrike
            && !RouteDeckState.Context(Branch.Rules, insane.Cards,1,true).DeckHasThreeGoopyCards,"Insanity has its actual generated deck rather than default Ancient conditions");
        var specialized=RouteDeckState.InitialPlans(0,basis with{Modifiers=[RunModifier.Specialized]},0,picks,choices).Single();
        Check(specialized.Cards.Length==15 && specialized.Cards.Count(c=>c.BasicStrike)==5,"Specialized adds five copies to the starter deck");
        var sacrifice=RouteDeckState.InitialPlans(0,basis,0,new Dictionary<int,string>{{0,"neows_sacrifice"}},choices).Single();
        Check(RouteDeckState.AfterCombats(sacrifice.Cards,4).Any(c=>c.Name=="Guilty")
            && !RouteDeckState.AfterCombats(sacrifice.Cards,5).Any(c=>c.Name=="Guilty"),
            "Guilty self-removes after the fifth combat before later deck eligibility checks");
        var randomType=game.GetType("MegaCrit.Sts2.Core.Random.Rng")!;
        var nextInt=randomType.GetMethod("NextInt",[typeof(int),typeof(int)])!;
        // New Leaf has its own per-player stream since v0.113; before that it shared the run's.
        bool beta=Branch.Rules.Branch==GameBranch.Beta;
        object LeafRng(ulong seed,int slot)=>beta?Activator.CreateInstance(randomType,[seed+(ulong)slot,"transformations"])!
            :Activator.CreateInstance(randomType,[seed,"niche"])!;
        for(ulong seed=0;seed<24;seed++)
        foreach(var character in Branch.Rules.Characters)
        {
            var c=basis with{Characters=[character]};
            var pool=Get("CardPool",character+"CardPool");
            // Use the real game's pool declaration order, filtered independently by
            // factual rarity/mode metadata; the established Oracle covers unlock gates.
            var all=((IEnumerable)pool.GetType().GetProperty("AllCards")!.GetValue(pool)!).Cast<object>()
                .Where(x=>x.GetType().GetProperty("Rarity")!.GetValue(x)!.ToString() is "Common" or "Uncommon" or "Rare")
                .Where(x=>x.GetType().GetProperty("MultiplayerConstraint")!.GetValue(x)!.ToString()!="MultiplayerOnly").ToArray();
            foreach(var plan in RouteDeckState.InitialPlans(seed,c,0,new Dictionary<int,string>{{0,"new_leaf"}},choices))
            {
                var before=RunDeckMetadata.For(Branch.Rules).Starters[character.ToString()];
                string removed=before.GroupBy(x=>x).First(g=>g.Count()>plan.Cards.Count(x=>x.Slug==g.Key)).Key;
                var rng=LeafRng(seed,0);
                var candidates=all.Where(x=>CardCatalog.Slug(x.GetType().Name)!=removed).ToArray();
                int index=(int)nextInt.Invoke(rng,[0,candidates.Length])!;
                string expected=CardCatalog.Slug(candidates[index].GetType().Name);
                Check(plan.Cards.Count(x=>x.Slug==expected)==before.Count(x=>x==expected)+1,"New Leaf vs game RNG/pool: "+character+"/"+seed+"/"+removed);
            }
        }
        var kaleido=RouteDeckState.InitialPlans(0,basis,0,new Dictionary<int,string>{{0,"kaleidoscope"}},choices).Single();
        Check(kaleido.Cards.SequenceEqual(standard.Cards) && kaleido.Instructions.Any(x=>x.Contains("skip both Kaleidoscope")),
            "Kaleidoscope's covered branch explicitly skips both unmodelled card offers");
        var coop=basis with{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=[Character.Silent,Character.Ironclad]};
        var own=RunCardMetadata.For(Branch.Rules, "Ironclad",coop.Unlocks,true).Where(x=>x.Rarity is "Common" or "Uncommon" or "Rare").ToArray();
        for(ulong seed=0;seed<12;seed++)
        foreach(var plan in RouteDeckState.InitialPlans(seed,coop,1,new Dictionary<int,string>{{0,"kaleidoscope"},{1,"new_leaf"}},choices))
        {
            var before=RunDeckMetadata.For(Branch.Rules).Starters["Ironclad"];
            string removed=before.GroupBy(x=>x).First(g=>g.Count()>plan.Cards.Count(x=>x.Slug==g.Key)).Key;
            var rng=LeafRng(seed,1);
            // On main the earlier player's two four-item shuffles come off the same stream. The
            // installed game no longer shuffles that way, so main's three draws each are spelled out.
            if(!beta)for(int reward=0;reward<2;reward++)for(int n=4;n>1;n--)nextInt.Invoke(rng,[0,n]);
            var candidates=own.Where(x=>x.Slug!=removed).ToArray();
            string expected=candidates[(int)nextInt.Invoke(rng,[0,candidates.Length])!].Slug;
            Check(plan.Cards.Count(x=>x.Slug==expected)==before.Count(x=>x==expected)+1,
                "Co-op New Leaf after Kaleidoscope vs game RNG: "+seed+"/"+removed);
        }
        var witness=RunSearch.Find(SeedCodec.RunSeedFromIndex(beta?9ul:0),basis with{RunItems=[new("relic",beta?"kunai":"festive_popper",0)]})!;
        Check(witness.DeckChecks is {Length:2} && witness.DeckChecks.All(x=>x.Checked)
            && (beta || witness.Instructions.Any(x=>x.Contains("transform") && x.Contains("New Leaf"))),"Cross-act witness verifies deck counts and specifies the transformation");
        Console.WriteLine("Deck predicate suite complete; no combat/HP/event simulation claimed.");
    }
}
