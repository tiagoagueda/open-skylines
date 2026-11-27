# Public transport and deliveries

How people and goods move by road other than in private cars: bus lines,
stops, timetables, passengers, fares, operators, and vans and lorries loading
at buildings. Buses come first, but the model is written for **every mode**:
trolleybuses, coaches, trams, light rail, metro, trains, ferries and cable cars
reuse the same lines, stops, timetables, vehicles, operators, fares and
passengers. Only the guideway the vehicles run on and a few defaults differ.

Code: `Core/Transit` (plain .NET, tested by `dotnet test DotNet/OpenSkylines.Pure.sln`),
`Core/Transport/Deliveries.cs`, `Simulation/Transport/BusService.cs`,
`Simulation/Transport/TransitDemandSystem.cs` and
`Simulation/Traffic/TrafficEconomy.cs` (freight). Console: `bus`, `transit`
(see [COMMANDS.md](COMMANDS.md)). Rules: the `transit` table
(see [RULESETS.md](RULESETS.md)).

## The shared model

| Concept | Type | What it is |
| --- | --- | --- |
| Mode | `TransitMode`, `Guideway` | Bus, trolleybus, coach, tram, light rail, metro, commuter, heavy and high-speed rail, ferry, cable car. Each has a guideway (road, rail, water, cable), a walking reach to its stops (500 m to a bus stop, 900 m to a metro station, 1.2 km to a railway station) and a minimum layover |
| Stop or station | a stop key | Anything vehicles call at: a bus stop pole or shelter today, platforms and piers later. Stops are keyed by their persistent id |
| Line | `TransitLine` | A label, a mode, a shape, stops, a vehicle type, an operator, a depot and a timetable |
| Shape | `LineShape` | `Loop`: round and round, resting at the first stop. `TwoWay`: out through the stops to the far terminus, rest, back through the return stops (the outbound ones reversed unless the line names its own, for the stop across the street), rest. A terminus stop is called at once |
| Round | `TransitLine.RoundStops` | Every call a vehicle makes over one round, in order. Riders' legs are places in the round, so a stop served both ways has a queue for each direction |
| Timetable | `Timetable`, `ServicePeriod`, `ServiceDay` | Periods of the day with a headway, for weekdays, Saturdays and Sundays/holidays. The standard urban one: 6 to midnight, every 8 min in the weekday peaks (7-10, 16-20), 12 between, 20 in the evening; 12-20 on Saturdays, 20-30 on Sundays |
| Service plan | `ServicePlan` | The round's running time, the layover at each terminus (at least 3 min for buses, or 12 % of the running time), the cycle, and the vehicles a headway needs (`ceil(cycle / headway)`); with fewer vehicles the headway stretches to `cycle / vehicles` |
| Vehicle type | `TransitVehicleType` | Seats, capacity, comfort capacity, door channels, boarding and alighting seconds, and costs, all from the vehicle's spec in its asset (see [ASSETS.md](ASSETS.md), "Vehicles"), so modded vehicles work the same |
| Rider | `Rider`, `TransitLeg` | Someone on a public transport trip: legs (line, board at, alight at), waits, fare paid |
| Operator | `TransitOperator` | Municipal company, concession (gross or net cost), or authority |
| Fares | `FareRules` | Flat, distance or free; integrated tickets, monthly passes, concessions by age and study |

## Choosing a line's vehicle

Each line picks one vehicle type from the vehicles of its mode
(`TransitVehicleCatalog.ChoicesFor`). Buses: the 12 m city bus, the 18 m
articulated bus, the electric midibus (`bus.midi`) and minibus
(`bus.mini`, for quiet lines and narrow streets); trolleybuses and the four
trams for their lines. Vehicles of other packages join by their role
(`bus`, `trolleybus`, `coach`, `tram`, `metro`) when the asset catalog
loads (`TransitVehicleCatalog.Refresh`), with the asset id as their id.

What the choice changes, all from the vehicle's asset:

- **Capacity and comfort**: seats and standing room; crowding above the
  comfort load slows boarding.
- **Stops**: door channels and boarding seconds set the dwell, so a
  one-door minibus stands longer per passenger than a three-door bus, and
  the round takes longer.
