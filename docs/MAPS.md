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
back to zero to restore the original ground.

Terraforming is free in the scenario editor (`TerraformContext.ScenarioEditor`)
and costs `Terraformer.GameCostPerCubicMetre` (400) per cubic metre moved in a
game, refused when over budget. Each application moves a sample by at most 5 m.

In play, the terraform tool (keys 4 to 8: raise, lower, flatten, smooth,
restore; `[` and `]` for brush size) paints layer 1 through `TerraformCommand`,
ten applications a second while the button is held. Its panel shows what each
step moves and costs, and the running total. The start menu's **Scenario
editor** opens a city in the editor (see "Scenario editor" in
[UI.md](UI.md)); F9 (or `-oseditor`) stays as a developer shortcut that
switches between editor and game pricing in any city. Until the city budget
exists, nothing is refused for lack of money.

Roads grade the ground under them the same way. Each new segment gets a
height profile that follows the ground smoothed over about 30 m, meets its
junctions at their heights and is never steeper than 10 %. The ground is
levelled a little beyond the kerbs to that profile, with 1:1.5 cuttings and
embankments up to 45 m beyond. It all goes into layer 1 and is priced as
terraforming in the road command's context, so a road over a hill costs real
money in a game and nothing in the scenario editor.

## Never all at once

Layer 0 is a pyramid of 256x256 tiles: level L samples every 2^L cells, and the
top level holds the whole map in one tile (a 200 km map has 8 levels).
`TerrainMap` reads tiles from its source on demand and keeps at most 768 in an
LRU cache (about 200 MB).

Every level is a point sample of the same surface, so a coarse vertex has
exactly the height of the fine vertex under it. The renderer
(`TerrainRenderer`) draws a quadtree of 64x64-cell chunks, each from one
pyramid level, splitting chunks that are closer to the camera than 2.2 chunk
widths. Skirts hide cracks between levels. A 200 km map seen whole is about 40
chunks; a street-level view a few hundred.

## Sources of layer 0

| Source | Use |
| --- | --- |
| `ProceduralHeightSource` | Invented maps: sea, plains, hills, ridges from a seed. Stores nothing but its settings. |
| `TileFileHeightSource` | Maps written to disk, e.g. imported from real elevation data |
| `FlatHeightSource` | Tests |

## Real places

`MapImporter` cuts a rectangle out of real elevation data and writes it as a
tile map. The first supported data is Copernicus DEM GLO-30: free, worldwide,
about 30 m between samples, one GeoTIFF per 1 x 1 degree, downloadable without
an account from
`https://copernicus-dem-30m.s3.amazonaws.com/Copernicus_DSM_COG_10_N38_00_W010_00_DEM/Copernicus_DSM_COG_10_N38_00_W010_00_DEM.tif`
(change the latitude and longitude in both places; the name gives the tile's
south-west corner). `GeoTiff` reads these files directly (tiled float32,
deflate, floating-point predictor), so no GDAL is needed.

The map is centred on a latitude and longitude with a local equirectangular
projection: X is metres east, Z metres north. Heights between data samples
come from a Catmull-Rom spline, so 30 m data upsampled to 8 m stays smooth.
Elevation at or below 0.3 m counts as water and is lowered to 4 m under sea
level. Every imported map records the Copernicus attribution its licence
requires in `map.json`.

```
Unity.exe -batchmode -quit -projectPath . -executeMethod OpenSkylines.Editor.MapImport.ImportBatch ^
  -osimport-dem D:/dem/copernicus -osimport-out D:/maps/lisbon ^
  -osimport-name Lisbon -osimport-centre 38.72,-9.14 -osimport-size 40000,30000
OpenSkylines.exe -osmap D:/maps/lisbon
```

Lisbon, 40 by 30 km from two GLO-30 tiles (N38 W010 and N38 W009), imports in
about 25 seconds and takes 19 MB. There is also an editor menu, OpenSkylines >
Maps > Import Elevation Data.

### In one step

