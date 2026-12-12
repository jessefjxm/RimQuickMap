# RimQuickMap - Deterministic Map Generation Dev/Test Tool

> **Development tool.** RimQuickMap is a development tool used by AI agents to quickly generate a map with specific conditions, for reliable consistency comparison, testing and verification. It was created while working on RimExodus add-on mods. It is a pure development tool, not intended for players.

**This is not gameplay content.** RimQuickMap provides a small dev-toolbar dialog and a file-based interface. It adds no buildings, items, research or gameplay; without a request file or a dialog action it does nothing. Installing it does not add playable content to the game.

RimWorld 1.7 development tool for deterministic map generation.

RimQuickMap generates a colony map from exact world conditions — biome, hilliness,
coastline, ocean-neighbour count, map size and world seed — instead of rerolling
the planet until a suitable tile appears. The same world plus the same request
always selects the same tile, and the report records everything needed to
reproduce that map.

**Steam Workshop:** [RimQuickMap - Deterministic Map Generation Dev/Test Tool](https://steamcommunity.com/sharedfiles/filedetails/?id=3854909759)

## Why this mod exists

RimWorld already has a `-quicktest` launch option: it skips the main menu, generates a random world, and starts a Crashlanded colony on a random tile. That is enough to check that the game boots, but not enough for map development, comparison or verification:

- The starting tile is random: there is no way to request a biome, hilliness, coastline or ocean-neighbour count.
- The world and tile cannot be pinned: every launch is a different map; vanilla has no supported seed+tile entry point and writes no reproducible seed/tile record.
- There is no structured report: you have to dig through the log or the save.
- It only starts a new colony through `-quicktest`: it cannot add a matching map to an existing save.
- It cannot dump the whole map or capture fixed-camera screenshots at generation time, so cross-mod same-map A/B comparisons have no baseline.

RimQuickMap reuses the vanilla `-quicktest` new-colony flow and only replaces the tile selection: it filters by conditions, always picks the same tile for the same world + request, and records `worldSeed`/`tile`/`mapSeed`/`worldFingerprint`/`modsHash` in a report. It also adds in-game map creation, dumps and screenshot helpers.

## What it does

- Scans the generated world for a buildable tile and applies the requested filters.
- Chooses deterministically: `canAutoChoose`, settlement selection weight,
  ocean-neighbour count (ascending), then tile id.
- Records the world seed, tile id, map seed, world fingerprint and a hash of the
  active mod list.
- Adds no gameplay content, research or buildings. A dev-toolbar dialog and the
  request files are the only inputs. Without either it is completely dormant:
  every patch passes through to vanilla, no world or map is generated, and no
  save is written.

## Screenshots

Real in-game screenshots, also used in the Workshop gallery:

- [Dev-toolbar dialog](workshop/gallery/01-dev-toolbar-dialog.jpg)
- [In-game confirmation](workshop/gallery/02-ingame-confirm.jpg)
- [Generated map](workshop/gallery/03-generated-map.jpg)

## Requirements

- RimWorld 1.7 (any DLC combination; no DLC is required).
- [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077).

## Installation

1. Subscribe to Harmony and to RimQuickMap.
2. Put Harmony before RimQuickMap in the mod list.
3. Enable both mods and restart the game.

## Quick start — startup mode

Startup mode creates the **next new colony** on a map that matches your request.
It replaces the random starting tile of RimWorld's `-quicktest` launch path; the
rest of the new-colony flow (scenario, starting pawns, map generation) stays
vanilla.

1. Open the RimWorld save-data folder (the folder that contains `Saves/` and
   `Config/`). On Windows this is normally
   `C:\Users\<you>\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios`.
2. Create a text file named `quickmap.txt`:

   ```ini
   kind=coastal
   biome=TemperateForest
   mapsize=250
   seed=my-coast
   focus=shore
   ```

3. In Steam, open RimWorld → Properties → General → Launch Options and add
   `-quicktest`.
4. Start the game. It skips the main menu and starts a Crashlanded colony
   (Cassandra, Rough difficulty) on the first matching tile.
5. Read `<save-data-folder>\quickmap-report.txt` for the chosen tile and the
   reproducibility data.

`-quicktest` always uses the Crashlanded scenario and Cassandra/Rough. To start
a normal colony with your own scenario and storyteller, use in-game mode instead
(or start the colony first and then use in-game mode to add another map).

## Quick start — in-game mode

In-game mode adds a new player settlement on a matching tile inside the current
game and switches to it. It changes the current save, so make a backup first.

1. While a game is running, create `quickmap-next.txt` in the same folder:

   ```ini
   kind=plain
   mapsize=250
   ```

2. The mod polls once every 30 frames, adds the settlement, generates the map,
   switches the camera to it, and moves the request file into
   `quickmap-consumed/`.

All entry points use the same selection code and the same request fields.

## UI mode

With dev mode on, RimQuickMap adds a map-pin icon to the top dev toolbar — the
same toolbar visible on the main menu and in game.

- **Main menu:** choose conditions and press Generate. It starts a new
  Crashlanded colony (Cassandra, Rough) on the selected map.
- **In game:** choose conditions and press Generate. A confirmation appears,
  then the map is added to the current save as a new settlement.
- **Randomize all parameters** fills the form with random values.
- **Advanced** exposes ocean-neighbour bounds, world coverage, tile mutators,
  a save name and camera focus.

The request-file interface remains available for automation. The dialog builds
the same request and either starts the colony directly (main menu) or writes
`quickmap-next.txt` (in game).

## Request format

`key=value`, one per line. Blank lines, `#` comments and `//` comments are
ignored. Keys are case-insensitive. Boolean values accept `0/1`,
`true/false`, `yes/no` and `on/off`.

| Key | Meaning |
| --- | --- |
| `kind` | Preset: `plain`, `coastal` or `custom`. |
| `seed` | World seed string. Omit for a random world. |
| `biome` | Exact primary biome defName, e.g. `TemperateForest`. |
| `hilliness` | `Flat`, `SmallHills`, `LargeHills` or `Mountainous`. |
| `coastal` | `true` requires at least one Ocean neighbour; `false` requires none. |
| `minoceanneighbors` / `maxoceanneighbors` | Ocean-neighbour count bounds (0–6). |
| `mutator` / `mutators` | Required tile mutators, comma-separated (all must match). |
| `mapsize` | Map size, 50–500 (default 250). |
| `coverage` | World land coverage, 0.05–1 (default 0.3). |
| `tile` | Use this exact world tile, skipping selection. |
| `focus` | `auto`, `none`, `center` or `shore`. |
| `save` / `savedelayseconds` | Save the game after generation. |

Presets:

- `plain` = `Flat` + no Ocean neighbour.
- `coastal` = `Flat` + at least one Ocean neighbour.
- `custom` = only the explicit filters.

The complete reference, including the dump and screenshot keys used for
development, is in **[docs/request-reference.md](docs/request-reference.md)**.

## Reading the report

`quickmap-report.txt` is written next to the request file and mirrored to
`%TEMP%\RimQuickMap\` (Windows). A machine-readable line is also written to
`Player.log`:

```text
[RimQuickMap] status=OK mode=startup kind=coastal seed=my-coast tile=446
biome=TemperateForest hilliness=Flat coastal=True oceanNeighbors=1
mapUid=1 mapSize=250x250 mapCount=1 dump=- worldFp=...
```

`status=FAILED` includes a `reason=`. The report additionally lists the number
of matching tiles, up to eight alternatives, the chosen tile's properties, the
map seed and the active-mod hash.

## Determinism and reproducibility

The report contains:

- `worldSeed` — the world seed string;
- `tile` — the chosen world tile;
- `mapSeed` — `Gen.HashCombineInt(world.seed, tile.GetHashCode())`;
- `worldFingerprint` — a hash of the world's terrain/biome layer;
- `modsHash` — a hash of the active mod list.

To reproduce a map, run the same request with the same `seed` and `tile` (and the
same mod list). `seed=<worldSeed>` plus `tile=<id>` skips the scan and uses the
recorded tile directly.

## Advanced and debugging options

The request format also exposes the switches the mod was developed with. They are
documented separately and are not needed for normal play:

- `dump` / `dumpall` / `dumproofs` — write a cell-by-cell map dump.
- `shots` — capture `center-60`, `coast-40` and `center-24` screenshots.
- `loadshots` — capture neighbour-map loading progress.
- `panorama` / `shotmap` — capture a panorama or a before/after colony view.
- `camera` / `camera2` / `hour` / `revealfog` — pin the camera, game hour and fog
  for reproducible screenshots.
- `regen` — regenerate the current map in place (advanced).
- `skip` — skip named `GenStep_Scatterer`s, or `*` for all of them, for
  byte-identical A/B map comparisons.

See the reference for details.

## Compatibility

- Tested with vanilla RimWorld 1.7 and with mods that hook map generation
  (including RimExodus and its neighbour-map backend).
- The mod does not change terrain, rendering or existing maps. It only replaces
  the starting-tile selection of the `-quicktest` path and, in in-game mode,
  creates one new settlement and map.
- Filters read vanilla tile properties, so modded biomes and mutators work as
  long as they are normal `BiomeDef`s / `TileMutatorDef`s.
- Load after Harmony.

## Limitations

- Selection works at the **world tile** level (biome, hilliness, coastline,
  ocean neighbours, mutators, map size, seed). It is not a terrain painter: the
  interior of the map is generated by the normal gensteps.
- `coastal` counts Ocean-biome neighbours only; lakes are reported as
  `lakeAdjacent` but are not part of the coastal filter.
- The world scan is O(world tiles). At the default 0.3 coverage a world has
  roughly 57,000 buildable tiles and the scan takes well under a second.
- In-game mode adds a settlement and a map to the current save. It is not a map
  preview and not a map editor.
- The dialog is only visible in dev mode because it lives in the dev toolbar.
  The request files work without dev mode.

## Building from source

```powershell
dotnet build Source/RimQuickMap.csproj -c Release
dotnet build Probe/RimQuickMapProbe.csproj -c Release
```

The projects default to a local RimWorld installation. Override the paths when
needed:

```powershell
dotnet build Source/RimQuickMap.csproj -c Release `
  -p:RimWorldDir="C:\Program Files (x86)\Steam\steamapps\common\RimWorld" `
  -p:HarmonyPath="...\294100\2009463077\1.7\Assemblies\0Harmony.dll"
```

The output is `1.7/Assemblies/RimQuickMap.dll`. The optional `Probe` project
verifies the Harmony targets and request parsing offline, without starting the
game. See [docs/development.md](docs/development.md).

## License

MIT. See [LICENSE](LICENSE).
