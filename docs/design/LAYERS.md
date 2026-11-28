# Map layers: categories and numbers

How a map holds data per patch of ground besides its height and water, and
the API the environment and land systems build on. Two kinds of layer:

| | Category layer | Number layer |
| --- | --- | --- |
| Holds | One byte per cell: a class (land use, zone, district, geology unit) | One float per cell: a quantity (dB, µg/m³, € per m², °C, a 0..1 score) |
| Reads | The cell's class, unblended | Blended bilinearly between cells (`Sample`), so the field has no steps |
| Code | `Core/Terrain/Layers/CategoryLayer.cs`, grid in `LayerGrid.cs` | `Core/Terrain/Layers/NumberLayer.cs`, `NumberLayerSet.cs`, `NumberRamp.cs` |
| Where | `TerrainMap.Layer(name)` | `TerrainMap.NumberLayers.GetOrCreate(name, ...)` |
| Original cells | From the map's files (`layers/{name}/`), changes kept as override tiles | None: every layer starts at its baseline in each game |
| Saved | Changed tiles, in `core.map` | `Saved` layers in `core.number-layers`; `Derived` layers never |
| On screen | `TerrainRenderer.Overlay` + `OverlayColours` (byte → colour) | `TerrainRenderer.ShowNumbers(layer, ramp)` + `NumberLegend` |

