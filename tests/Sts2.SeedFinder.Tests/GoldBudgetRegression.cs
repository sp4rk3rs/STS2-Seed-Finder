using System.Runtime.Loader;
using System.Text.Json;
using System.Diagnostics;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Install;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;
using Sts2.SeedFinder.Web;

internal static class GoldBudgetRegression
{
    public static void Run(bool compareGame=true)
    {
        void Check(bool value,string label) {if(!value)throw new Exception(label);Console.WriteLine("PASS "+label);}
        RunOccurrence Buy(int row,int cost,int slot=0,string item="one")=>new("relic",item,slot,"Shop",1,row,1,"Buy "+item,null,cost);
        RunRouteStep[] route=[new(1,1,1,"Monster"),new(1,2,1,"Shop"),new(1,3,1,"Monster"),new(1,4,1,"Shop")];
        RunGoldIncome[] income=[new(1,1,1,0,20),new(1,3,1,0,20),new(1,1,1,1,10),new(1,3,1,1,10)];
        Check(!RouteGoldBudget.TryCheck(2,route,income,[Buy(2,250)],new Dictionary<int,string>(),out _),"Reject 250-gold early shop with only119 gold");
        Check(RouteGoldBudget.TryCheck(2,route,income,[Buy(2,250)],new Dictionary<int,string>{{0,"golden_pearl"}},out var budget)
            && budget.Single().GoldBefore==269 && budget.Single().GoldAfter==19,"Golden Pearl funds the same early shop and records exact balances");
        Check(RouteGoldBudget.StartingBalance("cursed_pearl")==432 && RouteGoldBudget.StartingBalance("silken_tress")==0,"Cursed Pearl and Silken Tress starting balance effects");
        Check(!RouteGoldBudget.TryCheck(2,route,income,[Buy(2,120)],new Dictionary<int,string>(),out _),"Later fight gold cannot finance an earlier purchase");
        Check(!RouteGoldBudget.TryCheck(2,route,income,[Buy(2,100),Buy(4,50,0,"two")],new Dictionary<int,string>(),out _),"Earlier required spending carries into later shops");
        Check(!RouteGoldBudget.TryCheck(2,route,income,[Buy(2,70),Buy(2,60,0,"two")],new Dictionary<int,string>(),out _),"Same-player basket sums all required purchases");
        Check(RouteGoldBudget.TryCheck(2,route,income,[Buy(2,100),Buy(2,100,1,"two"),Buy(2,100)],new Dictionary<int,string>(),out budget)
            && budget.Length==2 && budget[0].GoldBefore==119 && budget[1].GoldBefore==109,"Separate player wallets; duplicate criterion does not double charge");
        Check(!RouteGoldBudget.TryCheck(2,route,income,[Buy(2,1) with{GoldCost=null}],new Dictionary<int,string>(),out _),"Unknown price cannot receive a checked balance");
        var coin=new RunOccurrence("relic","old_coin",0,"Elite combat",1,1,1,"Take Old Coin");
        var coinRoute=route.Select(s=>s.Row==1?s with{Room="Elite"}:s).ToArray();
        Check(RouteGoldBudget.TryCheck(2,coinRoute,income,[coin,coin,Buy(2,350)],new Dictionary<int,string>(),out budget)
            && budget.Single().GoldBefore==419 && budget.Single().GoldAfter==69,
            "Old Coin funds a later purchase once, for its actual recipient");
        Check(!RouteGoldBudget.TryCheck(2,coinRoute,income,[coin with{Slot=1},Buy(2,350)],new Dictionary<int,string>(),out _),
            "Another player cannot spend the Old Coin recipient's gold");
        Check(!RouteGoldBudget.TryCheck(2,coinRoute,income,[coin with{Row=3},Buy(2,350)],new Dictionary<int,string>(),out _),
            "A later Old Coin cannot fund an earlier shop");
        Check(!RouteGoldBudget.TryCheck(2,coinRoute,income,[coin,Buy(2,350),Buy(4,90,0,"two")],new Dictionary<int,string>(),out _),
            "Old Coin income is still reduced by earlier required spending");
        bool claimedCoin=false;
        for(ulong seed=0;seed<2048 && !claimedCoin;seed++)
        {
            var c=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=[Character.Ironclad,Character.Defect],RunItems=[new("relic","old_coin",1)]};
            var state=new RouteRewardState(seed,c,[0,0]);
            state.Visit(new MapPoint(0,7){PointType=MapPointType.Treasure},0);
            if(!state.Occurrences.Any(o=>o.Item=="old_coin"))continue;
            var awarded=state.AfterChestAwards().Single(s=>s.Occurrences.Any(o=>o.Item=="old_coin")
                && s.RelicRules.Count(r=>r.Disposition=="Take")==1);
            var received=awarded.Occurrences.Single(o=>o.Item=="old_coin");
            Check(!awarded.PersonalBagContains(1,"old_coin") && awarded.PersonalBagContains(0,"old_coin"),
                "Generated Old Coin chest removes only its recipient's personal bag entry");
            RunRouteStep[] actualPath=[new(1,7,1,"Treasure"),new(1,8,1,"Shop")];
            Check(RouteGoldBudget.TryCheck(2,actualPath,[],[received,Buy(8,350,1)],new Dictionary<int,string>(),out budget)
                && budget.Single().GoldBefore==399 && budget.Single().GoldAfter==49,
                "Generated Old Coin ownership funds the owner's later purchase with exact balances");
            claimedCoin=true;Console.WriteLine("Old Coin chest component fixture: raw seed "+seed);
        }
        Check(claimedCoin,"Old Coin chest continuation exercised");
        var extraCriteria=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=2},Characters=[Character.Ironclad,Character.Defect],
            RunItems=[new("card","anger",0)]};
        var extraAward=Enumerable.Range(0,2048).Select(raw=>
        {
            var extraChest=new RouteRewardState((ulong)raw,extraCriteria,[0,0]);
            extraChest.Visit(new MapPoint(0,7){PointType=MapPointType.Treasure},0);
            return extraChest.AfterChestAwards().SingleOrDefault(s=>s.RelicRules.Any(r=>r.Item=="old_coin" && r.Slot==1 && r.Disposition=="Take")
            && s.RelicRules.Count(r=>r.Disposition=="Take")==1);
        }).First(award=>award is not null)!;
        // The chest also pays its own gold, 42 to 52 to each player.
        int chestGold=extraAward.GoldIncome.Single(g=>g.Slot==1 && g.Item is null).Amount;
        Check(chestGold is >=42 and <=52,"A chest pays each player its own gold");
        RunRouteStep[] extraPath=[new(1,7,1,"Treasure"),new(1,8,1,"Shop")];
        Check(extraAward.Occurrences.All(o=>o.Item!="old_coin") && RouteGoldBudget.TryCheck(2,extraPath,extraAward.GoldIncome,
            [Buy(8,350,1)],new Dictionary<int,string>(),out budget) && budget.Single().GoldBefore==399+chestGold && budget.Single().GoldAfter==49+chestGold,
            "Unrequested Old Coin chest ownership funds its actual recipient without a fake requested match");
        var coinIncome=RouteRelicEffects.AcquisitionIncome([coin]).ToArray();
        Check(RouteGoldBudget.TryCheck(2,coinRoute,coinIncome,[coin,Buy(4,350)],new Dictionary<int,string>(),out budget)
            && budget.Single().GoldBefore==399,"A requested Old Coin already carried in income is not credited twice");
        bool extraElite=false;
        var stockCriteria=extraCriteria with{RunItems=RunSearch.RelicCatalog(Branch.Rules).Where(r=>r.Item!="old_coin" && r.Sources.Contains("Shop"))
            .Select(r=>new RunItemCriterion("relic",r.Item)).ToArray()};
        for(ulong seed=0;seed<8192 && !extraElite;seed++)
        {
            var state=new RouteRewardState(seed,stockCriteria,[0,0]);
            state.Visit(new MapPoint(0,1){PointType=MapPointType.Elite},0);
            var rule=state.RelicRules.FirstOrDefault(r=>r.Item=="old_coin" && r.Disposition=="Take");
            if(rule is null)continue;
            state.Visit(new MapPoint(0,2){PointType=MapPointType.Shop},0);
            int before=RouteGoldBudget.StartingGold+state.GoldIncome.Where(g=>g.Slot==rule.Slot && g.Item is null).Sum(g=>g.Amount);
            var purchase=state.Occurrences.FirstOrDefault(o=>o.Source=="Shop" && o.Slot==rule.Slot && o.GoldCost>before
                && o.GoldCost<=before+RouteRelicEffects.OldCoinGold);
            if(purchase is null)continue;
            RunRouteStep[] path=[new(1,1,1,"Elite"),new(1,2,1,"Shop")];
            Check(!RouteGoldBudget.TryCheck(2,path,state.GoldIncome.Where(g=>g.Item is null),[purchase],new Dictionary<int,string>(),out _)
                && RouteGoldBudget.TryCheck(2,path,state.GoldIncome,[purchase],new Dictionary<int,string>(),out budget)
                && budget.Single().GoldBefore==before+300,"Unrequested elite Old Coin makes a genuinely generated shop purchase affordable");
            Console.WriteLine("Automatic Old Coin elite/shop component fixture: raw seed "+seed);extraElite=true;
        }
        Check(extraElite,"Automatic Old Coin elite funding exercised with exact player ownership");
        Check(!RunSearch.RelicCatalog(Branch.Rules).Single(r=>r.Item=="old_coin").Sources.Contains("Shop"),
            "Source catalog respects Old Coin's merchant exclusion");
        if(!compareGame){Console.WriteLine($"Embedded {Branch.Rules.Version} gold components; no installed-game comparison.");return;}

        string dll=GameInstall.AssemblyPath(GameInstall.Find())!;
        AssemblyLoadContext.Default.Resolving+=(context,name)=>{var path=Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");return File.Exists(path)?context.LoadFromAssemblyPath(path):null;};
        var game=AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
        var random=game.GetType("MegaCrit.Sts2.Core.Random.Rng")!;
        var nextFloat=random.GetMethod("NextFloat",[typeof(float),typeof(float)])!;
        var nextInt=random.GetMethod("NextInt",[typeof(int),typeof(int)])!;
        foreach(int ascension in new[]{0,2,3,7,10})
        foreach(var room in new[]{MapPointType.Monster,MapPointType.Elite,MapPointType.Boss})
        for(ulong seed=0;seed<64;seed++)
        {
            var real=Activator.CreateInstance(random,[seed,"rewards"])!;
            nextFloat.Invoke(real,[0f,1f]);
            int low=room==MapPointType.Monster?10:room==MapPointType.Elite?35:100;
            int high=room==MapPointType.Monster?20:room==MapPointType.Elite?45:100;
            if(ascension>=3){low=(int)(low*.75);high=(int)(high*.75);}
            int expected=(int)nextInt.Invoke(real,[low,high+1])!;
            var state=new CombatRewardState(seed,0,0);
            state.Next(Branch.Rules,room,Character.Ironclad,0,ascension,new(),false,out _);
            if(state.LastGold!=expected)throw new Exception($"Gold roll differs: {ascension}/{room}/{seed}");
        }
        Check(true,"960 combat gold rolls agree with real game RNG across A0/A2/A3/A7/A10");

        bool sawGoldChoice=false,sawCheckedShop=false;
        for(ulong index=0;index<48 && !sawGoldChoice;index++)
        {
            ulong seed=SeedCodec.RunSeedFromIndex(index);
            var c=new SearchCriteria {Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Ironclad],RunSearchThroughAct=1,RunSearchMaxStates=250000};
            var generated=RunGenerator.GenerateRun(Branch.Rules, seed,c.Unlocks,false,c.Characters,withShopRelics:true);
            var shop=generated.ShopRelics![0][0];
            var query=c with{RunItems=[new("relic",shop.Slug,0)]};
            RunSearchWitness? hit;
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try {hit=RunSearch.Find(seed,query,cancellationToken:cancel.Token);} catch(Exception ex) when(ex is ArgumentException or OperationCanceledException){continue;}
            if(hit?.GoldBudget is not {Length:>0} checks)continue;
            Check(checks.All(b=>b.GoldBefore>=b.RequiredGold && b.GoldAfter>=0),"Integrated shop route carries a nonnegative checked budget");
            sawCheckedShop=true;
            var gold=checks.First();
            if(hit.Instructions.Any(text=>text.Contains("take Golden Pearl")))
            {
                sawGoldChoice=true;Console.WriteLine($"Auto-gold fixture: {SeedCodec.FromIndex(index)}, {shop.Slug}, row{gold.Row}: {gold.GoldBefore}-{gold.RequiredGold}={gold.GoldAfter}");
            }
        }
        Check(sawCheckedShop,"Real generated shop match passes resource validation");
        Check(sawGoldChoice,"Route solver can automatically select an offered Golden Pearl");

        var previousGpu=Environment.GetEnvironmentVariable("STS2_GPU");Environment.SetEnvironmentVariable("STS2_GPU","off");
        try
        {
            using var planner=GpuSearchPlanner.Create();
            string directory=Path.Combine(TestStorage.Root,"gold-history-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
            var json=SearchHistory.CreateJsonOptions();using var ui=JsonDocument.Parse("{}");
            var criteria=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Ironclad],RunItems=[new("relic","golden_pearl",0)]};
            SavedSearch Saved(string? revision,SearchCriteria search)=>new(){Id=Guid.NewGuid().ToString("N"),GameVersion="test",Name="gold compatibility",Criteria=search,
                UiState=ui.RootElement.Clone(),PredictorRevision=revision,Start=0,Next=0,End=32,ScanCount=32,ResultsPerRun=10000,Target=10000};
            void Write(SavedSearch saved)=>File.WriteAllText(Path.Combine(directory,saved.Id+".json"),JsonSerializer.Serialize(saved,json));
            var old=Saved("run-source-preview-1",criteria);Write(old);
            var history=new SearchHistory(directory,planner,"test");bool rejected=false;
            try{history.Resume(old.Id);}catch(ArgumentException ex){rejected=ex.Message.Contains("predates");}
            Check(rejected && File.Exists(Path.Combine(directory,old.Id+".json")),"Older route checkpoint is preserved but cannot resume without gold checks");
            var oldGold=Saved("run-source-preview-2-gold",criteria);Write(oldGold);
            history=new SearchHistory(directory,planner,"test");rejected=false;
            try{history.Resume(oldGold.Id);}catch(ArgumentException ex){rejected=ex.Message.Contains("predates");}
            Check(rejected && File.Exists(Path.Combine(directory,oldGold.Id+".json")),
                "Gold-era route checkpoint is preserved but cannot resume across Ancient reachability correction");
            var legacy=Saved("run-source-preview-1",criteria with{RunItems=[],Act1="Overgrowth",NeowPicks=[new(0,"scroll_boxes")]});Write(legacy);
            history=new SearchHistory(directory,planner,"test");history.Resume(legacy.Id);
            var timer=Stopwatch.StartNew();while(history.Read(legacy.Id).Status is "running" or "stopping" && timer.ElapsedMilliseconds<10000)Thread.Sleep(10);
            Check(history.Read(legacy.Id).Next==32 && history.Read(legacy.Id).Status=="complete","Compatible earlier Scroll Boxes checkpoint still resumes");
            var current=Saved(SearchHistory.CurrentPredictorRevision,criteria);Write(current);
            history=new SearchHistory(directory,planner,"test");history.Resume(current.Id);
            timer.Restart();while(history.Read(current.Id).Status is "running" or "stopping" && timer.ElapsedMilliseconds<10000)Thread.Sleep(10);
            Check(history.Read(current.Id).Next==32 && history.Read(current.Id).Status=="complete","Current gold-aware checkpoint resumes and completes");
        }
        finally{Environment.SetEnvironmentVariable("STS2_GPU",previousGpu);}
    }
}
