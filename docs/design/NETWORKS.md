# Networks design

Detailed design for transport and utility networks, built up from Tiago's
answers. The roadmap ([ROADMAP.md](../ROADMAP.md)) says when each piece is
built; this file says how it should work. Decisions are dated; open points
are marked **Open**.

## Roads

### Building roads (decided 19 November 2026)

- **Ready-made road presets that are composable.** The player picks a
  preset (local two-way street, avenue, rural road, motorway, ...) and can
  change its cross-section: side parking or bike lanes instead, full width
  or narrow, with or without sidewalks, with a median or trees. A road is a
  list of lanes and strips across its width, each with a type and a width
  in metres, as in A/B Street's lane model.
- Presets are content definitions, so mods add new ones.
- The same cross-section editor changes an existing road in place (lane
  editing), with no need to demolish it.
- Placing a road is instant; it becomes a construction site and opens when
  its realistic build time ends.

### Surfaces (decided 19 November 2026)

- Each carriageway, sidewalk and strip has a surface: asphalt, concrete,
  cobblestone (setts), Portuguese pavement (calçada) for sidewalks, gravel,
  dirt. Surface affects speed, grip in rain, noise, wear rate, build and
  upkeep cost, and the look. It is part of the composable cross-section.

### Roadworks (decided 19 November 2026)

- Building, rebuilding, resurfacing or changing a road closes lanes for the
  realistic duration of the works, and traffic detours.
- Works can be phased (for example half the carriageway at a time) to keep
  the road partly open, at higher cost and longer duration.

### Engineering limits (decided 19 November 2026)

- Roads follow real design rules per road class: maximum grade, minimum
  curve radius for the design speed, vertical clearance under structures,
  lane and shoulder widths. The values come from the ruleset script.
- When terrain gets in the way, the answer is grading the ground (layer 1,
  paid terraforming), a bridge, or a tunnel, not breaking the rule.
- Cheats or mods can bypass the limits.

### Who builds what (decided 19 November 2026)

- The player (local government) builds and maintains local and municipal
  roads.
- Motorways and national roads belong to the state. The player cannot
  build them directly; they can lobby for them, co-fund them, or object to
  them through politics. The state builds them on its own timeline.
- Which road classes belong to which level of government is set by the
  ruleset script.

### Traffic rules (decided 19 November 2026)

- Priority rules (priority to the right, roundabout priority), turning on
  red, speed limits per road class, and similar rules come from the
  ruleset script. The default ruleset follows Portugal.
- Traffic side is a setting per mode: road vehicles on the right by
  default.

### From A/B Street

Lane types and turn movements, intersection geometry from real road
widths, intersection control (uncontrolled, stop, signals with stages),
and gridlock handling. See "Borrowing from A/B Street" in the roadmap.

## Rail

### Ownership (decided 19 November 2026)

- Heavy rail (national, regional, high-speed and freight lines) belongs to
  the state, like motorways: lobby, co-fund, object.
- Metro, tram and light rail are local or metropolitan. The metropolitan
  transport authority is a separate actor the player negotiates with.
- The split is set by the ruleset script.

### Realism (decided 19 November 2026)

- Real track gauges (for example Iberian broad gauge 1 668 mm, standard
  gauge 1 435 mm, metre gauge): a train runs only on track of its gauge.
  Dual-gauge track and gauge changers are possible structures.
- Electrification types (for example 25 kV AC overhead, 1.5 kV DC overhead,
  third rail) or none: electric trains need matching electrification;
  diesel trains run anywhere.
- Signalling as fixed blocks at first; moving block (CBTC) later for metros.
- Traffic side: heavy rail runs on the left track by default; light rail,
  trams and metro on the right.

### Track presets (21 November 2026)

- Railways are laid from presets, like roads: every kind (light rail,
  metro, commuter, main line, high speed) with single, double, triple or
  quadruple track, unelectrified, with overhead wire or with third rail,
  in each power system and each gauge. Code: `Core/Rail` (`RailPresets`,
  `RailCrossSection`, `RailRules`, `RailPresetChoice`); ids such as
  `core.rail.heavy-double-overhead-25kv-50hz-iberian`.
