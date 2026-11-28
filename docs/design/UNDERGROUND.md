# Underground and resources design

Detailed design for geology, underground construction and natural
resources, built up from Tiago's answers. Decisions are dated; open points
are marked **Open**.

## Already decided (see roadmap Decisions)

- Subsurface geology (soil, soft rock, bedrock, water table) is set in the
  scenario and map editor, from real data or drawn by hand.
- Underground is as rich as above ground; tunnelling is easier in soft
  ground than in bedrock; resources lie at real depths.

## Geology (built 21 November 2026)

Every map has a geology layer: one unit per 64 m cell out of 15 European
units (alluvium, coastal marsh, dune sand, glacial till, clay vale, chalk,
limestone, sandstone, marl basin, granite, schist, volcanic, coal
measures, peat bog, salt basin), each a sequence of layers of 19 materials
down to bedrock, with a water table and possible deposits. Invented maps
generate it from their seed and terrain; real maps do the same from their
real terrain, corrected by OpenStreetMap wetlands, dunes and quarries,
until a real lithology map is imported; the scenario editor repaints it. The
model, the numbers and how other systems read it are in
[GEOLOGY.md](../GEOLOGY.md).

## Digging (decided 19 November 2026)

- The player chooses the construction method: cut-and-cover (cheap, but
  closes the surface above for the duration), tunnel boring machine
  (expensive to set up, fast in soft ground), drill-and-blast (for rock).
  The game recommends one from the geology along the route.
- **Depth and clashes.** Every underground object has a real 3D position
  and clearance envelope. New works are checked against existing pipes,
  cables, tunnels, stations and foundations: a route that crosses them is
  refused or must go deeper, shallower or around, or relocate what is in
  the way at a cost.

### How it is built (21 November 2026)

