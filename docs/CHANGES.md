# What changed, and how it works

StS2 Seed Finder starts from
[StS2 Multiplayer Seed Finder](https://github.com/AlejandroGA-GHUB/StS2-Multiplayer-Seed-Finder)
**v2.1.1** by Alejandro Gonzalez-Anleo Alonso (commit `82f9166`, game v0.111.1 main and v0.115.0
beta). Support for those game versions was already in v2.1.1. Everything below was added on top by
Parker. The original's history is kept in git, and its MIT license and copyright notice are in
[LICENSE](../LICENSE).

Paths are under `src/Sts2.SeedFinder.*` unless they start with `tests/`.

**Some background used throughout.** A seed decides everything through a few random number
streams. The original app works out what a seed gives by replaying those streams exactly as the
game does, without running the game. A search checks seeds one after another. On the GPU, cheap
tests run first over huge batches of seeds and only the survivors go to the CPU, which runs the
full, exact check. A GPU test is allowed to let a wrong seed through (the CPU will reject it) but
must never reject a right one. Every speedup below keeps that rule.

---

## Searches

### Chests in a row

`Core/ChestStreak.cs`, `Gpu/ChestStreakFilter.cs`

**What it does.** Finds seeds with a route that visits at least N treasure rooms in a row within
one act, counting the act's fixed treasure row plus ? rooms that turn out to be chests. Optionally
with Juzu Bracelet, in which case the route must also show where the bracelet comes from, and only
? rooms after it counts.

**How it works.** Whether a ? room is a chest depends on one run-wide random stream, how many ?
rooms you have already entered, and odds counters that reset each act. Shops are rolled last, so
nothing a shop does can change it. That means the question is just a walk over the map counting ?
rooms. No fights, rewards or events need simulating.

The odds make long streaks very rare: a ? is a chest only when its roll lands in a narrow window
just above the fight odds, and the fight odds rise by 0.1 after every ? that is not a fight. So
after the first chest, each roll has to sit at the very bottom of the next tenth. The search uses
that in two steps:

1. **Cheap test (GPU).** Reads about forty draws off the ? stream and asks whether a long enough
   run of narrow windows exists anywhere. It only checks every (N-1)th position, because any run
   of N windows must cover one of them, and it works in whole numbers with slightly widened
   windows so rounding can only let extra seeds through. This rejects almost every seed.
2. **Exact walk (CPU).** For survivors, walks the real generated maps and checks that a route can
   actually reach that chain of ? rooms.

### Chests in total

`Core/ChestTotal.cs`

**What it does.** Finds a route with at least N treasure rooms in total across the acts searched.

**How it works.** The same map walk as the streak, but a running total is carried from each act's
boss into the next act's map. A total has no cheap pre-test (chests spread over a run can add up
in any combination), so this search is limited by map generation: thousands of seeds a second
rather than billions. It is also far more likely to match. Over 400,000 solo seeds, 8 chests
matched 0.15% of seeds, 9 matched 0.01% and 10 matched none. Streak and total cannot be asked
together.

### Card rewards: ALL / ANY and copy counts

`Core/Cards/CardMatchPlan.cs`, `Core/SeedSearcher.cs`, `Gpu/Cards/CardFilter.cs`

**What it does.** You can ask for cards anywhere in a player's first three card rewards instead of
naming the exact fight. **All selected cards** needs every listed card to show up; **Any selected
card** needs at least one of them. The **+ / −** buttons ask for two or more copies of a card.

**How it works.** The pools, groups and card ids for a search are worked out once per search
instead of once per seed, then each seed's first three rewards are compared against that plan.
Copy-count searches use their own GPU kernel, so the original kernel keeps its speed.

### Draft and Insanity starting cards

`Core/Modifiers/StartingDeckGenerator.cs`, `Gpu/StartingFilter.cs`, `Gpu/DraftJump.cs`

**What it does.** Search the **Draft** (ten picks of three) and **Insanity** (thirty random cards)
custom modifiers by each player's starting cards, with ALL/ANY and copy counts.

**How it works.** The generator replays the modifiers' draws exactly: Draft offers ten independent
sets of three at base rarity odds, each set excluding its own repeats; Insanity makes thirty
uniform draws. For ALL, Draft also checks the cards can really be taken, which means one pick per
round, so two wanted cards in the same round cannot both count. The GPU pre-filter follows the
same draw order and stops a seed as soon as too many rounds have missed. When Specialized is
searched too, Draft's 60 discarded draws are skipped with an exact jump: the random generator's
step is linear over XOR, so a precomputed table gives the state 60 steps later directly.

