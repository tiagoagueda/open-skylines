# Roadmap

This is the working roadmap for OpenSkylines: every system the game needs,
how they depend on each other, the order to build them in, and the design
questions still open. Tiago's ideas from 19 November 2026 are decided scope;
the order and the details are a proposal and will move as we learn.

The original six-milestone plan is the "Unity city builder plan" document;
this file supersedes its ordering from milestone 2 on.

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
- **Building takes more than money.** Cost, land-use rules, geology and the
  consent of the people affected all gate construction.
- **Deterministic simulation.** Fixed 30 Hz tick, seeded random streams,
  every player action a command. Keeps bugs reproducible and lockstep
  multiplayer possible.
- **Open to the community.** Content is data, not code in the build, so
  community assets and plugins are first-class from the start.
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
- Traffic engine, first cut: lane and turn network interface, A* routes for
  cars and pedestrians, junctions with signals, stop signs and priority to
  the right, "don't block the box", gridlock detection and recovery, and the
  hybrid engine (every tick in a detail area, events elsewhere), on a demo
  street grid until lanes come from the roads. See
  [design/TRAFFIC.md](design/TRAFFIC.md).
- Building and demolition sites in stages: hoarding, dig, foundations, a
  frame rising storey by storey in scaffolding with a tower or mobile
  crane, envelope and fit-out; demolition takes real time too (strip-out in
  netting, top-down take-down into rubble, clearance). More base assets:
  `core.europe-city` (47 buildings, services, props and trees from across
  Europe) and the site kit `core.europe-construction`. See
  [ASSETS.md](ASSETS.md).
- Utilities, phase 1: electricity and drinking water with ownership from the
  ruleset, drawn lines and cables or mains under roads, capacity and
  blackout checks, pressure from elevation, demand by time and weather, and
  map modes. See "Phase 1 as built" in [networks](design/NETWORKS.md).

## Systems

Detailed designs live in [docs/design](design/): [networks](design/NETWORKS.md), [economy](design/ECONOMY.md), [politics](design/POLITICS.md), [people](design/PEOPLE.md), [land and buildings](design/LAND.md), [underground](design/UNDERGROUND.md), [environment](design/ENVIRONMENT.md), [dams](design/DAMS.md), [player experience](design/PLAYER.md).

Each system below lists what it is, what it needs first (**needs**), and the
pieces that make it up. Names in **bold** are other systems in this list.

### Foundations (cross-cutting)

- **Save and load.** The whole world (map layers, networks, entities,
  economy, politics) in a versioned format. Needed before anything gets long
  to set up by hand; needed by **Modding** (content references) and
  **Multiplayer** (join-in-progress).
- **Scenario editor.** One mode of the game, not a separate tool: free
  terraforming, land-use plan painting, starting conditions, goals. Grows
  with every system that has scenario-time settings.
- **Content definitions.** Every road type, building, vehicle, utility and
  policy is a data definition (ScriptableObject at first, a loadable file
  format later) referenced by id. Prerequisite for **Modding**.
