# Maps

A map is the ground a city is built on. Code: `Core/Terrain` (model, sources,
storage, terraforming), `Presentation/Terrain` (streamed view, map choice).

## Size and shape

Any rectangle up to 200 km a side, of any ratio: a 50 km by 3 km valley is as
valid as a 200 km square. The map is centred on the world origin, X across its
width and Z along its length. Heights sit on a regular grid, 8 m apart by
default (`MapDefinition.CellSize`; see "Grid spacing" below), stored as 16-bit values in 0.1 m steps from
-500 m (so up to about 6,050 m).

## Two layers

| Layer | What it is | Who changes it |
| --- | --- | --- |
| 0 | The original terrain, from real elevation data or a generator | Nobody, once a game starts |
| 1 | The terraforming delta added on top of layer 0 | `Terraformer` only |

The ground anywhere is layer 0 + layer 1. Layer 1 is sparse (only 256x256
tiles someone edited exist), belongs to the save game, and can always be taken
back to zero to restore the original ground. Where something was built finer
than the map's cells, the detail layer adds 4, 2 or 1 m on top (see "The
detail layer" below).

Terraforming is free in the scenario editor (`TerraformContext.ScenarioEditor`)
and costs `Terraformer.GameCostPerCubicMetre` (400) per cubic metre moved in a
game, refused when over budget. Each application moves a sample by at most 5 m.

In play, the terraform tool (keys 4 to 8: raise, lower, flatten, smooth,
restore; `[` and `]` for brush size) reshapes the ground through
`TerraformCommand`, ten applications a second while the button is held. Its
panel shows what each step moves and costs, the running total, and how fine a
small brush works.

Two more tools in the terraforming menu (issue #699, no keys):

- **Even slope between two clicks.** Click one end, then the other (the right
  button forgets the first). `TerraformSlopeCommand` grades the straight strip
  between them (`Terraformer.GradeSlope`: `GradeCorridor` along the line cut
  into 32 m pieces) flat across the brush's radius either side, rising or
  falling evenly from the ground's height at one end to the other's, with the
  1:1.5 side slopes of a road bed (reaching at most 45 m past the strip; a
  deeper cut leaves a step there). The hint gives the length, width, both
  heights, the grade in percent, the earth moved and its price. One command,
  all or nothing, priced as other terraforming; at most 2 km long.
- **Level to a typed height.** A box above the toolbar takes the height in the
  player's units (metres or feet, above the sea; the hint reads the ground
  under the pointer). The brush then flattens towards it, as Flatten does.

Not yet: a typed height or grade for the slope's ends, a slope along a curve,
and picking the level from the ground with a click.

