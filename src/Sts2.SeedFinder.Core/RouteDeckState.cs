using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;

namespace Sts2.SeedFinder.Core;

public sealed record RunDeckCheck(int Act,int Slot,int BasicStrikes,int InstinctCards,int SwiftCards,
    int GoopyCards,int RemovableCards,bool ArchaicToothAvailable,bool Checked);
internal sealed record DeckPlan(DeckCardFacts[] Cards,string[] Instructions,bool DraftAnyMatched=true);

/// <summary>Deck facts for supported route choices. Combat survival and inventory are separate.</summary>
internal static class RouteDeckState
{
    internal static IEnumerable<DeckCardFacts> AfterCombats(IEnumerable<DeckCardFacts> cards,int combats)=>
        cards.Where(card=>card.Name!="Guilty" || combats<5);
    internal static AncientContext Context(GameRules rules,IReadOnlyList<DeckCardFacts> cards,int act,bool cleared)=>new()
    {
        Rules=rules,ActIndex=act,DeckClearedByModifier=cleared,HasEventPet=false,
        DeckHasBasicStrike=cards.Any(c=>c.BasicStrike),DeckHasThreeInstinctCards=cards.Count(c=>c.Instinct)>=3,
        DeckHasFourSwiftCards=cards.Count(c=>c.Enchantable)>=4,DeckHasThreeGoopyCards=cards.Count(c=>c.Goopy)>=3,
        DeckHasFiveRemovableCards=cards.Count(c=>c.Removable)>=5,
        ArchaicToothAvailable=cards.Any(c=>c.Name is "Bash" or "Neutralize" or "Dualcast" or "FallingStar" or "Unleash" or "FoolishShot")
    };
    internal static RunDeckCheck Check(GameRules rules,IReadOnlyList<DeckCardFacts> cards,int act,int slot)=>new(act,slot,
        cards.Count(c=>c.BasicStrike),cards.Count(c=>c.Instinct),cards.Count(c=>c.Enchantable),
        cards.Count(c=>c.Goopy),cards.Count(c=>c.Removable),Context(rules,cards,act-1,false).ArchaicToothAvailable,true);

    internal static IEnumerable<DeckPlan> InitialPlans(ulong seed,SearchCriteria c,int slot,
        IReadOnlyDictionary<int,string> neow,IReadOnlyDictionary<string,string> choices,CancellationToken cancellationToken=default,
        Action? countChoiceState=null)
    {
        if(!c.Modifiers.Contains(RunModifier.Draft))
        {
            foreach(var plan in NonDraftPlans(seed,c,slot,neow,choices)){countChoiceState?.Invoke();yield return plan;}
            yield break;
        }
        foreach(var plan in DraftPlans(seed,c,slot,choices,cancellationToken,countChoiceState))
        {
            var cards=plan.Cards.ToList();AddFixedModifiers(cards,seed,c,slot);
            yield return plan with{Cards=cards.ToArray()};
        }
    }

    private static void AddFixedModifiers(List<DeckCardFacts> cards,ulong seed,SearchCriteria c,int slot)
    {
        foreach(var modifier in c.Modifiers.Order())
        {
            int prior=RunModifiers.PriorRewardDraws(modifier,c.Modifiers)!.Value;
            if(modifier==RunModifier.Specialized)
            {
                var card=SpecializedPayload.Predict(c.Rules,seed,slot,c.Characters[slot],c.UnlocksFor(slot),c.IsMultiplayer,prior)!;
                cards.AddRange(Enumerable.Repeat(RunDeckMetadata.Find(c.Rules,CardCatalog.Slug(card.TypeName)),5));
            }
            if(modifier==RunModifier.Insanity)
                cards.AddRange(StartingDeckGenerator.Generate(c.Rules,seed,slot,c.Characters[slot],modifier,c.Ascension,
                    c.UnlocksFor(slot),c.IsMultiplayer,prior).SelectMany(x=>x).Select(x=>RunDeckMetadata.Find(c.Rules,CardCatalog.Slug(x.TypeName))));
        }
    }

