# One route graph for every way of getting about

Issue #181 (milestone M5, "Getting around"). Code: `Core/Routing/`
(`RouteGraph`, `RouteGraphBuilder`, `RouteCosts`, `RouteSearch`,
`RouteNetwork`); tests: `Tests/EditMode/RouteGraphTests.cs` (plain .NET).

Before this, the ways of moving were routed apart: `Pathfinder` over the
lanes (traffic, one mode at a time), `JourneyPlanner` over the public
transport lines (with straight-line walks), and #117's `TravelGraph` /
`TransitAccess` for accessibility (walking plus transit, isochrones only).
The route graph joins them so one query answers a whole trip: walk to the
car, drive, park, walk to the station, wait, ride, change, ride, walk to the
door. It is the base the mode choice issues build on (#176 parking and
tolls, #177 cycling time, #178 comfort, #179 commute times with congestion
and transit, #180 park-and-ride, #212 outside commuters on the networks).

## The graph

Nodes are in **layers** (`RouteLayer`): `Walk`, `Bike`, `Car` (copies of the
walking, cycling and driving `TravelGraph`s that
`Simulation.Accessibility.AccessGraphBuilder` makes from the traffic
network's lanes: a node at every junction and every 120 m along a street,
free-flow times, a few seconds per junction), `Stop` (a public transport
stop, on foot) and `Line` (aboard a line at a place of its round).

Edges carry a kind (`RouteEdgeKind`), free-flow seconds, metres, an own
charge in cents (a toll; 0 for now) and, for public transport, the line and
the place in its round:

| Kind | From → to | Seconds |
| --- | --- | --- |
| `Walk` | streets; street ↔ stop (3 nearest corners within 250 m; an underground station's stair heads, #203); stop → stop within 250 m | walking at 1.3 m/s with the streets' detour |
| `Bike`, `Drive` | along the lanes the mode may use, one way where the lane is | the mode's free-flow speed |
| `Park` | car node → nearest walking node within 150 m | the walk; the cost model adds parking time and price |
| `LockBike` | bike node → nearest walking node within 150 m | the walk; plus locking time |
| `Board` | stop → the line's place | 0; the cost model adds half the *current* headway |
| `Ride` | place → next place | the line's leg seconds and metres |
| `Alight` | place → stop | 0 |
| `Unpark`, `UnlockBike` | (virtual) the origin door → a car or bike node | the walk to it; plus the start time |

**Transfer points, and why a trip cannot get back into its car.** Nothing
leads *into* the car or bike layers: a trip enters them only at its origin
(the search's `Unpark` / `UnlockBike` starts) and leaves them by parking or
locking. So "drive, park, walk, ride" (park-and-ride) and "cycle, lock, ride"
are possible, and "walk, then drive" or "ride, then pick up a car somewhere"
are not, without any per-trip state in the search. A shared bike or car
scheme would add edges into those layers at its docks.

**Lines.** Each line has a node per place of its round. Where a two-way
line turns at a terminus, riders who arrive must get off (they may not ride
past the end of the direction they boarded, `TransitLine.SegmentEnds`), so
that place has a second node to set off from; on loops one node per place
serves both. Boarding and getting-off edges carry the place index, so a
route converts back to the `TransitLeg`s (line, board place, alight place)
that riders, fares and statistics use. Headways are not baked into edges:
`RouteGraph.SetHeadway` changes them and the wait is read at search time,
so the hourly timetable needs no rebuild (`RouteNetwork` copies them in).

## The search

`RouteSearch.Find(RouteQuery, RouteCosts)` is Dijkstra on generalised
seconds from door to door:

- **Starts**: walking to the 4 nearest street nodes within 400 m
  (`RouteQuery.AccessMetres`); with public transport, straight to every stop
  within its lines' walking reach (`TransitModes.WalkReachMetres`, as the
  journey planner); with a bike or car allowed, getting it out at the 4
  nearest bike or car nodes.
- **Ends**: the same nodes around the destination, by walking, locking the
  bike at the door, or parking the car there (a car trip always ends with a
  `Park`, so parking costs always apply).
- `RouteQuery.Modes` is the mask of what the trip may use (walking always):
  `Walk | Transit` is today's public transport journey, `Walk | Car` driving
  with parking, `Walk | Bike` cycling, `All` the best trip however it goes
  (park-and-ride and bike-and-ride included). Boarding is refused without
  `Transit`.
- It stops when nothing left can beat the best trip found, or past
  `RouteQuery.MaxCost` (3 h by default). `LastSettled` is its work.
- **Deterministic**: equal costs settle by lower node index, equal trips by
  lower end node, only float additions; graphs keep insertion order.
  One `RouteSearch` per graph and thread (it reuses its arrays).

The result (`RouteResult`) lists the legs in order (consecutive edges of a
kind merged; a ride is one line from boarding to getting off, preceded by
its wait), with totals: `Seconds`, `Cents` (no fares), `GeneralisedSeconds`,
`SecondsOf(kind)`, `MetresOf(kind)`, `Rides`, `Transfers`, `UsesCar`,
`UsesBike`, `UsesTransit`, `MainMode` (car if it drove, else public
transport if it rode, else bike, else walk) and `ToJourney()`: the public
transport part as a `Journey` (everything before the first wait is access,
so a park-and-ride's drive is access; walks between rides are transfers;
the rest egress), for `Rider`s, `FareRules.FareFor` and `ModeChoice`.

## The costs, and extending them

`RouteCosts` turns an edge into generalised seconds:

    weight(kind) × Seconds(edge) + Cents(edge) × 3600 / value of time
      + ComfortSeconds(edge) + (boarding ? change penalty : 0)

Defaults match the journey planner (walk and wait ×2, ride, cycle and drive
×1, 300 s per change; the first boarding's penalty is taken off again, so
only changes count) and the mode choice table (`RouteCosts.From(ModeChoiceParams)`:
value of time, car running cents per km, minutes to park at each end). On
`Park`, `Unpark`, `LockBike` and `UnlockBike` the edge's own seconds are the
walk to or from the vehicle and weigh as walking; the fixed seconds weigh as
the vehicle. Virtual edges at the doors have `From = To =` the network node,
so hooks see where the car is parked.

The later issues subclass it and override:

- `Seconds(edge, graph)`: congested driving times by lane (#179; the graph
  could carry the lane id per edge when that lands), transit in-vehicle
  times from the running service.
- `Cents(edge, graph)`: tolls (`RouteEdge.Cents`) and, through the separate
  `ParkingCents` hook, parking prices by place (`RouteCosts.Parking`,
  `ParkingHours`, `FreeParking`; #176, see "Parking charges and tolls" below).
- `ComfortSeconds(edge, graph)`: never negative. By default it reads
  `RouteCosts.TravelComfort`, a `RouteComfort` (#178), so the subclasses
  for the other hooks keep it: crowding on `Ride` edges by line id
  (`SetLineLoad`: riders per vehicle against seats, comfort and crush
  capacities, `TripComfort.CrowdingMultiplier`), the weather on walks
  (×(factor − 1) of the weighted seconds), on cycling edges and on half of
  each `Board` wait (open stops), and the climb on walking edges from
  `HeightAt` at their two ends (8 s a metre, weighed as walking; cycling
  edges have theirs in their seconds). Heights are kept per node of one
  graph; the simulation refills it every tick from saved state.
  `BikeRouteCosts` (#177) overrides the hook for the cycling search only.
- `Weight(kind)`: per-traveller or per-purpose weights.

Overrides must be deterministic (no clocks, no unordered collections):
trips replay. Fares stay outside the search (they depend on the whole
journey and on the rider); add them to the result as `TransitDemandSystem`
does.

## In the game

`TransitDemandSystem` keeps a `RouteNetwork` over the streets as walked
(rebuilt when the traffic network object changes; it is rebuilt from the
saved network on load, so a loaded game routes the same) and the lines in
play (buses, trams, trains and the people movers, their headways copied in
each tick), and finds each trip's public transport journey with
`Walk | Transit` on it instead of `JourneyPlanner.Plan`. So the walks to, between
and from stops follow the streets where there are streets (and straight
lines where there are none, as before). A trip whose best `Walk | Transit`
route rides nothing has no transit journey (walking does better); the
`NoTransitJourney` statistic counts those too. Mode choice itself still uses
its own estimates for walking and driving; cycling has its own search (below).

## Cycling for mode choice

Issue #177. Code: `Core/Routing/BikeRouting.cs` (`BikeTimes`, `BikeComfort`,
`BikeRouteCosts`, `BikeOwnership`), the cycling layer in
`AccessGraphBuilder.Build(network, AccessMode.Bike, comfort)` and
`TransitDemandSystem.CycleOverStreets`; tests: `Tests/EditMode/BikeRoutingTests.cs`.

- **The cycling layer** keeps the lanes a bike may use (`TrafficNetwork.Allows(Lane,
  Bike)`: no motorways, `BikeRules`), and between two junctions the one that
  *feels* quickest: its riding time times `BikeRules.MixedTrafficFactor` (1 on a
  cycle lane or track, 1.45 among 50 km/h cars), so a cycle lane beside a
  carriageway wins. Each 120 m stretch takes `BikeTimes.RideSeconds`: 4.2 m/s
  (less on a slower lane) times the **hill factor** from the lane's own heights
  (the terrain under the road): 1 + 12 × grade uphill (at most 4, pushing),
  1 − 4 × grade downhill (at least 0.7, braking). The accessibility layer is the
  same graph, so cycling isochrones see the hills too.
- **Cycle lanes preferred.** The builder records each edge's factor in a
  `BikeComfort`; `BikeRouteCosts` adds (factor − 1) × the edge's seconds as
  comfort, so the search detours to cycle lanes and quiet streets when the
  detour is modest, and the route's `GeneralisedSeconds` is the felt time while
  `Seconds` is the real one.
- **Mode choice** (`ModeChoice.BikeFeltMinutes`): a `Walk | Bike` search from
  door to door (getting the bike out and locking it, a minute each) gives
  `TripOptions.BikeSeconds` and `BikeGeneralisedSeconds`; the utility is the
  generalised minutes times the cycling effort (1.3) and the weather, plus the
  bias, as before. With streets but no route (`NoBikeRoute`), cycling is out;
  without streets, or when walking beats every ride, the straight-line estimate
  (`ModeChoice.BikeMinutes`) stays. The search has its own `RouteNetwork`
  (walking and cycling layers, no lines), rebuilt when the traffic network
  changes, so it does not slow the public transport search.
- **Who can cycle** (`BikeOwnership`): `mode_choice.own_bike_share` of
  households own bikes (a fixed draw per household id), and everyone in them
  aged `BikeMinAge` to `BikeMaxAge` (8 to 80) has one. Others of that age may
  take a shared bike (#175); younger children and the very old do not cycle.
- Nothing new is saved: the layer comes from the saved traffic network, and
  ownership from the household id, so a loaded game chooses the same.

Not yet: the ages are not in the ruleset's table; e-bikes (which flatten the
hills); a household with fewer bikes than riders; bike parking at the far end.

## Parking charges and tolls

Issue #176. Code: `Core/Routing/CarCharges.cs` (`ParkingPrices`,
`CarCharges`), the `RouteCosts.ParkingCents` hook, tolls in
`RouteGraphBuilder.Build(..., carTollCents)` and `RouteNetwork.SetCarTolls`,
and `TransitDemandSystem.CarCharges.cs`; tests: `Tests/EditMode/CarChargesTests.cs`.

- **Tolls** are the traffic network's toll barriers and gantries
  (`Intersection.TollCents`, set by the junction tool; on state roads only the
  state may set them, see ROADS.md). The driving layer's first nodes are the
  intersections, so a toll is the `RouteEdge.Cents` of every driving edge into
  that node: paid each time the car passes. A toll changes the network's
  `ControlRevision`, and the car graph is rebuilt with the new tolls. Drivers
  go round a toll when the detour costs less than the toll at their value of
  time.
- **Parking** is priced where the car is left: a `Park` edge costs the
  hourly fee of the public parking place nearest its car node
  (`ParkingPrices`: kerb stretches and car parks of the `ParkingSupply`, any
  owner; reachable, ordinary bays; within 400 m, else free) times the hours
  the car stays (`CarCharges.WorkStayHours` 8.5, school 7, shopping 1, leisure
  2, escorting 0.25). Fees are read live (a new price counts at once);
  occupancy is not looked at, so the price is deterministic. The search may
  park further off and walk to park cheaper. Going home, and to a building
  with its own bays (`ParkingSupply.BuildingAt`), parking is free.
- **Mode choice**: for each trip with a car, a `Walk | Car` search on its own
  `RouteNetwork` (walking and driving layers, no lines; rebuilt when the
  traffic network or the tolls change) gives the route's money less the
  car's running costs (mode choice counts those itself) as
  `TripOptions.CarChargesCents`, weighed at the value of time. When walking
  beats every drive, the car still pays the price at the door. With no tolls
  and no paid parking anywhere, no search runs and the charges are 0.
- Nothing new is saved: tolls come from the saved network, prices from the
  car parks and the ruleset (`parking_fee_per_hour`,
  `street_parking_fee_per_hour`), so a loaded game charges the same.

Parking zones with their own prices (issue #183, see TRAFFIC.md "Parking
rules by zone"): a district's kerb charge is the price on its kerbs here
(`ParkingPlace.HourlyFee`, a visitor's), and its residents-only kerbs are no
place to park; household car agents now choose bays by price too
(`ParkingSupply.Cheapest`). Not yet: a resident's permit or a time limit in
the mode choice price, taxis paying tolls, and the drive time itself from
this search (#179).

## Changes inside a multimodal hub (#195)

A stop whose `TransitGraph.Stop.Hub` is set (by `TransitHubs.ApplyTo`; see
docs/TRANSIT.md "Hubs") gets a **transfer node** in the `Line` layer (so no
trip starts or ends there; it carries the stop key). Getting off at that stop
lands there instead of on the stop node; from it a free `Walk` leads out to
the stop, `Walk` edges lead to the transfer nodes of the hub's other stops (a
straight walk at 1.3 m/s with no street detour, at any distance, plus each
end's way down to an underground platform), and every line calling there can
be boarded. `RouteCosts.Cost` charges a boarding from a `Line`-layer node
`HubTransferPenaltySeconds` (60 s) instead of `TransferPenaltySeconds`: only
riders who got off reach that node, so it is always a change, and the first
boarding's penalty taken off in the result is always the full one. Without
hubs the graph is the same as before; the hub ids are in the shape
fingerprint, so grouping or ungrouping stops rebuilds it.

## Commute times (issue #179)

The economy's commute times (job matching, in-commuters) are the better of
driving at the congestion commuters expect (the traffic pathfinder, see
TRAFFIC.md "Expected congestion and commute times") and public transport on
this graph: `TransitDemandSystem.CommuteTransitSeconds` searches
`Walk | Transit` with `CommuteRouteCosts` (`Core/Routing/CommuteTransit.cs`), a
`RouteCosts` whose boardings wait half the line's headway at 8:00 on a weekday
(its timetable, slowed to what its vehicles can run, `ServicePlan.HeadwayWith`)
instead of now, so a line asleep at midnight still counts; people movers wait
as now. `TransitCommuteTable` caches the result's `Seconds` per pair of 200 m
squares, searched between the squares' centres, so the time depends only on
the squares, the graph and the peak headways (the cache starts again when any
of those changes, or past 100 000 pairs): a loaded game gets the same times. A
trip that walks all the way counts (walking is a way to work too).
The economy asks once for every hiring candidate in one step, so the lines,
peak headways and streets are brought up to date and checked against the
cache once a simulation tick (`TransitCommuteTable.Refresh`, a walk over
every line), and every other question that tick only looks up
(`TransitCommuteTable.Lookup`; issue #551). A graph rebuilt in between is
never answered from the old one's times.

## Park-and-ride and bike-and-ride (issue #180)

Code: `Core/Routing/ParkAndRide.cs` (`ParkAndRideSites`, `ParkAndRideCosts`,
`ParkAndRidePlanner`), `Simulation/Transport/TransitDemandSystem.ParkAndRide.cs`
(with `ParkAndRideSaveSection`); tests: `Tests/EditMode/ParkAndRideTests.cs`.

- **Sites.** Every car park the player built (`ParkingPlaceKind.CarPark`,
  general bays, reached by a road) within 300 m of a stop of the graph, with
  its capacity and hourly fee; and bike racks at the stops of rail, metro,
  tram, light rail and ferry lines (`ParkAndRideSites.BikeRackSpaces`: 80 at a
  railway station, 40 metro, 20 tram, light rail or ferry, none at bus stops).
  They are rebuilt when the route graph or the parking supply changes; a car
  park's own drivers (`Parked + Reserved`) are read each tick. A site's `Free`
  is its capacity less those and less the vehicles park-and-ride trips left
  there (`Used`); a full site is not offered.
- **The search.** `RouteQuery.VehicleStart` makes the trip set off in its car
  or on its bike (no starts on foot or at a stop). `ParkAndRideCosts` wraps the
  costs the other trips use (comfort, hubs, congestion hooks all apply) and
  lets the car be parked, or the bike locked, only on the `Park` / `LockBike`
  edges of car or bike nodes within 150 m of a site with room (never at the
  far door), in `SiteParkSeconds` (2 min, signed bays) and at the site's fee
  for the stay (by purpose: 9 h work, 7 h school, 2 h shopping, 3 h leisure).
  A result that rides nothing is no combined trip. Trips under 1.5 km are not
  looked at.
- **Mode choice.** `TripMode.ParkAndRide` and `BikeAndRide` (appended; counted in
  `ModeSplit`) with `TripOptions.ParkAndRide*` / `BikeAndRide*`: the route's
  generalised seconds (fuel and fee in them) plus the fare, and a bias
  (`ModeChoiceParams.ParkAndRideBias` -10, `BikeAndRideBias` -15, -5 in a cycling
  country); bike-and-ride feels half the cycling weather. Offered only on trips
  that leave home with a car (park-and-ride) or a bike of the household's own
  (bike-and-ride). Without them every draw falls as before.
- **The trip.** A trip that chooses one leaves its vehicle at the site
  (`ParkAndRideSites.Take`, one per person), pays the fee (to the budget as
  `fee:parking` for municipal car parks) and rides on as any public transport
  journey (a sampled `Rider` from the stop; the drive is its access time). While
  the vehicle is there, the person has no car (or bike) at hand. Going home it
  is fetched: public transport (or a walk) back to the site, then the vehicle
  home (`ParkAndRidePlanner.PlanReturn`), the drive added to the rider's egress;
  with no way back now it is fetched by estimate. Vehicles left two days are
  fetched (`KeepDays`).
- **Saved**: section `transport.park-and-ride` (version 1): who left which
  vehicle where, when, and the totals. The sites come from the saved car parks
  and lines, the graph from the saved network, so a loaded game plans the same.

Not yet: the drive or ride to the site as a traffic agent (a `HouseholdTraffic`
hand-over: drive to the car park, take a bay, then the rider sets off from the
stop; today the car is not on the road and does not take a bay of the car park
itself, only a park-and-ride space counted beside them); a park-and-ride flag
or tariff for car parks and a bike rack asset (#195 hubs); the household's car
is not marked as out while left at a site, so another member may still drive it;
reverse park-and-ride (ride out, drive the last part) and kiss-and-ride.

## Not yet

- Driving times for mode choice from this search (the car layer, #180; mode
  choice drives on the traffic pathfinder at the expected congestion since
  #179). Park-and-ride uses it since #180 (above), cycling since #177 ("Cycling
  for mode choice" above). The transit search builds only the walking layer;
  adding the car layer is passing `AccessGraphBuilder.Build(network, Car)` to
  `RouteNetwork.Update`.
- Turn bans and lane-level costs (the layers come from the accessibility
  graphs: free flow, the fastest lane between two nodes).
- Timetabled (rather than headway-based) waits and transfers.
- Outside commuters entering at the map edge (#212): they start at the edge
  road node, or at a station or coach stop of a line leaving the map
  (docs/PEOPLE.md, "People from outside"); the part beyond the map is not
  costed in their journey yet.
- A goal-directed bound (A*) if searches on large maps prove slow;
  `LastSettled` shows the work.
