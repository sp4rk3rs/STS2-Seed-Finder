using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Map;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;

namespace Sts2.SeedFinder.Core;

/// <summary>
/// A card, relic or potion to obtain, without assigning its source. Slot -1 means any player.
/// <paramref name="ByFloor"/> is the last floor it may turn up on, counted through the whole run the
/// way the game's floor counter does; 0 sets no limit. A potion may be <see cref="AnyPotion"/>.
/// </summary>
public sealed record RunItemCriterion(string Kind, string Item, int Slot = -1, int ByFloor = 0)
{
    public const string AnyPotion = "any";
    /// <summary>Whether this is the item asked for, its floor aside.</summary>
    public bool Is(string kind, string item, int slot) => Kind == kind && (Item == item || kind == "potion" && Item == AnyPotion)
        && (Slot < 0 || Slot == slot);
}
public sealed record RunItemSource(string Kind, string Item, string Name, string[] Sources);
public sealed record RunOccurrence(string Kind, string Item, int Slot, string Source, int Act,
    int Row, int Column, string Instruction, string? Condition = null, int? GoldCost = null,bool Upgraded=false);
public sealed record RunRouteStep(int Act, int Row, int Column, string Room,bool FromUnknown=false);
public sealed record RunSearchWitness(RunOccurrence[] Matches, RunRouteStep[] Route,
    string[] Instructions, string[] Coverage, int[] PriorDraws, RunGoldBudget[]? GoldBudget = null,RunDeckCheck[]? DeckChecks=null,
    RunRelicRule[]? RelicRules=null)
{
    /// <summary>What each player takes at Neow on this route, where the route says.</summary>
    internal IReadOnlyDictionary<int,string>? NeowPicks { get; init; }
    internal string? Pick(int slot) => NeowPicks?.GetValueOrDefault(slot);
}

/// <summary>
/// A deliberately explicit coverage boundary. Unsupported event and inventory effects must never
/// be presented as a verified negative for every possible way of playing the seed.
/// </summary>
public static class RunSearch
{
    public static readonly string[] Coverage =
    [
        "Neow relics and cards from Arcane Scroll, Hefty Tablet, Massive Scroll, Lead Paperweight, Lost Coffer and Scroll Boxes; Ancient relic offers with deck conditions.",
        "Normal, elite and boss card rewards, elite relics, full shop cards and relics, and chests through the selected act. Enable non-event ? rooms to include predicted fights, shops and treasure with tracked odds and shop blacklists. Event outcomes are excluded. The final act's bosses give no ordinary reward set.",
        "Shared-bag removals caused by elite rewards and merchant stock are carried forward. Ten audited combat-only elite relics may be taken or skipped when marked Optional. Those same relics can be claimed from chests with concrete ownership and bag-state branches; follow the exact chest take/skip rules. Other unrelated relics are skipped; rest sites are used only to rest.",
        "Draft, Insanity and Specialized starting cards when their modifier is enabled.",
        "Potions dropped by normal, elite and boss fights: whether one drops and which. Potions sold in shops, given by relics or events, or forced by White Beast Statue are not searched. Two potion rows need two separate drops.",
        "A floor limit counts floors through the whole run, as the game does: Neow is floor 1, and an item counts only if it can be had on or before that floor.",
        "Later-act routes require the specified neutral Ancient picks and deck conditions. Passive target chest ownership and unclaimed-relic shuffles are carried forward.",
        "Shop acquisitions require a checked gold budget: starting gold, supported Neow effects, required Old Coin acquisitions (including automatically selected funding), combat gold at the selected ascension, and earlier purchases. Old Coin pays only its actual recipient at acquisition. Collect every combat gold reward, defeat enemies before they escape, and make no unlisted purchases or gold-generating actions.",
        "Ancient deck predicates are checked for Standard, Draft, Insanity and Specialized under the concrete Neow/Draft and required card choices. Not yet covered: event outcomes or their HP/inventory eligibility, Kaleidoscope's cards, capsule/Bones payloads, rerolls/restocking, exhausted-deque refresh, broad relic effects or combat survival. A miss applies only to these covered sources and policies."
    ];

    /// <summary>Other modifiers' effects on rooms, rewards or gold are not modelled along a route.</summary>
    internal static bool SupportsModifier(RunModifier modifier) =>
        modifier is RunModifier.Specialized or RunModifier.Draft or RunModifier.Insanity;

    private static RunItemSource[] BuildRelics(GameRules rules)
    {
        var entries = new List<(string Slug, string Name, string Source)>();
        foreach (var r in NeowRelics.Curses.Concat(NeowRelics.Positives).Concat(NeowRelics.CoinFlips))
            entries.Add((r.Slug, r.Name, "Neow"));
        foreach (var a in Enum.GetValues<Ancient>())
        foreach (var r in AncientOffers.AllRelics(a))
            entries.Add((AncientOffers.Slug(r), AncientOffers.Display(r), a.ToString()));
        foreach (var r in ShopRelics.All(rules)) entries.Add((r.Slug, ShopRelics.Display(r.Slug), "Third shop slot"));
        foreach (var r in ChestRelics.All(rules)) entries.Add((r.Slug, ChestRelics.Display(r.Slug), "Chest"));
        foreach (var r in rules.Relics.SharedRelics.Concat(rules.Characters.SelectMany(rules.Relics.RelicsFor))
                     .Where(r => r.Rarity is "Common" or "Uncommon" or "Rare"))
        {
            entries.Add((r.Slug, ShopRelics.TitleCase(r.Slug), "Elite combat"));
            if(RunRelicMetadata.Find(rules,r.Slug)?.ShopAllowed==true)
                entries.Add((r.Slug, ShopRelics.TitleCase(r.Slug), "Shop"));
        }
        return entries.GroupBy(e => e.Slug).Select(g => new RunItemSource("relic", g.Key,
            g.First().Name, g.Select(e => e.Source).Distinct().ToArray())).OrderBy(e => e.Name).ToArray();
    }

