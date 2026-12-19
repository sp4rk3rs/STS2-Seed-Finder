# StS2 Seed Finder

Find Slay the Spire 2 seeds, solo or co-op (1 to 4 players), by what each player is offered:
Neow relics, card rewards, shops, chests, Ancients, bosses, custom-run starting decks, chests in a
row, and whole routes through the first three acts. Searches run on your GPU and check over a billion
seeds a second.

> **Disclaimer.** This is an unofficial fan-made tool. I do not own Slay the Spire 2 or anything
> in it. Slay the Spire 2, its name, art, cards, relics, text and all other game content are the
> property of [Mega Crit](https://www.megacrit.com/). This project is not affiliated with, endorsed
> by or sponsored by Mega Crit. No game files or art are included here. The app reads art and the
> game's own descriptions from your installed copy of the game; this project only includes the
> names it needs to search, and short summaries of events written for the app.

## Credits

This project would not exist without two others. Please check them out!

> **[StS2 Multiplayer Seed Finder](https://github.com/AlejandroGA-GHUB/StS2-Multiplayer-Seed-Finder)
> by Alejandro Gonzalez-Anleo Alonso ([AlejandroGA-GHUB](https://github.com/AlejandroGA-GHUB)).**
> This project is built on Alejandro's app, starting from its v2.1.1 release. The engine that
> reproduces the game's RNG, co-op support, the original GPU search, the web app and desktop
> window, save-file reading, art loading, the verification tools, `repair.bat`, and the technical
> notes in `docs/` are Alejandro's work. It is shared under the same MIT license, and
> Alejandro's copyright notice stays in [LICENSE](LICENSE). The full git history of the original is
> kept in this repository.

> **[SearchTheSpire](https://searchthespire.app/)**, the single-player seed finder whose clean
> interface and feature set were a strong reference for the original app's design and for this
> one. It is a great choice for single-player seeds.

Also: `MegaRandom` is xoshiro256\*\* (Blackman & Vigna, public domain) by way of Redzen (MIT,
© Colin D. Green). The app icon is a sprout from
[Danaida's Free Growing Plants Pack](https://danaida.itch.io/free-growing-plants-pack-32x32).

This project was made with the help of [Claude](https://claude.ai), Anthropic's AI assistant,
specifically **Claude Opus 5.5**, which helped write the code, run the benchmarks and write the
documentation.

The additions and changes listed below are mine ([sp4rk3rs](https://github.com/sp4rk3rs)), and
[docs/CHANGES.md](docs/CHANGES.md) explains how each one works.

## Benchmarks

Measured on 2026-12-18 on one laptop, with nothing else using the GPU: Ryzen 9 6900HS, Radeon
RX 6700S laptop GPU, game branch beta (v0.115.0). It is expected that most people will have
similar results, but better GPUs should be faster.

### Time until 10 matches

What a player actually waits for: start a search and time it until 10 matches are found,
startup included. Solo Ironclad, median of 3 runs. Every search starts on the CPU and brings in
the GPU if it is still going.

| Search | How rare* | Time |
|---|---:|---:|
| Neow relic | 1 in 10 | 0.30 s |
| Neow relic + shop relic | 1 in 267 | 0.36 s |
| Neow + card + chest relic | 1 in 131K | 0.84 s |
| Ten Draft cards + Specialized | 1 in 2M | 2.0 s |
| Neow + shop + card + two chests + boss | 1 in 20M | 14.5 s |
| Ten Draft cards + Specialized + chest | 1 in 100M | 13.2 s |
| The same + two bosses | 1 in 896M | 21 s |
| Ten Draft cards + Specialized + two chests | 1 in 4.4B | 43 s |

\* Rough estimates, from scanning seeds. The two rarest are about 15% uncertain either way. Luck
matters too: a search can find its first matches early or late.

### Search speed over a minute

Each search ran for 65 to 74 seconds; seeds per second is seeds scanned divided by the whole run
time, startup included. 

| Search | Speed |
|---|---:|
| Draft cards + Specialized | 1.47B seeds/s |
| Draft cards + chest relics + bosses | 1.18B seeds/s |
| Ancient relic + bosses + chest relics | 1.37B seeds/s |
| Neow relics for two players | 1.33B seeds/s |
| Shop relics | 1.31B seeds/s |
| Card rewards | 1.11B seeds/s |

Speeds depend heavily on the GPU and the search. How the speed is reached is in
[docs/CHANGES.md](docs/CHANGES.md#speed).

## What I added and changed

[docs/CHANGES.md](docs/CHANGES.md) explains how each one works.

- **A fast GPU search** (see the benchmarks above). Every search starts on the CPU
  at once, so easy ones finish in a fraction of a second, and the GPU takes over if it is still
  going. A self-test falls back to the CPU on a card that gets the math wrong.
- **Odds and planning.** Before you search: the odds per seed, seeds to the first match, how many
  seeds give a 50/95/99% chance, how accurate the estimate is, a difficulty bar, and which
  requirement makes it hardest.
- **A redesigned interface.** Everything fits on one screen: pick characters by portrait, add only
  the search filters you need from a "Search parameters" menu, watch the search and its results in
  the middle, and keep your saved seeds on the right. Click any seed to inspect it in a pop-up
  without stopping the search. The colours come from the Slay the Spire 2 title art.
- **Saved searches with pause and resume.** Every search is saved to disk. Stop & save keeps every
  match so far, and Resume carries on from the next unchecked seed, so no seed is checked twice.
  Export downloads all matches.
- **Saved fun seeds.** Bookmark a result with a name and notes, and come back to it later.
- **Draft and Insanity starting cards.** Search these custom modes for the cards each player
  starts with.
- **Route search preview (experimental).** One route through Acts 1 to 3 that collects the cards
  and relics you ask for, within a gold budget, shown on the real map. Events are not modelled
  yet, so findings are not 100% confident.
- **A regression and benchmark test suite** in `tests/Sts2.SeedFinder.Tests`.
- **Chests in a row and chests in total.** Find a route with at least N treasure rooms in a row in
  one act (with or without Juzu Bracelet), or at least N in total across the run.
- **Easier card reward searches.** Ask for cards anywhere in a player's first three card rewards
  instead of naming the exact fight. Require every card you list or just one of them, and ask for
  two or more copies of a card.
- **Elite and gold goals.** Find a route that meets at least N elites, collects at least N gold,
  or both, on its own or alongside the route search.
- **Dread mode.** A Standard/Dread switch. Dread runs are always Ascension 10, so the switch locks
  the ascension and the search options follow A10's rules.

---

## Getting started

**Easiest (Windows 10 or 11, 64-bit):** download `StS2-Seed-Finder-v1.0.0-win-x64.zip` from
[Releases](../../releases/latest), unzip it anywhere, and double-click **StS2 Seed Finder.cmd**.
Nothing else to install. If the app window will not open, **Open in browser.cmd** runs the same
app in your browser. Your saved searches are kept in the `app\search-history` folder, so copy it
across when you move to a newer version.

**From source:** you need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Clone this
repository, or download it as a ZIP from the green **Code** button.

**Windows:** double-click `seed-finder.bat`. It builds the app the first time and opens it in its
own window. `seed-finder.bat /browser` opens it in your browser at <http://localhost:5173> instead.

**Linux and macOS:** run `./seed-finder.sh`, which builds the app and opens it in your browser. (The
desktop window is Windows-only.)

**Command line:** `cli.bat` on Windows opens a terminal where `sts2seed` works. Some examples:

```
sts2seed --relic silken_tress:all --players 2          # both players offered Silken Tress
sts2seed --card p1:anger --card p2:deflect --players 2  # P1 offered Anger, P2 Deflect
sts2seed --chest 1:vajra                                # Act 1's chest holds Vajra
sts2seed --explain <SEED>                               # everything one seed gives
sts2seed --help                                         # every option
```

## Full documentation

More about how the app works (your save file and unlocks, Main vs Beta, what to do after a game
update, the command line and the project layout) is in
[Alejandro's original README](https://github.com/AlejandroGA-GHUB/StS2-Multiplayer-Seed-Finder/blob/main/README.md).
That part applies here too, but its download links, contact details and issue tracker are for
the original project. Please report problems with this project here, using **Report a
problem** in the app's header, not on the original project.

## License

MIT, see [LICENSE](LICENSE). The original app is © 2026 Alejandro Gonzalez-Anleo Alonso;
the changes listed in [docs/CHANGES.md](docs/CHANGES.md) are © 2026 Parker McKasson.
