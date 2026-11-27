# Geology

What lies under the map: layers of soil and rock, the water table, and
deposits worth extracting, all at true elevations. Pure code in
`Assets/OpenSkylines/Core/Geology` (linked into `DotNet/OpenSkylines.Pure`,
tested by `GeologyModelTests`); the map glue is
`Core/Terrain/Layers/GeologyLayer.cs`. Design decisions are in
[design/UNDERGROUND.md](design/UNDERGROUND.md).

## Reading it

```csharp
GroundColumn c = MapGeology.Current.ColumnAt(x, z);   // null MapGeology.Current = no map open
c.Unit                  // GeologyUnit at this point
c.SurfaceY              // ground now; c.OriginalSurfaceY = layer 0
c.Strata                // Stratum { Material, TopY, BottomY } from the surface down, touching;
                        // the last ends at GroundColumn.DeepY (-5000 m)
c.MaterialAtDepth(12f)  // GroundMaterial 12 m below the surface
c.HardnessAtDepth(12f)  // Underground.DigClass: Soil, SoftRock, HardRock
c.WaterTableY           // absolute elevation; terraforming does not move it
c.WaterTableDepth       // metres below the current surface
c.RechargePermille      // share of rain that reaches the water table
c.Aquifers(300f)        // saturated permeable layers: material, top, bottom, transmissivity m²/day
c.WellYieldM3PerDay(50f)// sustainable yield of one well that deep, 0 when it is dry
c.Deposits              // Deposit { Kind, TopY, BottomY, GradePermille }
GroundMaterials.Props(m)// hardness, excavation cost, bearing kPa, conductivity, specific yield, density, colour
Excavation.DigCostBp(c, top, bottom)        // per-material digging cost, wet premium included
Excavation.GroundFactorBp(c, top, bottom)   // price factor of an underground box (car parks)
Excavation.WetShareBp / HardnessShareBp     // how much of a depth range is wet / soil / soft / hard
Excavation.Foundation(c, height, basements) // shallow, raft or piles, depth and cost factor
```

`MapGeology.Current` also implements the underground tools' `IGroundModel`
and is set as `GroundModel.Current` when a map opens (`MapSession.Open`).
Answers are deterministic (integer hashing from the map's seed, basic
floating-point operations only). Call it on the main thread, including
from ECS systems' `OnUpdate`, not from Burst jobs or worker threads: it
reads the map's tile caches. A few thousand columns per update are fine.

## How it is made

- **Units.** The map's `geology` category layer holds one
  `GeologyUnit` per 64 m cell (8 terrain cells). Each unit
  (`GeologyUnits`) is a typical sequence of layers down to bedrock, a water
  table rule and the deposits it may hold. The 15 built-in units broadly
  cover Europe: alluvium, coastal marsh, dune sand, glacial till, clay vale,
  chalk, limestone (karst), sandstone, marl basin, granite, schist,
  volcanic, coal measures, peat bog and salt basin. Numbers are part of the
  save format; only add new ones.
- **Materials.** 19 `GroundMaterial`s from made ground and topsoil
  through clay, sand, gravel, chalk and marl to limestone, granite and
  basalt, with textbook engineering and water figures.
- **Variation.** Within a unit every layer is 0.6 to 1.4 times its
  typical thickness, varying smoothly over a few kilometres, and so does
  the water table.
- **Water table.** The unit's depth at sea level plus so much per 100 m of
  ground above the sea (shallow in valleys and marshes, tens of metres
  under chalk and karst hills). Near the coast fresh water does not sink
  below the sea; land below sea level is drained just below its surface.
- **Terraforming.** Raised ground is made ground on top; lowered ground
  has lost its top layers. The water table stays where nature put it, so
  a deep cutting can reach it.
- **Deposits.** Each unit lists what it may hold, either in some of its
  layers (sand and gravel in the gravel bed, coal in the seams) or at a
  depth (oil, gas, ores, hot water). Each is present in patches of a few
  kilometres over roughly its stated share of the unit's area.

### Invented maps

`GeologyGenerator` makes the unit layer from the terrain seed and layer
0: bedrock provinces about 18 km across with ragged borders (marl basins,
limestone, sandstone, granite and schist most common; volcanic, coal and
salt rare), then the landscape on top: alluvium on valley floors below
400 m, coastal marsh and dunes on low coasts and shallow sea floors, hard
rock in mountains above 900 m, peat on wet flat uplands. The layer is not
stored; it is regenerated, and only changes save.

### Real maps

Real maps are generated the same way from their real terrain (their seed
comes from the map's place), so valleys, coasts and mountains are right,
and OpenStreetMap corrects them where it knows better. The import reads the
land-use file it already downloads (`GeologyHints`) and writes the hints
as the map's `layers/geology`: bogs and fens become peat bog, marshes and
other wetlands coastal marsh, swamps alluvium, sand, dunes and sandy
beaches dune sand, and quarries and bare rock that say what they dig or
expose (`resource=*`, `rock=*`, `geological=*`) the matching unit, spread
over at least 400 m around them because a quarry shows the rock of the
country (sand and gravel pits only mark their own terrace). Cells with no
hint stay unknown and are filled by the generator as tiles load
(`FallbackCategorySource`), so imported data can be partial. Maps imported before 21 November 2026 have no hints and are fully
generated; import them again to get them.

A real lithology map (bedrock from a geological survey) is not imported
yet; that is the next step.

### Scenario editor

`geology paint <unit> <x> <z> [radius]` (see [COMMANDS.md](COMMANDS.md))
repaints units through `PaintGeologyCommand`, only in the scenario editor;
in a game the ground is what it is. Changes save as layer overrides with
the scenario or game, like the land-use plan.

## Seeing it

The Geology map mode (the gem in the map modes bar) colours the terrain by
unit. The Natural resources map mode (the pickaxe) colours each 64 m cell
by the most valuable deposit under it, in this order: oil (black), natural
gas (blue), metal ore (rust), coal (dark brown), salt (white), geothermal
heat (pink), building stone (lilac), limestone (cream), sand and gravel
(yellow), brick clay (terracotta); nothing where there is none
(`MapGeology.Current.ResourceMask` / `PrimaryResource`, cheap enough for
overlays). It is derived from the geology and never saved. `geology` in the console (see [COMMANDS.md](COMMANDS.md)) describes
the column where the camera looks. The underground view draws the layers
in section.

## Where it is used

- Underground car parks: `TransportEditor.GroundFactorBp` prices the ground
  from the column at the site.
- Underground tools: through `GroundModel.Current` (dig class and water
  table depth).
- Groundwater and wells: through `WaterTableY`, `Aquifers`,
  `WellYieldM3PerDay` and `RechargePermille`. With the unlimited-resources
  cheat, pumping never lowers the table (see [ECONOMY.md](ECONOMY.md#firms)).
