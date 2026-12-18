using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Install;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;
using Sts2.SeedFinder.Web;


if (args.Contains("--beta")) Branch.Rules = GameRules.Beta;
Console.WriteLine($"Branch: {Branch.Rules}");
if (args.Contains("--handover")) { HandoverRegression.Run(); return; }
if (args.Contains("--warm")) { WarmUpTiming.Run(args); return; }
if (args.Contains("--startup")) { StartupBench.Run(); return; }
if (args.Contains("--bench")) { SpeedBench.Run(args); return; }
if (args.Contains("--pause")) { PauseRegression.Run(); return; }
if (args.Contains("--ceiling")) { CeilingBench.Run(); return; }
if (args.Contains("--quick")) { QuickRegression.Run(); return; }
if (args.Contains("--gpu")) { GpuRegression.Run(); return; }
if (args.Contains("--chest-total")) { ChestTotalRegression.Run(args); return; }
if (args.Contains("--route-goals")) { RouteGoalRegression.Run(args); return; }
if (args.Contains("--chest-streak")) { ChestStreakRegression.Run(); return; }
if (args.Contains("--odds-sample")) { OddsSampleRegression.Run(); return; }
if (args.Contains("--odds-speed")) { OddsSampleRegression.Speed(args); return; }
if (args.Contains("--odds")) { PredictorRegression.Run(); return; }
if (args.Contains("--planning")) { PlanningRegression.Run(); return; }
if (args.Contains("--copies")) { CopyRegression.Run(); return; }
if (args.Contains("--favorites")) { FavoriteRegression.Run(); return; }
if (args.Contains("--run-search")) { RunSearchRegression.Run(); return; }
if (args.Contains("--reward-state")) { RewardStateRegression.Run(); return; }
if (args.Contains("--routes")) { RouteIntegrationRegression.Run(); return; }
if (args.Contains("--gold-budget")) { GoldBudgetRegression.Run(); return; }
if (args.Contains("--gold-components")) { GoldBudgetRegression.Run(compareGame:false); return; }
if (args.Contains("--deck-state")) { DeckStateRegression.Run(); return; }
if (args.Contains("--draft-deck")) { DraftDeckRegression.Run(); return; }
if (args.Contains("--unknown-rooms")) { UnknownRoomRegression.Run(); return; }
if (args.Contains("--unknown-components")) { UnknownRoomRegression.RouteComponents(); return; }
if (args.Contains("--chest-owners")) { ChestOwnershipRegression.Run(); return; }

void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
HashSet<string> Hits(SearchCriteria c, ulong count) => SeedSearcher.Search(c, 0, count, int.MaxValue).Select(h => h.Seed).ToHashSet();
var random = new Random(20261007);
for (int i = 0; i < 20000; i++)
{
    ulong index = (ulong)random.NextInt64();
    if (SeedCodec.RunSeedFromIndex(index) != SeedCodec.RunSeed(SeedCodec.FromIndex(index))) throw new Exception("Direct seed hash mismatch");
}
Check(true, "direct hash: 20,000 indices including indices above JS safe integer range");
var commons = CardCatalog.Offerable(Branch.Rules, Character.Ironclad, null, false).Where(c => c.Rarity == CardRarity.Common).Take(5).Select(c => c.TypeName).ToArray();
var basis = new SearchCriteria { Context = new NeowContext { Rules=Branch.Rules,PlayerCount = 1 }, Characters = [Character.Ironclad] };
foreach (var mode in new[] { CardMatchMode.All, CardMatchMode.Any })
{
    var c = basis with { CardOrder = CardOrder.Unordered, CardMatch = mode, Cards = commons.Select(card => new CardCriterion(0, card)).ToArray() };
    var expected = new HashSet<string>();
    for (ulong i = 0; i < 10000; i++)
    {
        string seed = SeedCodec.FromIndex(i);
        var offered = CardRewardGenerator.Hallway(Branch.Rules, SeedCodec.RunSeed(seed), 0, Character.Ironclad, 3, isMultiplayer:false)
            .Fights.SelectMany(f => f.Cards).Select(card => card.TypeName).ToHashSet();
        if (mode == CardMatchMode.All ? commons.All(offered.Contains) : commons.Any(offered.Contains)) expected.Add(seed);
    }
    Check(Hits(c,10000).SetEquals(expected), "unordered " + mode + " vs display generator, 10,000 seeds / five cards");
}

