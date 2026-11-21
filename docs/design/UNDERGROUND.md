# Underground and resources design

Detailed design for geology, underground construction and natural
resources, built up from Tiago's answers. Decisions are dated; open points
are marked **Open**.

## Already decided (see roadmap Decisions)

- Subsurface geology (soil, soft rock, bedrock, water table) is set in the
  scenario and map editor, from real data or drawn by hand.
- Underground is as rich as above ground; tunnelling is easier in soft
  ground than in bedrock; resources lie at real depths.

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
- **Ground.** Until maps have subsurface layers, a floor below mean sea
  level stands for working below the water table and costs 30 % more
  (`TransportEditor.GroundFactorBp`). Geology replaces this stand-in: soil,
  rock and the water table at the site set the factor.
- It stands on no road, building or utility above it; clash checks with
  tunnels and pipes join it once underground works have 3D envelopes.
- Building foundations take part in the clash checks above.

## Extraction (decided 19 November 2026)

- Quarries and open pits change the terrain through layer 1 as they are
  dug. Deep mines and wells extract from below.
- Each needs an environmental permit through politics and leaves a site to
  restore when it closes.