- **Code.** `Core/Underground` (plain C#, tested in `DotNet/`):
  `IGroundModel` (how hard the ground is to dig, `DigClass` soil / soft rock /
  hard rock, and the water table's depth) with `GroundModel.Current`, which
  the geology model sets when a map opens (until then a stand-in: soil to
  8 m, soft rock to 25 m, hard rock below, water table at sea level);
  `UndergroundVolume` (a true-scale clearance envelope: a box swept along a
  straight axis); `ClashCheck` (what new works run into, and the shift down,
  the shift up that keeps the cover, or the price of moving utility lines
  that clears it); `DigPlanner` (prices each method along a route and
  recommends the cheapest that can do it); `UndergroundSlice` (view modes and
  depth steps). `Simulation/Underground/UndergroundIndex` gathers every
  envelope from the city: lines under roads (at their module's offset and
  depth, with the clearance of their kind), buried lines, basements with a
  0.5 m raft, underground car parks and road tunnels.
- **Methods.** Cut and cover: cheapest when shallow, no deeper than a 25 m
  floor, closes the surface over its width while it lasts. Tunnel boring
  machine: 12 M€ and 120 days to bring in and set up, then 12 to 15 m a day
  in soil and soft rock (6 in hard rock); needs at least one diameter of
  cover. Drill and blast: rock only, 4 to 5 m a day, half a diameter of
  cover. Below the water table every method costs more and goes slower.
  Prices and speeds are `DigRates`, which a ruleset may replace.
- **Clashes.** Utility lines in the way are moved at a price (1 500 € a
  metre plus 10 m each side); foundations, car parks, stations and other
  tunnels stop the works, and the hint says how much deeper would clear
  them. Lines under the roads a new tunnel joins, and the tunnels it joins,
  do not count.
- **Road tunnels.** A fourth slope mode for roads: constant slope, on a
  viaduct where high and in a tunnel where the road runs at least its clear
  height plus a 1 m roof and 2 m of cover below the ground. The ground over
  the tunnel is left alone; the approaches are cut. The tunnel is priced
  with the method chosen (M in the road tool) or suggested, booked as road
  construction like viaducts. Roads cross over tunnels and tunnels under
  roads without a junction.
- **Tunnels under land and water (21 November 2026).** Bores sized from the
  lanes or tracks inside (one bore or twin bores with cross-passages),
  immersed tubes and boring under rivers and the sea, safety equipment and
  limits by ruleset, portals and lights drawn: see [../TUNNELS.md](../TUNNELS.md).
- **View.** U: see through the ground (everything below ground drawn in
  colour, fainter where something is in front), then cut the ground away to
  a depth (I and K, 0 to 100 m), drawn as the ground moved down, coloured by
  the ground at that depth and blue below the water table, with a 10 m grid.
  Hovering names what is under the cursor, its depths and its ground.
- **Open.** Construction time on site (the closed surface of cut and cover,
  the machine's progress) once roads take time to build; stations, malls,
  metro and utility tunnels as placed works; strata drawn from the geology
  model in the cut.

## Groundwater (decided 19 November 2026)

- Digging below the water table costs more (dewatering, sealing) and risks
  flooding and settlement that can damage buildings above.
- Water sources: rivers, groundwater (wells, from the geology), and the
  ocean through desalination plants.

## Underground space (decided 19 November 2026)

- Every building occupies at least one level below ground by default
  (basement, foundations). Its asset definition can increase this: taller
  buildings and bigger foundations go deeper.
- Stations, underground malls and car parks are placed by the player.

### Underground car parks (21 November 2026)

- The player chooses 1 to 5 basement levels (default 2), 3 m floor to
  floor; the car park goes 3 m a level plus a 1.5 m raft below ground, and
  holds 76 cars a level under a 40 x 50 m paved square.
- Each level below the first costs the ruleset's `deeper_level_premium`
  more a bay (15 % by default): deeper excavation, more shoring, more
  pumping.
- **Ground.** The geology at the site sets the price
  (`Excavation.GroundFactorBp`, see [GEOLOGY.md](../GEOLOGY.md)): 40 % of a
  car park's price is digging and ground support, which scales with the
  soil and rock down to its raft (granite costs about 4.5 times as much to
  dig as clay or sand); below the water table it also needs sealing and
  pumping, worst in sand and gravel. A box in wet sand costs about 30 %
  more, one in granite about 2.4 times. (Until 21 November 2026 a floor
  below mean sea level stood in for the water table at a flat +30 %.)
- It stands on no road, building or utility above it. Below ground it is
  checked against everything else (see "Clash checks for every kind of
  works" below): buried lines through it are diverted at the city's
  expense, added to its price; a tunnel, another car park, a station or a
  basement in the way refuses it.
- Building foundations take part in the clash checks above.

### Clash checks for every kind of works (issue #231, 27 November 2026)

Every underground work is checked against the others before it is built,
not only new road tunnels. `ClashCheck.Action` (in `Core/Underground`)
says what works of one kind do about a volume of another kind in their
way, and `ClashCheck.Judge` applies it (the first thing that cannot be
moved, and the length and price of the lines that can):

| New works | Utility line in the way | Basement | Car park, tunnel, station, anything else |
| --- | --- | --- | --- |
| Buried utility line | crosses it (ignored) | refused | refused |
| Underground car park | moved at a price | refused | refused |
| Building basement (growth) | ignored: the developer diverts it | ignored: plots keep neighbours apart | the building does not grow there |
| Road tunnel | moved at a price | refused (deeper suggested) | refused (deeper suggested) |
| Utility gallery | moved at a price | refused | refused; galleries joined end to end are one run |

- **Lines.** `UtilityEditor.CheckLine` (the tool's preview and the build)
  lays the line where its ends will snap and checks it. Overhead lines pass.
- **Car parks.** `TransportEditor.Check` with the levels asked;
  `TransportEditor.CostCents(em, ...)` adds the diversions, which the
  build pays.
- **Basements.** `BuildingPlacement.Place` checks the new building's
  basement and raft (`UndergroundIndex.Foundation`) after its ground level
  is set and before the pad is graded; a clash means nothing grows on that
  plot this time, as on too steep a plot. Imported (OSM) buildings are not
  checked: they are what is there.
- **A general registry.** `UndergroundIndex` collects from registered
  sources, run in ordinal key order (`10 road modules`, `20 buried lines`,
  `30 car parks`, `40 foundations`, `50 road tunnels`, ...). New kinds of
  works (galleries, malls, service lines) add a source with
  `UndergroundIndex.Register(key, add, kinds)` (in its static constructor
  for built-in ones); a kind added to `UndergroundKind` blocks everything
  by default until `ClashCheck.Action` says otherwise. A check only
  collects the kinds that matter to it (`ClashCheck.Relevant`), so lines and
  basements skip the many road modules.
- **Still to do.** A building whose basement clashes could grow with fewer
  basement levels (and less underground parking) instead of not at all;
  a line could be offered a deeper route under a shallow obstacle; the
  car park tool's hint shows the price without the diversions.

### Utility galleries (issue #229, 28 November 2026)

Walk-through tunnels for pipes and cables ("galerias técnicas"), placed on
their own, usually under a street.

- **Types** (`Core/Underground/UtilityGalleries.cs`): compact, 1.8 x 2.1 m
  inside, room 8, €3,500/m; standard, 2.4 x 2.5 m, room 14, takes mains
  over 300 mm, €5,500/m; twin-cell, 4.2 x 2.6 m, room 22, with a ventilated
  cell of its own for gas, €8,500/m. Walls 0.3 m, roof 1 m under the ground,
  dug as cut and cover; the price is per metre in soil, x1.4 in soft rock,
  x2 in hard rock, plus moving the buried lines in its way at their
  diversion price. Upkeep 1.5 % of the building cost a year (lighting,
  ventilation, pumps, inspections), the recurring cost `utilities.galleries`
  (`GalleryUpkeepSystem`). The municipality builds and pays for them
  (`construction:utilities`), whoever runs the networks in them.
- **Where.** Straight runs of at least 10 m, each end snapped to a road
  junction or another gallery's end within 12 m, on the map and off the
  water. A `Gallery` volume in the underground index (source
  `60 utility galleries`), cut in 10 m pieces that follow the ground; it is
  refused by basements, car parks, tunnels, stations, malls and other
  galleries it crosses (galleries joined end to end are one run), and
  everything built later is checked against it (`ClashCheck.Action`: a new
  kind blocks by default; a buried line drawn across a gallery is refused).
- **Lines routed through.** A drawn buried line whose two ends lie within
  3 m of a gallery's axis, between its ends (`UtilityGalleries.Holds`), is
  laid in that gallery (`InGallery` on the line; the first such gallery by
  entity index) when the gallery takes it and has room: it costs 35 % of a
  trench, has no volume of its own in the index and crosses nothing. Room:
  a cable 1 (60 kV 2), a water main 2 to 4 by size, a pair of district
  heating pipes 3 or 4, a gas main 2 (twin-cell only). Sewers and storm
  drains need their fall and are never laid in one; a line the gallery does
  not take is buried as usual. A full gallery refuses the line ("The utility
  gallery is full."). Lines in a gallery are ordinary lines of their
  network: they carry flow and buildings along the street take service
  connections from them, as from a buried line.
- **Tool, commands and saves.** In the utility tool, the "Utility gallery"
  button of the electricity and water menus (click to click, [ and ] change
  the type; Remove also removes a gallery once no lines run in it).
  `BuildUtilityGalleryCommand`, `RemoveUtilityGalleryCommand` (permissions
  `utilities.build` and `utilities.remove`); the `utilities.galleries` save
  section (galleries and which lines run in them). The underground view
  draws galleries in green.
- **Still to do.** Moving a road's own cable and pipe modules into a gallery
  under it (the modules stay under the pavements beside it; their clash with
  the gallery is priced as a diversion); a line that runs along several
  galleries in one go (draw it gallery by gallery); a model for the gallery
  and its access shafts and ventilation grilles on the surface; its electric
  load (lighting and fans) on the power network; turns and bends (each
  gallery is a straight run).

### Underground malls (issue #230, 28 November 2026)

Placed works with firms inside, a placing tool and their stair pavilions
(issue #572).

- **Types** (`Core/Underground/UndergroundMalls.cs`): an arcade, 24 x 72 m,
  8 shops of 150 m² a level, 1 or 2 levels; a shopping centre, 48 x 96 m,
  16 shops of 220 m² a level, 1 to 3 levels (default 2). 5 m floor to floor,
  the roof 1 m under the paving, a 1 m raft below.
- **Where.** Under a street or square: its footprint stays on the map and
  off the water, and its stairs must reach a street (road network, not
  tram or railway track) within 30 m of its edge. Below ground it is a
  `Station` volume (detail 1, a shopping level) in the underground index
  (source `70 underground malls`): it moves the utility lines in its way at
  their diversion price and is refused by basements, car parks, tunnels,
  galleries and other malls (`ClashCheck.Action`); what is built later is
  checked against it the same way (a building does not grow over it).
- **Price.** €3,000 per m² of gross floor, scaled by the ground from roof to
  raft (`Excavation.GroundFactorBp`), plus the diversions; booked as
  `construction:underground`.
- **Firms.** Every shop unit is premises (`MallUnit`, a site id from the
  buildings' counter) that a commercial firm with no pollution can rent,
  offered by `FirmSites` beside the buildings' premises. Rent is a street
  shop's €12/m² a month times footfall: 80 % for a mall reached from the
  street only, 130 % for one linked to a rail station. A station whose
  building is within 150 m of the mall is linked by a passage (derived, not
  saved); a linked mall also draws firms from further away (it counts as
  three quarters of the distance). Filling a mall in takes its firms'
  premises away, as demolishing a building does.
- **Commands and saves.** `PlaceUndergroundMallCommand`,
  `RemoveUndergroundMallCommand` (permissions `buildings.place` and
  `buildings.demolish`), the `mall` console command, the `underground.malls`
  save section.
- **The tool** (issue #572, `Presentation/Tools/MallTool.cs`, panel
  `UI/Hud/MallHud.cs`, toolbar id `zoning.build.mall`, so `buildings.place`).
  The player picks the type, the levels and how the dig is kept dry below
  the water table. The footprint follows the pointer: its outline and its
  stair pavilions, green where it can go, red where it cannot. The panel
  gives the reason, or the shops, the price and how far the floor goes below
  the table. R (Shift+R back) or Ctrl+wheel turns it by 15°. A click sends
  `PlaceUndergroundMallCommand`.
- **Entrances** (`UndergroundMalls.Entrances`). Glazed stair pavilions, 5 by
  8 m and 3.5 m high, stand at the front middle (the main entrance) and the
  back, just inside the footprint. A shopping centre has two more, one on
  each side. `Presentation/Underground/MallPresenter.cs` draws them, in a
  warning colour while the mall stands flooded.
- **Kept dry** (`GroundMitigation`, the command's `Mitigation`, saved with
  the mall). See "Below the water table" in [GEOLOGY.md](../GEOLOGY.md):
  - *As the ground needs*: pumped open, walled deep in sand.
  - *Pumped open*: the cheapest, but it lowers the table far around.
  - *Diaphragm wall*: +15 %.
  - *Recharge wells*: +8 %; 80 % of the water goes back into the ground.
  - *Tanked basement*: +10 %; watertight, it never seeps or floods.

  The premium is on the mall's price, and only when its raft goes below the
  water table.
- **Flooded** (issue #572). A mall standing flooded is closed until it is
  pumped dry: it lets no units, its tenants pay no rent, and its shops make
  no sales (the economy's flood-repair outage at its worst). Then the city
  pays the clean-up (€60/m²).
- **The station passage** (issue #572,
  `UndergroundMallEditor.AddPassageAccess`). A mall linked to a rail station
  is a way into the station for the journey planner. Each stair pavilion
  becomes one of the station's entrances (`TransitGraph.StopEntrance`). Its
  time is the stairs down and up (2 × 6 m at 3 s a metre) plus the walk from
  the pavilion to the station's footprint at 1.2 m/s
  (`UndergroundMalls.PassageSeconds`). A surface station keeps its own
  place as a way in. A flooded mall's passage is shut. Pedestrian agents do
  not walk it yet: the traffic network has no lanes below ground, so the
  passage counts in route choice and walking times but not as people drawn
  on the map.
- **Still to do.**
  - The station passage walked by pedestrian agents (lanes below ground in
    the traffic network); it already counts in the journey planner.
  - Shoppers' footfall from real trips instead of a flat factor.
  - Metro stations once metro exists.
  - Jobs and utilities of the common parts (power, ventilation, upkeep).
  - A real model for the pavilions instead of boxes.

## Extraction (decided 19 November 2026)

- Quarries and open pits change the terrain through layer 1 as they are
  dug. Deep mines and wells extract from below.
- Each needs an environmental permit through politics and leaves a site to
  restore when it closes.
