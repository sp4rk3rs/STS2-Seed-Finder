using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Install;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Neow;

public class UnknownRunProxy:DispatchProxy
{
    public object Unlocks=null!,EmptyHooks=null!,History=null!;
    protected override object? Invoke(MethodInfo? targetMethod,object?[]? args)=>targetMethod!.Name switch
    {
        "get_UnlockState"=>Unlocks,"IterateHookListeners"=>EmptyHooks,"get_MapPointHistory"=>History,
        _=>throw new NotSupportedException("Unexpected game state read: "+targetMethod.Name)
    };
}
internal static class UnknownRoomRegression
{
    public static void Run()
    {
        void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
        string dll=GameInstall.AssemblyPath(GameInstall.Find())!;
        AssemblyLoadContext.Default.Resolving+=(context,name)=>{
            string file=Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");return File.Exists(file)?context.LoadFromAssemblyPath(file):null;};
        var game=AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
        var random=game.GetType("MegaCrit.Sts2.Core.Random.Rng")!;
        var odds=game.GetType("MegaCrit.Sts2.Core.Odds.UnknownMapPointOdds")!;
        var runType=game.GetType("MegaCrit.Sts2.Core.Runs.IRunState")!;
        var unlockType=game.GetType("MegaCrit.Sts2.Core.Unlocks.UnlockState")!;
        var idType=game.GetType("MegaCrit.Sts2.Core.Models.ModelId")!;
        var modelType=game.GetType("MegaCrit.Sts2.Core.Models.AbstractModel")!;
        var roomType=game.GetType("MegaCrit.Sts2.Core.Rooms.RoomType")!;
        var mapType=game.GetType("MegaCrit.Sts2.Core.Map.MapPointType")!;
        var historyType=game.GetTypes().Single(t=>t.Name=="MapPointHistoryEntry");
        object History(int count)
        {
            var inner=Array.CreateInstance(historyType,count);
            for(int i=0;i<count;i++)
            {
                var entry=RuntimeHelpers.GetUninitializedObject(historyType);
                historyType.GetProperty("MapPointType")!.SetValue(entry,Enum.Parse(mapType,"Unknown"));inner.SetValue(entry,i);
            }
            var outer=Array.CreateInstance(typeof(IReadOnlyList<>).MakeGenericType(historyType),1);outer.SetValue(inner,0);return outer;
        }
        var state=(UnknownRunProxy)DispatchProxy.Create(runType,typeof(UnknownRunProxy));
        state.EmptyHooks=Array.CreateInstance(modelType,0);state.History=History(0);
        object Unlock(int runs)=>unlockType.GetConstructors().Single(c=>c.GetParameters() is {Length:>=3} p && p[2].ParameterType==typeof(int))
            .Invoke(BindingFlags.OptionalParamBinding,null,[Array.Empty<string>(),Array.CreateInstance(idType,0),runs,Type.Missing],null);
        object Blacklist(bool blocked){var list=Array.CreateInstance(roomType,blocked?1:0);if(blocked)list.SetValue(Enum.Parse(roomType,"Shop"),0);return list;}
        var roll=odds.GetMethod("Roll")!;var reset=odds.GetMethod("ResetToBase")!;
        for(ulong seed=0;seed<32;seed++)
        {
            var real=Activator.CreateInstance(odds,[Activator.CreateInstance(random,[seed,"unknown_map_point"])!])!;
            var actual=new UnknownRoomState(seed);state.Unlocks=Unlock(1);
            for(int act=0;act<3;act++)
            {
                reset.Invoke(real,null);actual.EnterAct(act);
                for(int turn=0;turn<40;turn++)
                {
                    bool blocked=turn%3==1;
                    string expected=roll.Invoke(real,[Blacklist(blocked),state])!.ToString()!;
                    string got=actual.Roll(blocked)?.ToString()??"Event";
                    if(got!=expected)throw new Exception($"Unknown outcome drift {seed}/{act}/{turn}: {got}/{expected}");
                    foreach(var pair in new[]{("MonsterOdds",actual.Monster),("EliteOdds",actual.Elite),("TreasureOdds",actual.Treasure),("ShopOdds",actual.Shop)})
                        if(BitConverter.SingleToInt32Bits(pair.Item2)!=BitConverter.SingleToInt32Bits((float)odds.GetProperty(pair.Item1)!.GetValue(real)!))
                            throw new Exception("Unknown odds drift: "+pair.Item1);
                }
            }
        }
        Check(true,"3,840 unknown outcomes and all pity counters match actual game Roll across act resets and shop blacklists");
        // The same comparison with the game's own Juzu Bracelet listening, picked up after four rooms.
        var bracelets=Array.CreateInstance(modelType,1);
        bracelets.SetValue(RuntimeHelpers.GetUninitializedObject(game.GetTypes().Single(t=>t.Name=="JuzuBracelet")),0);
        var none=state.EmptyHooks;int treasures=0;
        for(ulong seed=0;seed<200;seed++)
        {
            var real=Activator.CreateInstance(odds,[Activator.CreateInstance(random,[seed,"unknown_map_point"])!])!;
            var actual=new UnknownRoomState(seed);actual.EnterAct(0);
            for(int turn=0;turn<30;turn++)
            {
                bool juzu=turn>=4,blocked=turn%3==1;state.EmptyHooks=juzu?bracelets:none;
                string expected=roll.Invoke(real,[Blacklist(blocked),state])!.ToString()!;
                string got=actual.Roll(blocked,false,juzu)?.ToString()??"Event";
                if(got!=expected || juzu&&got=="Monster")throw new Exception($"Juzu outcome drift {seed}/{turn}: {got}/{expected}");
                if(got=="Treasure")treasures++;
            }
        }
        state.EmptyHooks=none;
        Check(treasures>100,"6,000 unknown outcomes match the actual game Roll before and after picking up Juzu Bracelet");
        var tutorial=new UnknownRoomState(91);tutorial.EnterAct(0);state.Unlocks=Unlock(0);
        var realTutorial=Activator.CreateInstance(odds,[Activator.CreateInstance(random,[91UL,"unknown_map_point"])!])!;
        for(int turn=0;turn<6;turn++)
        {
            state.History=History(turn);
            Check((tutorial.Roll(false,true)?.ToString()??"Event")==roll.Invoke(realTutorial,[Blacklist(false),state])!.ToString(),
                "First-profile-run tutorial sequence: "+turn);
        }
        var cloned=tutorial.Clone();string before=tutorial.Key;cloned.Roll(false);
        Check(tutorial.Key==before && cloned.Key!=before,"Unknown RNG and pity branches clone independently");
        var shop=new MapPoint(0,2){PointType=MapPointType.Shop};var fight=new MapPoint(1,2){PointType=MapPointType.Monster};
        Check(UnknownRoomState.ShopBlocked(false,[shop]) && UnknownRoomState.ShopBlocked(true,[fight])
            && !UnknownRoomState.ShopBlocked(false,[shop,fight]) && !UnknownRoomState.ShopBlocked(false,[]),
            "Shop blacklist handles prior shop, all-shop children, mixed children and empty children");
        RouteComponents();
    }

    public static void RouteComponents()
    {
        void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
        var basis=new SearchCriteria{Context=new NeowContext{Rules=Branch.Rules,PlayerCount=1},Characters=[Character.Ironclad],
            RunSearchThroughAct=1,RunSearchMaxStates=250000,RunSearchUnknownRooms=true,RunItems=[new("card","feed",0)]};
        bool found=false;
        for(ulong index=0;index<96 && !found;index++)
        {
            ulong seed=SeedCodec.RunSeedFromIndex(index);var hit=RunSearch.Find(seed,basis);
            if(hit is null || !hit.Route.Any(s=>s.FromUnknown))continue;
            var generated=RunGenerator.GenerateRun(Branch.Rules, seed,basis.Unlocks,false,basis.Characters);
            var map=ActMap.Generate(Branch.Rules, seed,0,generated.Acts[0].Act,false,0,false);var previous=map.StartingMapPoint;
            var replay=new RouteRewardState(seed,basis,hit.PriorDraws);
            foreach(var step in hit.Route)
            {
                previous=previous.Children.Single(p=>p.Coord.Row==step.Row&&p.Coord.Col+1==step.Column);
                Check(step.FromUnknown==(previous.PointType==MapPointType.Unknown),"Witness preserves the original map-room identity");
                var room=replay.Visit(previous,0);Check(room.ToString()==step.Room,"Witness replay resolves the same actual room");
                if(room==MapPointType.Treasure)replay=ChestOwnershipRegression.FollowWitness(replay,hit,step.Act,step.Row,step.Column);
            }
            Check(replay.Occurrences.Any(o=>o.Item=="feed"),"Unknown-room route reproduces its requested acquisition");
            Check(hit.Instructions.Any(x=>x.Contains("the ? room resolves to")),"Unknown outcome is explicit in reproduction instructions");
            Directory.CreateDirectory(TestStorage.Root);
            File.WriteAllText(Path.Combine(TestStorage.Root,"unknown-route.json"),System.Text.Json.JsonSerializer.Serialize(hit,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
            Console.WriteLine("Unknown route fixture: "+SeedCodec.FromIndex(index));found=true;
        }
        Check(found,"Finds a connected acquisition route through a predicted non-event ? room");
        Console.WriteLine($"Embedded {Branch.Rules.Version} connected unknown route; no installed-game comparison.");
    }
}
