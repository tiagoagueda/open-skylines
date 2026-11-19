# Roadmap

The full plan, with milestones and estimates, is the "Unity city builder plan"
document. This file keeps the principles and the ideas that shape it, so they
travel with the code.

## Principles

- **1:1 scale, everywhere.** Everything has its real size. A 15 m wide road
  occupies exactly 15 m of map; a 100 m skyscraper is 100 m tall and casts the
  shadow of a 100 m object; a river tagged 30 m wide is 30 m wide. Sizes come
  from real-world references in metres and are never scaled for readability.
- **Real places first.** Maps are preferably made from real geographic data
  (elevation from Copernicus GLO-30, water from OpenStreetMap); invented maps
  are supported too. Any size and ratio up to 200 km a side.
- **The original ground is sacred.** Layer 0 (the terrain as imported or
  generated) never changes in play. Everything players do to the ground,
  including roads grading the terrain under them, is layer 1 terraforming:
  free in the scenario editor, very expensive in a game.
- **Original game.** A city builder in the genre, not a recreation of any
  existing game's content. MIT licensed.

## Done so far

- Week 1 scaffolding: Unity 6 LTS, URP, DOTS simulation on a fixed tick,
  commands, RTS camera.
- Roads, step 1: road graph with curves, snapping and junctions; road meshes;
  road and bulldoze tools.
- Maps: any-size terrain in two layers, streamed with level of detail;
  invented maps from a seed; real places from Copernicus GLO-30; terraform
  tool. See [MAPS.md](MAPS.md).
- Water: rivers, streams, canals, lakes and reservoirs from OpenStreetMap,
  carved at their real widths, with rivers flowing downhill.

- Roads grade the ground under them through layer 1, at terraforming cost.

## Next

- Lanes, A* pathfinding and cars (the rest of the first roads milestone).

## Ideas for later

From Tiago, 19 November 2026. Not yet scheduled; each needs its own design
before it gets a milestone.

- **Community assets and plugins.** The game must support assets and plugins
  written by the community. This shapes the architecture early: data-driven
  asset definitions, a stable modding API, and loading content from outside
  the build.
- **Transport networks and modes.**
  - Road: buses, trolleybuses, long-distance coaches, trams, taxis.
  - Rail: commuter rail, light rail, metro, and heavy rail for passengers and
    cargo, including high-speed trains.
  - Water: ferries, cargo ships, cruise ships, fishing boats.
  - Air: planes, helicopters, hot-air balloons.
- **How citizens get around.** Walking, cycling, personal car and public
  transport, each a real choice per trip.
- **Utility networks.** Water supply, electricity, sewage, steam (district
  heating), fibre optics, and other pipelines such as oil and gas. Most of
  them run underground, so they share the underground model below.
- **Natural disasters.**
- **A complex local economy.**
- **Demographics.**
- **Politics.** Building takes more than money: some projects need the
  population's consent. A landfill, for example, has to be accepted by the
  people affected, through the political system.
- **Land-use plan.** A map layer in the spirit of the French *Plan local
  d'urbanisme*: zones that say what may be built where (a protected nature
  reserve cannot take polluting industry). Defined in the scenario editor;
  in a game it changes only through politics. It sits beside layers 0 and 1
  as another per-map layer, saved with the scenario.
- **External trade.**
- **Multiplayer.** The deterministic fixed tick and command log already keep
  lockstep multiplayer possible. The simulation must stay deterministic
  (fixed tick, seeded random streams, every player action a command) so this
  door stays open.
- **Underground as rich as above ground.** Tunnels, underground lines and
  structures, with construction cost and speed depending on what is
  underneath: easier in soft ground than in bedrock. Natural resources lie at
  real depths and can be found and extracted. This needs subsurface geology in
  the map (layers of soil and rock below layer 0's surface); the map folder
  format already leaves room for extra per-map rasters beside `layer0` and
  `water`.