    private static readonly Lazy<RunItemSource[]> MainRelics = new(() => BuildRelics(GameRules.Main));
    private static readonly Lazy<RunItemSource[]> BetaRelics = new(() => BuildRelics(GameRules.Beta));
    public static IReadOnlyList<RunItemSource> RelicCatalog(GameRules rules) =>
        (rules.Branch == GameBranch.Main ? MainRelics : BetaRelics).Value;

    /// <summary>The last floor a run can have: the final boss at ascension 10, or 0 for "no limit".</summary>
    public const int LastFloor=49;

    /// <summary>
    /// Floors finished before an act begins. Each act runs from its Ancient on row 0 to its boss one row
    /// past the rooms the act defines, so a room's floor is this plus its row plus one.
    /// </summary>
    internal static int FloorsBefore(IEnumerable<ActDefinition> acts,int act,bool multiplayer)=>
        acts.Take(act).Sum(a=>a.GetNumberOfRooms(multiplayer)+2);

    /// <summary>Neow relics whose effects leave every later covered prediction as it is.</summary>
    internal static bool SafeNeow(GameRules rules,string slug) => slug is not ("small_capsule" or "large_capsule" or "neows_bones")
        && RunRelicMetadata.Find(rules,slug)?.HasPersistentRewardChanges==false;

    public static void Validate(SearchCriteria c)
    {
        if (c.RunItems.Count == 0) return;
        if(c.Modifiers.Any(modifier=>!SupportsModifier(modifier)))
            throw new ArgumentException("Run-source routes currently support only Draft, Insanity and Specialized modifiers. Other modifier effects on rooms, rewards or gold are not modelled.");
        if(c.RunSearchThroughAct is <1 or >3) throw new ArgumentException("Run search must end at Act 1, 2 or 3.");
        if(c.RunSearchMaxStates is <100 or >1000000) throw new ArgumentException("Choose a route/choice-state limit between 100 and 1,000,000 per seed.");
        if(c.ExtraChestPicks>0) throw new ArgumentException("Run-source routes currently start at a new run. Remove the extra-chest offset to search a reproducible route.");
        if (c.RunItems.Count > 12) throw new ArgumentException("Run-source search supports at most 12 requirements per query.");
        foreach (var want in c.RunItems)
        {
            if (want.Slot < -1 || want.Slot >= c.PlayerCount)
                throw new ArgumentException("Run-source player must be 'any' or a player in this lobby.");
            if (want.ByFloor is < 0 or > LastFloor) throw new ArgumentException($"A floor limit must be between 1 and {LastFloor}.");
            if (want.Kind == "relic")
            {
                if (!RelicCatalog(c.Rules).Any(r => r.Item == want.Item))
                    throw new ArgumentException($"Relic '{want.Item}' has no implemented run-source predictor yet.");
            }
            else if (want.Kind == "card")
            {
                var slots = want.Slot < 0 ? Enumerable.Range(0, c.PlayerCount) : [want.Slot];
                if (!slots.Any(s => RunCardMetadata.For(c.Rules,c.Characters[s].ToString(),c.UnlocksFor(s),c.IsMultiplayer)
                    .Concat(RunCardMetadata.For(c.Rules,"Colorless",c.UnlocksFor(s),c.IsMultiplayer)).Any(card => card.Slug == want.Item)))
                    throw new ArgumentException($"Card '{want.Item}' is not in the selected player's unlocked card pool.");
                if (c.ModifierRewardDraws() is null)
                    throw new ArgumentException("Run-source cards cannot be predicted after a modifier with an unknown reward draw count.");
            }
            else if (want.Kind == "potion")
            {
                var slots = want.Slot < 0 ? Enumerable.Range(0, c.PlayerCount) : [want.Slot];
                if (want.Item != RunItemCriterion.AnyPotion
                    && !slots.Any(s => RunPotionMetadata.For(c.Rules,c.Characters[s],c.UnlocksFor(s)).Any(p => p.Slug == want.Item)))
                    throw new ArgumentException($"Potion '{want.Item}' cannot drop for the selected player. It may belong to another character or still be locked.");
                if (c.ModifierRewardDraws() is null)
                    throw new ArgumentException("Potion drops cannot be predicted after a modifier with an unknown reward draw count.");
            }
            else throw new ArgumentException("Run-source item kind must be 'card', 'relic' or 'potion'.");
        }
    }

    private sealed record Candidate(RunOccurrence Occurrence, KeyValuePair<string, string>[] Choices);
    private sealed record RoutePoint(int Act, MapPoint Point,bool FromUnknown=false);
    /// <summary>A route so far. Branches share their beginning, and it is only written out to be checked.</summary>
    private sealed record PathNode(RoutePoint Step,PathNode? Previous)
    {
        public List<RoutePoint> ToList()
        {
            var steps=new List<RoutePoint>();
            for(PathNode? node=this;node is not null;node=node.Previous) steps.Add(node.Step);
            steps.Reverse(); return steps;
        }
    }

    /// <summary>The most shops any way on from each room could meet, not counting the room itself.</summary>
    private static Dictionary<MapPoint,int> ShopsAhead(ActMap map,bool unknownRooms)
    {
        var ahead=new Dictionary<MapPoint,int>();
        int From(MapPoint point)
        {
            if(ahead.TryGetValue(point,out int known)) return known;
            int best=0;
            foreach(var child in point.Children)
            {
                if(child.PointType==MapPointType.Unknown && !unknownRooms) continue;
                best=Math.Max(best,From(child)+(child.PointType==MapPointType.Shop || child.PointType==MapPointType.Unknown ? 1 : 0));
            }
            return ahead[point]=best;
        }
        From(map.StartingMapPoint);
        return ahead;
    }

