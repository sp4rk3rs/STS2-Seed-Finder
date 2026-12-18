using System.Text.Json;

namespace Sts2.SeedFinder.Core;

/// <summary>
/// Reads the route solver's embedded metadata. One file per game branch, since a content patch
/// moves both the pools and the hooks; <c>sts2seed --refresh</c> writes the installed branch's.
/// </summary>
internal static class RouteMetadata
{
    public static T Read<T>(string name, GameBranch branch)
    {
        string resource = $"{name}.{branch}.json";
        using var stream = typeof(RouteMetadata).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing route metadata {resource}.");
        return JsonSerializer.Deserialize<T>(stream)!;
    }
}
