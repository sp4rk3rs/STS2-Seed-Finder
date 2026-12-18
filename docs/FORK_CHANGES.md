# Fork changes

This fork is based on
[AlejandroGA-GHUB/StS2-Multiplayer-Seed-Finder](https://github.com/AlejandroGA-GHUB/StS2-Multiplayer-Seed-Finder)
at **v2.1.1** (commit `82f9166`, game v0.111.1 main and v0.115.0 beta). The upstream history is
kept intact in git, and everything added here sits on top of it. The original author's MIT
license and copyright notice are unchanged in [LICENSE](../LICENSE).

## Searches

### Chests in a row and chests in total

`Core/ChestStreak.cs`, `Core/ChestTotal.cs`, `Gpu/ChestStreakFilter.cs`

- Find seeds with at least N treasure chests in a row on one route through an act, optionally
  counting Juzu Bracelet.
- Find seeds with at least N chests in total on one route.
- Both walk the generated map rather than simulating a run, and the two cannot be asked together.
- Streak searches have a GPU pre-filter, since a run of narrow windows rules out most seeds
  cheaply. A total has no such test, so the planner declines a total-only GPU search and the
  tests assert that no stage narrows it wrongly.

### Card rewards: ALL / ANY and copy counts

- Card rewards can be matched without assigning a fight. **All selected cards** needs every card
  somewhere among the first three rewards; **Any selected card** needs at least one per player.
- **+ / −** asks for a minimum number of copies. Exact fight positions can repeat a card.
- Copy-count searches compile a separate GPU kernel, so the original kernel's speed is unchanged.

### Draft and Insanity starting cards

`Core/Modifiers/StartingDeckGenerator.cs`, `Gpu/StartingFilter.cs`, `Gpu/DraftJump.cs`

- Search the **Draft** and **Insanity (30 random cards)** custom modifiers by the starting cards
  they hand each player, with ALL/ANY and copy counts. Draft checks that every requested copy can
  really be taken, one pick per round.
- A GPU pre-filter follows the modifiers' draw order. Core still checks every candidate.
- An exact RNG jump skips Draft's 60 RNG advances when checking Specialized.

### Route search preview (experimental)

`Core/RunSearch.cs`, `Core/Route*.cs`, `Core/UnknownRoomState.cs`, `wwwroot/route-visual.js`

- Searches for one route through Acts 1 to 3 that collects requested cards and relics from
  combat rewards, elites, shops, chests, supported Neow payloads and Ancients.
- Shop purchases are checked against a per-player gold budget (Neow gold, ascension-adjusted
  combat gold, earlier spending, Old Coin).
- Concrete deck checks for Standard, Draft, Insanity and Specialized.
- Opt-in non-event unknown rooms (fights, shops and treasure). Event outcomes are rejected.
- The result shows the route on the real map, with each choice it depends on.

**Limits:** events, broad HP/potion/inventory state, most relic side effects and Kaleidoscope
cards are not modelled, and the assembled route predictor has not been checked against a played
run. Combat survival is always up to the player. Treat a route as a strong lead, not a guarantee.

### Dread mode

A **Standard / Dread** switch with the lobby settings. Dread is the game's own mode, not a
modifier, and a Dread run generates exactly like an Ascension 10 Standard run, so the switch pins
the ascension at 10 and prevents searches that no Dread run could produce.

## Saved searches and seeds

`Web/SearchHistory.cs`, `Web/FavoriteSeeds.cs`

- Every search is saved to disk with its criteria, unlock state, checked range and matches.
- **Stop & save** finishes the current short batch and saves every match. **Resume** continues
  from the next unchecked seed, so no seed is checked twice. A finished range resumes into the
  next range of the same size.
- **Export seeds** downloads all saved matches, including ones not yet shown.
- History is stored in a `search-history` folder next to the web server by default; override
  with `--SearchHistory:Directory <path>`. Use one server per history folder.
- **Saved fun seeds:** bookmark a result with a name and notes, then search, edit, inspect, copy,
  remove and restore. Stored in `favorites/seeds.json` inside the history folder.
- Searches from a different game version are not resumed.

## Odds and planning

`Core/SearchOddsPredictor.cs`, `Core/SearchPlanning.cs`, `Core/RequirementInsights.cs`,
`Core/CopyOdds.cs`

- A **match estimate** panel shows the odds, average seeds to the first match, seeds for a 95%
  chance, the chance within the current scan size, and (after scanning) the expected time at the
  measured speed. Draft and Insanity use exact models; other filters use a 4,096-seed sample.
  A zero-hit sample reports uncertainty rather than inventing odds.
- A **difficulty bar** (logarithmic, full red at one trillion seeds per match).
- **Observed vs predicted** with a 95% Jeffreys interval and a mismatch flag that only fires on
  20+ matches.
- **"What makes this search difficult?"** previews the effect of dropping each requirement.
- **50 / 95 / 99% scan sizing** for the requested number of results; Resume applies it from the
  next unchecked seed.

## Results view

- Redesigned result cards that are easier to scan, with expandable details for starting cards,
  routes and chest streaks.

## Speed

- GPU searches pass a startup arithmetic self-test and fall back to CPU on a failing device.
- OpenCL signed-overflow fix (`Gpu/OpenClWrappingArithmetic.cs`), so GPU acceleration stays on
  where it was previously disabled.
- Saved GPU searches size their checkpoint batches adaptively from the measured scan speed.
- A quick first-stage GPU filter (`Gpu/QuickFilter.cs`, `Gpu/QuickStage.cs`) and faster card
  matching (`Core/Cards/CardMatchPlan.cs`).
- A second GPU speed pass (December 2026) on the main search kernels and route search.

### Speed compared with the original v2.1.1

Measured on 2026-12-17 on one laptop (Ryzen 9 6900HS, Radeon RX 6700S 4 GB, OpenCL device
gfx1032, .NET SDK 10.0.100). The original is the unmodified v2.1.1 release source, built with
`dotnet build src\Sts2.SeedFinder.Cli -c Release`; this fork was built the same way. Both ran the
same `sts2seed` command with `--branch beta --start 1000000 --results 1000000 --players 2` plus
the search's own flags, three runs each, alternating builds. Times are whole-process wall time
(startup, GPU setup, scan and printing), median of three. Another GPU search was running on the
same machine for part of the session, so some runs were under load.

**The original's GPU path found no matches on this machine.** For all six searches below it
reported "0 seed(s)" and exited normally, while its own CPU mode and this fork (CPU and GPU) found
the same, non-zero set of seeds. Only a simple Draft + chest relic search worked on its GPU path.
So on this machine the original gets these searches right only on the CPU:

| Search | Original, CPU (correct) | This fork, GPU | Gain |
|---|---:|---:|---:|
| Eight Draft cards + Specialized | 1.00M seeds/s | 21.1M seeds/s | 21x |
| Four Draft cards + chest relic + boss | 219K seeds/s | 7.9M seeds/s | 36x |
| Ancient relic + two bosses + chest relic | 46.5K seeds/s | 8.6M seeds/s | 186x |
| Neow relics for two players + two bosses | 926K seeds/s | 14.4M seeds/s | 16x |
| Shop relics for two players + two bosses | 98.5K seeds/s | 15.0M seeds/s | 152x |
| Card rewards for two players + bosses + chest relic | 1.45M seeds/s | 18.9M seeds/s | 13x |

Fork GPU runs scanned 200M seeds; original CPU runs scanned 5M. The fork's figures include 3 to
13 seconds of fixed startup per run, so longer scans run faster than shown (the saved-search
benchmark below measures the scan itself and reaches billions of seeds/s).

With the GPU turned off (`STS2_GPU=off`, 5M seeds) both builds found identical seeds, and the fork
was 1.02x to 1.41x faster. On the one search the original's GPU handled correctly (two Draft cards
+ chest relic, 5M seeds, 71,596 matches, identical in both), the fork was 1.35x faster, a figure
held down by printing tens of thousands of matches.