- Layout: two tracks run one each way; three put a reversible track in the
  middle; four are paired by direction, slow tracks outside and fast inside,
  with an interspace for masts between the pairs when wired. Overhead wire
  widens the cess for masts and raises the clearance bridges must leave.
  Third rail fences the line, forbids level crossings and caps speed at
  160 km/h (no third-rail high speed).
- Gauge is a preset choice. Standard gauge (1 435 mm) for most of Europe;
  the Portugal ruleset builds main and suburban lines to Iberian gauge
  (1 668 mm) and high speed to standard, as Spain does. Dual gauge (a
  third running rail) is offered for the pairs a ruleset allows, at 150 %
  more track cost and at most 160 km/h.
- Metre gauge (1 000 mm) is a preset too, for light rail, commuter and
  main lines (not metro or high speed): narrow lines, usually not
  electrified, such as Portugal's only one, the Linha do Vouga. Narrow
  gauge runs at 100 km/h at most and may curve down to 60 m.
- The power system is a preset choice too, because every network differs:
  25 kV 50 Hz, 15 kV 16.7 Hz, 3 kV DC, 1.5 kV DC, 750 V DC. The ruleset
  lists the systems offered per kind, its country's first.
- Curves follow speed: R = 11.8 V² / (cant + cant deficiency), never below
  the kind's absolute minimum. Grades are per kind (1.25 % for mixed-traffic
  main lines, 3.5 % for high speed, 6 % for light rail).
- Real maps: `OsmRail.Section` turns an OpenStreetMap railway way's tags
  (`railway`, `usage`, `highspeed`, `railway:traffic_mode`, `tracks`,
  `electrified`, `voltage`, `frequency`, `gauge`, `maxspeed`) into a
  section, so imported lines keep their real gauge and power.
- Still to come: the rail network itself (segments, junctions, switches,
  stations, signals), the rail tool with a pictogram picker for these
  axes, and trains running on it.

## Public transport

### Operators (decided 19 November 2026)

- Lines run by a municipal operator by default.
- The player can also hand lines or networks to private operators under
  contract (concessions): service targets, subsidies or fees, penalties
  for missing targets, contract length.
- Metro and heavy rail operators belong to the metropolitan authority or
  the state (see Rail ownership).

### Service (decided 19 November 2026)

- The player sets service on a line in whichever way suits it: by
  frequency ("every 8 minutes"), by timetable (departure times), or by the
  number of vehicles running. The game derives the others from the one
  chosen, using real running times.
- Service can differ by time of day and day of week.

### Fares (decided 19 November 2026)

