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
- **Curves (#140):** a road curve tighter than its class's least radius for
  its design speed (`RoadCurves`, from the ruleset's `min_curve_radius`) is
  refused (`RoadPlan.Problem.TooTightCurve`) on rural roads, trunk roads and
  motorways (classes not `urban`); urban streets keep tight corners, and
  cars and buses slow on them to the advised speed for the radius. Roads
  signed below their class's design speed are held to their own limit's
  radius. Junction turns and roundabout rings are never refused.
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
- Signalling as fixed blocks; moving block (CBTC) for metro lines (#205,
  below under "Moving block").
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
  section, so imported lines keep their real gauge and power. A new game
  that imports the existing city lays them with its streets (issue #206,
  see ROADS.md "Streets from OpenStreetMap", Railways).
- **Track networks (24 November 2026).** Railways and tram track are their
  own networks, laid on the road network's segments and junctions so they
  share its tool, curves, bridges, tunnels and saves. A segment's network
  follows from its cross-section (`CrossSection.Network`): railway track
  (`LaneType.Rail`, with the section's gauge) makes a railway; only tram
  track (`LaneType.LightRail`) makes tram track of its own; anything with
  traffic lanes is a road, and a street with tram track in it is a road
  trams share with all its traffic, junctions and signals included.
  Railway presets become cross-sections through `RailSections.FromRail`
  (each track a lane, cess and interspace ballast strips, electrification as
  `OverheadWires.RailCatenary` or `ThirdRail`); `RoadPresets.Get` finds them
  by their rail id. Tram track of its own: `core.tram-track` (on grass) and
  `core.tram-track-ballast`.
  - **Junctions:** track joins only track of its kind; railway track turns
    at most 30° (`LaneNetworkBuilder.SwitchDegrees`: a switch, never a
    street corner), tram track keeps its tight street turns and runs on
    from its own track into street track. Where a railway or tram track of
    its own meets a road, the junction is a level crossing: the track goes
    first, every road arm gives way (unless the player set the junction).
  - **Rules:** a railway climbs only as its kind allows (`RailRules` grade);
    it costs the rail rules' price per track metre and upkeep per km
    (`RoadCostItem.Railway`), and belongs to the ruleset's `networks.rail`
    owner. No building plots front railways or tram track, and they are not
    lit like streets.
  - **Drawing:** ballast, sleepers and rails on railways; rails on every
    tram track, flush in the street and on sleepers on grass or ballast;
    catenary over railway track (contact wire 5.5 m zigzagging 0.3 m,
    messenger 6.7 m) and tram track.
  - **Tool:** the Tracks menu draws tram track and the default double-track
    line of each rail kind; `road <rail preset id>` picks any rail preset.
    A railway is laid out for its own kind's running side, not the road's
    (`RoadPresets.Get(id, TrafficSides)`): heavy and commuter rail on the
    left track by default while cars keep right, light rail and metro on
    theirs. Tram track is laid out for the road side and turned to the
    trams' side by the lane network.
    `-osraildemo` lays a railway with a level crossing and a branch, and
    tram track carrying on from a tram street.
  - Since: single and reversible tracks are worked both ways, rails run
    across junctions, railways have their own masts, level crossings have
    barriers and lights, curves keep to a least radius and there are signals
    (see "Trains, stations and depots" below).
- **Trains, stations and depots (24 November 2026).**
  - **Which train runs where** (`Core/Transit/TrainRoutes`): high-speed
    trains run on high-speed lines and on main and commuter lines of their
    gauge; main-line and commuter trains never run on high-speed lines,
    whatever the gauge; metro and light rail keep to their own kind. Electric
    trains need their catenary or third rail; diesel and bi-mode trains
    (`SecondEnergy`) run anywhere they fit.
  - **No level crossings on high-speed lines** (nor metro or third-rail
    lines): the road tool refuses the junction (`RoadPlan.Problem.LevelCrossing`);
    cross on a bridge or in a tunnel.
  - **Gauge changers:** a gauge changer (`core.rail.gauge-changer`, in the
    Tracks menu) joins track of two gauges, as Spain's do between
    standard-gauge high-speed lines and Iberian-gauge main lines. Only
    variable-gauge trains (`SecondGaugeMm`) pass it, at 15 km/h, and then
    run on either gauge. It is dear (€250 000 a metre) and belongs to the
    high-speed lines' owner.
  - **Trains** are consists (`TransitVehicleType.Cars`, `EndCars`,
    `MiddleAssetId`): a 4-car metro, a 4-car electric and a 2-car diesel
    commuter train, an intercity locomotive with 6 coaches, an 8-car
    high-speed train and a variable-gauge one. A train without a gauge of its
    own runs on the rules' gauge for its kind. Each car is drawn as its model
    back along the way the front came, the far end car turned round; doors
    open at stations.
  - **Stations and depots:** a small rail station (`rail.station`) stands with
    its platform side facing a railway; a train depot (`rail.depot`, 6 trains)
    has its gate on one. A line from a train depot runs trains (a commuter
    train at first) and calls only at rail stations. Both belong to the
    ruleset's `networks.rail.commuter` owner. `-osraildemo` levels a corridor
    and adds a depot, two stations and a two-train commuter line.
  - **Grades:** track keeps to its kind's grade limit even laid on the
    ground (a road may follow the terrain; a railway over steep ground is
    graded, bridged or tunnelled), so trains can always climb what is built.
  - **Traction power:** a train depot of a railway the state or a region
    runs draws on the national grid (its own substations), so its trains run
    without the city's network; a municipal one needs the city's power, as a
    tram depot does.
  - **Standing vehicles and road edits:** a bus, tram or train standing at a
    stop keeps its lane when the roads change (found again by the lane's
    road key), so it stays drawn there through its wait.
  - **Lines and depots (#33):** a line is refused when made or changed if
    its depot's vehicles cannot get from the depot to every stop in turn and
    back (`BusService.Reachable`, the pathfinder on the line's own profile:
    road or track, gauge, wires, grades), and the message names the cut leg.
    A line a later road edit cuts off is suspended (nothing sets off) with a
    warning in the news and its panel, and runs again when the way is open.
    A depot's vehicle limit is shared by its lines; "no room" names buses,
    trams or trains.
  - **Changing ends (#13):** a train that cannot go on forwards from a stop
    changes ends and leaves on the track the other way from the same place,
    so a line between two stations on a plain double track runs there and
    back. Trains never U-turn at a junction.
  - **Single and reversible tracks (#18):** one lane in the lane network
    (drawn once, one block), and a traffic lane each way on the same rails
    (the reverse one keyed apart with `TrafficNetworkAdapter.ReverseKeyBit`).
  - **Blocks (#12):** one train per block, a block being a stretch of track
    between two junctions (the same block both ways on a single track). A
    train sets off only when every block on its way, its platform too, is
    free or already its own; it lets go of blocks as it passes them and keeps
    its platform while it stands. Held at a signal, it waits and tries again
    every 5 s.
  - **Passing loops and single track (#204):** a single-track section is a
    two-way block no train can get round (a bridge of the track graph,
    `SingleTrack.Sections`); every other block is a passing place: a track of
    a double line, or one of the two tracks of a loop or a station. A train
    that will stop inside a section (a halt, a single-track terminus) claims
    the rest of the section on its way on as well, up to and including the
    track of the next passing place, and keeps that claim while it stands
    (`Run.Onward`), so no train coming the other way gets in. Where its way is
    held it takes the free track of a loop or station if there is one (the
    pathfinder kept off the blocks others hold); otherwise it runs on to the
    farthest passing place short of the single track it cannot have yet and
    waits there, doors shut (`Run.ShortLeg`), or else waits where it stands.
    Trains wanting the same track go in the order they first asked, then by
    line number, then by vehicle (`SingleTrack.Before`). All of it is saved
    with the runs. A single-track line with no passing place runs one train
    at a time (the others wait their turn); a line with more trains than
    its passing places and termini can hold, all heading into one another,
    can still stick, and so can a single-track ring (no section in it).
  - **Signals (#14):** a rail-signal model at the entrance of every block,
    beside the track on the right of the trains coming up to it: red while
    the block is held, amber while the next one is, green otherwise.
  - **Moving block (#205):** metro lines (`TransitMode.Metro`) run like
    CBTC (`Core/Rail/MovingBlock.cs`): a metro train may follow another
    metro train into a block it holds instead of waiting for the whole block
    to clear, keeping its braking distance plus a 50 m margin behind that
    train's tail (`MovingBlock.DesiredGap`, in the traffic's car-following
    model through `AgentProfile.MovingBlockMargin`). It may share a block
    only when the block is one-way track (not single or reversible track)
    and every other train holding it is a metro train already on its way,
    ahead of it on its way, and not going to stand in that block, unless
    the follower stops short of where it will stand (`BusService.CanHave`,
    `MovingBlock.MayShare`). A metro train standing at a platform keeps the
    block ahead of its tail: a follower whose way it blocks runs up to the
    margin short of its tail (or of the rearmost train waiting there), on a
    short leg (`Run.ShortLeg`, `BusService.WaitBehind`), waits there doors
    shut, and pulls in as soon as the train ahead leaves; a train waiting
    behind never holds up the one ahead. Fixed and moving
    blocks meet safely: a block held by a train of another kind is whole to
    a metro train, and one held by any metro train is whole to other
    trains. A metro train held at a signal asks again every 2 s, not 5 s.
    At 80 km/h with 0.9 m/s² braking and 120 m trains, that is about 20 s
    between trains on moving blocks against 40 s on 500 m fixed blocks
    (`MovingBlock.HeadwaySeconds`, `FixedBlockHeadwaySeconds`). A block's
    holders are saved in the order they took it (`transport.runs`, same
    layout). Not yet: in event mode (lanes away from the views) a follower
    pulling in may overlap the tail of a train held at the junction just
    past its platform; signals still show the block aspects.
  - **Level crossings (#15):** a train closes every level crossing within
    300 m ahead on its route, and keeps it closed until its last car is
    clear, along its own path through the junction whatever the angle.
    While closed, road vehicles and people wait at it (`WaitReason.Barrier`).
    Each road arm has its own barrier: the post on the side traffic comes up
    on, 1.5 m back from the junction, the boom square to the arm and across
    its carriageway, lowering over 6 s; red lights flash in turn. Concrete
    panels and flush rails cross the road along the track's direction.
  - **Platforms (#20):** a station has a 160 m platform (`rail.station`) or a
    240 m one (`rail.station.main`) on each side of the line, 1.7 m beyond the
    outer rails, with canopies over the middle third; the building stands
    behind. Trains stop centred on the platform, and a line may not run
    trains longer than its shortest platform.
  - **Curves (#19):** a railway curve tighter than its kind's least radius is
    refused (`RoadPlan.Problem.TooTightCurve`); one tighter than its line
    speed allows is run slower (`RailRules.CurveSpeed` on that lane).
  - **Through junctions and masts (#17):** rails (on sleepers at railway
    junctions) follow each railway turn's own curve through the junction;
    railways hang their wires from cantilever masts beside each track, not
    street span poles.
  - Not yet: metro underground (#16, on hold).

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
- Built (issue #188, see [TRANSIT.md](../TRANSIT.md) "Fleet"): a fleet per
  operator, vehicles bought one by one as lines need them (or in advance),
  ageing, wearing faster when the transport budget is cut, breaking down by
  their reliability with spares standing in, repaired, and sold at their
  depreciated value. Not yet: repairs limited by depot workshops.

## Utilities

Electricity and drinking water come first (M2); the others follow the same
framework.

### Ownership (decided 19 November 2026)

- Follows real roles, set by the ruleset. Portugal default: the
  high-voltage transmission grid and most generation are national, and
  reach the map as outside supply at connection points (substations).
  Water is a municipal or intermunicipal company's: the player builds bulk
  mains with the intermunicipal system, and the city pays for the bulk
  water bought at the connection. Local distribution is municipal, run directly or handed to a
  concessionaire. The player can build municipal generation
  (solar, waste-to-energy, small hydro) and municipal water sources. Dams
  and reservoirs, for power, water and irrigation, are designed in
  [dams](DAMS.md).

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
  full electrical or hydraulic solver. (Water pressure has since been solved
  over the whole network, issue #238; see Phase 1 below.)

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
- **Pressure solved over the network** (issue #238,
  `Core/Utilities/WaterPressure.cs`). Once the routing has decided what each
  building gets and what each reservoir gives or takes, the heads and pipe
  flows are solved as a real network: water is conserved at every node and
  the friction around every loop balances, so parallel mains share the flow
  by their size and a big draw far away lowers the pressure all along the
  way. Sources, supplying reservoirs and running pumps hold their head
  within what they can give: one asked for more than its capacity gives its
  capacity and its head falls with the network, one the network pushes
  water back into shuts (a check valve), and the last one holding a
  network's head keeps it. Method: the global gradient algorithm (as in
  EPANET) with a sparse Cholesky factor (nested dissection order, kept with
  the network between solves), deterministic doubles rounded to whole
  millimetres. Pipe flows (`WaterResult.LinkFlow`) are the solved ones;
  source and reservoir outputs stay the routed ones (storage and power
  bookkeeping). If the solve ever fails, the old highest-head estimate is
  used.
- **Treatment as its own step** (issue #237). Besides the combined river
  works, raw water can come from a river intake (300 L/s, follows the
  river's seasonal flow) or a lake intake tower (200 L/s; a lake stores the
  winter's water, so it drops only to about 80 % in late summer, see
  `UtilityCatalog.SeasonalPermille`). Intakes are `RawWater` producers: their
  water must pass through a water treatment works (`FacilityRole.WaterTreatment`,
  300 L/s), placed like a pump with an inlet (raw) and an outlet (treated).
  In the graph the works is a one-way link (`UtilityGraph.AddTreatment`,
  a pump that `Treats`) that holds its outlet at its head (60 m) and passes
  at most its capacity; without power it passes nothing. Every node reached
  from a raw intake without crossing a works (`WaterSolver.Untreated`) holds
  raw water, so a pipe that bypasses the works makes everything on it raw:
  buildings there get `WaterService.Untreated` (no water, a cut). Raw water
  is not counted in the network's capacity; the works' capacity is. Sites:
  a river intake must stand by one of the map's rivers (its water lines), a
  lake intake by fresh water away from them; maps without water lines take
  any fresh water for either. Networks without raw intakes solve exactly as
  before.
- **Demand.** Per household or job, by hour, weekday or weekend, with more
  power below 15 °C and more cooling and water above 24 °C. Temperature and cloud come
  from the sky's weather (`WeatherNow`), with heating and cooling starting
  at the same temperatures as `WeatherEffects`; solar farms follow the real
  sun and cloud. Each building feels the weather warmer by the heat island
  where it stands (#116, `UtilitySystem.FeltWeather`: the `heat-island`
  layer times `HeatIsland.WeatherFactor`, in tenths of a degree), so a
  dense centre cools more in summer and heats less in winter. Without the weather (tests) a seeded stand-in climate is
  used (`StandInClimate`).
- **When it runs.** Every 10 calendar minutes and right after any change to
  utilities, roads or consumers. Results go to each consumer's
  `UtilityService` (with when an outage began, for happiness and moving
  out later) and to `UtilityStatus` for the overlays and console.

Simplifications to revisit: wells, desalination and the combined river
works still treat their own water; who gets water is still decided by
the routing (maximum flow) before the pressure solve, so a building is only
cut off for low head by a second routing pass, and a reservoir fills or
drains by the storage rules rather than by the head around it; a building
joins the nearer end of the line it connects to.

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
  and retention basins (20 000 m³, take up to 2 m³/s, let out up to 150 L/s
  somewhere real: see "Flood damage and where basins drain" below);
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

Simplifications to revisit: (pollution into rivers and the sea, once only
counted, is now carried downstream: issue #114, below.) (Basins emptying at a fixed rate to nowhere was replaced by real
outlets in issue #241, below.)
Repainting the geology in the scenario editor (`PaintGeologyCommand`)
calls `GroundwaterSession.GeologyChanged()` to re-read the natural table.

### Sewage in rivers, lakes and the sea (issue #114, 28 November 2026)

Code: `Core/Utilities/SurfaceWaterPollution.cs` (pure C#, tested in
`SurfaceWaterPollutionTests`), `Simulation/Utilities/WaterPollutionSession.cs`,
the steps in `UtilitySystem.cs` / `UtilitySystem.Drainage.cs` (`WaterSpills`,
`NotifyIntakes`), the map mode `UI/Hud/WaterPollutionOverlay.cs`.

- **The field.** A saved number layer, `water-pollution` (docs/design/LAYERS.md),
  of parts per million of raw sewage in the water, in 32 m cells. A cell is
  water where any of nine points across it has a water surface; land cells
  hold nothing. Saved by `core.number-layers`, so it needs no section of its own.
- **Spills.** After each drainage solve: what a treatment works spills
  untreated (full or without power), 0.5 % of what it lets out treated, and
  0.1 % of storm water from outfalls and basins letting out into the water.
  Each goes into the water cell nearest it within 96 m. A river's outfall cell
  settles near the spill over a 5 m³/s river: 50 L/s of raw sewage is about
  1 % (10 000 ppm).
- **Carried downstream.** Every 5 game minutes, a cell whose neighbour's water
  surface is at least 2 cm lower (a river) carries half of what it holds to the
  lowest such neighbour and spreads 4 % to each water neighbour; still water
  (lakes, the sea, level reaches) spreads 20 % to each; still cells on the map's
  edge let 10 % out of the map. Flowing water keeps 98.9 % per step, still
  water 98 % (bacteria die, sunlight, mixing into deeper water). So a plume
  reaches kilometres down a river but a few hundred metres round a sea outfall,
  and clears in days once the spill stops. Deterministic: fixed steps, cells
  visited by tile then cell, no time or random input.
- **Intakes.** River and lake intakes, river works and desalination read the
  water nearest them (within 96 m and half their size). Above 100 ppm treating
  it takes more energy and chemicals (power draw, so the energy bill, up to
  twice the usual at 2 000 ppm and three times at most); above 2 000 ppm they
  give less, nothing at 20 000 ppm (2 %). A notification says when intakes are
  polluted and when they are clean again.
- **The shore.** Water above the bathing limit (100 ppm) spoils the land within
  100 m (the sanitation field's overflow nuisance: quality of life and land
  value), from 5 % of the worst at 100 ppm to all of it at 2 000 ppm.
- **Map mode.** "Water pollution" in the overlays: the layer on the ground,
  pale where there are traces, ochre unfit for bathing, brown where intakes
  need heavy treatment, near black where they shut, with a legend and how much
  untreated sewage goes into the water now.

Simplifications to revisit: river flow is the same reference everywhere (no
real discharge, no dry-season concentration); no beaches or bathing as such
(the shore nuisance stands in for leisure); no industrial or farm pollution
yet; the overlay tints the ground under the water, so deep water may hide it.

### Rising mains and depth along a chain (28 November 2026)

Code: `Core/Utilities/DrainageSolver.cs` (`Directions`, tested in
`DrainageModelTests`), `UtilityCatalog.RisingMain`, the sewage drainage
build in `UtilitySystem.Drainage.cs`.

- **Depth adds up along a chain.** A gravity sewer starts as deep as the one
  before it ended and goes deeper wherever the ground does not fall as fast
  as its least fall; it comes back up to its usual depth only where the
  ground falls away faster. Nowhere may it be more than 3 m deeper than
  usual, so about 900 m of level 300 mm sewers (or 600 m at 200 mm) is as far
  as sewage gets before it needs a lift station. Worked out from the outlets
  upstream as each node's *depth budget* (`DrainageResult.DepthBudget`): how
  much deeper than usual a sewer may arrive there and still reach an outlet.
  A pipe carries towards a node only when, laid from its usual depth, it
  arrives within that node's budget; where no outlet can be reached at all,
  each pipe is judged on its own as before. Pipes that are too deep show
  red in the sewage map mode, like pipes with no fall.
- **Lift stations reset the depth.** A lift station takes sewage arriving at
  any depth (its wet well) and pumps it back to the usual depth at its
  outlet, at most its head (15 m for sewage, 8 m for storm pumps) above the
  ground at its inlet.
- **Rising mains are drawn pipes** (`sewage.rising_150`, `_250`, `_400`:
  26, 74 and 190 L/s at 1.5 m/s; €240k to €540k/km), in the sewage tools
  beside the lift station. Drawn from a lift station's outlet, they carry
  what it pumps away from it, uphill or down, to wherever the last one ends,
  where a gravity sewer or the works takes over; the direction comes from
  the station, not from how they were drawn. A rising main no station feeds,
  or whose end is higher than the station's head, carries nothing. Nothing
  connects to a rising main on the way: buildings cannot, and gravity sewers
  cannot run into it part of the way along. They are never laid under roads
  as modules.
- Derived each solve from what is built, so nothing new is saved.

Simplifications to revisit: the depth budget follows the best route from
each manhole, so where a network branches, sewage that the flow sends down
a worse branch is not held to that branch's depth; rising mains lose no
head to friction; one lift station's rising mains cannot be shared with
another's (the first in build order claims them).

### Solar power plants drawn as a site (issue #42, 28 November 2026)

A municipal solar power plant is drawn, not placed: the player clicks the
corners of its site (electricity menu, "Municipal power plant", the first
type), closes it on the first corner or with Enter, and the game does the rest
(`BuildSolarPlantCommand`, `Simulation/Utilities/SolarPlants.cs`, the maths in
`Core/Utilities/SolarFarm.cs`).

- **The site.** A simple polygon of 0.25 ha to 250 ha, up to 64 corners, not
  overlapping another plant, refused where any of it is a protected area
  (#118). Its **service building** (`power.solar_plant`, 16 m, with the
  15 kV transformer and switchgear) goes inside the site at the edge nearest a
  road, which must come within 40 m, facing it. It is the plant's facility in
  the network: a 15 kV line must join its transformer to the grid, or the
  plant gives nothing. The old fixed `power.solar` farm stays for older
  saves and is no longer offered.
- **The layout.** Rows run east-west, the panels facing the equator, tilted
  0.76 × |latitude| + 3.1° (5° to 50°; 32.5° at Lisbon). Tables of 2 × 2
  450 W panels in portrait (4.2 m up the tilt, 2.1 m across). The rows are
  spaced so the top edge's shadow at noon on the winter solstice just reaches
  the next row; the shadow is shorter on ground falling towards the equator
  and longer on ground falling away, from the site's mean slope. A table
  stands only where all of it is inside the fence with a 6 m perimeter track,
  on open ground (no water, road, rail, building plot or other facility, from
  a 2 m grid rasterised once for the site), no steeper than 15° and not tilted
  away from the sun by more than 8°. Access tracks cross the rows every 100 m
  and every 12 rows, and 18 m are kept clear round the service building.
  The same outline and ground always give the same layout.
- **Output.** Hour by hour (each solve) the panels' peak times what reaches
  them: the global light on the level from `WeatherEffects.SolarIrradiance`
  for the real sun over the map (`SkySession`) and the cloud of the weather,
  split into direct and diffuse light by the cloud; the direct beam at its
  angle of incidence on the tilted panels, cut where the row in front shades
  them when the sun is low (by the sun's profile angle, the pitch and the
  tilt); the sky's diffuse light and the ground's reflection by the tilt;
  times a performance ratio of 0.82. Nothing at night, much less under cloud.
  The power solver takes it as the plant's capacity.
- **Cost.** €1.2 million for the service building, transformer, fence and
  tracks, plus €180 a panel (about €0.40 a peak watt). Upkeep is the
  producers' 3 % a year of what stands; one person runs it.
- **Redrawing.** Drawing a site that starts inside a plant redraws that
  plant's site: the panels are laid out again, the service building stays
  (the new outline must keep it), and the city pays for the panels added.
- **Seen.** The rows of panels drawn tilted on the ground in steps, with
  their frames and the fence (`SolarPlantView`); a click on the site opens
  its panel: panels, peak, now and what this sun and cloud allow, the tilt,
  facing and row pitch, the cost and upkeep, and pulling it down.
- **Saved** in `utilities.solar-plants`: the outline, the layout's numbers
  and the rows of panels, so a plant keeps its panels whatever is built
  round it later.

Not yet: dragging single corners (the whole site is redrawn), single-axis
trackers, per-row pitch on uneven ground (one pitch per site), panels on
slopes laid along the ground rather than stepped, the land-use plan's say on
where a plant may go, ageing of the panels, and batteries.

### Wind farms, on land and offshore (issue #43, 28 November 2026)

A wind farm is built part by part from the Electricity menu's **Wind farm**
button (`UtilityTool.WindFarmParts`, `[` and `]` step through them); the
maths is in `Core/Utilities/WindFarms.cs`.

- **Turbines, one by one.** `power.wind_turbine` (3 MW, 80 m hub, 100 m
  rotor) stands on land only; `power.wind_turbine_offshore` (8 MW, 110 m
  hub above the sea, 164 m rotor, on a monopile, dearer to build and keep)
  stands in the sea only, in water no deeper than 50 m. The tool swaps to
  the model that fits under the cursor; the editor refuses the wrong one
  (`UtilityEditor.CheckFacility` through `WindFarms.PlacementRefusal`). Two
  turbines keep at least three rotor diameters of the larger apart
  (`WindFarms.Spacing`). Protected areas refuse them like any utility (#118).
  A turbine's site (`Size`) is its rotor's span, so nothing else stands
  under the blades.
- **The service building**: a farm substation, `power.wind_substation`
  (30/60 kV, 60 MVA) or `power.wind_substation_mv` (30/15 kV, 20 MVA), a
  transformer whose low side is the 30 kV array (`WindFarms.ArrayRating`).
  Its other side takes a 60 kV or 15 kV line to the grid. It stands on land
  (an offshore farm's on the coast), like every facility not made for the sea.
- **Array cables**: `power.wind_array_cable`, 30 kV, buried on land and laid
  on the sea bed offshore, drawn by the player from turbine to turbine and to
  the substation's 30 kV side. Nothing else connects to them (no other line
  or building is at 30 kV). The power solver does the rest: a turbine with
  no cable path to a substation, or a farm whose substation is not on the
  grid, has nowhere to send its power and gives nothing.
- **Output**, every solve, from the hour's mean wind (`WeatherNow`, saved
  with the weather; a steady 5.5 m/s north-westerly without a sky):
  the wind at the hub (`WeatherEffects.WindAtHeight`, log profile over land;
  offshore 1.2 times the land reading over smooth sea), times the site's
  exposure on land (`WindFarms.Relief`: its height above the mean of the
  ground 600 m round it, +0.2 % a metre, between 0.85 and 1.3), less the
  wakes of the turbines upwind (`WindFarms.WakePermille`: a Jensen wake,
  thrust coefficient 0.8, widening 0.075 a metre over land and 0.04 at sea,
  wakes adding as the root of the sum of squares, in whole thousandths so the
  order never matters), through `WindField.TurbinePower`: nothing below 3 m/s,
  full from 12 m/s, stopped from 25 m/s. A lone onshore turbine on flat
  ground gives exactly `WindField.TurbinePermille`. Nothing new is saved:
  turbines, cables and substations are ordinary facilities and lines
  (`utilities` save section), and everything else follows from them, the map
  and the weather.
- **Noise**: each turbine is a 105 dB(A) source at its hub in the noise
  layers (`NoiseSystem.AddWindTurbines`, `WindFarms.NoiseOf`), so homes near
  a farm hear it and lose land value as by a road (#110). The layers rebuild
  when turbines are placed or removed.
- **Seen**: the models in `core.europe-utilities` (`power-wind-turbine`,
  `power-wind-turbine-offshore`, `power-wind-substation`,
  `power-wind-substation-mv`, from `Tools/assets/europe_utilities.py`); the
  rotor and nacelle are `rotor:wind` and `nacelle:wind` parts, so they face
  the wind and turn by the wind at the hub (`WindParts`, #383). An offshore
  turbine is drawn from the sea's surface. The tool's hint shows the farm
  under the cursor (its substation: turbines cabled to it, output now and
  rating) or all farms together (`UtilityStatus.WindFarms`).

Not yet: a proper info panel for the farm (the hint carries it for now), a
dearer price for cables on the sea bed, floating foundations for deep water,
visual impact on land value (only the noise counts), a clearance from
airports (there are none yet), wakes that depend on whether the upwind
turbine is turning, and turbines that wear and need repair.

### Buildings on the networks, and outages felt (24 November 2026)

Code: `Simulation/Utilities/BuildingConsumers.cs`, `Core/Utilities/Sanitation.cs`.

- **Every finished building is a consumer.** `BuildingConsumerSystem` gives
  each building without a site on it a `UtilityConsumer` (removed when its
  demolition starts), so it asks for power and water, lets out sewage and
  roof water, and gets a `UtilityService` each solve, as the stand-in
  demand blocks always did. One consumer per building, by its main use:
  homes for housing, jobs otherwise; a block of flats over shops counts as
  its flats. Public services (by their asset type) are shed last. Derived
  from the building, so not saved: added again after a load. When the
  building's outages began is saved with the building (`zoning.buildings`).
- **Outages are felt** through the same field as sewage, as two more
  levels: **power cut** (no electricity: a trip, a rota cut, or no grid
  within reach) and **water cut** (none from the mains, or too little
  pressure or a short supply, which counts half). A building off the water
  mains drinks from its own well, which shows as dirty wells instead.
  Both rise within the hour and fade in two and three days; at the worst
  they cost 25 quality-of-life points each, 3 and 8 health points, and
  15 % of land value. Older saves load with the two levels at zero.
- **Never connected is not an outage** (`Core/Utilities/Hookup.cs`,
  `Simulation/Utilities/UnconnectedBuildings.cs`; tested in `HookupTests`).
  After each solve every finished building records which of the
  electricity grid, the water mains and the sewers have ever reached it
  (`UtilityHookup`): any service but "not connected" counts, a trip, a rota
  cut, a dry main or a sewer leading nowhere included, since those are
  outages. A network counts once it reaches any building, so a town on
  wells and cesspits is not nagged. Half a day after it was finished, a
  building a network has never reached is **never connected**. One warning
  (Utilities, "Buildings never connected") gathers those found since the
  last, a day apart at most, each building reported once, and jumps to the
  first; the **Never connected** map mode shows them as wide red discs
  (amber when only the sewers are missing), the rest small: green on every
  network, grey while new. Console `unconnected`. What reached it, what it
  was warned of and when it was finished are saved with the building
  (`zoning.buildings` version 2); older saves look at their buildings afresh.
- Not yet: an outage does not stop a firm working (only its rent and value
  drop).

### Gas, fibre and district heating (24 November 2026)

Code: `Core/Utilities/UtilityCatalog.cs` (lines and facilities),
`DemandModel.HeatWatts`, `GasWatts`, `FibrePremises`,
`Simulation/Utilities/UtilitySystem.cs`; tested in `EnergyNetworksModelTests`
and `FloodingSystemTests`. Toolbar menus Gas, Fibre and District heating, with
map modes; console `gas`, `heating`, `fibre`.

- **Three more networks, routed like electricity** (`UtilityCatalog.IsFlow`,
  solved by `PowerSolver`: as far as capacities allow; a main or cable asked
  for more than it carries loses its pressure for all behind it).
  - **Gas:** city gate stations (200 MW) where the national grid reaches the
    map, a 300 mm steel pipeline, and polyethylene mains of 63, 110 and 200 mm
    (4, 12 and 40 MW of heat) drawn or laid under roads (`road gas on`).
  - **Fibre:** exchanges (20 000 premises) where the operators' backbone
    reaches the map, cables of 96 and 288 fibres (on a 1:32 split, 3 072 and
    9 216 premises), drawn or as ducts under roads (`road fibre on`).
  - **District heating:** a 30 MW gas-fired boiler plant and a 10 MW biomass
    plant, and pre-insulated pipes of 100 to 400 mm (2 to 31 MW), drawn or
    under roads (`road heating on`).
- **Ownership** from the ruleset's `gas` (`transmission`, `distribution`),
  `telecom` (`backbone`, `access`) and `heating` (`production`,
  `distribution`); the municipality may always build heating plants.
- **Demand.** Heat: hot water all year and space heating per degree below
  15.5 °C (a home 250 W and 180 W/°C; a job 40 to 150 W and 35 to 50 W/°C).
  A building within reach of district heating pipes is heated by them, else
  by gas where a gas main reaches it, else by electricity; heated by gas or
  district heat, the cold no longer raises its electricity demand. Gas: its
  heat when gas heats it, and 60 W a home for cooking. Fibre: one line a home,
  one per ten jobs.
- **Effects**, through the sanitation field: **cold homes** (the gas or heat a
  building relies on is cut while it is cold: 20 quality-of-life points, 6
  health, 10 % of land value at worst, within two hours) and **no broadband**
  (no fibre line: 4 points and 6 % of land value, felt over a month; now
  any internet slower than people expect, see Telecommunications below).
- **Models** in `core.europe-utilities`: city gate, exchange, boiler plant,
  biomass plant.
- Not yet: the boiler plant burns no gas from the network; gas pressure tiers
  (regulators between the pipeline and the mains) are not modelled; fibre
  needs no power at the exchange; street cabinets and splitters are folded
  into the cables.

### Telecommunications: fibre, copper and the airwaves (24 November 2026)

Code: `Core/Utilities/Telecom.cs` (technologies, eras, the solve),
`UtilityCatalog.cs` (lines, exchanges, masts), `Simulation/Utilities/UtilitySystem.cs`;
tested in `TelecomModelTests` and `FloodingSystemTests`. The toolbar menu
Telecommunications holds fibre, telephone lines, both exchanges, television
transmitters and mobile masts; map mode "Internet and television"; console
`telecom` (and `fibre`).

- **One network, three media.** Fibre stays as it was. **Copper** is a new
  flow network (`UtilityKind.Copper`): telephone exchanges (10 000 lines),
  cables of 100 and 600 pairs and an overhead line of 20 pairs on poles, one
  pair per premises. **The airwaves** (`UtilityKind.Radio`, role
  `Transmitter`, layer `TelecomRadio`) have no lines: a television transmitter,
  a mobile phone mast and a 4G/5G small cell serve whatever is within range.
- **Technologies by the year** (`TelecomEras`; defaults are European
  averages, the ruleset's `telecom` table moves them, see RULESETS.md): the
  telephone 1880, dial-up 1991, ADSL 1999, ADSL2+ 2004, VDSL 2008, fibre to the
  home 2007, analogue television 1936 until the switch-off in 2012, DVB-T
  2009, television over broadband 2006, GSM 1991, 3G 2001, 4G 2009, 5G 2019.
  Lines and facilities whose technology is not in service cannot be built
  (outside the editor): no fibre in 2000, no small cells before 4G. A mast
  carries every mobile generation in service, so it upgrades itself.
- **Capacity and quirks.**
  - Fibre: 100 Mbit/s, a gigabit from 2015, whatever the distance; its
    capacity is the cables' and exchange's premises, as before.
  - Copper: the speed falls with the length of the line from the exchange,
    measured along the cables (`Telecom.LineMetres`): full speed for the first
    300 m, down to an eighth at the technology's reach, nothing beyond (VDSL
    100 Mbit/s to 1.5 km, ADSL2+ 24 and ADSL 8 Mbit/s to 5.5 km), then a 56 k
    modem. Before modems, voice only.
  - Mobile: each premises takes the best cell in range (5G before 4G before
    3G); a cell's capacity (3G 21, 4G 300, 5G 3 000 Mbit/s; small cells half)
    is shared by the premises using it, a tenth of them on line at the busy
    hour, none above the generation's peak (3G 384 kbit/s before HSPA, 7
    Mbit/s after; 4G 75; 5G 1 000). Range: GSM 8 km, 3G 3 km, 4G 2 km, 5G
    800 m, a small cell 250 m. GSM carries no data before GPRS (2000).
  - Television: analogue reaches 60 km, DVB-T 40 km (and then nothing);
    the same transmitter goes digital when DVB-T comes. Without a transmitter,
    a fibre, VDSL or ADSL2+ line of 8 Mbit/s or more carries it (IPTV).
- **Best of all.** Each building gets fibre if lit, else its telephone line,
  else a mobile cell, whichever is faster (`UtilityService.Data`, `DataKbps`,
  `Television`).
- **What people expect rises** (`Telecom.ExpectedKbps`): nothing before
  1996, a modem, then 512 kbit/s (2002), 2 (2006), 8 (2010), 30 (2015) and
  100 Mbit/s (2020). Slower than that is **no broadband** in the sanitation
  field (it was "no fibre line"); **no television** is a tenth level (from
  ten years after the first transmitters: 3 points of quality of life and 1 %
  of land value, felt within a week). Older saves load with it at zero.
- **Models** in `core.europe-utilities`: telephone exchange, television
  transmitter, mobile mast, small cell, cable television headend.
- Not yet: mobile phones in the street (people, not buildings) are not
  counted; 2G and 3G are never switched off by default (a ruleset can, with
  `gsm_until`, `umts_until`); the player pays for masts as for any facility.

#### Power, cable television, satellites and ducts under roads (24 November 2026)

- **Telecom sites need power** (`FacilityType.PowerWatts`): a telephone
  exchange draws 40 kW, a fibre exchange 30, a cable headend 25, a television
  transmitter 60, a mobile mast 5 and a small cell 0.3, from medium or low
  voltage within 120 m of the site, like a water plant. Without it an
  exchange or headend supplies nothing (its source joins the solve with no
  capacity once the power is solved), and a mast or transmitter is off the
  air, so the buildings they serve lose that service and fall back on
  whatever else reaches them. The facility's status shows it unpowered.
- **Cable television** is a fourth wired medium (`UtilityKind.Coax`, a flow
  network like copper): a headend (20 000 homes), a street cable (500 taps)
  and a trunk (5 000), a tap per premises. It carries **cable television**
  from 1980 and **cable broadband** (DOCSIS) from 1998: 10 Mbit/s, 200 from
  2010 (DOCSIS 3.0), a gigabit from 2016 (3.1), of which the street gets 60 %
  at the busy hour (`Telecom.DocsisBusyHourPermille`). Fibre still beats it.
- **Satellites** need no network: a dish on the building.
  - Satellite television from 1989 (Astra) for any building that gets no
    television on the ground.
  - Broadband from a geostationary satellite from 2011 (20 Mbit/s); its lag
    makes it feel like a quarter of that (`Telecom.Felt`,
    `SatelliteLagPermille`), so it never quite counts as broadband.
  - Low-orbit broadband from 2021 (200 Mbit/s, little lag).
  - A dish is a last resort: only a building whose lines give less than half
    the broadband people expect that year takes one (a dish costs more and
    lags; a VDSL line near its exchange keeps its customers), and only if it
    would do better.
  - Everyone in a 5 km square shares the beam's capacity (300 Mbit/s
    geostationary, 2 Gbit/s low orbit), so a dish serves farms and villages
    but fills up in a town.
- **Television, the best in reach:** cable where it is lit, else a
  transmitter in range, else television over a fast enough line, else a
  satellite dish.
- **Telephone cables and cable television under roads.** Both are road
  supplements (`RoadSupplement.Telephone`, `CableTv`; console `road telephone
  on`, `road cable-tv on`) and road-module tools in the Telecommunications
  menu, laid under the pavements beside the fibre (100 or 600 pairs; 500 or
  5 000 taps), and priced in the road costs (`lines.telephone`,
  `lines.cable_tv`, €60 a metre by default). The telecom map mode shows the
  telephone and cable television lines.
- **Icons:** masts and transmitters have the Lucide radio tower, telephone
  lines a phone, cable television a television and the headend a satellite
  dish (the generator `Tools/lucide/generate_icons.py` fetched them).

### Automatic service connections (24 November 2026)

- **A building is served by what runs along or under the street it
  fronts.** Its service connections leave from the middle of its plot's
  street front (`UtilityConsumer.Front`, set by `BuildingConsumerSystem`),
  not its middle, so a deep plot is reached as well as a shallow one: power
  (low-voltage lines and cables), water mains, sewers and storm drains, gas,
  fibre, telephone lines and district heating, within 80 m.
- **Along the street's curve.** Lines under roads are cut into straight
  pieces of at most 20 m along the road's curve for finding the nearest
  point, so buildings on a bend find the main under it. The connection
  leaves the line at its nearest point and joins the line's nearer end; its
  length (for telephone lines, how far from the exchange) is the way along
  the line plus the way across.
- No service line is drawn. Capacity, trips, cuts and rotas apply as for any
  consumer, and the order is the consumers' as before, so it stays
  deterministic. Stand-in demand blocks still connect from their middle.

### What the utilities cost to keep and run (24 November 2026)

Lines and works cost the city every month, not only to build
(`Core/Utilities/UtilityCosts.cs`, booked by `UtilityCostSystem` after each
solve as three recurring budget lines, "Utility networks: upkeep",
"Utility works: staff, energy and fuel" and "Utilities bought in:
electricity, water and gas"; console `utility costs`).

- **Who pays:** the city, for the layers the ruleset gives the municipality
  and runs directly, and for what it builds itself on a layer another level
  owns (municipal solar, a town well). A concessionaire pays its own way;
  state and regional lines and works, and outside connections, cost the
  city nothing to keep.
- **Bulk supply** (issue #244): what comes in through an outside
  connection is bought by whoever runs the network it feeds. A 60 kV grid
  connection feeds the high-voltage lines, a 15 kV feeder the medium-voltage
  ones, a bulk water connection the bulk mains and a city gate the gas mains
  in the streets; when that layer is the municipality's or an intermunicipal
  company's (bulk water in Portugal), and not run by a concessionaire, the
  city pays for what the connection gave at the last solve: electricity
  at 10 cents a kWh (wholesale with the grid charges), water at 60 cents a
  m³ (a bulk tariff), gas at 4 cents a kWh. The ruleset sets the prices in
  `road_costs.bulk_supply` (`electricity`, `water`, `gas`, in euros). The
  sewage interceptor and telecom exchanges are not bought by the unit. Where
  the state owns the layer (the high-voltage grid in Portugal), the state
  buys; the handover between a state network and a municipal one is not
  charged yet.
- **Upkeep, a year:** drawn lines the ruleset's `road_costs.upkeep.utilities`
  share of their building cost (1 %, as for mains under roads); works by
  role: plants, treatment works and masts 3 %, pumps 2.5 %, substations and
  transformers 1.5 %, reservoirs, basins and outfalls 1 %.
- **Staff:** people on each works at €45 000 a year with overheads, from a
  waste-to-energy plant's 25 to a fifth of a person for a well that is only
  visited.
- **Energy:** what pumps, treatment and desalination drew at the last
  solve, at 15 cents a kWh.
- **Fuel:** heat from gas boilers (92 % efficient, 6 cents a kWh of gas) and
  biomass plants (85 %, 3 cents); a waste-to-energy plant burns the city's
  waste.

### What customers pay (27 November 2026)

Households and firms pay for the utilities they use (issue #242; see
ECONOMY.md, "Utility bills", and `Core/Utilities/UtilityTariffs.cs`). Each
solve writes what a building used into `UtilityService.Meter`: the power,
gas and heat it asked for while served, the water it got, and that water
again where a sewer takes it, plus one electricity standing charge for a
grid connection (even through an outage). `UtilityBilling` turns the meters
into a month of bills at `road_costs.tariffs`; the network that reaches the
customer decides who is paid, as `UtilityCosts.CityBuys` decides who buys
bulk supply.

### Outages at workplaces (24 November 2026)

A firm whose premises lose power, water or broadband works less, or shuts,
until the service returns (see ECONOMY.md, "Firms", and `FirmOutages`).
Each building's `UtilityService` after the last solve is judged as for
homes: power must be on (no grid within reach is a cut too), water is cut
only for a building on the mains that gets none, and broadband is missing
when slower than people expect that year.

### Broadband draws offices and shops (27 November 2026)

Where broadband is good, offices grow and settle; shops care less, homes
barely (`Core/Utilities/BroadbandDemand.cs`, pure C#, tested in
`BroadbandDemandTests`).

- **Quality** of a link: its felt speed (a geostationary dish's lag counts
  against it) against what people expect that year (`Telecom.ExpectedKbps`):
  nothing 0, just enough 1000, ten times enough (a gigabit of fibre when 100
  Mbit/s is expected) 1250 at most, in straight lines between. Before
  anyone expects the web every place is enough.
- **Sensitivity** of each use of floor area, thousandths: offices 800,
  shops 400, industry 200, homes 100, farms 0. A mix (a zone, a building)
  is weighed by share. The **factor** is 1000 at enough, falling to 1000
  less the sensitivity with nothing (an office floor 200, a shop 600, a home
  900), and a little above 1000 with the best (an office floor 1200).
- **Developers** (`DevelopmentSystem`): each free plot's daily chance is
  multiplied by the factor for its zone's uses (each use weighed by the
  middle of its allowed share) at the broadband around it: the average felt
  speed of the buildings in its 200 m square and the eight around
  (`BroadbandMap`). Where no building around is served yet, or before the
  first utility solve, nothing changes.
- **Firms** looking for premises (`FirmSites.TryFindSite`) take the nearest
  free site as weighed by its building's own link: (distance + 500 m) ×
  1000 / factor, the factor from the building's business floor (homes left
  out). An office passes over premises next door without broadband for
  fibre a kilometre or so further.
- Integer arithmetic throughout, from the last solve's `UtilityService`:
  deterministic. Slow broadband also halves an office's output once it is
  there (see "Outages at workplaces").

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
- **Water between streets, junctions and roofs** (issue #240). Each
  street is a cell of water over the ground in its middle
  (`StreetFlooding.Flow`): at every junction water runs from the street
  whose surface stands higher to the lower one, evening out a fifth of the
  difference a minute (shared between a street's neighbours, worked out
  from the levels before the step so the order does not matter, and never
  making water). It runs downhill onto dry streets, never uphill. A
  street whose own drain had room this solve swallows what runs onto it,
  up to the room left in its pipe (that water does not load the pipe in
  the solve; a first approximation). Junctions flood
  (`StreetFlooding.JunctionDepthsUm`): as deep as the deepest street
  meeting there whose surface reaches over the junction's ground, never
  deeper than that street's water. Every turn through a junction, crossings
  included, wades through its water: slowed, and closed past the wade
  limit, so routes go round flooded junctions too and agents reroute
  before them (`TrafficNetwork.SetJunctionWater`, `IsFloodedFor` on a
  turn). Roofs: a flooded building's rain that its drain could not take
  (or, with no drain, what its garden could not, above 15 mm/h) runs onto
  the nearest street within 80 m of its front and is poured on it without
  ponding. Junction depths are saved (`utilities.sanitation` version 2).
- **Traffic.** From 2 cm everyone slows: cars to 30 km/h, then 20 km/h
  past 10 cm and 10 km/h past 15 cm; buses 20 then 8 km/h; bicycles and
  pedestrians to a walk. A street closes to cars at 30 cm (a car floats),
  bicycles at 15 cm, pedestrians at 25 cm and buses at 45 cm; lorries
  count as cars for now. The pathfinder never routes into a closed lane.
  An agent already on its way finds out at the end of its lane, before
  asking for the next turn: it reroutes from there (`FloodReroutes`), or
  gives the trip up when no way is left (`FloodRemovals`). Turns take the
  water of their junction. A "Streets closed by floods" notice comes and goes.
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

Still open: lorries wade like cars. Water a drained street swallows from
its neighbours does not load its pipe, water a steep street sheds is not
passed on downhill (only what stands on it flows), and water in junctions
does not show in the storm map mode or the `flood` console command yet.
(Flood damage is charged since issue #241, below.)

### Flood damage and where basins drain (issue #241, 28 November 2026)

Code: `Core/Utilities/FloodDamage.cs` (pure C#, tested in
`FloodDamageTests`), `DrainageSolver` releases (`DrainInflow.Release`,
`DrainageGraph.AddRelease`), `Simulation/Utilities/UtilitySystem.FloodDamage.cs`,
`FloodDamageSession.cs` (with the `utilities.flooddamage` save section), the
basin outlets in `UtilitySystem.Drainage.cs`; Unity tests in
`FloodingSystemTests` and `DrainageSystemTests`. Console: `flood`.

- **Damage by depth and use.** The European depth-damage curves of the
  Joint Research Centre (Huizinga et al. 2017): the share of the most a flood
  can do grows quickly at first (homes 25 % at 50 cm, 40 % at 1 m; shops and
  offices 15 % and 30 %; industry 15 % and 27 %; public buildings as offices;
  streets 25 % and 42 %), then slowly, to all of it at 5 or 6 m. The most is
  a cost per square metre of footprint (structure and contents): homes €450,
  shops and offices €500, industry €350, public buildings €550; streets €30
  a square metre of carriageway.
- **Water getting in.** A building takes the water of the street in front of
  it (the nearest within 80 m of its front): what stands above its ground
  floor's 15 cm doorstep, never deeper than on the street, so a building
  up the slope stays dry. Rain getting in through a roof whose drain cannot
  take it (the flooded buildings of phase 2) counts as 2 cm inside. Street
  water getting in floods the basement car park: half its bays hold a car,
  €5 000 each. Streets are damaged from 10 cm.
- **Charged once a flood.** Each building and street keeps the deepest water
  charged for (`FloodDamageRecord`): a flood is charged when the water gets
  in, and a deeper rise later costs only what it adds. The repair takes
  3 days plus up to 177 more by the damage (streets 1 plus up to 29), counted
  from when the water went down; after it, the next flood is new.
- **Who pays, at once.** The households living in a flooded home share its
  repairs equally (`MoneyReason.FloodRepair`); the firm in flooded premises
  pays them (`EconomyWorld.ChargeFloodRepairs`, with its inputs) and works
  less while they go on (`FirmOutages`: shops and services lose four times
  the damage, offices and producers twice); the city pays for its public
  buildings and its streets on the budget lines "Flood repairs: public
  buildings" (`flood:buildings`) and "Flood repairs: streets"
  (`flood:roads`). Empty homes, vacant premises, the stand-in blocks and
  shares a household cannot afford fall on owners the game does not keep
  (counted, not charged).
- **Shown.** A "Flood damage" warning when a flood begins to do damage, and
  "The flood has gone down" with what it cost and how much the city paid;
  the building inspect panel's utilities say how deep the water got in and
  what it did, or how long the repairs still take; `flood` lists the flood
  under way (or the last), every flood since the game began and who paid.
- **Basins drain somewhere.** A retention basin lets out what it holds
  through its throttle, up to 150 L/s (as much as would empty it within a
  solve): straight into the river, lake or sea when it stands within 80 m
  of it; else into its storm drains (`DrainageGraph.AddRelease`), routed
  after the rain has had the outfalls and works, and only to them, never
  into a basin or a works' overflow, so a storm still in progress keeps the
  pipes and the basin waits; what the drains cannot take goes into a sewer
  within reach, into what its works have left (a combined system's basin);
  with nowhere to go, only 10 L/s seeps through its floor. The basin's
  status says how much it lets out and where (`FacilityStatus.Released`,
  `ReleasedTo`). Nothing new is saved for this: the level was saved already.
- Deterministic: integer only, buildings and streets in their solve order,
  households by id, records saved by persistent id.

Still open: damage from water rising underground (#234) is its own model,
which can charge with the same curves; vehicles are counted only in
basement car parks (not those parked on flooded streets); streets owned by
the state are repaired by the city too; flood insurance and owners of
rented homes and vacant buildings are not modelled; a basin's seepage does
not recharge the groundwater.