    private static IEnumerable<DeckPlan> NonDraftPlans(ulong seed,SearchCriteria c,int slot,
        IReadOnlyDictionary<int,string> neow,IReadOnlyDictionary<string,string> choices)
    {
        var cards=(RunModifiers.RemovesPandorasBox(c.Modifiers)?Array.Empty<string>()
            :RunDeckMetadata.For(c.Rules).Starters[c.Characters[slot].ToString()]).Select(x=>RunDeckMetadata.Find(c.Rules,x)).ToList();
        AddFixedModifiers(cards,seed,c,slot);
        // A5's eternal, unplayable curse does not contribute to any of these predicates.
        // Include it in Standard decks; modifier clear order is not asserted here.
        if(c.Ascension>=5 && c.Modifiers.Count==0)cards.Add(RunDeckMetadata.Find(c.Rules,"ascenders_bane"));
        string? pick=neow.GetValueOrDefault(slot);
        string label=$"P{slot+1}";
        if(pick is null){yield return new(cards.ToArray(),[]);yield break;}
        if(pick=="cursed_pearl")cards.Add(RunDeckMetadata.Find(c.Rules,"greed"));
        if(pick=="neows_torment")cards.Add(RunDeckMetadata.Find(c.Rules,"neows_fury"));
        if(pick=="neows_sacrifice")cards.Add(RunDeckMetadata.Find(c.Rules,"guilty"));
        if(pick=="hefty_tablet")cards.Add(RunDeckMetadata.Find(c.Rules,"injury"));
        if(pick=="kaleidoscope")
        {
            // CardReward.CanSkip defaults to true, and Kaleidoscope does not override it.
            // Its eighteen Rewards draws still occur. This covered branch skips both
            // unmodelled card offers to preserve the concrete deck predicates.
            yield return new(cards.ToArray(),[$"{label}: skip both Kaleidoscope card rewards. Resolve all Neow choices in player join order."]);
            yield break;
        }
        if(NeowRunPayload.Supports(pick))
        {
            var payload=NeowRunPayload.Generate(c.Rules,seed,slot,c.Characters[slot],pick,c.UnlocksFor(slot),c.IsMultiplayer,c.Ascension);
            var groups=payload.Cards.Where(x=>x.ChoiceKey is not null).GroupBy(x=>x.ChoiceKey).ToArray();
            cards.AddRange(payload.Cards.Where(x=>x.ChoiceKey is null).Select(x=>RunDeckMetadata.Find(c.Rules,x.Slug)));
            if(groups.Length==0){yield return new(cards.ToArray(),[]);yield break;}
            var group=groups.Single();
            var selections=choices.TryGetValue(group.Key!,out var required)?new[]{required}
                :group.Select(x=>x.ChoiceValue!).Distinct().ToArray();
            foreach(var selection in selections)
            {
                var chosen=group.Where(x=>x.ChoiceValue==selection).ToArray();
                if(chosen.Length==0)continue;
                yield return new(cards.Concat(chosen.Select(x=>RunDeckMetadata.Find(c.Rules,x.Slug))).ToArray(),
                    [$"{label}: {chosen[0].ChoiceInstruction}."]);
            }
            // These choice screens allow a skip except for the mandatory bundle selection.
            if(!choices.ContainsKey(group.Key!) && pick!="scroll_boxes")
                yield return new(cards.ToArray(),[$"{label}: skip {Neow.NeowRelics.Find(pick)!.Name}'s card offer."]);
            yield break;
        }
        if(pick is "precise_scissors" or "precarious_shears")
        {
            int count=pick=="precise_scissors"?1:2;
            foreach(var indices in RemoveChoices(cards,count,0,[]))
                yield return new(cards.Where((_,i)=>!indices.Contains(i)).ToArray(),
                    [$"{label}: remove {string.Join(", ",indices.Select(i=>CardCatalog.Display(cards[i].Name)))} with {Neow.NeowRelics.Find(pick)!.Name}."]);
            yield break;
        }
        if(pick=="new_leaf")
        {
            // Beta transforms on the player's own stream. On main Niche is shared: the witness
            // specifies join-order resolution when several players transform, so earlier players
            // consume exactly one draw each.
            var rng=c.Rules.NewLeafOnTransformations?Transformations(seed,slot):new Rng(seed,"niche");
            for(int p=0;p<slot && !c.Rules.NewLeafOnTransformations;p++)
            {
                if(neow.GetValueOrDefault(p)=="new_leaf")rng.NextFloat();
                // Kaleidoscope requires all five character pools and shuffles the
                // four other pools twice, even if both card rewards are skipped.
                if(neow.GetValueOrDefault(p)=="kaleidoscope")
                    for(int reward=0;reward<2;reward++)
                        for(int count=4;count>1;count--)rng.NextInt(count);
            }
            foreach(var index in Enumerable.Range(0,cards.Count).Where(i=>cards[i].Removable).DistinctBy(i=>cards[i].Name))
            {
                var original=cards[index];var transformed=Transform(original,rng.Clone(),c,slot);
                var copy=cards.ToArray();copy[index]=transformed;
                yield return new(copy,[$"{label}: transform {CardCatalog.Display(original.Name)} into {CardCatalog.Display(transformed.Name)} with New Leaf. Resolve all Neow choices in player join order."]);
            }
            yield break;
        }
        if(pick=="leafy_poultice")
        {
            var rng=Transformations(seed,slot);
            foreach(string tag in new[]{"Strike","Defend"})
            {
                int index=cards.FindIndex(x=>x.Rarity=="Basic" && x.Tags.Contains(tag));
                if(index>=0)cards[index]=Transform(cards[index],rng,c,slot);
            }
        }
        if(pick=="pomander")
        {
            foreach(var index in Enumerable.Range(0,cards.Count).Where(i=>cards[i].Rarity=="Basic").DistinctBy(i=>cards[i].Name))
            {
                var copy=cards.ToArray();copy[index]=copy[index] with{Keywords=copy[index].UpgradedKeywords};
                yield return new(copy,[$"{label}: upgrade {CardCatalog.Display(copy[index].Name)} with Pomander."]);
            }
            yield break;
        }
        if(pick=="neows_talisman")
            foreach(string tag in new[]{"Strike","Defend"})
            {
                int index=cards.FindLastIndex(x=>x.Rarity=="Basic" && x.Tags.Contains(tag));
                if(index>=0)cards[index]=cards[index] with{Keywords=cards[index].UpgradedKeywords};
            }
        yield return new(cards.ToArray(),[]);
    }

