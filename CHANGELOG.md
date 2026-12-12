# Changelog

## 1.1.0 — 2026-12-12

- Dev-toolbar button and dialog: presets, biome/hilliness/coast, map size, seed,
  randomize-all and advanced filters.
- Main menu: start a colony directly from the dialog.
- In game: add a settlement and map to the current save after confirmation.
- English/Chinese UI, toolbar icon and keyed strings under `Common/`.
- Workshop gallery: three real in-game screenshots (dev-toolbar dialog,
  in-game confirmation, generated map).

## 1.0.0 — 2026-12-12

First public release.

- Deterministic map selection by biome, hilliness, coastal/inland, ocean-neighbour
  count, tile mutators, map size and world seed.
- Startup mode: replaces the random starting tile of the `-quicktest` launch path
  (`quickmap.txt`).
- In-game mode: adds a new player settlement and map in the current game
  (`quickmap-next.txt`).
- `kind=plain` / `kind=coastal` presets plus explicit filters.
- Reproducibility record: world seed, tile, map seed, world fingerprint and active
  mod-list hash in `quickmap-report.txt`.
- Optional automatic save after generation.
- Optional map dumps (`mapdump.txt`, `dumpall` + `pairs.txt`) and screenshot
  captures (`shots`, `loadshots`, `panorama`, `shotmap`) for development and
  visual A/B work.
- Harmony patches are installed per target with error isolation; without a
  request file every patch passes through to vanilla.
