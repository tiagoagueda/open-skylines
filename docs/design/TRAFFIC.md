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
- junction requests start over; freight follows its trucks across.

`traffic demo` swaps the roads for a demo grid until `traffic clear`.
`traffic trips` adds random trips on the roads until households make their
own. **Open:** the ruleset's junction priority and crossing rule reach the
demo through the console, but networks built from roads still use the
defaults (`TrafficSystem.Priority`, `PedestriansFirstAtCrossings`) until the
scripting layer sets them.

## Routes

`Pathfinder` runs A* over lanes, with turns as edges. Costs are free-flow
travel times plus small penalties (left turn 3 s, U-turn 20 s, signals 6 s,
stop signs 4 s). Each travel mode uses its own lanes: cars driving lanes,
buses driving and bus lanes, bikes bike and driving lanes, pedestrians
sidewalks and shoulders, walking either way. Ties break by state number, so a
query always gives the same route. **Open:** a hierarchical layer for 200 km
maps, live congestion in the costs, and mode choice per trip.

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
signalled). Route estimates and the pathfinder still use dry-road speeds. The
factors carry over a rebuild after a road edit; with no weather yet the roads
are dry.

**The detail area is simulation state.** It changes only through
`SetTrafficDetailCommand`, never directly from the camera, so replays and a
future lockstep multiplayer see the same choices at the same ticks.
**Open:** whether the camera drives it automatically (through commands), and
how several players' views combine.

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
  `kerb_side_after_stop`. Trams and trains never turn on red.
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

**Open:** actuated and adaptive signals, signal pre-emption for emergency
vehicles, and the ruleset hooks for these; placing turn-on-red signs from
the junction editor (the traffic network has them, the road data doesn't
yet).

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

## What traffic offers the economy

`TrafficSystem` holds the traffic side of the economy's seams
(`Core/Economy/Seams.cs`) and plugs them into `EconomySession.Services`
(again after each new game resets them):

- **`Freight`** (`IFreightCarrier`): a road shipment becomes a truck
  (10 m, 80 km/h) from the driving lane nearest the seller to the one
  nearest the buyer, and is delivered when the truck arrives, or is taken
  off in a gridlock (goods never vanish). Without a network or a route, and
  for rail, sea, air and pipelines until they exist, a shipment arrives after
  1.3 times the straight line at a typical speed per mode. Times are on the
  movement clock, like the trucks.
- **`TravelTimes`** (`ITravelTimes`): walk to the nearest driving lane, the
  quickest free-flow drive, walk to the door; -1 when either end is more
  than 1 km from a road or there is no route; a straight-line estimate when
  there is no network yet. **Open:** congestion and transit in commute times.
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

**On the map.** In the Traffic map mode, a post stands at each road
leaving the map (`Presentation/Traffic/ExternalLinkMarkers.cs`), taller for
more freight capacity and coloured by how full it is today (the larger of
freight and commuters against capacity): grey unused, green under half,
yellow under four fifths, orange under full, red full. The legend lists
the first six with their class, lanes in and out, freight today against
capacity and in-commuters against capacity.

**Open:** links to neighbouring regions rather than the outside world as a
whole, in-commuters' cars driving in on the traffic network, and the
lorries' share and loads from the ruleset.

## Parking (21 November 2026)

Car trips park. The supply (`Core/Transport/ParkingSupply.cs`) is every bay of
the city, rebuilt with the traffic network and whenever car parks change:

- **Kerbs**: each parking lane of a road's cross-section holds one car every
  5.5 m (a 5 m car and room to pull in), split into stretches of up to 10
  bays so cars park near where they go on long streets.
- **Car parks** the player places (see below): their bays at the entrance,
  which drivers reach from the nearest driving lane and leave on foot from
  the nearest sidewalk.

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

**Open:** cars cruising for a bay instead of holding one before they leave;
residents' own cars and the parking every building provides on its plot and
in its basements ([LAND.md](LAND.md)); time limits, residents' permits and
charges by zone; saving parked cars with the rest of traffic.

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
with ages and breakdowns, stops' bays (more than one bus at once), bus bays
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
| Engine | `Simulation/Traffic/TrafficSim.cs`, `TrafficAgent.cs` |
| Tick hook | `Simulation/Traffic/TrafficSystem.cs` |
| Commands | `Commands/TrafficCommands.cs` |
| Drawing | `Presentation/Traffic/TrafficPresenter.cs` |
| Console | `UI/Console/TrafficConsoleCommands.cs` (`traffic`) |
| Nearest lane to a point | `Simulation/Traffic/LaneLocator.cs` |
| Economy seams | `Simulation/Traffic/TrafficEconomy.cs` |
| Saving | `Simulation/Traffic/TrafficSim.Saving.cs`, `TrafficSaveSection.cs`, `Simulation/Transport/TransitRunsSaveSection.cs` |
| Tests | `Tests/EditMode/TrafficTests.cs`, `TrafficSaveTests.cs` |
| Car parks, depots, stops: catalogue, owners and costs, parking supply | `Core/Transport/` |
| Placing them, lines, saving | `Simulation/Transport/TransportEditor.cs`, `TransportSaveSection.cs`, `Commands/TransportCommands.cs` |
| Car trips through parking, buses on lines | `Simulation/Transport/ParkingTraffic.cs`, `BusService.cs`, `TransportSystem.cs` |
| Tools, drawing, console | `Presentation/Transport/`, `UI/Hud/TransportHud.cs`, `UI/Console/TransportConsoleCommands.cs` (`parking`, `bus`) |
| Tests | `Tests/EditMode/TransportModelTests.cs` (plain .NET too), `TransportTests.cs` |

Saved games keep the traffic exactly (`traffic.agents`, see
[SAVES.md](../SAVES.md)): agents with their routes and places, queues,
junction requests and pending events, freight vehicles, parked cars and
electric cars' charge; buses and their riders in `transport.runs`. A loaded
game goes on as the saved one would have.

Not yet: trips from households, passengers on buses,
bikes on their own lanes in the demo, and a performance pass (the engine is
plain C# objects, ready to move hot loops to Burst once the model settles).
