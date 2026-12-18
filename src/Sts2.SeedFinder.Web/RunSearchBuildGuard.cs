using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Install;

namespace Sts2.SeedFinder.Web;

public static class RunSearchBuildGuard
{
    public static void Validate(SearchCriteria criteria,GameInstall.Release installed,VerifiedBuild verified)
    {
        if(criteria.RunItems.Count==0 && criteria.ChestStreak==0 && criteria.ChestTotal==0 && !RouteGoals.Wanted(criteria))return;
        if(DriftReport.For(installed,verified).Drift==Drift.Logic)
            throw new ArgumentException($"Run-source search targets {verified.Version}; the installed game is {installed.Version ?? "a different build"} and its game logic differs. Restore the supported game build and restart the app before searching. Saved searches and favorites remain available.");
    }
}
