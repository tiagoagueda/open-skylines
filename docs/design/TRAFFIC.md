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
  speed limit, and an optional road id for the road code's bookkeeping.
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
- **Stop signs**: listed lanes stop for a second at the line, then give way
  to lanes without a sign; all-way stop when every lane has one.
- **Uncontrolled**: the ruleset's priority rule (`traffic.junction_priority`,
  see [RULESETS.md](../RULESETS.md)). Default (Portugal): priority to the
  right. Where the ruleset sets `pedestrian_priority_at_crossings`, vehicles
  give way to pedestrians waiting at a crossing. The road side comes from the
  game's setup (`GameSetup.TrafficSides.Road`).
  After 4 s of waiting a vehicle stops giving way, which breaks four-way
  stand-offs.

**Open:** actuated and adaptive signals, signal pre-emption for emergency
vehicles, turning on red, roundabouts (yield on entry), and the ruleset
hooks for all of these.

## Gridlock

Reservations stop vehicles blocking junctions, but a ring of full lanes can
still lock: every front vehicle waits for room on the next lane of the ring.
Once a second the engine looks for such cycles (each front vehicle waiting
20 s for room). The first vehicle of a cycle, by id, that has another way to
its destination reroutes; if none has, the first is taken off the network
(counted in the statistics). Separately, an agent that hasn't moved for 10
minutes is removed. **Open:** whether removed trips are retried later, and
how removals show up for the player.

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
  40 m of the map edge links to the outside world, with a placeholder
  capacity until links have road classes.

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
| Tests | `Tests/EditMode/TrafficTests.cs` |

Not yet: trips from households, parking,
buses, bikes on their own lanes in the demo, a performance pass (the engine is
plain C# objects, ready to move hot loops to Burst once the model settles),
and save and load of traffic.
