# StS2 Seed Finder

Find Slay the Spire 2 seeds, solo or co-op (1 to 4 players), by what each player is offered:
Neow relics, card rewards, shops, chests, Ancients, bosses, custom-run starting decks, chests in a
row, and whole routes through the first three acts. Searches run on your GPU and check billions of
seeds a second.

> **Disclaimer.** This is an unofficial fan-made tool. I do not own Slay the Spire 2 or anything
> in it. Slay the Spire 2, its name, art, cards, relics, text and all other game content are the
> property of [Mega Crit](https://www.megacrit.com/). This project is not affiliated with, endorsed
> by or sponsored by Mega Crit. No game files, art or text are included here; the app reads them
> from your own installed copy of the game.

## Credits

This project would not exist without two others. Please check them out.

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
© Colin D. Green).

The additions and changes listed below are mine ([sp4rk3rs](https://github.com/sp4rk3rs)), and
[docs/CHANGES.md](docs/CHANGES.md) explains how each one works.

## Benchmarks: this project vs the original v2.1.1

Measured on 2026-12-17 on one laptop: Ryzen 9 6900HS, Radeon RX 6700S laptop GPU (OpenCL, gfx1032),
.NET SDK 10.0.100, game branch beta (v0.115.0).

**How it was measured.** The original is the unmodified v2.1.1 release source, built with
`dotnet build src\Sts2.SeedFinder.Cli -c Release`. This project was built the same way. Both ran the
same `sts2seed` command with `--branch beta --start 1000000 --results 1000000 --players 2` plus the
search's own flags, three runs each, alternating between the two. Each figure is the median
whole-process time (startup, GPU setup, scan and printing). Hits were compared as sorted seed
lists. Another GPU search was running for part of the session, so some runs were under load.

| Search | Original (CPU) | This project (GPU) | Faster by |
|---|---:|---:|---:|
| Eight Draft cards + Specialized | 1.00M seeds/s | 21.1M seeds/s | 21x |
| Four Draft cards + chest relic + boss | 219K seeds/s | 7.9M seeds/s | 36x |
| Ancient relic + two bosses + chest relic | 46.5K seeds/s | 8.6M seeds/s | 186x |
| Neow relics for two players + two bosses | 926K seeds/s | 14.4M seeds/s | 16x |
| Shop relics for two players + two bosses | 98.5K seeds/s | 15.0M seeds/s | 152x |
| Card rewards for two players + bosses + chest relic | 1.45M seeds/s | 18.9M seeds/s | 13x |

Speeds depend heavily on the GPU and the search. Full details are in
[docs/CHANGES.md](docs/CHANGES.md#speed).

## What I added and changed

Short version here. [docs/CHANGES.md](docs/CHANGES.md) explains how each one works.

- **Chests in a row and chests in total.** Find a route with at least N treasure rooms in a row in
  one act (with or without Juzu Bracelet), or at least N in total across the run.
- **Saved searches with pause and resume.** Every search is saved to disk. Stop & save keeps every
  match so far, and Resume carries on from the next unchecked seed, so no seed is checked twice.
  Export downloads all matches.
- **Saved fun seeds.** Bookmark a result with a name and notes, and come back to it later.
- **More flexible card searches.** Card rewards matched in any of the first three fights with ALL
  or ANY, and a minimum number of copies per card.
- **Draft and Insanity starting cards.** Search these custom modifiers by the cards each player
  starts with.
- **Odds and planning.** Before you search: the odds per seed, seeds to the first match, how many
  seeds give a 50/95/99% chance, a difficulty bar, and which requirement makes it hardest.
- **Route search preview (experimental).** One route through Acts 1 to 3 that collects the cards
  and relics you ask for, within a gold budget, shown on the real map. Events are not modelled
  yet, so treat a route as a lead to check.
- **Dread mode.** A Standard/Dread switch that pins Ascension 10, since a Dread run generates
  exactly like an A10 Standard run.
- **Clearer results view.**
- **A working, much faster GPU search** (see the benchmarks above), with a self-test that falls back
  to the CPU on a card that gets arithmetic wrong.
- **A regression and benchmark test suite** in `tests/Sts2.SeedFinder.Tests`.

---

## Getting started

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Download the newest version
from [Releases](../../releases/latest), or clone this repository.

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

Everything else about how the app works (the GPU, your save file and unlocks, Main vs Beta, what
to do after a game update, the command line and the project layout) is covered in
[Alejandro's original README](https://github.com/AlejandroGA-GHUB/StS2-Multiplayer-Seed-Finder/blob/main/README.md),
and all of it applies here too. Problems with this project's features belong here, via **Report a
problem** in the app's header, not on the original.

## License

MIT, see [LICENSE](LICENSE). The original app is © 2026 Alejandro Gonzalez-Anleo Alonso;
the changes listed in [docs/CHANGES.md](docs/CHANGES.md) are © 2026 Parker.
