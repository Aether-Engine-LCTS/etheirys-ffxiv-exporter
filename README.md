# etheirys-ffxiv-exporter

Read-only, cross-platform (Windows and macOS) command-line exporter that reads a local
FINAL FANTASY XIV installation and writes **derived numeric data** for the whole explorable
world: 1-yalm elevation grids, surface masks, structure footprints, and coordinate /
zone-line stitching metadata. It is the first step toward a 1:1 scale Etheirys world in
etheirys-mc-region-builder (1 yalm = 1 Minecraft block).

> Work in progress. There are no releases or version tags on purpose: nothing is a release
> until the 1:1 world is ready to walk through.

## What it does and does not do

- **Read-only.** The game files are opened through [Lumina](https://github.com/NotAdam/Lumina)
  for reading only. The exporter also refuses to write its output inside the sqpack folder.
- **Derived numbers only.** Output is elevation grids, bounding boxes, and coordinates plus
  zone / place / aetheryte identifiers. No textures, models, audio, or game text beyond those
  identifiers are extracted or written.
- Per zone it reads:
  - bgplate/terrain.tera + bgplate/NNNN.mdl: terrain plates, each moved to its plate centre
    PlateSize * (x + 0.5, 0, z + 0.5).
  - collision/list.pcb + collision/tr{id}.pcb: terrain collision chunks (world space).
  - level/*.lgb (bg, planmap, planevent, planlive; planner.lgb is skipped because it is not a standard LGB1 layout) and nested .sgb shared groups:
    placed visual render meshes (.mdl, with automatic LOD selection, skybox/horizon filtering, and per-mesh .mtrl material classification),
    placed object collision (.pcb) with its world transform, LayLight light sources (point/spot/directional RGB + intensity + range),
    ExitRange zone lines, PopRange arrival points, Aetherytes, and EventNPC positions.
  - Excel sheets TerritoryType, Map, PlaceName (via Lumina.Excel).

Cities such as Ul'dah, Limsa Lominsa, Gridania, Ishgard, Kugane, the Crystarium, Old Sharlayan,
Radz-at-Han and Tuliyollal are built from collision, so they export from .pcb even when
there is no terrain plate. A zone that fails or lacks data is logged and skipped; the rest
of the export carries on.

## Requirements

- **.NET 10 SDK** (Lumina 8.x targets .NET 10): <https://dotnet.microsoft.com/download/dotnet/10.0>
- A local FFXIV install (Windows launcher, Steam, XIV on Mac, or the official Mac client).

## Run it in one step

### Windows (PowerShell)

Quick test on Limsa Lominsa + Middle La Noscea (`128,129,134`) first:

~~~powershell
git pull; dotnet run --project src/EtheirysExporter -c Release -- --territories 128,129,134 --out .\etheirys-limsa-v3 --verbose
~~~

Full overworld export:

~~~powershell
git clone https://github.com/Aether-Engine-LCTS/etheirys-ffxiv-exporter.git; cd etheirys-ffxiv-exporter; dotnet run --project src/EtheirysExporter -c Release -- --out .\etheirys-export
~~~

Batch export all 148 atlas zones into manageable per-expansion zips (~230-570 MB each, resumable with `--skip-existing`):

~~~powershell
.\scripts\export-by-expansion.ps1
# or export specific expansions only:
.\scripts\export-by-expansion.ps1 -Only arr,heavensward
# or export one zip per region:
.\scripts\export-by-region.ps1 -Only la-noscea
~~~

If auto-detect picks the wrong install, pass it explicitly:

~~~powershell
dotnet run --project src/EtheirysExporter -c Release -- --sqpack "C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack" --out .\etheirys-export
~~~

### macOS (Terminal)

~~~bash
git clone https://github.com/Aether-Engine-LCTS/etheirys-ffxiv-exporter.git && cd etheirys-ffxiv-exporter && dotnet run --project src/EtheirysExporter -c Release -- --out ./etheirys-export
~~~

Explicit path for XIV on Mac:

~~~bash
dotnet run --project src/EtheirysExporter -c Release -- --sqpack "$HOME/Library/Application Support/XIV on Mac/wineprefix/drive_c/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack" --out ./etheirys-export
~~~

### Auto-detected install locations

| Platform | Location |
| --- | --- |
| Windows | C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack |
| Windows (Steam) | C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack |
| Windows (XIVLauncher) | %APPDATA%\XIVLauncher\ffxiv\game\sqpack |
| macOS (XIV on Mac) | ~/Library/Application Support/XIV on Mac/wineprefix/drive_c/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack |
| macOS (official client) | ~/Library/Application Support/FINAL FANTASY XIV ONLINE/Bottles/published_Final_Fantasy/drive_c/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack |

--sqpack also accepts the install folder or the game folder above sqpack.

## Options

~~~
--sqpack, -s   Path to the game's sqpack folder (auto-detected if omitted)
--out, -o      Output folder (default: ./etheirys-export)
--zones, -z    Comma-separated TerritoryType ids (overrides --mode)
--mode         overworld (default): field zones, cities/towns, housing districts, Gold Saucer,
               keeping the lowest TerritoryType row per background (instanced copies skipped)
               all: every territory with background data
--all-territories  same as --mode all
--filter       Only territories whose internal name, bg path or place name contains this text
--layers       Walkable surface layers stored per cell, highest first (default 8)
--max-cells    Safety cap on grid cells per zone (default 25000000)
--include-visuals  Rasterize placed .mdl render meshes and classify materials (default: on)
--collision-only   Skip placed .mdl visual meshes; rasterize terrain + .pcb collision only
--list         Only list the territories that would be exported
--skip-existing, --resume
               Keep zones already exported (zones/<id>_<name>/meta.json exists) and only export the rest
--verbose, -v  Print a flushed [trace] line (with working-set and GC heap MB) before every file read and
               major step, so a RAM spike can be pinned to the exact terrain.tera / list.pcb / .lgb / .sgb
--help, -h     Show help
~~~

--list is a quick, harmless first check that the install was found:

~~~bash
dotnet run --project src/EtheirysExporter -c Release -- --list
~~~

## Output

~~~
etheirys-export/
  manifest.json                 export summary, game versions, per-zone bounds, zone-line adjacency graph
  zones/<territoryId>_<bg>/
    meta.json                   TerritoryType, Map (SizeFactor, OffsetX, OffsetY), place names,
                                aetherytes, zone lines (ExitRange + destination arrival point),
                                pop ranges, NPC clusters, warnings
    heightmap.f32.gz            gzip, little-endian float32, layer 0 = highest walkable surface, NaN = void
    heightmap.json              originX, originZ, width, depth, scaleYalmsPerCell: 1.0, voidSentinel, mask legend
    surface.u8.gz               0 void, 1 terrain, 2 structure/bridge, 3 water
    material.u8.gz              semantic MaterialClass (u8, 0-19) for layer 0 (ships, sails, limestone, timber, roofs, glass, lamps, ...)
    layers.f32.gz               all stored layers, one after another (layer 0 first, default 8 layers)
    layers-surface.u8.gz        surface mask for each stored layer
    layers-material.u8.gz       semantic MaterialClass (u8, 0-19) for each stored layer
    layer-count.u8.gz           number of distinct walkable surfaces found in each cell
    structures.json             world-space bounding boxes of placed collision and visual meshes (with modelPath + materialClass)
    lights.json                 light sources from .lgb/.sgb layouts (id, type, position, RGB color, intensity, range, sourceAsset)
~~~

Grid layout: cell (i, j) is sampled at the centre (originX + i + 0.5, originZ + j + 0.5),
row-major with index j * width + i. Downward-facing surfaces (ceilings, undersides of
bridges) are dropped, so each stored layer is a walkable top. Layer 1 holds the surface below
an overhang or bridge where there is one.

Zone stitching: each ExitRange records its position, destination TerritoryType, and the
destination instance id; when that instance is found in the destination zone's layouts, its
arrival position is written as destPosition. manifest.json also has the directed
adjacency graph built from these zone lines.

## Build and test

~~~bash
dotnet build -c Release
dotnet test -c Release
~~~

The tests use synthetic .pcb, .tera and .mdl files, so they do not need the game.

## Known caveats

- This has not yet been run against a real FFXIV installation (the build machine has none).
  The format readers follow the layouts documented by Lumina, Physis, SaintCoinach and
  FFXIVClientStructs, and are covered by synthetic tests, but the first run on a real
  sqpack is the real validation. Please share the console output if a zone warns or fails.
- Terrain plate winding is used to work out which triangle side faces up. If a zone has no
  terrain, collision winding is used instead, which may be less reliable.
- Placed collision is only included when a layout object references a .pcb file.
- Seasonal festival layers are skipped.

### Seeing it in Task Manager (Windows)

`dotnet run` starts the exporter as a child process, which Task Manager usually collapses under
Windows Terminal / PowerShell, so it can look like the exporter is not running. Build once and run
the binary directly instead; it then shows up as its own process named `etheirys-ffxiv-exporter`:

~~~powershell
dotnet build -c Release
.\src\EtheirysExporter\bin\Release\net10.0\etheirys-ffxiv-exporter.exe --sqpack "<full install>\game\sqpack" --out .\etheirys-export --skip-existing
~~~

## Memory and progress

Each zone prints a line when it starts (`[i/N] id name (Place) ...`) and, when it finishes,
its status, grid size, elapsed seconds and the process memory (working set, MB).

Geometry is streamed: each terrain plate, `tr*.pcb` chunk and placed collision mesh is
rasterized into the grid and then dropped, and per-zone caches are cleared between zones.
The grid itself uses flat arrays (highest hit per cell inline, lower hits in a compact pool)
instead of one `List` per cell.

Dense cities (Ul'dah, Limsa Lominsa, ...) stack many overlapping collision surfaces in the same
cell. Each cell stores at most max(4 x layers, 16) lower hits: exactly identical hits are merged
when recorded, and if a cell still exceeds the cap the lowest hits are evicted, so the pool is
bounded by the grid size (about 10 bytes per pooled hit). Only exactly identical hits are merged
early, because the layer grouping depends on the highest hit of each group, which a later,
higher hit can change.

Within a zone each stage prints a short line with the process memory, for example after reading
the layouts, after the grid bounds are known (`bounds WxD (N placements, M chunks, ...)`), after
terrain rasterization, during placed-mesh rasterization for large zones, and after resolving
layers. If a zone ever stalls or grows, the last stage line shows where.

Lumina's file cache is disabled (`CacheFileResources = false`); even when enabled it only keeps
weak references, so it cannot pin file data. Layout data kept across zones for zone-line
stitching is limited to exit ranges and instance positions; collision placement lists are not
retained. Nested shared groups (`.sgb`) are expanded at most 8 levels deep, with a safety cap on
placements per zone.

Grid bounds are anchored to the walkable core (terrain plates, otherwise `list.pcb` chunk
bounds). Placed geometry further than 256 yalms outside that core (skyboxes, distant
background) no longer expands the grid, and far-away outlier plates/chunks are ignored.
A grid larger than 4096x4096 or `--max-cells` (default 16000000) is skipped with a warning.

If a run is interrupted, re-run the same command with `--skip-existing` (or `--resume`) to
keep finished zones and continue with the rest.