- **Asset dates** (Tiago, 23 November 2026). Every asset carries two dates
  in its metadata: when it became available and when it was discontinued
  (none if it still is). Against the game calendar they decide what can be
  built, bought or grown at a given date: a 1960s start has no LED street
  lamps or battery buses, and a discontinued model stops appearing in new
  construction and new orders, while what is already standing or running
  stays until replaced. Both dates can be overridden under special
  conditions (decided in #83: [ASSETS.md](ASSETS.md) "Overriding dates"). **Needs** **Time
  and calendar** and **Content definitions**; affects **Mod packages**
  (the `asset.toml` keys) and every system that offers assets to choose
  from.
- **Simulation scale and level of detail.** How many agents run at full
  detail, and how far-away parts of a 200 km map are simulated more coarsely.
  Shapes every agent system (see open questions).
- **UI framework.** Toolbars, info panels, overlays (map modes), charts,
  notifications. Grows with every system.
- **Time and calendar.** Default pace: 1 hour of play = 1 simulated day,
  tunable to 1 week or 1 month per hour (decided 19 November 2026). The
  current code runs 1 game day in 24 real minutes and needs changing. Two
  clocks: a movement clock where vehicles and people move at their real
  speeds every tick, and a calendar clock (days, seasons, years) that the
  pace setting stretches, for **Demographics**, **Economy**, **Politics**
  and **Disasters**. Plus game speeds and pause.
- **Game modes and settings.** Sandbox, or a scenario with a starting point
  and objectives; once the objectives are met the player can keep playing
  or stop. Cheats chosen at the start (unlimited money or resources, take a
  municipality without an election, and so on). Achievements, some of which
  unlock assets or features.

### Map and ground

- Done: layer 0, layer 1, streaming, Copernicus import, OSM water.
- **Walls, quays and canals (noted 24 November 2026).** Retaining walls
  that hold a step in the ground instead of a slope; flood walls and levees
  with a crest the flood simulation respects (overtopping, breaches, gates,
  pumps); quays at a depth that sets what can moor; and canals the player
  digs at a chosen width and depth, either navigable (boats by size, locks,
  bridges keeping navigation clearance) or not (drainage, irrigation, mill
  races, storm channels), filling from and flowing into the water network
  (#38). **First version built (28 November 2026):** all four, with
  storm surges and river floods to hold back, gates, overtopping and
  breaches, quays' berth depths with the tide, and canals in pounds with
  locks or weirs and their waterway class; what remains (drawing tools and
  models, roads grading against retaining walls, canals' flow and storm
  water, pumps, floods from the rivers' own flow) is in "Walls, quays and
  canals" in [MAPS.md](MAPS.md).
- **Land-use plan layer** (*Plan local d'urbanisme*). Per-map zones that say
  what may be built where: residential, commercial, industrial by intensity
  and pollution class, agricultural, natural, protected nature reserve.
  Painted in the scenario editor; changed in game only through **Politics**.
  **Needs** the map layer system. Gates **Zoning and buildings**.
- **Subsurface geology.** Strata below layer 0: soil, soft rock, bedrock,
  water table, with depths per cell. Set in the scenario and map editor,
  from real survey data or drawn by hand. **Needs** the map
  layer system. Feeds **Underground**, **Natural resources**, and
  **Disasters** (earthquake, landslide, subsidence).
- **Natural resources.** Deposits at real depths (aggregates, clay, ore, oil,
  gas, groundwater, geothermal heat). Found by survey, extracted by
  industry. **Needs** geology.
- **Environment fields.** Pollution (air, ground, water, noise), land value,
  green cover, as rasters over the map, each at its own resolution (see
  "Map layers at their own resolution" below).
- **Adaptive terrain resolution** (Tiago's idea, 23 November 2026, after
  how H.265 splits a picture into blocks of different sizes). The ground is
  8 m cells today, so embankments, cuttings, kerbs and building plinths are
  blurred over 8 m. A third, sparse **detail layer** would split cells into
  4, 2 or 1 m only where something is built (road edges, kerbs, embankments,
  building pads, retaining walls), as a quadtree, stored in small tiles
  (about 64 m) made on demand; the rest of the map stays at 8 m. A new tile
  starts as the 8 m surface interpolated, so nothing jumps. `HeightAt` reads
  the detail first, so everything that reads the ground (vehicles,
  utilities, the underground view, terraforming costs) gets the finer ground
  unchanged. The terrain renderer's chunk quadtree gains 4, 2 and 1 m
  levels, entered only where detail exists (skirts already hide the cracks
  between levels). Road grading, building pads and the terraform brush
  write at their own scale. Caveats: it adds resolution to edits, not to
  the data (Copernicus GLO-30 is about 30 m); 1 m only within a few metres
  of what needs it, 2 to 4 m around (a fully built 5 by 5 km city at 1 m
  everywhere would be about 100 MB of heights); it changes the save format
  and the simulation reads it, so it must be saved and deterministic (it
  comes only from player actions). Steps, each testable: the layer,
  `HeightAt` and saving; the renderer's finer levels; road grading and
  building pads writing to it; the terraform brush picking its resolution.
  The first step is built (issue #127: `TerrainDetail`, `HeightAt`,
  `Terraformer.GradeDetail`, saved in `core.map` version 2; see "The detail
  layer" in [MAPS.md](MAPS.md)), and so is the terraform brush picking its
  resolution (issue #130: `TerrainDetail.SpacingForBrush`), and the
  renderer's finer levels (issue #128: `TerrainDetailLevels`, chunk levels
  below 0 entered only where there is detail), and road grading and
  building pads writing it at 2 m (issue #129: `Terraformer.GradeRoadBed`,
  `GradePad`, `GradingDetailSpacing`).
  **Needs** the map layer system. Shares its sparse, multi-resolution
  storage with the next item.
- **Map layers at their own resolution** (Tiago's idea, 23 November 2026).
  Layers already choose a coarser cell than the terrain (geology 64 m, the
  land-use plan 16 m, zoning 8 m: `CategoryLayer`'s cell factor, kept in the
  map file). Done (issue #107): the cell factor is a signed power of two, so
  a layer can be finer than the terrain down to 1 m (`LayerGrid`, shared by
  all layers), and a layer whose source says where it has content is
  sparse: it exists only where there is something to hold, in memory, in
  saves and in the map file (see "Cell sizes and sparse layers" in
  [MAPS.md](MAPS.md)). To be added: **number layers**
  beside today's category layers, with values blended between cells, for
  the fields below. Layers that can be worked out from the city are rebuilt
  and never saved; only what players do and what changes slowly is saved.
  Proposed layers:

  | Layer | Kind | Resolution | Stored or worked out | Why |
  | --- | --- | --- | --- | --- |
  | Terrain height | number | 8 m, finer near construction | stored | adaptive terrain, above |
  | Geology (rock and soil) | category | 64 m | stored | survey data is far coarser |
  | Natural resources (aggregates, clay, ore, timber) | number per resource | 32 m | stored, used up by extraction | deposits are large |
  | Groundwater table | number | 64 m | stored sparsely, on the geology grid (exists: `GroundwaterField`, see GEOLOGY.md) | moves slowly, over large areas |
  | Soil fertility | number | 32 m | worked out from geology, slope, water table, climate, land cover and contamination; what farming wore out stored (exists: `SoilFertility`, see design/LAYERS.md) | field-sized |
  | Surface water (sea, rivers, lakes) | category and depth | 8 m | stored | must match the terrain |
  | Land-use plan | category | 16 m | stored (exists) | a planning instrument, drawn broadly |
  | Zoning | category | 8 m | stored (exists) | plots are 10 to 20 m |
  | Districts | category | 16 m | stored (exists) | named areas for statistics and policies, drawn broadly |
  | Protected areas (heritage, nature, flood plain) | category | 16 m | stored | legal boundaries |
  | Height limits (airport cones, protected views) | number | 32 m | stored as its surfaces, the cells worked out (exists: `HeightLimitSet`, issue #119, see design/LAYERS.md) | smooth surfaces |
  | Air pollution | number | 32 m | simulated, carried by the wind | disperses over hundreds of metres |
  | Noise | number | 8 m; 2 m in a strip along roads and rail | worked out from traffic | falls off within metres of a road: the one layer that needs to be finer than 8 m |
  | Ground contamination | number | 16 m | stored, slow to clear | old industry and leaks, plot-sized |
  | Tree cover and green space | number | 8 m | worked out from props and parks | feeds heat and wellbeing |
  | Heat island | number | 32 m | worked out from paving and greenery | a climate-scale effect |
  | Flood depth | number | 8 m | worked out from the flood water (exists: `flood-depth`, issue #123, see design/LAYERS.md) | must match the terrain |
  | Landslide risk | number | 16 m | worked out from slope and geology (exists: `landslide-risk`, issue #124, see design/LAYERS.md) | slope-driven |
  | Fire spread risk | number | 16 m | worked out from density and greenery | block-scale |
  | Land value | number | 8 m | simulated, read per plot | changes between plots, at corners and with frontage |
  | Accessibility (jobs within 30 minutes, by car, transit, walking) | number per mode | 32 m | worked out from the networks | drives land value and demand; expensive, so coarse |
  | Service coverage (schools, health, police, fire) | number per service | 32 m | worked out from distance along the networks | catchments are hundreds of metres |
  | Crime | number | 32 m | simulated | neighbourhood-scale |
  | Wellbeing | per household, not a grid | — | simulated | shown as a map mode, blended from the homes |

  The ones play turns on most are land value, noise, air pollution,
  accessibility and service coverage. **Needs** the map layer system; the
  worked-out layers need the systems they come from (traffic, services,
  props).

### Transport networks

- **Roads, step 2: lanes.** Lanes per road type, lane connections across
  junctions, turning rules, traffic lights and priorities, parking. Parked
  work exists on a local branch.
- **Pathfinding.** A* (or a hierarchical variant for 200 km maps) over a
  multi-modal graph: road lanes, footpaths, bike lanes, transit lines,
  transfers. Built once for cars, extended per mode.
- **Vehicles.** Car agents following lanes, with car-following and lane
  changes. Base for every road vehicle.
- **Pedestrian and cycle networks.** Sidewalks as part of roads, separate
  paths, crossings, bike lanes and tracks.
- **Road public transport.** Bus, trolleybus (needs overhead power from
  **Electricity**), long-distance coach (needs **External connections**),
  tram (shares road space, own rails), taxi. Lines, stops, depots,
  timetables or headways, fares.
- **Lines and depots (noted 24 November 2026).** Every transport line has a
  depot. A line runs from its first stop to its last, through whatever stops
  between, and every one of them must be reachable from the depot by the
  line's vehicles (their kind of road or track, gauge, power, grades), or the
  line cannot be served: refused when made or changed, and suspended with a
  reason when a later edit cuts it off. Every depot has a vehicle limit shared
  by its lines: a depot for 100 vehicles serves, say, 10 lines of 10. The
  limit is in place (`TransportEditor.FreeBays`); the reachability check is
  not (#33).
- **Rail.** Track network (its own graph, gradients and curve radii at 1:1),
  signalling, stations. Commuter rail, light rail, metro (needs
  **Underground**), heavy rail passenger and cargo, high-speed rail.
- **Rolling stock by country (noted 24 November 2026).** One asset pack per
  country (`core.vehicles-<country>`), each with its trains, trams and
  metro, and buses for France and the UK: Portugal, Spain, France, Italy,
  Switzerland, Germany, the United Kingdom, the United States, China and
  Japan. Every train carries its gauge, power, kind of line and size, so the
  route rules decide where it runs (#37). First version in place (Tools/assets/country_vehicles.py,
  docs/ASSETS.md "The rolling stock packs by country"); still to do: a
  1067 mm track gauge preset for Japan and Lisbon's 900 mm trams, wagons
  and freight locomotives by country, and the route rules checking each
  train's voltage against the line's (`power_systems` is read but lanes
  carry only wired or not).
- **Shared structures (noted 24 November 2026).** Bridges and tunnels that
  carry more than one kind of transport: road and rail side by side or on
  two decks (road above, rail below), trams and trolleybuses in tunnels with
  their wires hung from the roof. Today a section is either a road or a
  railway, and the wires know nothing of tunnels (#34). The player can build
  under and over bridges, viaducts and landmark structures as long as the
  clearance between them is kept: refused only where something meets a pier,
  tower, anchorage or the deck, or would come too close beneath it (#35).
- **Sea and inland water.** Ferries, cargo ships, cruise ships, fishing
  boats. Ports, piers, shipping lanes on the OSM water already in the map.
- **Air.** Airports, heliports, flight paths, planes, helicopters, hot-air
  balloons (tourism).
- **External connections.** Where the map's networks meet the outside world
  (highways, rail lines, sea lanes, air routes). Carries **External trade**,
  commuters and tourists.

### Underground

- **Underground view and building.** A separate camera mode and tools for
  everything below the surface: tunnels, cut-and-cover, underground stations,
  car parks, basements, utility galleries.
- **Construction by geology.** Cost and time depend on what is dug through:
  cheap in soft ground, expensive in bedrock, risky under the water table.
  **Needs** geology.
- **Depth as a real dimension.** Every underground object has a 3D position
  and clearance; pipes, tunnels and foundations can conflict.

### Utilities

All are networks with producers, a carrier and consumers, usually
underground. One shared network framework, many utility types.

- **Water supply.** Sources (rivers, lakes, groundwater from **geology**),
  treatment, pipes, pressure.
- **Sewage.** Pipes by gravity (so terrain and depth matter), treatment,
  outflow pollution into **Environment fields**.
- **Electricity.** Plants, high-voltage lines (overhead or buried),
  substations, local distribution. Feeds trolleybus and rail electrification.
- **District heating (steam / hot water).** Plants or waste heat from
  industry and power, insulated pipes, losses with distance.
- **Fibre optics.** Telecom network; affects land value and commercial and
  office demand.
- **Oil and gas pipelines.** From **Natural resources** or
  **External connections** to industry, power plants and homes. Oil
  pipelines first version built 28 November 2026 (#255): crude oil and fuel
  lines between fields, refineries, industry and the map edge; see "Oil
  pipelines" in [ECONOMY.md](ECONOMY.md), with what is not yet done.
- **Rooftop solar (noted 24 November 2026).** High-income households, and
  medium- or low-income ones with a subsidy the city or the state funds, put
  panels on their roofs: less electricity from the grid by day, and no
  heating demand at all (no gas, no district heat, no electric heating).
  Spreads from the 2000s as panels get cheaper (#36). First version built
  28 November 2026: see "Rooftop solar for households" in
  [design/NETWORKS.md](design/NETWORKS.md), with what is not yet done.
- **Solar power plants (noted 24 November 2026).** The player draws the site
  as a polygon; a service building on a road or service road holds the
  transformer that links it to the grid. Rows of panels are laid out from the
  terrain, facing the sun and spaced against shading. Output follows the
  location, the sun and cloud, and the number of panels; cost and upkeep
  scale with the panels, and redrawing the site lays them out again (#42).
  First version built 28 November 2026: see "Solar power plants drawn as a
  site" in [design/NETWORKS.md](design/NETWORKS.md), with what is not yet done.
- **Wind farms, on land and offshore (noted 24 November 2026).** Each turbine
  is placed one by one, offshore models bigger and more powerful than
  onshore ones; each farm has one service building with the
  transformer to the grid, on land even for an offshore farm. Underground
  (or sea-bed) cables link the turbines to it. Output follows the wind at hub
  height, hour by hour (#43). First version built 28 November 2026: see
  "Wind farms, on land and offshore" in [design/NETWORKS.md](design/NETWORKS.md),
  with what is not yet done.
- **Dams and reservoirs (noted 24 November 2026).** One dam tool: the player
  draws the wall across a valley and picks its height; the type (embankment,
  gravity, arch, weir) comes from the site's geology and shape. Purposes are
  parts added to the dam, in any mix: hydropower (run-of-river, storage,
  pumped storage), drinking water, irrigation, flood control. The reservoir
  is a water account (river inflow from its catchment, releases,
  evaporation, a minimum flow downstream) whose level is drawn on the map.
  Flooded land, homes and roads are bought, resettled or moved, through
  politics. Real maps' dams work. See [dams](design/DAMS.md) (#392 to #401).

### People and city life

- **Zoning and buildings.** Player zones what they want inside what the
  **Land-use plan** allows; buildings grow, level up and are abandoned
  according to demand. Plus placed (ploppable) buildings: services, utilities,
  landmarks. Every building at real size, from content definitions.
- **Citizens.** People with a home, a job or school, a household, and daily
  trips. **Needs** zoning and buildings, and pathfinding.
- **Citizen locomotion.** Walking, cycling, personal car, public transport,
  each a real choice per trip by time, cost, comfort and what the household
  owns. Starts with walking and car, adds modes as networks arrive.
- **Demographics.** Birth, ageing, death, households forming and splitting,
  education levels, migration in and out, cultures and income groups.
  **Needs** citizens and a calendar.
- **City services.** Garbage and landfill, police, fire, health, education,
  parks, cemeteries, post. Coverage by real travel time over the networks,
  not by circle radius.

### Economy and trade

- **Local economy.** Hybrid (see Decisions). Firms with inputs, outputs,
  workers and prices;
  households with income and spending; production chains (farming, forestry,
  extraction, manufacturing, commerce, offices, services). **Needs** citizens
  and buildings.
- **City budget.** Taxes, service and utility costs, loans, tariffs and fares.
- **External trade.** Imports and exports through **External connections**,
  with prices set outside the city. Cargo actually moves on the networks.

### Governance

- **Politics.** Citizens hold opinions on policies and projects; groups and
  parties; elections; consent for contested projects (a landfill needs the
  agreement of the people affected, through the political system). Changing
  the **Land-use plan** in game goes through politics.
- **Policies.** City-wide or district rules (speed limits, parking, taxes by
  zone, heavy-traffic bans) that politics can enable and citizens react to.
  *Exist* (issues #318, #319): policies as data (built in and from packages'
  `policies` files), in force city-wide or per district, enacted and
  repealed through politics (decision kind `policy`), felt by residents
  where they hold; the first set drives speed limits, parking charges, time
  limits and permits, property tax by district, heavy-traffic bans and
  low-traffic neighbourhoods. See [POLITICS.md](POLITICS.md#policies).
- **Districts and municipalities.** The player governs one municipality
  (as mayor, or as a regional authority over a small one), with real
  administrative boundaries from OSM where available. Districts are named
  areas inside it for policies and statistics. Neighbouring municipalities
  exist around it. *Districts exist:* a district layer at the land-use
  plan's 16 m cells (`TerrainMap.DistrictCells`, `DistrictLayer`) with
  names and colours (`DistrictSet`, save section `core.districts`), the
  district tool (Planning; `planning.districts`, every change a command),
  the district map mode with the names over the map, and the district
  panel with residents, households, homes, jobs, buildings and area for
  the district picked and the whole municipality, and a table comparing
  districts ([UI.md](UI.md#district-comparison)). Policies by district
  exist ([POLITICS.md](POLITICS.md#policies)). *The municipality boundary exists:* OpenStreetMap
  administrative boundaries for real places (admin_level per country),
  a default one for invented maps, the territory layer
  (`TerrainMap.TerritoryCells`), the Municipality overlay, and planning
  (zoning, land-use plan, districts) only inside it; see
  [MAPS.md](MAPS.md#municipality-boundary-and-territory).
- **Government hierarchy and playable roles** (Tiago, 21 November 2026).
  The tiers of government, their offices, who appoints and dismisses whom
  and what each office may do come from a governance script the ruleset
  names: a generic default, Portugal and France ship with the game, mods add
  others. Every tool and command needs a permission an office grants.
  First version built: see [GOVERNANCE.md](GOVERNANCE.md).

### Hazards

- **Natural disasters.** Floods (river and coastal, using the real water and
  terrain), earthquakes (using **geology**), wildfire, storms, landslides,
  drought, maybe tsunami for coastal maps. Warning, damage, emergency
  response through **City services**, rebuilding.

### Platform

- **Modding.** Community assets (buildings, vehicles, props, road types) and
  plugins (new systems, UI, rules). Content loaded from outside the build;
  a stable, versioned API; a mod manager; sharing. **Needs** content
  definitions and save and load.
- **Multiplayer.** Lockstep over the deterministic command stream. **Needs**
  save and load, and determinism kept everywhere. Late.
- **Performance and scale.** Profiling targets for map size, agent count and
  frame rate, owned per milestone rather than left to the end. Targets and
  benchmarks in [PERFORMANCE.md](PERFORMANCE.md).
- **Art, audio and localisation.** Asset pipeline at 1:1 scale, building
  styles, sound, translations.
- **Asset animations.** Three kinds, all driven by simulation state so they
  stay deterministic and cheap. *Lifecycle* (built): building and
  demolition sites in stages tied to the build and demolition timers.
  *Living* (planned): what an asset does while in use: chimney smoke and
  steam, turning fans and wind turbines, flags, opening doors and roller
  shutters, lit windows by time of day, fountains, swaying trees, cranes at
  ports. *Degradation* (planned): what happens to it: fire (smoke, flames,
  scorch, a burnt-out shell), flood (water line, stains, mud), ageing and
  weathering (dirt, fading, moss, patina) and neglect (boarded windows,
  graffiti, broken glass, a derelict shell). Ageing and neglect are
  drawn from each building's condition (issue #389: grime and fading,
  boarded and dark windows when abandoned); moss, patina, graffiti and
  broken glass are later. Port cranes' booms, trolleys, slews and jibs
  move while ships are worked (issue #390). **Needs** fire service and disasters for fire
  and flood. Design in [ASSETS.md](ASSETS.md), "Asset animations".

### To fix when possible (noted 24 November 2026)

- ~~Traffic: work out vehicle collisions (#11).~~ Done 28 November 2026:
  vehicles never crash (hard following limit, room to appear, junction tails;
  see "Collisions" in [design/TRAFFIC.md](design/TRAFFIC.md)). Crashes as
  incidents remain open.

## Dependencies

```mermaid
flowchart LR
  MAP[Map layers 0/1] --> PLU[Land-use plan layer]
  MAP --> GEO[Subsurface geology]
  GEO --> RES[Natural resources]
  GEO --> UG[Underground]
  ROADS[Roads + lanes] --> PATH[Pathfinding]
  PATH --> CARS[Vehicles]
  PLU --> ZONE[Zoning and buildings]
  ZONE --> CIT[Citizens]
  PATH --> CIT
  CIT --> LOCO[Locomotion: walk, car]
  CIT --> SERV[City services]
  CIT --> ECON[Local economy + budget]
  CIT --> DEMO[Demographics]
  NET[Utility network framework] --> UTIL[Water, sewage, power]
  UG --> NET
  UTIL --> UTIL2[Heating, fibre, oil and gas]
  RES --> UTIL2
  ECON --> TRADE[External trade]
  EXT[External connections] --> TRADE
  LOCO --> PT[Road public transport]
  PT --> RAIL[Rail incl. metro]
  UG --> RAIL
  EXT --> SEA[Sea and air]
  DEMO --> POL[Politics + policies]
  ECON --> POL
  POL -.changes.-> PLU
  SERV --> DIS[Natural disasters]
  GEO --> DIS
  DEF[Content definitions] --> MOD[Modding]
  SAVE[Save and load] --> MOD
  SAVE --> MP[Multiplayer]
```

## Milestones

Build order, each a playable step. Every milestone also extends the
scenario editor, the UI, save and load, and performance targets for what it
adds. Modding and utilities run through every milestone from the start
(decided 19 November 2026): each milestone loads its new content the same
way a mod would, and adds the next utility types.

**M1. Roads that carry traffic** (in progress)
Lanes, junction rules, A* pathfinding, cars driving from A to B, traffic
lights. Basic save and load. Content definitions for road types, loaded from
a content folder outside the build, the same path mods will use. Bridges
and elevated roads with real spans, piers and clearances; roundabouts.

**M2. A town grows, with power and water**
Start menu with sandbox mode and cheats; new game (real place picked on the
map, generated fictional map, or an existing map), load a saved game, load a
scenario. Municipality boundary and the player as mayor. Land-use plan
layer, seeded from OSM land use and editable in the scenario editor.
Zoning with mixed-use buildings and lot sizes, growable buildings at real
size, demand. Construction placed instantly, built over realistic time.
Households (one agent each) with homes and jobs, commuting by walking and
car; rent, household wealth and affordability. Shared utility network
framework with the first two utilities: electricity and drinking water.
Calendar with the 1 hour = 1 day pace setting, and game speeds. First info
panels and overlays. City budget with taxes and upkeep. Lua runtime and the
first ruleset script (taxes, land-use classes), so rules are data from day
one. Generated buildings in a stylised look. Precise placement tools
(props, trees, surface painting) and parking lots and garages. Tutorials
and an advisor. First modding release: community assets (buildings, road
types, props) loaded from a mods folder. *First moment it is a game.*

**M3. Below the surface**
Scenarios with objectives, achievements and unlocks, including services
unlocked by population or another rule the scenario sets. Subsurface
geology layers. Underground view and tools, construction cost by ground
type. Sewage (gravity, depth matters). Groundwater as a water source and
groundwater pollution. Storm drains.

**M4. Services and a living population**
Garbage with recycling, incineration, waste-to-energy and transfer
stations. Police, courts and prisons; fire; health, disease and deathcare;
education; parks and leisure areas, sports venues and events. Coverage by
travel time. Demographics: ageing, households forming and splitting,
education, migration; homelessness and social housing. Environment fields
(pollution, noise, land value). Day and night, with nightlife and leisure
demand. Weather, climate and seasons affecting traffic, energy demand and
growth. Road wear, maintenance and snow clearing. Before and after
comparisons. Photo mode, cinematic and follow-a-citizen cameras.
Neighbouring municipalities simulated coarsely around the player's.

**M5. Getting around**
Pedestrian and cycle networks; mode choice per trip; bike and scooter
sharing. Buses, trolleybuses, trams, taxis. Metro (underground) and
commuter rail. Funiculars, cable cars and street lifts. Multimodal hubs.
External connections by road and rail; coaches. Lane connectors and
junction tweaking tools.

**M6. The local economy and trade**
Firms and production chains, prices, wages; deeper housing market.
Natural resources and extraction; farming, forestry and vegetation that
grows. Tourism: hotels, attractions, tourists as agents, seasonal peaks.
Cargo on roads and rail. External trade, including trading power and water
with neighbours. Heavy rail cargo. District heating, fibre and mobile
coverage. Renewables driven by wind and sun; energy storage.

**M7. Politics**
Opinions, groups, local elections. A citizen news and opinion feed. Consent
for contested projects. Policies and districts. Changing the land-use plan
through politics. Relations with neighbouring municipalities and the
region; growing the municipality by annexation or merger.

**M8. Sea, air and the remaining networks**
Ports, ferries, cargo and cruise ships, fishing. Airports, planes,
helicopters, balloons, airships. Monorail. High-speed rail. Oil and gas
pipelines.

**M9. Natural disasters**
Floods, earthquakes, wildfires, tsunamis, storms and thunderstorms,
tornadoes, epidemics, volcanic eruptions, landslides, drought, meteor
strikes (see [environment](design/ENVIRONMENT.md) for the full list). Flood
defences. Warning systems, emergency shelters and evacuation, emergency
response, rebuilding. God mode triggers any disaster by hand, including
unrealistic ones such as a giant-monster attack. Built: the seeded
scheduler at the new game's frequency and the trigger
([disasters](design/DISASTERS.md), issues #342 and #343).

**M10. Plugins**
Assets are moddable from M2; this milestone opens code: a documented,
versioned plugin API in Lua (and C# for trusted plugins) for rules, events,
tools and UI, a mod manager, and sharing. A separate, lightweight asset
editor tool (outside the game) for making and packaging assets.
Built: package signing, with trusted keys and signature badges on the
Content page (#361, "Signing" in [MODDING.md](MODDING.md)); trusted C#
plugins, loaded only when signed by a trusted key and allowed by the player
for that exact code (#368, "Trusted C# plugins" in [MODDING.md](MODDING.md)).

**M11. Multiplayer**
Lockstep over the command stream, desync detection, join-in-progress.
Two ways to play: each human or AI governs its own municipality, or
co-op, where several humans share the government of one municipality in
different roles (mayor, treasurer, transport manager, ...).

Built: the network transport and lockstep sessions, serverless (mesh, the
default) or with a server (star), with joins in progress, drops and hash
exchange; not yet wired into the game loop (#371, [MULTIPLAYER.md](MULTIPLAYER.md)).

## Decisions

From Tiago, 19 November 2026.

- **Population is 1:1, simulated per household.** Every resident counts at
  real numbers; the simulation runs one agent per household, with the
  people in it as data. Finer detail (one agent per person) only if needed
  later.
- **Three ways to start a game**, from a start menu: a real place picked on
  the map and generated from real data, a fictional generated map, or an
  existing map. The same menu loads saved games and scenarios.
- **The player is local government.** The mayor of a municipality, or a
  regional authority over a small one. Never central government: national
  rules, taxes and big infrastructure are given, not chosen.
- **Modding and utilities from the beginning,** phased in scope: assets
  first (M2), plugins later (M10); electricity and drinking water first
  (M2), the other utilities later.
- **Map grid is 8 m by default,** tunable per map.
- **Starting from a real place brings land and water only.** Importing the
  existing city (OSM roads and buildings, and the census population in
  them) is a separate option on the new-game screen, off by default, mainly
  for building scenarios (#151).
- **Neighbouring municipalities can belong to other players** in
  multiplayer, each the mayor of their own municipality.
- **Losing an election is not game over.** The municipality keeps running
  under an AI mayor or another player; the player stays in the game as a
  political actor, can influence public opinion and decisions, and can be
  re-elected.
- **Sandbox or scenarios.** Scenarios have a starting point and
  objectives; after meeting them the player can continue or stop.
  Completing a scenario can unlock achievements, such as an asset or a
  feature.
- **Cheats are a starting option:** unlimited money and resources, taking
  over a municipality without an election, and similar. Cheats and mods
  turn off some kinds of achievements, not all.
- **The land-use plan is inspired by the French PLU,** with a simpler,
  game-friendly set of zone types rather than the legal categories.
- **Disasters are a setting:** off, on with tunable frequency rates, or
  triggered by hand as a cheat ("god mode").
- **The economy is a hybrid.** Inside a governed municipality every firm and
  household is an agent with its own stock, prices, wages and trips, and
  goods physically move on the networks. Neighbouring municipalities and
  the outside world run as summed markets per district, trading with it
  through real road, rail, sea and air connections. A neighbour switches to
  full detail when a human player or an AI mayor governs it.
- **Politics follows real rules.** Elections on a fixed term (4 years for
  Portuguese local elections, per country or scenario), and local
  referendums for contested projects. Only cheats override them.
- **Construction takes time, as long as the player chooses** (changed after
  the playability review, issue #633). The rulesets keep realistic times; a
  game builds at Realistic, Brisk (a fifth) or Fast (a fiftieth, the new
  game's default), changed from the pause menu; older saves stay Realistic.
  The instant-construction cheat is still a cheat. The pace does not speed
  up on its own; the player picks the pace setting.
- **Target hardware is a modern gaming PC.** Optimisations or compromises
  can come later as complexity grows.
- **Mods are single-file packages with metadata,** like Linux packages: one
  self-contained archive per mod or asset, with an id, a version,
  dependencies, compatible game versions and conflicts. Sharing is
  self-hosted: repository indexes are plain files on any https host, the
  game's own on the project's Forgejo (#362, "Repositories" in
  [MODDING.md](MODDING.md)). See "Mod packages" below.
- **Buildings are generated first.** Growable buildings come from
  footprint, height and style rules (OSM footprints when importing a real
  city); hand-made landmarks come later, along with community assets.
- **Stylised look for now,** true to scale: clean colours, simple
  materials.
- **Rules are scripts.** Country and local rules (election terms, taxes,
  land-use classes, building codes) are Lua rulesets, loaded by the player
  or imposed by a scenario. The game ships a default ruleset.
- **Geology is set in the scenario and map editor,** fetched from real data
  where available or drawn by the user.
- **glTF is the 3D model format** for community assets.
- **Outside governed municipalities, traffic is summed** the same way as
  the economy, and becomes full agents when someone governs there.
- **Trips at fast paces are sampled.** Households plan their day on the
  calendar clock; at faster paces only a sample of trips is driven as
  visible agents and scaled up for statistics. At the default pace every
  trip is driven. One trip in 1, 7 or 30 by pace (a day, a week, a month an
  hour); each sampled trip carries that number as its weight, every
  statistic of trips (trips, travel time, mode share, ridership, fares, and
  tolls once traffic drives people's trips) adds the weight, and what agents
  do (congestion, loads, a household's commute) stays as simulated. See
  [PEOPLE.md](PEOPLE.md#sampling-and-statistics).
- **Each achievement declares what it allows.** Some allow cheats or mods
  outside their area; some allow no mods at all, not even asset mods,
  beyond the content shipped with the game.
- **English first, Portuguese next;** translations are community files.
- **Metric by default, imperial as a display option.** The simulation is
  always metric.
- **Traffic side is a setting per mode.** Defaults: road vehicles drive on
  the right; heavy rail runs on the left track; light rail, trams and metro
  run on the right track. Lanes, junctions, stations and signals must all
  respect it from M1 on.
- **No buying map tiles.** The municipality grows only by annexation or
  merger through politics.
- **Unlocks are a scenario rule.** A scenario can unlock services by
  population or another rule; sandbox has everything available.
- **Construction is placed instantly and built over time.** Placing starts
  a construction site; the result is usable when the realistic build time
  ends. Buildings grow by redevelopment, not instant upgrades.
- **Any disaster can be triggered in god mode,** including very improbable
  ones such as meteors. Unrealistic disasters (a giant-monster attack) exist
  in god mode only.
- **The asset editor is a separate, lightweight tool,** not part of the
  game.
- **Gap review against the genre (19 November 2026):** day and night,
  weather and seasons, tourism, leisure and events, housing market, mixed
  use, deathcare and justice, citizen feed, 1:1 bridges, road maintenance,
  funiculars and cable cars, waste types, storm drains, mobile coverage,
  shelters, farming and forestry, photo mode, precise placement tools and
  tutorials were added to the milestones above.
- **Multiplayer sessions are live, with AI cover.** Players play at the
  same time on a pace the host controls; a player who drops out has their
  municipality run by AI until they return.
- **Neighbours compete and co-operate through the normal systems:**
  competing for firms and residents, agreeing shared services and
  projects, exactly as with AI neighbours. No special multiplayer rules.
- **Co-op mode: shared government of one municipality** (Tiago, 21
  November 2026). Besides each player governing their own municipality,
  several humans can share one: for example player 1 is mayor, player 2
  is treasurer, player 3 runs public transport. Each role has its own
  powers; roles nobody takes are run by AI. Both modes can mix in one game
  (a co-op municipality next to a rival human or an AI one). See
  [politics](design/POLITICS.md).
- **The project will be public,** with no fixed milestone gate for when.
  Contributions are very welcome: a contribution guide, a code of conduct,
  and the design files as the reference for decisions.
- **God mode can act as central government.** Build,
  destroy, buy and sell national assets and services (motorways, national
  roads, heavy and high-speed rail, the high-voltage grid and national power
  plants, ports, airports, state-run health, police and other services),
  outside the normal political process.
- **Only scenarios can be lost.** Bankruptcy is not automatic: the player
  accepts it, or the municipality declares it through politics. After
  bankruptcy a scenario switches to sandbox mode and play continues.
- **Who runs each municipality is the player's choice.** The host of a game
  decides which municipality they play, which go to other human players and
  which are run by AI mayors. In single player the other municipalities are
  AI-run or left static.
- **Time pace is a setting.** 1 hour of play = 1 simulated day, 1 week or 1
  month; the default is a month (issue #634, 29 November 2026; before that a
  day).
- **Plugins are written in Lua,** with C# allowed for trusted plugins. See
  "Plugin scripting" below.
- **OSM land use seeds the land-use plan** by default when a real place is
  generated.

## Plugin scripting

Decided 19 November 2026: Lua for plugins, C# for trusted plugins.

**Recommendation: Lua 5.2 run by [Lua-CSharp](https://github.com/nuskey8/Lua-CSharp)**
(MIT), behind a thin binding layer of our own so the interpreter can be
swapped later.

Why Lua: small, easy to learn, the most common modding language in games,
and easy to sandbox: a script only sees the functions we hand it.

Why Lua-CSharp over the other ways to run Lua in Unity:

| Option | For | Against |
| --- | --- | --- |
| **Lua-CSharp** | Pure C#, so one build for Windows, Linux and macOS with no native libraries; works under IL2CPP; sandboxing built in; fast for an interpreter; MIT; actively maintained | Lua 5.2 (numbers are doubles, no integers); not every standard library function |
| MoonSharp | Pure C#, mature, used in shipped games | Largely unmaintained for years; slower |
| NLua / KeraLua (real Lua 5.4) | Fastest; real integers | Native library per platform and CPU; harder to sandbox; a crash in a mod can take the game down |
| Luau (Roblox's Lua) | Built for sandboxing untrusted code; gradual types | Native library per platform; Unity bindings are young (0.1.x) |
| JavaScript (Jint) or WebAssembly | Many languages (Wasm) | Heavier, less familiar to game modders |

If Lua-CSharp turns out too slow, Luau is the upgrade path: same language
family, stronger sandbox. Plugin authors would barely notice.

Rules that keep plugins safe and the simulation deterministic:

- Lua never runs inside Burst jobs or the hot simulation loops. Traffic,
  pathfinding and other per-agent work stay in C# and DOTS. Lua handles
  rules, events, policies, tools and UI.
- Scripts run on the main thread at fixed points in the tick, in a fixed
  mod order. They read the world through a plugin API and change it only by
  issuing commands, like the player.
- No `os`, `io`, file or network access. `math.random` is replaced by the
  game's seeded random streams. No wall-clock time.
- Values that cross into the simulation are converted to the simulation's
  own types at the boundary, so double rounding in scripts cannot desync
  multiplayer.
- C# plugins are allowed for heavy new systems (for example a new DOTS
  system). They are unsandboxed, so the mod manager marks them clearly and
  multiplayer requires every player to have the same ones.

## Mod packages

Proposal, following the decision above. Each mod is one file, for example
`metro-pack-1.2.0.osmod`: a zip archive with a manifest at its root.

```toml
id = "tiago.lisbon-metro-stations"   # unique, reverse-name style
name = "Lisbon metro stations"
version = "1.2.0"                     # semantic versioning
game = ">=0.4, <0.6"                  # compatible game versions
api = "1"                             # plugin API version, if it has scripts
kind = ["assets", "lua"]              # assets, lua, csharp
# Achievements declare which mod kinds they allow, not the mod.

[dependencies]
"core.rail" = ">=1.0"
"someone.station-props" = "^2.1"

[conflicts]
"other.metro-overhaul" = "*"
```

- The game resolves dependencies and load order like a package manager and
  refuses a set it cannot satisfy, saying why.
- Saves record the exact mods and versions they use, so a save opens with
  what it needs or says what is missing. Multiplayer requires the same set.
- The game's own content ships as packages in the same format (`core.*`),
  so the base game is the first mod.
- Packages can be signed; the mod manager shows unsigned and C# packages
  clearly.
- A repository index (a plain file listing packages and versions) makes a
  self-hosted server simple, and other hosts can be added later. Built
  (#362): `index.json` on any https host, browsed, installed and updated
  from the Content page.

## Borrowing from A/B Street

Tiago asked (19 November 2026) to bring in the mechanics of
[A/B Street](https://github.com/a-b-street), where the license allows.

**License.** `abstreet` and `osm2streets` are Apache-2.0 (checked 19
November 2026). Apache-2.0 is compatible with an MIT project: we may study,
port and include their code, as long as ported files keep the Apache-2.0
notice, say they were changed, and we ship their NOTICE text and a credit.
OpenSkylines' own code stays MIT. Their code is Rust, so in practice we port
algorithms to C#; the map data they use is OpenStreetMap (ODbL), which we
already handle.

What we adopt, and where it lands:

| A/B Street mechanic | What it gives us | Milestone |
| --- | --- | --- |
| Lane model and turn movements | Lanes by type (driving, bus, bike, parking, sidewalk, shoulder), allowed movements per junction, conflicting movements | M1 |
| Intersection geometry (osm2streets) | Junction shapes computed from the real widths of the roads that meet | M1 |
| Intersection control | Uncontrolled, stop signs, traffic signals with stages and timing, editable | M1 |
| Gridlock handling | Don't block the box, deadlock detection and recovery | M1 |
| Lane editing | Change the lanes of an existing road (add a bus or bike lane, remove parking) without rebuilding it | M2 |
| OSM street import (osm2streets) | Real roads at lane level from OSM tags: lane counts, widths, turn lanes, sidewalks, bike lanes, parking | M2 (the "import existing city" option) |
| Trip-based demand | Every household has a daily schedule of trips, from census data on real maps | M2 |
| Parking | On- and off-street parking, cars searching for a space | M2 |
| Pedestrians and cyclists | Sidewalks, crossings, crowds, bike lanes | M5 |
| Buses from real data | Lines and stops from OSM or GTFS | M5 |
| Before and after comparison | Run the same day with and without a change and compare trip times | M4 (overlays and data tools); first version in the statistics window, see [UI.md](UI.md#before-and-after) |
| Low-traffic neighbourhoods, 15-minute analysis | Modal filters as a policy; walkability as an overlay | M4 overlays, M7 policies |

Not adopted as is: A/B Street's discrete-event traffic engine (agents jump
from event to event instead of moving every tick). See the open question
below.

## Open design questions

Answers move to Decisions as they are made.

### Simulation and time
- Traffic engine: keep moving visible agents every tick (our 30 Hz DOTS
  design, smooth to watch), or adopt A/B Street's discrete-event engine
  (much cheaper for whole cities), or tick for watched areas and events
  elsewhere? Tiago leans towards the mix (19 November 2026) and will settle
  it during development; until then, keep the lane and turn model separate
  from the movement code. The engine is built for the mix
  (see [design/TRAFFIC.md](design/TRAFFIC.md)): both modes share queues,
  reservations and junction rules, and the detail area is set by a command.

### Systems
- The exact list of achievements and what each allows (with M3).
- ~~Asset dates: the special conditions under which an asset's available and
  discontinued dates are overridden, and who may override them.~~ Decided
  (#83): a policy (always/never), the "every asset at any date" cheat, the
  scenario, a mod, an achievement (grants only), deciding in that order;
  see [ASSETS.md](ASSETS.md) "Overriding dates".

### Platform
- Where are mods shared: self-hosted (likely), Steam Workshop, mod.io?