    private static IEnumerable<DeckPlan> DraftPlans(ulong seed,SearchCriteria c,int slot,
        IReadOnlyDictionary<string,string> choices,CancellationToken cancellationToken,Action? countChoiceState)
    {
        var rounds=StartingDeckGenerator.Generate(c.Rules,seed,slot,c.Characters[slot],RunModifier.Draft,c.Ascension,
            c.UnlocksFor(slot),c.IsMultiplayer,RunModifiers.PriorRewardDraws(RunModifier.Draft,c.Modifiers)!.Value);
        var specific=c.StartingCards.Where(w=>w.Modifier==RunModifier.Draft && w.Slot==slot)
            .GroupBy(w=>w.Card).Select(g=>g.MaxBy(w=>w.Count)!).ToArray();
        var any=c.StartingCards.Where(w=>w.Modifier==RunModifier.Draft && w.Slot<0)
            .GroupBy(w=>w.Card).Select(g=>g.MaxBy(w=>w.Count)!).ToArray();
        var tracked=specific.Concat(any).GroupBy(w=>w.Card).Select(g=>g.MaxBy(w=>w.Count)!).ToArray();
        string Key(DeckCardFacts[] deck)=>
            $"{Math.Min(3,deck.Count(x=>x.Instinct))},{Math.Min(4,deck.Count(x=>x.Enchantable))},{Math.Min(3,deck.Count(x=>x.Goopy))},{Math.Min(5,deck.Count(x=>x.Removable))},{deck.Any(x=>x.BasicStrike)},{Context(c.Rules,deck,1,true).ArchaicToothAvailable}/"
            +string.Join(',',tracked.Select(w=>Math.Min(w.Count,deck.Count(x=>x.Name==w.Card))));
        bool Matches(DeckCardFacts[] deck,IReadOnlyList<StartingCardCriterion> wants)=>wants.Count==0
            || (c.StartingCardMatch==CardMatchMode.All?wants.All(w=>deck.Count(x=>x.Name==w.Card)>=w.Count)
                :wants.Any(w=>deck.Count(x=>x.Name==w.Card)>=w.Count));
        var states=new Dictionary<string,DeckCardFacts[]>{{"",[]}};
        for(int round=0;round<rounds.Length;round++)
        {
            var next=new Dictionary<string,DeckCardFacts[]>();
            foreach(var state in states.Values)
            foreach(var offered in rounds[round])
            {
                cancellationToken.ThrowIfCancellationRequested();
                string slug=CardCatalog.Slug(offered.TypeName);
                if(choices.TryGetValue($"draft:{slot}:{round}",out var forced)&&slug!=forced)continue;
                var deck=state.Append(RunDeckMetadata.Find(c.Rules,slug)).ToArray();
                // Equivalent only for current Ancient thresholds and legacy copy counts.
                // Future event/deck predicates must extend this identity before reusing it.
                if(next.TryAdd(Key(deck),deck))countChoiceState?.Invoke();
                if(next.Count>c.RunSearchMaxStates)
                    throw new ArgumentException($"Draft deck choices exceeded the {c.RunSearchMaxStates:N0} state limit; no unchecked choices were marked as misses.");
            }
            states=next;
        }
        foreach(var deck in states.Values.Where(deck=>Matches(deck,specific)))
            yield return new(deck,deck.Select((card,round)=>$"P{slot+1}: choose {CardCatalog.Display(card.Name)} in Draft round {round+1}.").ToArray(),Matches(deck,any));
    }

    private static Rng Transformations(ulong seed,int slot)=>new(unchecked(seed+(ulong)slot),"transformations");
    private static DeckCardFacts Transform(DeckCardFacts original,Rng rng,SearchCriteria c,int slot)
    {
        // Supported transforms here operate on the character's starting Basic cards.
        var pool=RunCardMetadata.For(c.Rules,c.Characters[slot].ToString(),c.UnlocksFor(slot),c.IsMultiplayer)
            .Where(x=>x.Name!=original.Name).ToArray();
        return RunDeckMetadata.Find(c.Rules,pool[rng.NextInt(pool.Length)].Slug);
    }
    private static IEnumerable<int[]> RemoveChoices(List<DeckCardFacts> cards,int left,int start,List<int> selected)
    {
        if(left==0){yield return selected.ToArray();yield break;}
        var types=new HashSet<string>();
        for(int i=start;i<cards.Count;i++)
        {
            if(!cards[i].Removable || !types.Add(cards[i].Name))continue;
            selected.Add(i);
            foreach(var option in RemoveChoices(cards,left-1,i+1,selected))yield return option;
            selected.RemoveAt(selected.Count-1);
        }
    }
}
