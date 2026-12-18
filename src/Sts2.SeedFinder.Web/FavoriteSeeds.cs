using System.Text.Json;
using Sts2.SeedFinder.Core;

namespace Sts2.SeedFinder.Web;

public sealed record FavoriteSeed(string Id, string Seed, string Name, string Notes, JsonElement UiState,
    string GameVersion, DateTimeOffset Created, DateTimeOffset Updated, bool Removed = false);
public sealed record SaveFavoriteRequest(string Seed, string? Name, string? Notes, JsonElement UiState, string? Id = null);

/// <summary>Named seed bookmarks, stored independently of search checkpoints.</summary>
public sealed class FavoriteSeeds
{
    private readonly object _gate=new();
    private readonly string _file;
    private readonly Func<string?,string> _versionOf;
    private readonly JsonSerializerOptions _json=new(JsonSerializerDefaults.Web);
    private FavoriteSeed[] _items;
    public FavoriteSeeds(string directory,string gameVersion) : this(directory,_=>gameVersion) {}
    /// <param name="versionOf">The game version for a branch slug, or for the default branch when null.</param>
    public FavoriteSeeds(string directory,Func<string?,string> versionOf)
    {
        Directory.CreateDirectory(directory);
        _file=Path.Combine(Path.GetFullPath(directory),"seeds.json");_versionOf=versionOf;
        // Preserve a damaged file and report it; never overwrite a collection we could not read.
        _items=File.Exists(_file) ? JsonSerializer.Deserialize<FavoriteSeed[]>(File.ReadAllText(_file),_json)
            ?? throw new JsonException("Saved seed collection is empty or damaged.") : [];
    }
    public FavoriteSeed[] List() {lock(_gate)return _items.OrderByDescending(x=>x.Updated).ToArray();}
    public FavoriteSeed Save(SaveFavoriteRequest request)
    {
        string seed=SeedCodec.Canonicalize(request.Seed),name=request.Name?.Trim() ?? "",notes=request.Notes?.Trim() ?? "";
        if(!SeedCodec.IsValid(seed)||seed.Length>128)throw new ArgumentException("Enter a valid seed.");
        if(name.Length>100||notes.Length>2000||request.UiState.ValueKind!=JsonValueKind.Object||request.UiState.GetRawText().Length>100_000)
            throw new ArgumentException("Use a name up to 100 characters and notes up to 2,000 characters.");
        string version=_versionOf(request.UiState.TryGetProperty("branch",out var branch)&&branch.ValueKind==JsonValueKind.String
            ? branch.GetString() : null);
        lock(_gate)
        {
            var previous=request.Id is {} id ? _items.FirstOrDefault(x=>x.Id==id)
                ?? throw new ArgumentException("Saved seed not found.")
                : _items.FirstOrDefault(x=>x.Seed==seed&&x.GameVersion==version&&JsonElement.DeepEquals(x.UiState,request.UiState));
            var item=new FavoriteSeed(previous?.Id ?? Guid.NewGuid().ToString("N"),seed,name.Length==0?seed:name,notes,
                request.UiState.Clone(),previous?.GameVersion ?? version,previous?.Created ?? DateTimeOffset.UtcNow,DateTimeOffset.UtcNow);
            Commit(_items.Where(x=>x.Id!=item.Id).Append(item).ToArray());return item;
        }
    }
    public void SetRemoved(string id,bool removed)
    {
        lock(_gate)
        {
            if(!_items.Any(x=>x.Id==id))throw new ArgumentException("Saved seed not found.");
            Commit(_items.Select(x=>x.Id==id?x with {Removed=removed,Updated=DateTimeOffset.UtcNow}:x).ToArray());
        }
    }
    private void Commit(FavoriteSeed[] items)
    {
        string temp=_file+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(items,_json));File.Move(temp,_file,true);_items=items;
    }
}

public static class FavoriteSeedsApi
{
    public static void MapFavoriteSeeds(this WebApplication app,Func<FavoriteSeeds> store)
    {
        IResult Guard(Func<IResult> action)
        {
            try{return action();}
            catch(Exception ex) when(ex is ArgumentException or IOException or UnauthorizedAccessException or JsonException)
            {return Results.BadRequest(new {error=ex.Message});}
        }
        app.MapGet("/api/favorites",()=>Guard(()=>Results.Json(store().List())));
        app.MapPost("/api/favorites",(SaveFavoriteRequest request)=>Guard(()=>Results.Json(store().Save(request))));
        app.MapPost("/api/favorites/{id}/remove",(string id)=>Guard(()=>{store().SetRemoved(id,true);return Results.Ok();}));
        app.MapPost("/api/favorites/{id}/restore",(string id)=>Guard(()=>{store().SetRemoved(id,false);return Results.Ok();}));
    }
}