- **Traffic**: the buses take the vehicle's length in the lane and its
  acceleration (`BusService.ProfileOf`), and are drawn as its model. Buses
  out on the road when the vehicle changes finish their leg as they were.
- **Money**: running cost per km (energy at fleet prices, maintenance) and
  per hour (the driver), and the fixed yearly cost per vehicle (the price
  over its life, yearly maintenance, insurance), which the municipality
  pays monthly for its own company's fleet with spares.
- **Range**: a battery bus does its range on a charge (overnight at the
  depot). Not enforced on the road yet; the fleet estimate counts the
  vehicles a line needs so none runs out in a day.

`FleetEstimate` (Core/Transit/LineEconomics.cs) works out, for a line's
round (`LineGeometry`, from the legs the buses learnt, or from the stops
before any has run) and timetable, what each vehicle would take: the round
with its dwells and rests, vehicles at the busiest headway, vehicles the
range needs (a weekday's kilometres over 85 % of a charge), the fleet with
one spare in ten, comfortable places an hour at peak, a year's running and
fixed costs (251 weekdays, 52 Saturdays, 62 Sundays and holidays), what
buying the fleet costs, CO₂, and the cost per place-km. The lines panel
shows one card per vehicle; `bus vehicles <line>` lists them.

## Timetables by time of day

A line's timetable is a list of service periods (from, to, headway) for
weekdays, Saturdays and Sundays/holidays, saved with the line
(`BusLinePeriod`, save version 3). Lines from older saves, or set with
`bus timetable ... every|peak`, keep the peak and off-peak minutes until
given periods. Presets: frequent, urban (the standard), suburban, rural
(`Timetable.Preset`). Edits (`Timetable.SetHeadway`, `Split`,
`MergeWithNext`, `MoveBoundary`, `CopyDay`) keep periods at least 30
minutes long, inside the day and not overlapping; headways step through
the usual clock-face intervals (2, 3, 4, 5, 6, 7½, 8, 10, 12, 15, 20, 30,
40, 60, 90 and 120 minutes, then none).

## The lines panel

`UI/Hud/LinesPanel.cs`, on B or from the buses menu. Pictograms first,
names and explanations in tooltips; it reads the lines and the running
service and acts only through commands:

| Part | Pictograms |
| --- | --- |
| Lines | A chip per line in its colour, with its mode; plus starts the line tool |
| Line | Number badge; colour (each click the next of the palette); loop or there and back; operator (municipal company, gross or net concession); close |
| Vehicle | A card per vehicle of the line's mode: length, electric, places, fleet needed, yearly cost, CO₂ (tonnes a year), and a battery figure when the range needs more vehicles. The chosen one is lit |
| Buses | Fewer, the number running, more; what the timetable needs at peak (a warning when fewer run); the round in minutes |
| Timetable | Presets; weekday, Saturday and Sunday; the day as 24 hours shaded by frequency; per period: earlier or later, more or less often, split, join; same as weekdays; no service |
| Stops | In order, with the distance to the next: show it, call earlier or later, call next at the bus stop nearest the middle of the screen, stop calling there |
| Yesterday (or today so far) | Riders, load, average wait, left behind, fares, costs, the share fares cover (amber under 25 %), busiest hour, and the load hour by hour (amber where vehicles ran crowded) |
| Fares (the ticket button; again for the lines) | Single ticket, monthly pass and the price per extra zone, each cheaper or dearer; fare zones: fewer or more rings, narrower or wider, centred where the camera looks, and the stops in each zone; apply, or back to the ruleset's prices. Read-only, with the reason, where another level runs the buses (`UI/Hud/LinesPanel.Fares.cs`) |

Commands: `SetBusLineServiceCommand` (vehicle, shape, operator, colour),
`SetBusLineBusesCommand`, `SetBusLineTimetableCommand`,
`SetBusLineStopsCommand`, `RemoveBusLineCommand`, `SetTransitFaresCommand`.

## Lines on the map

The Transit lines overlay (the overlays button) draws every line, bus,
trolleybus, tram and train, over the city in its colour, along the streets
and track its vehicles take from stop to stop (`BusService.RoutePath`; a leg
that does not route, or a line not running, is drawn straight). Each stop
has a disc and, over it, a pictogram of its line's mode in the line's
colour. Clicking near a line, with no tool in hand, opens it in the lines
panel (`LinePicking`: the nearest line within 12 m, the lower number on a
shared street). Drawing: `Presentation/Transport/LineMapView.cs`;
pictograms, picking and the overlay entry: `UI/Hud/LinesPanel.cs`.

A line's colour (`BusLine.Colour`, 0xRRGGBB) is the one the player chose
in the panel, or 0 for none: then it takes its number's from the palette
(`Core/Transit/LineMap.cs`, `LineColours`), the colours lines always had.
Saved with the line (`transport.facilities` version 4; older saves load
with no colour chosen).

## Running a line (buses)

Each bus leaves its depot for the first terminus and serves the round:

1. **At a stop** riders whose leg ends there get off, then those waiting for
   this line in this direction get on, first come first served, up to the
   bus's capacity. The rest stay and wait for the next bus (counted as *left
   behind*).
