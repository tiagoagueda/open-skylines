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
Groundworks.For(c, height, basements, basementDepth, floorArea, padVolume, daysPerBasementLevel)
                        // a building's foundation, basement and pad: extra days and price factor
Groundworks.GoAheadBp(costFactorBp)         // chance a developer still builds on dear ground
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
  the water table. The scenario editor can set both per cell instead (see
  "Strata depths and the water table" below).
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

Under the hints lies a geological survey's map (issue #131). `RealMapBuilder`
downloads the geological units around the place (`LithologyMap.Sources`),
reads what rock each one is (`Lithology.Classify`) and paints them first;
the OpenStreetMap hints go on top, and only what neither covers is
invented. The maps, each downloaded in squares and pages that are cached
on their own under `Cache/geology/` (a second map of the area needs no
network; a service that is down is skipped and the game invents instead):

| Map | Where | Service | Licence |
| --- | --- | --- | --- |
| EGDI 1:1 Million pan-European Surface Geology (EuroGeoSurveys, from the national surveys) | Europe | WFS `maps.europe-geology.eu/wfs`, layer `ms:geologicunitview`, GeoJSON, pages of 500 | CC BY 4.0 |
| Carta Geológica de Portugal 1:500 000 (LNEG) | mainland Portugal, painted over EGDI | ArcGIS REST `sig.lneg.pt/server/rest/services/CGP500k/MapServer/2`, simplified to about 20 m, pages of 1000 | CC BY 4.0 |

Their credits go into the geology layer's attribution. EGDI's units carry
an INSPIRE lithology term (`sand`, `impureCarbonateSedimentaryRock`,
`diamicton`...) and an age; LNEG's a description in Portuguese
("Belasiano: calcários", "Aluviões"). `Lithology.Classify` reads both, and
plain descriptions in English, French and Spanish too: the first rock word
wins (maps name the dominant rock first; words like "calcareous" that only
qualify are skipped), and the age separates young loose deposits
(Quaternary sand, gravel and clay: alluvium) from old basin fills (Tertiary
sand: marl basin; Tertiary clay: clay vale). Sandstone and conglomerate are
sandstone, marl, mudstone and shale marl basin, limestone, dolomite and
marble limestone, chalk chalk, evaporites salt basin, coal coal measures,
granite, gneiss, gabbro and other plutonic rock granite, volcanic rock
volcanic, schist, slate, quartzite, greywacke and other metamorphic rock
schist, till and diamicton glacial till, peat peat bog, dunes dune sand and
marsh, estuary and lagoon deposits coastal marsh. Water and made ground
say nothing and are left to the generator. Maps imported before 28
November 2026 have no survey map; import them again to get it.

Not yet: France's BRGM 1:50 000 harmonised map (its WFS only offers a
1:1 million simplified lithology, which EGDI already includes from BRGM),
other national maps at better than 1:1 million, and anything outside
Europe (OneGeology's portal and Macrostrat cover the world in uneven
vocabularies; a source is one entry in `LithologyMap.Sources` plus the
words its descriptions use).

### Scenario editor

The Geology tool (the gem in the Terrain menu, or the Geology map mode)
shows the units with a legend (`UI/Hud/GeologyLegend.cs`) and the unit
under the pointer. In the scenario editor (F9) the legend's rows are
brushes: pick a unit and paint; [ and ] (or the minus and plus under the
rows) size the brush from 32 m to 2 km (`GeologyBrush`, 200 m to start);
right click or Esc drops it; Ctrl+Z (or the undo button) puts back the
last stroke, up to 32 strokes. In a game the legend is a key only.

The tool (`Presentation/Tools/GeologyTool.cs`) sends a
`PaintGeologyCommand` per dab as the brush moves, so the map changes at
once and replays agree. Each command records what the cells it changed
were (`GeologyStroke`, filled by `GeologyPainting.Paint`); undo merges a
stroke's records, first value per cell, and sends them as one
`RestoreGeologyCommand` (`GeologyPainting.Set`). Both commands refuse
outside the scenario editor and re-read the natural water table
(`GroundwaterSession.GeologyChanged`). The undo stack lives in the tool,
not in saves, and is dropped when another map opens.

`geology paint <unit> <x> <z> [radius]` (see [COMMANDS.md](COMMANDS.md))
does the same from the console. Changes save as layer overrides with
the scenario or game, like the land-use plan.

#### Strata depths and the water table