### Speed compared with the earlier build

Measured on 2026-12-17 with the test project's benchmark
(`Sts2.SeedFinder.Tests --bench searches only=<id> count=<n>`) on saved searches, one search at a
time, on the same laptop GPU, otherwise idle. Each search
scanned the same seed range in both builds and found exactly the same matches. "Before" is this
fork's build from just before the speed pass, which already held the October speedups listed
further down. This benchmark leaves out process startup, so its figures are far higher than the
whole-process times in the table above.

| Search | Before | Now | Gain |
|---|---:|---:|---:|
| Ancient + shop + chest relic | 16.1M seeds/s | 7.02B seeds/s | 437x |
| Claw x10 | 43.8M seeds/s | 4.85B seeds/s | 111x |
| Draft cards + chest relic | 40.0M seeds/s | 3.24B seeds/s | 81x |
| Draft cards + ancient, boss and chest relics | 44.9M seeds/s | 1.79B seeds/s | 40x |
| Nine Draft cards + Specialized | 207M seeds/s | 5.40B seeds/s | 26x |
| Eight Draft cards + Specialized | 328M seeds/s | 5.34B seeds/s | 16x |
| Seven chests in a row | 541M seeds/s | 3.01B seeds/s | 5.6x |
| Shop only | 5.41M seeds/s | 7.64M seeds/s | 1.4x |
| Route search (Mind Blast route, GPU) | 129K seeds/s | 62.1M seeds/s | 481x |
| Route search (Chemical X route, CPU) | 267 seeds/s | 39.8K seeds/s | 149x |