2. **Dwell**: door time plus the longer of everyone getting off and everyone
   getting on, spread over the door channels (`DwellModel`, after TCRP Report
   165). Buses without all-door boarding take people on through the front
   door only; above comfort load boarding takes half as long again.
3. **At a terminus** a bus rests at least its layover, then leaves only at the
   headway the timetable gives for the current calendar hour. Extra buses
   wait there off-peak; nobody leaves while the line is not running (at
   night on the standard timetable).
4. **Legs** are bus trips in traffic, so buses queue at junctions, use bus
   lanes and take the near-side lane of the next stop (any lane within 30 m:
   a stop beside a two-way street serves both directions). Leg times are
   learnt from the buses and feed the plan and the journey planner.

## Trams and trolleybuses

Tram and trolleybus lines are bus lines whose vehicle runs on electricity
from overhead wire: the same rounds, timetables, riders, fares and
operators, run by the same service (`BusService`). The line's vehicle decides
its mode (`bus vehicle <line> <type>`); a line from a tram depot runs trams,
a line from a bus depot buses or trolleybuses.

| Vehicle | Type id | Gauge | Steepest | Wire | Battery |
| --- | --- | --- | --- | --- | --- |
| Low-floor tram, 30 m | `tram.lowfloor` | 1435 mm | 8 % | needs it | none |
| Heritage tram, 9 m | `tram.heritage` | 1435 mm | 9 % | needs it | none |
| Hill tram, 9 m | `tram.hill` | 1000 mm | 13.5 % | needs it | none |
| Heritage streetcar, 14 m | `tram.streetcar` | 1435 mm | 7 % | needs it | none |
| Trolleybus, 12 m | `trolleybus.standard` | | 16 % | uses it | 20 km (dual-mode) |

Every number comes from the vehicle's asset (docs/ASSETS.md, "Vehicles"):
`gauge_mm`, `max_gradient_pct`, the `overhead_wire` energy source and, for a
dual-mode trolleybus, the battery's `secondary_range_km`.

**Track and wires.** Road supplements lay them (`road tram on`, `road
trolleybus on`, or the *Street with tram* and *Avenue with trolleybus*
presets). Tram track becomes lanes only trams use (`LaneKind.Tram`, travel
mode `Tram`) that join only other track at junctions, so trams queue,
signal and give way with the rest of the traffic but never leave the rails.
Tram track carries its contact wire; trolleybus wires cover every vehicle
lane of their road (the poles reach across the carriageway).

**Gauge.** A road's track is standard gauge (1435 mm) unless the road says
otherwise (`road gauge metre` or `road gauge <mm>` before building or
upgrading it; saved with the road). A tram only uses track of its own
gauge: the metre-gauge hill tram cannot run on standard track, nor a
standard tram on metre track. A line whose stops have no track of the
right gauge beside them does not run.

**Slopes.** Each lane knows its steepest slope over 20 m; a tram only uses
track it can climb (or brake down). The hill tram is the one for old-town
streets steeper than 8 %.

**Trams and their side.** Trams keep to the tram side of the game's
traffic sides (right by default). Where it differs from the road side, each
track of a street carries the other direction.

**Trolleybuses off the wire.** A trolleybus keeps to wired lanes. Where its
stop or the way to it has no wire (or the wires are dead), a dual-mode
trolleybus goes on its battery as long as the charge lasts the leg: it
spends a metre of range per metre off the wire and gets back half a metre
per metre under it (in-motion charging); it is full again at the depot. A
leg the battery cannot cover waits and tries again (`bus` counts these).