### Route search preview (experimental)

`Core/RunSearch.cs`, `Core/Route*.cs`, `Core/UnknownRoomState.cs`, `Web/wwwroot/route-visual.js`

**What it does.** Finds one route through Acts 1 to 3 that collects the cards and relics you ask
for, from fight rewards, elites, shops, chests, supported Neow choices and Ancients. Shop
purchases must fit a per-player gold budget. Deck checks work for Standard, Draft, Insanity and
Specialized decks. ? rooms that become fights, shops or chests can be allowed. The result is drawn
on the real map with every choice it depends on.

**How it works.** It explores routes room by room. Each branch carries its own copy of everything
that decides later offers: the reward random streams, what is left in each relic bag, gold, and
the deck. Relic bags are shared cheaply: the shuffled order never changes, so every branch keeps
only one bit per relic for "still there". When two partial routes reach the same room in the same
state they are merged, which keeps the search from blowing up. Gold is checked in route order
(Neow gold, combat gold adjusted for ascension, earlier purchases, Old Coin).

**Limits.** Events, HP, potions, most relic side effects and Kaleidoscope cards are not modelled,
and the whole route predictor has not yet been checked against a played run. Surviving the fights
is up to you. Treat a route as a strong lead, not a guarantee.

### Elite and gold goals

`Core/RouteGoals.cs`, `Core/Cards/RunPotionData.*.json`

**What it does.** Ask for a route through the map with at least N elites, at least N gold for one
player, or both, on its own or together with the route search's cards and relics.

**How it works.** Elites depend only on the map, so the most a route can meet is a longest-path
count. Gold needs the reward stream: each fight's gold comes off the player's own stream, and how
many draws a fight uses depends on its potion roll, which is why potion tables were added. The
walk keeps, for each room, only the routes that no other route beats on both gold and elites.

### Dread mode

`Web/wwwroot/app.js`, `Core/SeedSearcher.cs`

A **Standard / Dread** switch. Dread is the game's own mode, not a modifier.
All its effects happen in combat, and it is always Ascension 10, so a Dread run generates exactly
like an A10 Standard run. The switch pins the ascension at 10 so you cannot set up a search no
Dread run could produce, and copied seeds are labelled "(Dread)".

---

## Saved searches and seeds

`Web/SearchHistory.cs`, `Web/FavoriteSeeds.cs`

**What it does.** Every search is saved to disk with its criteria, unlock state, checked range and
matches. **Stop & save** keeps every match so far. **Resume** carries on from the next unchecked
seed. **Export seeds** downloads every saved match. **Saved fun seeds** are bookmarks with a name
and notes that you can search, edit, inspect, copy, remove and restore.

**How it works.** A search runs in short batches. After each batch, one file write records the
batch's range as checked together with all of its matches, so the saved file never says a range
is done without its matches. Batches are sized to finish in about a quarter of a second (a
second on the GPU), which keeps Stop quick without spending much time on saving. Seeds still
waiting for CPU confirmation are never counted as checked, so Resume cannot skip one. If saving
hits a file briefly locked by OneDrive or a virus scanner, it retries rather than failing.
History lives in a `search-history` folder (change it with `--SearchHistory:Directory <path>`),
fun seeds in `favorites/seeds.json` inside it, and a damaged file is kept and reported rather than
overwritten. Searches made on another game version are not resumed.

---

## Odds and planning

`Core/SearchOddsPredictor.cs`, `Core/SearchPlanning.cs`, `Core/CopyOdds.cs`,
`Core/RequirementInsights.cs`

**What it does.** Before you search, a **match estimate** shows the odds per seed, the average
number of seeds to the first match, seeds needed for a 95% chance, and the chance within your
scan size. After scanning it shows the expected time at your measured speed. There is a
**difficulty bar**, an **observed vs predicted** check, **"What makes this search difficult?"**,
and **50 / 95 / 99% scan sizing**.

**How it works.**

- Draft and Insanity odds are calculated exactly from the card pools, rarities and copy counts,
  using sums that stay accurate for very small probabilities.
- Every other requirement is estimated by running the real check on a sample of 4,096 seeds, all
  requirements together so their interactions are kept. A sample with no matches reports "too rare
  to estimate" instead of making up a number.
