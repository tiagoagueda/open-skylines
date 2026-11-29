# Traffic design

How vehicles and pedestrians move: lanes and turns, routes, junctions,
gridlock, and the hybrid engine. The road design (cross-sections, presets,
rules) is in [NETWORKS.md](NETWORKS.md); the roadmap
([ROADMAP.md](../ROADMAP.md)) says when each piece lands. Decisions are dated;
open points are marked **Open**.

The mechanics follow [A/B Street](https://github.com/a-b-street/abstreet)
(Apache-2.0): lanes and turn movements, queues on lanes, turn requests at
junctions, "don't block the box" reservations, and its discrete-event
movement. The code is our own C#; no A/B Street code was ported, so no
Apache-2.0 notice is needed yet. If code is ever ported, the ported files keep
their notice and we ship A/B Street's NOTICE text (see the roadmap).

## The interface with the road code

Traffic never reads road entities. It moves on a `TrafficNetwork`
(`Core/Traffic/TrafficNetwork.cs`), which the road and lane code builds with a
`TrafficNetworkBuilder` and rebuilds when roads change:

- **Intersections**: a position and a control (uncontrolled, stop signs,
  signals).
- **Lanes**: kind (driving, bus, bike, parking, sidewalk, shoulder), the
  intersections at each end, a centre line as a `Polyline` in map metres, a
  speed limit (and a lower one for heavy vehicles where the ruleset's road
  class gives one: lorries, buses and coaches keep to it), and an optional
  road id for the road code's bookkeeping.
  Vehicle lanes are one-way, from `From` to `To`; sidewalks are walked both
  ways.
- **Turns**: from the end of one lane to the start of another (vehicles), or
  between two sidewalk ends (crosswalks and corners, walkable both ways), with
  a path through the junction. `Build()` works out which turns conflict:
  vehicles merging into the same lane, or paths that cross; turns from the
  same lane never conflict, pedestrians never block each other, corners
  conflict with nothing.

Traffic side is respected by whoever builds the network: lanes sit on the
right or the left, and the turn classifier (straight, left, right, U-turn)
works from headings, so it is the same either way. `GridNetwork` is a small
reference builder (a street grid) used by the tests and the demo until the
lane model from the roads exists.

Control is a setting on a built network (`SetSignals`, `SetStopSigns`,
`SetUncontrolled`), since the player edits it in place.

### Traffic on the player's roads (21 November 2026)

`TrafficSystem` runs after `LaneNetworkSystem`. Whenever the roads' lane
network is replaced (after any road edit), it converts it with
`TrafficNetworkAdapter.Build` (from the roads thread) and calls
`TrafficSim.Rebuild`, which carries the traffic across:

- lanes are matched by `Lane.RoadId`, the road lane's stable key;
- every agent keeps its id, its place (scaled to the new lane's length;
  agents inside a junction move to the start of the lane they were turning
  into) and its destination, and gets a new route;
- agents whose lane or destination was removed, or that have no way left,
  are dropped and counted in `TrafficStats.EditRemovals`;
- junction requests start over; freight follows its trucks across, and is
  bound to the new traffic at once (`TrafficFreightCarrier.FollowTraffic`,
  #540), so vans and lorries arriving in the next minutes still stand at the
  kerb, use bays and keep delivery windows (before, that waited for the next
  hourly dispatch);
- level crossings with their barriers down and lanes barred at movable
  bridges stay so, matched by their lanes' road keys, for the new traffic's
  first step (#540): the bridges set theirs before the traffic steps and the
  trains' service after it, so without this nobody would be held there for a
  tick. A barrier nobody sets again in that step is lifted, so a crossing or
  bridge the edit took away keeps none.

`traffic demo` swaps the roads for a demo grid until `traffic clear`.
`traffic trips` adds random trips on the roads until households make their
own. **Open:** the ruleset's junction priority and crossing rule reach the
demo through the console, but networks built from roads still use the
defaults (`TrafficSystem.Priority`, `PedestriansFirstAtCrossings`) until the
scripting layer sets them.

## Routes

`Pathfinder` runs A* over lanes, with turns as edges. Costs are free-flow
travel times plus small penalties (left turn 3 s, U-turn 20 s, signals 6 s,
stop signs 4 s, a lane change 2 s; see Lane changes). Each travel mode uses its own lanes: cars driving lanes,
buses driving and bus lanes, bikes bike and driving lanes, pedestrians
sidewalks and shoulders, walking either way. Ties break by state number, so a
query always gives the same route. Whole trips across modes (walk, bike, car with parking, public
transport and the changes between them) are routed on one graph: see
[ROUTING.md](ROUTING.md) (issue #181).

### Hierarchical layer for large maps (issue #165)

`Core/Traffic/RouteOverlay.cs` is a multi-level overlay (the "customizable
route planning" idea) on any graph that implements `IRouteGraph`: numbered
nodes with a place on the ground, arcs with costs that may change. The map is
cut into square cells (500 m by default), grouped four by four into levels
(2 km, 8 km). A node is an entry of its cell when an arc from another cell
reaches it, an exit when it has an arc out. Each cell keeps a clique: the
cheapest cost inside the cell from every entry to every exit, worked out
over the cliques of the level below. A search follows plain arcs in the
cells of its two ends and crosses every other cell in one step, at the
highest level whose cell holds neither end, then unpacks those steps into
arcs by the same search that made the clique. Routes cost exactly what a
search of the whole graph finds; only which of equal routes wins can
differ.

`Pathfinder.Hierarchy.cs` puts one overlay per travel mode and speed on the
lane graph (lanes are nodes, turns and lane changes arcs, with the costs of
the plain search). A vehicle trip uses it when the network has at least
`HierarchyMinLanes` lanes (6 000) and its ends are at least
`HierarchyMinMetres` (3 km) apart; everything near the ends (the start
lane's own lane changes included) is the plain lane A*. Trips with banned
turns or a lane filter (trams, trains, trolleybuses), vehicles of a class
some turn or lane is closed to (a turn ban for lorries, issue #161: `Turn.ClosedTo`;
a lane lorries keep out of, issue #166: `Lane.ClosedTo`; both in
`TrafficNetwork.ClosedClasses`) and people on foot keep the plain search. A
turn ban for every vehicle takes the turn out of the network, so the layer
follows it. Whether the layer is used depends only on the query, so
runs stay deterministic.

Cliques are worked out lazily, when a search first crosses a cell, and kept
until the costs inside change: a lane's congestion moving to another step of
`Pathfinder.CongestionSteps` (shares about 12 % apart, so crossed cells count
congestion to within about 6 %; the ends count it exactly), water on a lane
or in a junction (the cells of the arcs it touches), or any junction's
control or toll (`TrafficNetwork.ControlRevision`: every cell). A clique is a
pure function of the costs at that moment, so the layer is a cache, never
saved, and a loaded game routes as the running one did. Snow and road wear
(`TrafficNetwork.SetSnowLoss`, `SetWearLoss`) slow the vehicles on a lane but
are not route costs (#446, checked 28 November 2026), so they need no
refresh; `PathfinderHierarchyTests.ALongRunningLayerFindsTheRoutesAFreshOneFinds`
holds the layer to that: a pathfinder that has routed through changing snow,
wear, jams and water finds the very routes a fresh one does. Anything made a
route cost later must mark the cells it touches stale in `Pathfinder.Refresh`.

Measured in .NET (28 November 2026, a busy machine): on a 200 km region of
country roads and 400 towns (100 000 nodes), a 40 km route settles 2 000
nodes instead of 22 000 and takes 4.5 ms instead of 41; on a 6 km city of
signalled blocks (28 000 lanes, a plain grid, the layer's worst case, as many
streets cross a cell's edge as its size allows) a route over 3 km takes 16
ms instead of 32. Working every cell out again costs about 4 s for the region;
it only happens cell by cell, as routes cross cells whose costs changed.
**Open:** cells cut along the network's natural seams (rivers, rail, the
edges of towns) rather than a square grid would shrink the cliques; working
cells out in parallel after a congestion measure; and the multi-modal graph
(issue #181) can sit on the same overlay through `IRouteGraph`.

### Live congestion (27 November 2026)

Routes for cars, buses and bikes follow measured lane speeds
(`Core/Traffic/LaneCongestion.cs`). Every 10 s of the movement clock
(`LaneCongestion.IntervalTicks`, at the end of a step whose tick is a multiple
of it) `TrafficSim` measures every road vehicle on a lane against the speed it
could go there (the same free speed it drives to, weather and snow included):
detailed vehicles by their speed, vehicles moved by events as stopped when
queued and free on a free run. Each lane's share of free speed moves halfway
from what it was to the new mean; a lane with nobody on it is free again. The
pathfinder divides a lane's free-flow time by that share, never below 0.2 (a
standing queue costs at most five times its free-flow time). Shares only slow
lanes, so the A* estimate stays a lower bound. Trams, trains and people on foot
keep free-flow costs. The measure reads only simulated state, never the traffic
map mode or anything drawn, so it is the same on every machine; it is saved with
the traffic (section version 3) and carried across road edits by lane key.

Re-routing: at the end of a lane, before asking for its next turn (after the
flood check), a road vehicle whose way ahead has a lane below half its free
speed looks for another way from where it is, and takes it only when it is at
least 15 % and 20 s quicker than the way ahead under the same costs, so drivers
do not swap back and forth. At most 16 such searches run in one tick
(`TrafficSim.JamSearchesPerTick`); the rest keep their way until their next
junction. New trips, trips put back after a road edit and the economy's drive
estimates use the same costs. **Open:** a red light stopping the queue at the
moment of the measure counts as slow (the blend softens it; the signal penalty
already counts waiting there); the share of slow lanes a driver is told about
(all of them, now) could depend on radio or navigation; tuning the interval
and thresholds against real counts.

### Expected congestion and commute times (issue #179)

Commuters choose a job, and between the car and the bus, from the traffic
they expect, not the queue at this instant (the economy hires at midnight,
when the roads are empty). `TrafficSim.CommuteCongestion` is a second
`LaneCongestion` with that expectation (`Core/Traffic/TypicalCongestion.cs`):
every 5 minutes of the movement clock (`TypicalCongestion.FoldTicks`, with
that tick's measure) each lane that had vehicles moves towards its live share
by 0.02 a vehicle, at most 0.2; lanes with nobody on them keep theirs. So busy
hours weigh most, a night of empty roads does not wash out the morning's
queue, and a lasting jam is learnt in about an hour of traffic. It is saved
with the traffic (section version 8; older saves start it from their measured
lane speeds) and carried across road edits by lane key, like the live one.

`TrafficTravelTimes` (the economy's `ITravelTimes`) gives two times:

- `DriveSeconds`: walk to the nearest driving lane (within 1 km), the quickest
  drive at the expected congestion (its own `Pathfinder` over the sim's
  network with `CommuteCongestion`), walk to the door. Mode choice's car time
  (`TransitDemandSystem`) uses it.
- `CommuteSeconds`: the better of that and public transport door to door
  (`TransitSeconds`, from `TransitDemandSystem.CommuteTransitSeconds`: walks,
  waits at the weekday 8:00 headways, rides and changes on the route graph;
  see [ROUTING.md](ROUTING.md) "Commute times"). The economy's job matching
  (45 minutes at most) and in-commuters use it.

Drives are cached per pair of (lane, 25 m stretch) and routed between the
stretches' middles, so a cached time depends only on where the ends are and on
saved state (expected congestion, water, snow, junction controls), never on
which query came first; the cache empties when any of those changes or past
200 000 pairs. The drives are routed at the traffic's daily copy of the
expected congestion (issue #550, `TrafficSim.DailyCommuteCongestion`): taken
once a day of the movement clock (`TypicalCongestion.IsDailyDue`, after that
tick's fold), saved with the traffic (section version 12) and carried across
road edits, so the cache lasts a day instead of emptying at every fold, and a
loaded game routes at the same copy. Before the first copy (a new game, an
older save) the expected congestion itself is used. Rounding the expected
congestion to steps of about 12 % was tried first: in a large city some lane
still changes step at about 200 of a day's 288 folds and a thousand lanes a
day change (`CoreBenchmarks.ExpectedCongestionInStepsOverDaysOfTraffic`,
20 000 lanes), so the cache would still empty all day. A drive between roads not joined at all
(no turn, lane change or road in common links their lanes: an island, a
piece of road on its own) is no way without a search (issue #441); before,
it searched every road reachable from the start. Many commutes to one place
(`TrafficTravelTimes.CommuteSecondsTo`, the economy's `ICommutesTo`) are one
search backwards from the place (`Pathfinder.ReachTo`, `Pathfinder.Reach.cs`:
the same lane, turn, junction, lane-change, water and access costs as `Find`,
without the route hierarchy, cut off at the commute's limit), read for every
home between the same stretches' middles. **Open:** whether a
job seeker has a car (the commute assumes the better of both); the time of day
of the trip (one expectation for all hours); accessibility and land value
still use the free-flow travel graphs (#117).

### Lorries (issue #166)

Lorries (goods vehicles over 3.5 t) drive in the car lanes and turns
(`TravelMode.Car`) as a class of their own, `VehicleClasses.Lorry`. The class
comes from the vehicle's profile: `AgentProfile.Class` names it (the rigid
`AgentProfile.Truck` and the articulated `TrafficFreightCarrier.Articulated`
are lorries, the delivery `Van` a car); a profile without one is a lorry when
it is at least 7.5 m long (`AgentProfile.HeavyFromLength`), as before.
`AgentProfile.ClassFor` gives it to everything that asks:

- **Routes and lanes.** The pathfinder takes the class on every search, first
  or rerouted. It never leads a lorry through a turn closed to it (turn bans
  for lorries, issue #161) nor onto a lane closed to it (`Lane.ClosedTo`), by a
  turn or a lane change; `TrafficNetwork.Allows(Lane, TravelMode,
  VehicleClasses)` is the lane check, `MayChange` and `ChangeToward` take the
  class too, so a lorry on the road never changes into a closed lane to
  overtake or to let others in. A lorry that starts on a closed lane may drive
  off it.
- **Which lanes.** The road class can keep lorries out of the overtaking lane:
  with `lorry_offside_ban_from` driving lanes or more one way (Portugal's and
  France's motorways: 3), the lane on the drivers' offside (the leftmost where
  traffic keeps right, mirrored where it keeps left) loses `VehicleMask.Lorry`
  in the lane graph (`Core/Traffic/LorryRules.cs`, `LaneNetworkBuilder`), and
  the traffic adapter closes its traffic lane to lorries.
- **Driving.** Their own size, acceleration and headway from the profile; the
  road class's `heavy_speed_limit` (`Lane.HeavySpeedLimit`); heavy for road
  wear (#154), air pollution and noise (#110) through `AgentProfile.IsHeavy`.
- **Routing** (#563). Routes and estimates for lorries, buses and coaches
  (the classes `Lorry` and `Bus`) cost each lane at its `heavy_speed_limit`,
  as they drive it, so a lorry leaves a motorway whose heavy limit makes a
  slower road quicker. The route layer keeps separate cells for heavy
  vehicles (`LaneOverlay.Heavy`), so a car's search and a lorry's never
  share one; reach searches for commutes (`Pathfinder.ReachTo`) follow it too.
- **Saved.** The class is saved with each profile (`traffic.agents` version 9);
  older saves tell lorries by length.

**Open:** weight limits on bridges and hauliers as agents (#301). Kerbside
loading (#182): a van or lorry unloading at the kerb with no loading bay
stands in its lane (`TrafficAgent.StandingUntil`, asked of
`TrafficSim.StandAtEnd` when it reaches its destination), and lorries keep to
districts' delivery windows; see docs/TRANSIT.md, "Freight". Lorry bans on a
road or a district: below.

### Lorry bans (issue #167)

Heavy-traffic bans keep lorries (`VehicleClasses.Lorry`; vans are cars) off
roads, as lane permissions. A ban is one of `Core/Traffic/LorryBans.cs`'s
`LorryBan` values:

- **No through lorries** (`ExceptAccess`, "except for access"): a lorry may
  drive in to load and unload at a place there and back out. Its lanes keep
  `VehicleMask.Lorry` and mark it access only (`NetLane.AccessOnly`, then
  `Lane.AccessOnlyFor` in the traffic network). The pathfinder charges a lorry
  `LorryBans.AccessPenaltySeconds` (600 s) for each turn or lane change from
  a lane that is not access only onto one that is: a through lorry takes a
  detour of up to ten minutes round the area, a lorry bound for (or starting
  in) it pays once whichever way it comes, and leaving costs nothing.
  `Pathfinder.SecondsAhead` counts the same penalty for the vehicle's class,
  so reroutes compare like with like. `Route.Seconds` includes it.
- **No lorries** (`All`): the lanes lose `VehicleMask.Lorry`, so the traffic
  lanes are closed to lorries (`Lane.ClosedTo`) as a motorway's overtaking
  lane is (issue #166): no route leads a lorry in, even to a place there.
  Shipments to or from a place reached only by such a road go in vans
  (`TrafficFreightCarrier.LoadsFor`, `Deliveries.SplitInVans`: 1.4 t each, so
  more vehicles). A lorry already on such a lane may drive off it.

Where a ban comes from:

- **A road** (a traffic order): `SetRoadLorryBanCommand(point, ban)` on the
  segment nearest the point, the traffic office's (`roads.traffic`; on the
  state's roads `state.roads`). Kept by the road's persistent id with the map
  (`TerrainMap.LorryBans`), saved in `traffic.lorry_bans`. In the junction
  panel each road that carries lorries has a lorry button (none, no through
  lorries, no lorries). A road split in two loses its ban (the halves are new
  roads); a road taken away drops it at the next save.
- **A district** (a policy, issue #318): the `lorry_ban` policy
  (`PolicyMechanism.LorryBan`, 1 no through lorries, 2 no lorries), enacted
  through politics and saved with the policies. A road is in the district its
  middle lies in. The state's roads (motorways and trunk roads by default,
  `RoadCosts.IsState`) are left open: a municipal policy does not close them.

A road takes the stricter of its own ban and its district's
(`LaneNetworkSystem.LorryBanOf`, read into `NetworkInput.Segment.Lorries`).
The lane network is rebuilt when `LaneNetworkSystem.LorryBanStamp` changes:
the roads' bans, the heavy-traffic policies in force and, while any is, the
district layer and the districts (repainting moves roads in or out). Lorries
already on their way keep their routes until they reroute. Trips of a class
some lane takes for access only keep the plain search, like closed classes
(`TrafficNetwork.ClosedClasses`). Everything is a function of the saved state,
so a loaded game builds the same lanes.

Dangerous goods in tunnels (issue #235) work the same way: a vehicle carrying
them has its load's tunnel restriction code as a class bit
(`VehicleClasses.DangerousB` to `DangerousE`), and a tunnel's lanes are
closed to the codes its ADR category keeps out; see "Dangerous goods" in
docs/TUNNELS.md.

**Open:** bans by time of day (night-time lorry bans) and by weight or axle
load (bridges, #301); signs drawn at a banned road's ends; the coarse freight
routing between towns (the economy's road links) does not see bans.

### Cyclists (28 November 2026)

Household trips whose mode choice (`Core/Transit/ModeChoice.cs`, run by
`TransitDemandSystem`) picks the bicycle become bike agents
(`HouseholdTraffic.TryHandOver`): the rider joins the nearest lane a bike may
use, rides with the `AgentProfile.Bike` profile (5.5 m/s) and is drawn on a
bicycle. The rules of where and how they ride live in `Core/Traffic/BikeRules.cs`
so every router (this pathfinder, the multi-modal route graph, bike sharing)
uses the same ones (issue #174):

- **Where.** Cycle lanes and tracks, and the carriageway of every road but a
  motorway. The lane graph takes `VehicleMask.Bike` off a motorway's lanes
  (`BikeRules.AllowedOn`, so no turn leads a cyclist onto one) and the traffic
  adapter marks their traffic lanes `Lane.NoBikes`; `TrafficNetwork.Allows(Lane,
  TravelMode)` is the lane-level check the pathfinder, turns and the lane
  locator use.
- **Which way.** A metre among cars counts for more than a metre on a cycle
  lane, the more the faster the cars (`BikeRules.MixedTrafficFactor`: 1 up to
  20 km/h, then 1.5 % more per km/h, at most 2.2; 1.45 at 50 km/h). The
  pathfinder divides a bike's lane speed by it, so routes take cycle lanes and
  quiet streets when the detour is modest. Only the cost changes: the rider
  still rides at its own speed, and a bike's `Route.Seconds` is its felt time.
- **Counted.** `TrafficStats` keeps rides that arrived and the metres ridden on
  cycle lanes and among cars (as each lane is left), saved in `traffic.agents`
  version 7. `BikeRules.CycleLaneShare` gives the share on cycle lanes.

Mode choice weighs cycling by the route over the streets with the same rules
(issue #177): the cycling layer leaves motorways out, takes the lane that feels
quickest between two junctions, slows the climbs and carries the mixed-traffic
factor as a comfort cost (see "Cycling for mode choice" in
[ROUTING.md](ROUTING.md)).

**Open:** cyclists keep to their lane (no overtaking each other,
no lane changes on a multi-lane road); bike parking at the ends; shared
footways; e-bikes and private scooters. Shared bikes and e-scooters (issue
#175, see "Bike and scooter sharing" in docs/TRANSIT.md) are chosen in mode
choice by people without a bike of their own but do not ride as agents yet.

## Movement: one model, two levels of detail

Decided direction (Tiago leans towards it, 19 November 2026): agents move
every tick where the player is watching and by events elsewhere. The engine
(`Simulation/Traffic/TrafficSim.cs`) is built so both share everything that
decides who goes where:

- every lane and turn holds an ordered **queue** of the vehicles on it;
- a vehicle **reserves room** on the lane after a junction before it may
  enter the junction, so it never stops inside the box;
- **junctions let agents through by request**, under their control rules.

On top of that, each lane or turn is either **detailed** or **coarse**:

- **Detailed** (moved every tick, at 30 Hz on the movement clock): vehicles
  follow the Intelligent Driver Model behind the vehicle or stop line ahead,
  looking two steps along their route; pedestrians walk at their own pace.
  The front vehicle asks for its turn within 20 m of the line (or its braking
  distance), so a green light lets it flow through without stopping.
- **Coarse** (moved by events, as in A/B Street): an agent entering a lane
  gets one event at the tick it would reach the end at free speed. Then it
  either waits behind its leader (woken when the leader leaves) or, at the
  front, asks for its turn. Its position for drawing is interpolated, never
  past the vehicle ahead.

Agents switch level when they cross into a lane of the other kind, or when
the detail area changes, without jumping. Tests check that trips take about
the same time either way.

**Weather.** Rain, snow, ice and fog slow road users and lengthen the gap
drivers leave. Once a tick, before the step, `TrafficSystem` reads the
simulated weather (the `WeatherNow` singleton, which is saved and changed only
by the weather system and commands, never what the sky shows) and hands the
traffic two numbers with `TrafficSim.SetWeather`: the speed factor
(`WeatherEffects.TrafficSpeedFactor`: 0.9 in rain, 0.8 in heavy rain, 0.65 on
snow, down to 0.6 in thick fog) and the headway factor
(`WeatherEffects.TrafficHeadwayFactor`: 1 + 2.5 times the speed lost, so 1.5
in heavy rain, 2 on snow). Cars, buses and bikes take the lower free speed
(both detailed and coarse, so free runs take longer too) and multiply their
IDM time headway by the headway factor. People on foot take half the speed
loss and no headway change. Trams and trains run as on a dry day (on rails,
signalled). Route estimates know the weather too (#563): the traffic passes its
speed factor to its pathfinder (`Pathfinder.WeatherSpeedFactor`), and every
route's seconds and `SecondsAhead` are divided by the mode's share of it
(`WeatherShareOf`: all for road vehicles, half the loss on foot, none on
rails). The factor is the same everywhere, so it changes how long a way
takes but never which way is quickest, and the route layer's cells need no
refresh. Snow lying on single roads and road wear are not in route costs
(see the hierarchical layer); the commute pathfinder (`TrafficTravelTimes`)
keeps dry-road times, as commuters plan for a usual day. The
factors carry over a rebuild after a road edit; with no weather yet the roads
are dry.

**The detail area is simulation state.** It changes only through
`SetTrafficDetailCommand`, never directly from the camera, so replays and a
future lockstep multiplayer see the same choices at the same ticks.

**The detail area follows the cameras** (issue #145) in the mode
`DetailMode.Views` (console: `traffic detail camera`). Detailed and coarse
movement give slightly different trip times, so where the camera is must not
reach the simulation directly. Instead:

- `Presentation/Traffic/TrafficDetailFollower` looks at this machine's
  enabled game cameras twice a second (the main camera, photo mode, a follow
  window: each gives one rectangle, up to four) and turns each into the
  ground it sees, cut to 1.5 km around where it looks, grown by one 64 m
  square and snapped outwards to whole squares (`Core/Traffic/DetailViews.Snap`).
  Only when that changes does it send `SetTrafficViewCommand`, so a small pan
  sends nothing and the command log stays short. A view the simulation has not
  taken (paused, the traffic replaced by a demo) is sent again after 5 s.
- The command carries its issuer, so each player only replaces their own
  views. `TrafficSim.Views` keeps every player's rectangles, by player number;
  a lane or turn is detailed when its middle is inside **any rectangle of any
  player** (the union, not the bounding box, so two players far apart do not
  detail the whole map between them).
- The views are simulation state: saved with the traffic (flagged in the
  saved mode's top bit, so the layout needs no new version), copied across a
  road edit's rebuild, kept in every mode. Every machine applies the same
  commands at the same ticks, so a replay or a lockstep peer details the same
  lanes whatever its own camera shows.

New games still start with everything detailed; switching to the camera
(`traffic detail camera`) is a console choice until there is a setting or a
size threshold for it (**open**).

### Queues (#553, #554, 28 November 2026)

Every lane and turn keeps its vehicles in a queue, front first
(`TrafficSim.Queues.cs`). Each vehicle also knows its place in its queue
(`TrafficAgent.QueueIndex`), so finding the vehicle ahead (car following,
keeping clear, lane changes) is a lookup, not a search of a queue that may
hold 150 cars on a motorway. Every change to a queue goes through
`QueueInsert`, `QueueRemoveAt` and `QueueSet`; places count from a base per
queue that moves when the front leaves or a vehicle joins at the front, so
those, the commonest changes, renumber nobody, and a change in the middle
renumbers those behind. A place is checked against the queue before it is
used and searched for when stale (after a load the queues are numbered
again), so the answer is always the queue's own and runs stay deterministic.

A vehicle moved by events is as far along as the one ahead lets it be, so
`CurrentDistance` walks its queue from the front. The simulation keeps doing
that, exactly; drawing, sounds and the camera targets ask instead for
`DrawDistance` / `GetDrawPose`, which work out a whole queue in one pass and
keep it until the traffic steps or a queue changes. The traffic presenter
also skips vehicles on lanes and turns outside the camera's view (their
outline grown by 30 m; trains, whose cars reach far behind the front, are
always drawn), and the vehicle sounds place only vehicles on lanes within
hearing (`TrafficSim.MayBeNear`).

## Junctions

A junction grants a waiting request when the control allows it, no
conflicting turn is in use, and (for vehicles) the lane after the turn has
room. Requests are served in the order they were made, then by agent id.

- **Signals** (`SignalPlan`): fixed-time stages, each with protected and
  permitted movements, followed by amber and all-red clearance, in
  movement-clock ticks with an offset for green waves. Nobody new enters on
  amber or red; permitted movements (left turns on a plain green) give way to
  waiting protected ones; pedestrians don't start crossing unless they can
  finish before the green ends. `SignalPlan.Opposing` makes a default plan
  for any junction: facing approaches share a stage, pedestrians cross
  whatever the stage leaves alone.
- **Stages the player sets** (issue #162). The junction panel lists the
  stages in force; the player picks one and sets its green, moves it
  earlier, removes it or adds one, and clicks each movement of each approach
  through off, protected (green arrow) and giving way (plain green;
  crossings are off or on). Every change sends the whole plan
  (`SetSignalStagesCommand`, movements named by points along their roads);
  it is kept on the node (`JunctionSignalStage`, `JunctionStageMovement`,
  saved in `core.junctions` version 5) and used whenever the junction has
  lights. `LaneNetworkBuilder.MakePlayerStages` finds each movement among
  the junction's; one named protected that conflicts with one already
  protected in its stage gives way instead, movements on roads that are gone
  are dropped, empty stages too, and with none left the game's stages come
  back. A movement in no stage never gets green. Each stage gets a minimum
  green (7 s, or the walk across its crossings if longer) and a maximum (twice
  its green, up to 120 s) for the two modes below.
- **Actuated and adaptive signals** (issue #162, `Core/Traffic/SignalControl.cs`,
  `Simulation/Traffic/TrafficSim.Signals.cs`). The junction panel and the
  console (`junction fixed|actuated|adaptive`) set the mode
  (`JunctionSettings.Mode`, `SignalPlan.Mode`). Fixed-time plans are a
  function of the tick, as before; the others keep a running state per
  junction (`SignalControl`), stepped at the start of every tick before
  pre-emption, started where the fixed-time plan is and saved
  (`traffic.signal-control`, docs/SAVES.md); a road edit starts them over.
  *Actuated:* detectors count, per stage, the vehicles within 40 m of the
  line heading for one of its movements (`TrafficSim.DetectorMetres`) and the
  people waiting to cross on it. A green runs at least its minimum; while no
  other stage is wanted it rests on green, always promising its minimum ahead
  (so people may start across); once another is wanted, it is extended 3 s at
  a time while its own detectors see traffic, up to its maximum from its
  start; then amber, all-red and the next stage in order that someone wants
  (the rest are skipped). *Adaptive:* stages run in order, and at the start
  of every cycle the cycle and splits are worked out again from the vehicles
  each stage let through in the last (counted when granted on its green):
  Webster's cycle (1.5 L + 5 s) / (1 − Y), L the lost time (amber and
  all-red), Y the summed flow ratios against 1800 vehicles an hour per lane
  the stage lets go (capped at 0.9), up to 180 s; the green is shared in
  proportion to the flow ratios, each stage kept between its minimum and
  maximum and averaged with its last split. Integer arithmetic on ticks and
  counts only. `TrafficSim.PlanState` is what the plan shows, and
  `TrafficSim.SignalState` puts any pre-emption over it.
- **Turning on red** (`traffic.turn_on_red`): a car, bus or bike facing red
  may turn to the near side (right where traffic keeps right, left where it
  keeps left; `TrafficNetwork.NearSideTurn` follows the lanes' side) once it
  has stood a second at the line. It then gives way to everyone the signal
  lets go: those waiting at the junction (pedestrians with a walk included)
  and vehicles on a green lane that would reach the node within 3.5 s and
  cross or merge with its turn. In amber and all-red only the junction
  being clear counts. `kerb_side_after_stop` allows it at every signal
  (US- and Canada-style), `where_signed` only where the junction has a sign
  allowing it (`Intersection.TurnOnRedSign`, set with
  `TrafficNetwork.SetTurnOnRedSign`; Portugal's flashing amber arrow), and
  `never` nowhere. A "no turn on red" sign forbids it under
  `kerb_side_after_stop`. Trams and trains never turn on red. The player puts
  signs per approach (#563): the junction panel's arm row at a signalled
  junction (as the rules say, allowed, forbidden) sends `SetJunctionArmCommand`
  with `ArmSettings.TurnOnRed`, saved in `core.junctions` version 7 and gated
  like the other arm settings; the adapter puts it on the approach's lanes
  (`Lane.TurnOnRedSign`), which goes before the junction's own sign. The
  sign is drawn (`JunctionFurniturePresenter`) 3 m back on the kerb the
  traffic comes up on, facing it: `core.europe-signs/turn-on-red` (a green
  arrow on a black plate; `turn-on-red-lh` where traffic keeps left) where it
  is allowed, `no-turn-on-red` where it is forbidden.
- **Stop signs**: listed lanes stop for a second at the line, then give way
  to lanes without a sign; all-way stop when every lane has one. Lanes
  without a sign still give way at zebras (see Crossings).
- **Uncontrolled**: the ruleset's priority rule (`traffic.junction_priority`,
  see [RULESETS.md](../RULESETS.md)). Default (Portugal): priority to the
  right. The road side comes from the game's setup
  (`GameSetup.TrafficSides.Road`).
  After 4 s of waiting a vehicle stops giving way, which breaks four-way
  stand-offs.
- **Roundabouts** (`IntersectionControl.Roundabout`): the lanes coming in
  from the roads that join the ring give way, without stopping, to traffic on
  the ring: to vehicles waiting at the node and to any vehicle on the ring
  (on the lane into the node or the turn just before it) that would reach the
  node within 3.5 s (`TrafficSim.RoundaboutCriticalGap`) and then takes a turn
  that crosses or merges with theirs. Vehicles leaving the ring do not hold up
  an entry they don't cross. No patience timer: a busy ring can hold an entry
  for a long time, as it does in real life. Vehicles give way at zebras on
  the arms (see Crossings). Rulesets with
  `roundabout_priority = "entering"` (old French circles) turn this round: the
  ring gives way to entries, whatever the junction priority rule. Such circles
  fill up and lock solid, so an entry never takes the ring's last room for a
  car, an entry that has waited a minute longer than another gets the next
  room, and the ring doesn't wait for an entry with no room, nor for any
  longer than 4 s. They still carry less than the usual rule. Routes add 2 s
  for each give-way.

**Crossings**, everywhere but at lights, whose stages decide:

- At a zebra (`Turn.Marked`; junctions of three or more roads have them
  unless the player changes them) every vehicle gives way to people waiting,
  the major road of a priority junction included.
- At a crossing without markings, and at every crossing where the ruleset
  turns `pedestrian_priority_at_crossings` off, people have no priority:
  they wait while a vehicle that has asked for the junction is about to go
  over, and cross in the gap. After 60 s
  (`TrafficSim.PedestrianPatienceTicks`) they step out and drivers let them
  across, so a steady stream can't hold them for ever.

**The ruleset's rules.** `Rules.Activate` puts the three priority rules
(`junction_priority`, `roundabout_priority`,
`pedestrian_priority_at_crossings`) and `turn_on_red` in
`TrafficPriorityRules.Current`.
`TrafficSystem` builds them into the network, and rebuilds it, keeping every
trip, when they change. A traffic demo keeps the rules it was started with.

**Emergency vehicles** (issue #157, `Simulation/Traffic/TrafficSim.Emergency.cs`,
`Core/Traffic/SignalPreemption.cs`). A vehicle with blue lights is one the
traffic's `IsEmergency` says is (the service dispatcher's
`ServiceDispatcher.IsEmergency`: a service vehicle on its way to an
emergency call; tests set their own). At the start of each tick the traffic
finds those near a junction (waiting at one, crossing a signalled one, or
within 10 s at the lane's limit, and at least 60 m, of a signalled line),
in id order, asking only about vehicles that near; nothing about it is
stored on the agents, so a loaded game agrees.

- **Pre-emption** (`SignalPreemption`): each calls for the stage that lets
  its movement go (protected, else permitted). The stage showing green runs
  its amber and all-red at once (an amber or all-red under way is finished,
  not restarted), then the called stage goes green and stays green while the
  vehicle calls, approaching and crossing, plus 1 s; then it runs its own
  amber and all-red and the junction goes back to its plan (fixed time, or
  the actuated or adaptive control, which keeps running underneath)
  wherever that is by then. A held green shows people on foot no time left,
  so nobody starts across. One call per junction at a time: a vehicle
  wanting another stage meanwhile waits or goes through red. A green held
  60 s (a stuck vehicle) is cut, and the junction then runs its plan 30 s
  before answering again. `TrafficSim.SignalState` is what the junction
  shows (the lights are drawn from it); the junctions being pre-empted are
  saved (`traffic.preemption`, docs/SAVES.md). The ruleset's
  `traffic.emergency_signal_preemption` (default true) turns it off;
  `TrafficSystem` passes it on every tick, so changing it doesn't rebuild
  the traffic.
- **Giving way.** Waiting agents whose turn crosses or merges with a waiting
  emergency vehicle's give way to it (`WaitReason.GiveWay`), people on foot
  too, at every kind of junction, unless it waits for room or a train;
  trains never stop for it. It is served first and gives way to nobody
  waiting: at stop signs, give-way lines, roundabouts and uncontrolled
  junctions it goes as soon as no conflicting turn is in use and the lane
  after has room.
- **Through red.** Facing red, with no pre-emption on its way for its stage
  (turned off, or another emergency vehicle has the junction), it stops at
  the line for 2 s and then goes once the junction is clear, at 15 km/h
  (`TrafficSim.EmergencyRedSpeed`) until it is across.

Pulling aside on the lane (vehicles ahead moving over to let it pass a
queue) is not modelled yet: it waits in the queue like anyone, though
pre-emption clears the queue ahead of it at signals. Nor do emergency
vehicles drive faster than their own top speed or the lane's limit.

### Transit priority (#430, 28 November 2026)

Trams have priority over all other road traffic, and buses on bus lanes
(BRT, #421) over general traffic but not over trams. The rules are
`Core/Traffic/TransitPriority.cs` (pure, tested in .NET); the traffic applies
them in `TrafficSim.TransitPriority.cs`. Emergency vehicles go before both.

- **Signals** (`traffic.transit_signal_priority`, default true). At the start
  of each tick, after the emergency vehicles, every tram, and every bus or
  trolleybus on a `LaneKind.Bus` lane, crossing a signalled junction or
  within 8 s (at its speed, at least 60 m) of its line calls for the stage
  that lets its movement go; at each junction the call of the highest level
  (tram, then bus), then the lowest id, is the one answered. When that
  stage shows green but would turn before the vehicle gets there, the green
  is held for it (an extension). When another stage shows green and has had
  its shortest green (`SignalStage.MinGreen`), that green ends early: its
  amber and all-red, then the transit stage (an early green), called no
  sooner than the clearance plus 8 s before the vehicle reaches the line.
  Either way the green is held while the vehicle calls, plus 1 s, at most
  20 s, and the junction then runs its plan for 20 s before it answers
  transit again, so general traffic keeps most of its time and a line of
  trams cannot hold a junction. It is the pre-emption state machine with
  these limits (`SignalPreemption` with a cooldown after every release);
  the plan (fixed time, actuated or adaptive) keeps running underneath, and
  an emergency pre-emption overrides it. The junctions served are saved with
  the pre-emptions (`traffic.preemption` version 2, docs/SAVES.md).
- **No signals** (`traffic.tram_priority`, default true). At stop and give-way
  signs, roundabouts and uncontrolled junctions a tram has right of way: it
  gives way only to trams (and to people on foot who go first), stops at no
  stop sign, and road vehicles give way to a tram waiting to take a turn
  that crosses or merges with theirs, or about to reach the junction on
  track within the critical gap. Requests at a junction are looked at trams
  first (after emergency vehicles).
- **Shared lanes.** Trams run on their own `LaneKind.Tram` lanes (track in the
  street has its own queue), so cars on the same street never hold them up
  between junctions. Buses in mixed traffic get **queue jumps** where the
  junction has them (below): a bus stopped in the queue at a red light,
  within 60 m of the line (`TransitPriority.QueueJumpMetres`), in the lane of
  its turn, behind vehicles that are all stopped (none let through, standing
  at the kerb or on an emergency), goes to the front, as by a short bus lane
  and a pre-signal; the front vehicle gives up its request and those passed
  move back by the bus's length (vehicles moved by events follow their queue
  on their own). Jumps run at the start of each tick, in id order
  (`TrafficSim.QueueJumps` counts them).
- **Per junction** (the junction panel, `JunctionSettings.TransitPriority`,
  sent by `SetJunctionCommand` like the other junction settings and saved in
  `core.junctions` version 7): *as the rules say* (the default: the two
  ruleset keys), *none*, *trams* (signal priority and right of way for trams,
  whatever the ruleset), or *trams and buses* (also buses on bus lanes at the
  signals, and queue jumps for buses in mixed traffic). It reaches the traffic
  as `Intersection.TransitPriority` (not a route cost).
- **Delays** (`TrafficSim.Delays`, `Core/Traffic/TransitPriority.cs`
  `JunctionDelays`): per junction, how many trams, buses and other vehicles
  were let through and their mean wait from asking for their turn. The
  junction panel shows them under the setting; `Delays.All` gives the
  city-wide figures for line panels and statistics. Statistics only: the
  traffic never reads them, and they start again with the traffic (a road
  edit, a load).
- **The modes are a table**, `TransitPriority.Modes`: per mode its level on
  its own lane and in mixed traffic, whether it has right of way without
  signals and whether it jumps queues. When transit modes become data (#434,
  M12) each row moves into its mode's definition; the traffic already looks
  modes up there by name.

Both ruleset rules are read every tick, like `emergency_signal_preemption`, so
changing them does not rebuild the traffic. **Open:** levels beyond the four
settings (say, buses before trams at one junction); showing the delays in
the line panels and the statistics window (the API is there); queue jumps
drawn as built lanes and pre-signals.

**Open:** ruleset hooks for actuated and adaptive signals (detector
distance, extension, saturation flow are constants), coordinating adaptive
junctions with each other (offsets are ignored once a junction is actuated
or adaptive), keeping their running state across a road edit, showing the
live splits in the junction panel; pulling aside for emergency vehicles; drawing
the turn-on-red signs the player placed (#563 places them; no sign model is drawn yet).

## Collisions (28 November 2026)

Decided: vehicles never crash. They keep out of each other at three levels
(`Simulation/Traffic/TrafficSim.Collisions.cs`):

- **Following on a lane.** The Intelligent Driver Model keeps the
  comfortable gap (`MinGap` plus the time headway). Under it is a hard
  limit: in a tick a vehicle never moves past the rear of the vehicle ahead
  on its route, less 0.25 m (`TrafficSim.CollisionMargin`), looking along
  its own lane or turn and the steps after it (`GapToVehicleAhead`). The
  model alone brakes at most 9 m/s² and works from the start of the tick, so
  this catches a stopped vehicle found too late: one that appeared just
  ahead, came off a junction in front, or was coarse a moment ago. When the
  limit holds a vehicle back it takes the speed of the one ahead, or stops
  if they touch: an emergency stop, not a crash.
- **Appearing.** A vehicle starts on a lane only with room behind the
  vehicle ahead and in front of the one behind (its footprint), and not
  across the start of the lane while someone is on a turn into it.
- **In junctions.** Turns that cross or merge are never in use at once (the
  conflict check in Junctions), and a turn stays in use until the tail of
  the last vehicle off it has cleared it (`TailOnTurn`: the front is less
  than its length, less 1 m, along the next lane), so nobody drives into
  the back of a bus or lorry still in the box. Lanes shorter than the
  vehicle don't hold the junction, or it could never clear.

Coarse lanes keep the same order (the queues), and their drawn positions
are never past the vehicle ahead on the same lane. Nothing new is saved:
all of it is worked out from positions.

Crashes as events are not collisions between agents: a lane's draw stops
one vehicle where it is (issue #580, `TrafficSim.Incidents.cs`, see
DISASTERS.md "Road incidents"), and the others keep out of it as they would
of any stopped vehicle.

**Open:** the drawn positions of coarse vehicles across a junction (the tail of one
can be drawn over the next for a moment).

## Lane changes (28 November 2026)

Cars, lorries and buses change lanes on a street with several lanes the same
way (`Simulation/Traffic/TrafficSim.LaneChanges.cs`, rules in
`Core/Traffic/LaneChangeRules.cs`). Trams, trains, bikes and people keep to
their lanes.

- **Neighbours.** `TrafficNetworkBuilder.Build` gives each driving and bus
  lane its `LeftLane` and `RightLane`: the nearest lane to either side
  (within 5.5 m, measured across at the middle) among those running the same
  way between the same two junctions. A lane marked `NoLaneChange`
  (`TrafficNetworkBuilder.SetNoLaneChange`, a solid line) is never changed
  into or out of; nothing sets it from the roads yet (tunnels, #227). Cars
  never cross a bus lane to reach the lane beyond.
- **Routes.** The pathfinder adds an edge from each lane to its neighbours,
  costing 2 s (10 s on lanes under 30 m), so a route can reach a turn that
  leaves from another lane. A route still alternates lane, turn, lane: it
  keeps the lane the vehicle came onto the street by, and the next turn's
  `FromLane` says which lane the vehicle needs. Changes beside the start lane
  use the lanes' second (backward, unused by vehicles) search states, so a
  destination behind the vehicle on the lane beside still sends it round the
  block. `Pathfinder.StayOnStartLane` forbids changes on the start lane.
- **Changes the route needs** (mandatory). Within 150 m of the end of the
  lane (`MandatoryLookahead`), a vehicle not in the lane of its next turn (or,
  on its last lane, of its destination) tries every tick to move one lane
  towards it. It asks for its turn only from the right lane, and treats the
  line as a stop line until then. Gap acceptance (MOBIL's safety rule): room
  ahead and behind on the other lane, and neither it nor its new follower
  braking harder than a safe deceleration, 2 m/s² far from the line rising to
  6 m/s² at it, with the least side gaps shrinking from the stopped gap to
  0.5 m. Vehicles let in a vehicle just ahead on the next lane that must move
  into theirs (they follow it as if it were in their lane, if that needs no
  more than comfortable braking). Two vehicles stopped side by side at the
  line, each needing the other's lane, swap places after 3 s. A vehicle
  stopped at the line for 20 s (`PatienceSeconds`) looks for a way on from its
  own lane (`TrafficStats.LaneChangeReroutes`); with none it keeps waiting.
- **Changes by choice** (discretionary). Once a second each, a vehicle moved
  every tick and more than 40 m from the end of its lane weighs moving to a
  neighbour by MOBIL's incentive: its gain in acceleration, plus 0.3 times
  what the followers in both lanes gain or lose, must beat 0.2 m/s², plus
  0.3 to move away from the near side (less 0.3 to move back to it), plus 0.5
  to move away from the lane its route needs (only with 190 m left to come
  back), less 0.8 to move towards it, so drivers pass slow vehicles, keep to
  the near side, and get into the lane of their turn early. If the new lane
  has the same move onto the same lane, the route takes it. 4 s between
  chosen changes.
- **Doing it.** A change is instant: the vehicle leaves one queue and joins
  the other in order, taking its room (reservation) with it, and its route's
  current step becomes the new lane. Drawing slides it across over 1.5 s
  (`GetPose`). Vehicles moved by events change only at the end of their free
  run, onto the back of the other lane's queue if it has room, looking again
  every second. Everything runs in agent id order.

**Saved.** Section version 4 adds `TrafficStats.LaneChanges` and
`LaneChangeReroutes` and each agent's last change (`LaneChangedFrom`, the
lane, and `LaneChangeTick`), which time the choice cool-down and the slide.
Routes are saved with their steps, so lanes changed into are kept. Older saves
load with nobody having changed lately.

**Open:** gaps longer in tunnels; indicators on the drawn vehicles; lane
choice by turn arrows ahead of the street before (#137); merging where a lane
ends mid-street (lanes end only at junctions now); weaving costs on motorways;
cooperative merging at zips beyond the letting-in above.

## Gridlock

Reservations stop vehicles blocking junctions, but a ring of full lanes can
still lock: every front vehicle waits for room on the next lane of the ring.
Once a second the engine looks for such cycles (each front vehicle waiting
20 s for room). The first vehicle of a cycle, by id, that has another way to
its destination reroutes; if none has, the first is taken off the network.
Separately, an agent that hasn't moved for 10 minutes is removed (final).

**Retries.** A vehicle taken off in a gridlock is not dropped: it waits off
the road and goes again from where it was, with a new route, after 1, 2,
then 3 minutes of the movement clock (`Core/Traffic/GridlockLog.cs`, pure,
tested in .NET). After 3 retries, or when there is no way on from there,
the trip is given up. While it waits the agent is pending, not finished, so
`TripEnded` is raised once, with the trip's real end: a person, a freight
truck, a parked car's driver or a bus run hears "arrived" if a retry gets
there and "not arrived" only when it is given up. A retry keeps the trip's
start (`SpawnTick`), so trip times count the wait, and is not counted as a
new spawn. Statistics: `GridlockRetries` (times taken off and queued) and
`GridlockRemovals` (trips given up). Only ticks and the trip's own count
decide, so every run of a city retries alike.

**Where it happened.** Every removal is added to a spot: the junction the
vehicle waited at, grouped with any other in the same 24 m square (keyed by
place, so spots survive road edits and loads). Spots with no removal for an
hour of the movement clock are forgotten. The Traffic map mode rings each
spot in purple, wider the more vehicles were taken off there, and its
legend counts vehicles and places in the last hour. The timeline gets at
most one Transport warning every five minutes of the movement clock, for
all removals since the last: how many, at how many places, how many gave
up; it points the camera at the worst place. Notifications are output only
(the log is never changed by reporting), and a loaded game does not
announce old removals again.

**Saved.** Traffic saves (section `traffic.agents`, version 2) hold the
retry count of every trip still going, `GridlockRetries` and the spots,
written in id and key order, so the same city gives the same bytes. Version
1 saves load with no spots and every trip's retries still ahead of it.

## The traffic map mode (27 November 2026)

The Traffic overlay (`TrafficHud`, `Presentation/Traffic/TrafficFlowView.cs`)
colours every driving, bus, bike and tram lane by how fast its vehicles go
against the speed they could go there: the limit (lowered by water on the
lane), capped by the vehicle's top speed, times the weather's speed factor
for road vehicles, as `TrafficSim` works out free speed. So a bus on a
90 km/h road or a car in the rain is not shown as slow; queues are.
`Core/Traffic/TrafficFlowMap.cs` (pure, tested in .NET) averages the share
per lane and blends each look with the one before, so a single red light
does not paint a street red: 75 % or more is flowing (green), 50 % busy
(yellow), 25 % slow (orange), below that jammed (red); a lane with no
vehicle is grey. Vehicles inside a junction count on no lane; the queue
behind them does. An agent moved by events counts as standing while it waits
at the end of its free run (`TrafficAgent.CurrentSpeed`).

It costs nothing while off. While on, it looks at the traffic four times a
second of real time, not every frame; the ribbons are laid once per road
network (a new `TrafficSim` after an edit) and only re-sorted between the
colours' sub-meshes when some lane changes level. The legend's note gives
the vehicles on the roads, their average share of free speed and the lanes
slow or jammed, and the gridlock spots of the last hour (see "Gridlock"). **Open:** flow (vehicles an hour) as ribbon width, and
colouring whole road segments instead of lanes when zoomed out.

## Traffic by hour of the day (29 November 2026)

`TrafficByHour` (`Core/Traffic/TrafficByHour.cs`, issue #731) keeps each
road's typical day: for each hour, the mean number of road vehicles on it at
a time and the share of their free speed they kept. `TrafficByHourSystem`
adds each lane measure the route costs take (`LaneCongestion`, every ten
seconds of the movement clock) to the calendar hour's mean, by segment; when
the hour changes the mean is folded into the road's day, the newest day
weighing 30 % (`Blend`). The speed is the lane's blended share at the
measure. Roads never driven on take no room, and one nobody drives on any
more fades out of the record. Nothing in the simulation reads it; it is
saved (`traffic.by-hour`). An edit that replaces a road's segment (a split,
an upgrade that rebuilds it) starts that segment afresh.

A road's card shows it as 24 bars, with its **rush hours** (the stretches
with at least 75 % of the busiest hour's vehicles; none where there is less
than one vehicle at a time or the day is level), the busiest hour, the speed
then, and a warning near or over capacity. Where the calendar runs so fast
that hours pass between two measures, those hours fill in over later days
("not counted yet" until then). **Not yet:** weekdays apart from weekends,
and flow (vehicles passing an hour) rather than vehicles on the road.

## Roads near capacity (29 November 2026)

While the road tool is open, roads close to capacity at their busiest hour
are marked along their middle, orange near it and red over it (issue #729,
`RoadTool.Capacity.cs`, looked at every 2 s). `RoadCapacity.LoadOf` reads the
busiest hour of the road's day: **near** with 35 vehicles a lane-kilometre, or
15 and under 60 % of free speed; **over** with 60, or 25 and under 35 %.
Fewer than 3 vehicles on the road at a time never count, and a road under
50 m counts as 50 m, so a car or two at a red light mark nothing. Pointing at
a marked road gives the hour, the speed then and a **suggested upgrade**
(`RoadCapacity.SuggestUpgrade`): of the road presets like it (one-way or not,
motorway or not, keeping pavements, tram track and bus lanes, paved) that
carry at least 1.2 times as much each way (lanes times the class's saturation
flow, `RoadLinkCapacity`), the one adding least, then the narrowest; where
none does, it says to add another way or public transport. The player picks
it in the roads menu and uses the upgrade tool as ever. **Not yet:** the
suggestion does not check the road has room for the wider preset (the upgrade
tool does), a button that upgrades the marked road at once, and capacity of
junctions apart from their roads.

## What traffic offers the economy

`TrafficSystem` holds the traffic side of the economy's seams
(`Core/Economy/Seams.cs`) and plugs them into `EconomySession.Services`
(again after each new game resets them):

- **`Freight`** (`IFreightCarrier`): a road shipment becomes a truck
  (10 m, 80 km/h) from the driving lane nearest the seller to the one
  nearest the buyer, and is delivered when the truck arrives, or is taken
  off in a gridlock (goods never vanish). A rail shipment goes by freight
  train when its railway has a freight service (#207, docs/TRANSIT.md,
  "Freight trains"). Without a network or a route, and for sea, air and
  pipelines until they exist, a shipment arrives after 1.3 times the
  straight line at a typical speed per mode. Times are on the
  movement clock, like the trucks.
- **`TravelTimes`** (`ITravelTimes`): the better of driving (walk to the
  nearest driving lane, the quickest drive at the congestion commuters
  expect, walk to the door) and public transport door to door with its waits
  and changes (issue #179, see "Expected congestion and commute times"); -1
  when neither goes; a straight-line estimate for the drive when there is no
  network yet.
- **`ExternalConnections`** (`IExternalConnections`): every road node within
  40 m of the map edge with a road that has driving lanes links to the
  outside world, with a capacity from that road's class and lanes (see
  "Roads at the map edge" below).

## Roads at the map edge (27 November 2026)

What a road leaving the map carries comes from its class and driving lanes
(`Core/Economy/RoadLinkCapacity.cs`, pure, tested in .NET in
`ExternalLinkCapacityTests`). Where several roads meet at the edge node, the
one that carries most counts; railway and tram-only track are not road
links.

| Class | Vehicles an hour per lane | Lorries in the traffic |
| --- | --- | --- |
| Motorway | 1 900 | 15 % |
| Trunk road | 1 500 | 12 % |
| Arterial road | 1 200 | 6 % |
| Rural road | 1 100 | 10 % |
| Collector road | 900 | 4 % |
| Local street | 600 | 2 % |

- **Freight** a day, both ways together, over all its driving lanes: 12
  hours at that flow (a day's traffic is 10 to 12 times the peak hour),
  times the lorry share, times 10 t a lorry. A two-lane local street carries
  2 880 t a day, a four-lane motorway 136 800 t. Imports and exports share it
  (`ExternalLink.UsedKgToday`, reset each day).
- **In-commuters** each morning over the lanes coming in: a 2-hour peak of
  the vehicles that are not lorries, 1.2 people a car (1 411 on one lane of
  a local street). A one-way road leaving the map brings nobody in.

**When a road is full.** The economy (`EconomyWorld`) passes over a link
that cannot carry any more today: an import comes by the next cheapest
link, an export goes by the next best paying one (up to three links a
purchase or sale); what no link can take that day is not lost but waits:
the buyer buys again at its next restock and the seller keeps the surplus
in stock for another day. An in-commuter comes in by their region's link
nearest the job in a straight line (ties to the lower id); when that link's
commuters are at its capacity, the job is not filled from that region and
waits for a local worker or another region. Each link's in-commuters
(`ExternalLink.Commuters`) are counted again from the jobs before each
day's hiring, so they are the same in a loaded game; the commuter capacity
is saved with the economy (version 4). All in whole numbers and fixed
orders, so runs replay the same.

**Railways at the map edge (issue #211).** A node within 40 m of the map
edge that commuter, main-line or high-speed railway meets is a rail link to
the outside world too (`RoadExternalConnections`, `TransportMode.Rail`, ids
from `RailIdBase` = 2^20 so road links keep theirs; metro and light rail
track is none). What it carries (`Core/Economy/RailLinkCapacity.cs`, pure,
tested in `RailLinksTests`):

- **Freight** a day, both ways: per track 30 freight trains on a main line,
  10 on a commuter line, none on high-speed track, of 1 000 t each (a
  double-track main line: 60 000 t a day). A link that carries no freight
  has a capacity below 0 (`ExternalLinkView.CapacityKgPerDay`; 0 still means
  no limit), so the economy passes it over for trade. Rail freight costs
  less a tonne-km than road freight (`EconomyWorld.FreightPerUnit`) and goes
  by freight train on the track between the railway end and a yard in town,
  and by lorry between the yard and the firm (issue #207, docs/TRANSIT.md,
  "Freight trains"); a railway with no freight service delivers after the
  rail estimate (`TrafficFreightCarrier`).
- **In-commuters** each weekday morning (6 to 10): the places of the trains
  of the passenger lines that leave the map by it (docs/TRANSIT.md, "Lines
  beyond the map"), from their timetables; none without such a line.
  A railway with neither is no link for the economy. The links are read
  again when the roads or the lines change.

**Ports and airports (issue #223).** After the roads and railways the same
connections add a sea link at each port whose sea reaches the map edge and
an air link at each airport, from what the ports and airports report
(`RoadExternalConnections.Sites`, `Simulation/Traffic/SeaAirConnections.cs`;
the capacities and the sea-lane search are in docs/ECONOMY.md, "Sea lanes and
air routes"). On the map a post stands at the port, another where its sea
lane leaves the map, and one at each airport; the legend lists their berths
or runways, freight today against capacity and the passengers they can bring.

**On the map.** In the Traffic map mode, a post stands at each road
leaving the map (`Presentation/Traffic/ExternalLinkMarkers.cs`) and at each
railway leaving it, taller for
more freight capacity and coloured by how full it is today (the larger of
freight and commuters against capacity): grey unused, green under half,
yellow under four fifths, orange under full, red full. The legend lists
the first six with their class, lanes in and out, freight today against
capacity and in-commuters against capacity.

**Open:** links to neighbouring regions rather than the outside world as a
whole, in-commuters' cars driving in on the traffic network, and the
lorries' share and loads from the ruleset.

## Beyond the municipality (28 November 2026)

Issue #158. Traffic outside the governed municipality runs as summed flows,
not agents (the roadmap's decision: "outside governed municipalities, traffic
is summed"). The pieces: `Core/Traffic/OutsideFlows.cs` (pure, tested in .NET
in `OutsideFlowsTests`), `Simulation/Traffic/TrafficSim.Outside.cs` and
`TrafficSystem.Territory.cs`; engine tests in `TrafficBeyondTests`.

- **Which lanes.** `TrafficSystem` hands the traffic the open map's territory
  layer (`TerrainMap.TerritoryCells`, issue #333) with `TrafficSim.SetTerritory`
  whenever the network, the map or the layer changes. Each lane takes the
  territory of its middle; lanes not in the governed municipality (a
  neighbour's, or past every boundary) are *outside*. Maps without boundaries
  are governed everywhere, so nothing changes there; the demo grid and tests
  without a territory hand nothing over.
- **Hand-over at the boundary.** A car, bus, bike or person on foot entering
  an outside lane (`Enter`) leaves the agents: it gives back the room it took,
  leaves every queue and becomes a pending trip (`TrafficAgent.Beyond`). The
  stretch to the next governed lane of its route (turns included), or to its
  destination, takes the lanes' free-flow time (weather and snow as usual)
  times each lane's slowdown at its summed flow; the vehicle is counted on each
  of those lanes. When the time is up it comes back at the start of that
  governed lane like any trip setting off (waiting at the boundary while the
  lane is full), or, if the trip ends outside, it arrives there. Coming back
  is the same trip: its start time stays and it is not counted as a new
  spawn. Trams and trains stay agents everywhere (signals and their services
  follow them block by block), and so does an emergency vehicle while the
  services say it is on an emergency run (`TrafficSim.IsEmergency`, #579):
  on a neighbour's land it keeps its signal pre-emption and others give way to
  it, as at home (dispatch never filtered by municipality). Road incidents
  (#580: crashes, more likely on ash, snow or ice, and stalls in flood water)
  happen to agents only, so not in the summed flows. Vehicles already on an outside lane when the
  territory changes go on as agents until their next lane.
- **Summed flows.** Each outside lane counts the vehicles that entered it in
  twelve five-minute buckets (the last hour, rolling), plus a background flow.
  Travel time follows the BPR curve: free time times
  1 + 0.15 (flow / capacity)^4, at most ten times; capacity by speed limit
  (1 900 an hour per lane at motorway speeds, 1 500 on fast roads, 1 200 from
  50 km/h, 900 from 30 km/h, 600 below, as in "Roads at the map edge"; no
  limit on footways, bike lanes and track).
- **Neighbours (issue #334).** When the neighbouring municipalities exist
  (`NeighbourSession`), each one's own traffic goes on its outside driving
  lanes as background: 100 vehicles an hour per thousand residents and jobs,
  shared evenly, each lane held to four fifths of its capacity
  (`OutsideFlows.SetNeighbourBackground`), set again each game month. With no
  neighbours there is no background. `OutsideFlows.FlowIn(territory)` gives
  a model of a neighbour the vehicles an hour on its lanes.
- **Governed neighbours (issue #305).** A neighbour a player or AI mayor
  comes to govern (`NeighbourSet.Govern`) counts as the governed
  municipality: `TrafficSystem` hands the traffic its lanes as governed
  (territory 1) and puts no background on them, so vehicles there are agents;
  it does so again whenever `NeighbourSet.GovernanceRevision` moves, and back
  the other way when the neighbour is summed again. Vehicles already handed
  over on its lanes come back at their next governed lane as usual.
- **Route costs and the map.** At each congestion measure every outside lane
  with a flow counts as one measure at its share of free speed, so routes go
  round busy outside roads. The Traffic map mode colours outside lanes by the
  same share.
- **Saving.** `traffic.agents` version 6 keeps the hand-over totals
  (`TrafficStats.HandedOut`, `HandedIn`, `ArrivedBeyond`), which trips are out
  there or have been, and the counts by lane and road key; they follow their
  lanes across road edits. Territory, capacities and background are worked out
  again. Older saves load with nobody beyond.

**Open:** the stretch's time is fixed when the vehicle is handed over (a jam
building behind it does not slow it); a trip handed over keeps only the rest
of its route, so whoever reads the whole route at the end (electric cars'
battery use) sees only the part after the boundary; the traffic map legend
counts each summed lane as one vehicle; the neighbours' background is a flat
rate, not their commuters to and from the city; trips that start and end
outside without crossing in (through traffic) are only background, not trips;
and a governed neighbour's lanes become agents at once but its summed flows
there are not turned into trips of its own.

## Parking (21 November 2026)

Car trips park. The supply (`Core/Transport/ParkingSupply.cs`) is every bay of
the city, rebuilt with the traffic network and whenever car parks change:

- **Kerbs**: each parking lane of a road's cross-section holds one car every
  5.5 m (a 5 m car and room to pull in), split into stretches of up to 10
  bays so cars park near where they go on long streets.
- **Car parks** the player places (see below): their bays at the entrance,
  which drivers reach from the nearest driving lane and leave on foot from
  the nearest sidewalk.
- **Buildings** (27 November 2026, issue #172): every finished building's
  own bays, in its yard (`Building.ParkingSurface`) and its basement
  (`ParkingUnderground`), sized when it is generated or placed from a package
  model by the ruleset's parking norms (spaces per home and per 100 m² of
  each use, see [LAND.md](LAND.md) and RULESETS.md); OSM buildings have none.
  Both are entered from the front of the plot (a driveway within 30 m of a
  driving lane) and keyed by the building's persistent id (the basement with
  bit 62 set). They are private (`ParkingPlace.Private`): only the
  building's residents, workers and callers park there, never the stand-in
  car trips above. The supply is rebuilt when buildings go up or come down.

A car trip (`Simulation/Transport/ParkingTraffic.cs`) holds the nearest free
bay within 400 m of where it goes before it leaves, drives to it, parks
(30 s at a kerb, 90 s in a car park) and the driver walks to the door. The
car stays for its stay, then leaves and pays the ruleset's hourly charge
where the municipality charges (`fee:parking` in the budget). With no free
bay near, the car drives to the nearest road as before parking existed and is
counted (`parking stats`). Trips still leave from the road nearest where they
start: the car comes out of a private garage or drive until households keep
their cars. Searches go outwards on a 100 m grid and break ties by the order
places were added; engine events are queued and handled after its step; so
runs replay the same. After a road or car-park edit, parked cars and held
bays carry across by a stable key (the road lane's key and stretch number, or
the car park's persistent id); cars whose bay went are counted.

**Households' cars** (issue #172, `Simulation/People/HouseholdTraffic.cs`):
every car a household owns stands somewhere. At home it takes a bay in the
home building's basement, then its yard, then the public bay nearest the
door (within 400 m), else it stands at the door. A car trip starts from the
bay its car stands in and holds a bay at or near where it goes: the
destination building's own bays (found by the footprint the destination is
on; going home, the basement first, elsewhere the yard first), then the
nearest kerb or car park; the walks between bays and doors and the parking
time count in the trip. The car waits there for its driver's trip home,
which drives it back whatever mode was chosen (mode choice is skipped for
it). Once a calendar day the cars are put in order: households that left
take theirs, cars left out a whole day are fetched home, cars bought or sold
appear or go, and cars follow a move. With no bay free near the door the car
sets off for the road by the door anyway (`NoBay`) and cruises for a space.

**Cruising for a space** (issue #173, `HouseholdTraffic.Cruise`,
`Core/Transport/ParkingCruise.cs`): a car that reaches the door with no bay
stops where its leg ended and, at the next update, looks again: the
building's own bays, then the public bays nearest the door, within a walk
that widens 100 m each loop (400 m at the door, at most 800 m). With a free
bay it holds it, drives there and parks; the walk from that bay counts in
the trip. With none it drives a loop: to the road nearest a point on a ring
round the destination (120 m, then 80 m further out each loop, never beyond
the search), one of eight compass points, three points further round each
loop so eight loops pass every side; when no road leads there it tries the
opposite side and then across. The first point comes from the trip's id, so
runs replay the same. After 6 loops or 15 minutes of cruising (or with no
loop to drive) the driver gives up and leaves the car at the roadside where
it stopped, unlawfully (`ParkedIllegally`); the walk from there counts.
(Turning back home was the other choice: leaving the car means the trip
still happens, and gives fines (#176) and time limits (#183) something to
act on; both hook in at `HouseholdTraffic.CruiseOn`, where a bay the driver
may not stay in is now skipped and the rest are taken cheapest first: see
"Parking rules by zone" below.) Every leg is an
ordinary car agent, so cruising cars take up lanes and slow traffic like any
other; their time and distance are part of the trip's travel time. The
totals (trips that cruised, of all car trips; average time and distance
cruising; bays found; cars left unlawfully; cars cruising now) are in
`parking stats`. Only household cars cruise: the stand-in kind of car trip
in `ParkingTraffic` still drives to the road when no bay is near. Saved
(`people.trips-in-traffic` version 3); after a road edit a car stopped
between two loops gives up where it is.

**Open:** sharper search (drivers who see a bay on the way take it; loops
that follow the block rather than compass points); cruising for the
stand-in kind of car trip; statistics and advisors reading the cruising
share; residents keeping their own bay (today any free bay of the building);
splitting a mixed building's bays between residents and callers; at faster
paces only the sampled trips park away from home (one car for `Weight`), while
every car stands at home; drawing cars in yards and basements. (Time limits,
residents' permits and charges by zone: since built, below.)

### Parking rules by zone (28 November 2026, issue #183)

A district can set rules for the general bays on its kerbs
(`Core/Transport/ParkingZones.cs`, `ParkingZoneRules`): an **hourly charge**
(the city's kerb charge from the ruleset's `street_parking_fee_per_hour`, free,
or its own, up to €20), a **time limit** (none, or up to a day) and a
**residents' permit scheme**: none; residents park free and without the limit
(`ResidentsExempt`); or only residents may park there (`ResidentsOnly`). A
permit has a yearly price per car. A resident is a household whose home is in
the district. Car parks keep their own tariff, reserved bays (disabled,
loading, charging, taxis...) their use and buildings' bays stay private; land
in no district has no rules.

- **Which bays**: every parking place takes the district it stands in from the
  district layer, and a zoned kerb its district's rules, when the supply is
  built and whenever the districts, their land or their rules change
  (`ParkingSupply.ApplyZones`, called from `TransportSystem.KeepParkingZones`).
  A deleted district's rules go with it.
- **Choosing a bay** (the effects on parking choice): a driver passes over bays
  they may not use: a residents-only kerb not of their own district, or a time
  limit shorter than the stay they expect. Households' cars expect the stay of
  the trip's purpose (8.5 h at work, 7 h at school, 1 h shopping, 2 h for
  leisure, a quarter of an hour escorting, a night at home: the hours mode
  choice prices parking with); the stand-in car trips know their stay. Of the
  bays left, households' cars take the cheapest to them first
  (`ParkingSupply.Cheapest`): the walk to the door plus the charge for the
  stay at 2 m of walking a cent (`ParkingChoice`, a value of walking time of
  about €25 an hour), so a commuter facing €1.50 an hour walks to a free kerb
  up to 400 m off, and a shopper staying an hour at €1 walks up to 200 m
  further. With no charges anywhere it is nearest first, as before. The
  stand-in trips still take the nearest bay they may use. Cars at home take a
  kerb only on a permit or within a time limit that allows a night. While
  cruising for a space the same rules apply at every loop.
- **Paying**: a household's car left on a charged kerb where its driver went
  pays the district's charge for the calendar hours it stood there when its
  driver drives it back (times the trips it stands for), into the budget as
  `fee:parking`; on a permit it pays nothing. The stand-in trips pay the
  district's charge on leaving, as before at the city's. Once a calendar day
  every car standing at home on a kerb of its own district where the scheme
  has a price pays a day of the permit (`fee:parking-permits`; 365 days add up
  to the yearly price to the cent).
- **Mode choice** sees the charge: the prices on the route graph
  (`ParkingPrices`) are a visitor's, the zone's charge on its kerbs, and a
  residents-only kerb is no place to park for them.
- **Setting them**: the district panel's parking row (charge, time limit,
  permits; each button steps to the next choice) or `parking zone`, both
  through `SetDistrictParkingCommand`, which needs `roads.traffic` (as
  junctions and tolls do). When policies come (issue #318), a parking policy
  enacted for a district will issue the same command. `parking zones` lists the
  rules and what they did: car trips that passed over residents' bays or bays
  with too short a limit, cars that paid and how much, parkings on a permit,
  permits paid.
- **Saved** as `transport.parking-rules` (the rules by district and the
  statistics); a save without it has none.

**Open:** fines for overstaying or parking in a residents' zone without a
permit (with #176's enforcement; today drivers simply keep to the rules or
cruise on); time limits and charges by hour of the day (free at night and on
Sundays); per-street rules and pay-by-the-minute; residents' permits for a
second car at a higher price, waiting lists; cars at home pay no charge (only
the permit), and a car fetched home after a whole day away pays nothing;
mode choice does not yet know a resident's permit makes their own district's
kerbs free, nor the time limits; advisors and opinion reading the rules.

### Parking map modes (issue #732)

Two map modes show the parking supply as it is now (`Core/Transport/ParkingLens.cs`,
pure, tested by `ParkingLensTests`; gathered on demand by
`Simulation/Transport/ParkingLensSession.cs`, at most every 5 s;
`UI/Hud/ParkingOverlay.cs`). They only read: nothing new is saved.

- **Parking** colours the streets round public parking by the share of the
  general spaces within 150 m that are taken or held by a car on its way
  (car parks and kerbs; reserved kinds of bay, closed places and buildings'
  own bays left out). The note gives that figure where the camera looks, and
  the city's public and private totals.
- **Walk from car to door** colours each building people live or work in by
  the straight-line walk a driver arriving now would have: from the
  building's own bays while one is free, else from the nearest free public
  space, as car trips choose (`HouseholdTraffic`), with its own colour where
  none is free within 400 m (`ParkingTraffic.MaxWalkMetres`). The note gives
  the city's average and the share of buildings with no space within reach.

Not yet: the walks drivers actually made (arrivals are not kept by place),
the walk as the zones' charges and rules would change a driver's choice, the
walk along the pavements, occupancy over the day, and a district's figures.

## Buses (21 November 2026)

Bus depots and stops are placed by the player; a **line** runs from a depot
through stops in order and from the last back to the first, with a number of
buses up to the depot's free bays (`Simulation/Transport/BusService.cs`).
Each bus leaves the depot, drives to the next stop as a bus trip in the
traffic engine (so it uses bus lanes and queues at junctions), waits 20 s,
and goes on round the stops for ever; a line's buses set off spread over one
round, so they arrive evenly. A leg with no route skips that stop and tries
again a minute later; a bus lost on the way starts again from the depot.

**Open:** passengers, timetables and frequencies (see
[NETWORKS.md](NETWORKS.md) "Service"), fares, fleets of real vehicle types
with ages and breakdowns (since built: [TRANSIT.md](../TRANSIT.md) "Fleet"), stops' bays (more than one bus at once), bus bays
off the carriageway.

## Car parks, depots and stops

| Type | Model (`core.europe-starter`) | Holds | Default cost |
| --- | --- | --- | --- |
| Surface car park | `surface-car-park`, 18 x 31 m | 24 bays | €2 500 a bay |
| Multi-storey car park | `multi-storey-car-park`, 32 x 49 m, five levels | 280 bays | €20 000 a bay |
| Underground car park | `underground-car-park`, 40 x 50 m, 1 to 5 basement levels of 3 m | 76 bays a level | €30 000 a bay, each level down 15 % more |
| Bus depot | `bus-depot`, 72 x 80 m | 40 buses | €200 000 a bus |
| Bus stop | `bus-stop-pole` | 1 bus | €2 000 |
| Bus stop with a shelter | `bus-shelter` | 1 bus | €12 000 |

Car parks and depots stand beside a road with their entrance (the model's
front) facing it, on no road, building or utility; stops snap beside the
nearest road, on the pavement, facing it. Ownership comes from the ruleset's
`networks` (`parking.off_street`, `transit.bus`), prices, running costs and
parking charges from its `transport_facilities` table (see
[RULESETS.md](../RULESETS.md)); the defaults are the municipality's, at
typical Portuguese and Western European prices. Underground car parks follow
[UNDERGROUND.md](UNDERGROUND.md).

## What exists

| Piece | File |
| --- | --- |
| Lanes, turns, intersections, builder, conflicts | `Core/Traffic/TrafficNetwork.cs` |
| Centre lines | `Core/Traffic/Polyline.cs` |
| Signal plans | `Core/Traffic/SignalPlan.cs` |
| Demo and test street grid | `Core/Traffic/GridNetwork.cs` |
| A* routes | `Simulation/Traffic/Pathfinder.cs` |
| Hierarchical layer for long routes | `Core/Traffic/RouteOverlay.cs`, `Simulation/Traffic/Pathfinder.Hierarchy.cs` |
| Measured lane speeds for route costs | `Core/Traffic/LaneCongestion.cs`, `Simulation/Traffic/TrafficSim.Congestion.cs` |
| Engine | `Simulation/Traffic/TrafficSim.cs`, `TrafficAgent.cs` |
| Keeping vehicles out of each other | `Simulation/Traffic/TrafficSim.Collisions.cs` |
| Lane changes | `Core/Traffic/LaneChangeRules.cs`, `Simulation/Traffic/TrafficSim.LaneChanges.cs` |
| Tick hook | `Simulation/Traffic/TrafficSystem.cs` |
| Commands | `Commands/TrafficCommands.cs` |
| Drawing | `Presentation/Traffic/TrafficPresenter.cs` |
| Console | `UI/Console/TrafficConsoleCommands.cs` (`traffic`) |
| Nearest lane to a point | `Simulation/Traffic/LaneLocator.cs` |
| Economy seams | `Simulation/Traffic/TrafficEconomy.cs` |
| Traffic beyond the governed municipality, summed | `Core/Traffic/OutsideFlows.cs`, `Simulation/Traffic/TrafficSim.Outside.cs`, `TrafficSystem.Territory.cs` (tests: `OutsideFlowsTests`, `TrafficBeyondTests`) |
| Saving | `Simulation/Traffic/TrafficSim.Saving.cs`, `TrafficSaveSection.cs`, `Simulation/Transport/TransitRunsSaveSection.cs` |
| Tests | `Tests/EditMode/TrafficTests.cs`, `TrafficSaveTests.cs`, `TrafficCollisionTests.cs`, `LaneChangeTests.cs`, `LaneChangeRulesTests.cs` (plain .NET too) |
| Car parks, depots, stops: catalogue, owners and costs, parking supply | `Core/Transport/` |
| Parking rules by zone: charges, time limits, residents' permits (issue #183) | `Core/Transport/ParkingZones.cs`, `Commands/ParkingZoneCommands.cs`, `Simulation/Transport/ParkingRulesSaveSection.cs` (tests: `ParkingZonesTests`, `ParkingTrafficTests`) |
| Placing them, lines, saving | `Simulation/Transport/TransportEditor.cs`, `TransportSaveSection.cs`, `Commands/TransportCommands.cs` |
| Car trips through parking, buses on lines | `Simulation/Transport/ParkingTraffic.cs`, `BusService.cs`, `TransportSystem.cs` |
| Tools, drawing, console | `Presentation/Transport/`, `UI/Hud/TransportHud.cs`, `UI/Console/TransportConsoleCommands.cs` (`parking`, `bus`) |
| Tests | `Tests/EditMode/TransportModelTests.cs` (plain .NET too), `TransportTests.cs` |

Saved games keep the traffic exactly (`traffic.agents`, see
[SAVES.md](../SAVES.md)): agents with their routes and places, queues,
junction requests and pending events, freight vehicles, parked cars and
electric cars' charge; buses and their riders in `transport.runs`. A loaded
game goes on as the saved one would have.

Finished agents are kept an hour of the movement clock after their trip
ended (`TrafficSim.FinishedKeptTicks`), so whoever reads an ending late still
sees it, then forgotten: ids are handed out in order and never reused, and a
forgotten id reads as a bare finished agent. Memory and saves hold only the
agents on their way and those that ended within the hour, however many trips a
game makes (issue #143, `TrafficSim.Agents.cs`).

Not yet: passengers on buses and bikes on their own lanes in the demo (the
game's cyclists ride since issue #174, see Cyclists). The
first performance pass (issue #143) found the step within its budget and kept
the engine in plain C# objects; why the hot loops are not Burst jobs yet, and
what moving them would take, is in [PERFORMANCE.md](../PERFORMANCE.md).
