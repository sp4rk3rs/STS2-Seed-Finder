using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Neow;

namespace Sts2.SeedFinder.Web;

/// <summary>
/// One search for each set of GPU kernels worth having ready before it is asked for. Only which
/// kernels they need matters; nobody runs them. Anything else compiles when first searched for,
/// on the CPU's time.
/// </summary>
public static class WarmUp
{
    private static readonly SearchCriteria Solo = new()
    {
        Context = new NeowContext { Rules = GameRules.Beta, PlayerCount = 1 },
        Characters = [Character.Ironclad],
    };

    public static readonly SearchCriteria[] Searches =
    [
        Solo with { ShopRelicsWanted = [new(0, "orrery")] },        // shop and chest relics
        Solo with { Relic = NeowRelics.Find("silken_tress") },      // Neow, cards, bosses, events
        Solo with { ChestStreak = 5 },
    ];
}