Category layers are described in [MAPS.md](../MAPS.md) ("Map layers and the
land-use plan"); the rest of this page is about number layers (issue #108).
Systems that use them: land value (#109), noise (#110), air pollution (#112:
`air-pollution`, saved, 32 m cells, µg/m³ of fine particles above the
background, carried by the wind with `Advect`; see ENVIRONMENT.md),
ground contamination (#113), soil fertility (#120: `soil-fertility`, derived,
32 m, 0 to 1, with the saved `soil-depletion` farming wears), tree cover (#115), heat island (#116),
accessibility (#117), wellbeing (#126), natural resources (#121:
`resource-extracted-<kind>`, `resource-survey-<kind>` and
`resource-uncertainty-<kind>`, saved, 32 m cells, over amounts derived
from the geology; see GEOLOGY.md "Resource amounts"), crime (#287: `crime`, saved,
32 m cells, an index 0 to 100), height limits (#119: `height-limits`, derived from
saved surfaces, 32 m cells, world Y of the lowest limit), sewage in rivers and the sea
(#114: `water-pollution`, saved, moved cell to cell down rivers by its owner
with `HasTile` and `Get`/`Set`; see NETWORKS.md), flood depth (#123:
`flood-depth`, derived, 8 m cells, metres of flood water over the ground;
see "Flood depth" below), landslide risk (#124: `landslide-risk`, derived,
16 m cells, 0 to 1, from the slope and the geology; see "Landslide risk" below).

Water that changes in play (#392, `PlayWater`) is a layer of its own beside
these, on the terrain's samples in the same sparse 64x64 tiles: each sample
holds the body that can reach it and the level at which it joins that
body's water, so one flat level per body gives the wet area. See "Water that
changes in play" in [MAPS.md](../MAPS.md).

## Cells

A number layer covers the whole map. Cell (i, j) is centred on world
(`OriginX + i * CellSize`, `OriginZ + j * CellSize`) (the map's minimum
corner is the origin), the last row and column on the map's edge, exactly
as the terrain's samples and a category layer's level-0 cells are.

The cell size is the terrain's times 2^`CellShift`, the shift signed: 0 is
the terrain's cell, 2 four times coarser, -2 four times finer. Cells are
never finer than 1 m (`NumberLayer.MinCellSize`), and the shift runs from -4
to 6. This is the same grid as a category layer with
`LayerGrid.FactorOfShift(CellShift)` as its cell factor (issue #107), so a
number layer and a category layer at the same size line up cell for cell.
Ask in metres with `GetOrCreateMetres` (`NumberLayer.CellShiftFor` picks the
nearest power of two).

Pick the coarsest size that shows what matters: a field that varies over a
street's width wants 8 or 16 m, one that varies over a neighbourhood 32 or
64 m. Cells cost 4 bytes each where they exist.

## Sparse tiles

Cells are kept in 64x64 tiles, and a tile exists only where some cell
differs from the layer's `Baseline` (0 for most; an ambient level for some,
such as a city's background noise). The rest of the map costs nothing, so
fine layers over large maps are fine as long as what they hold is local.
`Decay`, `Diffuse` and `Clear` free tiles that come back to the baseline
(within `Negligible`, 1e-4 by default: pick units where that is nothing);
single-cell writes that do so leave the tile until `Compact`, `Decay` or a
save (which skips blank tiles). `TileCount` says how many exist.

## Kinds: saved or derived

- **`Derived`**: worked out from other state (noise from the traffic and the
  buildings, land value from what is near, accessibility from the networks).
  Its owner rebuilds it whenever its inputs change, usually with
  `Clear()` then writes, or `Fill(valueAt)`. Never saved: after a load, the
  owner rebuilds it from the loaded state. Most layers are this kind.
- **`Saved`**: state of its own that builds up over time and cannot be worked
  out again (ground contamination, the smog the wind has not cleared yet).
  Written whole (its tiles) by `core.number-layers` and read back into the
  same object, so the owner's reference stays good across a load.

Prefer derived: it cannot drift, needs no save version, and a change in the
model applies to old saves at once.

## The API

```csharp
// Ask for it whenever needed: a dictionary lookup. Same settings every time.
NumberLayer noise = map.NumberLayers.GetOrCreateMetres(
    "noise", NumberLayerKind.Derived, cellMetres: 16f, baseline: 0f, min: 0f);

noise.Clear();
foreach (var road in roads)                         // sources
    noise.Splat(road.X, road.Z, radius: 120f, value: road.Energy, NumberFalloff.Smooth);  // Add by default

float here = noise.Sample(x, z);                    // blended
float plot = noise.Mean(new LayerArea(minX, minZ, maxX, maxZ));
```

`GetOrCreate(name, kind, cellShift, baseline, min, max, negligible)` returns
the existing layer when the settings match; when they differ (a newer
version of the system changed its cell size or range), it makes a new layer
holding the old values resampled, and raises `NumberLayerSet.Added`. Names
are plain lowercase ids (`noise`, `air-no2`, `ground-contamination`); a mod's
layers start with its package id.

Reading:

| Call | What |
| --- | --- |
| `Sample(x, z)` | Bilinear blend of the four nearest cells: what the field is at a point |
| `Nearest(x, z)`, `Get(i, j)` | One cell, unblended (past the edge: the nearest edge cell) |
| `Mean(area)` | Mean of the cells whose centres are in an area (a plot); the blend at its centre when smaller than a cell |
| `Range(out low, out high)` | Lowest and highest cell (for scaling a legend) |
| `CellOf`, `CellX`, `CellZ` | Between world positions and cells |

Writing (each value clamped to [`Min`, `Max`]; NaN reads as the baseline):

| Call | What |
| --- | --- |
| `Set(i, j, v)`, `Add(i, j, a)`, `Combine(i, j, v, combine)` | One cell. Bumps `Revision`; call `Flush()` after a run to raise `Changed` once |
| `AddPoint(x, z, a)` | An amount at a point, shared between the four nearest cells by bilinear weights: the total grows by exactly `a` and `Sample` there reads it back. For point sources |
| `Splat(x, z, radius, v, falloff, combine)` | v x falloff(distance / radius) into every cell within the radius. Falloff `Flat`, `Linear`, `Smooth`; combine `Add`, `Max` (best coverage), `Min`, `Replace`. A disc under half a cell writes the nearest cell (adds through `AddPoint`), so small sources are never lost |
| `Fill(valueAt)` | Every cell from a function of its centre (a whole rebuild); keeps blank tiles free |
| `Decay(keep)` | Every cell towards the baseline: v = b + (v - b) x keep. Per step: keep = 0.5^(step / half-life) |
| `Diffuse(rate)` | Each cell moves rate x (neighbours - 4 x itself), rate up to 0.25; edges let nothing out, so the total is kept. Repeat for wider spread |
| `Advect(dx, dz)` | The field carried (dx, dz) metres, at most a cell each way: each cell takes the bilinear blend of where its contents came from, upwind. What reaches the downwind edge leaves the map, the baseline blows in at the upwind edge. Repeat for longer moves (smog in the wind) |
| `Clear()` | Everything back to the baseline |
| `CopyFrom(other)` | Another layer's values resampled onto these cells |

Change notices: `Revision` goes up on every change (the terrain overlay
redraws a chunk when it differs from the one it drew); `Changed(LayerArea)`
is raised by the area operations at once and by `Flush` for single cells.

### Determinism

Everything a simulation does to a layer must give the same bits on every
run, so the operations take no time or random input, visit cells in a fixed
order (tiles by Z then X, cells by Z then X), and `Mean` sums in double in
that order. Call them from the simulation tick with tick-based amounts
(never `Time.deltaTime`), in a fixed order of sources (by persistent id,
not by entity index or dictionary order). `Write` writes the same bytes for
the same cells. Floats are IEEE single precision and only +, -, x, / and
sqrt are used, which are exact-rounded on every platform the game ships for.

### Accumulate and decay: a pattern

A saved field that builds up and fades (smog, contamination):

```csharp
// Once a game hour, from the simulation:
NumberLayer smog = map.NumberLayers.GetOrCreate("air-pm", NumberLayerKind.Saved, cellShift: 2, min: 0f);
foreach (Emitter e in emittersByPersistentId) smog.AddPoint(e.X, e.Z, e.KgPerHour);
smog.Diffuse(0.15f);                       // spread to the neighbours
smog.Decay(0.92f);                         // settle and wash out
```

## Saving

`core.number-layers` (`Core/Saving/NumberLayerSaveSection.cs`, version 1,
order 7, right after the map and its districts) writes each `Saved` layer by
name: format version, name, kind, cell shift, cells across and along,
baseline, min, max, negligible, then the tiles that are not blank, by index,
as raw floats (`NumberLayer.Write`, `NumberLayerSet.Write`). Reading
(`NumberLayerSet.Read`) fills layers that already exist with the same
settings in place and makes the others; saved layers the save does not have
are emptied. A save without the section opens with every saved layer empty.
A layer whose system has since changed its settings is resampled the first
time the system asks for it (`GetOrCreate`). When a layer's meaning changes
(new units), give it a new name rather than reinterpreting old saves.

Number layers are not written into map folders: a map's own data is classes
(category layers); a scenario that wants a starting field (old industrial
contamination) seeds it from a category layer when the game starts.

## Showing a layer

```csharp
NumberRamp ramp = NumberRamp.Intensity(high: 75f, low: 40f);  // dB: hidden at or below 40
TerrainRenderer.ShowNumbers(noise, ramp);                      // replaces any category overlay
legend.SetEntries(NumberLegend.Entries(ramp, v => Translations.T("{0} dB", Mathf.RoundToInt(v)), rows: 5));
...
TerrainRenderer.HideNumbers(noise);
```

The terrain samples the layer bilinearly at 64x64 points per chunk and
filters the texture, so the tint is smooth; a category overlay, when one is
set, is drawn instead (setting `TerrainRenderer.Overlay` to a category layer
hides the numbers until it is cleared). `NumberRamp` maps a value to a
colour by blending between stops (0xRRGGBB at rising values), clamped past
the ends; values at or below `HideAtOrBelow` are transparent so the ground
shows through. Ready-made ramps:

| Ramp | For | Colours |
| --- | --- | --- |
| `Intensity(high, low)` | Bad in quantity: noise, pollution, heat | Hidden at `low`, pale yellow, orange, red, deep purple at `high` |
| `Goodness(high, low)` | Good in quantity: land value, tree cover, access | Pale to deep green, hidden at `low` |
| `Diverging(low, middle, high)` | A neutral middle: wellbeing, change | Blue, white at the middle, red |

`NumberRamp.Legend(rows)` gives evenly spaced values from the top down, and
`UI/Hud/NumberLegend.Entries` turns them into `MapLegend` rows with the
caller's labels (translated, with units). The opinion map
(`UI/Hud/OpinionOverlay.cs`) predates number layers and still quantises its
blend into a category layer.

## Tree cover and green space (#115)

The first layers built on this API. Code: `Core/Terrain/Layers/GreenCover.cs`
(Unity-free, tested in .NET by `GreenCoverTests`), kept up to date by
`Simulation/Assets/GreenCoverSystem.cs` (`GreenCoverSession`), shown by
`UI/Hud/GreenCoverOverlay.cs`.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `tree-cover` (`GreenCover.TreeCoverLayer`) | 8 m | Derived | Share of the ground under tree canopy, 0 to 1 |
| `green-space` (`GreenCover.GreenSpaceLayer`) | 16 m | Derived | Share of the ground that is vegetated (grass, gardens, fields, woods, and canopy), 0 to 1; never below the mean tree cover of its cell |

Readers (heat island #116, land value #109, wellbeing #126) get them with
`GreenCover.TreeCover(map.NumberLayers)` and `GreenCover.GreenSpace(...)`,
which always ask with the same settings, then `Sample` or `Mean` a plot. A
reader outside the simulation tick can call `GreenCoverSession.Update(em)`
first to be sure they are current.

Made from:

- **Land cover**: the land-use plan (`landuse`, seeded on real maps from
  OpenStreetMap's woods, heath, parks and fields) gives each cell a
  background (`GreenCover.LandTreeCover`, `LandGreenSpace`): natural land
  0.45 canopy / 0.9 green, protected reserve 0.55 / 0.95, park 0.25 / 0.85,
  farmland 0.05 / 0.6, everything else 0. Once the forest stands are laid
  out (#311, [FORESTRY.md](FORESTRY.md)), natural and protected land takes
  its stand's canopy instead (`ForestStands.CanopyAt`): 0.5 and 0.6 at most,
  rising as the trees grow, gone where they are felled, bare where land was
  newly left to nature. Rebuilt whenever the stands grow (every 30 days).
- **Trees**: every placed prop whose id says `tree` or `palm`, or whose icon
  starts with `tree` (`GreenCover.IsTree`): its crown is the ellipse inside
  its footprint (width x depth, turned to its heading), counted on a 4x4
  grid of points per cell and added to the cell's cover.
- **Green props** (`GreenCover.GreenShareOf`): allotments, gardens, lawns,
  meadows, hedges and planters (all green), grass pitches (all), five-a-side
  pitches (half: often artificial), playgrounds and plaza planters (0.3):
  their whole footprint, added to the green space.
- **Parks as public services** (issue #294): every service building's
  model footprint, green by its type's `green-space` per cent (a small or
  town park 85 %, a square 8 %; `GreenCover.ServiceSource`, see
  design/SERVICES.md), added to the green space. Rebuilt too when a service
  building is put up or pulled down or the service types change.

Overlaps add up and are capped at the whole cell. Rebuilt whole whenever a
placed asset is added or removed (`PlacedAssets.Version`), the plan is
repainted, the asset packages change or another map opens; never saved (a
loaded game rebuilds them). Deterministic: assets by id, rotation by a
series of + and x (`GreenCover.SinCosDegrees`), not the platform's sine.

Map mode: Overlays › Tree cover and green space, a green ramp with a legend;
the legend's last row switches between the two layers.

Not yet: buildings and roads do not clear the land-cover background (a road
through a wood still reads as wooded); only placed assets count (by hand,
in rows, or planted by the parallel tool), not trees drawn as decoration
around buildings or OSM's single trees until those become placed assets;
the canopy does not grow with the trees' age or change with the
season; a whole-map rebuild on every change (fast at these sizes, but a
city with very many trees would want rebuilds of the changed area only).

## Heat island (#116)

How much warmer than the open country each part of the city is, from what
covers the ground. Code: `Core/Terrain/Layers/HeatIsland.cs` (Unity-free,
tested in .NET by `HeatIslandTests`), kept up to date by
`Simulation/Zoning/HeatIslandSession.cs` (`HeatIslandSession`,
`HeatIslandSystem`), shown by `UI/Hud/HeatIslandOverlay.cs`.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `heat-island` (`HeatIsland.LayerName`) | 32 m | Derived, 0 to 12 | °C above the open country on a still, clear day (where the island is strongest) |

Readers get it with `HeatIsland.Layer(map.NumberLayers)` (or
`HeatIslandSession.Layer(em)`, which brings it up to date first), and the
heat now with `HeatIsland.DegreesAt(layer, x, z, HeatIsland.WeatherFactor(weather))`.

Per cell, warming less cooling, never below 0:

- **Warms**: the sealed share of the cell (roofs, roads, paved plots)
  x 3 °C; the sealed share of the neighbourhood (128 m cells, the cell's
  mean, spread six times by `Diffuse(0.2)`: about 200 m) x 4 °C; floor area
  over ground area (at most 5) x 0.6 °C. A dense, treeless downtown of
  four-storey blocks comes to about 6 °C, a leafy suburb 1 to 2.
- **Cools**: tree canopy in the cell (`tree-cover`) x 2.5 °C, other green
  ground (`green-space` less canopy) x 1 °C, green space in the
  neighbourhood x 1.5 °C (a park's cool island reaches the streets round
  it), water in the neighbourhood x 2.5 °C; the cell's own water share
  takes its share off (a river does not heat up).
- **Sealed ground** (`HeatIslandSession`): each building's footprint (1)
  and the rest of its plot (`PlotSealedShare`, 0.35: drives, yards, car
  parks), under construction too, not being demolished; roads on the ground
  in straight pieces of up to 40 m, their cross-section's width (not in
  tunnels or on viaducts). Counted on an 8x8 grid of points per cell
  (`HeatIsland.Stamp`), overlaps capped at the whole cell.
- **Weather** (`HeatIsland.WeatherFactor`, 0.1 to 1): wind mixes it away
  (1 up to 2 m/s, falling to 0.2 at 10 m/s), cloud keeps the country warm
  (x 0.4 overcast), rain x 0.6.

Rebuilt whole when the roads, the buildings, the tree cover and green
space (`GreenCoverSession.Revision`) or the terrain change, a calendar month
starts (water levels) or another map opens; never saved. Deterministic:
surfaces and floor areas sorted by position before they are counted, only
+ - x / and sqrt.

Effects:

- **Energy demand** (`UtilitySystem.FeltWeather`): each building's power,
  heating, gas and water demand see the temperature raised by the island
  where it stands times the weather factor (more cooling in summer, less
  heating in winter).
- **Health** (`LifeCycleSystem`): the day's outlook is warmed by
  `HeatIslandSession.HomesDegrees` (the layer's mean over households, x
  the weather factor) before `WeatherEffects.HeatColdMortalityPercent`.

Map mode: Overlays › Heat island, the `Intensity` ramp from +0.25 (hidden)
to +8 °C, a legend in degrees (or °F), the hottest cell, and how much of the
island today's wind and cloud let through.

Not yet: no day and night cycle (the island is mostly a night effect; the
layer is one reference, scaled by the weather only); roof and paving
materials (cool roofs, green roofs, light paving) and anthropogenic heat
(traffic, air conditioning, industry) are not counted; wind direction does
not carry it downwind; health reads one citywide mean, not each household's
home; land value (#109) does not read it yet (wellbeing, #126, does); the
whole-map rebuild runs on the main thread.

## Fire spread risk (#125)

How readily fire carries through each patch of ground, from greenery and
how close the buildings stand. Code: `Core/Terrain/Layers/FireRisk.cs`
(Unity-free, tested in .NET by `FireRiskTests`), kept up to date by
`Simulation/Zoning/FireRiskSession.cs` (`FireRiskSession`, `FireRiskSystem`),
shown by `UI/Hud/FireRiskOverlay.cs`.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `fire-fuel` (`FireRisk.FuelLayer`) | 16 m | Derived, 0 to 1 | The vegetation that burns: what wildfires (#347) spread through |
| `fire-risk` (`FireRisk.LayerName`) | 16 m | Derived, 0 to 1 | The fuel, less burnt ground, combined with the density of buildings: the map mode, building fires |
| `wildfire` (`FireRisk.WildfireLayer`) | 16 m | Derived, 0 to 1 | 1 where a wildfire burns, burnt ground up to 0.5 fading as it grows back (from the saved fires) |

Readers get them with `FireRiskSession.Layer(em)` / `Fuel(em)` (brought up
to date first) or `FireRisk.Layer(map.NumberLayers)` / `Fuel(...)`.

Per cell:

- **Fuel** (`FireRisk.FuelOf`): tree canopy (`tree-cover`, the cell's
  mean) x 1 plus the other green ground (`green-space` less canopy) x 0.6
  (grass catches quickly but holds little), at most 1; times the share of
  the cell not sealed by roofs and roads on the ground (firebreaks:
  counted on an 8x8 grid of points per cell, `HeatIsland.Stamp`, roads in
  straight pieces of up to 40 m as the heat island takes them); 0 on water.
  A natural wood comes to about 0.75, a park 0.6, farmland 0.35.
- **Density**: the share of the ground under roofs in the 48 m square round
  the cell (the cell and its eight neighbours); half the ground under roofs
  counts as wall to wall.
- **Risk** (`FireRisk.Combine`): 1 - (1 - fuel x fuel left) x (1 - 0.7 x
  density / 0.5), either carrying fire; a dense block of terraces with no
  greenery comes to 0.7, a leafy one more. Fuel left is what wildfires
  burnt and has not grown back (`Wildfires.FuelLeftAt`, two years).
- **Weather**: not in the layers. `FireRisk.Danger(weather, drought)` is
  today's fire danger, 0 to 1 (heat, dry air, wind, wet ground, rain,
  snow, the drought #351), rated by `FireRisk.ClassOf` (low, moderate from
  0.2, high 0.4, very high 0.6, extreme 0.8). Wildfires run with its square.

Rebuilt whole when the roads, the buildings, the tree cover and green
space or the terrain change, a calendar month starts (water levels),
another map opens, and once a game day while there is burnt ground (not at
every step of a burning fire, which counts its own burnt cells); never
saved. Deterministic: roofs and roads sorted by position before they are
counted.

Effects:

- **Building fires** (#288): a fire next door catches a building up to
  twice as easily where the risk is high (`FireSite.SpreadExtraPercent` =
  the risk in per cent, see SERVICES.md "Fire").
- **Wildfires** (#347): spread through `fire-fuel` (SERVICES.md "Wildfire").

Map mode: Overlays › Fire risk and wildfires, the `Intensity` ramp from 5 %
(hidden) to 100 %, a legend in per cent and today's fire danger; the
legend's last row switches to the `wildfire` layer (burning, burnt, growing
back).

Not yet: the fuel does not change with the season (dry summer grass);
building materials (timber against stone) are not counted; placed props
and service buildings count only through the green cover.

## Ground contamination (#113)

The first `Saved` layer: soil polluted by old industry and leaks, which
builds up over years, fades over decades and comes away only when cleaned
up. Code: `Core/Terrain/Layers/GroundContamination.cs` (Unity-free, tested
in .NET by `GroundContaminationTests`), stepped by
`Simulation/Zoning/GroundContaminationSystem.cs`, shown by
`UI/Hud/ContaminationOverlay.cs`, cleaned by
`Commands/ContaminationCommands.cs`, and the `contamination` console
command.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `ground-contamination` (`GroundContamination.LayerName`) | 16 m | Saved, 0 to 10 | An index in the spirit of the Dutch soil standards: 0.1 the target value (below it: clean), 1 the intervention value (past it the ground must be cleaned before homes or farms) |

Readers get it with `GroundContamination.Existing(map.NumberLayers)` (null
until something has contaminated the map: an untouched map has no layer
and costs nothing) and `Sample` a point.

Once a calendar month (`GroundContaminationSystem`, after ageing) every
source adds a twelfth of its yearly gain over a disc, highest at its centre
(`NumberFalloff.Smooth`), then the whole layer keeps
`GroundContamination.MonthlyKeep` (0.998557: halves in 40 years, written as
a constant so no `Math.Pow` runs in play). Sources are applied in (kind,
persistent id, x, z) order. Yearly gains at a source's centre:

| Source | Gain a year | Disc |
| --- | --- | --- |
| Finished, not abandoned buildings with industrial floor, by their zone's pollution class (0 none, 1, 2, 3 heavy; a real building outside any zone is class 1), times the industrial share of the floor | 0, 0.005, 0.02, 0.06 | The plot's half-diagonal |
| Waste-to-energy plant (as a landfill) | 0.08 | 60 m |
| Boiler heating plant, gas city gate (fuel stores) | 0.03 | 25 m |
| Biomass heating plant | 0.015 | 25 m |
| Wastewater works (sludge) | 0.005 | 40 m |
| Anything in `GroundContaminationSystem.Providers` (landfills, fuel stations, mods) | Its own | Its own |

A heavy plant brings the middle of its plot to the intervention value in
about 20 years and would level off near 3.5; a landfill takes about 15.

Effects on building:

- **New buildings**: a plot's daily chance of development
  (`DevelopmentSystem`) is multiplied by `GroundContaminationSystem.DevelopmentPermille`
  at its centre: zones for homes or farms by `SensitivePermille` (all of it
  up to the target value, none at the intervention value, straight between),
  shops and offices by `TolerantPermille` (down to half), industry not at all.
- **Homes standing**: the zoned housing market multiplies a building's
  attraction by `HomeAttractionPermille` (down to a quarter past the
  intervention value), so households take homes on clean ground first.

Clean-up: `CleanUpContaminationCommand(centre, radius)` (permission
`terrain.shape`, radius up to 200 m) sets every cell above the target value
whose centre is within the radius back to 0, at once. The municipality pays
`GroundContamination.Quote`: EUR 5 000 set-up plus EUR 40 per square metre
for each 1 of the index removed (budget line `construction:ground`; nothing
in the scenario editor). Refused off the map, on clean ground, or when the
city cannot afford it.

Old contamination: `SeedContaminationCommand(centre, radius)` (scenario
editor only, up to 5 km) raises cells under the land-use plan's heavy
industry (quarries, landfills, polluting plants) to 1.2 and light industry
to 0.25 (`GroundContamination.OldIndustry`), for brownfield scenarios.

Map mode: Overlays › Ground contamination, sand to dark earth (hidden below
half the target value), with a legend whose note gives the level where the
camera looks and what cleaning 50 m around would cost; its last row does
that clean-up.

Saving: the layer is written by `core.number-layers` like any saved layer;
no section of its own and no version bump. Saves from before #113 open with
no contamination.

Not yet: the ground does not spread contamination to the groundwater
(`GroundwaterField` has its own sewage pollution) or along it; no landfill
or fuel station exists in the simulation yet (they plug in through
`Providers`); clean-up is instant rather than a works site that takes
months; contamination does not yet harm health or land value (it lowers soil
fertility, #120)
(#109, #126 can read the layer); new games do not seed old contamination
automatically (only the scenario editor's command does).

## Soil fertility (#120)

How well the ground grows crops, worn down by farming and pollution and
won back by rest. Code: `Core/Terrain/Layers/SoilFertility.cs` (Unity-free,
tested in .NET by `SoilFertilityTests`), kept up to date by
`Simulation/Zoning/SoilFertilitySystem.cs` (`SoilFertilitySession`,
`SoilFertilitySystem`), shown by `UI/Hud/SoilFertilityOverlay.cs`.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `soil-fertility` (`SoilFertility.LayerName`) | 32 m | Derived, 0 to 1 | The fertility now: 0 nothing grows (water, rock, sealed or poisoned ground), 0.5 good soil (`Good`), 0.75 and up prime farmland (`Prime`) |
| `soil-fertility-natural` (`NaturalLayerName`) | 32 m | Derived, 0 to 1 | What the soil is by nature, before farming and pollution |
| `soil-depletion` (`DepletionLayerName`) | 32 m | Saved, 0 to 1 | What farming has taken out and not yet got back; absent until something farms |

### Natural fertility

Per cell (`SoilFertility.NaturalAt`), the product of, clamped to 0..1:

- **Parent material** (`ParentMaterial`, the geology unit, #131): alluvium
  0.9, volcanic 0.85, marl basin 0.7 (also unknown ground), clay vale 0.65,
  glacial till and coastal marsh 0.6, chalk 0.55, coal measures 0.5,
  limestone 0.45, salt basin 0.4, sandstone and granite 0.35, schist 0.3,
  peat bog 0.25, dune sand 0.15.
- **Slope** (`SlopeFactor`, the original ground's grade over the cell): 1
  up to 8 %, 0.4 at 30 %, 0.1 from 60 %.
- **Wetness** (`WetnessFactor`, the geology's water table with the
  scenario editor's overrides, #132): 0.5 under 0.3 m, 1 from 1 m.
- **Climate** (`ClimateFactor`, the map's climate normals, #341, colder by
  6.5 °C a kilometre above the station): temperature 0.2 at 0 °C rising to
  1 at 8 °C, 1 to 20 °C, 0.7 from 30 °C; precipitation 0.25 under 200 mm
  rising to 1 at 600 mm, 1 to 1500 mm, 0.8 from 3000 mm (leaching).
- **Land cover** (`LandCoverFactor`, the land-use plan, seeded on real maps
  from OpenStreetMap): farmland 1.05, woods, heath, reserves and unplanned
  land 1, parks 0.9, homes 0.85, shops 0.7, light industry 0.6, transport
  0.5, heavy industry 0.35.
- 0 where the map's water stands over the ground.

Rebuilt when another map opens or the geology, its overrides, the plan or
the climate change. It reads the ground and water as the map made them:
earthworks and water raised in play do not change it.

### Now: contamination and wear

`soil-fertility` = natural x `ContaminationFactor(contamination)` -
depletion, at least 0 (`SoilFertility.Combine`). Ground contamination (#113)
leaves all of it up to the target value, 0.4 at the intervention value, 0.1
from three times that. Rebuilt when the natural layer, the depletion or the
contamination change, the first time it is read after.

Wear (`SoilFertilitySystem`, once a calendar month, after the
contamination): every use of the soil (`SoilUse`, an oriented rectangle
with a rate a year) adds a twelfth of its rate to `soil-depletion` over the
cells it covers, by the share of each it covers (an 8x8 grid of points);
then all depletion recovers by `MonthlyKeep` (half in
`RecoveryHalfLifeYears`, 6 years): ground left fallow comes back by itself.
Uses are applied in (id, x, z) order. Today's uses: every finished, not
abandoned building with farm floor, over its plot, at `FarmWearPerYear`
(0.025) times the farming share of its floor; against the recovery that
levels off about 0.22 below the natural value. Anything in
`SoilFertilitySystem.Providers` adds its own: farm fields (#310,
[FARMING.md](FARMING.md)) wear at their crops' rates, and their farms' plots
are then left out (`SoilFertilitySystem.PlotWornByFields`).

Effects: developers of farm zones (`DevelopmentSystem`) multiply a plot's
daily chance by `SoilFertilitySystem.DevelopmentPermille`: all of it from
`Good` (0.5) up, falling straight to a quarter on bare ground.

### For farming (#310): the API

```csharp
// The fertility now at a point or over a field (brought up to date first):
NumberLayer soil = SoilFertilitySession.Layer(map);      // or Layer() for the open map
float here = soil.Sample(x, z);
float field = soil.Mean(new LayerArea(minX, minZ, maxX, maxZ));
int yield = SoilFertility.YieldPermille(field);           // against prime farmland: 1000 from Prime (0.75) up
FertilityClass c = SoilFertility.ClassOf(field);          // Unfit, Poor, Moderate, Good, Prime; Label(c) for the UI

// Fields wear (or rest) the soil: register once at start-up.
SoilFertilitySystem.Providers.Add((em, uses) =>
{
    foreach (var f in fieldsByPersistentId)
        uses.Add(new SoilUse(f.Id, f.X, f.Z, f.ForwardX, f.ForwardZ, f.HalfWidth, f.HalfDepth,
                             perYear: f.Crop.WearPerYear));   // negative: clover, manure, a cover crop
});
```

- A field's rate replaces the building's: a farm whose fields are
  providers should leave its plot out (or the plot wears too). Rates: about
  0.025 a year for ordinary cropping; hungry crops (maize, potatoes) more,
  grass and fallow 0 (they recover through `MonthlyKeep`), legumes or
  manure negative. The depletion never goes below 0.
- Read through `SoilFertilitySession.Layer`, which rebuilds what is stale,
  so the values depend only on saved state and a loaded game reads the
  same; never write the derived layers. `SoilFertility.Combine`,
  `NaturalAt` and the factors are plain functions for tests and previews.
- `SoilFertility.Wear(depletion, use, amount)` (then `Flush`) applies wear
  at once, for an event (a flood leaving silt: negative; topsoil stripped
  by building: positive).

Map mode: Overlays › Soil fertility, pale sand to deep green (hidden where
there is no soil), with a legend whose note gives the soil where the camera
looks: its class, out of 100, what it is by nature, and how much farming
has worn out.

Saving: `soil-depletion` is written by `core.number-layers` like any saved
layer; no section of its own and no version bump. Saves from before #120
open with unworn soil. The other two layers are derived and never saved.

Not yet: building over the ground does not strip it (only the land-use
plan's cover counts); irrigation does not lift dry climates; the natural layer's rebuild builds each
cell's geological column (fine on the map sizes we have; the scenario
editor's geology brush rebuilds it whole); erosion does not move soil
downhill; no console command yet.

## Traffic noise (#110)

Noise from road traffic, trains and trams. Code: `Core/Traffic/TrafficNoise.cs`
(Unity-free, tested in .NET by `TrafficNoiseTests`), kept up to date by
`Simulation/Traffic/NoiseSystem.cs` (`NoiseSession`), saved by
`Simulation/Traffic/NoiseSaveSection.cs`, shown by `UI/Hud/NoiseOverlay.cs`.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `noise` (`TrafficNoise.LayerName`) | 8 m | Derived, 0 to 140 | Level in dB(A) over about a day, the whole city; 0 where under 40 dB(A) (background) |
| `noise-near` (`TrafficNoise.NearLayerName`) | 2 m | Derived, 0 to 140 | The same, exact, in a strip 24 m either side of every noisy road and railway; 0 elsewhere |

Readers (land value #109, wellbeing #126) call
`TrafficNoise.LevelAt(map.NumberLayers, x, z)`: the 2 m layer where all four
of its cells around the point are set, the 8 m layer elsewhere; or read
`noise` directly (`Sample`, `Mean` over a plot) when 8 m is enough. Ready
effects: `TrafficNoise.QualityPenalty(dB)` (quality-of-life points),
`LandValuePermille(dB)` (1000 at 50 dB(A), 1 % less a decibel, at least
700) and `NoiseBp(dB)` (politics' `VoterHousehold.NoiseBp`).

Model (a simplified CNOSSOS-EU):

- **Emission**: per vehicle, rolling plus propulsion noise by speed:
  car, van or bike 99 + 30 log(v/70) and 94 + 10 log(v/70) dB(A); lorry or
  bus 104 + 30 log(v/70) and 104 + 10 log(v/70) (taken at no more than 90
  km/h); train 108 + 30 log(v/80) and 102 + 10 log(v/80); tram 98 + 30
  log(v/50) and 95 + 10 log(v/50); nothing is slower than 10 km/h (idling).
  The speed is the segment's limit.
- **Flow**: each segment's mean number of vehicles of each kind on it at a
  time (`SegmentTraffic`); divided by its length, vehicles per metre; times
  each vehicle's power, the segment's sound power per metre (so double the
  traffic is 3 dB more, and the flow is density x speed).
- **Falloff**: each segment is a line source (curves cut into pieces of 40
  m, pieces in tunnels left out), heard over half a sphere: level = power
  per metre + 10 log(angle the piece spans / (2 pi d)), d the perpendicular
  distance (at least 3 m), less 0.04 dB per metre to the nearest point (air,
  ground and what is in the way), out to where it falls under 40 dB(A) (at
  most 500 m). About 65 dB(A) 10 m from a street with 1000 cars an hour at
  50 km/h; about 65 dB(A) 100 m from a busy motorway.
- **Summing**: levels add as energies (`TrafficNoise.Sum`: 60 + 60 = 63 dB),
  in double, then become decibels. The 2 m strip holds the exact sum of the
  lines whose strips cover the cell, or the 8 m field there when that is
  louder (roads farther off).
- **Screening** (#111): for each line and cell, the decibels lost between
  the line's nearest point and the cell to the ground's shape and to noise
  walls (`Core/Traffic/NoiseScreening.cs`, see "Noise walls and the
  ground" below). `NoiseSession.Attenuation` (an `INoiseAttenuation`, null
  by default) adds anything more (buildings, a mod's obstacles); setting it
  rebuilds the layers; it must depend only on saved state, so a loaded game
  builds the same layers. An `INoiseLineAttenuation` is told each line
  first (`BeginLine`), to prepare what it can once per line.

The traffic: once a calendar hour `NoiseSystem` counts the road vehicles
(`TrafficSystem.CountRoadVehiclesBySegment`) and trains and trams
(`CountRailVehiclesBySegment`) on each segment; every 6 hours it folds the
mean of those counts into each segment's average (half-life 12 hours, so the
map shows about a day's noise, not a moment's) and rebuilds both layers. It
also rebuilds them, from the same averages, when the roads change and after
a load. It runs before the people (`PeopleSystemGroup`), so households read
the current layers.

Planes (#220) are heard too: at each build the noise of every runway's
take-offs and landings as of then (`AirTraffic.FoldNoise`, saved with the
flights) becomes noise lines along the take-off run and climb and the final
approach and landing run, up to 600 m above the runway
(`AirTraffic.NoiseLines`; see "Flights" in [AVIATION.md](../AVIATION.md)).

Effects: each household's quality of life loses one point a decibel over 50
dB(A) at its home, at most 25 (`HouseholdMonthSystem`), which lowers its
satisfaction and makes leaving likelier.

Saving: `traffic.noise` (see SAVES.md) holds the averages and the pending
counts; the layers are rebuilt from them, so a loaded game reads exactly the
noise the saved one did. Saves from before #110 start quiet and fill in
over the first hours.

Map mode: Overlays › Noise, the `Intensity` ramp from 45 (hidden) to 75
dB(A), with a legend in decibels and the loudest level. It draws the 8 m
layer (the terrain tints at about 4 m a texel at best, so the 2 m strip
would not show).

Not yet: buildings do not shield or reflect (only the flat excess
attenuation stands for them);
the speed is the limit, not what the traffic manages (a jam is as loud as
free flow); no day, evening and night weighting (Lden); industry,
construction and stadiums make no noise yet (aircraft do, within the 500 m
reach of every line); politics' voters do not read
it yet (no real voter directory exists; `NoiseBp` is ready). The rebuild
runs on the main thread and visits every cell within each line's reach;
a big city may want it in a job (see below). The logarithms and arctangents
are not guaranteed bit-identical across platforms; effects go through
whole-number penalties.

### Noise walls and the ground (#111)

What stands between a road and a home takes sound away. Code:
`Core/Traffic/NoiseScreening.cs` (Unity-free, tested in .NET by
`NoiseScreeningTests`), built by `NoiseSystem` before each rebuild of the
noise layers.

- **The edge**: in the vertical plane through the source (the line's
  nearest point, 0.5 m over the road; a line keeps its road's heights, so a
  viaduct or a cutting is heard from where it is) and the listener (4 m
  over the ground, the height of the EU's strategic noise maps), the edge
  that cuts the line of sight deepest: the top of a noise wall the path
  crosses, or the ground along it (hills, the shoulder of an embankment,
  the top of a cutting).
- **The loss** (ISO 9613-2, one diffracting edge): 10 log10(3 + 20 δ /
  λ) dB, δ the detour over the edge (source to edge to listener, less the
  straight line), λ = 0.68 m (500 Hz, where road noise's A-weighted energy
  is), at most 20 dB; nothing while the listener sees the source. A 3 m
  wall 6 m from the road's centre takes about 10 dB at 20 m, 11 dB at
  40 m and 12 dB at 100 m; a 10 m ridge hides a road from the valley
  behind it (about 15 dB); an 8 m embankment shields the ground at its foot
  (about 6 dB) but not the homes 300 m off.
- **Ground**: read through a cache of 4 m samples (`NoiseScreening.GroundAt`,
  bilinear), kept until the terrain changes (`TerrainMap.DeltaRevision`,
  which also rebuilds the layers, as a load would). Along each path at
  most 12 samples: at 2, 5, 8 and 12 m from the source (embankment
  shoulders, cutting tops), then evenly; the deepest is taken exactly.
- **Walls**: each walled edge of a road or railway, between its junctions,
  cut into straight panels of at most 20 m (`NoiseSystem.AddWalls`, which
  the wall meshes use too), tops at the road's height plus the wall's;
  none in tunnels.
- **Cost bound**: per line (`BeginLine`), the walls within 50 m of it are
  picked once (a 64 m grid), and the ground is skipped outright when
  nothing in the line's reach rises above the lowest the sound path can
  be (flat ground costs nothing). Measured in .NET (500 loud lines, reach
  450 m, a 2 km map): the plain build about 0.6 to 0.9 s, with walls about
  1.1 to 1.7 s, on ground that is hilly everywhere about 2 s.

Noise walls are part of a road's or railway's cross-section
(`CrossSection.NoiseWalls`: left, right or both edges, and
`NoiseWallHeight`, 1 to 8 m, 3 m by default), standing just outside the
outermost strip, so the road keeps its width. Put them up with the road
tool's **Noise walls** supplement (roads menu, street row; the Tracks menu
for railways and tram track), then draw or upgrade the road (Upgrade mode
rebuilds a road with the tool's cross-section), or `road walls on` in the
console. They go through `BuildRoadCommand` and `SetCrossSectionCommand`,
so they are paid for by the road's owner and need the same permission
(`roads.build`, or the state's for state roads): EUR 350 a square metre of
wall face (`road_costs.noise_walls`), 1 % of that a year to keep
(`road_costs.upkeep.noise_walls`), shown as their own item of the price.
Saved with the road by `core.junctions` (version 4); drawn by
`Presentation/Roads/NoiseWallPresenter.cs` as grey-green panels on posts
every 4 m.

Not yet: buildings do not screen (the hook takes them; a footprint grid
would do); only the deepest edge counts (no double diffraction over a wall
and a hill, which ISO allows up to 25 dB); walls more than 50 m from a road
do not screen its noise; walls do not reflect noise to the other side; the
near layer is the louder of its own sum and the 8 m field, so right behind
a wall (within a cell or two of 8 m) it shows less of the wall's benefit
than farther back; the ground screening on very hilly maps costs up to
about three times the plain build (a per-line horizon table would cut it).

## Accessibility and walkability (#117)

How many jobs each place can reach within half an hour, door to door, by
each way of getting about; and how many of the everyday needs are within a
quarter of an hour on foot (the "15-minute city"). Land value (#109) reads
these layers; service coverage by travel time (#280) reuses the machinery.

| Layer | Cells | Holds |
| --- | --- | --- |
| `access-walk` | 32 m | Jobs within 30 minutes on foot |
| `access-bike` | 64 m | Jobs within 30 minutes by bike (a minute to get the bike out and lock it) |
| `access-transit` | 64 m | Jobs within 30 minutes by public transport and on foot |
| `access-car` | 128 m | Jobs within 30 minutes by car (four minutes to get to the car and park it) |
| `walkability` | 32 m | Share of the five needs (work, shops, school, health, leisure) within a 15-minute walk, 0 to 1 |

Ask for them with `AccessibilityLayers.Jobs(map.NumberLayers, AccessMode.Transit)`
and `AccessibilityLayers.WalkabilityLayer(map.NumberLayers)` (names, cell
sizes and limits are constants there), then `Sample` or `Mean` as usual.
Jobs are a count (not a share): compare places within one city.

**Machinery** (`Core/Accessibility/`, pure, in the .NET tests):

- `TravelGraph`: a network for one mode, nodes on the map and directed
  edges with seconds; access nodes are where trips start and end, found with
  `Nearest(x, z, radius, max, list)`. `Clone`, `Fingerprint`.
- `TravelSearch`: Dijkstra's search from a point (`From(x, z, AccessRule, limit)`)
  or from chosen nodes (`AddStart`, `Run(limit)`), stopped at the limit, so it
  costs only what is in reach. `Settled`, `SecondsTo(node)`,
  `SecondsToPoint(x, z, rule)`. Equal times settle by node index. This is
  what #280 should use: one search from each service building to its
  catchment, or one from each place.
- `AccessRule`: how a trip gets on and off a network (radius, nodes tried,
  walking seconds per metre, seconds added at the start).
- `TransitAccess.Build(walking, lines)`: public transport as a graph over the
  walking one: stops linked on foot to the nearest corners, boarding waits
  half the headway, riding takes the line's leg seconds, changes walk.
- `AccessibilityModel`: the places (`Opportunity`: position, jobs,
  `NeedKinds`), each hung off its nearest node; `Measure(mode, x, z, limit,
  needsLimit, out jobs, out needs)` for one point; `Step(layers, step)` and
  `SweepAll(layers)` for the layers.

**Graphs from the game** (`Simulation/Accessibility/AccessibilitySystem.cs`):
`AccessGraphBuilder.Build(trafficNetwork, mode)` puts a node at every
intersection and every 120 m along the streets, with the fastest lane
the mode may use between each pair: walking both ways along pavements at
1.3 m/s, bikes at up to 4.2 m/s, cars at the speed limit, each with a few
seconds per junction (no turn bans, no congestion: free flow).
`AccessGraphBuilder.Lines(buses)` takes every line that is not suspended at
its peak headway (as its fleet allows), so the map shows what the network
offers rather than the hour of the night. Places are finished buildings
(their jobs; shops where they have shop floor) by persistent id, then open
service buildings (their staff as jobs; school, health or leisure by their
effects) by id.

**Bounded, incremental, deterministic.** `AccessibilitySystem` runs a step
every 15 movement ticks (half a second at 1x): for each mode, a fixed number
of cells (walk 64, bike 16, transit 16, car 4), each a search to 30 minutes.
Which cells comes from the tick (`step x cells per step`, wrapping round the
map), so the sweep has no state of its own; a 4 km map is swept in about two
minutes of play at 1x. The graphs are rebuilt when the traffic network or the
lines change (by fingerprint), the places when the building or service
registries' versions change (both saved). Because each cell holds what was
true when it was last done, the layers are `Saved` (in `core.number-layers`,
no version change: new layers are added by name, and older saves start with
them empty and fill as the sweep goes round).

**Map modes.** `UI/Hud/AccessibilityOverlay.cs`: "Accessibility" shows one
mode's jobs layer through a green ramp scaled to the most anywhere (100,
300, 1000, ...), and its legend steps through the modes; "Walkability"
shows the walkability layer from 0 to 100 %.

Not yet: congestion and time of day in the car and transit times, turn bans,
the transit "stay aboard past a terminus" shortcut (the graph does not know
where a rider boarded), parks and green space as a leisure need (from tree
cover, #115), weighting jobs by the skills of who lives there, and
gravity-style accessibility (nearer jobs counting more) for land value.

## Crime (#287)

Crime as a field that builds up where its causes are and fades where they
go. Code: `Core/People/Crime.cs` (Unity-free, tested in .NET by
`CrimeTests`), stepped by `Simulation/People/CrimeSystem.cs`
(`CrimeSession`), shown by `UI/Hud/CrimeOverlay.cs`.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `crime` (`Crime.LayerName`) | 32 m | Saved, 0 to 100 | A crime index: 0 none, about 20 an ordinary European neighbourhood, 50 a troubled one, 100 as bad as it gets |

Readers get it with `Crime.Existing(map.NumberLayers)` (null until the
first month has run) or `Crime.At(layers, x, z)` (0 without a layer), or
read `crime` by name and `Sample` it (as land value does).

Once a calendar month (`CrimeSystem`, in `PeopleSystemGroup` after
`ServiceMonthSystem` has assigned coverage and before
`HouseholdMonthSystem`), every cell moves 30 % of the way
(`Crime.MonthlyRate`) towards its target, so about two thirds of a change
shows within three months, and crime left without causes is gone within a
couple of years. The target (`Crime.Target`):

- **Who lives around** (social causes): each household's people and its
  risk (`Crime.HouseholdRisk`: 1 per job seeker, 0.5 per member of a poor
  household, under 700 € a month per member; homeless households instead 2
  per rough sleeper, 0.75 per sheltered person, at their last home) are
  spread over 150 m (`NumberFalloff.Smooth`). The share at risk (risk over
  residents, residents counted at least 30) times 60 points, the share
  capped at 1.5.
- **Places** (`CrimeSource`, points at the centre over a disc, added):
  abandoned buildings 25 within 80 m; run-down ones (condition under 30 %,
  #269) up to 12 within 60 m, more the worse; night venues (active firms
  whose hours are `OpeningHours.Nightlife`, #272) 8 within 100 m; anything
  in `CrimeSession.Providers` (stadiums, transit hubs, mods).
- **Darkness**: `CrimeSession.Darkness` (0 lit to 1 unlit, null: lit)
  raises the target by up to 30 %. Nothing sets it yet: the hook for street
  lighting.
- **Police**: the `safety` service effect (`Crime.SafetyEffect`, 0 to 100
  points at the cell's centre from `ServiceCoverageMap.Score`) plus a
  quarter of the patrols' recent presence (the `police-presence` layer of
  #285, read by name; `Crime.Safety`), at most 100 points, takes up to
  70 % off. A police type only needs to declare `effects = { safety = N }`;
  nothing else is needed. Asked only where the target is above nothing, and
  only when some open building has the effect or there is a presence.
- **Justice** (#286): the courts' and prisons' deterrence
  (`JusticeStore.Deterrence(em)`, 0 to 100, read each month after
  `JusticeMonthSystem`) multiplies every target by
  `Crime.ImpunityFactor`: unchanged at 100 (justice that works, and a city
  without courts), up to 50 % higher at 0 (backlogs, full prisons,
  suspended sentences).

Deterministic: households by id, places by (cause, id, x, z), cells by
tile then cell, floats with +, -, x, / only. Cells under 0.05 go back to
nothing and free their tiles.

Effects:

- **Households** (`HouseholdMonthSystem`): quality of life at home loses
  one point for every 3 of the index over 10, at most 25
  (`Crime.QualityPenalty`), which lowers satisfaction, makes leaving likelier
  and newcomers fewer.
- **Land value** (#109): read by name; up to 25 % off from index 10 to 60
  (`LandValue.CrimeLoss`), so rents and assessed values fall.
- **Business**: firms looking for premises weigh distance by
  `CrimeSession.BusinessPermille` (`Crime.BusinessPermille`): shops down to
  600 thousandths at index 60, offices 750, works and farms 900, so they
  settle elsewhere when they can.
- **Recorded crimes**: `CrimeSession.LastMonth` counts the month's recorded
  crimes (200 a year per 1000 residents at index 100, about 60 at 30) and
  the mean index at people's homes; the map mode's note shows them.
- **Politics**: `Crime.VoterBp` gives `VoterHousehold.CrimeBp` (the
  `Safety` topic) once voters are real households (they are stand-ins today).

Map mode: Overlays › Crime, the `Intensity` ramp from 5 (hidden) to 60,
with a legend of levels (low under 15, moderate, high from 30, very high
from 50) and a note of last month's recorded crimes.

Saving: the layer is written by `core.number-layers` like any saved layer;
no section of its own and no version bump. Saves from before #287 open with
no crime, which builds up over the first months.
`CrimeSession.LastMonth` is a report and is not saved (empty until the
first month after a load).

Events: the police (#285, docs/design/SERVICES.md) draw incidents each hour
from this layer and send cars to them.

Not yet: crimes at a given building (burglaries, shop thefts) and their
victims (households robbed lose money), street lighting
(`Darkness`), shop theft taking from firms' sales, the politics' voters
reading it, and statistics history.

## Land value (#109)

`land-value` (derived, 8 m cells, € per m² of land, only within 64 m of a
road; written by its own save section, `zoning.land-value`, with the key it
was built from, so a load never rebuilds it from other inputs) is rebuilt by `LandValue.Build` (`Core/Economy/LandValue.cs`, plain
C#) from road points, service buildings, parks and water, ground height and
demand that `Simulation/Zoning/LandValueSession.cs` gathers, and reads the
other systems' layers by name when they exist: `walkability`, `noise` (in
whole dB), `air-pollution`, `tree-cover`, `crime` (#287); a missing one is neutral. Scratch
fields for services, parks and water are 32 m layers of its own, never put
in the set. Rents, premises and developers read a plot's mean
(`LandValueSession.PlotPermille`); the map mode is `LandValueOverlay`
(`NumberRamp.Goodness` up to twice the ordinary 250 € per m²). The model
and what reads it: [LAND.md](LAND.md), "Land value".

## Wellbeing (#126)

How good a place is to live, blended from the other layers and from how
satisfied the households living around are. Code: `Core/People/Wellbeing.cs`
(Unity-free, tested in .NET by `WellbeingTests`), built by
`Simulation/People/WellbeingSession.cs`, shown by `UI/Hud/WellbeingOverlay.cs`
and in the household inspector.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `wellbeing` (`Wellbeing.LayerName`) | 32 m | Derived, 0 to 100 | An index, 50 neutral; 0 (blank) where nobody lives and there is no building land |

Each part is graded from -1 to +1 (`Wellbeing.Grade(value, good, neutral,
bad)`: +1 at or past good, 0 at neutral, -1 at or past bad, straight
between). **A part whose layer is missing (or still empty) counts as 0**, so
a city without, say, the crime model reads neither better nor worse for it.
The index is 50 + 50 x the weighted mean of all seven parts:

| Part | Weight | From | Good, neutral, bad |
| --- | --- | --- | --- |
| Environment | 2 | The worse of noise (`TrafficNoise.LevelAt`) and air (`air-pollution`), less what contaminated ground (`ground-contamination`, nothing up to the target value, -1 at the intervention value) and sewage in water within 32 m (`water-pollution`, `ShoreNuisancePermille`) take off | Noise 45, 55, 70 dB(A); air 2, 10, 35 µg/m³ |
| Access on foot | 1 | `walkability` | 80 %, 40 %, 0 % of the needs |
| Public services | 1 | The mean, over the `school`, `healthcare`, `leisure` and `quality` effects some open building has, of `ServiceCoverageMap.Score` (read on 128 m cells: each read asks every serving building) | 80, 30, 0 points |
| Safety | 1.5 | `crime` | Index 5, 20, 60 |
| Green space | 1 | `green-space`, the mean over a 200 m square; +0.25 with a nature reserve (#118, the `protected` category layer) within 200 m | 50 %, 20 %, 0 % green |
| Heat | 0.5 | `heat-island` (the still, clear day reference) | +0.5, +2, +6 °C |
| Neighbours' satisfaction | 2 | Households' `Satisfaction` blended by people over 120 m round their homes (`NumberFalloff.Smooth`); homeless households left out | 80, 50, 20 |

Places: cells with at least a quarter of a person blended in, or building
land (`land-value` above 0). Elsewhere the layer stays blank.

Derived and **not fed back into the simulation**: every cause already acts
on households through its own effect (noise, crime and services on quality
of life, air on health), so the index is a view, never saved, built on
demand (`WellbeingSession.Current`, at most every 5 seconds of real time,
outside the tick) and free to use floating point as it likes.

Map mode: Overlays › Wellbeing, red (0) through pale (50) to green (100),
with a legend whose note gives the index where the camera looks, each
part's grade in words and what it was made from (or "no data yet"), and the
mean over the city's homes, weighted by people. The household inspector's
"Life here" shows the wellbeing at the home with its weakest and strongest
parts.

Not yet: transit and car access (only walkability counts); the hours of
sunlight, views and flood risk; wellbeing per person (age, health, a job)
rather than per place; statistics history of the city's mean; and the
whole-map rebuild runs on the main thread.

## Height limits (#119)

Airport cones and protected views limit how tall anything new may be.
Code: `Core/Terrain/Layers/HeightLimits.cs` (`HeightLimitSet`, on every map as
`TerrainMap.HeightLimits`); saved in `core.height-limits`.

What is stored is the **surfaces**, not cells: each runway's obstacle
limitation surfaces (`RunwayLimit`) and each protected view
(`ProtectedView`). The number layer `height-limits` (32 m cells, derived)
is worked out from them whenever one changes: each cell holds the world Y
of the lowest surface over its centre, `HeightLimits.NoLimit` (100 km)
where none reaches. Rules read the surfaces themselves, exactly
(`LimitAt`, `LowestOver` over a footprint, read at its corners and every
4 m), so a cell's blending never lets a building through.

**Airport cones** follow ICAO Annex 14 (Table 4-1, rounded) by aerodrome
class (`AerodromeClass`: `Airfield` code 2 non-instrument, `Regional` code 3
non-precision, `International` code 4 precision), heights above the
aerodrome's elevation:

| Surface | Airfield | Regional | International |
| --- | --- | --- | --- |
| Strip (nothing above the runway) | 40 m each side, 60 m past the ends | 140 m, 60 m | 140 m, 60 m |
| Inner horizontal | 45 m, out to 2.5 km | 45 m, 4 km | 45 m, 4 km |
| Conical | 5 %, to 55 m above it | 5 %, 75 m | 5 %, 100 m |
| Approach (from the strip's end) | 40 m half edge, 10 % a side, 4 % for 2.5 km | 140 m, 15 %, 3.33 % for 3 km then 2.5 % to 150 m, 15 km | 150 m, 15 %, 2 % for 3 km then 2.5 % to 150 m, 15 km |
| Transitional (up to the inner horizontal) | 20 % | 14.3 % | 14.3 % |
| Outer horizontal (past the conical, #573) | none | 150 m, out to 10 km | 150 m, out to 15 km |

A helipad (`Heliport`, ICAO Annex 14 vol. II, scaled to a city's pads):
nothing above its 22 m pad, the approach and departure along its heading
at one in eight for 1 km (15 % a side), transitional surfaces of one in
two, an inner horizontal surface 45 m over the pad out to 300 m and a
conical one rising 5 % for 55 m beyond it (#573).

The limit at a point is the lowest surface there; where none reaches,
there is none. **The hook for airports (#219):** an airport sets its
runways' cones with `MapSession.Current.HeightLimits.SetRunway(airportId,
runway, class, elevation, x0, z0, x1, z1)` (the runway's thresholds) or all
at once with `SetAirport(airportId, class, elevation, runways)`, and lifts
them with `RemoveAirport(airportId)` when it closes or is demolished. They
are saved here, so an airport need not set them again on loading (doing so
is harmless: the same runway replaces itself).

**Protected views**, like London's protected vistas, keep a landmark in
sight from a viewpoint: inside a corridor from the viewpoint (5 m each
side) widening to the landmark (its half width), nothing may rise above the
straight sight line from the viewer's eyes (1.6 m above the viewpoint's
ground) to the landmark's ground plus the height of the part that must stay
seen. Only the foreground is limited. Declared with `ProtectViewCommand`,
lifted with `RemoveProtectedViewCommand` (both `planning.land_use_plan`),
and from the console with `heightlimit view` and `heightlimit unview`.

**What respects them:**

- Growing buildings (`BuildingPlacement.Place`: growth, `PlaceBuildingCommand`
  and redevelopment): the zone's height limit drops to the room left under
  the lowest limit over the plot from its highest ground, as under a bridge
  deck (nothing grows with under 3 m), and the building as shaped is
  checked again on its graded ground.
- Everything placed through `OverheadStructures.BuildingRefusal`: placed
  assets (props, buildings; real landmarks stand where they stand),
  transport facilities, utility works and the service tool, refused with
  "Above the airport's height limit: 12 m too tall." or "It would block a
  protected view: 4 m too tall."
- What stands already stays, as with a new zoning limit; redeveloping it
  must fit.

The map mode (`HeightLimitOverlay`, "Height limits") shows the room left
above the ground, from deep red (nothing may rise) to pale blue, clear
where the limit is 150 m or more above the ground or there is none. It
draws a second derived layer, `height-limit-room` (`RoomLayer`: 150 m less
the room left, worked out only on the tiles that hold a limit and again
when the limits or the ground change).

**Every kind of structure** keeps under them (issue #573):

- Buildings that grow, and service buildings from the tool and from
  `PlaceServiceBuildingCommand` itself (`HeightRefusal`: the model's size
  from its asset, standing on the lowest ground under its corners, as the
  tool does; a script, a peer or the console is refused the same way).
- Utility facilities through `OverheadStructures.BuildingRefusal`: masts,
  wind turbines to the tip of the blade over the swept square, and
  facilities with no footprint at their point.
- Overhead lines (`UtilityEditor.OverheadLineHeightRefusal`): the supports'
  height for the voltage (`OverheadSpans.SupportHeight`) over the ground
  every 25 m along the line.
- Roads, railways and their bridges (`RoadPlan.Problem.HeightLimit`): what
  they raise off the ground, the deck on structures or embankments half a
  metre or more up, plus what stands on each span's deck
  (`BridgeRules.SuperstructureAt`: towers within 15 m of a cable-stayed,
  suspension or lift span's ends, stays falling to the deck mid-span, a
  suspension bridge's main cable, a tied arch's crown). A road on the
  ground or in a tunnel is not checked: it raises nothing above the ground.
- Cable cars and ski lifts (`RopewayEditor.HeightRefusal`, from `Check`):
  each station to its model's height on the lowest ground under its
  footprint, each tower to its head (its model's height over its foot,
  2 m over the rope without one), and the rope from support to support.
- Monorails (`MonorailEditor.HeightRefusal`): each station to its model's
  top as `MonorailView` stands it, and the beam with its trains along the
  whole line (4 m over the running surface astride it, 1.5 m for the beam
  of a suspended line); a pier is under the beam it carries.
- Street lifts (`StreetLiftEditor.HeightRefusal`): the tower to its
  model's top with its upper landing at the upper street (or the machine
  room over the shaft), and the footbridge.
- Airports (`AirportEditor.HeightRefusal`): every building of the layout
  (control tower, terminal, fire station, hangar, jet bridges) to its
  model's height, against the limits already on the map (another
  airport's cones, a heliport's, a protected view); its own are set once built.
- Air tour sites (`AirTourEditor.HeightRefusal`): an airship's hangar and
  mast, a helicopter on its pad. Heliports and rooftop helipads are placed
  assets, checked as every placed asset is.
- Underground stations' stair heads (`UndergroundStationEditor`, 3.6 m):
  a spot over the limits is passed over for the next, as one with no room.
- Underground malls' stair pavilions (`UndergroundMallEditor.PavilionHeightRefusal`,
  `UndergroundMalls.EntranceHeight` over each of `Entrances()`).
- Funicular stations (`FunicularLines.HeightRefusal`): each round its
  berth, to its model's size; the track lies on the ground.
- Ferry piers (`FerryEditor.PierHeightRefusal`): the pier model's height
  over the water or the shore; a port's berth was checked when the port's
  terminal was placed.

All of these are checked in the editors' `Check`, so a command from a
script, a peer or the console is refused as the tool is, in the service
tool's words. They read the surfaces along their line with
`HeightLimitSet.WorstExcessAlong` (each stretch between two points as a
footprint, against the higher of its tops), which says by how much the
worst stretch is over; a structure whose top runs straight from point to
point (a rope, a beam, a footbridge) with `WorstExcessAlongLine` and
`RefusalAlongLine`, cut into 10 m pieces so a long span is not held to
its higher end.

**Drawing views**: the Planning toolbar's "Protected views" tool
(`ProtectedViewTool`): click the viewpoint, then the landmark (seen from
30 m above its ground, a corridor 30 m wide each side there), and it sends
`ProtectViewCommand`; right click steps back.

**Shipped with a map or scenario**: a map folder's `protected-views.json`
(`ProtectedViewFile`; heights above the ground, so it survives
terraforming, at most 256 views, entries that are not whole skipped) is
read when the map opens, so a new game on it, or a scenario's map, starts
with its views; a saved game's own replace them. Writing a map from the
scenario editor writes the views drawn then. Airport cones are not in the
file: an airport sets its own.

Not yet: background areas behind a landmark.

## Flood depth (#123)

How deep flood water stands on the ground, one raster for every flood:
rivers over their banks (#344), storm surges and coastal floods (#38,
#345), dam breaks (#401), tsunamis (#352) and the rain the storm drains
leave on the streets (#241). Code: `Core/Terrain/Layers/FloodDepth.cs`
(Unity-free, tested in .NET by `RiverFloodTests`), kept up to date by
`Simulation/Utilities/FloodDepthSession.cs`, shown by
`UI/Hud/FloodDepthOverlay.cs`.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `flood-depth` (`FloodDepth.LayerName`) | 8 m | Derived, 0 to 50 | Metres of flood water over the ground |

Made from, the deepest where they meet (`NumberCombine.Max`):

- **Flood bodies**: every `WaterBodyKind.Flood` body in the play-time water
  (`FloodDepth.FromWater`): at each terrain sample it covers now, its level
  less the ground there, over the sample's square (several raster cells on
  a 16 m grid, the nearest one on a finer one). Samples where the map's own
  water stands (a river, a lake, the sea, 5 cm or more over the ground) are
  left out: the flood is the water over the banks, not the river.
- **Rain on the streets**: each street with water standing on it
  (`StreetFlooding.DampMm` or more) along its line, from the utility solve
  (`FloodDepthSession.Rain`).
- **Other sources**: anything registered with
  `FloodDepthSession.Register(IFloodDepthSource)`, which writes its depths
  with `FloodDepth.Raise(layer, x, z, depthM)` (or the square overload) and
  bumps its `Revision` when its water changes. A flood that stands as
  `Flood` bodies needs none.

Worked out again (`Clear`, then the sources) only when something changed:
`FloodDepth.FloodKey` hashes the flood bodies (id, level, cells, bottom),
mixed with the sources' revisions. Never saved: the water is.

Readers:

```csharp
NumberLayer layer = FloodDepthSession.Update();          // up to date, or null without a map
float depthM = FloodDepth.DepthAt(layer, x, z);          // 0 where dry (under 1 cm)
float surface = FloodDepthSession.SurfaceAt(layer, x, z); // ground + depth, NaN where dry
long overMm = FloodDepthSession.DepthOverMm(layer, at);  // over a floor or a carriageway at at.y
```

- **Buildings** (flood damage, #241): water whose surface stands over a
  building's ground floor and doorstep gets in (`UtilitySystem.FloodDamage`),
  charged by the depth-damage curves; a dam break's wave as before.
- **Streets**: the water over each street's carriageway (at its middle) is
  charged as street damage and goes to `StreetWater.SetFlood` with the
  water over each junction; traffic reads the deeper of that and the rain
  (`StreetWater.DepthMmOf`), so lanes slow and close (`StreetFlooding`'s
  wading limits) under a river or the sea as under a cloudburst. A bridge's
  deck above the water stays dry.
- **Disasters**: the river flood's `IntensityAt` is the depth (2 m is 1).

Map mode: Overlays › Flood depth, pale blue at a few centimetres through
30 cm (closed to cars) and a metre (ground floors ruined) to navy over 2 m,
with the river flood now in the legend's note.

Not yet: the depth is a flat level less the ground per body (no flow
velocity, no hazard rating of depth times speed); rain is counted on the
streets only (not ponding in fields and hollows); a rebuild works out the
whole raster again rather than the area that changed.

## Landslide risk (#124)

How likely each patch of ground is to slide, from its slope and its
geology, and the slopes the landslide disaster (#350, [DISASTERS.md](DISASTERS.md)
"Landslide") reads. Code: `Core/Terrain/Layers/LandslideRisk.cs`
(Unity-free, tested in .NET by `LandslideRiskTests`), kept up to date by
`Simulation/Disasters/LandslideSystem.cs` (`LandslideSession`), shown by
`UI/Hud/LandslideRiskOverlay.cs`.

| Layer | Cells | Kind | Value |
| --- | --- | --- | --- |
| `landslide-risk` (`LandslideRisk.LayerName`) | 16 m | Derived, 0 to 1 | The risk: 0 level or firm enough to stand soaked, 0.25 moderate, 0.5 high, 0.75 and up very high (`ClassOf`, `Label`) |

Readers get it with `LandslideSession.Layer()` (brought up to date) or
`LandslideRisk.Existing(map.NumberLayers)`, and the slopes themselves, each
cell with its slip plane, with `LandslideSession.Instance.Hazard`
(`LandslideHazard`, in key order).

### The model: an infinite slope

Each cell is a slope of the ground now (cut and fill included: the grade
over the cell's width, from `TerrainMap.HeightAt`) over a plane parallel
to it. What holds the ground is the cohesion and friction of the material
the plane runs through (Mohr-Coulomb), what pushes it is its own weight
down the slope; the factor of safety (`FactorOfSafety`) is the one over
the other, and under 1 the slope gives way:

FS = strength x (c' + (σ - u) tan φ') / τ, with σ = W cos²β, τ = W sin β cos β,
u = 9.81 x (metres of the plane under the water table) x cos²β, W the moist
weight over the plane (kPa) and tan β the grade; shaking adds a push k W
cos²β down the slope and takes k W sin β cos β off σ.

- **The plane** (`SurfaceOf`): of planes 0.75, 1.5, 3, 5 and 8 m down and at
  the foot of each soft layer of the geology's column (`GroundColumn`, with
  the scenario editor's strata depth and water table, #132) above hard
  rock, the one with the lowest factor of safety soaked to the surface.
  Gravel over clay slides on the clay; a few metres of weathered grit on
  granite slide on the grit.
- **Materials** (`StrengthOf`, typical softened values): made ground c' 2
  kPa, 28°; topsoil 3, 30°; peat 3, 20°; clay 5, 20°; silt 2, 28°; sand 0,
  32°; gravel 0, 36°; till 8, 30°; chalk 15, 35°; marl and mudstone 8 and 10,
  24°; sandstone 30, 35°; tuff 15, 30°; limestone 100, 40°; schist 25, 28°
  (along the foliation); granite 150, 42°; basalt 120, 40°; rock salt 50,
  30°; coal 20, 28°. Unit weights from the materials' densities
  (`UnitWeight`).
- **Roots**: the land-use plan's tree cover (`GreenCover.LandTreeCover`:
  natural land, reserves, parks) adds up to 6 kPa of cohesion to the top 1.5
  m, less below. Clearing a wood makes its slopes riskier.
- **Water**: the water table where the geology has it in ordinary weather;
  rain raises it (below).
- **The ground holds as it stands** (`SlipSurface.Strength`): slopes that
  the table's figures would have fail in ordinary weather (steep natural
  hillsides, a road's cuttings and embankments) have stood, so their
  strength is taken just high enough to hold with a factor of 1.1
  (`StandingFs`), at most four times. Only rain and shaking bring them
  down, and they are the most at risk.

The risk (`RiskOf`) is the factor of safety soaked to the surface (the worst
rain can do): 0 from 1.3 up, 1 at 0.7 or under, straight between. Cells
gentler than 5 % (`MinGrade`) and under water are left out (no risk).

### Rain

`LandslideSession.SoilWaterMm` (saved, `disasters.landslides`) is the rain
soaked into the ground: each game hour it keeps 0.5^(1/72) of itself (half
drains in three days, `SoilWaterKeepPerHour`) and takes the hour's rain
(`WeatherNow`, mm). Every 80 mm raise the water table a metre in every
slope (`WaterRise`). A hillside that holds with 1.1 in ordinary weather
typically goes after 100 to 150 mm in a few days; a long wet winter alone
does not bring it down.

### Rebuilds

Rebuilt whole when another map opens or the geology, its overrides, the
land-use plan or the geology model change; when only the ground (layer 1,
earthworks, a slide's own debris) or the water changes, only the cells
round the changed area (the same values a whole rebuild gives them). Never
saved: a loaded game rebuilds it. Deterministic: cells by Z then X, + - x /
and sqrt only.

Map mode: Overlays › Landslide risk, pale yellow (low) to deep red-brown
(very high), hidden where there is none, with a legend whose note gives the
slope where the camera looks (what it would slide on, how deep, and its
factor of safety now and soaked), the rain soaked into the ground and
whether the landslide watch is out.

Not yet: the water table does not rise with the seasons (only with the
rain of the last days) nor differently by material; no deep-seated
rotational slides (planes below 8 m) or rock falls from cliffs; buildings
do not load the slopes they stand on; development does not avoid risky
ground yet; Lua and mods cannot read it.

## Not done yet

- Only tree cover, the heat island, fire risk (`FireRiskOverlay`), landslide risk (`LandslideRiskOverlay`) and air pollution (`AirPollutionOverlay`) have a map
  mode so far: the other systems above add theirs, each with its own HUD
  overlay entry and legend, as `GreenCoverOverlay` does.
- No coarser levels: drawing a far chunk samples the layer at 64x64 points,
  which can miss features smaller than the spacing (a 16 m hot spot seen
  from 10 km). A mean pyramid can be added inside `NumberLayer` if it shows.
- Lua and mods cannot read number layers yet.
- Work runs on the main thread; a layer that gets expensive to rebuild
  (a full noise model) should compute into a job and `Fill` from the result.
