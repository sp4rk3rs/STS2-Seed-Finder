using Sts2.SeedFinder.Core;

/// <summary>
/// The game branch the regressions run against: main unless <c>--beta</c> is passed. Every suite
/// runs on both, since they share the code and differ in tables and draw order.
/// </summary>
internal static class Branch
{
    public static GameRules Rules { get; set; } = GameRules.Main;
}