Besides the unit, the scenario editor sets two things per 64 m cell
(issue #132; `Core/Geology/GeologyOverrides.cs`), each a byte layer on the
geology grid where 0 means "as the unit has it":

- **Strata depths** (layer `geology-strata`): a scale for every layer of
  the unit but the last, in place of the unit's own 0.6 to 1.4 variation.
  Codes are steps of 0.05, from 0.05 to 12.7 times; 2 puts the bedrock
  twice as deep as the unit's typical sequence. Deposits in the layers
  follow them.
- **Water table** (layer `geology-water`): the natural water table's depth
  below the original ground, 0 to 10 m in steps of 10 cm (codes 1 to 101),
  then whole metres to 150 m. Taken as set: neither the coast nor the
  polder rule moves it.

`GeologyLayer.ModelFor` hands both layers to the `GeologyModel`
(`StrataScaleAt`, `WaterTableDepthAt`), which reads them live, so
columns, foundations, digging, wells and the groundwater follow at once.

In the legend, below the units, are a **Strata depth** and a **Water
table** brush, each with minus and plus for the value it paints (strata
0.25 to 10 times, water table 0 to 150 m, and below the first step "As the
unit has it", which clears). Picking one shows that layer on the map
(light where thin or shallow, dark where thick or deep, clear where
natural) and, under the pointer, the depth to rock or the water table.
The tool sends a `PaintGeologyOverrideCommand` per dab
(`GeologyPainting.PaintCode`); undo sends a `RestoreGeologyCommand` for
the stroke's layer (`GeologyPainting.SetCodes`), on the same undo stack as
the units. Both refuse outside the scenario editor and re-read the natural
water table (`GroundwaterSession.GeologyChanged`): the groundwater field
keeps what play changed and moves the rest to the new natural table.
From the console: `geology strata <scale|natural> <x> <z> [radius]` and
`geology water <depth|natural> <x> <z> [radius]`. The layers save like the
unit, as layer overrides in `core.map` (no new save version: older saves
simply have none) and in an exported map folder.

Not yet: a depth per layer (one scale thickens or thins them all), and
values in between the stepper's steps from the legend (the console takes
any).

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

### Resource amounts

Issue #121, `ResourceDeposits` (`Core/Geology/ResourceDeposits.cs`, pure,
tested by `ResourceDepositsTests`): how much of each resource lies in each
32 m cell, at which depths, how much has been taken out and what surveys
say. Built on demand: `ResourceDeposits.Of(MapGeology.Current,
MapSession.Current.NumberLayers)`.

```csharp
d.CellOf(x, z, out int i, out int j);                 // 32 m cells, the number layers' grid
d.DepositsAt(kind, i, j)                               // Deposit[] at the cell's centre, shallowest first
d.Original(kind, i, j) / OriginalBetween(kind, i, j, topY, bottomY)   // before anyone dug
d.Remaining(kind, i, j) / RemainingBetween(kind, i, j, topY, bottomY) // the truth now
d.Extract(kind, i, j, amount, floorY)                  // takes out, no deeper than floorY; returns what it got
d.ExtractAround(kind, x, z, radius, amount, floorY)    // from the cells in a disc, shared by what each has
d.RecordSurvey(kind, i, j, uncertaintyPermille)        // a survey's estimate; kept only if surer
d.IsSurveyed / KnownOriginal / KnownRemaining / UncertaintyAt         // what the player knows
d.RemainingAt(kind, i, j, ResourceView.True | Known)   // either, for display
ResourceDeposits.ForIndustryResource("aggregates")      // the kinds an industry's resource works
```

- **The truth** is never stored: the deposits of the geology column at
  the cell's centre (generated from the seed, or from the imported survey
  maps through the units), each thickness times the cell's area, the
  kind's yield per m³ (`YieldPerCubicMetre`: sand and gravel and brick clay
  1.9 t, limestone 2.5, building stone 2.6, coal 1.35, ore 3, salt 2.1; oil
  0.04 and gas 0.03 recoverable tonnes; geothermal 0.0035 MWh of heat) and
  its grade (300 to 1000 per mille). Amounts are tonnes, MWh for geothermal
  (`UnitOf`).
- **Extraction** is a saved number layer per kind,
  `resource-extracted-<id>` (`sand-gravel`, `brick-clay`, `limestone`,
  `building-stone`, `coal`, `oil`, `natural-gas`, `metal-ore`, `salt`,
  `geothermal`), what was taken out of each cell. It eats each deposit from
  its top down, the shallowest first, so a quarry's floor (`floorY`) limits
  what it can still take and what is left at a depth follows.
