using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Saves;
using Sts2.SeedFinder.Gpu;

namespace Sts2.SeedFinder.Web;

public sealed record SavedSearch
{
    public int Format { get; init; } = 1;
    public string? PredictorRevision { get; init; }
    public required string Id { get; init; }
    public required string GameVersion { get; init; }
    public required string Name { get; init; }
    public required SearchCriteria Criteria { get; init; }
    public JsonElement UiState { get; init; }
    public DateTimeOffset Updated { get; init; } = DateTimeOffset.UtcNow;
    public ulong Start { get; init; }
    public ulong Next { get; init; }
    public ulong End { get; init; }
    public ulong ScanCount { get; init; }
    public int ResultsPerRun { get; init; }
    public int Target { get; init; }
    public string[] Seeds { get; init; } = [];
    public double Seconds { get; init; }
    public string Status { get; init; } = "paused";
    public string Engine { get; init; } = "CPU";
    public string? Error { get; init; }
}

/// <summary>
/// A checkpoint commits a fully checked contiguous batch and every match from that batch in
/// one atomic file replacement. Pause finishes the current short batch; resume never skips
/// candidates still awaiting CPU verification, including when the GPU is in use.
/// </summary>
public sealed class SearchHistory
{
    public const string CurrentPredictorRevision="run-source-preview-10-chest-gold";
    private sealed class Job(SavedSearch data)
    {
        public readonly object Gate = new();
        public SavedSearch Data = data;
        public bool PauseRequested;
        public Task? Worker;
        public CancellationTokenSource? Stop;
        public readonly Lazy<SearchOddsEstimate> Estimate = new(() => SearchOddsPredictor.Estimate(data.Criteria));
        public string? OddsKey;
    }
    private readonly object _gate = new();
    private readonly Dictionary<string, Job> _jobs = new();
    private readonly GpuSearchPlanner _planner;
    private readonly OddsSampler _sampler;
    private readonly Func<GameRules, string> _versionOf;
    public static JsonSerializerOptions CreateJsonOptions() => new(JsonSerializerDefaults.Web)
    {
        IgnoreReadOnlyProperties = true,
        Converters = { new SavedUnlockConverter(), new SavedRulesConverter() },
    };
    private readonly JsonSerializerOptions _json = CreateJsonOptions();
    public string DirectoryPath { get; }
    public Action<SearchCriteria>? ValidateRunCompatibility { get; init; }

    public SearchHistory(string directory, GpuSearchPlanner planner, string gameVersion)
        : this(directory, planner, _ => gameVersion) { }