Installed and run through the normal app, the same build ran three other saved searches at 1.9B
to 3.3B seeds/s, against 488M to 529M before. Shop-only searches were not part of the speed pass
and barely changed.

### October speedups

Earlier measurements on the same machine (three-run medians, identical matches before and after):

| Search | Before | After |
|---|---:|---:|
| Eight Draft cards + Specialized | 387M seeds/s | 803M seeds/s |
| Five Draft cards + Specialized | 398M seeds/s | 789M seeds/s |
| Eight Draft cards only | 88M seeds/s | 309M seeds/s |
| Eight Insanity cards + Specialized | 1.07B seeds/s | 1.37B seeds/s |

Speeds depend heavily on the GPU and the search.

## Data tables

`Core/Cards/RunCardData.*.json`, `Core/Cards/RunDeckData.*.json`, `Core/Acts/RunRelicData.*.json`

Per-branch tables of card, starting-deck and relic facts (names, pools, rarities, prices) used by
route search. Like upstream's existing pool tables they hold identifiers and numbers only, no game
text, art or code, and `sts2seed --refresh` regenerates them from your own install
(`Cli/Tools/RouteData.cs`).

## Tests

`tests/Sts2.SeedFinder.Tests` is a new console test project:

```
dotnet run -c Release --project tests/Sts2.SeedFinder.Tests            # core checks
dotnet run -c Release --project tests/Sts2.SeedFinder.Tests -- <flag>
```

Flags: `--chest-streak`, `--chest-total`, `--pause`, `--quick`, `--gpu`, `--odds`, `--planning`,
`--copies`, `--favorites`, `--run-search`, `--routes`, `--reward-state`, `--gold-budget`,
`--gold-components`, `--deck-state`, `--draft-deck`, `--unknown-rooms`, `--unknown-components`,
`--chest-owners`, `--bench`, `--ceiling`. Add `--beta` to test the beta branch's rules.

Most suites read the installed game, and `--gpu` needs a supported GPU. Node checks for the web
page: `node tests/form-implications.cjs` and `node tests/route-visual.cjs`.

## Not included

This fork's repository holds source code only. It contains no game art, text or decompiled code
(the app still reads art and descriptions from your own install at run time, as upstream does),
and none of the author's saved searches, save files or local build logs.
