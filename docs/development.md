# Development notes

> **Development tool.** RimQuickMap is a development tool used by AI agents to quickly generate a map with specific conditions, for reliable consistency comparison, testing and verification. It was created while working on RimExodus add-on mods. It is a pure development tool, not intended for players.

## Architecture

RimQuickMap is deliberately small: it replaces the *starting tile* of a map
generation request and leaves the rest of the game's generation pipeline
untouched.

| Patch | Purpose |
| --- | --- |
| `Root_Play.SetupForQuickTestPlay` (prefix) | Startup mode. Reads `quickmap.txt`, generates the world with the requested seed/coverage, selects a tile, writes the pending report, then returns `false` so the vanilla method body does not run. Without a request file the prefix returns `true`. |
| `Game.InitNewGame` (postfix) | Applies the focus/camera, clears fog when requested, schedules screenshots/saves, writes the dump and the final report after the new colony map exists. |
| `Root_Play.Update` (postfix) | In-game mode. Polls `quickmap-next.txt` every 30 frames while playing, adds a settlement and generates the map synchronously on the main thread, then switches the current map. |
| `GenStep_Scatterer.Generate` (prefix) | Optional `skip` support for deterministic map comparisons. |
| `DebugWindowsOpener.DrawButtons` (postfix) | Appends the RimQuickMap icon to the top dev toolbar (main menu and in game). |

The file modes and the UI share:

- `QuickMapGate` — request lookup and parsing.
- `QuickMapSelector` — candidate scan, filters and deterministic ordering.
- `QuickMapReport` — human/machine readable reports.
- `QuickMapDump` — cell-by-cell map snapshots.
- `QuickMapRuntime` — focus, camera, screenshots, save scheduling and the
  in-game map creation path.
- `QuickMapUI` / `Dialog_QuickMap` — dev-toolbar icon and the condition form.

The mod never touches terrain, rendering or existing maps. `regen` is the only
path that replaces a map, and it is explicitly opt-in.

### UI mode

With dev mode on, `DebugWindowsOpener` draws an extra icon in the top toolbar.
`Dialog_QuickMap` collects the conditions and builds the same `QuickMapRequest`:

- main menu: `QuickMapStartup.StartFromUI(req)` runs the normal startup setup
  inside a long event, then `PageUtility.InitGameStart()`; the `InitNewGame`
  postfix writes the report and applies focus/screenshots as usual;
- in game: the dialog writes `quickmap-next.txt` with `QuickMapGate.WriteRequest`
  and the existing `Root_Play.Update` poller consumes it (confirmation first).

UI assets live under `Common/Textures` and `Common/Languages`; `LoadFolders.xml`
must list `Common` for them to load.

### Map generation threading

The in-game path generates the map synchronously inside the long event
(`doAsynchronously: false`). Several map-generation mods complete their work on
the same thread as `MapGenerator` and reject being drained from a worker thread;
the vanilla debug "generate map" action uses the same synchronous path.

## Build

Requires the .NET 10 SDK and a RimWorld 1.7 install with Harmony subscribed.

```powershell
dotnet build Source/RimQuickMap.csproj -c Release
```

The assembly is written to `1.7/Assemblies/RimQuickMap.dll`. The project
defaults to a local install; override with `RimWorldDir` and `HarmonyPath`:

```powershell
dotnet build Source/RimQuickMap.csproj -c Release `
  -p:RimWorldDir="C:\Program Files (x86)\Steam\steamapps\common\RimWorld" `
  -p:HarmonyPath="C:\Program Files (x86)\Steam\steamapps\workshop\content\294100\2009463077\1.7\Assemblies\0Harmony.dll"
```

## Offline probe

`Probe/` is a console program that loads the real `Assembly-CSharp.dll` and the
built `RimQuickMap.dll`, then verifies:

