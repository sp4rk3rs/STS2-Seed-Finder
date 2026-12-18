using System.Collections;
using System.Reflection;
using System.Text.Json;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;

namespace Sts2.SeedFinder.Cli.Tools;

/// <summary>Regenerates factual shop card metadata and relic flags alongside the existing pools.</summary>
public static class RouteData
{
    public static Generated[] Generate(GameModels game,GameBranch branch)
    {
        var cards=new List<RunCardMetadata>();
        string[] pools=[..GameRules.For(branch).Characters.Select(c=>c+"CardPool"),"ColorlessCardPool"];
        foreach(var type in game.SubtypesOf("MegaCrit.Sts2.Core.Models.CardPoolModel").Where(t=>pools.Contains(t.Name)))
        {
            var pool=game.CallGenericStatic("CardPool",type);
            var get=pool.GetType().GetMethods().Single(m=>m.Name=="GetUnlockedCards" && m.GetParameters().Length==2);
            var none=Enum.Parse(get.GetParameters()[1].ParameterType,"None");
            object[] Read(object unlocks)=>((IEnumerable)get.Invoke(pool,[unlocks,none])!).Cast<object>().ToArray();
            var all=Read(game.UnlockAll);
            var gates=all.ToDictionary(c=>c.GetType().Name,c=>new List<string>());
            foreach(string epoch in game.AllEpochIds)
            {
                var remaining=Read(game.UnlockAllExcept(epoch)).Select(c=>c.GetType().Name).ToHashSet();
                foreach(var card in all.Where(c=>!remaining.Contains(c.GetType().Name)))
                    gates[card.GetType().Name].Add(string.Concat(epoch.Split('_').Select(p=>char.ToUpperInvariant(p[0])+p[1..].ToLowerInvariant())));
            }
            foreach(var card in all)
                cards.Add(new(type.Name[..^"CardPool".Length],card.GetType().Name,GameModels.Str(card,"Rarity"),
                    GameModels.Str(card,"MultiplayerConstraint"),GameModels.Str(card,"Type"),gates[card.GetType().Name].ToArray()));
        }
        if(cards.Select(c=>c.Pool).Distinct().Count()!=pools.Length) throw new StructuralChangeException("Run-source metadata needs every character pool and the colorless pool.");
        var relics=game.SubtypesOf("MegaCrit.Sts2.Core.Models.RelicModel").Select(type=>
            new Sts2.SeedFinder.Core.Acts.RunRelicMetadata(type.Name,
                (bool)GameModels.Member(game.Instance(type),"IsAllowedInShops")!,
                type.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.DeclaredOnly)
                    .Where(m=>m.IsVirtual).Select(m=>m.Name).Distinct().Order().ToArray(),
                GameModels.Int(game.Instance(type),"MerchantCost"))).ToArray();
        var json=new JsonSerializerOptions {WriteIndented=true,IgnoreReadOnlyProperties=true};
        var characters=game.SubtypesOf("MegaCrit.Sts2.Core.Models.CharacterModel")
            .Where(t=>Enum.TryParse<Character>(t.Name,out _)).ToArray();
        var starters=characters.ToDictionary(t=>t.Name,t=>GameModels.Many(game.Instance(t),"StartingDeck")
            .Select(c=>CardCatalog.Slug(c.GetType().Name)).ToArray());
        var needed=cards.Select(c=>c.Name).Concat(starters.Values.SelectMany(s=>s)
                .Select(slug=>game.SubtypesOf("MegaCrit.Sts2.Core.Models.CardModel").Single(t=>CardCatalog.Slug(t.Name)==slug).Name))
            .Concat(new[]{"Greed","Injury","NeowsFury","AscendersBane","Guilty"}).ToHashSet();
        var facts=game.SubtypesOf("MegaCrit.Sts2.Core.Models.CardModel").Where(t=>needed.Contains(t.Name)).Select(t=>
        {
            var card=game.Instance(t);
            var mutable=t.GetMethod("ToMutable")!.Invoke(card,null)!;
            if(GameModels.Int(card,"MaxUpgradeLevel")>0)
            {
                // v0.113 gave this an optional "silent" flag; reflection has to pass it.
                var upgrade=mutable.GetType().GetMethod("UpgradeInternal")!;
                upgrade.Invoke(mutable,upgrade.GetParameters().Select(_=>(object)true).ToArray());
            }
            return new DeckCardFacts(t.Name,GameModels.Str(card,"Type"),GameModels.Str(card,"Rarity"),
                GameModels.Many(card,"Tags").Select(x=>x.ToString()!).ToArray(),
                GameModels.Many(card,"Keywords").Select(x=>x.ToString()!).ToArray(),
                GameModels.Many(mutable,"Keywords").Select(x=>x.ToString()!).ToArray());
        }).ToArray();
        var deck=new RunDeckMetadata(starters,facts);
        return [new($"Cards/RunCardData.{branch}.json",JsonSerializer.Serialize(cards,json),"Route card metadata",new Dictionary<string,int>{{"Rows",cards.Count}}),
            new($"Acts/RunRelicData.{branch}.json",JsonSerializer.Serialize(relics,json),"Route relic metadata",new Dictionary<string,int>{{"Rows",relics.Length}}),
            new($"Cards/RunDeckData.{branch}.json",JsonSerializer.Serialize(deck,json),"Route deck predicates",new Dictionary<string,int>{{"Rows",facts.Length}})];
    }
}
