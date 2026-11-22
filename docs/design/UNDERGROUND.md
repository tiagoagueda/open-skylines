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