**Power.** Each tram or trolleybus depot is a traction substation: it feeds
its lines' wires from the medium- or low-voltage network within 150 m of
the depot (`TractionPower`). It draws at least 20 kW, plus each vehicle out
at its wire energy per km times 18 km/h (63 kW a low-floor tram, 32 kW a
trolleybus), and in a shortage it is shed after homes and shops. While a
depot has no power its trams stand where they are and its trolleybuses run
on their batteries.

**Depots.** A tram depot (`tram.depot`, 12 trams) must have its gate on a
street with tram track; tram stops are the ordinary kerbside stops, beside
tram track. Trolleybuses use bus depots and stops. Who builds tram depots is
the ruleset's `rail.tram` network owner; their cost is
`transport_facilities.tram_depot` (docs/RULESETS.md).

## Demand: where riders come from

Every trip the people model hands out (commutes, school, shopping, leisure
and the trips home) chooses how it is made in `TransitDemandSystem`:

- The **journey planner** (`JourneyPlanner`) finds the best way by public
  transport on the lines running now: walk to a stop in reach, wait half the
  headway, ride, change (walking up to 250 m between stops, at most three
  changes), ride, walk to the door. It minimises generalised time as
  transport planners do: walking and waiting count double, each change adds
  five minutes.
- **Mode choice** (`ModeChoice`) is a multinomial logit on generalised minutes
  and money at the traveller's value of time: walking the whole way, cycling,
  driving (only with a household car; driving time from the road network,
  plus parking and running costs) and public transport (the journey plus its
  fare for this person: children free, students and over-65s less, commuters
  at the pass price). The draw comes from the trip's own seeded random number,
  so replays choose the same. Country tastes are ruleset biases.
- Trips that go by public transport pay their fare at once. Walking, cycling
  and driving trips go on to traffic (or the stand-in) with their mode set.

### Fares and fare zones set by the player

The ruleset's `transit.fares` are the starting point. Whoever runs the buses
by the ruleset's `networks.transit.bus` (the municipality by default; refused
where a metropolitan authority, the state or private operators run them) may
set over them, in the lines panel's fares view (the ticket button):

- the single ticket and the monthly pass (`FarePolicy`; €0 to €20 and €0 to
  €300; both 0 make transit free, a price on a free ruleset makes it flat);
  concessions, transfer time and distance fares stay the ruleset's;
- **fare zones** (`FareZones`): up to 8 rings round a centre, at least 200 m
  apart, evenly spaced in the panel; a stop is in the ring it stands in, and
  everything beyond the last ring is the outermost zone. Each ticket costs
  `PerZoneCents` (€0 to €10) more for every zone it covers beyond the first,
  from the innermost to the outermost stop it touches (an integrated ticket
  over the whole journey, else each leg its own). The monthly pass covers
  every zone.

`SetTransitFaresCommand` sets them (permission `transport.lines`). While
politics runs a player's change goes through `PoliticalGate.TransitFares`,
decided as `fees` are (`PlayerRequests.TransitFares`): where the ruleset
wants a vote it becomes a proposal and its approved copy applies once
enacted. The fares in force (`FareState.Effective`) feed mode choice and are
what riders pay, so dearer fares mean fewer riders and more money per rider.
They live on the transport networks singleton (`FareSettings`,
`FareZoneRing`), saved with `transport.facilities` version 5; older saves
load with the ruleset's fares and no zones. `transit` in the console shows
the fares in force.

### Sampling: why one rider in 24