- Observed vs predicted uses a 95% Jeffreys interval, which stays honest when a search stops early
  at a result target, and only flags a mismatch after 20 or more matches.
- "What makes this difficult" recomputes the odds with each requirement removed in turn.
- Scan sizing uses a Poisson approximation to say how many seeds give a 50, 95 or 99% chance of
  the number of results you asked for. Resume applies it from the next unchecked seed.

---

## Interface

`Web/wwwroot/index.html`, `layout.js`, `layout.css`

**What it does.** The page was redesigned to fit on one screen with no scrolling:

- **Left:** character portraits (with P1 to P4 tabs in co-op), a compact lobby, and a **Search
  parameters** menu. Each filter (Neow, card rewards, shops, chests, chests in a row, route search,
  modifiers and so on) is added from the menu only when you want it, and its × removes it.
- **Middle:** the running search's details and its results as they come in.
- **Right:** your saved seeds.
- Clicking a seed anywhere opens its full breakdown in a pop-up, without pausing the search.
- Every colour is taken from the Slay the Spire 2 title art. The difficulty bar blends the
  characters' portrait colours.

**How it works.** The redesign is two add-on files, `layout.js` and `layout.css`, loaded after
`app.js`. `app.js` still owns every filter, the search and how a seed is drawn. `layout.js` only
rearranges where things show, by wrapping a few of its drawing functions. Removing a filter from
the menu resets its settings to their defaults, so a hidden filter can never keep narrowing the
search. Result cards were also redesigned to be easier to scan, with expandable details for
starting cards, routes and chest streaks. Searches run on the local server, so reloading the
page never stops one.

---

## Speed

### GPU correctness

`Gpu/OpenClWrappingArithmetic.cs`, `Gpu/GpuSeedScan.cs`

- **OpenCL overflow fix.** The GPU library (ILGPU) writes C#'s wrap-around 64-bit maths as
  signed arithmetic in OpenCL, where overflow is undefined. AMD's compiler uses that freedom and
  gets the seed hash wrong. This project makes it emit unsigned arithmetic, which wraps the same
  way C# does.
- **Startup self-test.** Before a GPU search, a small arithmetic test runs on the card. A card
  that compiles a kernel but computes wrong answers is caught here and the search falls back to
  the CPU, because the CPU cannot recover seeds a broken GPU wrongly rejected.

In testing on a Radeon RX 6700S, the original v2.1.1's GPU search returned no matches for six
common searches that both its own CPU mode and this project match. This project's GPU results
matched the CPU exactly.

### Instant start: CPU first, GPU when needed

`Gpu/StagedSearch.cs`, `Web/WarmUp.cs`

Getting a GPU ready (finding the device and compiling kernels) takes seconds, while a common
search finds its matches on the CPU in milliseconds. So every search now starts on the CPU straight
away. If it is still running once the GPU is ready, the rest of the seed range is handed to the
GPU. The range is cut at the handover, so every seed is still checked exactly once and the results
are identical. The app also prepares the most-used GPU kernels in the background when it starts.
Easy searches went from about 8 seconds to about 0.3 seconds to their first matches.

### How the GPU search was made faster

`Gpu/QuickFilter.cs`, `Gpu/QuickStage.cs`, `Gpu/GpuRandom.cs`, `Gpu/GpuSeedScan.cs`,
`Gpu/GpuSearchPlanner.cs`, `Gpu/StartingFilter.cs`, `Gpu/DraftJump.cs`, `Core/Map/*`

- **Two passes instead of one.** GPU threads run in lockstep groups. If every test is in one loop,
  a seed that fails immediately still waits for a neighbour that went on to the expensive test,
  and in a group of dozens somebody nearly always does. So a first pass runs only the single most
  selective cheap test, settles it for a block of seeds at once, and writes the survivors to a
  list. The full filter then runs only on that list.
- **A small kernel per search.** One kernel containing every possible test needs registers for
  all of them, which slows everything. Each kind of search now gets a kernel with only its own
  tests, compiled the first time it is used.
- **Whole numbers instead of decimals.** Consumer graphics cards run 64-bit decimal maths at a
  sixteenth of integer speed or worse. Random draws are now worked out with integers, and only the
  rare draw (about one in a billion) that lands within rounding distance of an answer takes the
  exact decimal route, so results are identical.