- **What is known** (for surveying, issue #133) is two saved layers per
  kind: `resource-survey-<id>`, the estimate of the cell's original amount,
  and `resource-uncertainty-<id>`, how far off it may be in per mille (1000,
  the baseline, where nobody surveyed). `RecordSurvey` writes the truth off
  by a deterministic error within the uncertainty (from the map's seed, the
  kind, the cell and the uncertainty), only when surer than what was
  there. The known amount left is the estimate less what was taken out, so
  extraction shows at once.
- **Saving.** The layers are ordinary `Saved` number layers in
  `core.number-layers` (no new section or version): saves from before have
  none, so nothing is taken out and nothing surveyed.

The **Resource amounts** map mode (the pickaxe; `UI/Hud/ResourceAmountsOverlay.cs`)
shows what is left of one resource per square metre, pale to the
resource's colour (`ResourceDeposits.Ramp`, `RichPerSquareMetre`). Its
legend picks the resource and "Only what surveys have found" (the known
view); the note gives the amounts and depths of the cell where the camera
looks. Reading every column of a large map is too slow, so it fills the
derived layer `resource-view` 8 km around the camera and refills it when
the camera moves 2 km, the resource or view changes, or something is
taken out or surveyed.

In a game the map mode shows only what surveys have found (the known
view), so unsurveyed ground is blank; in the scenario editor and with the
unlimited resources cheat it shows the truth. The legend's toggle switches
between them.

Quarries and clay pits lower the ground as they take material out (see
[Open pits](#open-pits)). The forest and fish resources are not geological:
see [design/FORESTRY.md](design/FORESTRY.md) and [design/FISHING.md](design/FISHING.md).

### Extraction sites

Issue #134, `ExtractionSites` and `ExtractionReach`
(`Core/Geology/ExtractionSites.cs`, pure, tested by
`ExtractionSitesTests`): the economy's `INaturalResources`
(`EconomyServices.Resources`, set by `FirmSitesHookupSystem` to the open
map's deposits). An extraction industry (goods.lua `resource`: quarry,
clay pit, mine, oil and gas field) reaches the 32 m cells whose centres
lie within its radius, down to a floor below the original ground at the
site's centre:

| Resource | Radius | Depth |
| --- | --- | --- |
| aggregates (quarry) | the premises (a disc of their floor area, at least 16 m) | 80 m |
| clay (clay pit) | the premises | 20 m |
| metal_ore, coal, salt (mine) | the premises + 400 m of galleries | 1,000 m (coal, salt 800 m) |
| oil_gas (wells) | the premises + 1 km | any |
| geothermal | the premises + 500 m | any |

- **Opening.** `FirmSites.TryFindSite` offers an extraction industry only
  industrial premises where surveys (#133) show at least 1,000 t
  (`MinimumKnownTonnes`) of one of its kinds in cells within reach whose
  deposits begin above the floor; unsurveyed ground never takes one.
  The premises' centre must also lie inside an environmental permit for
  the resource (see [Environmental permits](#environmental-permits)).
  Underground mall units never do.
- **Output.** Each day, each output good is taken from its kinds
  (`ExtractionReach.KindsFor`: crude oil from oil, natural gas from gas,
  aggregates from sand and gravel, limestone or building stone), its
  tonnes from the good's mass per unit, shared over the cells by what
  each truly holds above the floor, kinds and cells in a fixed order, so
  every machine takes the same. While a year of output is left it works
  at its full rate; then in proportion to what is left (a year's worth
  shrinking away), and it stops below 5 % of its rate (what is left does
  not pay to dig). Its inputs are used only for what it made, so a worked
  out site makes nothing and its money runs down like any unprofitable
  firm's.
- **The unlimited-resources cheat** lets these sites open anywhere and
  takes nothing out of the deposits.
- **Saving.** Nothing new: what was taken out is the saved
  `resource-extracted-<id>` layers.

Not yet: a notification when a site is worked out, the site's reach and
what is left in its info panel. (Forest and fish have their own models:
[design/FORESTRY.md](design/FORESTRY.md), [design/FISHING.md](design/FISHING.md).)

### Gas wells

Issue #256, `GasWells` (`Core/Utilities/GasWells.cs`, pure, tested by
`GasWellsTests`): the map's own natural gas feeds the gas network. A
**natural gas well** (`gas.well`, 20 MW of gas, a 30 m site, €8 million;
Gas menu, "Natural gas well") is a wellhead with its separator, drying and
pressure regulators, a producer on the gas mains (`GasDistribution`, so the
town may sink one where it runs the mains), beside or instead of the city
gate.

- **Where.** It reaches the deposits like an oil and gas field's wells
  (the premises + 1 km, any depth) and is sunk only where surveys show at
  least 1,000 t of natural gas within reach (`ExtractionSites.MinimumKnownTonnes`;
  survey first, see [Surveying](#surveying)) and inside an environmental
  permit for `oil_gas` (see [Environmental permits](#environmental-permits)):
  "No natural gas is known here" or "Needs an environmental permit for oil
  and gas here" otherwise (`UtilityEditor.CheckFacility`). The scenario
  editor and the unlimited-resources cheat sink one anywhere.
- **Rate.** It gives its full rate while the gas truly left in its reach
  would last five years at it (`DeclineYears`), then that five years'
  share of what is left, so a small field declines from the start and a
  large one only near its end; below 5 % of its rate it is worked out and
  gives nothing. A tonne of gas is 13 MWh (`KwhPerTonne`). The gas network
  draws on wells before the city gate (merit −1 against the gate's 0), so the
  town buys in only what its wells cannot give.
- **Depletion.** What it gives at each solve (`UtilitySystem.KeepGasWells`)
  adds up as tonnes owed; every 50 t (`TakeTonnes`) they are taken out of the
  natural gas in its reach, shared over the cells by what each holds, through
  the same saved `resource-extracted-natural-gas` layer the oil and gas fields
  empty, and what is left is measured again for its rate. Wells and fields on
  the same gas share it. The unlimited-resources cheat takes nothing.
- **Costs.** A producer's upkeep (3 % of its cost a year) and one person's
  staff (`UtilityCosts`); its gas is the town's and is not bought.
- **Saving.** `utilities.gas-wells` (version 1, `GasWellState`): each
  well's tonnes owed and what was left at its last measure (see
  [SAVES.md](SAVES.md)).

Not yet: a notification and an info-panel line when a well is worked out,
the well's reach drawn while placing it, royalties to the state, and gas
sold out of town when the wells give more than it uses.

### Environmental permits

Issue #136, `ExtractionPermits` (`Core/Geology/ExtractionPermits.cs`,
pure, tested by `ExtractionPermitsTests`): opening a quarry, clay pit,
mine, oil and gas field or geothermal wells needs an environmental permit,
decided through politics. A permit is a disc of ground (50 m to 3 km
across its radius, 300 m by default) for one industry resource
(`aggregates`, `clay`, `metal_ore`, `coal`, `salt`, `oil_gas`,
`geothermal`); premises of that resource may open (or a firm move) only
with their centre inside it. Forestry and fisheries need none.

- **Asking.** `RequestExtractionPermitCommand(resource, centre, radius)`
  (permission `planning.land_use_plan`; console `permit <resource> <x> <z>
  [radius]`) goes to politics as decision kind `environmental_permit`
  (`ExtractionPermits.Request`): always contested, located at the disc,
  with neighbours out to its radius and 1 km more. The town gains jobs; the
  neighbours lose to dust, noise and lorries (open pits), spoil, noise and
  subsidence (mines), pollution and the risk of spills (oil and gas), or a
  little noise (geothermal); it leans against the environment axis, oil and
  gas most. So it goes through what the ruleset sets: public consultation,
  petitions and protests from the neighbours, the vote, the state's opinion
  where asked, and 30 days in which opponents may go to court. Once enacted
  its approved copy grants the permit. Even where the ruleset leaves it to
  the mayor, the challenge window comes first. In the scenario editor, or
  with no politics running (no ruleset), it is granted at once.
- **Who decides.** Default ruleset: the assembly after 30 days of
  consultation. Portugal: the câmara after 30 days and the CCDR's opinion
  (licença de pedreira, Decreto-Lei 270/2001; the environmental impact
  assessment's public consultation, Decreto-Lei 151-B/2013). France: the
  state (the préfet's ICPE authorisation after an enquête publique).
- **Revoking.** `RevokeExtractionPermitCommand(id)` or `(point)` (console
  `permit revoke <id>`) is the mayor's: no new site opens there afterwards,
  and the sites already working carry on until they close.
- **The unlimited-resources cheat** skips the whole resource check, the
  permits included.
- **Saving.** `geology.permits` (version 1,
  `Simulation/Economy/ExtractionPermitSession.cs`, Order 172): the next id
  and each permit. A proposal still open keeps its approved copy (payload
  `geology.extraction_permit`). A save from before permits has none: on the
  first tick each extraction site working in it is given one over its
  premises (`Grandfather`, marked as such), so it can carry on and reopen
  where it stands.

**From the HUD** (issue #614). The geology map mode's legend has an
"Extraction permits" section (`UI/Hud/ExtractionPermitsView.cs`): pick
what to dig, press "Ask for a permit on the map", size the disc ([ and ],
or the buttons) and click its middle. Below, every permit granted, with its
terms (where, how far, since when; it does not lapse, and given up it only
stops new sites), a "Give up" button (a second click confirms), and every
request politics has not settled, with its stage. With a mineral map mode
up (geology, natural resources or resource amounts) and nothing in hand, a
click on the ground opens the deposit's card
(`UI/Inspect/DepositInspector.cs`): what is known to lie there, the
permits over the spot, a button to ask for each that is missing, and the
restoring of dug ground (below). The timeline says when a permit is granted
and when politics refuses one or a court annuls it
(`ExtractionPermits.GrantedNotice`, `RefusedNotice`).

Not yet: a map mode drawing the permits' discs, permits that lapse or carry conditions (restoring
the pit when the site closes), firms asking for permits themselves, and
refusing a permit over protected nature (zoning there is refused anyway).

### Open pits

Issue #135, `OpenPits` (`Core/Geology/OpenPits.cs`, pure, tested by
`OpenPitsTests`), over the map's ground through `IPitGround`
(`Core/Terrain/TerrainPitGround.cs`: layer 1 of the `TerrainMap`). A
quarry (aggregates) or clay pit lowers the ground under its premises (the
disc of `ExtractionReach.Radius`) as it digs:

- **How deep.** The rock dug is what the saved `resource-extracted-*`
  layers say was taken out of the site's reach, over the yield of a cubic
  metre (`ResourceDeposits.YieldPerCubicMetre`) at the grade of each cell's
  shallowest deposit, so poor deposits move more ground. The pit's floor is
  the depth below the original ground (layer 0) at which a pit of that
  shape holds that volume, in whole 0.5 m steps (`DepthStep`, so the ground
  is redrawn now and then, not every day), at most the resource's depth
  (80 m for a quarry, 20 m for a clay pit).
- **Its shape.** Benched walls from the rim inwards: 10 m benches at 1:1
  overall in a quarry, 4 m benches at 2:1 in clay, each bench's face rising
  over the first half of its width (`WallDepth`). Each layer-1 sample in
  the disc goes down to the lesser of the floor and the wall, and only
  ever down; the change is committed (views redrawn, play-time water
  worked out again) only when a sample moved.
- **When.** Right after each day's `ExtractionSites.Extract` that took
  something (`FirmSitesHookupSystem` gives it the open map's ground). The
  unlimited resources cheat takes nothing out, so digs nothing; mines and
  wells leave the ground alone.
- **Saving.** Nothing new: the pit's depth follows from the saved
  extraction layers, and the ground it lowered is the terrain's saved
  layer-1 deltas. Digging again what is dug changes nothing, so a loaded
  game carries on bit for bit.

**Restoring a worked-out pit.** `RestorePitCommand(method, centre,
radius)` (permission `terrain.shape`; the deposit's card where ground was
dug within 150 m, with each method's price or why not; console `pit restore
<fill|landscape|lake> <x> <z> [radius]`, and `pit <x> <z> [radius]` for the
quotes) works on the samples in the disc lowered by more than 0.25 m. It is
refused while an active quarry or clay pit reaches into the disc (it must
close first), where nothing was dug, or when the city cannot afford it.

| Method | What it does |
| --- | --- |
| Fill | Backfills the pit to the original ground |
| Landscape | Grades the walls back to 1:3 from the disc's edge, leaving a shallow dry hollow |
| Lake | Grades the banks above the water to 1:3 and lets the pit flood to the water table at the centre (`GroundwaterSession`), kept 1 m below the lowest ground round the disc: a play-time water body (`WaterBodyKind.Basin`, saved in `core.play-water`). Refused when the floor is not at least 1 m below the table |

It costs €25,000 to set up, €12 per cubic metre brought in and €3 per
square metre graded and planted (above any lake), paid at once (budget
line `construction:ground`); free in the scenario editor.

Not yet: the premises' buildings still stand on the original ground
(the pit is dug under their disc), the detail layer's residuals in the
pit (a pad graded finer than the map's cells) are left as they were,
pits do not flood by themselves when a site closes (only through the Lake
restoration), no dust, noise or land-value nuisance of their own beyond
the industry's, and no map mode of the pits or choice of the restored
radius outside the console.

### Surveying

Issue #133, `ResourceSurveys` (`Core/Geology/ResourceSurveys.cs`, pure,
tested by `ResourceSurveysTests`): deposits are unknown until surveyed. The
city commissions a survey of a disc of ground (`CommissionSurveyCommand`,
permission `terrain.shape` like other works on the ground), pays for it at
once (budget line `construction:surveys`) and the survey works through the
disc's 32 m cells over its days, by Z then X, in proportion to the days
gone (`ResourceSurveySystem`, once a calendar day). Each cell is surveyed
for every kind at once through `RecordSurvey`, so a rougher survey never
spoils a better one.

| Method | Radius | Uncertainty | Set-up | Per 32 m cell | Days |
| --- | --- | --- | --- | --- | --- |
| Geophysics (gravity, magnetics, resistivity, seismic lines) | up to 2 km, 1 km by default | ± 35 % | €15,000 | €40 | 3 + 1 per 400 cells |
| Boreholes (cored, logged and assayed, about one a hectare) | up to 500 m, 200 m by default | ± 6 % | €40,000 | €600 | 7 + 1 per 25 cells |

At most 365 days. A 1 km geophysics survey (about 3,070 cells) costs about
€138,000 and takes 11 days; 200 m of boreholes (about 120 cells) about
€113,000 and 12 days. In the scenario editor a survey is free and done at
once (a scenario can start with ground already surveyed); with the instant
construction cheat it is done at once but paid. Refused off the map or when
the city cannot afford it.

The surveys under way are saved by `geology.surveys` (version 1,
`Simulation/Economy/ResourceSurveySaveSection.cs`): each one's method, disc,
start day, days, cost and cells done; what they found is the saved number
layers above. The map mode's legend commissions either method where the
camera looks, and its note quotes both. In the console, `survey` lists the
surveys under way, `survey quote <geophysics|boreholes> <x> <z> [radius]`
prices one, `survey <geophysics|boreholes> <x> <z> [radius]` commissions it,
and `survey at <x> <z>` gives what surveys know of each resource at a point.

Not yet: a survey tool to drag the disc (the legend surveys where the camera
looks), a notification when a survey finishes, cancelling one, survey depth
(boreholes reach every deposit, however deep), prices that follow the
ruleset or the era. Extraction sites open only where surveys show a
deposit (see [Extraction sites](#extraction-sites)).

### The groundwater layer

The water table is a map layer on the geology's 64 m cells
(`GroundwaterField` in `Core/Utilities/Groundwater.cs`, cell (i, j) centred
on the map's corner plus (i, j) × 64 m, like the geology layer; the size
follows the map's grid: 8 terrain cells). The natural table comes from the
geology column at each cell and is never stored. What play changes (wells'
drawdown, sewage pollution, the recharge sealed ground keeps out) is kept
sparsely, in tiles of 32 × 32 cells (2 km) that exist only where something
happened, so a 200 km map costs nothing where nobody pumps or leaks. Rain
falls on the whole map alike, so its rise is one number for the map, scaled
by each cell's recharge. A change spreads into an untouched tile once it
reaches its edge (1 mm of table, 1 ppm of wastewater); a tile whose changes
have all faded below that is dropped. The lateral spreading is set per metre
(the time constants scale with the square of the cell size from 20 days,
and 180 days for pollution, between 500 m cells), so a cone of depression is
as wide as before; pollution now stays near the leak instead of mixing into
a 500 m cell. Saved by `utilities.groundwater` version 2: the grid, the rain
rise and the stored tiles; version 1 saves (a dense 500 m grid) come across
with their drawdown and pollution, letting the passing rise from rain go.

The Groundwater map mode (the utilities' map modes) colours the terrain from
`GroundwaterLayer` (`Core/Terrain/Layers`): the natural depth to the water
table in blues, dark where it is within 1 m of the ground (waterlogged),
then 1 to 3 m, 3 to 10 m, 10 to 30 m, pale past 30 m; amber where pumping
lowered it more than 2 m; olive where sewage is past half of what wells
treat; red past it or lowered more than 10 m (`GroundwaterField.Classify`);
purple where the ground has sunk (below).
The natural layer is built once per field and geology; the shown one copies
it and redraws only stored tiles, at most every 2 seconds while the water
moves (`UtilityView`). Untouched cells show the natural table, without the
passing rise from rain. `groundwater [<x> <z>]` in the console gives the
numbers.

Still to do: a number layer kind in the map layer system (the field is its
own sparse store, on the same grid as the category layers, not a generic
layer yet); a legend for the map mode; drawing untouched cells with the rain
rise.

### Below the water table: dewatering, flooding, settlement

Issue #234, `GroundwaterWorks` (`Core/Utilities/GroundwaterWorks.cs`, pure),
run by `GroundwaterWorksSession` (`Simulation/Utilities`) inside the utility
solve: the works are pumped before the groundwater steps, and the ground
settles after. Every building's basement and foundations
(`UndergroundIndex.Foundation`, keyed by its plot) and every underground car
park, tunnel piece, station or mall level and utility gallery (keyed by kind,
place and depth) is a site with a bottom, a plan area and a perimeter.

- **Dewatering.** A dig whose bottom is below the table is pumped dry while it
  is built (a building's construction site; 90 days for works that appear
  finished). Water pours in through its sides: conductivity × wet depth ×
  perimeter / 2 (`InflowMlPerS`; a 20 m square basement 2 m into sand takes
  about 9 L/s, in clay almost nothing; at most 300 L/s). More than 3 m into
  ground of 1 m a day or more it is boxed in a diaphragm wall that lets a
  tenth through (`NeedsCutOffWall`); bored tunnels are lined and count as
  walled. The pumping goes into the groundwater field with the wells', so it
  lowers the table around and spreads like a cone of depression. The money
  and the days of wet digging are the wet premium already in
  `Excavation.GroundFactorBp` and `Groundworks`.
- **Drained works.** A work finished below the table keeps sump pumps for
  what still seeps in (a tenth of the open inflow) while it has power
  (buildings: their electricity in the solve; buildings being demolished have
  none; other works are taken as powered). Works standing on the first step
  (an old save, an imported city) are taken as built that way.
- **Flooding.** With no power, or when the table rises above a work that was
  built dry (rain, or the table recovering after nearby dewatering or wells
  stop), water seeps in at that rate over its plan area, no higher than the
  table outside. Past 300 mm it is flooded ("Basements flooding"); pumps
  empty it at 200 mm an hour, or it drains away at 100 mm a day once the
  table falls below it ("Basements pumped dry" below 50 mm).
- **Settlement.** Wherever the table is lowered (works or wells), each cell
  remembers its deepest drawdown and the ground sinks towards
  `SettlementUmPerM` × that drawdown, over its consolidation time; it does
  not come back up when the table recovers. From the geology column
  (`GeologySettlement`): the layers between the natural table and 30 m down,
  per metre of layer and metre of drawdown peat 15 mm, clay 5, silt 3, made
  ground and topsoil 2, till 0.5, sand and marl 0.3, chalk and mudstone 0.2,
  gravel 0.1, rock none; a week to consolidate in free-draining ground, a
  year where the sinking layers are fine-grained. Classes (`ClassOf`): 10 mm
  settling, 25 mm slight (hairline cracks), 50 mm moderate, 100 mm severe.
  Crossing into slight or worse posts "Ground sinking".
- **Damage and its bill** (issue #572). Each work and building is read at
  its centre and four corners. Its damage is the worse of:
  - all of it sinking: from slight up;
  - one side sinking more than the other (`DifferentialClassOf`): an
    angular distortion of 1/500 is slight, 1/300 moderate, 1/150 severe.

  Reaching a worse class than before posts "Ground damage", once per
  class. The city pays the repair of its own works (malls, stations, car
  parks, tunnels, galleries) by plan area: €20/m² slight, €80/m² moderate,
  €250/m² severe, the difference from the class already paid, booked as
  `repairs:ground`. A building's owner bears its own: it loses condition
  (`BuildingCondition`): 50, 150 or 350 thousandths. A basement that floods
  loses 30. A flooded work of the city's is cleaned up at €60/m² once it is
  dry again.
- **Mitigation** (`GroundMitigation`, issue #572). Basements and the city's
  other works are dug as the ground needs (`Auto`). An underground mall is
  dug as its builder chooses:
  - *pumped open*: never walled, so cheap, but in sand it draws the table
    (and soft ground) down far around;
  - *diaphragm wall*: always walled, letting a tenth in;
  - *recharge wells*: pumped open, but 80 % of what is pumped goes back into
    the ground around it, so only a fifth draws the table down;
  - *tanked basement*: dug as needed, then sealed, so once finished nothing
    seeps in, it needs no sump pumps and never floods.

  Their premiums are in [design/UNDERGROUND.md](design/UNDERGROUND.md),
  "Underground malls".
- **Tunnels' pumps** (issue #572) run on the tunnel's own supply
  (`TunnelPower`): a dark tunnel floods like a basement without power.
- **Car parks and stations** (issue #572). An underground car park or
  station is dug as its builder chooses too: the transport tool's M key
  cycles the choice, shown in its hint. It travels as
  `PlaceTransportFacilityCommand.Mitigation` and has the same premiums. It
  is saved by `underground.mitigations`, one byte per work built with a
  choice other than Auto.
- **A flooded underground car park is closed** (issue #572,
  `ParkingPlace.Closed`, looked at every tick from the works' state):
  - no bay is free and no car arrives (one already on its way finds it
    shut);
  - the cars in it cannot be driven out, so they try again every hour and
    leave once it is pumped dry.
- **A flooded mall's shops are shut** (issue #572): the economy sees its
  units as premises under repair at the most a flood can do
  (`FirmSiteServices`, `FirmOutages`), so they make no sales until it is
  pumped dry. They also pay no rent.
- **Still to do.** Slower traffic on roads broken by settlement (the traffic
  agent's).

Seen in the Groundwater map mode (sunken ground in purple over the table:
light from 25 mm, dark from 50 mm) and in the building inspector (dewatering,
kept dry by pumps, seeping, flooded with its depth; how far the ground under
it has sunk). Integers, sites in key order and cells in index order, so
every machine agrees. Saved by `utilities.groundwater-works` version 2 (the
grid, the sunken cells, the tracked works, the damage assessed); a save on another grid drops the
sunken cells; older saves start with nothing sunk.

Still to do: settlement and flooding do not yet cost anything or change how
buildings and streets work (a repair bill, closing a flooded car park or
mall, slower traffic on broken roads); damage is by total settlement per
64 m cell, not the differential settlement across a footprint; the player
cannot choose the mitigation (a diaphragm wall or recharge wells) or a
tanked basement instead of a drained one; tunnels' pumps do not follow
their own power (`TunnelPower`); no console command.

## Where it is used

- Landslides (issues #124, #350): the column under each 16 m cell of a
  slope gives the plane it would slide on (the weakest soft layer above hard
  rock, down to 8 m), its weight and the water table; each material's
  cohesion and friction (`LandslideRisk.StrengthOf`) make the
  `landslide-risk` layer and decide which slopes rain and earthquakes bring
  down. See "Landslide risk" in [design/LAYERS.md](design/LAYERS.md).
- Underground car parks: `TransportEditor.GroundFactorBp` prices the ground
  from the column at the site.
- Foundations and basements of buildings (issue #232, `Groundworks`, used
  by `BuildingPlacement.Place`). The column under the footprint's centre,
  read before the pad is graded, picks the foundation
  (`Excavation.Foundation`) and prices the basement dig
  (`Excavation.GroundFactorBp` down to the basement floor). Time: shallow
  footings are 20 of the ruleset's base days, and other foundations scale
  them by their cost (a raft about +8 days, piles +13 to +24); each basement
  level's days scale by the dig factor (two levels in granite about +20
  days, in wet sand about +12; easy ground can take a few days off). The
  pad's earthworks days scale by the dig cost of its top 3 m
  (`SlopedSite.EarthworksDays`). Price: footings are 8 % of a building's
  price and each basement level 6 %, scaled the same way, plus what the
  ground adds to the pad's earthworks (`SlopedSite.EarthworksCost`, half cut
  half fill) against a building price of 1,200 per m². Nobody pays this
  money (private development has no ledger yet); it decides whether a
  developer goes ahead: `DevelopmentSystem` passes `weighGround`, and each
  1 % dearer is 3 % less likely to build, never below 15 %. Redevelopments
  and buildings placed by commands always build. No save change:
  everything follows from the map's geology and is folded into the saved
  build days. Not yet: one column per building (the centre), so a
  footprint across two units uses one; foundations do not yet clash with
  tunnels (docs/design/UNDERGROUND.md); settlement and flooding below the
  water table are in "Below the water table" above, trenches and road
  earthworks below.
- Trenches for buried lines and road cuttings (issue #233, `Trenches`).
  The ground is sampled along the whole line, never at one point: every
  20 m (the middle of equal pieces), at most 64 columns, so a main from
  sand into marsh pays for the marsh it crosses.
  - Buried lines (`UtilityEditor.BuildLine`, and the commands' estimates
    through `UtilityEditor.LineCostCents`): the trench goes down to the
    line's cover (the module defaults: fibre 0.6 m, cables and gas 0.8 m,
    water and heating 1 m, storm drains 1.6 m, gravity sewers 2.5 m, 60 kV
    cables 1.2 m) plus the pipe and 0.15 m of bedding, and its average
    `Excavation.DigCostBp` (wet premium included) scales the trench's share
    of the line's price: 60 % for telecom ducts, 50 % for gravity sewers,
    40 % for pressure pipes, 30 % for power cables. Overhead lines and lines
    in a utility gallery dig no trench and pay the ordinary price.
  - Pipes and cables under roads: laid under an existing road
    (`UtilityEditor.SetRoadModule`) priced the same way along the segment's
    curve at the module's own depth; built with a new road
    (`UtilityEditor.RoadBuildCost`, used by the road tool's preview,
    `BuildRoadCommand` and parallel strands), the cross-section's
    "Pipes and cables" item is scaled by its lines' factors, weighted by
    their price per km.
  - Road earthworks (`RoadGrading.GradeProfile` and `Grade`, so cuttings
    of roads, rail and tunnel approaches): before the ground is graded,
    each profile point's cut (ground above the road bed, or above the deck's
    underside on structures) reads the dig cost down to that depth; the
    average, weighted by cut depth, reprices the cut part of the
    terraforming price (`Trenches.EarthworksCost`), the fill at the
    ordinary rate, as `SlopedSite.EarthworksCost` does for pads. The
    scenario editor's earthworks stay free.
  No save change: all of it follows from the map's geology at build time
  and is charged once. Not yet: removing or rebuilding a road refunds and
  reprices its cross-section at the ordinary price (`RoadCosts.Build`,
  `RoadCosts.Upgrade`); trenches take no build time (lines are laid at
  once); the cutting's dig cost is read on the centre line only.
- Underground tools: through `GroundModel.Current` (dig class and water
  table depth).
- Groundwater and wells: through `WaterTableY`, `Aquifers`,
  `WellYieldM3PerDay` and `RechargePermille`. With the unlimited-resources
  cheat, pumping never lowers the table (see [ECONOMY.md](ECONOMY.md#firms)).
