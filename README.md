# PCG Level Generator

A Unity package for building semi-procedural 2D levels from graphs. You draw a level as a graph of
nodes and typed edges (paths, rivers, cliffs, ...). The generator then randomises it, routes and
smooths the edges, splits wide types into two banks, and lays tiles over a grid. It also scatters
props (trees, wells, barrels, ...) over the empty ground. Levels can be built in the editor, exported
as prefabs, or generated while the game runs, so a level looks a little different each time it is played.

- [Requirements and installation](#requirements-and-installation)
- [Workflow at a glance](#workflow-at-a-glance)
- [1. Settings: edge types and crossings](#1-settings-edge-types-and-crossings)
- [2. Tile set](#2-tile-set)
- [3. Props](#3-props)
- [4. Graph Editor: drawing a level](#4-graph-editor-drawing-a-level)
- [5. Debug: simulating, building and exporting](#5-debug-simulating-building-and-exporting)
- [6. Prefab Generator: 3x3 bridge prefabs](#6-prefab-generator-3x3-bridge-prefabs)
- [7. Playing the levels: PcgLevelManager](#7-playing-the-levels-pcglevelmanager)
- [Scripting reference](#scripting-reference)
- [Package layout](#package-layout)
- [Troubleshooting](#troubleshooting)

## Requirements and installation

- Unity 6000.3 or newer, with the 2D Tilemap package (installed as a dependency).
- Optional: the Input System package. The sample player reads input from it when the project uses
  it, and from the old Input Manager otherwise.

Install it from disk: **Window > Package Manager > + > Add package from disk...**, then pick
`package.json` in this folder. You can also add the following line to your project's
`Packages/manifest.json`:

```json
"com.pg.pcg-level-generator": "file:C:/path/to/pcg-level-generator"
```

Everything is in the **Tools > PCG Level Generator** window. Its four tabs are Graph Editor, Debug,
Settings and Prefab Generator.

## Workflow at a glance

1. **Settings**: define the edge types (Path, River, ...) and the crossings between them (Bridge).
2. **Tile set**: create a *Simple Tile Set* asset and assign tiles to every type, plus optional props.
3. **Graph Editor**: draw a level and save it as a JSON file under `Assets/`.
4. **Debug**: load the graph, run the simulation, press **Build Tiles** to see the level in the
   scene, and optionally **Export Map** to save it as a prefab.
5. **Play**: put a **PcgLevelManager** in a scene and list the levels (graphs or exported maps)
   in the order they are played.

## 1. Settings: edge types and crossings

The **Settings** tab edits `Assets/pcg_settings.json`, which every other part of the tool reads.

- **Edge types**: name, colour, and two flags.
  - **Splitting**: the type has a width and is drawn as two banks with a filled bed between them
    (a road or a river).
  - **Asymmetric**: a one-sided edge, such as a cliff. The side with fewer tiles is covered with the
    type's *Fill* tile. Asymmetric types can never cross anything.
- **Intersection nodes**: a named crossing of two edge types, e.g. *Bridge = Path x River*. Where
  those types cross, the generator places the crossing's 3x3 prefab.

Press **Save Settings** after changes. Node and edge types share one set of names.

## 2. Tile set

Create one with **Assets > Create > Procedural > Simple Tile Set**. The inspector follows the
settings: every edge type and crossing gets its own section (press **Reload PCG Settings** after
changing them).

| Section | What to assign |
| --- | --- |
| Base Tiles | The ground tile, optional ground variants and the chance of a variant |
| Crossings / Bridges | The 3x3 bridge prefab (authored with *Edge Type 1* running north-south), the tile under it, and rotation offsets |
| Global | Rotation added to every tile, and the world spacing between tiles |
| Edge Types | Straight, corner and fill tiles per type. Splitting and asymmetric types also get a *dot* (inner) corner and a suggested width |
| Props | Groups of decorative objects, see below |

Tiles can be sprites, Tiles from a Tile Palette, or prefabs. A texture that holds a single sprite
works as well, but a sprite sheet does not: expand the texture in the Project window and drag in
the sprite you want. The inspector warns about any slot the builder cannot draw.

## 3. Props

Props make the empty ground feel lived in. They are placed by **Build Tiles** and whenever a level
is generated at runtime. In the tile set inspector, press **Add Prop Group** for each kind of
object. For example, a *Trees* group with density 0.25 and a *Barrels* group with density 0.02 give
many trees and a few barrels.

| Field | Meaning |
| --- | --- |
| Name | Used in the spawned objects' names (`Prop_<name>_<x>_<y>`) |
| On | Untick to skip the group without losing its settings |
| Variants | Prefabs, sprites or Tiles. Each prop picks one at random |
| Density | Chance that an empty ground cell starts a prop of this group (0.25 = about every fourth cell, fewer for big props, see below) |
| Min Distance From Edges | Empty cells kept between a prop and any path, river, bridge or cliff. 0 lets props stand right next to them |
| Random Flip X | Mirror about half of the props left to right, so the same sprite does not repeat exactly |
| Random Flip Y | Mirror about half of the props upside down. Leave it off for anything standing on the ground |
| Position Jitter | Random shift from the cell centre, as a fraction of a tile (at most half a tile, so a prop never leaves its cell) |
| Min / Max Scale | Random uniform scale range |
| Footprint | Cells the prop covers, width x height. 0 = worked out from the sprite (a 16x32 sprite at 16 pixels per unit covers 1x2) |
| Order In Row | Props lower on the map are always drawn in front of higher ones; this only decides within one row (0-9, the player uses 5) |
| Stand Up In Isometric | In the isometric camera view, stand the props up facing the camera (trees, wells). Untick for things lying on the ground (flowers, rugs) |
| Blocks Movement | The player of `PcgLevelManager` cannot walk through the bottom row of these props (a tree's trunk) but can walk behind them |

How placement works:

- Only bare ground gets props, never paths, rivers, bridges or cliff fills.
- A prop covers as many cells as it is big, starting from the cell that rolled it and going right
  and up: a 1x2 tree covers its cell and the one above, a 2x2 tree four cells. Every covered cell
  must be empty ground, far enough from the edges and not covered by another prop; otherwise the
  cell stays empty. Props therefore never overlap each other or a path, and big props come out
  rarer than their density says.
- A prop is centred on its cells, so one exactly as big as its cells stands on the bottom row.
  Position Jitter only uses room left over inside the cells.
- For a denser forest, set *Footprint* smaller than the sprite, e.g. 1x1 for a 1x2 tree: each tree
  then takes one cell, stands on it and its crown reaches over the cell behind it. Row sorting keeps
  that looking right (the front tree covers the trunk of the one behind).
- Sorting goes by row, like in a top-down game: a prop lower on the map is drawn in front of one
  higher up, and the player of `PcgLevelManager` is sorted the same way (`PcgDepthSort`), so it
  walks behind a tree's crown and in front of its trunk.
- Each empty cell rolls once and lands in one group's share, or in no group. A cell too close to an
  edge for the group it rolled stays empty, so every group's density keeps its meaning.
- If the densities add up to more than 1, they are scaled down so the groups share the cells.
- Props go under `Generated_Map/Props` and use the same random sequence as the rest of the
  generator, so a seeded level gets the same props every time.

## 4. Graph Editor: drawing a level

- **Grid Area** sets the map size in tiles (30x30 or more is recommended).
- **Type** is the type of the nodes and edges you draw next.
- **Brush**: click empty space to add a node, and click a node and then another node (or empty
  space) to draw an edge. Right-click cancels the edge being drawn.
- **Hand**: drag nodes to move them, or drag empty space to pan. The mouse wheel zooms.
- **Erase**: click a node to delete it together with its edges.
- Right-click a node to delete it. Right-click a crossing marker (where two edges cross) to choose
  its intersection node, e.g. a bridge.
- **Spawn and Exit**: right-click a node and choose **Set as Spawn** or **Set as Exit**, or
  right-click empty space and choose **Place Spawn Here** / **Place Exit Here**. The spawn is a
  green triangle and the exit a yellow diamond. A marker on a node follows the node (also through
  the simulation); one on empty space has a dark dot and can be dragged with the Hand tool.
  There is one of each: placing it again moves it. **Remove** is in the same menu, and Erase
  deletes a marker on empty space (deleting a node removes its marker too).
- **Save Graph** / **Load Graph** write and read JSON. Save levels under `Assets/` so they can be
  assigned to the level manager.

## 5. Debug: simulating, building and exporting

1. **Load Graph** a saved level and pick a **Tile Set**. The tile set provides the widths of
   splitting types.
2. **Simulate** runs the next stage and **Simulate All** runs the rest. The stages are: Voronoi
   diagram, node randomisation, A* smoothing, Bezier smoothing, edge splitting and cell
   disambiguation. **Reset** goes back to the loaded graph, and every run gives a different layout.
3. **Build Tiles** builds the level into a `Generated_Map` object in the open scene (replacing the
   previous one), including props.
4. **Export Map** saves the built map as a prefab. The prefab keeps its `PcgMap` component, so it
   can be used as a fixed level in `PcgLevelManager`. The map in the scene is left as it is.

## 6. Prefab Generator: 3x3 bridge prefabs

Pick a crossing, create or open its 3x3 prefab, and paint it in Prefab Mode with the Tile Palette,
layer by layer. Author it with the crossing's *Edge Type 1* running north-south, then assign it in
the tile set's crossing section.

## 7. Playing the levels: PcgLevelManager

`PcgLevelManager` plays a list of levels one after another. It also includes a basic player and
camera, so a scene with just a camera and the manager is already playable.

### Setting up a scene

1. Create a scene with a camera.
2. Add an empty object and give it a **PcgLevelManager** component.
3. Fill in **Levels**, in the order they are played. Each entry has:
   - **Graph**: a graph JSON from the Graph Editor. It is simulated and built when the level
     starts, so it looks different every time, or
   - **Map Prefab**: a map from **Export Map**, used as it is (Graph is then ignored).
   - **Tile Set**: overrides the manager's tile set for this level.
   - **Seed**: 0 gives a new layout each time. Any other number gives the same layout every time.
4. Assign **Settings** (`Assets/pcg_settings.json`) and **Tile Set**.
5. Press Play.

Where the player starts and where the exit is:

- If the graph has **Spawn** and **Exit** markers (Graph Editor), they are used. A marker on a cell
  the player cannot stand on (e.g. a river node) moves to the nearest walkable cell, and the
  console warns when the exit cannot be reached from the spawn.
- With only one of them, the other goes to the **Route Type** cell farthest from it.
- With neither, the player starts at one end of the **Route Type** cells (e.g. the far end of the
  path network) and the exit is at the other end, in the same walkable area.

Without a **Player** object, a simple one is created. **R** rebuilds the current level.

The next level starts when the player reaches the exit. Your own scripts can also change it with
`NextLevel()`, `LoadLevel(i)` or `CompleteLevel()`. After the last level, **Loop** starts again
from the first level, and **Stop** stays on the last level and raises *On All Levels Completed*.

### Camera: top down or isometric

**Camera View** on the level manager (or **View** on the camera's `PcgCameraFollow`) picks how
the map is seen:

- **Top Down**: straight down at the map. The camera stops at the map's edges.
- **Isometric**: from an angle. Props and the player stand up facing the camera, and whatever is
  lower on the screen is drawn in front, as in the top-down view. Up on the keyboard moves the
  player up the screen. The tiles stay flat on the ground. On `PcgCameraFollow`:
  - *Isometric Rotation*: the turn about the map (45 shows it as a diamond).
  - *Isometric Elevation*: the angle between the view and the ground (30 is the classic 2:1 look).
  - *Stand Up Props*: untick to keep props flat.
  - *Isometric Distance*: how far back the camera stays. It is far enough by default that the
    camera's near plane never cuts through the map.

### Gameplay fields

| Field | Meaning |
| --- | --- |
| Blocked Types | Cell types the player cannot enter, e.g. `River`. An asymmetric type's filled side is `<Type> Fill` (e.g. `Cliff Fill`). The middle row of a bridge is named after its crossing (e.g. `Bridge`), so a river can be blocked while its bridges stay walkable |
| Route Type | Used when the graph has no Spawn / Exit marker: the type whose two far ends become the start and the exit. Empty = any walkable cell |
| Player | Your own player object, or empty for a simple one. It gets a `PcgPlayerController` unless *Add Player Controller* is off (use that for your own movement script) |
| Exit Prefab | Shown at the exit, or empty for a yellow marker |
| Restart Key | Builds the current level again (R by default, None = off) |
| Camera Follows Player / Camera View / Camera Size | Adds `PcgCameraFollow` to the main camera, which follows the player. See above for the views |
| Show Hud | Level name and keys in the corner |
| Events | *On Level Loaded (index)*, *On Level Completed (index)*, *On All Levels Completed* |

`PcgPlayerController` moves with WASD, the arrow keys or a gamepad stick. It checks the map's cells
instead of using physics, so tiles need no colliders. Props marked **Blocks Movement** stop it too.

### Builds

A build has no `Assets` folder, so assign **Settings** on the manager. Otherwise the default types
are used and a warning is logged. Graphs, tile sets and exported maps assigned in the inspector are
included automatically.

## Scripting reference

```csharp
// Level flow
PcgLevelManager.Instance.NextLevel();
PcgLevelManager.Instance.LoadLevel(2);
PcgLevelManager.Instance.RestartLevel();
PcgLevelManager.Instance.onLevelLoaded.AddListener(i => Debug.Log($"Level {i + 1}"));

// The current map (also on every exported map prefab)
PcgMap map = PcgLevelManager.Instance.CurrentMap;
Vector2Int cell = map.WorldToCell(player.position);
string type = map.GetCellType(cell);                 // "Path", "River", "Bridge", "Cliff Fill", "" = ground
bool walkable = map.IsWalkable(cell, new[] { "River" });
Vector3 world = map.CellToWorld(cell);
if (map.TryGetMarker(GraphMarkerRole.Spawn, out Vector2Int spawn)) { /* the graph's Spawn marker */ }

// Generating without the manager
SettingsService.LoadFromJson(settingsAsset.text, settingsAsset.name);
GraphData graph = LevelPipeline.LoadGraph(graphAsset.text, graphAsset.name);
LevelPipeline.RunAll(graph, GenerationDefaults.CellSize, tileSet.GetSuggestedWidths());
GameObject root = SimpleTileGenerator.Generate(graph, tileSet, GenerationDefaults.CellSize, tileSet.worldTileSpacing);
```

## Package layout

| Folder | Contents |
| --- | --- |
| `Runtime/` (assembly `PcgLevelGenerator`) | Graph data and settings, the generation stages (`LevelPipeline`), the tile builder, props (`PropGroup`, `PropPlacer`), `PcgMap`, and the gameplay scripts (`PcgLevelManager`, `PcgPlayerController`, `PcgCameraFollow`). Usable in builds |
| `Editor/` | The PCG Level Generator window and its tabs, the tile set inspector, the 3x3 prefab builder and the map exporter |

## Troubleshooting

- **A tile set asset shows "missing script" (the inspector has no tile slots).** This repository
  does not commit `.meta` files, so a fresh clone, or a moved script, gets new script GUIDs. Assets
  that still point to the old GUID lose their script. To fix one, open the asset in a text editor
  and replace the `guid` in its `m_Script` line with the one in
  `Runtime/Tiles/SimpleTileSetSO.cs.meta`. Its tile assignments are kept. Committing the package's
  `.meta` files would prevent this.
- **Build Tiles leaves cells empty although the tile set has tiles.** The slot holds something
  the builder cannot draw, usually a whole sprite sheet texture. The console names the asset
  after Build Tiles, and the tile set inspector shows a warning under the slot. Assign one of the
  sheet's sprites, a Tile or a prefab instead.
- **Parts of a bridge (or another prefab) flicker or cut through each other.** Two of its
  renderers or tilemaps overlap with the same *Order in Layer*, so Unity may draw either one on
  top. Give the one that belongs on top a higher order (e.g. River 3, Path 4, Bridge 5). Built
  tiles use orders 0 and 1 and props start at 10, so a prefab's layers fit in 2 to 9.
- **The player cannot reach the exit, or starts in a strange place.** Check *Blocked Types* and
  *Route Type*. The console names the problem when no walkable cell exists.
- **Graph not loaded: asymmetric types cannot have intersections.** An asymmetric edge (e.g. a
  cliff) crosses another edge. Move the edges apart in the Graph Editor.
- **The console is busy.** Every message of the tool starts with `[PCG`, so it can be filtered.