`RealMapBuilder` makes a map of any place from a centre and a size alone: it
works out which GLO-30 tiles and which OSM water the rectangle needs,
downloads whatever is not cached yet (under the game's data folder,
`Cache/`), and imports. Tiles that do not exist (open sea) are skipped and
remembered. Downloads use the system's curl, which ships with Windows 10 and
later, macOS and Linux, because overpass-api.de now accepts only TLS 1.3 and
Unity's own TLS stack stops at 1.2; UnityWebRequest is the fallback.
Overpass mirrors are tried in turn when one is busy.

```
Unity.exe -batchmode -quit -projectPath . -executeMethod OpenSkylines.Editor.MapImport.ImportBatch ^
  -osimport-out D:/maps/lisbon -osimport-name Lisbon -osimport-centre 38.72,-9.14 -osimport-size 40000,30000
OpenSkylines.exe -osrealmap 38.72,-9.14,40000,30000,Lisbon
```

Land use is downloaded and seeded the same way (`-osimport-landuse` when
importing from local files); the same file gives the geology hints
(wetlands, dunes, quarries, see [GEOLOGY.md](GEOLOGY.md)). Lisbon builds this way in about three minutes on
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
curl --data-urlencode "data=[timeout:180];(way[natural=water](S,W,N,E);relation[natural=water](S,W,N,E);way[waterway~'^(river|riverbank|canal|stream|ditch|drain)$'](S,W,N,E);relation[waterway=riverbank](S,W,N,E);way[landuse~'^(reservoir|basin)$'](S,W,N,E););out geom;" https://overpass-api.de/api/interpreter -o water.osm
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

## Map layers and the land-use plan

Besides height and water, a map carries category layers: one byte per cell,
in the same tile pyramid, at a cell size that is a power-of-two multiple of
the terrain's (`CategoryLayer`). The original cells come from the map; any
change made in a scenario or a game is kept apart as sparse override tiles
(`MapStorage.WriteLayerChanges`), so it saves on its own and the original can
be restored. Subsurface geology is another such layer (`geology`, 64 m
cells, see [GEOLOGY.md](GEOLOGY.md)).

The first is the land-use plan (`LandUse`, 16 m cells): unplanned,
residential, commercial, light and heavy industry, agricultural, natural,
protected reserve, park, transport. On real maps it is seeded from
OpenStreetMap land use, natural cover, leisure and protected areas, painting
larger areas first so smaller ones inside win, and protected areas last so
nothing overrides them. Every map has a plan; invented maps start
unplanned.

In play, L shows the plan over the terrain with a legend. In the scenario
editor (start menu › Scenario editor, or F9) a class picked in the legend can be painted with the
mouse; in a game the plan changes only through politics, which does not exist
yet, so painting is refused there.

## On disk

A map is a folder: `map.json` (definition and source), plus for tile maps
`layer0/L{level}/{x}_{z}.bin`, each a deflate-compressed tile of 16-bit
heights, and for imported water `water/L{level}/{x}_{z}.bin` (only tiles with
water; raw 0 means dry) and `water/lines.bin`, and `layers/{name}/` with a `layer.json` and deflated byte
tiles per level for each category layer (the land-use plan is
`layers/landuse`). `MapStorage.WriteLayer1` / `ReadLayer1` put layer 1 in a save game.

`map.json` also names the place's IANA time zone (`"TimeZone":
"Europe/Lisbon"`) and, for a generated map, the station climate it was made
with (`"Climate": "Porto"`); `climate.json` beside it holds the map's monthly
climate normals. Real maps get both when they are built. Both are optional:
older maps without them use the zone and climate of their place. See
[SKY.md](SKY.md#time-and-place).

## Trying it

The sandbox scene opens an invented 24 km by 16 km map. Player command line:

```
OpenSkylines.exe -osnewmap 50000,3000,7          # 50 km by 3 km, seed 7
OpenSkylines.exe -osnewmap 200000,200000,99      # the largest map
OpenSkylines.exe -osmap path/to/map/folder
```

## Known limits

- World positions are floats; at 100 km from the centre that is about 8 mm of
  precision. Fine for now; a floating origin may be needed for very large maps.
- Procedural layer 0 run through Burst and through managed code can differ by
  a few centimetres. Saves of invented maps should bake layer 0 to tiles if
  that ever matters.