    /// <summary>
    /// Returns a common witness, not a union of independently possible paths. State merging is
    /// safe here because supported offers depend only on safe fight count, shop visit count and
    /// whether the first chest was reached with its shared bag untouched.
    /// </summary>
    public static RunSearchWitness? Find(ulong seed, SearchCriteria c, GeneratedRun? generated = null, CancellationToken cancellationToken = default)
        => Find(seed,c,generated,cancellationToken,null);
    /// <summary>Whether a route has to reach totals as well as items.</summary>
    private static bool Goals(SearchCriteria c)=>RouteGoals.Wanted(c);
    /// <param name="then">
    /// When given, a route that gets the items is only accepted if this accepts the rest of the run
    /// from the room that completed them, and its answer is returned.
    /// </param>
    internal static RunSearchWitness? Find(ulong seed, SearchCriteria c, GeneratedRun? generated, CancellationToken cancellationToken,
        Func<RunSearchWitness,int,MapPoint,RouteRewardState,RunSearchWitness?>? then)
    {
        if (c.RunItems.Count == 0) return null;
        if(c.Modifiers.Any(modifier=>!SupportsModifier(modifier)))
            throw new ArgumentException("This modifier's route/reward/gold effects are not modelled by run-source search.");
        var run = generated is { ShopRelics: not null, Chests: not null } ready ? ready
            : RunGenerator.GenerateRun(c.Rules, seed, c.Unlocks, c.IsMultiplayer, c.Characters,
                ascension: c.Ascension, withShopRelics: true, playerUnlocks: c.PlayerUnlocks,
                withChestRelics: true, extraChestPicksBefore: c.ExtraChestPicks,
                removePandorasBox: RunModifiers.RemovesPandorasBox(c.Modifiers));
        var globals = new List<Candidate>();
        var baseChoices = new Dictionary<string, string>();
        var priors = NeowRunPayload.PriorDraws(seed,c);
        foreach (var p in c.NeowPicks)
            baseChoices[$"neow:{p.Slot}"] = p.RelicSlug;
        foreach (var n in c.NeowCriteria)
        {
            var slots = n.ResolveSlots(c.PlayerCount);
            foreach (var slot in slots)
                if (n.HasPayload) baseChoices[$"neow:{slot}"] = n.Relic.Slug;
        }

        bool Wanted(string kind, string item, int slot) => c.RunItems.Any(w => w.Is(kind,item,slot));
        bool limited=c.RunItems.Any(w=>w.ByFloor>0);
        var floorsBefore=Enumerable.Range(0,3).Select(act=>limited?FloorsBefore(run.Acts.Select(a=>a.Act),act,c.IsMultiplayer):0).ToArray();
        int Floor(int act,int row)=>floorsBefore[act-1]+row+1;
        bool Satisfies(RunItemCriterion w,RunOccurrence o)=>w.Is(o.Kind,o.Item,o.Slot) && (w.ByFloor==0 || Floor(o.Act,o.Row)<=w.ByFloor);
        void Add(List<Candidate> to, string kind, string item, int slot, string source, int act,
            int row, int col, string instruction, string? condition = null,
            params (string Key, string Value)[] choices)
        {
            if (!Wanted(kind, item, slot)) return;
            to.Add(new(new(kind, item, slot, source, act, row, col, instruction, condition),
                choices.Select(k => KeyValuePair.Create(k.Key, k.Value)).ToArray()));
        }

        var offers = c.Modifiers.Count > 0 ? [] : NeowGenerator.PredictAllOffers(seed, c.Context);
        foreach(var pick in baseChoices.Where(p=>p.Key.StartsWith("neow:")))
        {
            int slot=int.Parse(pick.Key[5..]);
            if(slot>=offers.Length || !new[]{offers[slot].Curse,offers[slot].Positive1,offers[slot].Positive2}.Any(r=>r.Slug==pick.Value)) return null;
        }
        bool SafeNeow(string slug) => RunSearch.SafeNeow(c.Rules,slug);
        for (int slot = 0; slot < offers.Length; slot++)
        {
            var o = offers[slot];
            foreach (var r in new[] { o.Curse, o.Positive1, o.Positive2 }.DistinctBy(r => r.Slug))
            {
                string key = $"neow:{slot}";
                var payload=NeowRunPayload.Supports(r.Slug) ? NeowRunPayload.Generate(c.Rules,seed,slot,c.Characters[slot],r.Slug,
                    c.UnlocksFor(slot),c.IsMultiplayer,c.Ascension) : null;
                int cost = payload?.Draws ?? CardRewardGenerator.NeowRewardDrawCost(r.Slug, c.Characters[slot]);
                Add(globals, "relic", r.Slug, slot, "Neow", 1, 0, 4,
                    $"P{slot + 1}: take {r.Name} from Neow" + (r == o.Curse ? " and accept its curse." : "."),
                    null, (key, r.Slug), ($"prior:{slot}", cost.ToString()));
                if (payload is null) continue;
                foreach (var card in payload.Cards)
                    Add(globals, "card", card.Slug, slot, $"Neow / {r.Name}", 1, 0, 4,
                        $"P{slot + 1}: take {r.Name} from Neow"+(card.ChoiceInstruction is null?$" to receive {card.Name}.":$", then {card.ChoiceInstruction}."),
                        null, [(key, r.Slug), ($"prior:{slot}", cost.ToString()),
                            .. card.ChoiceKey is null ? Array.Empty<(string,string)>() : new[]{(card.ChoiceKey,card.ChoiceValue!)}]);
            }
        }

        for (int act = 1; act < Math.Min(run.Acts.Count,c.RunSearchThroughAct); act++)
        {
            if (!AncientOffers.TryParse(run.Acts[act].Ancient, out var ancient)) continue;
            for (int slot = 0; slot < c.PlayerCount; slot++)
            {
                // Enumerate possible offers here; actual deck predicates are checked
                // against the selected run choices when the route is resolved.
                var baselineContext=new AncientContext { Rules = c.Rules, ActIndex = act, DeckClearedByModifier = RunModifiers.RemovesPandorasBox(c.Modifiers) };
                foreach (var branch in AncientOffers.ExactBranches(ancient, seed, slot,baselineContext))
                foreach (var relic in branch.Offer.Options)
                {
                Add(globals, "relic", AncientOffers.Slug(relic), slot, ancient.ToString(), act + 1, 0, 4,
                    $"Reach Act {act + 1}; P{slot + 1}: choose {AncientOffers.Display(relic)} from {ancient}.",
                    branch.Condition == "always" ? null : branch.Condition,
                    ($"ancient:{act}:{slot}", relic),($"ancient-context:{act}:{slot}",branch.Condition));
                }
            }
        }

        for (int slot = 0; slot < c.PlayerCount; slot++)
        foreach (var mod in c.Modifiers.Where(m => m is RunModifier.Draft or RunModifier.Insanity or RunModifier.Specialized))
        {
            var prior = RunModifiers.PriorRewardDraws(mod, c.Modifiers);
            if (prior is null) continue;
            if (mod == RunModifier.Specialized)
            {
                var card = SpecializedPayload.Predict(c.Rules,seed, slot, c.Characters[slot], c.UnlocksFor(slot), c.IsMultiplayer, prior.Value);
                if (card is { } value) Add(globals, "card", CardCatalog.Slug(value.TypeName), slot, "Specialized", 1, 0, 4,
                    $"P{slot + 1}: Specialized supplies {CardCatalog.Display(value.TypeName)} in the starting deck.");
                continue;
            }
            var rounds = StartingDeckGenerator.Generate(c.Rules,seed, slot, c.Characters[slot], mod, c.Ascension,
                c.UnlocksFor(slot), c.IsMultiplayer, prior.Value);
            for (int round = 0; round < rounds.Length; round++)
            foreach (var card in rounds[round])
                Add(globals, "card", CardCatalog.Slug(card.TypeName), slot, mod.ToString(), 1, 0, 4,
                    mod == RunModifier.Draft
                        ? $"P{slot + 1}: choose {CardCatalog.Display(card.TypeName)} in Draft round {round + 1}."
                        : $"P{slot + 1}: Insanity puts {CardCatalog.Display(card.TypeName)} in the starting deck.", null,
                    mod == RunModifier.Draft ? [($"draft:{slot}:{round}", CardCatalog.Slug(card.TypeName))] : []);
        }

        var deckPlanCache=new Dictionary<string,DeckPlan[]>();
        int states=0;
        void CountState()
        {
            if(++states>c.RunSearchMaxStates)
                throw new ArgumentException($"A seed exceeded the {c.RunSearchMaxStates:N0} route/choice-state limit. No unchecked routes or choices were marked as misses. Narrow the scope or increase the state limit.");
        }
        RunSearchWitness? Resolve(List<Candidate> local, List<RoutePoint> path,IReadOnlyList<RunGoldIncome> income,
            IReadOnlyList<KeyValuePair<string,string>>? routeChoices=null,IReadOnlyList<RunRelicRule>? relicRules=null)
        {
            // An offered Ancient relic is acquired only after reaching that Ancient on
            // this route. Upfront offer prediction alone is not an acquisition witness.
            var all = globals.Where(x => x.Occurrence.Act == 1 || path.Any(p =>
                p.Act == x.Occurrence.Act && p.Point.PointType == MapPointType.Ancient))
                .Concat(local).ToArray();
            var options = c.RunItems.Select(w => all.Where(x => Satisfies(w,x.Occurrence)).ToArray())
                .OrderBy(a => a.Length).ToArray();
            if (options.Any(a => a.Length == 0)) return null;
            var chosen = new List<Candidate>();
            var choices = new Dictionary<string, string>(baseChoices);
            foreach(var pair in routeChoices ?? [])
            {
                if(choices.TryGetValue(pair.Key,out var existing) && existing!=pair.Value) return null;
                choices[pair.Key]=pair.Value;
            }
            RunGoldBudget[] budget=[];
            var deckChecks=new List<RunDeckCheck>();
            Dictionary<int,string> EffectiveNeowPicks()
            {
                var picks=new Dictionary<int,string>();
                if(c.Modifiers.Count>0) return picks;
                for(int slot=0;slot<c.PlayerCount;slot++)
                {
                    if(choices.TryGetValue($"neow:{slot}",out var required)) {picks[slot]=required;continue;}
                    int prior=choices.TryGetValue($"prior:{slot}",out var value)?int.Parse(value):priors[slot];
                    var offer=offers[slot];
                    var option=new[]{offer.Curse,offer.Positive1,offer.Positive2}.FirstOrDefault(r=>
                        CardRewardGenerator.NeowRewardDrawCost(r.Slug,c.Characters[slot])==prior && SafeNeow(r.Slug));
                    if(option is not null) picks[slot]=option.Slug;
                }
                return picks;
            }
            List<string>? TransitionInstructions()
            {
                deckChecks.Clear();
                var result=new List<string>();
                bool needsAnyDraft=c.StartingCards.Any(w=>w.Modifier==RunModifier.Draft && w.Slot<0),anyDraftSatisfied=false;
                for(int slot=0;slot<c.PlayerCount;slot++)
                {
                    var acts=path.Where(p=>p.Act>1 && p.Point.PointType==MapPointType.Ancient).Select(p=>p.Act-1).Distinct().ToArray();
                    if(acts.Length==0 && !c.Modifiers.Contains(RunModifier.Draft))continue;
                    List<string>? selectedInstructions=null;List<RunDeckCheck>? selectedChecks=null;
                    bool slotAnyDraft=false;
                    var neowPicks=EffectiveNeowPicks();
                    string planKey=slot+"/"+string.Join(';',neowPicks.OrderBy(x=>x.Key).Select(x=>$"{x.Key}:{x.Value}"))
                        +"/"+string.Join(';',choices.Where(x=>x.Key.StartsWith($"draft:{slot}:") || x.Key.StartsWith($"neow-choice:{slot}:")
                            || x.Key==$"neow-bundle:{slot}").OrderBy(x=>x.Key).Select(x=>$"{x.Key}:{x.Value}"));
                    if(!deckPlanCache.TryGetValue(planKey,out var plans))
                        deckPlanCache[planKey]=plans=RouteDeckState.InitialPlans(seed,c,slot,neowPicks,choices,cancellationToken,CountState).ToArray();
                    foreach(var plan in plans)
                    {
                        var instructions=new List<string>(plan.Instructions.Select(text=>
                            text.Replace($"P{slot+1}: ",$"P{slot+1}: at Neow, ")));var checks=new List<RunDeckCheck>();bool valid=true;
                        foreach(int act in acts)
                        {
                            int combats=path.Count(p=>p.Act<=act && p.Point.PointType is MapPointType.Monster or MapPointType.Elite or MapPointType.Boss);
                            var deck=RouteDeckState.AfterCombats(plan.Cards,combats).Concat(chosen.Select(x=>x.Occurrence)
                                .Where(o=>o.Slot==slot && o.Kind=="card" && o.Act<=act && o.Row>0)
                                .DistinctBy(o=>(o.Act,o.Row,o.Column,o.Source,o.Item))
                                .Select(o=> {var facts=RunDeckMetadata.Find(c.Rules,o.Item);return o.Upgraded?facts with{Keywords=facts.UpgradedKeywords}:facts;})).ToArray();
                            AncientOffers.TryParse(run.Acts[act].Ancient,out var ancient);
                            var context=RouteDeckState.Context(c.Rules,deck,act,RunModifiers.RemovesPandorasBox(c.Modifiers));
                            var offer=AncientOffers.Predict(ancient,seed,slot,context);
                            var branch=AncientOffers.ExactBranches(ancient,seed,slot,context).First(x=>x.Context==context);
                            string? pick=offer.Options.FirstOrDefault(r=>RunRelicMetadata.Find(c.Rules,AncientOffers.Slug(r))?.ChangesBaseRewards==false
                                && (!choices.TryGetValue($"ancient:{act}:{slot}",out var required)||r==required));
                            if(pick is null || choices.TryGetValue($"ancient-context:{act}:{slot}",out var condition)&&condition!=branch.Condition)
                            {valid=false;break;}
                            var check=RouteDeckState.Check(c.Rules,deck,act+1,slot);checks.Add(check);
                            instructions.Add($"At Act {act+1}'s {ancient}, P{slot+1} chooses {AncientOffers.Display(pick)}."
                                +(branch.Condition is "always" or "standard run"?"":$" Required deck condition: {branch.Condition}.")
                                +$" Deck predicates checked: {check.BasicStrikes} basic Strikes, {check.InstinctCards} Instinct, {check.SwiftCards} Swift, {check.GoopyCards} Goopy, {check.RemovableCards} removable; no event pet.");
                        }
                        if(!valid)continue;
                        selectedInstructions=instructions;selectedChecks=checks;slotAnyDraft=plan.DraftAnyMatched;
                        if(!needsAnyDraft || slotAnyDraft)break;
                    }
                    if(selectedInstructions is null)return null;
                    result.AddRange(selectedInstructions);deckChecks.AddRange(selectedChecks!);
                    anyDraftSatisfied|=slotAnyDraft;
                }
                if(needsAnyDraft && !anyDraftSatisfied)return null;
                return result;
            }
            bool Assign(int i)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CountState();
                if (i == options.Length)
                {
                    if(TransitionInstructions() is null) return false;
                    // A base-reward route cannot promise later rewards after taking an
                    // unmodelled reward-changing relic. Try another source or assignment.
                    foreach(var taken in chosen.Where(x=>x.Occurrence.Kind=="relic" && RunRelicMetadata.Find(c.Rules,x.Occurrence.Item)?.ChangesBaseRewards==true
                        && !RouteRelicEffects.Carries(x.Occurrence.Item,x.Occurrence.Source)
                        && !(x.Occurrence.Source=="Neow" && SafeNeow(x.Occurrence.Item))))
                        if(chosen.Any(x=>x.Occurrence.Act>taken.Occurrence.Act
                            || x.Occurrence.Act==taken.Occurrence.Act && x.Occurrence.Row>taken.Occurrence.Row)) return false;
                    if(c.Modifiers.Count==0 && path.Count>0)
                    {
                        foreach(var prior in choices.Where(p=>p.Key.StartsWith("prior:")))
                        {
                            int slot=int.Parse(prior.Key[6..]);
                            if(choices.TryGetValue($"neow:{slot}",out var pick))
                            {
                                if(!SafeNeow(pick)) return false;
                            }
                            else
                            {
                                var offer=offers[slot];
                                if(!new[]{offer.Curse,offer.Positive1,offer.Positive2}.Any(r=>
                                    CardRewardGenerator.NeowRewardDrawCost(r.Slug,c.Characters[slot]).ToString()==prior.Value
                                    && SafeNeow(r.Slug))) return false;
                            }
                        }
                    }
                    // The concrete initial-deck plan above has already satisfied legacy
                    // Draft copy counts jointly with every selected per-round choice.
                    return RouteGoldBudget.TryCheck(c.PlayerCount,
                        path.Select(p=>new RunRouteStep(p.Act,p.Point.Coord.Row,p.Point.Coord.Col+1,p.Point.PointType.ToString())).ToArray(),
                        income,chosen.Select(x=>x.Occurrence),EffectiveNeowPicks(),out budget);
                }
                foreach (var option in options[i])
                {
                    if (option.Choices.Any(k => choices.TryGetValue(k.Key, out var value) && value != k.Value)) continue;
                    // A fight drops one potion, so a second potion row needs a second drop.
                    if (option.Occurrence.Kind=="potion" && chosen.Contains(option)) continue;
                    var added = option.Choices.Where(k => !choices.ContainsKey(k.Key)).Select(k => k.Key).ToArray();
                    foreach (var pair in option.Choices) choices[pair.Key] = pair.Value;
                    chosen.Add(option);
                    if (Assign(i + 1)) return true;
                    chosen.RemoveAt(chosen.Count - 1);
                    foreach (var key in added) choices.Remove(key);
                }
                return false;
            }
            if (!Assign(0)) return null;
            var picks=EffectiveNeowPicks();
            var instructions = new List<string>
            {
                $"Lobby in join order: {string.Join(", ",c.Characters.Select((character,index)=>$"P{index+1} {character}"))}. Ascension {c.Ascension}. Modifiers: {(c.Modifiers.Count==0?"none":string.Join(", ",c.Modifiers.Select(RunModifiers.Display)))}.",
                "Use the displayed lobby order, characters, unlock state, modifiers and ascension. This is a match within the listed prediction coverage, not an exhaustive search of all gameplay.",
                "Columns count from the left starting at 1; row 0 is an Ancient and later rows match Map Visual. Win the indicated fights; combat survival is not simulated."
            };
            for(int slot=0;slot<c.PlayerCount;slot++) instructions.Add($"P{slot+1} unlock code: {Saves.UnlockCode.Encode(c.UnlocksFor(slot))}. Discovered acts: {string.Join(", ",c.UnlocksFor(slot).DiscoveredActs.Order())}.");
            instructions.AddRange(TransitionInstructions()!);
            if(c.RunSearchUnknownRooms)
                instructions.Add($"Unknown-room outcomes enabled. First-profile-run tutorial rules: {(c.RunSearchFirstRun?"enabled":"disabled; requires a profile that has already started a run")}. Event outcomes are excluded from covered routes.");
            foreach(var step in path.Where(p=>p.FromUnknown))
                instructions.Add($"Act {step.Act}, row {step.Point.Coord.Row}, column {step.Point.Coord.Col+1}: the ? room resolves to {step.Point.PointType}. Follow the rules for that resolved room.");
            foreach(var gain in RouteRelicEffects.AcquisitionIncome(chosen.Select(x=>x.Occurrence)))
                instructions.Add($"Act {gain.Act}, row {gain.Row}, column {gain.Column}: P{gain.Slot+1} must take Old Coin; it grants {gain.Amount} gold to that player before later purchases. This gain is included in checked budgets.");
            if(deckChecks.Count>0)
                instructions.Add("For the checked Ancient deck predicates, skip all unlisted card rewards and make no extra card removals, transformations, enchantments or permanent deck changes. Complete the specified Neow card choices before leaving Neow.");
            foreach (var prior in choices.Where(p => p.Key.StartsWith("prior:")))
            {
                string slot = prior.Key[6..];
                if (!choices.ContainsKey($"neow:{slot}") && c.Modifiers.Count == 0)
                {
                    var offer=offers[int.Parse(slot)];
                    var pick=new[]{offer.Curse,offer.Positive1,offer.Positive2}.FirstOrDefault(r=>
                        CardRewardGenerator.NeowRewardDrawCost(r.Slug,c.Characters[int.Parse(slot)]).ToString()==prior.Value
                        && SafeNeow(r.Slug));
                    if(pick is not null) instructions.Add($"P{int.Parse(slot)+1}: take {pick.Name} from Neow"+(pick==offer.Curse ? " and accept its curse." : "."));
                }
            }
            foreach (var pick in choices.Where(p => p.Key.StartsWith("neow:")))
            {
                int slot=int.Parse(pick.Key[5..]);
                instructions.Add($"P{slot+1}: take {NeowRelics.Find(pick.Value)?.Name ?? pick.Value} from Neow"+(offers[slot].Curse.Slug==pick.Value?" and accept its curse.":"."));
            }
            if (path.Count > 0)
                instructions.Add("At elites, take or skip only relics explicitly marked Optional in the room rules; take all required relics and skip other relic rewards. At chests, follow the exact ownership rules. Use rest sites only to rest. Do not reroll or restock. The model excludes unmodelled reward-changing relic effects or extra card-generation actions.");
            foreach(var rule in relicRules ?? [])
                if(rule.Disposition=="Take")instructions.Add($"Act {rule.Act}, row {rule.Row}, column {rule.Column}: P{rule.Slot+1} must take {ShopRelics.TitleCase(rule.Item)} from the { (rule.Source=="Chest"?"chest":"elite reward")}. {rule.Reason}"+(rule.Item=="old_coin"?$" Grants {RouteRelicEffects.OldCoinGold} gold here, included in later budgets.":""));
            if (chosen.Any(x => x.Occurrence.Source == "Chest") || path.Any(p=>p.Point.PointType==MapPointType.Treasure))
                instructions.Add("At chests, follow the displayed player assignments without contests; everyone else explicitly skips. Leave all other relics unclaimed. Later bag and treasure-stream state follows those exact choices.");
            if(budget.Length>0) instructions.Add("Gold budget checked for the displayed purchases. Collect all combat gold, defeat all enemies before they escape, and spend only on the indicated purchases. Do not use extra gold-generating cards, potions or unmodelled relic effects. Event/HP/deck conditions are not verified by this gold check.");
            var resolvedPriors = (int[])priors.Clone();
            foreach (var prior in choices.Where(p => p.Key.StartsWith("prior:")))
                resolvedPriors[int.Parse(prior.Key[6..])] = int.Parse(prior.Value);
            return new(chosen.Select(x => x.Occurrence).Distinct().Select(match=>match.Source=="Shop"
                    ?match with{Condition="Gold budget checked assuming all combat gold is collected and only required purchases are made. No restocking or extra gold effects."}:match).ToArray(),
                path.Select(p => new RunRouteStep(p.Act, p.Point.Coord.Row, p.Point.Coord.Col + 1, p.Point.PointType.ToString(),p.FromUnknown)).ToArray(),
                instructions.ToArray(), Coverage, resolvedPriors,budget,deckChecks.ToArray(),
                (relicRules ?? []).Select(rule=>chosen.Any(x=>x.Occurrence.Kind=="relic" && x.Occurrence.Source=="Elite combat"
                    && x.Occurrence.Item==rule.Item && x.Occurrence.Slot==rule.Slot && x.Occurrence.Act==rule.Act
                    && x.Occurrence.Row==rule.Row && x.Occurrence.Column==rule.Column)
                    ?rule with{Disposition="Required",Reason="Required by the selected acquisition route."}:rule).ToArray())
                {NeowPicks=picks};
        }

