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
- It stands on no road, building or utility above it; clash checks with
  tunnels and pipes join it once underground works have 3D envelopes.
- Building foundations take part in the clash checks above.

## Extraction (decided 19 November 2026)

- Quarries and open pits change the terrain through layer 1 as they are
  dug. Deep mines and wells extract from below.
- Each needs an environmental permit through politics and leaves a site to
  restore when it closes.
