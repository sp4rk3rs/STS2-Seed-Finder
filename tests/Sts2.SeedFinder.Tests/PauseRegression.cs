using System.Text.Json;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Gpu;
using Sts2.SeedFinder.Web;

/// <summary>
/// Stops a search at random moments, reloads it from disk each time and locks its file now and then.
/// The seeds it ends with must be those of one uninterrupted CPU scan: none twice, none missing.
/// </summary>
static class PauseRegression
{
    public static void Run()
    {
        using var planner = GpuSearchPlanner.Create();
        if (!planner.Available) Console.WriteLine("SKIP GPU cases, no usable GPU: " + planner.Status.Detail);
        var solo = new SearchCriteria { Context = new NeowContext { Rules = Branch.Rules, PlayerCount = 1 }, Characters = [Character.Ironclad] };
        const ulong start = 1329023578038374493;
        Try("GPU streak", solo with { ChestStreak = 5 }, start, 60_000_000, true);
        Try("GPU route", solo with { RunItems = [new("relic", "vajra")], RunSearchThroughAct = 1,
            ChestRelicsWanted = [new(1, "anchor")] }, start, 1_000_000, true);
        Try("CPU route", solo with { RunItems = [new("relic", "chemical_x")], RunSearchThroughAct = 1 }, start, 30_000, false);

        void Try(string name, SearchCriteria c, ulong from, ulong count, bool gpu)
        {
            if (gpu && !planner.Available) return;
            SeedSearcher.Validate(c);
            string dir = Path.Combine(TestStorage.Root, "pause-" + Guid.NewGuid().ToString("N"));
            var random = new Random(5);
            var history = new SearchHistory(dir, planner, "test");
            string id = history.Create(c, JsonDocument.Parse("{}").RootElement, null, from, count, 10_000);
            int pauses = 0, locks = 0;
            while (true)
            {
                Thread.Sleep(random.Next(5, 120));
                if (random.Next(3) == 0)
                    try
                    {
                        using var held = new FileStream(Path.Combine(dir, id + ".json"), FileMode.Open, FileAccess.Read, FileShare.None);
                        Thread.Sleep(150); locks++;
                    }
                    catch (IOException) { }
                try { history.Pause(id); } catch (ArgumentException) { }
                var deadline = DateTime.UtcNow.AddSeconds(60);
                while (history.IsRunning) { if (DateTime.UtcNow > deadline) throw new Exception(name + ": did not stop"); Thread.Sleep(2); }
                var before = history.Read(id);
                if (before.Error is { } error) throw new Exception($"{name}: {error}");
                history = new SearchHistory(dir, planner, "test");
                var after = history.Read(id);
                if (after.Next != before.Next || !after.Seeds.SequenceEqual(before.Seeds)) throw new Exception(name + ": reload lost its place");
                if (after.Next >= after.End) break;
                history.Resume(id); pauses++;
            }
            var final = history.Read(id);
            if (gpu != final.Engine.StartsWith("GPU")) throw new Exception($"{name}: ran on {final.Engine}");
            var whole = SeedSearcher.Search(c, from, count, int.MaxValue).Select(h => h.Seed).Order(StringComparer.Ordinal).ToArray();
            if (!final.Seeds.Order(StringComparer.Ordinal).SequenceEqual(whole)) throw new Exception($"{name}: {final.Seeds.Length} seeds against {whole.Length}");
            if (whole.Length == 0 || pauses == 0) throw new Exception($"{name}: proved nothing ({whole.Length} seeds, {pauses} pauses)");
            Console.WriteLine($"PASS {name}: {pauses} pauses, {locks} locked saves, {final.Seeds.Length:N0} seeds in {count:N0}, same as one uninterrupted CPU scan");
            try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