- **Rough 32-bit draws.** For tests that only need to know roughly where a draw lands, the top half
  of the next random number is computed from 32 bits, with a known maximum error that the test
  allows for.
- **Jump tables.** Because the generator's step is linear over XOR, the state after any fixed
  number of draws can be read from a precomputed table instead of stepping one draw at a time.
  Used to skip draws a search does not care about, such as Draft's or a shuffle's.
- **Chest and shop relics on the GPU.** These tests used to wait for the CPU. The first pass can now
  check where a wanted relic sits in a chest or shop list, stopping as soon as the answer is
  settled.
- **Batches sized by time.** Each GPU launch is sized to take about a second (up to 4 billion
  seeds), and the size that worked is carried to the next batch, so a saved search does not
  re-probe every time.
- **Faster routes and maps (CPU).** Route search merges identical partial routes, checks relic bags
  before generating maps, uses the GPU to narrow the seeds by every other requirement first, and
  uses all CPU cores. Map path-pruning finds duplicate route segments by looking only where two
  paths split and meet again, rather than listing every route.

The October work before that added the first quick GPU filter and faster card matching.

### Measurements

See [README.md](../README.md#benchmarks-this-project-vs-the-original-v211) for the comparison with
the original v2.1.1. The full scan-speed results from the December benchmark (test project
`--bench`, same laptop, GPU idle, identical matches, before = this project's build before the
December work):

| Search | Before | Now | Faster by |
|---|---:|---:|---:|
| Ancient + shop + chest relic | 16.1M seeds/s | 7.02B seeds/s | 437x |
| Specialized: ten Claws | 43.8M seeds/s | 4.85B seeds/s | 111x |
| Draft cards + chest relic | 40.0M seeds/s | 3.24B seeds/s | 81x |
| Draft cards + ancient, boss and chest relics | 44.9M seeds/s | 1.79B seeds/s | 40x |
| Nine Draft cards + Specialized | 207M seeds/s | 5.40B seeds/s | 26x |
| Eight Draft cards + Specialized | 328M seeds/s | 5.34B seeds/s | 16x |
| Seven chests in a row | 541M seeds/s | 3.01B seeds/s | 5.6x |
| Shop only | 5.41M seeds/s | 7.64M seeds/s | 1.4x |
| Route search (Mind Blast route, GPU narrowed) | 129K seeds/s | 62.1M seeds/s | 481x |
| Route search (Chemical X route, CPU) | 267 seeds/s | 39.8K seeds/s | 149x |

Shop-only searches were not part of the speed work. The chest-streak kernels now run at 85 to 94%
of the card's measured limit for simply hashing seeds and reading forty draws (`--ceiling`), so
there is little left to gain there on this hardware.

Earlier (October) measurements, same machine, three-run medians, identical matches:

| Search | Before | After |
|---|---:|---:|
| Eight Draft cards + Specialized | 387M seeds/s | 803M seeds/s |
| Five Draft cards + Specialized | 398M seeds/s | 789M seeds/s |
| Eight Draft cards only | 88M seeds/s | 309M seeds/s |
| Eight Insanity cards + Specialized | 1.07B seeds/s | 1.37B seeds/s |

---

## Smaller fixes

- **Old saved searches still load** (`Core/Saves/UnlockCode.cs`). The v0.115 unlock tables added
  entries, which shifted the bits of the unlock code and made every search saved on v0.111 refuse
  to load. The v0.111 layout is now frozen and recognised.
- **Data tables for route search** (`Core/Cards/RunCardData.*.json`, `RunDeckData.*.json`,
  `Core/Acts/RunRelicData.*.json`). Per-branch card, starting-deck and relic facts (names, pools,
  rarities, prices). Like the original's pool tables they hold only identifiers and numbers, no
  game text, art or code, and `sts2seed --refresh` regenerates them from your own install
  (`Cli/Tools/RouteData.cs`).
- **Update check and Report a problem** point at this project's repository
  (`Web/UpdateCheck.cs`, overridable with `Updates:Repository`).

---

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

Most suites read the installed game, and `--gpu` needs a supported GPU. The GPU suites compare GPU
and CPU results seed for seed. Node checks for the web page: `node tests/form-implications.cjs`
and `node tests/route-visual.cjs`.

## Not included

The repository holds source code only. It contains no game art, text or decompiled code (the app
reads art and descriptions from your own install at run time, as the original does), and no
personal saved searches, save files or build logs.