- The metropolitan authority sets the integrated pass and fare zones (as
  Lisbon's Navegante). The player sets local fares, discounts and
  subsidies within what the ruleset allows.

### Fleet and depots (decided 19 November 2026)

- Vehicles are bought one by one from content definitions: real capacity,
  price, running cost, fuel or power type (diesel, electric, battery,
  hydrogen, overhead wire).
- Vehicles age, need maintenance at depots, and break down more when
  neglected. Old vehicles can be sold or scrapped.
- Every vehicle asset carries these figures (docs/ASSETS.md "Vehicles",
  built 21 November 2026): seats and standing places, doors and boarding
  time, acceleration and service/emergency braking, mass and axles, primary
  and secondary energy source with how they combine (single, series,
  parallel, dual-mode) and consumption and range on each, tailpipe
  emissions and noise, price, depreciation curve and residual value,
  maintenance per km and per year growing with age, mean distance between
  failures, wear with age and distance, and service life in years or km.
  The same fields serve rail, water and air vehicles.
- Depots are real buildings sized to the fleet they hold; lines need a
  depot within reach.

## Utilities

Electricity and drinking water come first (M2); the others follow the same
framework.

### Ownership (decided 19 November 2026)

- Follows real roles, set by the ruleset. Portugal default: the
  high-voltage transmission grid and most generation are national, and
  reach the map as outside supply at connection points (substations,
  bulk water mains). Local distribution is municipal, run directly or
  handed to a concessionaire. The player can build municipal generation
  (solar, waste-to-energy, small hydro) and municipal water sources.

### Drawing networks (decided 19 November 2026)

- The player draws major lines: trunk water mains, medium- and
  high-voltage lines, substations, treatment plants, reservoirs, pumping
  stations.
- Local, lower-capacity lines can be drawn too, or follow a road or track
  as **modules of its cross-section**: a regular road can be upgraded to
  "regular road with water main" or "with power cables", the same way it
  gets a bike lane. Modules are placed underground at real depths beside
  each other under the road, so they share the road's construction and
  roadworks.
- The road cross-section model therefore includes underground modules
  from M1 on, even before utilities exist.

### Physics (decided 19 November 2026)

- Water pressure comes from real elevation: high ground needs pumps or
  high reservoirs; pipes have capacity by diameter.
- Power lines and transformers have real capacity; overloads trip and
  cause blackouts in the area they serve.
- Kept simple: capacity and pressure checks over the network graph, not a
  full electrical or hydraulic solver.

### Demand (decided 19 November 2026)

- Use varies by time of day, day of week, season and weather (heat waves
  raise water and cooling demand, cold raises power and heating demand).
- Outages lower citizens' happiness and stop or slow businesses; long
  outages make people and firms leave.

### Phase 1 as built (electricity and drinking water, 19 November 2026)

Code: `Core/Utilities` (model, pure C#), `Simulation/Utilities` (system and
edits), `Commands/UtilityCommands.cs`, `Presentation/Utilities` (tool and
views), `UI/Hud/UtilityHud.cs` and `UI/Console/UtilityConsole.cs`.

- **Ownership from the ruleset.** The ruleset's `networks` table (see
  [RULESETS.md](../RULESETS.md)) names the owner of each part: `power`
  `generation`, `transmission`, `high`, `medium`, `low`; `water` `sources`,
  `bulk`, `distribution`. The player builds parts the municipality (alone,
  shared or with neighbours) owns; state and private parts reach the map as
  outside supply at connection points the player requests. Whoever owns
  them, the municipality may build its own generation (solar, waste to
  energy, small hydro) and water sources (wells). Transformer kiosks belong
  with low voltage, and service reservoirs, towers and booster pumps with
  street mains, as in Portugal. Each municipal layer is run directly or
  handed to a concessionaire (`utility operator`); building costs go to the
  city's budget (`construction:utilities`, refused when it cannot afford
  them), or to the concessionaire. A scenario can lock `utility.electricity`
  and `utility.water`. `power_supplied` and `water_supplied` are statistics
  rulesets can read.
- **Drawn networks and road modules.** Lines run between points (poles,
  joints, facility sides); a point at a road junction joins the road's
  underground modules there. Modules come from the road cross-section
  (`SegmentUndergroundModule` on road segments, written by roads; the
  utilities only read them), and buildings connect to the nearest 400 V
  line or service main (300 mm and below) within 80 m.
- **Electricity.** Max flow over lines and transformers with their real
  ratings. Overloaded links (the saturated cut nearest the supply, when the
  area beyond still lacks power) trip and darken what they fed. When supply
  itself is short, consumers are shed in a rota that moves every two hours,
  lowest priority first.