        var direct = Resolve([], [],[]);
        if (direct is not null && !Goals(c)) return direct;
        bool HasLocalSource(RunItemCriterion want) => want.Kind=="card" || RelicCatalog(c.Rules).First(r=>r.Item==want.Item)
            .Sources.Any(s=>s is "Shop" or "Chest" or "Elite combat" or "Third shop slot");
        // An absent Neow/Ancient-only offer cannot be rescued by a map walk.
        // An offered Ancient-only target still needs traversal to prove reachability.
        foreach(var want in c.RunItems.Where(w=>w.Kind=="relic"))
        {
            bool local=HasLocalSource(want);
            if(!local && !globals.Any(x=>Satisfies(want,x.Occurrence))) return null;
        }
        // A relic that only a shop's third slot sells turns up at one shop visit and no other, fixed by
        // the player's bag. Any route without that many shops left can be dropped where it stands.
        var shopOnly=c.RunItems.Where(w=>w.Kind=="relic" && RelicCatalog(c.Rules).First(r=>r.Item==w.Item).Sources.All(s=>s is "Third shop slot")).ToArray();
        // What could be obtained without meeting it in a room. Anything else has to have turned up.
        var withoutRoom=c.RunItems.Select(w=>globals.Any(x=>Satisfies(w,x.Occurrence))).ToArray();
        var bags=RouteRewardState.Bags(seed,c);
        // Without ? rooms that is settled before any map is drawn, since no act is given more shops
        // than its target, and repairs only ever bring it back up to that.
        if(!c.RunSearchUnknownRooms)
            foreach(var want in shopOnly)
            {
                bool possible=false;
                for(int slot=0;slot<c.PlayerCount && !possible;slot++)
                    possible=(want.Slot<0 || want.Slot==slot) && bags.Players[slot].ShopsUntil(want.Item)<=MapPointTypeCounts.ShopTarget*c.RunSearchThroughAct;
                if(!possible) return null;
            }
        var maps=Enumerable.Range(0,c.RunSearchThroughAct).Select(act=>ActMap.Generate(c.Rules,seed,act,run.Acts[act].Act,
            c.IsMultiplayer,c.Ascension,act==2 && c.Ascension>=10)).ToArray();
        var shopsAhead=shopOnly.Length==0 ? [] : maps.Select(m=>ShopsAhead(m,c.RunSearchUnknownRooms)).ToArray();
        var shopsInLaterActs=new int[maps.Length];
        for(int act=shopsAhead.Length-2;act>=0;act--) shopsInLaterActs[act]=shopsInLaterActs[act+1]+shopsAhead[act+1][maps[act+1].StartingMapPoint];
        if(Goals(c) && then is null) then=(found,act,point,state)=>RouteGoals.Continue(seed,c,run,maps,found,act,point,state,cancellationToken);
        if(direct is not null && then is not null
            && RouteGoals.Continue(seed,c,run,maps,direct,0,null,null,cancellationToken) is { } started) return started;
        var elitesAhead=c.EliteCount>0 ? RouteGoals.ElitesAhead(maps) : [];
        var elitesLater=c.EliteCount>0 ? RouteGoals.Later(maps,elitesAhead) : [];
        bool Hopeless(RouteRewardState state,int act,MapPoint point)
        {
            if(c.EliteCount>0 && state.Elites+elitesAhead[act][point]+elitesLater[act]<c.EliteCount) return true;
            // The next room is a floor further on, so a limit already reached has to have been met.
            if(limited && point.Coord.Row>0)
                for(int i=0;i<c.RunItems.Count;i++)
                {
                    var want=c.RunItems[i];
                    if(want.ByFloor>0 && !withoutRoom[i] && Floor(act+1,point.Coord.Row)>=want.ByFloor
                        && !state.Occurrences.Exists(o=>Satisfies(want,o))) return true;
                }
            foreach(var want in shopOnly)
            {
                // Already on the route. Alone, it has just been found unaffordable there, and
                // nothing later changes that. With others, they may be what was missing.
                if(c.RunItems.Count>1 && state.Occurrences.Exists(o=>o.Item==want.Item && o.Kind==want.Kind)) continue;
                int left=shopsAhead[act][point]+shopsInLaterActs[act];
                bool possible=false;
                for(int slot=0;slot<c.PlayerCount && !possible;slot++)
                    possible=(want.Slot<0 || want.Slot==slot) && state.ShopsUntil(slot,want.Item)<=left;
                if(!possible) return true;
            }
            return false;
        }
        bool CouldResolve(RouteRewardState state)
        {
            for(int i=0;i<withoutRoom.Length;i++)
            {
                var want=c.RunItems[i];
                if(!withoutRoom[i] && !state.Occurrences.Exists(o=>Satisfies(want,o))) return false;
            }
            return true;
        }
        var costsBySlot = Enumerable.Range(0,c.PlayerCount).Select(slot =>
        {
            var cases = new List<(int Cost,string? Pick)> { (priors[slot],null) };
            if(c.Modifiers.Count==0 && !baseChoices.ContainsKey($"neow:{slot}"))
                foreach(var relic in new[]{offers[slot].Curse,offers[slot].Positive1,offers[slot].Positive2})
                {
                    int cost=NeowRunPayload.Supports(relic.Slug) ? NeowRunPayload.Generate(c.Rules,seed,slot,c.Characters[slot],relic.Slug,
                        c.UnlocksFor(slot),c.IsMultiplayer,c.Ascension).Draws : CardRewardGenerator.NeowRewardDrawCost(relic.Slug,c.Characters[slot]);
                    if((cost>0 && c.Cards.Count==0 || cost==priors[slot] && RouteGoldBudget.StartingBalance(relic.Slug)>RouteGoldBudget.StartingGold)
                        && SafeNeow(relic.Slug)) cases.Add((cost,relic.Slug));
                }
            return cases.Distinct().ToArray();
        }).ToArray();
        IEnumerable<(int[] Priors,KeyValuePair<string,string>[] Picks)> Scenarios(int slot,int[] drawCounts,List<KeyValuePair<string,string>> picks)
        {
            if(slot==c.PlayerCount) { yield return ((int[])drawCounts.Clone(),picks.ToArray()); yield break; }
            foreach(var scenario in costsBySlot[slot])
            {
                if(scenario.Cost<0) continue;
                drawCounts[slot]=scenario.Cost;
                if(scenario.Pick is not null) picks.Add(KeyValuePair.Create($"neow:{slot}",scenario.Pick));
                foreach(var value in Scenarios(slot+1,drawCounts,picks)) yield return value;
                if(scenario.Pick is not null) picks.RemoveAt(picks.Count-1);
            }
        }
        // With no Neow relic that fits a scenario's draws and leaves later rewards alone, every route
        // in it would be turned down one by one at the end. That is settled before walking any.
        bool NeowFits(int slot,int prior)
        {
            if(c.Modifiers.Count>0) return true;
            if(baseChoices.TryGetValue($"neow:{slot}",out var pinned)) return SafeNeow(pinned);
            return new[]{offers[slot].Curse,offers[slot].Positive1,offers[slot].Positive2}.Any(r=>SafeNeow(r.Slug)
                && (CardRewardGenerator.NeowRewardDrawCost(r.Slug,c.Characters[slot])==prior
                    || NeowRunPayload.Supports(r.Slug) && NeowRunPayload.Generate(c.Rules,seed,slot,c.Characters[slot],r.Slug,
                        c.UnlocksFor(slot),c.IsMultiplayer,c.Ascension).Draws==prior));
        }
        foreach(var scenario in Scenarios(0,new int[c.PlayerCount],[]))
        {
            if(!Enumerable.Range(0,c.PlayerCount).All(slot=>NeowFits(slot,scenario.Priors[slot]))) continue;
            var initial=new RouteRewardState(seed,c,scenario.Priors,bags);
            if(Hopeless(initial,0,maps[0].StartingMapPoint)) continue;
            var stack=new Stack<(int Act,MapPoint Point,PathNode? Path,RouteRewardState State)>(
                maps[0].StartingMapPoint.Children.Reverse().Select(p=>(0,p,(PathNode?)null,initial)));
            // The last one in is the first one out, so by the time a state comes round again all that
            // follows from its first visit has been tried and has failed. The same state with no more
            // gold than that cannot do better, and skipping it never changes which route is found.
            var seen=new Dictionary<(int,MapPoint,RouteKey),List<int[]>>();
            bool Repeats(int act,MapPoint point,RouteRewardState state)
            {
                // Elites met count the same way: more of them can only help.
                int[] gold=c.EliteCount>0 ? [..state.Gold,state.Elites] : state.Gold; var key=(act,point,state.Key);
                if(!seen.TryGetValue(key,out var tried)) { seen[key]=[gold]; return false; }
                foreach(var richer in tried)
                {
                    bool covers=true;
                    for(int slot=0;slot<gold.Length;slot++) covers&=richer[slot]>=gold[slot];
                    if(covers) return true;
                }
                tried.Add(gold); return false;
            }
            var requiredChoices=scenario.Picks.Concat(scenario.Priors.Select((n,s)=>KeyValuePair.Create($"prior:{s}",n.ToString()))).ToArray();
            while(stack.TryPop(out var walk))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var point=walk.Point;
                if(point.PointType==MapPointType.Unknown && !c.RunSearchUnknownRooms) continue;
                CountState();
                var simulation=walk.State.Clone();
                MapPointType room;
                try {room=simulation.Visit(point,walk.Act);} catch(UnsupportedRouteException) {continue;}
                if(Repeats(walk.Act,point,simulation)) continue;
                var displayPoint=room==point.PointType?point:new MapPoint(point.Coord.Col,point.Coord.Row){PointType=room};
                var path=new PathNode(new(walk.Act+1,displayPoint,point.PointType==MapPointType.Unknown),walk.Path);
                RunSearchWitness? result=null;
                if(CouldResolve(simulation))
                {
                var local=simulation.Occurrences.Select(o=>
                {
                    var choices=new List<KeyValuePair<string,string>>(requiredChoices);
                    if(o.Kind=="card" && o.Source.EndsWith("combat",StringComparison.OrdinalIgnoreCase))
                        choices.Add(KeyValuePair.Create($"card-pick:{o.Slot}:{o.Act}:{o.Row}",o.Item));
                    if(o.Source=="Chest")
                    {
                        choices.Add(KeyValuePair.Create($"chest-player:{o.Act}:{o.Row}:{o.Slot}",o.Item));
                        choices.Add(KeyValuePair.Create($"chest-owner:{o.Act}:{o.Row}:{o.Item}",o.Slot.ToString()));
                    }
                    return new Candidate(o,choices.ToArray());
                }).ToList();
                result=Resolve(local,path.ToList(),simulation.GoldIncome,requiredChoices,simulation.RelicRules);
                }
                if(result is not null && then is null) return result;
                if(result is not null)
                {
                    // What follows is the caller's to search, so this branch ends either way.
                    if(then!(result,walk.Act,point,simulation) is { } complete) return complete;
                    continue;
                }
                if(Hopeless(simulation,walk.Act,point)) continue;
                // Stack order prefers audited claims over skipping, while retaining
                // alternative owners and skips when the later reward state needs them.
                foreach(var following in (room==MapPointType.Treasure ? simulation.AfterChestAwards(CountState) : new[]{simulation}).Reverse())
                {
                    foreach(var child in point.Children.Reverse()) stack.Push((walk.Act,child,path,following));
                    if(point.PointType==MapPointType.Boss && point.Children.Count==0 && walk.Act+1<maps.Length)
                        stack.Push((walk.Act+1,maps[walk.Act+1].StartingMapPoint,path,following));
                }
            }
        }
        return null;
    }
}

