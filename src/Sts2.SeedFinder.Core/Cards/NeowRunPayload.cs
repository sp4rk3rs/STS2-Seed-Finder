using Sts2.SeedFinder.Core.Acts;

namespace Sts2.SeedFinder.Core.Cards;

public sealed record NeowRunCard(string Slug,string Name,string? ChoiceKey=null,string? ChoiceValue=null,string? ChoiceInstruction=null);
public sealed record NeowRunCards(NeowRunCard[] Cards,int Draws);

/// <summary>Additional Neow card sources, kept separate from legacy rare-payload/GPU matching.</summary>
public static class NeowRunPayload
{
    public static bool Supports(string slug)=>NeowCardPayload.IsPredictable(slug)
        || slug is "massive_scroll" or "lead_paperweight" or "lost_coffer" or "scroll_boxes";

    public static NeowRunCards Generate(GameRules rules,ulong seed,int slot,Character character,string slug,UnlockState unlocks,bool multiplayer,int ascension)
    {
        if(slug is "arcane_scroll" or "hefty_tablet") return new(NeowCardPayload.Generate(rules,seed,slot,character,slug,unlocks,multiplayer)
            .Select(c=>slug=="hefty_tablet"
                ?new NeowRunCard(CardCatalog.Slug(c.TypeName),CardCatalog.Display(c.TypeName),
                    $"neow-choice:{slot}:{slug}",CardCatalog.Slug(c.TypeName),$"choose {CardCatalog.Display(c.TypeName)} from its card offer")
                :new NeowRunCard(CardCatalog.Slug(c.TypeName),CardCatalog.Display(c.TypeName))).ToArray(),
            CardRewardGenerator.NeowRewardDrawCost(slug,character));
        var rng=CardRewardGenerator.RewardsRng(seed,slot);
        var own=RunCardMetadata.For(rules,character.ToString(),unlocks,multiplayer);
        var colorless=RunCardMetadata.For(rules,"Colorless",unlocks,multiplayer);
        var output=new List<NeowRunCard>();
        if(slug=="scroll_boxes")
        {
            var used=new HashSet<string>();
            for(int bundle=0;bundle<2;bundle++)
            {
                var selected=new List<RunCardMetadata>();
                if(character==Character.Defect && rng.NextInt(100)==0)
                {
                    var claw=own.Single(c=>c.Name=="Claw"); selected.AddRange([claw,claw,claw]);
                }
                else foreach(string rarity in new[]{"Common","Common","Uncommon"})
                {
                    var candidates=own.Where(c=>c.Rarity==rarity && !used.Contains(c.Name)).ToArray();
                    var card=candidates[rng.NextInt(candidates.Length)]; selected.Add(card); used.Add(card.Name);
                }
                foreach(var card in selected) output.Add(new(card.Slug,CardCatalog.Display(card.Name),
                    $"neow-bundle:{slot}",bundle.ToString(),$"choose Scroll Boxes bundle {bundle+1} ({string.Join(", ",selected.Select(c=>CardCatalog.Display(c.Name)))})"));
            }
        }
        else
        {
            var pool=slug switch {
                "massive_scroll"=>own.Concat(colorless).Where(c=>c.Mode=="MultiplayerOnly").ToArray(),
                "lead_paperweight"=>colorless,
                "lost_coffer"=>own,
                _=>throw new ArgumentException("This Neow payload has no run-source predictor.")};
            int count=slug=="lead_paperweight"?2:3;
            var used=new HashSet<string>();
            for(int i=0;i<count;i++)
            {
                float roll=rng.NextFloat(),rare=ascension>=7?.0149f:.03f;
                string rarity=roll<rare?"Rare":roll<rare+.37f?"Uncommon":"Common";
                var available=pool.Where(c=>!used.Contains(c.Name)).ToArray();
                for(int cycle=0;cycle<3 && !available.Any(c=>c.Rarity==rarity);cycle++)
                    rarity=rarity=="Common"?"Uncommon":rarity=="Uncommon"?"Rare":"Common";
                var candidates=available.Where(c=>c.Rarity==rarity).ToArray();
                var card=candidates[rng.NextInt(candidates.Length)];rng.NextFloat();used.Add(card.Name);
                output.Add(new(card.Slug,CardCatalog.Display(card.Name),$"neow-choice:{slot}:{slug}",card.Slug,$"choose {CardCatalog.Display(card.Name)} from its card offer"));
            }
            if(slug=="lost_coffer") {rng.NextFloat();rng.NextFloat();}
        }
        return new(output.ToArray(),rng.Counter);
    }

    public static int[] PriorDraws(ulong seed,SearchCriteria c)
    {
        var result=c.RewardPriorDraws();
        foreach(var pick in c.NeowPicks.Where(p=>p.RelicSlug=="scroll_boxes"))
            if(pick.Slot>=0 && pick.Slot<c.Characters.Count
                && !c.NeowCriteria.Any(n=>n.HasPayload && n.ResolveSlots(c.PlayerCount).Contains(pick.Slot)))
                result[pick.Slot]=Generate(c.Rules,seed,pick.Slot,c.Characters[pick.Slot],"scroll_boxes",c.UnlocksFor(pick.Slot),c.IsMultiplayer,c.Ascension).Draws;
        return result;
    }
}