- **Water.** Sources: bulk connections, river intake works (output follows
  the river's seasonal flow), wells, desalination on the coast; plants and
  pumps need electricity. Water is routed within pipe capacities (1.5 m/s
  design velocity); service reservoirs and towers cover peaks from storage
  and refill from spare supply. Pressure is the hydraulic head (source,
  tank level or pump outlet, less Hazen-Williams friction) minus the ground:
  high ground needs a pump or a high tank. Buildings need 100 kPa plus 40
  kPa per floor (DR 23/95) and take at most 600 kPa.
- **Demand.** Per household or job, by hour, weekday or weekend, with more
  power below 15 °C and more cooling and water above 24 °C. Temperature and cloud come
  from the sky's weather (`WeatherNow`), with heating and cooling starting
  at the same temperatures as `WeatherEffects`; solar farms follow the real
  sun and cloud. Without the weather (tests) a seeded stand-in climate is
  used (`StandInClimate`).
- **When it runs.** Every 10 calendar minutes and right after any change to
  utilities, roads or consumers. Results go to each consumer's
  `UtilityService` (with when an outage began, for happiness and moving
  out later) and to `UtilityStatus` for the overlays and console.

Simplifications to revisit: treatment is part of each source; pressure uses
the highest head that reaches a node rather than a solved network; a
building joins the nearer end of the line it connects to.

### Phase 2 as built (sewage, storm drains, groundwater, 21 November 2026)

Code: `Core/Utilities/DrainageSolver.cs` and `Groundwater.cs` (pure C#,
tested in `DrainageModelTests`), `Simulation/Utilities/UtilitySystem.Drainage.cs`,
`GroundwaterSession.cs` and `GroundwaterSaveSection.cs`; the tool, map modes,
menus and console share the electricity and water code.

- **Ownership.** Three more layers, from the ruleset's `sewage` network:
  `collection` (street sewers and lift stations), `treatment` (works and
  interceptors of 800 mm and up, "saneamento em alta") and `storm` (storm
  drains, outfalls, basins). Where the state or a regional company owns
  treatment, the player asks for a connection to its interceptor
  (`sewage.connection`, 300 L/s), as with bulk water. A scenario locks all
  three with `utility.sewage`. `sewage_collected` and `sewage_treated` are
  statistics rulesets can read.
- **Sewers by gravity.** Sewers (200 to 1000 mm) and storm drains (300 to
  1500 mm) are drawn like mains or laid under roads as modules (sewer under
  the carriageway's centre 2.5 m down, storm drain beside it 1.6 m down).
  Each runs full at its Manning capacity (n = 0.013): the 1 % figure in the
  catalogue times the square root of its real fall, up to four times. A
  pipe on level or slightly rising ground is laid at its least fall (1 in D)
  and goes deeper towards its lower end, at most 3 m more than usual;
  beyond that the sewage cannot get there without a lift station (100 L/s
  over 15 m, needs power). Buildings connect to the nearest sewer within
  80 m; their house drains always fall into it.
- **Wastewater** is 80 % of the water each building got. It is routed as a
  maximum flow to treatment works (50 or 400 L/s, by a river, lake or the
  sea, need power) and interceptor connections. Works that are full or
  without power spill the rest untreated (a storm overflow, counted for the
  environment). What cannot get away backs up: the building's sewage
  service is `BackedUp`, or `NoOutlet` when its sewers lead nowhere
  downhill, and the time it began is kept for happiness later.
- **Rain.** Runoff (from the sky's weather: rain and melt on wet ground)
  falls on every road (its length times its width) and every roof (floor
  area over floors). It goes into the storm drain under the road or within
  reach of the building; where there is none, into the sewer (a combined
  system, which then fills the works and overflows in heavy rain); where
  there is neither, a street floods above 5 mm/h and a building above
  15 mm/h. Storm drains end at outfalls (by water, no limit but the pipe)
  and retention basins (20 000 m³, take up to 2 m³/s, empty at 150 L/s);
  storm pumps lift where the ground rises. Flooded streets and buildings
  show in the storm drain map mode, for traffic and damage later.
- **Groundwater.** A 500 m grid over the map keeps the water table and its
  pollution. The natural table, recharge and well yields come from the
  geology (docs/GEOLOGY.md; a stand-in without it). Rain on unsealed
  ground recharges (specific yield 15 %); wells and well fields
  (`water.wellfield`, 4 boreholes, 60 L/s) lower the table in their cell,
  and the drawdown spreads to neighbours over weeks and recovers over
  months. A well gives its rating, or the geology's yield if less, less as
  the table falls towards its pump, nothing below it. Sewage soaks in from
  buildings with no sewer (a cesspit, all of it) or backing up (half);
  pollution is the share of wastewater in the cell's water (1.25 million
  m³), spreads slowly and halves every two years. Wells give less above
  0.2 % and close at 1 %. Saved with the game; the natural table is read
  from the geology again on load.

Simplifications to revisit: each pipe's depth is judged on its own, so a
long chain of level pipes never gets deeper; rising mains are lift
stations straight to their outlet; basins empty at a fixed rate to
nowhere in particular; pollution into rivers and the sea is only counted.
Repainting the geology in the scenario editor (`PaintGeologyCommand`)
calls `GroundwaterSession.GeologyChanged()` to re-read the natural table.

### Floods and sewage reaching traffic and people (21 November 2026)

Code: `Core/Utilities/StreetFlooding.cs` and `Sanitation.cs` (pure C#,
tested in `FloodingModelTests`), `Simulation/Utilities/StreetWater.cs`
and `SanitationSaveSection.cs`, water on lanes in `TrafficNetwork`
(`SetWater`, `IsFloodedFor`, `SpeedLimitOf(lane, mode)`); Unity tests in
`FloodingSystemTests`. Console: `flood`, `sanitation`.

- **Water on the streets.** Every solve, the rain a street's drains (or,
  with none, its gutters at 5 mm/h) could not take stands on it. Flat
  streets (grade under 1 %) gather 2.5 times that from the land around
  them, steep ones (over 4 %) keep 30 %; at most 80 cm. With no excess
  the water goes down 40 mm/h where drains have room, 6 mm/h where there
  are none. A street counts as flooded from 2 cm (the storm map mode and
  the "Streets flooding" notice). Depths are saved.
- **Traffic.** From 2 cm everyone slows: cars to 30 km/h, then 20 km/h
  past 10 cm and 10 km/h past 15 cm; buses 20 then 8 km/h; bicycles and
  pedestrians to a walk. A street closes to cars at 30 cm (a car floats),
  bicycles at 15 cm, pedestrians at 25 cm and buses at 45 cm; lorries
  count as cars for now. The pathfinder never routes into a closed lane.
  An agent already on its way finds out at the end of its lane, before
  asking for the next turn: it reroutes from there (`FloodReroutes`), or
  gives the trip up when no way is left (`FloodRemovals`). Turns inside
  junctions stay dry. A "Streets closed by floods" notice comes and goes.
- **Sanitation field.** Cells of 64 m keep five levels (0 to 1000):
  sewage backing up or with no outlet (share of the homes and jobs in the
  cell), cesspits (wastewater soaking in; 100 L/s in a cell is the worst,
  about 35 unsewered homes), untreated spills (share a works spills,
  felt 400 m round it), floods (water on the street, 30 cm the worst, or
  the share of buildings with rain getting in) and dirty wells (buildings
  off the mains, which drink from their own well, on groundwater past the
  0.2 % limit). Levels rise within hours (cesspits and wells over a week)
  and fade over days to a month: people remember a flood. Saved.
- **What it costs.** Households read it once a month through
  `CityMarkets.Hazards`: at the worst level, backed-up sewage takes 30
  quality-of-life points and 12 health points off what people drift
  towards, cesspits 8 and 4, spills 12 and 4, floods 20 and 3, dirty wells
  10 and 15. Quality of life feeds satisfaction (and so who leaves and who
  comes); health feeds mortality. Business premises' rents and assessed
  values drop by up to 20 % (backups), 8 % (cesspits), 12 % (spills), 25 %
  (floods) and 6 % (wells), to no less than 40 %, until a real land value
  model takes this over; the stub housing market has no such hook yet.

Still open: roof water from flooded buildings does not run onto the street,
water does not flow between neighbouring streets, junctions never flood,
lorries wade like cars, and flood damage to buildings is not charged.