// Independent game-RNG oracle for the starting payloads: pool filtering is checked separately
// by the existing Oracle. This deliberately uses LINQ blacklist filtering instead of pool indices.
var dll = GameInstall.AssemblyPath(GameInstall.Find()) ?? throw new Exception("Game required for modifier oracle");
AssemblyLoadContext.Default.Resolving += (context,name) => {
    string p = Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");
    return File.Exists(p) ? context.LoadFromAssemblyPath(p) : null;
};
var game = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
var rngType = game.GetType("MegaCrit.Sts2.Core.Random.Rng",true)!;
var nextFloat = rngType.GetMethod("NextFloat",[typeof(float),typeof(float)])!;
var nextInt = rngType.GetMethod("NextInt",[typeof(int),typeof(int)])!;
foreach (var modifier in new[] { RunModifier.Draft, RunModifier.Insanity })
foreach (var character in Branch.Rules.Characters)
foreach (bool multiplayer in new[] { false, true })
foreach (int ascension in new[] { 0, 7 })
for (ulong i = 0; i < 40; i++)
{
    ulong seed = SeedCodec.RunSeedFromIndex(i * 7919);
    const int slot = 1, prior = 1;
    var rng = Activator.CreateInstance(rngType, [unchecked(seed + slot), "rewards"])!;
    float Float() => (float)nextFloat.Invoke(rng,[0f,1f])!;
    int Int(int count) => (int)nextInt.Invoke(rng,[0,count])!;
    Float();
    var pool = StartingDeckGenerator.Pool(Branch.Rules, modifier,character,isMultiplayer:multiplayer);
    var wanted = new List<string>(); var taken = new HashSet<string>();
    for (int card = 0; card < 30; card++)
    {
        CardEntry[] options;
        if (modifier == RunModifier.Insanity) options = pool;
        else
        {
            if (card % 3 == 0) taken.Clear();
            float r = Float(), rare = ascension >= 7 ? .0149f : .03f;
            var rarity = r < rare ? CardRarity.Rare : r < rare+.37f ? CardRarity.Uncommon : CardRarity.Common;
            options = pool.Where(p => p.Rarity == rarity && !taken.Contains(p.TypeName)).ToArray();
        }
        var picked = options[Int(options.Length)].TypeName; wanted.Add(picked); taken.Add(picked);
    }
    var actual = StartingDeckGenerator.Generate(Branch.Rules, seed,slot,character,modifier,ascension,isMultiplayer:multiplayer,priorDraws:prior)
        .SelectMany(x=>x).Select(x=>x.TypeName);
    if (!actual.SequenceEqual(wanted)) throw new Exception($"Modifier mismatch {modifier}/{character}/{i}");
}
Check(true,"Draft and Insanity vs game RNG: five characters, solo/co-op, A0/A7, prior draw");

var draftCards = Enumerable.Repeat(99, 30).ToArray();
draftCards[0] = 1; draftCards[1] = 2;
Check(!StartingCardPlan.MatchesCards(draftCards, [1, 2], true, CardMatchMode.All), "Draft rejects two required cards available only in the same round");
draftCards[3] = 1;
Check(StartingCardPlan.MatchesCards(draftCards, [1, 2], true, CardMatchMode.All), "Draft rearranges picks across rounds to collect both");
Check(StartingCardPlan.MatchesCards(draftCards, [2, 3], true, CardMatchMode.Any), "Draft ANY accepts an offered alternative");

var exact = basis with { Cards = commons.Take(2).Select(card => new CardCriterion(0,card)).ToArray() };
Environment.SetEnvironmentVariable("STS2_GPU","off");
using var planner = GpuSearchPlanner.Create();
string dir = Path.Combine(TestStorage.Root, "sts2-search-test-" + Guid.NewGuid().ToString("N"));
using var ui = JsonDocument.Parse("{\"players\":1}");
var history = new SearchHistory(dir,planner,"test");
string id = history.Create(exact,ui.RootElement,"pause test",0,2_000_000,10000);
Thread.Sleep(15); history.Pause(id);
void Wait(SearchHistory h) {
    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (h.Read(id).Status is "running" or "stopping") { if(DateTime.UtcNow>deadline)throw new Exception("Search timeout"); Thread.Sleep(10); }
    if(h.Read(id).Error is {} error)throw new Exception(error);
    Thread.Sleep(10);
}
Wait(history);
var paused = history.Read(id);
Check(paused.Next < paused.End,"pause stops before range exhaustion");
var restored = new SearchHistory(dir,planner,"test");
Check(restored.Read(id).Next == paused.Next && restored.Read(id).Seeds.SequenceEqual(paused.Seeds),"disk reload preserves cursor and matches");
do { restored.Resume(id); Wait(restored); } while (restored.Read(id).Next < restored.Read(id).End);
var final = restored.Read(id);
Check(final.Seeds.Length == final.Seeds.Distinct().Count(),"resume produces no duplicate seeds");
Check(final.Seeds.ToHashSet().SetEquals(Hits(exact,2_000_000)),"paused/reloaded/resumed search equals uninterrupted two-million-seed search");
Console.WriteLine("ALL FEATURE CHECKS PASSED. Test checkpoint directory: " + dir);