- the target signatures (`Root_Play.SetupForQuickTestPlay`, `Game.InitNewGame`,
  `Root_Play.Update`, `GenStep_Scatterer.Generate`, `DebugWindowsOpener.DrawButtons`,
  world/tile APIs);
- real Harmony binding of every patch and its owner id;
- request parsing for presets, overrides, warnings and clamping;
- that the startup prefix returns `true` when no request file exists;
- report writing without a running game.

```powershell
dotnet build Probe/RimQuickMapProbe.csproj -c Release
.\Probe\bin\Release\net10.0\RimQuickMapProbe.exe
```

The probe prints `OK`/`FAIL` per check and exits non-zero if any check fails. It
uses `%TEMP%` by default for its scratch directory; set `RIMQUICKMAP_PROBE_DIR`
to run it entirely inside a workspace.

## Manual test matrix

Run these with a dedicated test profile (simplest: one save-data folder per
scenario):

1. **Dormant**: no request file, normal launch. No `[RimQuickMap]` status line,
   no world/map generated, normal main menu.
   **UI**: dev mode on, the pin icon appears in the top dev toolbar; open the
   dialog, use Randomize all, and start a colony from the main menu. In game,
   open the same dialog, confirm, and verify the new map; check the localized
   labels and that the custom icon (not a vanilla fallback) is used.
2. **Startup, plain**: `kind=plain` + `-quicktest`. Report `mode=startup
   status=OK`, `coastal=False`, `oceanNeighbors=0`.
3. **Startup, coastal**: `kind=coastal` + `-quicktest`. Report `status=OK`,
   `oceanNeighbors>=1`; use `maxoceanneighbors=1` to require a single-sided
   coast.
4. **In-game, pre-written request**: start a colony, write `quickmap-next.txt`,
   wait for `status=OK mode=ingame`. The request file must move to
   `quickmap-consumed/`, and the new map must become the current map.
5. **Reproduce**: feed the report's `worldSeed` and `tile` back as `seed=` and
   `tile=`; the same tile and `mapSeed` must appear.
6. **Save**: `save=<name>` schedules a save after the configured delay; the
   report's `save=` line and `quickmap-log.txt` confirm it.
7. **Dump**: `dump=<dir>` writes `mapdump.txt` and `request.txt`; `skip=*` on the
   same seed/tile must produce identical dumps across two runs.

Check `Player.log` for `[RimQuickMap]` lines and `quickmap-report.txt` for the
structured result. A failed generation must log `status=FAILED` with a `reason`.

## Determinism

The selector never calls `Rand`. Given the same world and request it returns the
same tile. The world itself is deterministic for a seed and coverage value, but
`GenStep_Scatterer` uses per-process randomness for ruins/geodes/etc.; use
`skip=*` when comparing generated cells across runs or mod sets.

## Publishing

Runtime files that belong in the Workshop upload:

```text
About/About.xml
About/Preview.png
About/PublishedFileId.txt   (only after the item exists; must match the item id)
Common/Textures/UI/RimQuickMapButton.png
Common/Languages/English/Keyed/RimQuickMap.xml
Common/Languages/ChineseSimplified/Keyed/RimQuickMap.xml
1.7/Assemblies/RimQuickMap.dll
LoadFolders.xml
```

Do not upload `Source/`, `Probe/`, `docs/`, `README.md`, build outputs or
`*.dll.locked.*`.

Steam's image gallery must contain at least one real in-game screenshot
(main menu or in-game UI, actual map). `About/Preview.png` is the main preview;
extra gallery images live in `workshop/gallery/` and are uploaded without a web login:

```powershell
cd tools/steam-upload/bin/Release/net10.0
./SteamUpload.exe "D:\工作综合区\rimworld-mod-lab\src\RimQuickMap\workshop\mods.json" `
  --gallery-only --only RimQuickMap --note "Add in-game screenshots"
```

`--gallery-only` calls Steamworks `AddItemPreviewFile` and appends; do not run it
twice for the same images. `workshop/mods.json` lists the files under `gallery`.
