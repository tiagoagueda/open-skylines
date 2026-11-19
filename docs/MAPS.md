# Maps

A map is the ground a city is built on. Code: `Core/Terrain` (model, sources,
storage, terraforming), `Presentation/Terrain` (streamed view, map choice).

## Size and shape

Any rectangle up to 200 km a side, of any ratio: a 50 km by 3 km valley is as
valid as a 200 km square. The map is centred on the world origin, X across its
width and Z along its length. Heights sit on a regular grid, 8 m apart by
default (`MapDefinition.CellSize`), stored as 16-bit values in 0.1 m steps from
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

## On disk

A map is a folder: `map.json` (definition and source), plus for tile maps
`layer0/L{level}/{x}_{z}.bin`, each a deflate-compressed tile of 16-bit
heights. `MapStorage.WriteLayer1` / `ReadLayer1` put layer 1 in a save game.

## Trying it

The sandbox scene opens an invented 24 km by 16 km map. Player command line:

```
OpenSkylines.exe -osnewmap 50000,3000,7          # 50 km by 3 km, seed 7
OpenSkylines.exe -osnewmap 200000,200000,99      # the largest map
OpenSkylines.exe -osmap path/to/map/folder
```

## Known limits

- Roads drape over the ground with every vertex lifted onto it; they do not
  yet grade the terrain under them. Whether road grading should write layer 1
  (and cost money) is an open design question.
- World positions are floats; at 100 km from the centre that is about 8 mm of
  precision. Fine for now; a floating origin may be needed for very large maps.
- Procedural layer 0 run through Burst and through managed code can differ by
  a few centimetres. Saves of invented maps should bake layer 0 to tiles if
  that ever matters.