The brush works at the resolution its size calls for (issue #130). The tool
asks `map.Detail.SpacingForBrush(radius)`: about eight samples across the
radius (`TerrainDetail.BrushSamplesPerRadius`), so on an 8 m map a brush under
64 m shapes the detail layer (see below) at 4 m, under 32 m at 2 m and under
16 m at 1 m, and a larger one paints layer 1 on the map's cells as before
(0). The answer travels in the brush (`TerraformBrush.DetailSpacing`), so a
replayed command works at the same resolution. A detail brush raises,
lowers, flattens and smooths through `Terraformer.GradeDetail` (layer 1 is
not touched, each sample moves at most 5 m per application, |change| x
spacing² is priced as usual). **Restore** works on both layers whatever the
size: layer 1 back towards zero as ever, and in the same circle the detail
layer's residuals faded towards zero (below 1 cm they are cleared, so empty
tiles are dropped), priced together and refused together. Because a large
brush works on layer 1 and the residuals sit on top of it, a large brush
moves fine detail with the ground without flattening it; only Restore
clears it. The start menu's **Scenario
editor** opens a city in the editor (see "Scenario editor" in
[UI.md](UI.md)); its Export scenario writes the map with layer 1 folded
into layer 0 and the painted layers kept, as an ordinary map folder in a
scenario package (`MapStorage.WriteEdited`; see "Exporting from the
scenario editor" in [RULESETS.md](RULESETS.md)). F9 (or `-oseditor`) stays as a developer shortcut that
switches between editor and game pricing in any city. Until the city budget
exists, nothing is refused for lack of money.

Roads grade the ground under them the same way. Each new segment gets a
height profile that follows the ground smoothed over about 30 m, meets its
junctions at their heights and is never steeper than 10 %. The ground is
levelled a little beyond the kerbs to that profile, with 1:1.5 cuttings and
embankments up to 45 m beyond. It all goes into layer 1 and is priced as
terraforming in the road command's context, so a road over a hill costs real
money in a game and nothing in the scenario editor.

## The detail layer

Layer 1 sits on the map's own grid (4, 8 or 16 m), so a kerb, an embankment
or a building pad drawn into it is blurred over a cell. The **detail layer**
(issue #127, `TerrainDetail`, `TerrainMap.Detail`) splits cells into 4, 2 or
1 m only where something is built:

- **Tiles.** Sparse 64 m tiles (`TerrainDetail.TileSize`), made on demand,
  numbered from the map's minimum corner like everything else. Each tile is a
  quadtree leaf with one spacing (`DetailTile.Spacing`: 4, 2 or 1 m, always
  finer than the map's cells: `Allows(spacing)`; a 4 m map gets only 2 and
  1 m), holding 17, 33 or 65 samples a side. A 1 m tile is about 17 KB; a
  whole 5 by 5 km city at 1 m would be about 100 MB, so tools ask for the
  coarsest spacing that does (`SpacingFor(metres)`).
- **Residuals.** A tile holds heights *added* to layers 0 + 1 interpolated
  (`TerrainMap.CoarseHeightAt`), so a new tile (all zeros) is exactly the
  coarse surface and nothing jumps, and the terraform brush working on layer 1
  later still moves the ground under a pad, which keeps its shape. Tiles that
  go back to all zeros are dropped.
- **Refining.** Writing at a finer spacing than a tile has resamples it
  (bilinear; the finer grid holds every old sample, so nothing moves). Tiles
  never get coarser.
- **Shared edges.** A sample on a tile's edge or corner is written into every
  tile that holds it (up to four), making or refining them, so neighbouring
  tiles always describe the same line along their shared edge: the ground has
  no steps between tiles, whatever their spacings.
- **Reading.** `TerrainMap.HeightAt` is layers 0 + 1 plus
  `Detail.ResidualAt` (bilinear in its tile), so vehicles, utilities, the
  underground view, picking and terraforming costs all see the finer ground
  unchanged. `NormalAt` differences over the detail's spacing where there is
  detail. `TerrainMap.Sample` (the pyramid's grid) leaves it out; the
  renderer adds it (see "Drawing it" below).
- **Drawing it** (issue #128). The renderer's chunk quadtree continues below
  level 0 with the detail levels (`TerrainDetailLevels`): level -1 is half
  the map's cells, -2 a quarter, down to 1 m (4, 2 and 1 m on an 8 m map;
  8, 4, 2 and 1 m on a 16 m one), 64 cells a chunk like the others. A chunk
  at level 0 or below splits by distance as usual (measured from the ground
  under it rather than from sea level, so a hill town gets its detail), but only while
  `Detail.FinestSpacingIn(chunk)` is finer than its own spacing
  (`TerrainDetailLevels.HasFinerDetail`), so the rest of the map never
  leaves its cells. A detail chunk's vertices are layers 0 + 1 bilinear
  (each level-0 sample read once) plus the residuals
  (`TerrainDetailLevels.AddResiduals`, one tile lookup per run of vertices
  in it), so it is `HeightAt` exactly. Chunks at every level add the
  residuals at their own vertices too, so a fine chunk and its coarser
  neighbour agree on every shared vertex and the skirts (deepened by the
  chunk's largest residual) hide the T-junctions between, as between the
  pyramid's levels. Water below level 0 reads the nearest level-0 sample.
  A change (`Changed`, raised by `CommitDeltas` for detail as for layer 1)
  throws away only the chunks it overlaps, at every level; they are rebuilt
  within the same per-frame build budget (`m_BuildBudgetMs`, 6 ms), coarse
  ones first, the nearest built ancestor standing in meanwhile. A detail
  chunk costs about what a level-0 chunk does to build and draw.
- **Writing.** Only through `Terraformer`, so it is priced and comes only from
  player actions: `Terraformer.GradeDetail(map, area, spacing, shape, context,
  budget, apply)` sets every detail sample of `spacing` in `area` (world
  min.xy, max.xy) to `shape(position, current height)` (return the current
  height to leave a sample alone), at the area's finest existing spacing if
  that is finer, and prices |change| x spacing² per sample like any
  terraforming (each sample moves at most 50 m). Underneath, `TerrainMap.SetDetailHeight(spacing, sx, sz,
  height)` (internal) stores the height as a residual over the coarse ground,
  then `CommitDeltas` drops flat tiles, bumps `DeltaRevision` and raises
  `Changed`, as for layer 1. Write layer 1 first when a coarse change goes
  with a fine one.
- **Saving.** `MapStorage.WriteDetail` / `ReadDetail` (`TerrainDetail.Write` /
  `Read`: magic "OSLD", version, then each tile by Z then X with its
  coordinate, spacing byte and residuals), at the end of the `core.map` save
  section from its version 2; older saves load with no detail
  (`MapStorage.ClearDetail`). The same layer always writes the same bytes.

**Road grading and building pads** (issue #129) write both layers in one
priced step: layer 1 gets the coarse outline as before (what the map's cells,
water and drainage read), and the detail layer, at
`Terraformer.GradingDetailSpacing` (2 m; `GradingSpacing(map)` is 0 on a map
whose cells are already that fine, which then grades layer 1 alone), gets the
exact shape. `Terraformer.GradeRoadBed(map, path, onStructure, depth,
halfWidth, …)` (what `RoadGrading` calls) keeps layer 1 flat half a cell past
the kerbs and the detail only half a detail sample past them, so cuttings and
embankments (1:1.5, as before; viaduct pieces only cut) start at the kerb;
`GradePad` does the same for a plinth and its batters
(`Zoning.SlopedSite.PadHeight`). Each detail target is worked out from the
ground before the step, sample by sample; samples beyond the reach but where
layer 1's change shows through (a cell and a half around a corridor, a cell
around a plot) are pinned to the ground they had, so a neighbouring pad or
road keeps its shape. A corridor walks only the rows of samples near its
path pieces, so a long diagonal road does not walk its bounding box; where
the area already has finer detail, that spacing is used. The earth moved and
its price come from the detail samples (|change| x spacing²), layer 1 being
only their outline, and `TerraformResult.Cut` / `Fill` split it, the hooks
for pricing cut by geology (#232, #233). Everything is deterministic and
saved with the detail (`core.map` version 2; no format change). 2 m keeps a
fully built 5 by 5 km city at about 26 MB of detail; 1 m would be four times
that. Tests: `RoadGradingTests` (the road bed, determinism, saving),
`BuildingSlopeTests` (the pad).

For what comes next: the terraform brush (#130) picks
`Detail.SpacingForBrush(radius)` and grades through `GradeDetail` below the
map's cells, through layer 1 above (see the terraform tool, above). `TerrainDetail` is plain C# (no Unity
types), tested in .NET (`TerrainDetailTests`); `TerrainTests` covers it
through the map.

## Never all at once

Layer 0 is a pyramid of 256x256 tiles: level L samples every 2^L cells, and the
top level holds the whole map in one tile (a 200 km map has 8 levels).
`TerrainMap` reads tiles from its source on demand and keeps at most 768 in an
LRU cache (about 200 MB).

Every level is a point sample of the same surface, so a coarse vertex has
exactly the height of the fine vertex under it. The renderer
(`TerrainRenderer`) draws a quadtree of 64x64-cell chunks, each from one
pyramid level, splitting chunks that are closer to the camera than 2.2 chunk
widths, and below level 0 only where there is finer detail (see "Drawing
it" above). Skirts hide cracks between levels. A 200 km map seen whole is about 40
chunks; a street-level view a few hundred.

## Sources of layer 0

| Source | Use |
| --- | --- |
| `ProceduralHeightSource` | Invented maps: sea, plains, hills, ridges from a seed. Stores nothing but its settings. |
| `TileFileHeightSource` | Maps written to disk, e.g. imported from real elevation data |
| `FlatHeightSource` | Tests |

## The road to the outside

A new game on a generated map (not in the scenario editor, nor on a
scenario's own map or starting city) begins with a **main road** to the
outside world (issue #637, `MapCreation.QueueOutsideRoad`): a rural road,
free and already built, from the dry ground nearest the middle of the map to
the edge, where its end is within the 40 m that make a road end a link to
the outside ([ECONOMY.md](ECONOMY.md)). At its town end stand a 15 kV
**grid connection** (`power.grid_mv`), a **transformer kiosk**
(`power.transformer`) with a 15 kV line from it, and a **bulk water
connection** (`water.bulk_connection`). The kiosk and the water connection
are within 20 m of the road's end junction, so a 400 V cable and a water
main under any road joined there are fed; the player still lays both under
the streets, in an unbroken run back to that junction. (Buildings take only
400 V, which the 15 kV connection never feeds without a transformer.) All
are ordinary commands issued as the rules, so they are saved with the city,
replayed with it and not counted by tutorials.

`Core/Setup/OutsideRoadPlan` (tested in .NET) finds the route from the
ground's heights alone, so the same map gets the same road: a cheapest-path
search on a coarse grid (100 m, coarser past 25 km a side) that stays 1.5 m
above the sea and avoids steep ground, straightened where the straight line
stays dry and cut into pieces of at most 250 m. A start is looked for within
a third of the shorter side of the middle. A map where no dry route leads out
from there (an island) gets a road that bridges water: the search is run again
with water allowed at 25 times the price of dry ground, so the road crosses at
the shortest place, and each wet stretch becomes one straight bridge piece
(`OutsideRoadPlan.Bridged`, built as a constant-slope road, on a viaduct
where it runs high) from dry ground to dry ground. Crossings within 40 m of
each other join into one. A crossing longer than 500 m gets no road, and no
ferry is planned. Where the ground at the end is wet, the
connections stand at one of the next few corners; one with no dry spot is
left out.

On the map, a notification at the road's town end leads to it, and while the
city has no building yet, labels name the grid connection, the water
connection and the road ends leaving the map (`UI/Hud/ConnectionLabels.cs`).

**The planned starter area** (the quick start only, issue #636, see
[UI.md](UI.md) "Quick start"): the land-use plan by the road's town end is
set to homes on one side (100 to 300 m along the road, up to 230 m from it),
shops on the other near the end and light industry 420 to 520 m out
(`OutsideRoadPlan.StarterArea`, tested in .NET;
`MapCreation.QueueStarterArea`). Only the plan: no streets or zoning, which
are the player's to lay. Patches over water are left out. The changes are
`ChangeLandUsePlanCommand`s issued as the rules, saved in the map's layers,
and a notification leads there; L shows the plan.

Not yet: a ferry link to leave an island whose crossing is too long for a bridge.

## Real places

`MapImporter` cuts a rectangle out of real elevation data and writes it as a
tile map. The first supported data is Copernicus DEM GLO-30: free, worldwide,
about 30 m between samples, one GeoTIFF per 1 x 1 degree, downloadable without
an account from
`https://copernicus-dem-30m.s3.amazonaws.com/Copernicus_DSM_COG_10_N38_00_W010_00_DEM/Copernicus_DSM_COG_10_N38_00_W010_00_DEM.tif`
(change the latitude and longitude in both places; the name gives the tile's
south-west corner). `GeoTiff` reads these files directly (tiled float32,
deflate, floating-point predictor), so no GDAL is needed. Downloaded files are
untrusted: every size and offset in a file is checked against its length and
limits (images up to 2^20 pixels a side, tiles or strips up to 4096 x 4096
samples, at most 128 MB of decoded blocks cached), a broken file throws
`InvalidDataException` and is closed again, a block that will not inflate reads
as no data, and a bad tile closes the tiles opened before it
(`Tests/EditMode/ParserFuzzTests.cs`). A place name from the search becomes a
map folder name through `GridSpacing.SafeFolderName`: no "." or "..", no
Windows device names (CON, NUL, COM1...), no trailing dots, at most 100
characters, and it must stay a direct child of the maps folder.

The map is centred on a latitude and longitude with a local equirectangular
projection: X is metres east, Z metres north. Heights between data samples
come from a Catmull-Rom spline, so 30 m data upsampled to 8 m stays smooth.
The sea is what has no data, and the flat 0 m ground (within 0.3 m of it)
joined to that or to the map's edge: a flood fill on a 32 m grid
(`SeaRule`, issue #528) through near-zero samples only. Ground at or below
0.3 m beside that is the sea and is lowered to 4 m under sea level; land
lower than sea level elsewhere (a polder behind its dyke, the Dead Sea
shore, Death Valley) stays land below sea level, and neither the sea nor
the tide (`TidalMask` starts only from the sea) floods it. Longitudes are
wrapped to [-180, 180) everywhere (`Longitudes`, issue #531), and a map
across the antimeridian finds its tiles on both sides. Every imported map records the Copernicus attribution its licence
requires in `map.json`.

```
Unity.exe -batchmode -quit -projectPath . -executeMethod OpenSquare.Editor.MapImport.ImportBatch ^
  -osimport-dem D:/dem/copernicus -osimport-out D:/maps/lisbon ^
  -osimport-name Lisbon -osimport-centre 38.72,-9.14 -osimport-size 40000,30000
OpenSquare.exe -osmap D:/maps/lisbon
```

Lisbon, 40 by 30 km from two GLO-30 tiles (N38 W010 and N38 W009), imports in
about 25 seconds and takes 19 MB. There is also an editor menu, OpenSquare >
Maps > Import Elevation Data.

### In one step

`RealMapBuilder` makes a map of any place from a centre and a size alone: it
works out which GLO-30 tiles and which OSM water the rectangle needs,
downloads whatever is not cached yet (under the game's data folder,
`Cache/`), and imports. Tiles that do not exist (open sea) are skipped and
remembered for 30 days; only S3's own answer (its `NoSuchKey` or
`AccessDenied` XML) counts, so a proxy's 403 or 404 fails the build rather
than marking land as sea. Downloads use the system's curl, which ships with Windows 10 and
later, macOS and Linux, because overpass-api.de now accepts only TLS 1.3 and
Unity's own TLS stack stops at 1.2; HttpClient is the fallback (both work
off the main thread; the builder is made on the main thread, which loads
the shipped tide table, issue #529). Cancel stops a download at once
(issue #526). Overpass mirrors are tried in turn when one is busy.

What is cached is checked first (`DownloadChecks`, issue #527): an Overpass
answer must end in `</osm>` with no `runtime error` remark, an elevation
tile must be a TIFF, a cadastre page a GeoJSON feature collection.
Anything else is refused (and tried again on the next mirror), and such
files kept by older builds are deleted and downloaded again.

The map is written to `maps/.building/<name>` and moved into place only
when the terrain, buildings, streets and plots are all there (issue #530);
into an existing folder (a rebuild, or one holding the player's GTFS
feeds) the files are moved one by one with `map.json` last. As `map.json`
means "built" to the menu and `-osrealmap`, a failed or cancelled build
never leaves a half map. A half map made before this fix still opens as it
is: delete its folder to build it again.

```
Unity.exe -batchmode -quit -projectPath . -executeMethod OpenSquare.Editor.MapImport.ImportBatch ^
  -osimport-out D:/maps/lisbon -osimport-name Lisbon -osimport-centre 38.72,-9.14 -osimport-size 40000,30000
OpenSquare.exe -osrealmap 38.72,-9.14,40000,30000,Lisbon
```

Land use is downloaded and seeded the same way (`-osimport-landuse` when
importing from local files); the same file gives the geology hints
(wetlands, dunes, quarries, see [GEOLOGY.md](GEOLOGY.md)), painted over a
geological survey's map downloaded into `Cache/geology/` (EGDI 1:1 million
for Europe, LNEG 1:500 000 for Portugal; `includeGeology: false` skips it). Lisbon builds this way in about three minutes on
the first run; its land use alone is a 73 MB download, so very large maps
will need the land-use query split into pieces. In game, the new-game
screen's "A real place" tab does the same: point at a place, draw the
rectangle, choose the grid spacing.

### Grid spacing

The distance between height samples (`MapDefinition.CellSize`) is chosen
per map. For a real place the choices are 4, 8 (the default) and 16 m
(`GridSpacing`): GLO-30 has a sample about every 30 m, so 16 m still keeps
all of it and 32 m (offered for generated maps) would throw some away, while
4 m adds smoothness rather than real detail. A finer grid gives finer
terraforming, road grading, zoning and shores; each halving means four times
the samples, so four times the disk space (about 1 MB per million samples)
and build time. Runtime memory does not grow with it, as the tile cache has
a fixed size. A map may have at most 640 million samples (a 200 km square
at 8 m), so 4 m is limited to about 100 km a side; when the area is too
large for the chosen spacing the screen says so and builds at the next
coarser one. The screen shows the sample count and size before building.

The spacing is recorded in `map.json` with the rest of the definition, so
saves find their map by its fingerprint as before. Category layers are
multiples of the terrain grid, so they follow it: zoning is one cell, the
land-use plan two, geology eight (4, 8 and 32 m on a 4 m grid). A map built
at another spacing goes to its own folder (`Lisboa 4 m`), so it neither
reuses nor replaces the 8 m map of the same place. From the command line,
`-osimport-cell` sets it for the importer and a sixth field for
`-osrealmap`: `-osrealmap 38.72,-9.14,20000,20000,Lisbon,4`.

### Real landmarks

Assets with a real-world `[location]` (the base game's Monsanto and Monte da
Virgem towers, community landmarks) are placed by themselves when a new
game starts on a map made from a real place that holds them, with the same
projection as water and land use. See [ASSETS.md](ASSETS.md), "Landmarks,
real-world location and broadcasting".

### Buildings

A real place comes with its buildings (issue #150). `RealMapBuilder` asks
Overpass for every `building=*` way and multipolygon relation, in squares
of 0.05 degrees (about 5 km) on a fixed grid, each cached on its own
(`Cache/osm/buildings1_*.osm`), so a city is many small queries rather than
one too big for the server, and overlapping maps share them; a square that
cannot be downloaded is skipped. `OsmBuildings` reads them with the same
projection as water and land use and writes those whose middle is on the
map to `buildings.bin` in the map's folder (deflated; the outline, holes
included, is kept for each, and from version 2 whether it is listed
heritage, `heritage=*` or `listed_status=*`, issue #277; version 1 files
read as none listed). From local files:
`-osimport-buildings a.osm,b.osm`; `-osrealmap` and the new-game screen
download them. Polygons under 10 m² are left out, as are roofs, carports,
ruins and buildings under construction.

When a new game on the map imports the existing city (see Importing the
existing city), each one becomes a finished building
(`ImportOsmBuildingsCommand`, after the real landmarks; one standing where a
landmark was placed is left out):

| OSM | Becomes |
| --- | --- |
| Footprint | The polygon itself, courtyards and all (`FootprintOutline`, #263: cleaned, at most 64 points a ring, saved with the building); the building's footprint rectangle is its smallest bounding rectangle. A plain rectangle keeps no outline; an outline that cannot be used (a ring crossing itself) falls back to a rectangle of the polygon's area |
| `building=house/detached/terrace/...`, `apartments`, `residential` | Homes |
| `building=retail/supermarket`, `shop=*`, `amenity=restaurant/cafe/bank/...` | Shops; homes over a shop when the building is also residential |
| `building=commercial/office`, `office=*` | Offices |
| `building=industrial/warehouse/...`, `craft=*` | Industry |
| `building=barn/cowshed/greenhouse/...` | Farming |
| `building=school/church/hospital/...`, civic `amenity=*` | Drawn and kept, no homes, jobs or firm premises yet (services do not come from OSM yet) |
| `building=garage/shed/hut/...` | Drawn and kept, nothing in them |
| `building=yes` with nothing else | From the land-use plan where it stands: residential homes, commercial offices, industry, farmhouses; a house where the plan says nothing |
| `building:use` | Overrides the `building` value |
| `building:levels` | Storeys above ground; else `height` divided into storeys; else typical for the kind (a house 2, apartments 5, a shop 1) |
| `height`, `roof:height` | With levels, the storeys stretch to the height |
| `building:levels:underground` | Basement levels (else one; none for outbuildings) |
| `roof:shape`, `roof:levels` | Flat or pitched roof and its height; untagged, low houses and farm buildings get a pitched roof |
| `start_date` | The year it was built, for its style's era |

Homes and jobs come from the floor area like a generated building's. Each
takes the zone closest to its use and height (the lowest zone of its main
use that allows its height), so firms rent its premises and services treat
it like a zoned building; the zoning layer itself is not painted. Plots are
its footprint (the outline's bounding rectangle), so zoned plots keep off
it; where such plots overlap, demolishing picks the building whose outline
is under the cursor, and so does clicking to inspect; parking is what it is (none
required). Its plot key names the OSM element (`OsmBuildings.TryIdOf`). The
buildings are part of the game from then on and saved with the rest
(`zoning.buildings`); demolishing one frees its land.

Not yet: sites graded to the slope (they sit on the
highest corner like any building, the plinth takes the rest), services
(schools, hospitals) from civic buildings, `building:part` and
`min_level` (overhangs, towers on podiums), and splitting the land-use plan
by each building. A big city has hundreds of thousands of buildings: every
one is an entity, and the first build of the views takes a while.

### Census (starting population)

A real place whose existing city is imported starts with the people living
in its buildings (issue #265): after the buildings, `SettleCensusCommand` settles households drawn from the
place's census in their homes. See [PEOPLE.md](PEOPLE.md#starting-population)
for how. The figures come from, in order:

1. `census.csv` in the map's folder, if there is one: a small table for the
   place, written by hand or fetched once from a statistics office (for
   example Portugal's INE, Censos 2021, or France's INSEE, recensement de la
   population, Licence Ouverte 2.0). Lines are `key,value`, `#` starts a
   comment, numbers use a dot:

   ```
   area, Somewhere
   country, FR
   source, INSEE, recensement 2021
   licence, Licence Ouverte 2.0
   year, 2021
   population, 12000
   households, 5500            # or average_household_size, 2.2
   household_size, 1, 38       # shares of households of 1, 2, 3, 4 and 5+ people
   household_size, 2, 32
   household_size, 3, 14
   household_size, 4, 11
   household_size, 5, 5
   age, 0, 14, 16              # from, to (empty: and over), share of residents
   age, 15, 29, 17
   age, 30, 59, 38
   age, 60, , 29
   occupied_share, 0.82        # dwellings that are someone's usual residence
   ```

   What the table leaves out (sizes, ages, occupancy) comes from the shipped
   country figures when there are some; a table that is still incomplete is
   not used.
2. The shipped figures (`CensusCatalog`): Portugal as a whole and 21 of its
   larger municipalities, matched by the governed municipality's name in
   `territory.json` (accents and case ignored), from INE, Censos 2021,
   rounded (INE's terms allow reuse with attribution). A municipality has its
   own population (and, for Lisboa and Porto, its smaller households); its
   household sizes, ages and occupancy are the country's. Other Portuguese
   places get the country's figures; a map whose territory has no country
   code counts as Portugal when its centre is there. The figures are the
   definitive results, checked against INE's indicators on 28 November 2026
   (issue #588): 0011609 (residents by age, per municipality), 0011529
   (private households by size; Lisboa 2.25 and Porto 2.27 people each),
   0011509 and 0011510 (seasonal and vacant dwellings, so 69.4 % occupied).
   `CensusTests.TheShippedFiguresAreInes` holds them.

Invented maps, and real places outside Portugal without a `census.csv`,
start empty as before.

### Streets

A real place comes with its streets too (issue #149), at lane level:
`RealMapBuilder` asks Overpass for every `highway=*` way a street can be
(paths and cycleways included), in the same 0.05-degree squares
(`Cache/osm/streets_*.osm`), and merges them, each way once, into
`streets.osm` in the map's folder, with the railways of the same squares
(`railway=rail|narrow_gauge|light_rail|subway`, cached apart as
`Cache/osm/railways_*.osm`; issue #206). A map imported before then has
no railways until it is imported again. When a new game imports the existing
city (below), `CityImport` reads it (`OsmStreetNetwork`,
same projection as water and land use) and builds the streets through the
road editor, as if drawn by hand. How tags become lanes and how bridges,
tunnels and junctions are made is in [ROADS.md](ROADS.md#streets-from-openstreetmap).

### Importing the existing city

The new-game screen's real-place tab has **Import the existing city:
streets, buildings and people** (issue #151; `GameSetup.ImportExistingCity`).
It is **off by default**: a real place brings land and water only (a
roadmap decision; the import is mainly for scenarios and for playing a city
as it stands). The screen remembers the last choice; the other tabs never
import. Developer switch: `-osimportcity` turns it on for any new game on a
real place.

When the game starts, the real landmarks are queued first, then
`UI/CityImport.cs` reads `streets.osm` and `buildings.bin` off the main
thread and feeds the simulation, in order: the streets
(`ImportStreetsCommand`), the buildings (`ImportOsmBuildingsCommand`; one
standing on a landmark is left out), then the census population
(`SettleCensusCommand`, see [PEOPLE.md](PEOPLE.md#starting-population)),
which needs the buildings' homes, and last the real public transport lines
(`ImportTransitLinesCommand`, ten a batch: the GTFS feeds in the map's
`gtfs` folder and the OpenStreetMap routes in `transit.osm`, see
[TRANSIT.md](TRANSIT.md#real-lines-from-gtfs-and-openstreetmap)). Without
the option, none of them runs. A big city is tens of thousands of street pieces and hundreds of
thousands of buildings, so the work goes in batches, one command whenever
the command queue is empty (so at most one per tick): a street batch never
splits a street between two junctions (`OsmStreetNetwork.NextBatch`), and
batches grow by half while frames stay under 40 ms and halve when one takes
over 100 ms. A panel at the top shows the stage, counts and a weighted
progress bar (`CityImportProgress`: a street piece weighs as 20 buildings);
while the game is paused it waits and says so. At the end a notification
gives what was built and anything missing (a map made before streets or
buildings were downloaded has neither: build the place again).

Each batch is an ordinary command in the command log, so replays apply the
same ones. Not yet: saving during the import keeps what is built so far and
the rest is not resumed on load; street building slows as the network grows,
since every street still searches the whole road network for joins and
crossings (no spatial index: issue #143), so Lisbon's streets take minutes
even in batches.

### Plots

A real place comes with its land parcels where they can be had (issue
#261), so zoned buildings grow on real plots. `RealMapBuilder` asks
Overpass for OpenStreetMap's parcels (`place=plot`, `boundary=lot`,
`boundary=cadastral`; sparse in most places) in the 0.05-degree squares
(`Cache/osm/plots1_*.osm`), and where a known cadastre covers the place's
centre (`RealPlots.Cadastres`) its parcels too, as GeoJSON, page by page in
0.01-degree squares, each page cached on its own (`Cache/cadastre/`), so a
second map of the area needs no network:

| Cadastre | Service | Licence (recorded in the map) |
| --- | --- | --- |
| France: plan cadastral informatisé (DGFiP) | IGN API Carto, `apicarto.ign.fr/api/cadastre/parcelle` (`_start`/`_limit` pages of 1000) | Licence Ouverte / Etalab 2.0 |
| Portugal: Carta Cadastral Digital (DGT, SNIC) | DGT's INSPIRE cadastral parcels WFS, `snicws.dgterritorio.gov.pt/geoserver/inspire/ows` (`inspire:cadastralparcel`, GeoJSON in CRS:84, `startIndex`/`count` pages of 1000) | CC BY 4.0, credited as "Carta Cadastral Digital – Sistema Nacional de Informação Cadastral – Direção-Geral do Território" |

The Portuguese endpoint and the attribution were checked against the live
service on 28 November 2026 (issue #588): the licence and the wording above
are those of the layer's own description in the WFS capabilities. It covers
mainland Portugal only (-9.67 to -6.04 E, 36.93 to 42.18 N); a parcel's
reference is its `nationalcadastralreference`. If the service moves or
refuses, the square is skipped with a message and OSM and generated plots
cover the land. Much of urban Portugal is not in the geometric cadastre at all. A
cadastre can also be given as local files, for offline use or one not in the
table (France's Etalab files, `cadastre-<commune>-parcelles.json`, from
cadastre.data.gouv.fr, work as they are):
`-osimport-plots a.osm,b.json -osimport-plots-licence "Plots: ..."`.

`RealPlots` reads both (GeoJSON Polygon and MultiPolygon features, the
largest part of a multipolygon; coordinates that come latitude first are
turned round), with the same projection as buildings, keeps parcels of 20 m²
to 2 ha whose middle is on the map, drops an OSM parcel whose middle lies in a
cadastral one, and writes them to `plots.bin` in the map's folder (deflated:
each parcel's outline and an oriented rectangle of its area, lined up with
its smallest bounding rectangle; the attributions of the sources used).

In game, `PlotService` hands them to `PlotLayout` before it lays generated
plots, in key order (see [design/LAND.md](design/LAND.md), "How it works
now"): a parcel becomes a plot where its middle is zoned for buildings, it
lies in that one zone, a road runs within 12 m of one of its sides (it faces
the nearest), and it overlaps no road or other plot, so a parcel holding an
imported building stays that building's. A parcel narrower than half the
zone's narrowest frontage, wider than three times its widest, or shallower
than half its shallowest is left out; a deeper one keeps its front, the
zone's deepest plot; one reaching over the road gives up to 6 m of its front.
Generated plots fill the rest of the frontage. The plot key names the parcel
(`RealPlots.TryParseKey`). Plots stay derived data (nothing new in saves):
the parcels are part of the map, the same on every machine.

Not yet: plots in their real outline rather than a rectangle (#263),
parcels that touch no street (inner courtyards, rear lots), more cadastres
(Spain's Catastro and the Netherlands' BRK have INSPIRE services like
Portugal's), and a choice on the new-game screen to leave them out.

## Water

Water is part of the original map, beside layer 0: a water surface height for
every sample (NaN where dry), in the same tile pyramid. Water is not tied to
sea level: rivers fall as they flow and reservoirs sit above the valley.
Invented maps get only the sea, wherever layer 0 is below sea level
(`SeaWaterSource`). Imported maps take water from OpenStreetMap
(`WaterFeatures`, read from an Overpass XML file):

| OSM | Becomes |
| --- | --- |
| `waterway=river/canal/stream/ditch/drain` | A line at its real width (`width` tag, else 25 / 8 / 3 / 1.5 / 1.5 m) |
| `natural=water`, `waterway=riverbank`, `landuse=reservoir/basin` (ways and multipolygons) | An area, holes for islands |
| `tunnel=*`, `covered=yes`, fountains, reflecting pools | Ignored |
| `waterway=dam` (lines and areas), `waterway=weir`, `man_made=dyke` | A working dam where it holds back a lake or reservoir (`OsmDams`, issue #400; see "Dams" below) |

Levels come from the elevation: a line's surface follows the lowest ground
near it and never rises in the direction it flows (OSM ways point
downstream); a lake sits at the 20th percentile of the ground inside it. The
ground is only ever lowered: a U-shaped bed under each line, a bank sloping
up from it, and a bed 2 m under each lake. Lines at least two cells wide are
wet samples in the water raster; narrower ones (most streams) are kept as
vector lines in `water/lines.bin` and drawn as ribbons at their true width,
with the ground dipped under them. Areas are filled row by row and river
segments binned per tile, so Lisbon's 3,080 lines and 3,675 areas import in
under two minutes.

Roads cannot be built on water until there are bridges.

```
curl --data-urlencode "data=[timeout:180];(way[natural=water](S,W,N,E);relation[natural=water](S,W,N,E);way[waterway~'^(river|riverbank|canal|stream|ditch|drain)$'](S,W,N,E);relation[waterway=riverbank](S,W,N,E);way[landuse~'^(reservoir|basin)$'](S,W,N,E);way[waterway~'^(dam|weir)$'](S,W,N,E);way[man_made=dyke](S,W,N,E););out geom;" https://overpass-api.de/api/interpreter -o water.osm
```

Then add `-osimport-osm water.osm` to the import. OSM data is (c)
OpenStreetMap contributors under ODbL; the import records the attribution.

## Coastlines and tides

OSM coastlines (`natural=coastline`, the high-water line, land on the left of
each way) sharpen the shore: within 40 m of a coastline, the sea side is kept
just under high water and the land side just above it, so the shore lies
where OSM draws it rather than on the elevation data's 30 m steps.

The sea level is not a constant. Each map has a `Tide`: on real maps the five
main harmonic constituents (M2, S2, N2, K1, O1) of the nearest coast within
150 km, from the table shipped in `Resources/Data/tides_eot20.bytes`; on
invented maps, or when a range is given by hand (`-osimport-tide`), a simple
lunar tide with a spring-neap cycle. The tide runs on the calendar clock with
real astronomical arguments, so high water comes at the right hour on the
right date. Lisbon gets a spring range of about 2.7 m from the table.

At import, a flood fill on a 32 m grid finds the low land the sea reaches at
high water (`TidalMask`): marshes open to the sea flood, hollows behind
ridges and dykes stay dry. That land and the sea are stored at mean sea level
in the water layer and drawn at the current tide level; rivers below high
water rise with the tide near their mouths. Land the sea covers at high
water is not buildable. `-ostide 1.5` pins the drawn tide for checks.

The tide table is derived from EOT20 (Hart-Davis et al. 2021, DGFI-TUM,
doi:10.17882/79489, CC BY 4.0) by `Tools/tides/build_tide_table.py`: ocean
points next to land every 0.25 degrees, 31,777 points, 0.6 MB. See
`Assets/ThirdParty/CREDITS.md`.

## Water that changes in play

The water above is the map's own and never changes. Reservoirs, dug basins
and canals, and standing flood water live in a second, play-time layer over
it (`Core/Terrain/PlayWater.cs`, issue #392; the base of the dam series in
[design/DAMS.md](design/DAMS.md)):

- **Bodies, each one flat level.** A body (`WaterBody`) has a kind
  (reservoir, basin, canal, flood), a seed sample on its floor, an extent
  (the samples it may cover), a barrier (samples water cannot pass: a dam's
  wall, a lock gate), a full level and its level now. Change them only
  through `TerrainMap.PlayWater` (`Add`, `Remove`, `SetLevel`, `SetVolume`,
  `SetFullLevel`, `SetBarrier`).
- **Wet area from the ground.** When a body is made, and again when the
  ground under it (layers 0 + 1), its barrier or its full level change, a
  priority flood from its lowest point gives every sample in reach its fill
  level: the lowest surface at which it joins the water (its own ground, or
  the lowest sill between it and the bottom). At any level the wet area is
  exactly the samples whose fill level is below it, so the level can move
  every tick without a new flood. Where two bodies could reach the same
  sample, the lower id has it.
- **Level-to-volume table** (`WaterBody.Table`): area and volume every
  0.25 m from the bottom to the full level, from the same fill levels;
  `LevelAt(volume)` and `VolumeAt(level)` are exact inverses. Water accounts
  (#395) keep a volume and set the level from it.
- **One way to read it.** `TerrainMap.WaterSample`, `WaterSurfaceAt`,
  `WaterDepthAt` and `IsWater` give the effective water: play-time water
  where it is wet (it wins), else the map's (`FixedWaterSample` reads the
  map's alone). Tools, bridges, `SiteRequirement.FreshWater`, intakes,
  sewage in rivers (`WaterPollutionSession` forgets where the water was when
  `TerrainMap.WaterRevision` moves), the ambience and the renderer all go
  through these. Play-time water has no tide.
- **Drawn at its level.** `TerrainMap.WaterChanged` tells the renderer to
  rebuild chunks when a body is made or rebuilt, or its level has moved
  0.25 m since it was last drawn. The water mesh sits at the level; ground a
  body covers when full but not now (`BankSample`) is drawn as bare, silty
  bank (the terrain mesh's second UV channel, `Terrain.shader`).
- **Saved** in `core.play-water` (the bodies only; cells and tables are
  rebuilt on load, see [SAVES.md](SAVES.md)). Deterministic: fixed visiting
  orders, no time or random input.
- Not a fluid simulation: water cut off below a sill as the level falls is
  dry, not a pond of its own, except behind a flood wall or levee (ponds,
  issue #571, below). Extents are limited to 2048 x 2048 samples.

- **Crests** (issue #38, `PlayWater.SetCrests`): flood walls, levees and
  quays put their crest on the samples along their line; a body's priority
  flood takes such a sample's ground as at least the crest, so water
  crosses it only above the crest (and the wall's sample is wet only then).
  Bodies meeting a changed crest are worked out again. Crests are not saved
  here: `utilities.waterworks` (read before this section) puts them back.

Bodies come from dams (#394), dam breaks (#401), open pits (#135), canals
and high waters (#38, below), and rivers over their banks (#344, "River
floods" below). A stream's ribbon (`WaterLineRenderer`) stops where a body
stands more than 25 cm over its own water (`TerrainMap.PlayWaterBodyAt`,
`RiverMap.Drowned`) and carries on past the shore; its meshes are built
again, at most every 3 s, when the play-time water changes (issue #581).
Not yet: derived layers that read the water (heat island,
land value) see a changed level at their next rebuild.

## River flow

Each stretch of river carries its own flow, from the rain over the land that
drains to it (issue #393; `Core/Terrain/RiverFlow.cs`, in play
`Simulation/Utilities/RiverFlowSession.cs`; the plan is in
[design/DAMS.md](design/DAMS.md)).

- **The network, worked out from the map.** The map's river lines
  (`TerrainMap.WaterLines`, pointing downstream) are cut into stretches of at
  most 2 km (`RiverReach`). Each line's last stretch flows into the stretch of
  another line its end lies on (within 60 m or that river's width), unless
  that would loop; a line ending nowhere leaves the map or reaches the sea.
- **Catchments from the ground.** On a grid of at most 256 cells a side (at
  least 32 m cells), a priority flood from the map's edges and the sea gives
  every cell a way downhill with no pits (ties by cell index, so the same
  everywhere). Cells a line runs through are river cells (the widest line
  wins a shared cell); every other cell drains to the first river cell on its
  way down. That is each stretch's own land (`CatchmentM2`); adding up
  upstream gives `UpstreamM2`.
- **Rivers from beyond the map.** A line that starts within 100 m (or two
  grid cells) of the edge and that nothing flows into brings a river in, with
  a mean flow from its width, (width / 4.5 m)² m³/s (25 m wide: 31 m³/s),
  times the season beyond the map (`StandInClimate.RiverFlowPermille`).
  The map's real mean flow replaces it where the map gives one (below,
  "Real mean flows"); `RiverFlow.SetEdgeMean` sets one by hand.
- **Flow from the weather.** The utility solve adds up the rain and melting
  snow (`WeatherNow`; the stand-in climate without a sky) and the warmth; every
  3 game hours each stretch's land goes through a water account: sealed
  ground (from the heat island layer) sends 90 % straight off, trees (the
  tree cover layer) catch up to 20 %, the rest soaks into a soil store
  (120 mm) that runs off more the wetter it is, loses water to evaporation in
  the warmth and drains above 40 % to groundwater, which seeps back into the
  river over about 45 days and keeps it running in dry spells. Quick runoff
  reaches the river over 2 to 48 hours (longer for larger land). Land cover is
  read again each calendar month.
- **Passed downstream.** Stretches are visited upstream first; each one's
  channel holds its water for its travel time (1 m/s). Flows add up where
  rivers meet. Water intakes on a river (`OutputProfile.RiverFlow`) take what
  they gave; sewage works, storm outfalls and basins put back what they let
  out (`RiverExchange`), from the next step.
- **Who reads it.** River producers read the flow of the stretch within
  150 m of their edge (`RiverIntakes`): a water intake may take 30 % of it, so
  `water.river_works` (200 L/s) needs 0.67 m³/s for its full output; a small
  hydro plant diverts 70 % over 15 m of head, so 2 MW needs about 22 m³/s.
  Producers with no river line near (and every producer on maps without
  river lines) keep the stand-in seasonal curve. Sewage spills into a river
  are diluted by its flow (see water pollution in
  [design/NETWORKS.md](design/NETWORKS.md)).
- **Saved** in `utilities.river-flow` (the water account; the network is
  worked out again from the map). Started warm on a new game or an old save:
  soil half full, groundwater and channels at the season's flow.
- **Cost.** The network once per map (one flood over at most 65 536 cells);
  each step is a few dozen operations per stretch.

A click on a river with no tool in hand opens its stretch's card
(issue #581, `UI/Inspect/RiverInspector.cs`): the flow now against its yearly mean
and the lowest of the year (`FlowM3s`, `YearlyMeanM3s`, `LowestM3s`), the
land draining to it, what comes from upstream and its own land, intakes,
links to the dams on it and to the stretch it flows into, and where its mean
comes from. Across a reservoir the stretch carries on: a click on the lake
away from the drowned line opens the stretch its dam holds back, and the card
names the reservoir it runs through (with a link to the dam).

- **The river flow map mode** (`UI/Hud/RiverFlowOverlay.cs`, drawn by
  `RiverFlowView`): every stretch a band over the map as wide as its flow
  now (`RiverMap.HalfWidthM`: 3 m for a brook, about 12 m at 10 m³/s, 30 m
  at 1 000 m³/s, at most 40 m) and coloured by its flow against its yearly
  mean (`RiverMap.Band`: under a quarter red, under half orange, up to twice
  blue, up to four times violet, beyond that purple, in flood); across a
  reservoir a narrower pale band on the water; each dam a white disc. The
  legend (`MapLegend`) counts the stretches very low and in flood. Built
  again when the flows move on or the water changes, at most once a second.
- **Real mean flows.** A waterway tagged in OpenStreetMap with `discharge`
  (or `flow_rate`; m³/s, or l/s) keeps it (`WaterLine.MeanFlowM3s`, with its
  `name`); the importer writes them to `water/river-means.json` (a point on
  each river, its name and mean), which a map maker can also fill by hand
  from gauging data. On load (`MapStorage.ReadRiverMeans`, `TerrainMap.RiverMeans`)
  each is matched to the line nearest its point (within 100 m) when the
  network is built (`RiverFlow`'s `knownMeans`, in the file's order, a later
  entry for the same river winning). A river coming in from beyond the map
  then brings that mean instead of the width estimate
  (`RiverMeanSource.MapData`); a river rising on the map keeps the model's
  catchment flow, the real mean shown beside it. The card says which
  (`RiverFlow.LineSource`). Built from the map's files, the same on every
  machine; the water account saved in `utilities.river-flow` keeps the
  inflow it was saved with.

Not yet: a real mean on a river rising on the map calibrating its
catchment's runoff; the edge inflow is the gauged mean as such (the map's own land
adds to it below the edge); river lines (`WaterLines`) with their names in
`lines.bin` (only those with a mean get one, in `river-means.json`); lakes on a
river holding water back (reservoirs come with #395); the network does not
change when the player reshapes the ground.

### River floods

High flow sends a river over its banks (issue #344, `Core/Terrain/RiverFloods.cs`,
in play `Simulation/Utilities/RiverFloodSession.cs`): each time the rivers
move on, every stretch whose flow is over its bankfull flow (its 2-year
flood) floods the plain beside it as `Flood` bodies at stations every
400 m, the river's surface plus a rise that grows with the flow; flood
walls and levees hold it below their crests. Warnings come when a river
nears bankfull and rises, and close the flood gates. The water is in the
flood depth raster (#123, [design/LAYERS.md](design/LAYERS.md) "Flood
depth"), which flood damage and traffic read. The whole model, the
warning, the response and the disaster of a flood from upstream are in
[design/DISASTERS.md](design/DISASTERS.md) "River flood (issue #344)".
Droughts read low flow (#351).

## Dams

The player draws a dam's wall across a valley and picks its crest (the dam
tool in the water menu, issue #394). The game works the wall and the
reservoir out from the ground (`Core/Terrain/Dams.cs`, `DamPlanner`): the
wall's samples become the barrier of a `Reservoir` body in the play-time
water, its full level a little below the crest; the reservoir fills from
the river at the wall (`RiverFlow`, above) and the stretch below carries what
the dam lets out. How it works, and what the later dam issues build on, is in
[design/DAMS.md](design/DAMS.md), "Building a dam".

Real maps bring their dams (issue #400, `Core/Terrain/Import/OsmDams.cs`):
the importer reads `waterway=dam`, `waterway=weir` and `man_made=dyke` from
the water's Overpass answer, joins each to the still water within 50 m of
its line (a water tagged as a reservoir first), and keeps the joined ones
in the map folder as `dams.bin` with the water's level as it was carved.
At the first utility solve of a game the game plans each over the map's
ground and adds it finished and working, its reservoir full at the mapped
level. Dams with no water behind them stay as they are, logged. How it
works is in [design/DAMS.md](design/DAMS.md), "Real maps (#400)".

## Walls, quays and canals

Structures the player draws along the ground and the water (issue #38,
first version, 28 November 2026): `Core/Terrain/Waterworks.cs` (pure,
tested in .NET by `WaterworksTests`), in play
`Simulation/Utilities/WaterworksSession.cs` (stepped by the utility solve
after the dams, saved in `utilities.waterworks`), the commands in
`Commands/WaterworksCommands.cs` and the `wall`, `canal` and `highwater`
console commands ([COMMANDS.md](COMMANDS.md)), and click tools in the
"Walls and canals" menu (issue #569, `UI/Hud/PathToolsHud.cs` on `PathTool`):
a flood wall, a levee, a retaining wall, a quay, a navigation canal, a
drainage channel, a mill race and a storm channel (#617); click the line, Enter builds, the length, height and price
show as it is drawn (`WaterworksSession.PlanWall`, `PlanCanal`). The
submenu's "sizes" row sets them within the commands' limits
(`WaterworksDesign`): the height of flood walls and levees over the ground (1
to 10 m; a flood wall stops at 8), a quay's berth depth (3 to 25 m), which
side a retaining wall holds the high ground on, a canal's width (2 to 40 m)
and depth (1 to 8 m) and whether its banks are walled. More tools there act
on what is built, by a click on it: add a 10 m flood gate to a flood wall or
levee, open or close a wall's gates, repair a breach (priced), remove a wall,
levee or quay, fill in a canal. With no tool in hand, a click on a wall,
levee, quay or canal opens its card in the Selected slot (#569,
`UI/Inspect/WaterworksInspector.cs`): its size, the water it holds, a quay's
berth, cost and upkeep, a breach with a priced Repair button, each gate with
Open or Close, all at once, and Add a gate where it was clicked (priced),
and Remove or Fill it in, through the same commands. `NetworkLinesView` draws them as meshes swept
along their lines (#569, `UtilityMeshBuilder.AddExtrusion`): flood and
retaining walls as 0.6 m concrete walls to their crest (a retaining wall down
to its low side), levees as grassed banks with a 3 m crest and sides of 1 in
2.5, quays as a 1.2 m stone face from the dredged bed to the crest; canals and
irrigation canals are still bands of water. Every line is map points;
the ground is changed in layer 1 and the adaptive detail layer (#624), so it
is saved with the map's deltas and detail tiles. `Waterworks.Detail.cs` grades
at 1 m near a wall face or canal bank, requesting 2 m and then 4 m farther
out. Resolution belongs to a 64 m detail tile, so a tile touching the face
is fine throughout. Outside the grading corridor the existing surface is
preserved, including previous detail edits. Quay aprons reach the crest and
the water side reaches the dredged bed within one detail sample of the face;
the heightfield's remaining transition is at most that sample, not a whole
map cell. Retaining walls hold their step and levees grade their earth profile.
Concrete flood walls stand on the existing ground rather than filling earth
to their crest. A levee's gate or breach also opens its earth bank, and closing
or repairing it restores the intact bank. Fine canal banks keep the openings
to source water that the coarse plan leaves wet. Roads and building pads continue to use their existing detail
grading (`Terraformer.GradeRoadBed` and pad grading) before adding wall meshes.

New waterworks save their original and graded elevations and the samples
they own (`utilities.waterworks`, format 4). Removing a wall or filling a
canal restores its ground; reprofiling adds to the same restoration history.
Later structures and subsequent player edits keep their elevations, even
when they share a detail tile or coarse sample. Formats 1–3 still load;
without a backup of the original ground, their earthworks remain on removal.
The play-time water samples `TerrainMap.HeightAt`, including detail, so
shorelines and pond calculations use the finer surface at the water grid's
sample positions. The water simulation's grid spacing itself is unchanged.

- **Retaining walls** (`WallKind.Retaining`) hold a step in the ground
  instead of a slope: the high side (left or right of the line) is levelled
  to the wall's top (by default the highest ground behind it), and the low
  side to its foot if one is given, within 16 m of the line, so the whole
  step stands between neighbouring samples. Gravity walls go to 6 m,
  cantilever walls to 10 m, sheet piles to 8 m and never into hard rock;
  the cheapest type that stands that high is chosen unless one is asked
  for. Each goes into the ground by its type and height (gravity 0.3 h +
  0.6 m, cantilever 0.25 h + 1 m, sheet piles h + 1 m).
- **Flood walls and levees** (`FloodWall`, `Levee`) have a crest (the
  console's height is above the highest ground under the line): water
  from a river, the sea, the tide, a storm surge or a dam break does not
  cross them below it (the crests in the play-time water, above). Flood
  walls go to 8 m with a sheet-pile cut-off of 1.5 h (at least 3 m);
  levees are earth banks to 10 m, 3 m wide at the crest with 1:3 sides,
  much cheaper. **Overtopping**: water over the crest crosses and floods the
  land behind (a notice); a levee washes out when overtopped for half an
  hour or by 50 cm, a flood wall when overtopped by a metre for three
  hours. A **breach** (40 m in a levee, 12 m in a wall) lets the water
  through at any level until it is repaired (one and a half times what that
  length cost). **Gates** in a flood wall or levee are open (water passes as
  if there were no wall) or closed (it holds).
- **Quays** (`Quay`) are vertical walls at the water's edge: the game
  finds the water side, dredges it to the berth depth below low water (the
  map's tide below the mean sea level on the open sea, none on rivers and
  lakes) for 24 m out, fills the land side's apron to the crest (by
  default a metre above high water, or the land behind if higher), and
  places a bollard every 20 m. `WaterWall.DepthAt(tide)`,
  `LeastDepthM`, `MaxDraughtM` and `CanMoor(draught, tide)` tell ports,
  ferry piers and marinas (#213) what can lie there, keeping 30 cm under
  the keel; `Waterworks.Quays` lists them.
- **Canals** (`WaterCanal`) are dug along a line at the width and depth
  chosen at each point (1 to 200 m wide, 0.3 to 15 m deep), with earth or
  walled banks, for navigation or as drainage, irrigation, mill race or
  storm channels. One fills from the water at its first point (a river,
  lake or the sea, at that water's level), else it starts half a metre
  below the ground; its level holds along the line in **pounds**, a lock
  (navigable) or weir (the others) taking it up where the ground would put
  it more than 6 m in a cutting, or down where it would stand more than
  2 m above the ground on banks, at most 12 m a step and 150 m apart;
  deeper than 25 m or higher than 10 m is refused. The channel is dug to
  the pound's level less the depth; banks lower than the water plus 50 cm
  are raised (not where they stand in the river it fills from: there they
  are a gate). Each pound is a `Canal` body of play-time water held in by
  its banks and the gates to the next pound.
  **Navigable** canals carry boats of up to the narrowest width less a
  metre each side (and 25 m, the widest lock chamber) and the shallowest
  depth less 30 cm (`MaxBeamM`, `MaxDraughtM`, `Carries`), and say their
  European waterway class (`WaterwayClass`, CEMT I to VIa; 0 for small craft
  only); `Waterworks.NavigableCanals` lists them. Dug, a navigable canal
  joins the boats' water network (#214, `Waterworks.LinkToShipping`): a
  `Canal` lane along its line at its narrowest width and shallowest depth,
  each end joined by fairways to the water within 300 m, under
  `Waterworks.ShippingKey(id)` (saved by `shipping.boats`); removing it
  takes it off. Boats pass its locks without waiting for now.
- **High water** (`HighWater`, the `highwater` console command): a storm
  surge raises the sea at a point by some metres on top of the tide (the
  map's tide now, from the calendar), or a river flood raises the river line
  nearest a point at stations every 400 m for 2 km either way, each from the
  river's own surface there; it rises over 30 % of its hours, stands 30 %,
  and goes down over 40 %. Each station is a `Flood` body, so the walls hold
  it and flood damage reads it as it reads a dam break's wave.
- **Costs** (euros a metre of wall `h` high, times the geology under the
  foundation: soil 1, soft rock 1.3, hard rock 1.8, plus digging the
  foundation at the dam's prices; `WaterworksDesign`): gravity 200 h² + 400 h,
  cantilever 90 h² + 600 h, sheet piles 450 a metre driven; flood walls
  700 h + 120 h² and 300 a metre of cut-off; levees 15 a m³ of earth plus 200 a metre for
  the cut-off trench; quays 1 500 a metre of height from bed to crest, 500
  a bollard, the dredging at 10 a m³; canals their digging by the ground's
  dig class, banks' earth at 15 a m³, walled banks 450 a metre of length
  and height each side (earth lining 20 a metre), locks 3 million plus
  300 000 a metre of rise, weirs 100 000 plus 40 000 a metre (euros). Paid
  at once (`construction:waterworks`); upkeep 1 % a year, monthly
  (`Waterworks: upkeep`). Free in the scenario editor.
- **Who owns them:** flood walls and levees whoever the ruleset gives storm
  drainage, quays and canals whoever it gives water sources; the state's
  cost the city nothing and need `state.grid` (god mode); retaining walls
  are the municipality's ground works (`terrain.shape`).

- **Walls along roads and building pads** (issue #571): the road tool's
  "retaining walls instead of slopes" switch (beside the slope pictograms,
  `road walls on`, `RoadShape.Walls`) grades a road's cuttings and
  embankments as a vertical step at the kerb instead of 1:1.5 slopes
  (`Terraformer.GradeRoadBed(..., walls)`, in layer 1 and the detail layer,
  so the step is as sharp as the detail's 2 m), up to a 10 m step (higher
  keeps its slope); `Waterworks.PlanRoadWalls` puts a retaining wall along
  each side wherever the step is 30 cm or more, of the cheapest type that
  stands it, with its own top and foot at each point (`WaterWall.Tops`,
  `Feet`), priced as any retaining wall and paid with the road's
  structures, drawn and saved with the other walls; the city keeps them.
  Each wall is kept under its road segment (`WaterWall.RoadId`, the
  segment's persistent id; `Waterworks` keeps the segments built with
  walls): a junction splitting the road gives each piece the walls along
  it (`SplitRoadWalls`, the cost shared by length), a road widened later
  (`SetCrossSectionCommand`) gets new walls at its new kerbs and is graded
  with walls again, and a road removed takes its walls with it; bulldozing
  it gives back or charges for them by the road rules' refund
  (`RoadCostRules.DemolitionCents`, each wall by its own cost and age).
  A building pad cut a metre or more into its plot (`SlopedSite.WallsFor`)
  is levelled to the plot's back and side edges instead of battered, and
  its developer builds retaining walls there (`WaterworksSession.PadWalls`,
  `WaterWall.Private`: no upkeep for the city).
- **Ponds behind flood defences** (issue #571, `Core/Terrain/PlayWater.Ponds.cs`):
  a flood that goes down (or is taken away, or is cut off by a gate shut or
  a breach mended) leaves the water it cannot drain from basins against a
  flood wall or levee as a `Pond` body up to the basin's sill, instead of
  letting it vanish. While the flood stands, it gives the pond's samples
  up as its barrier; rising over the sill again, it takes the pond back.
  Rain fills a pond over its basin, 8 mm a day go to the sun and the
  ground, and a powered storm pump (lift station) within 60 m of one takes
  its water in at its inlet and pumps it through the storm drains to an
  outfall, as much as the pump and the drains carry
  (`UtilitySystem.AddPondInflow`, `PlayWater.DrainPond`); pumped dry, the
  pond goes. Storm drains that end at an outfall in a pond's basin (within
  20 m of the land below its sill, wet or not) let their water into the
  pond instead of a river (`UtilitySystem.FillPondsFromOutfalls`,
  `PlayWater.FillPond`); what the sill cannot hold spills. Flood damage reads ponds as flood water (the flood depth
  raster). Saved with the bodies (`core.play-water` version 2); the
  samples of flood walls and levees (`PlayWater.SetDefences`) come back
  with the crests.
- **Canals along their line** (issue #571): `ReprofileCanalCommand`
  (`Waterworks.PlanReprofile`, the "reshape a canal" tool: the sizes row's
  width and depth at the point clicked; `canal reshape <id> <width> <depth>
  [x z]`) gives a dug canal a new width and depth at each point: its
  levels and locks stay, the channel is dug wider or deeper, and where it
  gets narrower the old channel's edge is filled to the bank; priced for
  the earth and the extra wall of walled banks. A canal filling from a
  river takes water from the stretch at its first point and gives it back
  at its last (`Waterworks.AddRiverExchanges`): a navigable one its locks'
  water (1 500 m² chambers, 12 lockings a day) and its losses (10 mm a day
  over its water), a mill race its section at 0.5 m/s, an irrigation canal
  at 0.3 m/s (kept by its fields); drainage and storm channels take nothing
  and are outlets of the storm drains passing within 30 m of them, up to
  their section at 1 m/s (`UtilitySystem.AddCanalOutlets`), carrying that
  water to their last point and into the river there.

Canals are drawn at each point's own width (`NetworkLinesView.AddCanal`,
every 10 m between the points of the line): their water at the pound's
level, walled banks as concrete walls from the bed to the bank's top.

Not yet: the walls, levees and quays drawn as models (they are swept
meshes); a road narrowed keeps its walls where they stood; rain on the
land around a pond's basin beyond the drains; a storm pump whose outfall
lies in the same basin pumps round in a circle; the irrigation schemes'
canals (#398) dug as canals; floods from the rivers' own flow (`RiverFlow`) and storm surges
from the weather (they come from the console or a scenario); the height
bridges leave over a canal (`MaxAirDraughtM`, issue #35); flood gates
closed by a warning.

## Map layers and the land-use plan

Besides height and water, a map carries category layers: one byte per cell,
in the same tile pyramid, at a cell size that is a power-of-two multiple of
the terrain's (`CategoryLayer`). The original cells come from the map; any
change made in a scenario or a game is kept apart as sparse override tiles
(`MapStorage.WriteLayerChanges`), so it saves on its own and the original can
be restored. Subsurface geology is another such layer (`geology`, 64 m
cells, see [GEOLOGY.md](GEOLOGY.md)).

### Cell sizes and sparse layers

A layer's grid is a `LayerGrid` (`Core/Terrain/Layers/LayerGrid.cs`), shared
by every kind of layer so they agree on cells and tiles: the map, a **cell
factor** and the tile pyramid (256x256 tiles, level L sampling every 2^L
level-0 cells, as for the terrain). The cell factor is a signed power of two
(issue #107): 1, 2, 4... make cells that many times the terrain's (geology 8,
the land-use plan 2, zoning 1 on an 8 m map), and -2, -4, -8... make them
that many times *finer*, down to 1 m (`LayerGrid.MinCellSize`): a 2 m layer
on an 8 m map is -4, and `LayerGrid.FactorFor(terrainCell, metres)` picks it.
-1, 0 and other numbers are refused. Cells, tiles, cell centres and the cell
at a point (`CellsX`, `TilesX`, `CellPosition`, `CellAt`) come from the grid;
`CategoryLayer` passes them through unchanged.

A fine layer has many cells (a 24 km map at 1 m is 24,000 by 16,000), so it
is meant to be **sparse**: held only where it holds something. A layer is
sparse when its source says where it has content (`ISparseCategorySource`:
a `Background` value and, per level, the tiles that may differ from it;
`UniformCategorySource` has none, a map folder's tiles are the files it
has). Then:

- reading a cell outside those tiles and outside the changes gives the
  background without filling a tile (`CategoryLayer.Original`);
- `CategoryLayer.TilesWithContent(level)` lists the tiles that may hold
  anything else: the source's, plus those that read the change tiles (a
  coarse level's cell reads the level-0 cell at its corner, so a change
  reaches one tile per level, and the last tile of a row also reaches the
  extra edge cells); a dense layer lists every tile;
- changes are the same sparse override tiles as for any layer, so a fine
  layer painted in one street costs one 64 KB tile, and the save
  (`MapStorage.WriteLayerChanges` in `core.map`, format unchanged) carries
  only those tiles;
- the map file (`MapStorage.WriteCategoryLayer`, and through it the
  scenario editor's export, `WriteEdited`) writes only the tiles with
  content that are not all background, at every level, and the layer's
  `layer.json` has its signed `CellFactor` and its `Background`. A missing
  tile file reads as that background (0 in maps written before; they read
  as before, and their layers count as sparse with background 0, so
  exporting them writes only the tiles that hold something).

Drawing (the overlay in `TerrainRenderer.BuildOverlay`) picks the layer
level from the layer's own cell size, so a fine layer shows at its level 0
up close and as point samples further away. Layers without a sparse source
(a generated one, such as geology) stay dense: every tile is filled on demand
and written whole, which is fine for coarse layers but not for a fine one over
a whole map. Number layers (issue #108, `NumberLayer`) count their cell
size the same way, as a cell shift (`LayerGrid.CellShift`, log2 of the layer
cell over the terrain's; `LayerGrid.FactorOfShift` converts) with the same
1 m floor, and are likewise held only where they differ from a baseline.

**Number layers** (issue #108) hold a float per cell, blended between cells,
for fields such as noise, pollution, land value and heat
(`NumberLayer`, `TerrainMap.NumberLayers.GetOrCreate`): sparse 64x64 tiles
on the same cells, deterministic accumulate, spread and decay, saved in
`core.number-layers` or rebuilt by their owner, and shown on the terrain
through a colour ramp with a legend (`TerrainRenderer.ShowNumbers`,
`NumberLegend`). The whole API: [design/LAYERS.md](design/LAYERS.md).

The first is the land-use plan (`LandUse`, 16 m cells): unplanned,
residential, commercial, light and heavy industry, agricultural, natural,
protected reserve, park, transport. On real maps it is seeded from
OpenStreetMap land use, natural cover, leisure and protected areas, painting
larger areas first so smaller ones inside win, and protected areas last so
nothing overrides them. Every map has a plan; invented maps start
unplanned.

**Zoning unplanned land** (issue #631): in a **sandbox** game any zone may
be painted on unplanned land (`ZoningMap.UnplannedIsOpen`), so a new
generated or empty map can be zoned at once; the same holds for the gaps a
real place's seeded plan leaves. Land planned for a class keeps that class's
rule, and protected areas still apply. In a **scenario** only planned land
is zoned, so its author's plan decides.

In play, L shows the plan over the terrain with a legend. In the scenario
editor (start menu › Scenario editor, or F9) a class picked in the legend can be painted with the
mouse; in a game each stroke is a proposal politics decides as the ruleset
says (`land_use_plan_change`).

## Municipality boundary and territory

The players govern one municipality; the land around it belongs to its
neighbours. Code: `Core/Territory` (`TerritorySet`, `Municipality`,
`AdminBoundaries`; Unity-free, tested in .NET by `TerritorySetTests`),
`Core/Terrain/Layers/TerritoryLayer.cs` and `TerrainMap.Territory` /
`TerrainMap.TerritoryCells`.

- **The territory layer** (`territory`, 16 m cells like the land-use plan
  and districts): 1 is the governed municipality, 2 to 254 a neighbour, 0
  no known municipality (open sea, or past every boundary read). The
  municipalities' names and numbers are `TerrainMap.Territory`.
- **Real places** take OpenStreetMap's administrative boundaries
  (`boundary=administrative` relations). `AdminBoundaries.OverpassQuery`
  asks for the country around the centre (tags only) and every boundary of
  admin_level 7 and 8 touching the map, with geometry; the answer is
  cached in `Cache/osm/boundaries_*.osm` like the water and land use, so a
  second map of the place needs no network. The municipal level is per
  country (`AdminBoundaries.MunicipalityLevel`): 7 for Portugal's
  concelhos (8 there is freguesias), 8 for French communes and the rest of
  Europe, 8 where the country is not in the table. The governed
  municipality is the one around the map's centre (another queried level
  is tried when none of the country's is, then the nearest one); the
  others of that level that reach into the map are its neighbours,
  numbered by OSM relation id. The import writes `layers/territory/` and
  `territory.json` (names, OSM ids, level, country, attribution). A
  failed download does not fail the map: it is then governed everywhere.
  Offline import from a file: `-osimport-boundary file.osm`.
- **Invented maps** get `TerritorySet.Default`: the map less a margin all
  round (15 % of the shorter side, 250 m to 4 km) with its corners cut,
  and four unnamed neighbours (north, east, south, west) sharing the rest.
  It is worked out from the map's size, so `map.json` only says
  `"Territory": "default"`, and a save's description of an invented map
  carries it.
- **Older maps and saves** (no `territory.json`, no `"Territory"`) are
  governed everywhere, so nothing they had becomes refused.
- **Drawing it**: the scenario editor may redraw the boundary
  (`PaintTerritoryCommand`, console `territory paint`); in a game it
  changes only through politics, by annexation or merger
  (`AnnexTerritoryCommand`, `MergeNeighbourCommand`, issue #337; see
  "Annexation and merger" in [POLITICS.md](POLITICS.md)). The changes are
  layer overrides, saved in `core.map` like the land-use plan's.
- **Where it applies**: outside the scenario editor, zoning
  (`PaintZoneCommand`), changes to the land-use plan (`LandUsePlanning`,
  a proposal included) and districts (`DistrictLayer.Paint`, also in the
  editor: districts lie inside the municipality) act only on governed
  cells; the rest of a brush stroke is left alone. Roads, rail, utility
  lines and placed assets may still cross the boundary (the links to the
  neighbours), and buildings follow zoning.
- **Seeing it**: the Municipality overlay (`territory`) tints the governed
  municipality lightly and each neighbour in its own colour; the
  `territory` console command names the governed municipality, its
  neighbours and the one under the camera.
- **Neighbours simulated**: each neighbour is simulated coarsely, as summed
  residents, jobs, unemployment, quality of life and attractiveness, seeded
  from the shipped census figures where its name matches (issue #334; see
  "The neighbouring municipalities" in [PEOPLE.md](PEOPLE.md)); one a
  player or AI mayor comes to govern counts as governed land and is
  simulated in full (issue #305, "Governed neighbours" there).

Not built yet: a brush tool for the boundary in the scenario editor (the
console command stands in), neighbours simulated in full (with buildings
and households),
statistics for the governed municipality alone, boundary changes through
politics, and sub-municipal territories (parishes) for governance.

### City names

The city has a name of its own, apart from the map's (issue #626): the status
bar, the saves and screenshots show it. It is `GameSetup.CityName`, saved in
`core.game`; empty, the city goes by the map's name, as a real place's does and
every save from before.

- **Chosen** on the new-game screen's generated-map tab: a field filled with a
  name made from the seed, a die for another, and the player's own text
  accepted. A real or existing map keeps its own name. A scenario may set it
  (`start.city_name`); one that brings its own map keeps its starting city's
  name, or the map's. The scenario editor's start page edits `start.city_name`; an
  exported starting city also carries the city's name.
- **Renamed** in the game by a click on the name in the status bar
  (`SetCityNameCommand`, `politics.decide`: the head's). A player who governs a
  neighbour renames that neighbour. Names are cleaned as street names are
  (control and direction characters dropped, spaces joined) and cut to 40
  characters.
- **Generated** (`Core/Naming/CityNames.cs`) from the seed, the same on every
  machine, in the style of the ruleset's country (a map's own country first,
  for its neighbours); the neutral style for every other country. A map's
  neighbours with no name of their own (an invented map's) are named the same
  way, none twice and none the city's first name.
- **The parts are data:** every package's `city-names/*.toml` is read; a later
  package's file for a country replaces that country's style (`country = ""`
  is the neutral one). `core.rules` has the neutral parts, `core.rules-portugal`
  and `core.rules-france` theirs.

```toml
country = "PT"
patterns = ["{head} {place}", "{saint} {place}"]
taken = ["Vila Nova de Gaia"]       # real municipalities the patterns could give: never given

[parts]
head = ["Vila Nova", "Aldeia Velha"]
saint = ["São Martinho"]
place = ["do Carvalhal", "da Fonte Fria"]
```

No generated name may be a real municipality's: write parts that do not
combine into one, and list in `taken` any they could (the municipalities the
game ships census figures for are always taken). What is guaranteed, and
tested, is that no generated name is in `taken`. **The shipped `taken` lists
are not complete:** the repository has no list of Portugal's 308
municipalities or of France's communes. Portugal's holds the municipalities
with census figures in the game and some real names close to its patterns;
France's only those its ruleset names. Beyond them, the protection is that the
parts are chosen or invented so as not to combine into a real name, which has
not been checked against an official list. Add one to `taken` when it is in
the repository.

### Street names

Every street has a name (issue #627; streets themselves are in
[ROADS.md](ROADS.md), "Streets"). An imported street keeps OpenStreetMap's;
any other is generated (`Core/Naming/StreetNameStyles.cs`) from the world
seed and the street's id, with the city name generator, never a name already
in use in the city while the style has others, so every machine gives the
same streets the same names.

- **The style** is the ruleset's country's, else the neutral one, as for city
  names. Each kind of street has its own patterns: `local`, `collector`,
  `arterial` (avenues), `rural`, `motorway`, `trunk`, `footway` (lanes,
  passages) and `square` (the ring round a roundabout); a kind a file leaves
  out takes `local`'s. The kind follows the road's class.
- **The parts are data:** every package's `street-names/*.toml` is read; a
  later package's file for a country replaces that country's style
  (`country = ""` is the neutral one). `core.rules` has the neutral parts, in
  English; `core.rules-portugal` has Portugal's (Rua, Avenida, Travessa,
  Largo, Praça...) and `core.rules-france` France's (Rue, Avenue, Boulevard,
  Allée, Place...). Their people are invented first and last names. Any other
  country takes the neutral style until a package gives it its own.

```toml
country = "PT"
taken = []                          # names never to give

[patterns]
local = ["Rua {person}", "Rua {place}"]
arterial = ["Avenida {person}"]
footway = ["Travessa {person}"]
square = ["Largo {person}", "Praça {person}"]

[parts]
person = ["Dr. António Faria", "Dona Amélia Neves"]
place = ["do Moinho", "da Fonte"]
```

The multiplayer lobby shows no city name: it opens before the game (and so the
city) is chosen. In the game every player's status bar and the snapshot's save
header carry it.

## Protected areas

Heritage, nature and the flood plain as legal boundaries (issue #118). Code:
`Core/Terrain/Layers/ProtectedKinds.cs` (`ProtectedKind`,
`ProtectedAreaRules`; Unity-free, tested in .NET by
`ProtectedAreaRulesTests`), `Core/Terrain/Layers/ProtectedAreas.cs` and
`TerrainMap.ProtectedCells` (Unity tests: `ProtectedAreaLayerTests`).

- **The layer** (`protected`, 16 m cells like the land-use plan, sparse:
  only tiles with a protected cell are kept) holds `ProtectedKind` bits, so
  a place can be several kinds at once: 1 heritage (a listed building,
  monument or historic district), 2 nature (reserve, national or natural
  park), 4 flood plain. 0 is not protected; maps made before it have none.
- **Rules** (`ProtectedAreaRules`; the strictest kind gives the reason):

  | Kind | Zoning | Public service buildings | Utility facilities, car parks, depots | Stops |
  | --- | --- | --- | --- | --- |
  | Nature | refused | refused | refused | allowed |
  | Heritage | refused (no redevelopment) | allowed | refused | allowed |
  | Flood plain | no residential or mixed zones; others allowed | refused | allowed | allowed |

  Zoning is checked everywhere, the scenario editor included
  (`ZoningMap.Allowed`; `ZoningMap.Refusal` and `PaintZoneCommand.Reason`
  say why when nothing was zoned). Placing a building is checked outside
  the scenario editor (`PlaceServiceBuildingCommand`,
  `PlaceUtilityFacilityCommand`, `PlaceTransportFacilityCommand` refuse
  with a translatable `Reason`). Zoned buildings follow zoning; buildings
  already standing stay. Roads, rail and utility lines may cross protected
  land.
- **Real places** take it from the same OpenStreetMap land-use download
  (`LandUseFeatures.LoadProtectedAreas`; the query also asks for `heritage=*`,
  `flood_prone=yes` and `hazard=flood` areas): `boundary=protected_area`
  (`protect_class` 21-29, cultural assets, is heritage; the rest nature),
  `boundary=national_park` and `leisure=nature_reserve` are nature; areas
  tagged `heritage` are heritage; `flood_prone=yes` and `hazard=*flood*`
  are flood plain. Overlapping areas keep every kind. The import writes
  `layers/protected/` only where something is protected. The land-use
  plan's "Protected reserve" class is still seeded from the same protected
  areas.
- **Painting it**: the scenario editor adds or takes off a kind within a
  radius (`PaintProtectedAreaCommand`, console `protected add|remove`);
  protecting zoned land clears the zoning it now refuses. In a game it is
  fixed. The changes are layer overrides, saved in `core.map` with the
  other layer changes, and baked into the map when the editor saves it.
- **Seeing it**: the Protected areas overlay (`protected`) tints nature
  green, heritage ochre and flood plain blue (the strictest kind where
  several overlap); the `protected` console command names the kinds under
  the camera (or at a map point) and what they refuse.

Not built yet: a brush tool and legend for it in the scenario editor (the
console command stands in), flood plains worked out from the terrain and
rivers (return periods), building in a protected area by exception
(politics, permits), and protection of single OSM nodes (only areas are
read). Buildings standing in a heritage area, and single listed buildings
(OSM buildings tagged `heritage=*` or `listed_status=*`; the buildings
file is version 2 for it), are protected heritage: see "Heritage
protection" in [LAND.md](design/LAND.md) (issue #277).

## On disk

A map is a folder: `map.json` (definition and source), plus for tile maps
`layer0/L{level}/{x}_{z}.bin`, each a deflate-compressed tile of 16-bit
heights, and for imported water `water/L{level}/{x}_{z}.bin` (only tiles with
water; raw 0 means dry) and `water/lines.bin`, and `layers/{name}/` with a `layer.json` and deflated byte
tiles per level for each category layer (the land-use plan is
`layers/landuse`; `layer.json` holds the signed cell factor and the
background a missing tile reads as, see "Cell sizes and sparse layers"). A real place also has `buildings.bin`, its OpenStreetMap
buildings (see "Buildings" above), `plots.bin`, its land parcels (see "Plots" above), `dams.bin`, its dams joined to their reservoirs (see "Dams" above), optionally `census.csv` (see "Census"
above), and `territory.json` with its
municipalities (the territory layer is `layers/territory`; see "Municipality
boundary and territory"). `MapStorage.WriteLayer1` / `ReadLayer1` put layer 1 in a save game, and `WriteDetail` / `ReadDetail` the detail layer.

`map.json` also names the place's IANA time zone (`"TimeZone":
"Europe/Lisbon"`) and, for a generated map, the station climate it was made
with (`"Climate": "Porto"`); `climate.json` beside it holds the map's monthly
climate normals. Real maps get both when they are built. Both are optional:
older maps without them use the zone and climate of their place. See
[SKY.md](SKY.md#time-and-place).

## Trying it

The sandbox scene opens an invented 24 km by 16 km map. Player command line:

```
OpenSquare.exe -osnewmap 50000,3000,7          # 50 km by 3 km, seed 7
OpenSquare.exe -osnewmap 200000,200000,99      # the largest map
OpenSquare.exe -osmap path/to/map/folder
```

## Known limits

- World positions are floats; at 100 km from the centre that is about 8 mm of
  precision. Fine for now; a floating origin may be needed for very large maps.
- Procedural layer 0 run through Burst and through managed code can differ by
  a few centimetres. Saves of invented maps should bake layer 0 to tiles if
  that ever matters.
