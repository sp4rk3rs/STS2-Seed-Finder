using System.Text.Json;
using Sts2.SeedFinder.Web;

static class FavoriteRegression
{
    public static void Run()
    {
        void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
        string dir=Path.Combine(TestStorage.Root,"sts2-favorites-test-"+Guid.NewGuid().ToString("N"));
        using var ui=JsonDocument.Parse("{\"players\":1,\"characters\":[\"Defect\"],\"startingMode\":\"draft\",\"startingCards\":[[\"storm\",\"storm\"]]}");
        var store=new FavoriteSeeds(dir,"test");
        var item=store.Save(new(" 48cy1mgt0t7r "," Fun Draft "," Two Storms ",ui.RootElement));
        Check(item.Seed=="48CY1MGT0T7R"&&item.Name=="Fun Draft"&&item.Notes=="Two Storms","seed canonicalized and notes trimmed");
        var duplicate=store.Save(new(item.Seed,"Updated name","Updated notes",ui.RootElement));
        Check(duplicate.Id==item.Id&&store.List().Length==1,"saving identical seed and settings updates bookmark");
        var restored=new FavoriteSeeds(dir,"test");
        Check(restored.List()[0].UiState.GetProperty("startingCards")[0].GetArrayLength()==2&&restored.List()[0].Notes=="Updated notes",
            "disk reload preserves notes, settings and repeated-card selections");
        using var different=JsonDocument.Parse("{\"players\":1,\"characters\":[\"Defect\"],\"startingMode\":\"insanity\"}");
        var variant=restored.Save(new(item.Seed,"Different mode","",different.RootElement));
        Check(variant.Id!=item.Id&&restored.List().Length==2,"same seed in different game settings can be saved separately");
        restored.SetRemoved(item.Id,true);
        Check(new FavoriteSeeds(dir,"test").List().Single(x=>x.Id==item.Id).Removed,"removal is persisted and recoverable");
        restored.SetRemoved(item.Id,false);
        Check(!restored.List().Single(x=>x.Id==item.Id).Removed,"removed seeds can be restored");
        var edit=restored.Save(new(item.Seed,"Edited","<script>plain notes</script>",ui.RootElement,item.Id));
        Check(edit.Created==item.Created&&edit.Id==item.Id&&edit.Notes.Contains("<script>"),"editing retains identity and accepts plain note text");
        bool rejected=false;try{restored.Save(new("!bad","","",ui.RootElement));}catch(ArgumentException){rejected=true;}
        Check(rejected&&restored.List().Length==2,"invalid seed does not change collection");
        string corrupt=Path.Combine(dir,"corrupt");Directory.CreateDirectory(corrupt);File.WriteAllText(Path.Combine(corrupt,"seeds.json"),"broken");
        rejected=false;try{new FavoriteSeeds(corrupt,"test");}catch(JsonException){rejected=true;}
        Check(rejected&&File.ReadAllText(Path.Combine(corrupt,"seeds.json"))=="broken","unreadable collection is preserved");
        Console.WriteLine("PASS favorites regression suite. Test directory: "+dir);
    }
}