Vehicles move on the movement clock, at real speeds and real headways. People
plan on the calendar clock, which runs faster: at the default pace a whole day
of trips reaches the stops in one hour of play. If every trip rode, an hour's
buses would carry a day's passengers. So one public transport trip in
`TransitSampling.Factor` rides as a simulated rider (24 at every pace the game
has, after the people model's own sampling at faster paces); loads, crowding
and waits on each bus are then those of an average real hour. The other trips
are counted at once with the journey the planner found. Statistics multiply
riders back up to real trips by `TransitStatsBook.TripsPerRider`
(`TransitSampling.RealTripsPerRider`: the 24 requests per rider times each
request's weight, so 24, 168 or 720 by pace), riders who gave up included;
the mode split and fares add each request's weight (see
[PEOPLE.md](PEOPLE.md#sampling-and-statistics)). Running costs count each bus-hour on the road as
the calendar hours it stands for. Riders report their real door-to-door time
back to the people model, which feeds commute satisfaction.

Riders who wait longer than `max_wait_minutes` give up (reported as not
arrived); so do riders of a line that is closed or rerouted.

## Supply and demand statistics

`TransitStatsBook` keeps, per line and calendar hour, for today and yesterday:
departures, boardings, alightings, people left behind, place-km and
passenger-km (their ratio is the load factor), the highest load leaving a
stop, crowded calls (above comfort load), and waits. Per line it also keeps
bus-km, bus-hours and fares. The day's mode split counts every trip by mode,
trips that found no public transport journey and riders who gave up.
`bus lines` and `transit` show them.

## Money

Fares are charged as trips choose public transport. By the line's operator:

| Operator | Fares | Running costs | Payments |
| --- | --- | --- | --- |
| Municipal company (default) | to the municipality (`fee:transit_fares`) | paid per bus-km and bus-hour (`transit:operations`), and the fleet's fixed yearly costs monthly (`transit.fleet`) | none |
| Concession, gross cost | to the municipality | the operator's | the municipality pays a price per bus-km (`transit:concessions`) |
| Concession, net cost | the operator keeps them | the operator's | a smaller price per bus-km |
| Authority (region, state) | not the municipality's | not the municipality's | none |

Running costs come from the vehicle spec: maintenance and energy per km
(diesel at €1.50 a litre, electricity at €0.15 a kWh), a driver at €28 an
hour with overheads, and per year the price over the vehicle's life,
yearly maintenance and €3 000 insurance. Depots and stops keep their own
upkeep (`transport.facilities`).

## Freight: loading and unloading

Road shipments of the economy become vehicles (`Deliveries`,
`TrafficFreightCarrier`):

- **Vehicles by weight**: full 25 t articulated lorries while the goods fill
  them, then the smallest that takes the rest: a van (1.4 t), a rigid lorry
  (9 t) or another articulated lorry.
- **Bays** come from what a firm does and its floor area: producers a dock
  per 2 000 m² (at least one), shops a yard per 2 500 m² (smaller shops unload
  at the kerb), offices and services the kerb. External links have 8 docks.
- **Handling time**: a few minutes to pull in and do the paperwork (3 for a
  van, 6 for a rigid lorry, 10 for an articulated one), then the goods at the
  bay's rate: about 100 kg a minute by hand trolley at the kerb, 400 with a
  pallet truck in a yard, 1.5 t with a forklift at a dock; bulk tips, liquids
  pump, cold chain is a fifth slower.
- Vehicles **queue** for a free bay; at the kerb, a vehicle that finds the
  loading zone taken double-parks instead (counted; blocking the lane comes
  with kerbside detail in traffic).
- **Loading zones** are the kerb bays reserved for loading (`road bays loading
  <per 100 m>`, or the loading pictogram). A kerbside delivery uses the nearest
  zone within 80 m of the door, as many vehicles at once as the zone has bays,
  shared by every shop around it; when they are all taken, it double-parks.
  With no zone near, it stops at the shop's own frontage (one vehicle at a
  time; the next one double-parks).
- Goods are delivered when the last vehicle of the shipment is unloaded.

`transit freight` shows the vehicles, bays, loading zones used (and deliveries with none near), double-parking and queuing.

## Next

- Battery range on the road for battery buses: charging at termini or a
  mid-day return to the depot; mixed fleets on one line.
- Wires drawn over the roads and a switch for the trolleybus poles at the
  end of the wires; tram stops on islands in the middle of the road; tram
  loops and crossovers at termini (today a tram turns like a bus).
- Car trips through traffic instead of the stand-in. (Vehicles on their
  rounds, riders aboard and people waiting are saved: `transport.runs`.)
- Kerbside loading blocking a lane in traffic; delivery time windows.
- Rail, metro and ferries: the same lines, rounds, timetables, operators and
  riders, on their own guideways; stations with platforms as stop keys.