    /// <param name="versionOf">The game version each branch's searches are stamped with.</param>
    public SearchHistory(string directory, GpuSearchPlanner planner, Func<GameRules, string> versionOf)
    {
        DirectoryPath = Path.GetFullPath(directory);
        _planner = planner;
        _sampler = new OddsSampler(planner);
        _versionOf = versionOf;
        Directory.CreateDirectory(DirectoryPath);
        foreach (string file in Directory.EnumerateFiles(DirectoryPath, "*.json"))
        {
            try
            {
                var saved = ReadSaved(File.ReadAllText(file), _json);
                if (saved is null || saved.Format != 1 || !Guid.TryParseExact(saved.Id, "N", out _)) continue;
                if (saved.Status is "running" or "stopping") saved = saved with { Status = "paused" };
                _jobs[saved.Id] = new Job(saved);
            }
            catch (Exception ex) when (ex is IOException or JsonException or NotSupportedException or ArgumentException)
            {
                Console.Error.WriteLine($"Could not load saved search {Path.GetFileName(file)}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Reads a saved search. Files from before branches existed name none; all of them were made
    /// on v0.111, which is main, so that is what they are read as. The file itself is not touched.
    /// </summary>
    public static SavedSearch? ReadSaved(string text, JsonSerializerOptions options)
    {
        var node = JsonNode.Parse(text);
        if (node?["criteria"]?["context"] is JsonObject context && !context.ContainsKey("rules"))
            context["rules"] = GameRules.Main.Slug;
        return node.Deserialize<SavedSearch>(options);
    }

    public object[] List()
    {
        lock (_gate) return _jobs.Values.Select(j => { lock (j.Gate) return j.Data; })
            .OrderByDescending(d => d.Updated).Select(d => Summary(d)).ToArray();
    }

    private static object Summary(SavedSearch d) => new
    {
        d.Id, d.Name, d.Status, d.Updated, d.Engine, d.Error,
        d.GameVersion, branch = d.Criteria.Rules.Slug,
        found = d.Seeds.Length, d.Target, d.Seconds,
        start = d.Start.ToString(), next = d.Next.ToString(), end = d.End.ToString(),
        scanned = (d.Next - d.Start).ToString(), total = (d.End - d.Start).ToString(),
    };

    private string OddsKey(SearchCriteria criteria) => JsonSerializer.Serialize(criteria, _json);

    /// <summary>Clear the background sample away, for anything that wants the computer to itself.</summary>
    public void StopSampling() => _sampler.Stop();

    /// <summary>The estimate for these settings so far, with its large sample started or kept going.</summary>
    public SearchOddsEstimate SampleOdds(SearchCriteria criteria, CancellationToken ct)
    {
        string key = OddsKey(criteria);
        while (true)
        {
            // Held so that no search can start between the check and the sample.
            lock (_gate)
            {
                if (_jobs.Values.Any(j => j.Worker?.IsCompleted == false))
                    throw new ArgumentException("Stop the active search before estimating new settings.");
                if (_sampler.Continue(key) is { } estimate) return estimate;
            }
            QuickOdds(criteria, ct);
        }
    }

    /// <summary>The quick figure, or a better one if these settings have been sampled already.</summary>
    public SearchOddsEstimate QuickOdds(SearchCriteria criteria, CancellationToken ct)
    {
        // Another settings' sample would only slow this one down.
        _sampler.Stop();
        string key = OddsKey(criteria);
        if (_sampler.Known(key) is { } known) return known;
        var quick = SearchOddsPredictor.Estimate(criteria, ct);
        _sampler.Open(key, criteria, quick);
        return quick;
    }

    /// <summary>What the large sample made of a search's odds, or the quick figure if it never ran.</summary>
    private SearchOddsEstimate Odds(Job job) =>
        _sampler.Known(job.OddsKey ??= OddsKey(job.Data.Criteria)) ?? job.Estimate.Value;

    public object Get(string id)
    {
        var d = Read(id);
        var odds = Odds(Find(id));
        return new { summary = Summary(d), d.UiState, d.ResultsPerRun, count = d.ScanCount.ToString(),
            estimate = WithSpeed(odds, d.Criteria, d),
            observation = SearchPlanning.Observe(d.Next - d.Start, d.Seeds.Length, odds) };
    }

    /// <summary>Which kinds of requirement a search has. Searches asking for the same kinds run at about the same speed.</summary>
    private static HashSet<string> Shape(SearchCriteria c)
    {
        var shape = new HashSet<string>();
        void Has(string kind, bool present) { if (present) shape.Add(kind); }
        Has("items", c.RunItems.Count > 0); Has("streak", c.ChestStreak > 0); Has("total", c.ChestTotal > 0);
        Has("elites", c.EliteCount > 0); Has("gold", c.GoldTotal > 0);
        Has("act1", c.Act1 is not null); Has("neow", c.NeowCriteria.Count > 0); Has("payload", c.NeedsNeowPayloads || c.NeedsNeowRelicPayloads);
        Has("ancients", c.Ancients.Count > 0); Has("bosses", c.Bosses.Count > 0); Has("events", c.Events.Count > 0);
        Has("cards", c.Cards.Count > 0); Has("shops", c.ShopRelicsWanted.Count > 0); Has("chests", c.ChestRelicsWanted.Count > 0);
        Has("starting", c.StartingCards.Count > 0); Has("specialized", c.Specialized.Count > 0); Has("allstar", c.AllStar.Count > 0);
        Has("draft", c.Draft.Count > 0); Has("coop", c.PlayerCount > 1);
        return shape;
    }
    private static bool OnRoute(string kind) => kind is "items" or "streak" or "total" or "elites" or "gold";

    /// <summary>
    /// The speed to expect on this computer: this search's own once it has run, otherwise the saved
    /// search most like it, otherwise how fast the estimate's own sample went. Route searches run
    /// thousands of times slower than the rest, so the two are never compared.
    /// </summary>
    public SearchOddsEstimate WithSpeed(SearchOddsEstimate estimate, SearchCriteria criteria, SavedSearch? own = null)
    {
        static double? Speed(SavedSearch d) => d.Seconds >= 1 && d.Next > d.Start ? (d.Next - d.Start) / d.Seconds : null;
        if (own is not null && Speed(own) is { } measured) return estimate with { SeedsPerSecond = measured };
        var shape = Shape(criteria); var route = shape.Where(OnRoute).ToHashSet();
        SavedSearch[] saved;
        lock (_gate) saved = _jobs.Values.Select(j => j.Data).ToArray();
        var best = saved.Where(d => Speed(d) is not null)
            .Select(d => (Data: d, Shape: Shape(d.Criteria)))
            .Where(x => route.SetEquals(x.Shape.Where(OnRoute)))
            .OrderByDescending(x => x.Shape.Intersect(shape).Count() / (double)Math.Max(1, x.Shape.Union(shape).Count()))
            .ThenByDescending(x => x.Data.Updated).Select(x => x.Data).FirstOrDefault();
        return best is null ? estimate : estimate with { SeedsPerSecond = Speed(best) };
    }

    public bool IsRunning
    {
        get { lock (_gate) return _jobs.Values.Any(j => j.Worker?.IsCompleted == false); }
    }

    public SavedSearch Read(string id)
    {
        var j = Find(id);
        lock (j.Gate) return j.Data;
    }

    private Job Find(string id)
    {
        lock (_gate) return _jobs.TryGetValue(id, out var j) ? j : throw new ArgumentException("Saved search not found.");
    }

    public string Create(SearchCriteria criteria, JsonElement uiState, string? name, ulong start, ulong count, int results)
    {
        SeedSearcher.Validate(criteria);
        ValidateRunCompatibility?.Invoke(criteria);
        ValidateRange(start, count);
        if (results is < 1 or > 10000) throw new ArgumentException("Choose between 1 and 10,000 results.");
        var data = new SavedSearch
        {
            Id = Guid.NewGuid().ToString("N"), GameVersion = _versionOf(criteria.Rules),
            PredictorRevision = CurrentPredictorRevision,
            Name = string.IsNullOrWhiteSpace(name) ? $"Search {DateTimeOffset.Now:g}" : name.Trim()[..Math.Min(name.Trim().Length, 100)],
            Criteria = criteria, UiState = uiState.Clone(), Start = start, Next = start, End = start + count,
            ScanCount = count, ResultsPerRun = results, Target = results,
        };
        lock (_gate)
        {
            EnsureIdle();
            _sampler.Stop();
            var job = new Job(data);
            _ = job.Estimate.Value;
            Save(data);
            _jobs.Add(data.Id, job);
            Launch(job);
        }
        return data.Id;
    }

    public void Resume(string id, ulong? count = null, int? results = null, bool replan = false)
    {
        lock (_gate)
        {
            EnsureIdle();
            _sampler.Stop();
            var job = Find(id);
            lock (job.Gate)
            {
                var d = job.Data;
                if (d.GameVersion != _versionOf(d.Criteria.Rules)) throw new ArgumentException("This search was saved for a different game build. Start a new search with these settings.");
                if(d.Criteria.RunItems.Count>0 && d.PredictorRevision!=CurrentPredictorRevision
                    || d.PredictorRevision is null && d.Criteria.NeowPicks.Any(p=>p.RelicSlug=="scroll_boxes"))
                    throw new ArgumentException("This saved search predates the current route/gold or Scroll Boxes predictor. Keep its saved seeds and start a new search with the same settings.");
                SeedSearcher.Validate(d.Criteria);
                ValidateRunCompatibility?.Invoke(d.Criteria);
                ulong scanCount = count ?? d.ScanCount;
                int perRun = results ?? d.ResultsPerRun;
                if (perRun is < 1 or > 10000) throw new ArgumentException("Choose between 1 and 10,000 results.");
                ulong end = d.End;
                if (replan || scanCount != d.ScanCount || d.Next == end)
                { ValidateRange(d.Next, scanCount); end = d.Next + scanCount; }
                d = d with { End = end, ScanCount = scanCount, ResultsPerRun = perRun,
                    Target = checked(d.Seeds.Length + perRun), Error = null };
                _ = job.Estimate.Value;
                Save(d);
                job.Data = d;
                Launch(job);
            }
        }
    }

    public void Pause(string id)
    {
        var job = Find(id);
        lock (job.Gate)
        {
            if (job.Worker?.IsCompleted != false) return;
            job.PauseRequested = true;
            if(job.Data.Criteria.RunItems.Count>0 || job.Data.Criteria.ChestStreak>0 || job.Data.Criteria.ChestTotal>0 || RouteGoals.Wanted(job.Data.Criteria)) job.Stop?.Cancel();
            job.Data = job.Data with { Status = "stopping" };
        }
    }

    private void EnsureIdle()
    {
        if (_jobs.Values.Any(j => j.Worker?.IsCompleted == false))
            throw new ArgumentException("Stop the active search before starting another one.");
    }

    private static void ValidateRange(ulong start, ulong count)
    {
        ulong space = SeedCodec.SpaceSize()!.Value;
        if (count == 0 || count > long.MaxValue || start >= space || count > space - start)
            throw new ArgumentException("The requested scan is outside the seed space.");
    }

    private void Launch(Job job)
    {
        job.Stop?.Dispose(); job.Stop=new CancellationTokenSource();
        job.PauseRequested = false;
        job.Data = job.Data with { Status = "running", Updated = DateTimeOffset.UtcNow };
        Save(job.Data);
        job.Worker = Task.Run(() => Run(job));
    }

    private void Run(Job job)
    {
        ulong batchSize = (ulong)Math.Min(256, job.Data.ResultsPerRun);
        // This run's own pace. The saved totals may be from a GPU that is not ready this time.
        double ranFor = 0; ulong ranSeeds = 0; int ranFound = 0;
        try
        {
            while (true)
            {
                SavedSearch d;
                lock (job.Gate)
                {
                    d = job.Data;
                    if (job.PauseRequested)
                    {
                        d = d with { Status = "paused", Updated = DateTimeOffset.UtcNow };
                        Save(d); job.Data = d; return;
                    }
                }
                ulong span = Math.Min(batchSize, d.End - d.Next);
                ValidateRunCompatibility?.Invoke(d.Criteria);
                var watch = Stopwatch.StartNew();
                // The CPU opens every search and keeps it until the GPU is ready. An easy one is over
                // before a kernel could have been compiled; any other moves over between two batches.
                var (plan, cores) = StagedSearch.Next(_planner, d.Criteria, d.Next, span, d.Seconds,
                    StagedSearch.SecondsLeft(ranFor, ranSeeds, ranFound, d.End - d.Next, d.Target - d.Seeds.Length),
                    CancellationToken.None, null, out var candidates);
                bool accelerated = plan == GpuPlan.Ready;
                var hits = SeedSearcher.Search(d.Criteria, d.Next, span, int.MaxValue,
                    cancellationToken: job.Stop!.Token, candidateIndices: candidates, maxCores: cores).Select(h => h.Seed).Order(StringComparer.Ordinal).ToArray();
                job.Stop.Token.ThrowIfCancellationRequested();
                double seconds = watch.Elapsed.TotalSeconds;
                ranFor += seconds; ranSeeds += span; ranFound += hits.Length;
                lock (job.Gate)
                {
                    int found = d.Seeds.Length + hits.Length;
                    string status = job.PauseRequested ? "paused" : found >= d.Target ? "ready"
                        : d.Next + span == d.End ? "complete" : "running";
                    var next = d with
                    {
                        Next = d.Next + span, Seeds = d.Seeds.Concat(hits).ToArray(),
                        Seconds = d.Seconds + seconds, Status = status, Updated = DateTimeOffset.UtcNow,
                        Engine = accelerated ? $"GPU: {_planner.Status.DeviceName}" : "CPU",
                    };
                    Save(next); // Publish the cursor only after its matches are durable.
                    job.Data = next;
                    if (status != "running") return;
                }
                // Aim for a quarter-second pause latency, or a second on the GPU: each batch ends in a
                // save that waits for the disk, which at a quarter second costs a fifth of the speed.
                // Limit growth and dense-match overshoot.
                ulong maximumBatch = accelerated ? 4 * (ulong)GpuSeedScan.DefaultTileSize : 262144;
                double byTime = span * (accelerated ? 1.0 : 0.25) / Math.Max(seconds, 0.001);
                double byHits = hits.Length == 0 ? maximumBatch : span * (double)Math.Max(1, d.Target - d.Seeds.Length - hits.Length) / hits.Length;
                batchSize = (ulong)Math.Clamp(Math.Min(byTime, byHits), 1, Math.Min(maximumBatch, (double)span * 4));
            }
        }
        catch(OperationCanceledException) when(job.PauseRequested)
        {
            // An expensive route can be cancelled inside a seed. Discard the incomplete batch;
            // its original cursor is still durable and Resume will safely repeat that batch.
            lock(job.Gate)
            {
                job.Data=job.Data with {Status="paused",Updated=DateTimeOffset.UtcNow};
                Save(job.Data);
            }
        }
        catch (Exception ex)
        {
            lock (job.Gate)
            {
                job.Data = job.Data with { Status = "error", Error = ex.Message, Updated = DateTimeOffset.UtcNow };
                try { Save(job.Data); } catch (Exception failed) when (failed is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private void Save(SavedSearch data)
    {
        string path = Path.Combine(DirectoryPath, data.Id + ".json"), temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, data, _json);
            file.Flush(flushToDisk: true);
        }
        // OneDrive and virus scanners hold a file for a moment after it changes, and a search should
        // outlive that. Nothing has moved on yet: the cursor is only published once this returns.
        for (int attempt = 1; ; attempt++)
        {
            try { File.Move(temp, path, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 8) { Thread.Sleep(25 << attempt - 1); }
        }
    }

    /// <summary>A branch is saved by name, not as the tables it stands for.</summary>
    private sealed class SavedRulesConverter : JsonConverter<GameRules>
    {
        public override GameRules Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            GameRules.Parse(reader.GetString()) ?? throw new JsonException("Unknown game branch.");
        public override void Write(Utf8JsonWriter writer, GameRules value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Slug);
    }

    private sealed class SavedUnlockConverter : JsonConverter<UnlockState>
    {
        public override UnlockState Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            var state = UnlockCode.Decode(root.GetProperty("code").GetString())
                ?? throw new JsonException("Unsupported unlock code.");
            return state with { DiscoveredActs = root.GetProperty("acts").EnumerateArray()
                .Select(a => a.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase) };
        }
        public override void Write(Utf8JsonWriter writer, UnlockState value, JsonSerializerOptions options)
        {
            writer.WriteStartObject(); writer.WriteString("code", UnlockCode.Encode(value));
            writer.WritePropertyName("acts"); JsonSerializer.Serialize(writer, value.DiscoveredActs, options);
            writer.WriteEndObject();
        }
    }
}

public sealed record NewSearchRequest(string Query, JsonElement UiState, string? Name);
public sealed record EstimateSearchRequest(string Query);
public sealed record PlanSearchRequest(double ProbabilityLow, double ProbabilityHigh, int Matches,
    double Confidence, double Count, double? SeedSpace);
public sealed record ResumeSearchRequest(string? Count, int? Results, bool Replan = false);

public static class SearchHistoryApi
{
    public static void MapSearchHistory(this WebApplication app, SearchHistory history)
    {
        var routes = app.MapGroup("/api/searches");
        routes.MapPost("/plan", (PlanSearchRequest request) => Guard(() => Results.Json(SearchPlanning.Plan(
            request.ProbabilityLow, request.ProbabilityHigh, request.Matches, request.Confidence, request.Count, request.SeedSpace))));
        routes.MapPost("/estimate", async (EstimateSearchRequest request, IConfiguration config, CancellationToken ct) =>
        {
            try
            {
                if (request.Query.Length > 100_000) throw new ArgumentException("Search settings are too large.");
                if (history.IsRunning) throw new ArgumentException("Stop the active search before estimating new settings.");
                var q = new QueryCollection(QueryHelpers.ParseQuery(request.Query));
                var (criteria, _, _) = Query.BuildCriteria(q, config["Saves:Directory"]);
                history.ValidateRunCompatibility?.Invoke(criteria);
                var estimate = await Task.Run(() => history.QuickOdds(criteria, ct), ct);
                return Results.Json(history.WithSpeed(estimate, criteria));
            }
            catch (Exception ex) when (ex is ArgumentException or OverflowException)
            { return Results.BadRequest(new { error = ex.Message }); }
        });
        // Asked again and again by a page that is showing these settings. The sample runs only while it is.
        routes.MapPost("/estimate/sample", async (EstimateSearchRequest request, IConfiguration config, CancellationToken ct) =>
        {
            try
            {
                if (request.Query.Length > 100_000) throw new ArgumentException("Search settings are too large.");
                var q = new QueryCollection(QueryHelpers.ParseQuery(request.Query));
                var (criteria, _, _) = Query.BuildCriteria(q, config["Saves:Directory"]);
                history.ValidateRunCompatibility?.Invoke(criteria);
                var estimate = await Task.Run(() => history.SampleOdds(criteria, ct), ct);
                return Results.Json(history.WithSpeed(estimate, criteria));
            }
            catch (Exception ex) when (ex is ArgumentException or OverflowException)
            { return Results.BadRequest(new { error = ex.Message }); }
        });
        routes.MapGet("", () => Results.Json(new { searches = history.List(), directory = history.DirectoryPath }));
        routes.MapPost("", (NewSearchRequest request, IConfiguration config) => Guard(() =>
        {
            if (request.Query.Length > 100_000 || request.UiState.GetRawText().Length > 100_000)
                throw new ArgumentException("Search settings are too large.");
            var q = new QueryCollection(QueryHelpers.ParseQuery(request.Query));
            var (criteria, _, _) = Query.BuildCriteria(q, config["Saves:Directory"]);
            ulong count = Query.ULong(q, "count") ?? 5_000_000;
            ulong space = SeedCodec.SpaceSize(criteria.SeedLength)!.Value;
            if (count == 0 || count > space || count > long.MaxValue) throw new ArgumentException("The requested scan is outside the seed space.");
            return Results.Json(new { id = history.Create(criteria, request.UiState, request.Name,
                Query.ULong(q, "start") ?? Query.RandomStart() % (space - count + 1), count,
                checked((int)(Query.ULong(q, "results") ?? 25))) });
        }));
        routes.MapGet("/{id}", (string id) => Guard(() => Results.Json(history.Get(id))));
        routes.MapPost("/{id}/pause", (string id) => Guard(() => { history.Pause(id); return Results.Ok(); }));
        routes.MapPost("/{id}/resume", (string id, ResumeSearchRequest request) => Guard(() =>
        {
            ulong? count = null;
            if (request.Count is not null)
            {
                if (!ulong.TryParse(request.Count, out var parsed)) throw new ArgumentException("Seed count must be a whole number.");
                count = parsed;
            }
            history.Resume(id, count, request.Results, request.Replan); return Results.Ok();
        }));
        routes.MapGet("/{id}/results", (string id, int? offset, int? limit) => Guard(() =>
        {
            var d = history.Read(id); var c = d.Criteria;
            var seeds = d.Seeds.Skip(Math.Max(0, offset ?? 0)).Take(Math.Clamp(limit ?? 20, 1, 100));
            return Results.Json(seeds.Select(seed => Predictions.Describe(c.Rules, seed, c.PlayerCount, c.Characters,
                ascension: c.Ascension, unlocks: c.Unlocks, extraChestPicks: c.ExtraChestPicks,
                priorDraws: c.RewardPriorDraws(), playerUnlocks: c.PlayerUnlocks, modifiers: c.Modifiers,
                characterCardPools: c.CharacterCardPools, bonesTakers: c.BonesPickSlots(),
                runCriteria: c)).ToArray());
        }));
        routes.MapGet("/{id}/seeds.txt", (string id) => Guard(() => Results.File(
            System.Text.Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, history.Read(id).Seeds)),
            "text/plain", $"seeds-{id}.txt")));
    }

    private static IResult Guard(Func<IResult> action)
    {
        try { return action(); }
        catch (Exception ex) when (ex is ArgumentException or OverflowException or IOException)
        { return Results.BadRequest(new { error = ex.Message }); }
    }
}
