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
    line of each rail kind, and (since issue #612) rows for the tracks,
    electrification, power system and gauge of the one in hand (see
    TRANSIT.md, "The track menu"); `road <rail preset id>` picks any rail preset.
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

### Demand against capacity (#746)

The statistics window's Utilities tab charts electricity and water demand
against capacity (`DemandOutlook`, `Core/Utilities/DemandOutlook.cs`):

- **By month:** average demand, the highest demand of any solve and the
  average capacity (`NetworkHistory` version 4 keeps the last two; older
  months are left out).
- **The ten years ahead:** the highest demand of the last twelve months (or
  now's, if higher) carried forward at a yearly rate, beside the capacity
  as it is at the last solve, with the year demand passes it. The rate is
  the utility's own once two years of months are kept (the last twelve
  against the twelve before); until then the residents' growth over up to
  the last twelve months (at least three); else none. It is kept between
  -10 % and +25 % a year.

It carries the recent past forward; it does not know of planned zones,
works under construction or capacity that varies with the sun, wind or
rivers (today's figure is the hour's). Tests: `ServiceFiguresTests`
(pure).

Not yet: capacity at the time of the yearly peak rather than now; the
other utilities' outlook.

### Redundancy warnings (issue #738)

Code: `Core/Utilities/Redundancy.cs` (pure, `RedundancyTests`),
`Simulation/Utilities/UtilitySystem.Redundancy.cs`.

- After each solve, the electricity, water, gas, district heating and
  telecom (fibre, copper, coax) graphs are searched for the elements a
  district hangs on alone: a **substation or transformer, a pump, a water
  treatment works, or a line or main** (drawn or under a road) whose loss
  leaves no way from any firm source to the buildings behind it (a bridge
  of the graph, found in one pass for each capacity class). A second way
  counts only if every link on it, and its source, can carry as much as
  the element itself, or all the network's demand when that is less
  (issue #829); a thinner way is no redundancy. A pump counts as a way
  through either way. Gas, heat and telecom name mains and cables only
  (their facilities are not yet checked). Firm sources are
  grid connections, plants that do not hang on the sun or wind, and water
  sources; not solar, wind, batteries, rooftop panels or water towers.
- **A district:** a named district is warned about when at least 100 of
  its households and jobs, and half of those the network reaches there,
  hang on one element. Outside the named districts it takes 500, a
  neighbourhood's worth. One element is named per district and network:
  the one most hangs on, a substation, pump or works rather than the line
  next to it that cuts off the same.
- **Shown** as a warning on the timeline when a district first comes to
  hang on one (grouped and snoozed like any other), pointing at a building
  behind it, and on the element's selected card while it lasts. It is not
  saved: a loaded game's repeat of the last solve takes up what was
  already warned about and posts nothing.
- Not yet: a second path is judged by the element's capacity, not by the
  load actually behind it; no map mode marks the elements, and a drawn line or
  a road module says nothing on its own card.

### Utility types as package data (issue #78, 28 November 2026)

Code: `Core/Utilities/UtilityContentReader.cs` (format, `UtilityTypeSet`),
`Scripting/UtilityContent.cs` (loading), `UtilityCatalog.Use`; data in
`StreamingAssets/Packages/core.utilities/utilities/*.lua`; tested in
`UtilityContentTests`.

- **Every line and facility type is package data.** A package lists Lua
  files under `utilities = ["utilities/power.lua"]` in its manifest; each
  returns `{ lines = {...}, facilities = {...} }`, one table per type with
  the fields of `LineType` and `FacilityType` in snake_case (`low_rating`,
  `head_mm`, `wh_per_m3`, `waste_heat_permille`...), enumerations in
  snake_case too (`layer = "power_medium_voltage"`, `role = "outside_connection"`,
  `technologies = { "lte", "nr" }`), money in euros (`cost`, `cost_per_km`).
  The full list of fields, defaults and limits is in the reader's comment.
- **Worked out when left out:** a water main's or rising main's capacity
  from its diameter at 1.5 m/s, a sewer's or drain's flowing full on a 1 %
  fall, a water main's head loss (Hazen-Williams), a power line's losses by
  voltage, and the `{0}` of a name (the rating).
- **Units in names** (issue #776): a line whose `{0}` is a size in
  millimetres says `name_millimetres = true`; a facility whose name writes
  its own figures says `name_figures = "flow"` (`{0}`, from `capacity`),
  `"flow_and_head"` (`{0}` and `{1}`, the head from `head_mm`) or
  `"storage"` (`{0}`, from `storage_litres`). The game then writes them in the
  player's metric or imperial units. A name that writes its own unit is shown
  as it is.
- **Load order:** `GameContent.StartGame` reads every package's files in
  load order. A type whose id is already there replaces it where it stands
  (a mod retuning a base type); a new id is added at the end of its list,
  so it shows after the base game's in the tools. A broken file adds
  nothing and is reported on the Content page ("utilities"). Ids are
  lower-case (`a-z 0-9 . _ -`), at most 61 bytes, as placed lines and
  facilities keep them in the save; a type a save names that is no longer
  there (its mod removed) is skipped as before.
- **The base game's types** are in `core.utilities` (power, water with
  sewage and storm drains, gas, telecom, heating, and the demand
  stand-ins); the models of the facilities stay in `core.europe-utilities`.
  The same table is built into `UtilityCatalog` so code and tests run
  without packages, and is what a game uses when no package defines any
  type. `UtilityContentTests` checks field by field that the package gives
  exactly the built-in table, so a change to one must be made in the other.
- What a role does is still code: a mod's type gets the behaviour of its
  `role`, `output` and `site`, and the tunings some systems key on a base
  type's id (upkeep and staff by type in `UtilityCosts`, the ids in
  `SolarFarm`, `PowerStorage`, `GasPressure`, `GasWells`, `WasteHeat`,
  `WindFarms`) fall back on the defaults for its role. Names come from the
  package, translated by its own `languages/` files.
- **The menus are listed from the types** (issue #604,
  `Core/Utilities/UtilityFamilies.cs`, `UtilityFamiliesTests`). A type's
  `family` is the button it is a variant of (`power.plant`,
  `water.source`...) and `order` its place there, lowest first; types without
  an order come after, in the catalogue's order. Without a `family` it goes
  by what it is (its kind, role, output; `UtilityFamilies.DefaultFor`), so
  every package type is offered. A key the game does not know makes a button
  of its own in its kind's menu, named after its first type.
  `family = "retired"` offers a type nowhere: the old fixed `power.solar`
  farm, which cities that have one keep. The menus are listed again when the
  catalogue changes. Battery and pumped storage have their own button
  ("Battery or pumped storage"); the compact substation and transformer are
  with the transformers and the small pump with the pumping stations. The
  sizes a kind is laid under roads in (`module_sizes`, the road module menu,
  the usual size first) and the utility galleries (`galleries`: inner size,
  room, cost a metre, gas cell, menu `order`) are package data too, in
  `utilities/underground.lua` of `core.utilities` (issue #829;
  `UtilityCatalog.ModuleSizes`, `UtilityGalleries.Types`). A mod's file adds
  sizes to a kind after those it has, and a gallery with a new id is a new
  menu choice, with a known id it retunes that gallery. Both are copied
  into the code (`BuiltInModuleSizes`, `UtilityGalleries.BuiltInTypes`) for
  runs without packages; `UtilityContentTests` checks they agree.
- **What a type needs is data too** (issue #609,
  `Core/Utilities/UtilityNeeds.cs`, `NeedsTests`). A file's `needs` table
  gives, by facility type id, what must be around it before it works:
  `line` (a line joined to its main, high-voltage, inlet or pipeline side),
  `second_line` (its low-voltage, outlet or mains side), `supply`
  (something feeding its inlet), `electricity`, `gas_pipeline`,
  `gas_mains`, `treatment`, `wind_substation`, `turbines`, `dam`,
  `lng_jetty`; `"supply:power.grid_mv"` names the type that provides it.
  A package gives needs to its own types or changes the base game's; a
  retuned type keeps its needs, and `{}` takes them away. The base game's
  are `core.utilities/utilities/needs.lua` (copied in
  `UtilityNeeds.BuiltIn`). The utility tool's hint lists them before
  placing. The selected card of a utility facility
  (`UtilityFacilityInspector`; wind farms' parts and drawn solar plants add
  the list to their own cards) ticks each from the lines joined to it and
  the last solve (`UtilityNeedsState`, whatever the lines' capacities), and
  "Pick tool" on a missing one takes the tool for it in hand. Transport
  types carry a `needs` list of their own (TRANSIT.md "What a depot or stop
  needs"). All of it is listed in [NEEDS.md](../NEEDS.md). Not yet: needs of
  line types (a main needs a source), a tool for the LNG jetty, and what
  only placing checks (water by an intake).
- A facility is drawn as the asset its `model = "package/asset"` names;
  without one, by its id in `core.europe-utilities` as the base game's are
  (`UtilityView.ModelOf`).
- Not yet: a mod cannot remove a base type.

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
  joints, facility sides); a point within 20 m of a road junction
  (`UtilityEditor.RoadAnchorRadius`) joins the road's underground modules
  there. A plain joint (not a facility's side) standing on a street away
  from its junctions, on it or within 3 m of its edge
  (`UtilityEditor.StreetJoinMargin`), joins the lines of its kind under
  that street (power of its voltage, gas at its pressure, any size of the
  rest; not in a tunnel's bore) at the street's nearer junction, as if it
  stood there (issue #877, `UtilityEditor.StreetUnder`). Nothing of this is
  saved: every solve works it out again from where the points and streets
  are, in persistent-id order. The utility tool shows a line's end in the
  snap colour where it joins a point or the lines under a street, grey
  where it joins nothing, and on a street its hint says which.
  Modules come from the road cross-section
  (`SegmentUndergroundModule` on road segments, written by roads; the
  utilities only read them), and buildings connect to the nearest 400 V
  line or service main (300 mm and below) within 80 m.
- **Electricity.** Max flow over lines and transformers with their real
  ratings. Overloaded links (the saturated cut nearest the supply, when the
  area beyond still lacks power) trip and darken what they fed. When supply
  itself is short, consumers are shed in a rota that moves every two hours,
  lowest priority first.
- **Water.** Sources: bulk connections, river intake works (output follows
  the flow of the river at the site, issue #393: at most 30 % of it,
  `RiverIntakes`; the stand-in seasonal curve on maps without river lines), wells, desalination on the coast; plants and
  pumps need electricity. Water is routed within pipe capacities (1.5 m/s
  design velocity); service reservoirs and towers cover peaks from storage
  and refill from spare supply. Pressure is the hydraulic head (source,
  tank level or pump outlet, less Hazen-Williams friction) minus the ground:
  high ground needs a pump or a high tank. Buildings need 100 kPa plus 40
  kPa per floor (DR 23/95) and take at most 600 kPa.
  A home about 35 m or more above the water connection (which holds 50 m of
  head) is low on pressure by design, not a bug (issue #828). A pumping
  station or water tower raises it: they hold their head above their own
  ground, so they belong on higher ground, and the house's panel says so
  ("Low water pressure ... needs a pumping station or a water tower on
  higher ground"). Tested in `UtilityModelTests`.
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
- **Reservoir intakes** (issue #397). A reservoir intake tower (500 L/s, raw
  water) stands at a dam's reservoir (by its wall or on ground the reservoir
  covers when full); it, and a lake intake on a dam's reservoir, draws
  through the dam's water account instead of a season: what the network asks,
  up to its capacity and what stands above its lowest offtake, at the
  reservoir's level for its head (gravity). Drought restrictions cut what
  buildings ask. See "Drinking water (#397)" in [DAMS.md](DAMS.md).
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

Simplifications to revisit: a spill into a river line is diluted by that
river's flow now (issue #393, `WaterSpill.RiverM3PerS`, at least 0.05 m³/s,
so a dry-season stream concentrates it); elsewhere (lakes, the sea, maps
without river lines) by the 5 m³/s reference; no beaches or bathing as such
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
  saves and is no longer offered (its family is `retired`).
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

### Rooftop solar for households (issue #36, 28 November 2026)

Homes put panels on their roofs by themselves; the player only sets the
city's subsidy. The model is `Core/Utilities/RooftopSolar.cs`, the
simulation's side `Simulation/Utilities/RooftopSolarOps.cs`.

- **What a home gets.** Photovoltaic panels, solar thermal panels for hot
  water and a heat pump, together. From then on the home heats on
  electricity (`HeatSource.Electric`) and burns no gas: a building whose
  homes all have panels takes neither gas nor district heat; in a block where
  only some do, its gas and district heat are for the others only.
- **How many panels.** The usable part of the roof shared among the
  building's homes: half a flat roof at 4 m² a panel (tilted rows spaced
  against their shade), 40 % of a pitched roof at 2.3 m² (flush on its sunny
  side); 8 × 450 W (3.6 kWp) a home at most, none where a home's share is under
  two panels. Houses get the most, low blocks a few each, towers none. Only
  buildings whose main use is housing (a block of flats over shops counts as
  its flats).
- **Who.** Once a month in `HouseholdMonthSystem`, a housed household whose
  home has none may put them up. Its class is by monthly income per adult:
  high from €1 600, medium from €1 000, low below. High-income households pay
  it all from their savings. Medium- and low-income ones go ahead only with a
  subsidy: the state's (the ruleset's `rooftop_solar` table, a share of the
  cost for some years; Portugal's 2020-2023 scheme as half) and the city's (a
  share of the cost, up to a yearly cap, paid from the budget's
  "Rooftop solar subsidies" line, `subsidy:rooftop_solar`). Either way the
  household must have saved its own part. The monthly chance (per ten
  thousand) grows with the years since panels came (`from`, 2000 by
  default): 2 at first, 15 after 15 years, 30 after 25, 50 after 35, for a
  high-income household; a medium-income one is 70 % as keen and a
  low-income one 45 %, times the share of the cost the subsidies cover
  (half or more gives the full chance). Draws are a fixed hash of the
  household and the month, so they do not disturb the household's own
  random stream.
- **What it costs.** Panels at €7 a peak watt in 2000, €3.50 in 2010, €1.80
  in 2015, €1.30 in 2020, €1.10 in 2025 and €0.90 from 2035; the heat pump
  and solar water heater €9 000 in 2000 down to €6 000 in 2035.
- **The panels belong to the home.** The building counts its homes with
  panels (`RooftopPanels`); a household moving out leaves them. Which
  household's home already has panels is not tracked: a household's chance of
  finding its home equipped is the building's share of homes with panels,
  drawn each month.
- **Power, hour by hour.** The panels' output is the solar plants' model
  (`SolarFarm.OutputPermille`) for the sun over the map and the cloud of the
  moment, facing the equator at the best tilt on a flat roof, at a 30° pitch
  (and 90 % of that, as roofs do not all face the sun) on a pitched one, with
  no row shading. A building draws (`RooftopSolar.GridWatts`) what its other
  homes always did, plus its homes with panels without electric heaters but
  with the heat pump (the hot water the solar thermal panels do not make,
  60 % of it a year, and the space heating, over a coefficient of 3), less
  what the panels make now. A surplus goes back into the grid as a small
  source at the building's connection. Evenings and nights the grid covers
  it all, the solver working hour by hour as before. Bills follow the
  building's meter, so the homes of a block share its savings.
- **Seen.** Panels drawn on the roofs of generated buildings with homes that
  have them (`RooftopSolarView`): a dark field on the sunny slope of a
  pitched roof, or tilted on frames over a flat roof, as big as their
  panels. The electricity summary (`power` in the console) adds a line:
  homes and buildings with panels, their peak, what they make now and what
  went back into the grid. `rooftop_solar` in the console shows the costs and
  subsidies and sets the city's (`rooftop_solar subsidy 40 250000`: 40 % of
  the cost, at most €250 000 a year; 0 for no cap; `subsidy 0` ends it), as
  the command `SetRooftopSolarSubsidyCommand`.
- **Saved** in `utilities.rooftop_solar`: the city's subsidy (share, cap, the
  year and what it paid and for how many homes that year) and every
  building's homes with panels, panels per home and roof kind.

Not yet: a panel for the subsidy in the budget window (it is set from the
console), politics' say on it, panels on firms' and public buildings, a
household owning (and taking along) its own panels, home batteries,
feed-in payments to households, panels on package models' roofs and on
roofs the style draws hipped or gabled to the street, ageing and
replacement, and a gas grid losing customers' upkeep share.

### Wind farms, on land and offshore (issue #43, 28 November 2026)

A wind farm is built part by part from four named buttons of the Electricity
menu: **Wind turbine, on land or offshore** (`UtilityTool.WindTurbines`, `[`
and `]` switch between the two), **Wind farm array cable, 30 kV**, and
**Wind farm substation** at 30/60 kV and at 30/15 kV (issue #605). With any of
them on, the hint says what the part needs (the array cable's: a substation
and a line from it to the grid; a turbine's and a substation's: their
checklist, #609) and shows what is cabled. The maths is in
`Core/Utilities/WindFarms.cs`.

- **Turbines, one by one.** `power.wind_turbine` (3 MW, 80 m hub, 100 m
  rotor) stands on land only; `power.wind_turbine_offshore` (8 MW, 110 m
  hub above the sea, 164 m rotor, on a monopile, dearer to build and keep)
  stands in the sea only, in water no deeper than 50 m. The tool keeps the
  model chosen: the wrong one for the ground under the cursor is refused
  (`UtilityEditor.CheckFacility` through `WindFarms.PlacementRefusal`), and
  the offshore one over land is drawn grey with "needs open water". Two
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
- **Inspected** (issue #246, `UI/Inspect/WindFarmInspector.cs`): a click on
  a turbine (its tower, or its rotor facing the wind) shows what it gives
  now against what the wind allows and its rating, the wind at its hub and
  where from, the share the turbines upwind take, its site's exposure (or
  the stronger sea wind offshore), when it is becalmed or stopped by a
  storm, the farm it is cabled to, or a warning that it is cabled to none.
  A click on a farm substation shows the whole farm: turbines, output now
  and in this wind, the share of the rating the wind allows, turbines rated
  above the substation, a trip, no turbines cabled or no line to the grid.
  Both show the building cost and yearly upkeep (the role's share of it,
  `UtilityCosts.UpkeepBp`) and a button to pull it down. The solver keeps
  each turbine's reading for it (`UtilityStatus.WindTurbines`: the free hub
  wind, the wake share and the output, from `WindFarms.Readings`, and its
  farm) and the wind it solved with (`UtilityStatus.Wind`); none of it is
  saved, the next solve rebuilds it.

Issue #246 ("Power: wind plants": a wind turbine facility whose output
follows the simulated wind) is covered by the above: the turbine types and
their costs in `UtilityCatalog` (building cost, upkeep by role, staff share
in `UtilityCosts.Staff`; the economy of facility types lives in the
catalogue, not the ruleset, for every utility), output by the wind at the
hub through the power curve, and the panel.

Not yet: a dearer price for cables on the sea bed, floating foundations for deep water,
visual impact on land value (only the noise counts), a clearance from
airports (there are none yet), wakes that depend on whether the upwind
turbine is turning, and turbines that wear and need repair.

### Gas, coal, nuclear, biomass and large hydro plants (issue #247, 28 November 2026)

Plants the grid dispatches, unlike sun, wind and rivers, whose output is
what the weather gives (`Core/Utilities/PowerPlants.cs`, `OutputProfile.Dispatched`
and `OutputProfile.Reservoir`). Sized for a town's 60 kV and 15 kV networks:

| Type | Rating | Line | Fuel, efficiency | Min load, ramp | Site |
|---|---|---|---|---|---|
| `power.gas_ccgt` combined cycle | 50 MW | 60 kV | gas, 52 % | 40 %, 4 %/min | anywhere (air-cooled) |
| `power.gas_peaker` gas turbines | 20 MW | 15 kV | gas, 35 % | 30 %, 20 %/min | anywhere |
| `power.coal` | 50 MW | 60 kV | coal, 36 % | 40 %, 2 %/min | by water (cooling) |
| `power.nuclear` small modular reactor | 60 MW | 60 kV | uranium, 33 % | 50 %, 1 %/min | by water (cooling) |
| `power.biomass` | 10 MW | 15 kV | wood chips, 28 % | 40 %, 3 %/min | anywhere |
| `power.oil` steam plant (issue #428) | 40 MW | 60 kV | fuel oil, 38 % | 30 %, 5 %/min | anywhere |
| `power.large_hydro` powerhouse | 40 MW | 60 kV | reservoir water | 10 %, 50 %/min | fresh water |

- **Merit order.** Every power source has a place in the order
  (`UtilitySource.Merit`, cents a MWh): sun, wind, rivers and waste at 0;
  a plant at its fuel through its efficiency plus EU emission allowances
  (€80 a tonne of CO₂; gas 202 g and coal 341 g a kWh of fuel, biomass
  neutral); large hydro at a water value of €15 a MWh; grid connections at
  the ruleset's bulk electricity price. `PowerSolver` pushes the flow from
  the cheapest sources first and adds the dearer ones a merit at a time,
  each only for what is still wanted, as far as the lines allow (a cheap
  plant behind a small line is made up by a dear one near the load). With
  the default prices: nuclear, hydro, the grid, biomass, combined cycle,
  coal, peakers. A plant dearer than the grid runs only when the grid
  connections are full or absent.
- **Ramp rates.** A plant can rise only by its ramp from what it gave at
  the last solve (every 10 game minutes); a cold plant comes on at its
  minimum stable load at once. It can always drop at once. The minimum
  load is not enforced while running: the solver may run a plant below it.
- **Fuel.** Gas plants are consumers on the gas network (within 150 m of
  their site, the high-pressure pipeline only since issue #254: a 4 bar
  main cannot feed their turbines; shed first in a gas
  shortage); when their gas did not arrive they give nothing at the next
  solve. Their gas is bought at the city gate with the town's; they pay
  only their allowances. Coal, uranium (1.5 and 0.2 cents a kWh) and chips
  (3 cents) are bought in, with the allowances, as fuel costs
  (`PowerPlants.MonthFuelCents`). Fuel oil (279 g of CO₂ a kWh) comes by
  road tanker at 4.6 cents a kWh, or at 4.0 through an oil products
  pipeline from a tanker jetty's tank farm (issue #428,
  `TankFarmPipelines.PlantNetwork`: a network reaching the plant and a
  tank farm whose pipes carry its full day's burn); a piped plant's place
  in the merit order and its bill take the pipeline price, and what it
  burns at each solve is booked on the pipeline's day (the rest, when the
  day is full, by road). Large hydro runs on
  `PowerPlants.ReservoirWater`: a lake's season until dams have reservoirs;
  issue #396 replaces it with the reservoir behind the plant's dam.
- **Emissions.** Fine particles at full output (coal 600 g/h, biomass 150,
  combined cycle 20, peakers 15) scaled by the plant's output; ground
  contamination round coal yards and fuel stores; noise from the boiler
  house and fans (105 dB(A), peakers 108) at 15 m; waste heat for district
  heating (`WasteHeatPermille`, issue #250).
- **State.** Each plant's output at the last solve and whether its gas was
  short (`PowerPlantState`), saved in `utilities.power-plants`.

Not yet: coal and chips delivered by rail and road as goods (they are
bought in), plants run below their minimum load (unit commitment), start-up
costs and times, plants derated when their cooling river runs low or warm,
thermal discharges into rivers, CO₂ shown in a panel, and selling plant
output to neighbours (#245).

### Battery and pumped-hydro storage (issue #248, 28 November 2026)

Plants that charge from cheap surplus and give it back when power is dear
or short (`Core/Utilities/PowerStorage.cs`, `OutputProfile.Storage`;
tested in `PowerStorageTests`):

| Type | Power | Energy | Round trip | Line | Site |
|---|---|---|---|---|---|
| `power.battery` lithium-ion containers | 20 MW | 40 MWh (2 h) | 88 % | 15 kV | anywhere |
| `power.pumped_storage` reversible pump-turbines | 40 MW | 320 MWh (8 h) | 78 % | 60 kV | fresh water |

- **Ratings.** `FacilityType.Capacity` is the power rating, the same
  charging and discharging; `EnergyWh` what it holds when full (energy it
  can give back); `RoundTripPermille` what comes back for what went in.
- **In the merit order.** It gives back at the grid's bulk price plus its
  wear (€5 a MWh for a battery, €2 for pumped storage;
  `PowerStorage.DischargeMeritCentsPerMwh`): after the grid connections,
  before combined cycle, coal and the peakers. So it takes the peaks the
  grid connections cannot bring in, covers a plant still ramping, and keeps
  the lights on in a grid cut while its charge lasts. It gives no more than
  empties it before the next solve (`DischargeAvailable`).
- **Charging.** Once every consumer is served, the solver lets each storage
  plant take what the sources cheaper than its threshold have spare
  (`ChargeBelowCentsPerMwh`: its discharge merit through its round trip,
  so a cycle never costs more than it saves; €92.40 a MWh for a battery,
  €79.56 for pumped storage at the default prices): sun, wind, rivers, waste,
  nuclear and hydro, never the grid, gas or coal. Dearer sources and other
  storage are held at what they already give, so no plant runs to fill a
  battery and no battery fills another; the lowest threshold charges first;
  it goes as far as the lines allow and never trips one. It does not charge
  during a rota cut, nor at the same solve as it gives power
  (`PowerSolver.Charge`, `PowerResult.SourceCharge`; `FlowNetwork.AddCapacity`
  holds the dearer sources back).
- **State of charge.** Watt-hours that can be given back: charging adds
  what it takes through its round trip, giving power takes away what it
  gives, over the time since the last solve, between empty and full
  (`PowerStorage.Step`). A new plant starts empty. Saved with the plant
  (`PowerStorageState`: stored energy, what it holds now, what it gave and
  took at the last solve) in `utilities.power-storage`.
- **For dams (#396).** Pumped storage is the same facility at a reservoir:
  `PowerStorage.EnergyRatingWh(x, z, type)` gives what it can hold where it
  stands: its type's rating away from a dam; at a dam (#396, built) the
  reservoir's live water across its head, the stored energy follows the
  water in it and pumping fills it (see "Electricity" in [DAMS.md](DAMS.md)).
- **Costs.** Building cost and the producers' upkeep (3 % a year), staff
  (half a visiting technician for a battery, 6 for pumped storage). The
  energy it charges with is what the town's sources (or connections, if a
  ruleset makes the grid cheap enough) gave, so it is paid for there.

Not yet: a panel line with the state of charge (it is in `PowerStorageState`
for the facility panel), a price that varies through the day (with a fixed
bulk price a battery charges only from the town's own cheap surplus),
self-discharge, cells that wear out after so many cycles, battery fires,
storage that holds back charge for an expected peak (it gives whenever it
is the cheapest left), and selling stored power to neighbours (#245).

### The national grid at 150, 220 and 400 kV (issue #249, 28 November 2026)

Above the town's 60 kV network, the transmission grid ("muito alta tensão"
in Portugal; `Core/Utilities/Transmission.cs`, tested in `TransmissionTests`):

| Type | Voltage | Rating | Cost |
|---|---|---|---|
| `power.vhv_150_overhead` line | 150 kV | 200 MW | €350k/km |
| `power.vhv_150_cable` cable | 150 kV | 180 MW | €2M/km |
| `power.vhv_220_overhead` line | 220 kV | 400 MW | €450k/km |
| `power.vhv_220_cable` cable | 220 kV | 350 MW | €3M/km |
| `power.vhv_400_overhead` line | 400 kV | 1.5 GW | €800k/km |
| `power.substation_150` | 150/60 kV | 2 × 63 MVA | €9M |
| `power.substation_220` | 220/60 kV | 2 × 126 MVA | €14M |
| `power.substation_400` | 400/60 kV | 2 × 170 MVA | €25M |
| `power.substation_400_220` autotransformers | 400/220 kV | 450 MVA | €30M |
| `power.substation_400_150` autotransformers | 400/150 kV | 450 MVA | €28M |
| `power.grid_150`, `power.grid_220`, `power.grid_400` connections | 150, 220, 400 kV | 200 MW, 400 MW, 1.5 GW | requested |

- **Across levels.** Lines join only points of their own voltage;
  substations are transformers between two levels, so the solver carries
  power from a 400 kV connection through a 400/60 kV substation to the
  60 kV lines like any other link, up to the substation's rating (past it,
  it trips). Nothing else taps a transmission line (`ServiceConnections`
  off): buildings and plants hang on 15 kV and below as before.
- **Losses by voltage.** Every power line has a loss at full load per km
  (`Transmission.LossPpmPerKm`, held in `LineType.LossMmPerKmAtCapacity`):
  5 %/km at 400 V, 0.5 %/km at 15 kV, 0.15 % at 60 kV, 0.06 % at 150 kV,
  0.045 % at 220 kV and 0.02 % at 400 kV, scaling with the square of the
  load. `Transmission.LossWatts` sums them over a solved network, integer
  so the same on every machine; the total is `UtilityStatus.Power.Losses`.
- **The state's.** These lines and substations stand on the
  `power.transmission` layer, which every shipped ruleset gives the state.
  The state builds and pays for them (nothing on the city's budget), and
  only an office holding `state.grid` may ask it to (god mode): the
  utility tool sends `BuildUtilityLineCommand` and
  `PlaceUtilityFacilityCommand` with `AsState` when the player's office
  holds it, and the commands then need `state.grid` instead of
  `utilities.build` (`IWorldGovernedCommand`). The same holds for any power
  layer a ruleset gives the state (Portugal's 60 kV and 15 kV), so god mode
  can build those too; without `AsState` such work is refused as before.
  The utility tool's preview decides by the same rule
  (`UtilityEditor.PreviewLine` and `PreviewFacility`, through
  `Transmission.IsStateWork`), so what the command would accept can be
  clicked (issue #606). Cables and mains laid under roads go the same way
  (`LayRoadUtilityCommand` with `AsState`, checked by
  `UtilityEditor.CheckRoadModule`), so god mode lays Portugal's 15 kV road
  cables. A road holds one module of each utility, so the check covers what
  already lies there as well as what is laid: replacing or taking out the
  state's module needs the state too, whatever rating is sent.
- **Not the town's to take out** (issue #818). What the municipality may not
  build, it may not destroy: any line or facility on a layer another level
  keeps (`Transmission.StateOwns`, every utility; grid connections and
  transmitters are the player's, as when building). Only the scenario
  editor, or a command sent with `AsState` from an issuer holding
  `state.grid` (the command asks for it whenever something of the state's
  would go; the flag alone does nothing), may:
  - `RemoveUtilityCommand`: refused with building's words. Taking out the
    town's own facility leaves the state's lines on it, ending at a joint.
    The utility remove tool, the solar and wind panels' "Pull down" and the
    area bulldoze say so, or leave the item out, before the click.
  - Rebuilding a road (`SetCrossSectionCommand`: upgrades, lanes, speeds)
    goes through, but **keeps** the state's buried line, and adds none: the
    line is relaid with the road, so a town can still rebuild its streets.
  - Bulldozing a road or tunnel with such a line under it is **refused**
    (there is no road left to keep it under), as is a roundabout whose ring
    would not carry it on, and removing, moving or clearing a structure
    whose deck roads hold one. The road, roundabout and prop tools and the
    junction panel say so first. Console commands that do not act as the
    state are refused like a town's.
  - Left to the water: a dam's reservoir takes what it covers, the state's
    lines, facilities and roads included (`DamClearing`): the dam's approval
    is where that is weighed. Expropriation and disasters remove no
    networks. A landmark's own pipe and cable bridges still go with it, and
    a utility gallery goes only when empty. There is no undo.
  Grid connections stay the player's to request where the national grid
  reaches the map; what they bring in is bought as at 60 kV
  (`UtilityCosts.SupplyLayer`).
- **Drawn.** Lattice pylons grow with the voltage (22, 32, 40 and 50 m
  tall, 300 to 450 m apart, wider bases) and the wires hang tauter and
  higher above the ground (7, 7.5, 8 and 9 m; `OverheadSpans.SupportHeight`,
  `SupportSpacing`, `SupportWidth`, `PowerClearance`). The switching yards
  and substations have models in `core.europe-utilities`
  (`Tools/assets/europe_utilities.py`), and the lines stand on pylon models
  by voltage (132 kV for 60 kV, then 150, 220 and 400 kV;
  `UtilityView.SupportOf`), the wires hanging from their arms.
- **Saved.** Nothing new: lines and facilities are saved as before, by type id.

Not yet: losses drawing extra supply from the sources and costing the
buyer (they are reported, not yet added to the demand), double circuits,
a load flow with voltages and reactive power, N-1 security, the national
grid's own lines crossing the map from edge to edge, and big plants
connecting straight at 150 kV and up.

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
    Gas wells (20 MW, issue #256, `GasWells`) on the map's own natural gas
    feed the mains too, drawn on before the city gate: see "Gas wells" in
    [GEOLOGY.md](../GEOLOGY.md). An LNG regasification terminal (300 MW,
    issue #428, `Regasification`, `gas.regasification` on the 20 bar
    pipeline, drawn as the ports pack's tank farm) feeds it from the
    tankers when an LNG jetty stands within 2 km, after the city gate in
    the merit order; see "Tankers and their terminals" in
    [TRANSIT.md](../TRANSIT.md).
  - **Fibre:** exchanges (20 000 premises) where the operators' backbone
    reaches the map, cables of 96 and 288 fibres (on a 1:32 split, 3 072 and
    9 216 premises), drawn or as ducts under roads (`road fibre on`).
  - **District heating:** a 30 MW gas-fired boiler plant and a 10 MW biomass
    plant, and pre-insulated pipes of 100 to 400 mm (2 to 31 MW), drawn or
    under roads (`road heating on`).
- **Ownership** from the ruleset's `gas` (`transmission`, `distribution`),
  `telecom` (`backbone`, `access`) and `heating` (`production`,
  `distribution`); the municipality may always build heating plants.
- **Who builds the 20 bar tier** (issue #607). The steel pipeline
  (`gas.steel_300`) and the LNG regasification terminal
  (`gas.regasification`) stand on `gas.transmission`, which every shipped
  ruleset gives the state. They go the same way as the national power grid
  ("The state's" below): an office holding `state.grid` (god mode) asks the
  state, which builds and pays (`Transmission.StateBuilds`, `AsState`); a
  line can also be asked of the state by the mayor (`LobbyForGridCommand`);
  otherwise it is refused. Where a ruleset gives the layer to the town, the
  town builds it itself. City gates stay the player's to request. The
  regulating station and the mains are on `gas.distribution`, whose owner
  decides who builds them.
- **Gas distribution run privately** (France and Portugal,
  `gas.distribution = "private"`). A ruleset's `private` owner counts with
  the state (`Rules.UtilityRulesOf`), and no private operator builds
  anything on its own. So the 4 bar mains, drawn or under roads, the 20/4
  bar regulating station and gas wells go the state's way too: an office
  holding `state.grid` (god mode) builds them, at no cost to the city. In a
  normal game the town cannot build them ("The national operator builds and
  runs this"); the mayor may ask the state for a drawn main
  (`LobbyForGridCommand`; there is no request for a road main or a
  regulator). Not yet: a private operator that lays its own network.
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
- **Waste heat** (issue #250, `Core/Utilities/WasteHeat.cs`, tested in
  `WasteHeatTests`): a 20 MW **waste heat exchanger** (`heat.waste_heat_exchanger`,
  in the District heating menu) feeds the heating network with the heat of what
  stands within 300 m of its site (edge to edge), up to its rating:
  - thermal power plants, by what they generate at this solve times their
    `FacilityType.WasteHeatPermille` (the waste-to-energy plant: 2 W of heat
    a watt of power; thermal plants of #247 set their own); idle or cut, none;
  - industry, 40 % of the electricity its powered buildings draw, so it
    follows the shifts, weekends and outages.
  The season acts through demand: in winter the buildings take all the
  exchangers have, in summer only their hot water. Each source's heat goes
  once, exchangers and sources taken in entity order, plants before industry,
  so the share is the same on every machine. It is worked out afresh at each
  solve from the power result, so nothing new is saved (the exchanger is a
  utility facility like any other). No fuel; half a technician's time.
  Heating sources are dispatched in merit order (`WasteHeat.HeatMeritCentsPerMwh`,
  the solver's merit order of #247): waste heat first (free), then biomass
  (about €35 a MWh of heat), then gas boilers (about €65), so a boiler burns
  only for what the exchangers cannot give.
  Not yet: heat pumps for low-grade heat.
- **Pipe losses and boiler gas** (issue #251, `Core/Utilities/DistrictHeating.cs`,
  `Simulation/Utilities/UtilitySystem.Heating.cs`, tested in `DistrictHeatingTests`):
  - Every heating pipe (drawn or under a road) loses heat to the soil by its
    length, its bore (taken from what it carries: 100 mm 2 MW to 400 mm
    31 MW) and how much warmer the water is than the ground: a flow and
    return pair of series-2 pre-insulated pipes loses 0.24 + 0.00125 × bore
    W/m·K (0.49 for 200 mm). The water runs at 70 °C (return 40 °C) when
    only hot water is wanted and 4/3 of a degree hotter for each degree below
    15.5 °C, up to 110 °C (the return rising a quarter as fast); the soil at
    pipe depth follows the air at a third of its swing about 10 °C. So a
    kilometre of 200 mm pipe loses about 30 kW at 0 °C and 20 kW in summer:
    more in winter, but a larger share of the heat sent out in summer.
  - The losses do not depend on the flow: each pipe the plants reach draws
    them, half at each end, as a consumer shed after every building. The
    plants send out what the buildings take plus the losses (the boilers burn
    for them too); `UtilityStatus.HeatLoss` holds what was lost at the last solve.
  - The gas boiler plant (`FacilityType.Fuel` gas, 92 % efficient) is a
    consumer on the gas network within 150 m of its site's edge, for what its
    heat output takes (shed after the homes' own gas, before public
    services'). District heating is solved first, then gas; a boiler that no
    gas main reaches, or that the gas network sheds or cannot feed, is taken
    out and the heating solved again without it, so waste heat, biomass and
    boilers that have gas carry the network, and the buildings they cannot
    reach go cold. Its gas comes through the city gate and is bought there;
    it pays its CO2 allowances as a gas power plant does.
  - Worked out afresh at each solve from the weather and the networks:
    nothing new is saved.
- **Gas pressure tiers; industry and power plants** (issue #254,
  `Core/Utilities/GasPressure.cs`, `Simulation/Utilities/UtilitySystem.GasPressure.cs`,
  tested in `GasPressureTests` and `GasPressureSystemTests`):
  - Two pressures, one network: the steel **pipeline** (the transmission
    layer) runs at 20 bar, the polyethylene **mains** (drawn or under roads)
    at 4 bar. Every gas point and road junction has a node for each; a line
    joins the nodes of its own pressure, so a pipeline and a main that meet
    at a joint or junction do not join there.
  - A **pressure regulating station** (`gas.regulator`, 20/4 bar, 40 MW,
    8 m, €250k, in the Gas menu, on the distribution layer) joins them up to
    its capacity: lines of either pressure may end at either of its two
    ends. Every gas source (the city gate, a gas well of issue #256) meters
    and regulates at its own site: it feeds the pipeline and, up to what it
    supplies, mains laid from its site, so a town of mains around its gate
    needs no station. The solver's links run both ways (a regulator does
    not stop gas going back up; with sources only at the gates and wells,
    it does not matter yet).
  - **Who takes which.** Homes, shops, public buildings and the district
    heating boilers take gas from a main. Gas power plants take it only
    from the pipeline within 150 m of their site (their turbines need its
    pressure); one that only a main reaches is short of fuel. Industry takes
    it from a main within reach, else straight off the pipeline through its
    own metering station.
  - **Industrial demand.** Besides its heat, industry burns process gas
    (kilns, furnaces, dryers, steam): 1.5 kW a job on a week's average
    (`GasPressure.ProcessWattsPerJob`, about 13 MWh a year), following the
    shape of its electricity over the shifts and weekends but not the
    weather; it burns it even where district heat warms the buildings.
  - **Saves.** Tiers are worked out from the line types at each solve.
    `utilities.networks` version 2 has the same format; reading a version 1
    save places a regulating station at each joint or junction where the
    pipeline met a main and no source or station stood
    (`UtilitySaveSection.PlaceRegulatorsWherePressuresMeet`), on the joint
    itself, so the town's gas flows as before; taking it out leaves the
    lines. A version 1 gas power plant fed only from a main is short of fuel
    until a pipeline reaches it.
  - Not yet: more tiers (the national 84 bar grid stays off the map, behind
    the city gate; no 1 bar service tier), pressure falling along a line,
    and a gas cut stopping a factory (only its rent and value drop).
- **Models** in `core.europe-utilities`: city gate, regulating station,
  exchange, boiler plant, biomass plant, waste heat exchanger.
- Not yet: fibre needs no power at the exchange; street cabinets and
  splitters are folded into the cables.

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
  2009, television over broadband 2006, GSM 1991 until 2030, 3G 2001 until
  2025, 4G 2009, 5G 2019.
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
- **Phones in the street load the cells** (issue #253). Around each
  building some people are out at the busy hour (`Telecom.StreetPeople`:
  half a person per home, three per shop or office job, one per factory job,
  two per public job), and those who carry a phone (`Telecom.PhonePermille`:
  5 % in GSM's first years, 30 % after four, 70 % after eight, 90 % after
  twelve, everyone after twenty) take the best cell in reach whatever the
  building's own line. A twentieth of them are on line at the busy hour
  (`Telecom.StreetBusyHourPermille`) and share the cell with the homes on a
  mobile line, so a busy shopping street slows the mobile internet of the
  homes around it. What the phones get (`TelecomAccess.StreetMobile`,
  `StreetKbps`) is summed in `TelecomTotals` (`StreetPhones`,
  `StreetNoSignal`, `AverageStreetKbps`) and shown by the console `telecom`.
  Recomputed in every solve from what is built, so nothing new is saved.
- **2G and 3G switch off by default:** 3G (`umts_until`) in 2025 and 2G
  (`gsm_until`) in 2030, European averages; a ruleset moves them, or keeps
  them on with `0`. A mast stops carrying a generation switched off; homes
  and phones that only it reached lose their signal and fall back on
  whatever else reaches them (`Telecom.MobileSwitchedOff`; the console
  `telecom` lists what is off).
- **Mobile coverage in the streets** (issue #578): a map mode of its own
  (`UI/Hud/PhoneCoverageOverlay.cs`) tints every street, footway, cycle
  track, tram track and railway of the traffic network (not parking bays),
  and every monorail beam, cable car rope and ferry way over the water, by
  what a phone gets there at the busy hour: no signal, calls only (2G
  before data), under 2 Mbit/s, 2 to 30, 30 to 100, and 100 Mbit/s or more,
  with a `MapLegend` of those bands and a note of the share of the streets
  each generation reaches best and of the phones in the street with no
  signal. A phone there takes the best cell in reach and its share of how
  full the last solve left that cell (`Core/Utilities/TelecomCoverage.cs`,
  over `Telecom.BestCell` and `Telecom.CellShare`, which the solve uses
  too; the solve hands back each cell's users), so a street whose cell the
  shops around it fill shows slow. A derived number layer of 16 m cells
  (`phone-coverage`), redrawn when the networks are solved again or the lanes
  change; nothing is saved.
- **Phones travelling load the cells** (issue #578). At every solve each
  agent on the move in traffic (`Simulation/Utilities/TelecomTravellers.cs`,
  in agent id order, where it last stood on its lane) is a
  `TelecomTraveller`: a pedestrian, cyclist or car stands for its household
  trip's weight (one when it is not a household's), a bus, tram or train for
  the riders on board times the real trips each rider stands for (its crew
  left out), any other vehicle for one. Of those people the ones carrying a
  phone (`Telecom.PhonePermille`) load the best cell where they are with a
  twentieth on line at the busy hour, as the street's phones do, so a jam or
  a full train slows the mobile internet of the homes around it. The sums are
  whole numbers added per cell, the same in any order. Rebuilt at every
  solve from the traffic as it stands (which is saved), it changes no
  motion, so nothing of it is saved. The map mode's note counts these
  phones too.
- Not yet: riders of monorails, cable cars and ferries (they are not traffic
  agents) and the outside world's summed traffic do not load the cells; no wellbeing effect of its
  own for a phone without a signal (it is felt only through the homes'
  broadband); the player pays for masts as for any facility.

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
  state lines and works, and outside connections, cost the city nothing
  to keep; regional (intermunicipal) ones cost it the ruleset's
  `regional_networks.cost_share` of their upkeep and running (issue #578;
  0 when left out). The utilities panel's costs line says how much of the
  month is that share when the ruleset sets one (`UtilityMonthlyCosts.RegionalCents`).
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
- **Fuel:** heat from biomass plants (85 % efficient, 3 cents a kWh of
  chips); gas boilers (92 %) burn gas from the network, bought at the city
  gate, and pay their CO2 allowances (#251); a waste-to-energy plant burns the city's
  waste, and a waste heat exchanger passes on heat that would be lost (#250).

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

### Concession contracts (28 November 2026)

A municipal layer handed to a concessionaire (`utility operator <layer>
concession`, `SetUtilityOperatorCommand`) runs under a contract
(issue #243; `Core/Utilities/UtilityConcessions.cs`, pure C#, tested in
`UtilityConcessionsTests`; run by `UtilityConcessionSystem`).

- **Terms** come from the ruleset's `concessions` table (see
  [RULESETS.md](../RULESETS.md), "Utility concessions"): term (25 years),
  rent (5 % of billing), service standard (95 % of connected customers
  served), penalty (10 % of the month's billing), compensation for an
  early end (10 % of a month's billing for each month left), months below
  the standard that make default (6) and whether it renews. A layer's
  `UtilityLayerRule.ConcessionRentBp` (0 or more) overrides the rent. A
  contract keeps the terms it was signed under.
- **Each month**, when the calendar month is over, the contract is
  settled: the concessionaire's billing is the month of what buildings
  used at the last solve on the bill line its layer sends (low voltage
  electricity, water distribution water, sewage collection sewage, gas
  distribution gas, heating distribution heat; each home of a block its
  share, firms their premises, as `UtilityBilling` bills). It pays the city
  its rent (`concession:rent`, counted as revenue for the debt limit) and,
  when fewer of its network's connected customers are served than the
  standard asks (power on, water at good pressure, sewage and storm water
  draining, gas and heat on, broadband as fast as expected), the penalty
  (`concession:penalties`). Layers that bill nobody (bulk mains, treatment,
  medium voltage) pay no rent or penalties yet.
- **End of the term:** renewed for another on the same terms, unless the
  ruleset says not to or the concessionaire is in default; otherwise the
  layer returns to direct operation.
- **Taking it back early** (`utility operator <layer> direct`) pays the
  concessionaire compensation (`concession:compensation`), refused when the
  city cannot afford it; nothing when it is in default.
- **Saved** in `utilities.concessions` (see [SAVES.md](../SAVES.md)). A
  layer under a concession without a contract (an older save) gets one
  signed in the month it is next stepped.
- `utility operator` lists each contract: its end, terms, last month's
  service, rent and penalties paid, and what buying it out costs now.
- **Not yet:** the ruleset's `concession` approval (who must approve
  handing a layer over) is not asked; there is no tender or choice between
  bidders, no tariff cap separate from the ruleset's tariffs, no
  notification when a contract renews, ends or is penalised, and no panel
  beyond the console.

### Trade with the neighbours (issue #245, 28 November 2026)

The city can buy electricity and water from neighbouring municipalities
(#334, `NeighbourSet`) and sell them its own (`Core/Utilities/UtilityTrade.cs`,
pure C#, tested in `UtilityTradeTests`; booked by `UtilityCostSystem` and
`UtilityTradeSystem`).

- **Interconnectors.** Every electricity or water outside connection into a
  network the city runs itself (`UtilityCosts.CityBuys`) is an
  interconnector with one neighbour: the one whose land it stands on (an
  invented map's neighbours lie under the governed municipality's edge),
  else the one whose boundary is closest (`UtilityTrade.NeighbourAt`). A
  connection placed at the map edge so reaches the neighbour beyond it. Its
  capacity is the one agreed with the operator, else the catalogue's.
- **Contracts** (`trade sign`, `SignTradeContractCommand`): with one
  neighbour, for electricity or water, to import or export, up to a
  capacity (W or mL/s), for 6 to 120 months, at the price the neighbour
  offers when signed, which then holds for the term. There must be an
  interconnector of that utility towards the neighbour. `trade end` ends one
  early, with no penalty yet; at the end of its term a contract ends.
- **Offers** (`UtilityTrade.Offer`): prices follow the ruleset's bulk
  prices (`road_costs.bulk_supply`). A neighbour pays 85 % of them for what
  it buys and asks 95 % for what it sells, each neighbour up to 4 % either
  way (from its number), and each year of term beyond the first is 1 %
  better for the city, up to 4 %. A neighbour contracts for at most 300 W
  of electricity or 1 mL/s of water per resident in each direction (about
  half of what its people use), less what it already has under contract.
- **What flows.** After each solve, what came in through a neighbour's
  interconnectors is bought under its import contracts first, in the order
  signed, each up to its capacity; the rest is bulk supply as before. The
  city sells its spare (what its own plants, and works that give drinking
  water, could have given less what they gave; raw-water intakes and
  connections do not count) under its export contracts in the order signed,
  each up to its capacity and as far as the interconnectors towards that
  neighbour have room left by what came in through them.
- **Money.** What is bought under contract is a monthly cost
  ("Electricity and water bought from neighbours", `utilities.trade`) and
  comes off the bulk supply cost it replaces; what is sold is received when
  each calendar month ends (`trade:utilities`, "Electricity and water sold
  to neighbours"). Both at the rate of the last solve, as bulk supply is.
- **Saved** in `utilities.trade` (see [SAVES.md](../SAVES.md)); what the
  contracts carry is worked out again by the next solve.
- **Not yet:** exports are worked out after the solve, so they do not load
  the plants (their energy and fuel costs do not rise) nor the lines between
  them and the interconnector, and the solver still does not prefer the
  city's own plants to bulk supply; there is no take-or-pay, early-exit
  penalty, renewal, or a neighbour proposing contracts or changing its
  prices with its own supply and demand; gas and heat are not traded;
  there is no panel beyond the console.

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
