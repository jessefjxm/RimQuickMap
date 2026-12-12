# RimQuickMap request reference

> **Development tool.** RimQuickMap is a development tool used by AI agents to quickly generate a map with specific conditions, for reliable consistency comparison, testing and verification. It was created while working on RimExodus add-on mods. It is a pure development tool, not intended for players.

The same requests can be built from the dev-toolbar dialog (dev mode); the
file interface is the automation path. This is the complete reference for the
two request files, the report, the map dump and the screenshot/automation
outputs. For an introduction see the
[README](../README.md).

## 1. Where request files are read from

The mod reads its request files from the RimWorld **save-data folder** — the
folder that contains `Saves/`, `Config/` and `Logs/`:

- Windows: `%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios`
- Linux: `~/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios`
- macOS: `~/Library/Application Support/RimWorld`

The folder changes when the game is launched with
`-savedatafolder=<directory>`; the mod follows that argument.

Selection order:

1. `RIMQUICKMAP_DIR` environment variable, if set (development/automation).
2. The `-savedatafolder` directory.
3. `%TEMP%\RimQuickMap` (the mod's fallback when no save folder is known).

If the primary lookup fails, the mod also checks
`%TEMP%\RimQuickMap\<file name>`.

| File | Mode | Consumed |
| --- | --- | --- |
| `quickmap.txt` | Startup mode, with `-quicktest` | Left in place; it is read again on the next launch. |
| `quickmap-next.txt` | In-game mode, anytime while playing | Moved to `quickmap-consumed\quickmap-next-<timestamp>.txt`. |

## 2. File syntax

```ini
# comment; blank lines are ignored
// also a comment
kind=coastal
biome=TemperateForest
mapsize=250
```

- `key=value`, one pair per line.
- Keys are case-insensitive.
- Booleans accept `1/0`, `true/false`, `yes/no` and `on/off`.
- Lines without `=` and unknown keys are recorded as warnings in the report; they
  do not abort the request.
- Invalid values are clamped (numbers) or ignored with a warning (enums).

## 3. Presets

| `kind` | Equivalent defaults |
| --- | --- |
| `plain` | `hilliness=Flat`, `coastal=false`, `minoceanneighbors=0` |
| `coastal` | `hilliness=Flat`, `coastal=true`, `minoceanneighbors=1` |
| `custom` | No defaults; only the explicit filters |

Explicit keys always override preset defaults. `kind` defaults to `custom`.

## 4. Selection keys

| Key | Value | Default | Description |
| --- | --- | --- | --- |
| `seed` | any string | random | World seed. Recorded in the report as `worldSeed`; reuse it to reproduce the same world. |
| `coverage` | 0.05 – 1 | 0.3 | World land coverage used by world generation. |
| `mapsize` | 50 – 500 | 250 | Generated map size in cells (square). |
| `tile` | world tile id | – | Use this exact tile and skip the scan. If the tile does not match the filters, a warning is added and the tile is still used. |
| `biome` | biome defName | – | Exact primary-biome match, e.g. `TemperateForest`, `BorealForest`, `AridShrubland`. |
| `hilliness` | `Flat`, `SmallHills`, `LargeHills`, `Mountainous` | – | Exact hilliness match. |
| `coastal` | `true` / `false` | – | `true` requires at least one Ocean-biome neighbour; `false` requires none. |
| `minoceanneighbors` | 0 – 6 | – | Minimum Ocean neighbours. |
| `maxoceanneighbors` | 0 – 6 | – | Maximum Ocean neighbours. Use `maxoceanneighbors=1` for a single-sided coast. |
| `mutator` / `mutators` | comma-separated defNames | – | Every listed tile mutator must be present. Example: `mutator=Coast`. Not common in vanilla; intended for modded tiles. |
| `focus` | `auto`, `none`, `center`, `shore` | `auto` | Camera position after generation. `auto` = `shore` for coastal tiles, `none` otherwise. |

Candidates must be valid new-settlement tiles: implemented biome,
`canBuildBase`, not `Impassable`, no landmark, and
`TileFinder.IsValidTileForNewSettlement` must accept them.

Matching order (deterministic):

1. `canAutoChoose` descending;
2. `settlementSelectionWeight` descending;
3. Ocean-neighbour count ascending;
4. tile id ascending.

Up to eight alternatives are listed in the report.

## 5. Output keys

| Key | Value | Default | Description |
| --- | --- | --- | --- |
| `save` | save name | – | Save the game after generation. The name is sanitized for the file system. |
| `savedelayseconds` | 1 – 600 | 8 | Delay before the automatic save. |

The save is scheduled after the map and report are ready; it saves the whole game
(`GameDataSaveLoader.SaveGame`).

## 6. Dump keys

Dumps are plain-text, cell-by-cell map snapshots used for A/B comparison.

| Key | Value | Description |
| --- | --- | --- |
| `dump` | directory | Write `<dir>/mapdump.txt` and `<dir>/request.txt`. The path may be absolute or relative to the save-data folder. |
| `dumpall` | `true` / `false` | Also write one `map-<uid>/mapdump.txt` per loaded map and a `pairs.txt` with each adjacent map pair's edge indices and polygon-midpoint delta. |
| `dumproofs` | `true` / `false` | Include roof cells in the dump (default `true`). |

`mapdump.txt` contains a format header, metadata (`seed`, `tile`, `mapSeed`,
`worldFingerprint`, active mods) and one terrain id per cell plus a legend. The
same format is parsed by `tools/quickmap/compare-mapdumps.py`.

## 7. Screenshot keys

Screenshots are taken with the in-game `ScreenCapture` API, so they include the
normal game UI.

| Key | Value | Description |
| --- | --- | --- |
| `shots` | directory | After generation, capture `center-60.png`, `coast-40.png` (coastal maps only) and `center-24.png`. |
| `revealfog` | `true` / `false` | Clear fog before screenshots. Recommended with `shots`. |
| `camera` | `x,z,size` | Pin the camera at cell `x,z` with `RootSize=size`. |
| `camera2` | `x,z,size` | Second camera position, used by the wide `shotmap`/`loadshots` captures. |
| `hour` | 0 – 23 | Pin the game clock to this hour before capturing, for consistent lighting. |
| `loadshots` | directory | Observe neighbour-map loading: `early.png`, `progress-<n>s.png` every 10 s, `loaded.png` after the map set is stable for 5 s, plus `mapdump-loaded.txt`. |
| `panorama` | directory | Capture a 4×3 grid of `pano-<row>-<col>.png` at `RootSize=60`. |
| `shotmap` | `true` / `false` | Capture a colony overview before and after neighbours load: `colony-before-neighbours.png`, `load-<n>.png`, `colony-after-neighbours.png`, and optional `-wide` variants. |
| `waitmaps` | integer | Number of maps to wait for in `shotmap` before the "after" capture (default 2). |

`RootSize` is the half-height of the camera view; the visible area is roughly
`2 × RootSize` cells vertically.

## 8. Advanced keys

| Key | Value | Description |
| --- | --- | --- |
| `regen` | `true` / `false` | Regenerate the current map in place with the same world, tile and seed. The old map is removed first. Intended for map-generation debugging. |
| `skip` / `skipgensteps` | names or `*` | Skip `GenStep_Scatterer`s by defName (`ScatterShrines`, `ScatterRuins`, ...) or all of them with `*`. Vanilla scatterers use per-process randomness; `skip=*` makes same-seed maps byte-identical across runs. |

## 9. Report

`quickmap-report.txt` is written next to the request file (and mirrored to
`%TEMP%\RimQuickMap\quickmap-report.txt` when the paths differ). Each write also
appends one timestamped line to `quickmap-log.txt`.

Fields:

| Field | Meaning |
| --- | --- |
| `status` | `PENDING`, `OK` or `FAILED`. |
| `mode` | `startup` or `ingame`. |
| `gate` | Request file that produced this report. |
| `kind`, `requestSeed`, `mapSizeRequested`, `coverage` | Parsed request. |
| `warnings` | Parse warnings, separated by ` | `. |
| `worldSeed` | Actual world seed string. |
| `selection` | `FOUND`, `NOT_FOUND` or `none`. |
| `matches`, `scannedBuildable` | Number of matching candidates and scanned buildable tiles. |
| `tile`, `biome`, `biomeLabel`, `hilliness`, `coastal`, `oceanNeighbors`, `lakeAdjacent`, `mutators` | Chosen tile. |
| `canAutoChoose`, `settlementWeight`, `filterMatch` | Selection inputs. |
| `alt` | Up to eight alternative tiles. |
| `mapUid`, `mapSize`, `mapCount`, `mapTile` | Generated map. |
| `mapSeed` | `Gen.HashCombineInt(world.seed, tile.GetHashCode())`. |
| `worldFingerprint` | Hash of the world terrain/biome layer. |
| `modsHash` | FNV-1a hash of the active mod list. |
| `dump` | Dump path, or `<path> (FAILED)`. |
| `save` | Scheduled save name. |
| `reason` | Failure reason (only for `FAILED`). |

The same summary is logged as a single `[RimQuickMap] status=...` line, which is
what automation should grep for:

```text
[RimQuickMap] status=OK mode=startup kind=coastal seed=... tile=446 ... worldFp=...
[RimQuickMap] status=FAILED mode=ingame kind=plain reason=...
```

## 10. Examples

Flat temperate coast with a single ocean side:

```ini
kind=coastal
biome=TemperateForest
maxoceanneighbors=1
mapsize=250
seed=my-coast
```

Reproduce a previously generated map exactly:

```ini
kind=custom
seed=<worldSeed from the old report>
tile=<tile from the old report>
mapsize=250
```

All-scatterers-skipped A/B dump:

```ini
kind=coastal
seed=compare-1
tile=183
mapsize=250
skip=*
dump=D:\work\quickmap\re-ref
```

In-game plain map with automatic save:

```ini
kind=plain
save=quickmap-plain
savedelayseconds=15
```
