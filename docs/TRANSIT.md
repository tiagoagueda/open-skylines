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
| Mode | `TransitMode`, `Guideway` | Bus, trolleybus, coach, tram, light rail, metro, commuter, heavy and high-speed rail, ferry, cable car, funicular, freight, monorail. Each has a guideway (road, rail, water, cable, beam), a walking reach to its stops (500 m to a bus stop, 900 m to a metro station, 1.2 km to a railway station) and a minimum layover |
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
A rail vehicle with a `line_kind` (`light_rail`, `metro`, `commuter`,
`intercity`, `high_speed`, `tram`) joins lines of that kind instead
(`TransitVehicleCatalog.ModeOf`), so the rolling stock packs by country
(`core.vehicles-<country>`, [ASSETS.md](ASSETS.md)) offer their commuter,
intercity and high-speed trains. One with `train_cars` joins as a whole
train (`TransitVehicleCatalog.FromTrain`): its end cars and the cars
between (of its `middle_car` model, or of itself) added up for seats,
standing, doors, mass, price and maintenance, its length the cars'
lengths; a middle car is never a type of its own. Its gauge, second gauge
and second energy (a bi-mode train's diesel, a dual-voltage unit's third
rail) go to the route rules (`TrainRoutes`).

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
  per hour (the driver); the vehicles themselves are bought (see "Fleet"
  below). The estimates spread the price over the vehicle's life as a
  fixed yearly cost with its maintenance and insurance.
- **Range**: a battery bus does its range on a charge; on the road it
  spends it, charges at its depot and at fast chargers at termini, and is
  taken off its line when it runs low (see "Battery buses" below). The
  fleet estimate counts the vehicles a line needs so none runs out in a day.

`FleetEstimate` (Core/Transit/LineEconomics.cs) works out, for a line's
round (`LineGeometry`, from the legs the buses learnt, or from the stops
before any has run) and timetable, what each vehicle would take: the round
with its dwells and rests, vehicles at the busiest headway, vehicles the
range needs (a weekday's kilometres over 85 % of a charge), the fleet with
one spare in ten, comfortable places an hour at peak, a year's running and
fixed costs (251 weekdays, 52 Saturdays, 62 Sundays and holidays), what
buying the fleet costs, CO₂, and the cost per place-km. The lines panel
shows one card per vehicle; `bus vehicles <line>` lists them.

## Kinds of line

A line is made as a kind (`Core/Transit/LineKinds.cs`, a `TransitMode`):
bus, trolleybus, coach, tram, light rail, metro, commuter rail, intercity
(`HeavyRail`) or high-speed. The buses menu has a row of them beside the
line tool (a sparkle for automatic, then one pictogram per kind, the train
kinds marked M, C, IC and HS); choosing one opens the line tool for lines of
that kind, and the tool keeps it for the next line. The console takes
`kind <metro|commuter|intercity|high_speed...>` on `bus line`, and
`AddBusLineCommand` its `Kind` (null: automatic).

| Kind | Runs from | Starting timetable (`LineKinds.DefaultTimetable`) |
| --- | --- | --- |
| Bus, trolleybus | Bus depot | The standard urban one (every 8 minutes in the peaks) |
| Coach | Bus depot or coach terminal | Hourly at the same minutes on weekdays 6-22, two-hourly at weekends |
| Tram | Tram depot | The standard urban one |
| Metro | Train depot | Frequent: every 5 minutes in the peaks, 8 between them |
| Commuter rail | Train depot | Suburban: every 15 minutes in the peaks, 30 otherwise |
| Intercity | Train depot | Hourly at the same minutes on weekdays 6-22, two-hourly at weekends |
| High-speed | Train depot | Hourly in the weekday peaks, two-hourly otherwise and at weekends |

The kind also gives the line its first vehicle (the catalog's first of the
mode on the market that day) and operator (`TransitRules.DefaultOperatorFor`),
and through the vehicle the track its trains may take (`TrainRoutes`: metro
trains keep to metro track, intercity and commuter trains to main lines,
high-speed trains to high-speed and main lines). A chosen kind that cannot
run from the depot, whose trains do not fit a platform, or that cannot reach
every stop is refused with the reason; a metro line also needs the
`transport.metro` feature unlocked. Metro trains run on moving blocks
(#205): they follow one another at braking distance plus a margin instead of
one train per block (docs/design/NETWORKS.md, "Moving block"). Automatic (the default) gives a bus
line from a bus depot and a tram line from a tram depot; a train line tries
commuter rail, then metro, intercity, high-speed and light rail, and takes
the first whose train fits every platform and reaches every stop, so a line
drawn on metro track becomes a metro line; when none does, commuter rail's
reason is given.

After that the line's kind is its vehicle's mode (`BusLine.Mode`):
choosing a vehicle of another kind in the lines panel changes it, and the
timetable stays as it was. A proposal for a line (politics) keeps the
chosen kind in its saved payload (`transport.line` layout 2: a trailing
byte, 0 for automatic, else the mode + 1; layout 1 payloads, saved before
kinds, load as automatic). The line itself saves nothing new: its vehicle
and its timetable periods were saved already (`transport.facilities`).

## Fleet: vehicles bought, ageing, breaking down, sold

Every vehicle is a record of its own (`FleetVehicle` in
`Core/Transit/Fleet.cs`, kept by `TransitFleet` on `TransportSystem.Fleet`):
fleet number (never reused), type, owning operator, the day it was bought
and its price, odometer, condition (10 000 new), the line it serves, its
state (in service, spare, in the workshop, idle) and its breakdowns. Each
vehicle has its own type, so a line can run several (see "Mixed fleets"
below, issue #190), and a battery bus's charge is part of its record
(see "Battery buses" below, issue #189).

- **Per operator.** Vehicles belong to the operator that bought them: the
  municipal company's are the city's (it pays for them, their upkeep and
  repairs, and is paid when they are sold); a concessionaire's or an
  authority's are its own and cost the city nothing directly.
- **Lines get vehicles** (`TransitFleet.Reconcile`, on every rebuild of the
  lines and when vehicles break down or come back): each line keeps the
  vehicles it runs plus `ServicePlan.Spares` (one in ten, at least one).
  Its own vehicles first; those of another type or operator, or beyond
  what it needs (newest first), go idle; then idle vehicles of its type
  and operator (lowest fleet number first); then new ones. A new vehicle
  is bought only when the calendar offers its type (`TransitVehicleCatalog.Offered`,
  issue #31: a discontinued vehicle keeps running but cannot be bought
  again) and the city can afford it (`transit:vehicles`). A line that
  cannot get all it wants runs what it has (`bus fleet` lists it as short)
  and tries again each day. Lines in number order, vehicles in fleet-number
  order, so every machine gives out the same vehicles.
- **Ageing.** Each run on the road carries its vehicle's fleet number
  (`BusService.Run.VehicleId`) and credits it the real distance of each
  leg (the bus-km the accounts count, `TimeScale` times the simulated leg).
  Once a calendar day the fleet steps (`TransitFleet.Step`): every vehicle
  loses condition with age and distance (`VehicleEconomics.WearBp`, three
  times as fast while the transport department pays under 90 % of its
  costs, `TransportSystem.MaintainedBp`).
- **Breakdowns.** A vehicle that ran that day fails with the odds its
  reliability gives for the distance (`VehicleEconomics.FailureChancePpm`:
  mean distance between failures from the model's asset, down to a quarter
  of it when worn out), drawn from the world seed, its fleet number and the
  day. It goes to the workshop for one day plus one for each quarter of
  its condition gone, and the repair costs 0.5 % of its price
  (`transit:repairs`). The line's spare takes over at once (the run keeps
  going under the spare's number); when more break than it has spares, the
  line runs fewer vehicles until they come back.
- **Value and selling.** A vehicle is worth its price down its asset's
  depreciation curve, never below its residual value
  (`FleetEconomics.ValueCents`). `bus sell <#>|idle|old` sells vehicles
  (`SellTransitVehiclesCommand`); the city is paid for its own
  (`transit:vehicle_sales`). A line that loses one buys a new one in its
  place, so selling an old bus in service replaces it. `bus buy <type> [n]
  [operator]` (`BuyTransitVehiclesCommand`) stocks up idle vehicles.
- **Upkeep.** The monthly `transit.fleet` line is every city-owned vehicle's
  yearly maintenance (growing with its age by the asset's
  `maintenance_growth_pct_per_year`) and insurance, over twelve; no
  leasing, since the vehicles are bought.

The figures come from the type's spec (price, life, yearly maintenance) and,
for ageing (life in km, residual value, maintenance growth, reliability,
wear), from its model's asset when loaded, else typical ones for its kind
(`FleetEconomics.SpecOf`, `VehicleSpec.Defaults`).

Saved with the lines (`transport.facilities` version 7). A game saved
before fleets has its lines' vehicles handed over new, at no cost, when it
loads.

### Mixed fleets (issue #190)

A line may run several vehicle types at once: standard and articulated
buses, old and new trains. Besides its own type (`BusLine.VehicleType`) a
line keeps a mix (`BusLineVehicleMix` buffer): up to three other types and
how many of each; its own type runs the rest of its vehicles
(`FleetMix.Split`, in `Core/Transit/Fleet.cs`; a mix asking for more than
the line runs is cut in order, and the line's own type may then run none).

- **Which types.** Another type must fit the line's own
  (`TransportEditor.MixFits`): the same mode, track gauge, wires and ends,
  so every vehicle keeps to the line's route and depot; and the platforms
  must be long enough for each. A type joining the mix, or more of one,
  must be on sale today. Changing the line's own type drops the mix's types
  that no longer fit it (or that became its own).
- **Vehicles.** `FleetDemand` carries the mix; `TransitFleet.Reconcile`
  gives each type its count, plus `ServicePlan.Spares` of that type (a
  spare stands in only for its own type), exactly as for a single type.
  Vehicles of a type the line no longer runs go idle.
- **Runs by type.** The vehicles in service are spread evenly through the
  runs (`FleetMix.Interleave`: the i-th of n of a type sits (2i+1)/2n of the
  way, ties to the line's own type), so three standard and two articulated
  buses run S A S A S. Each run knows its vehicle's type
  (`BusService.Run.Type`, from the fleet record; `Line.TypeOf`): its
  capacity at the stops (`Boarding.Serve`), the comfort and crowding
  figures, the running costs per km and hour, and the model, length,
  speed and consist it is drawn and driven with (`Line.ProfileFor`; the
  lanes it may use stay the line's). Mode choice sees the line's crowding
  from the vehicles actually carrying people.
- **Player.** `bus mix <line> <type> <n> [<type> <n>...] | off`
  (`SetBusLineMixCommand`), and in the lines panel the row under the
  vehicle count: each type of the mix with one fewer or one more, and the
  types that could join.
- **Saved** with the line (`transport.facilities` version 8); the runs'
  types follow from the fleet, so the runs' own save is unchanged. Older
  lines run their own type only.

Not yet: a line's timetable or route depending on the type (all its
vehicles keep the line's timetable and lanes), where a vehicle stands in a
stop's bays (#194: still by the line's own length), and the fleet estimate
in the vehicle cards, which still assumes one type.

### Battery buses (issue #189)

A battery bus (a type whose energy is `battery` with a range, such as the
electric midibus and minibus) carries its charge in its fleet record
(`FleetVehicle.ChargeWh`, whole watt-hours; arithmetic in
`Core/Transit/BusBatteries.cs`, the charging taper shared with the electric
cars' `EvBattery`).

- **Battery and consumption.** The usable battery is the type's range times
  its energy a kilometre (`primary_per_km`): the midibus's 250 km at
  0.9 kWh/km is 225 kWh. A new bus comes full.
- **Running.** Each leg's real distance (the same the odometer gets) costs
  its kilometres' energy, by whole watt-hours the odometer passes (many
  short legs cost what one long one does). Cabin heating and air
  conditioning cost more (`BusBatteries.ClimatePermille`, from the weather's
  temperature): 2.5 % more for each degree below 15.5 °C, 2 % for each above
  22 °C, at most double; about 40 % more at freezing.
- **Charging at the depot.** Every bus standing at its depot charges on a
  150 kW plug (`BusBatteries.DepotChargerWatts`): spares, idle buses, buses
  in the workshop or held to charge, and buses in service while their line
  does not run (overnight). DC taper: full power to 80 %, half to 90 %, a
  quarter above. Stepped once a calendar minute (`TransitFleet.StepBatteries`).
- **Opportunity charging.** The *bus terminus with a fast charger*
  (`bus.charger`: a lay-by shelter with a 450 kW pantograph mast,
  `TransportFacilityType.ChargerKw`; €450 000, `bus_charger` in the
  ruleset's `transport_facilities`) charges a battery bus for the calendar
  time it lays over there when the stop is a terminus of its line
  (`BusService.TakeLayovers`, `TransitFleet.ChargeAt`): six minutes give
  45 kWh, about 50 km.
- **Power.** Depots of lines with battery buses and every fast charger are
  loads on the power network beside the tram and trolleybus feeds
  (`TractionPower`, within 150 m of a power line): a depot draws what its
  buses on the plugs take now, a charger what the buses under it take (a
  standby when none). They charge only while the network feeds them.
- **Running low.** A bus in service below 20 % (`ReservePermille`: enough
  to reach the depot) is taken off its line to charge
  (`FleetVehicleState.Charging`) and the line's spare takes its runs at once,
  as for a breakdown; with no spare left the line runs one fewer until it
  is back. At 80 % (`ReturnPermille`) it goes back to its line as a spare.
  News: "Line N: a bus is charging" (once a day a line). `bus fleet` shows
  each battery's charge.
- **Deterministic and saved.** Vehicles in fleet-number order, integer
  watt-hours, the batteries' clock in the fleet (`TransitFleet.LastChargeMs`).
  Saved in `transport.facilities` version 9 (fleet format 2); older games
  load every battery full.

Not yet: buses running flat out on the road (a low bus is always taken off
at the next minute's step, before it runs dry), chargers at stops other than
termini, depot charger capacity (every bus gets a plug), smart charging at
night tariffs, battery ageing, and the range shown in the lines panel's
vehicle cards from the line's chargers.

Not yet: maintenance capacity of depots (vehicles are repaired wherever
they are, and need no depot within reach), a fleet view in the lines panel
(the console's `bus fleet` lists it), breakdowns out on the road (the
vehicle is swapped at the end of its day), and selling to a buyer's offer.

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

### Stops and bays

A stop takes as many buses at once as it has **bays** (`StopBerths`,
`BusService.Bays.cs`, #194), from its type's stop bays:

| Stop | Bays | Where the bus stands |
|---|---|---|
| Bus stop (pole), bus stop with a shelter | 1 | at the kerb, in the traffic lane |
| Bus stop with a shelter in a lay-by (`bus.layby`) | 1 | off the carriageway |
| Bus interchange, 3 bays (`bus.interchange`, the `core.europe-transit` model) | 3 | off the carriageway |

- A bus that reaches a stop with every bay taken **waits behind**, doors
  shut, and is let in when a bus leaves: first come first served, then by
  line number and the bus's place in its line, so it replays the same. The
  wait counts in the leg's learnt time, as the dwell does. A bus resting at
  a terminus keeps its bay until it leaves, so a one-bay terminus shared by
  two lines makes the second line's buses queue: give a busy terminus an
  interchange.
- **Kerbside** bays are per side of the street (by the lane the bus stands
  on), so buses the other way have their own. **Off-street** bays (lay-by,
  interchange) are shared by buses from either way; a bus leaving them waits
  `StopBerths.PullOutSeconds` (5 s) for a gap to pull out (re-entry delay,
  TCRP Report 165).
- Lay-bys and interchanges are placed set back a lay-by's width (3.25 m)
  behind the kerb, clear of roads and buildings.
- Buses stand in a row, the first bay at the stop and each further bay a bus
  and 2 m behind; those waiting queue behind the last bay.
- Only buses and trolleybuses (and coaches) use bays; trams keep to their
  track and trains to their signal blocks. Stops the game gave no bays for
  (lines built in tests, the coach terminal so far) take any number.
- `bus stats` gives the times buses waited for a bay, the minutes waited,
  and the bus-hours buses stood in the traffic lane (at kerbside bays, or
  queuing). Saved in `transport.runs` (version 2).
- Not yet: traffic does not queue behind a bus standing at a kerbside bay
  (buses at a stop are off the road's trips; the lane stays open), so the
  gain of a lay-by for the cars behind shows only in that statistic. That
  needs a standing obstacle in `TrafficSim`, saved with the traffic. The
  lay-by itself (the paved bay) is not drawn, only the stop set back; buses
  are drawn in the traffic lane. Multimodal hubs (#195) build on the
  interchange.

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

**The trolleybus wire network.** Wires join up at junctions
(`Core/Transit/TrolleyWires.cs`, drawn by
`Presentation/Roads/OverheadWirePresenter.cs`). Every way from a wired street
into another wired street gets its own pair of wires through the junction:
the same ways trolleybuses route by, since a turn between two wired lanes is
under the wire (no U-turns: a trolleybus turns round a block or on a turning
loop). Where one approach's wires split for several exits a turnout (the
switch that steers the poles) hangs a little into the junction, one fewer
than the ways out; where several meet on one exit a merge; where two pairs
cross, a crossing piece. Where a wired street meets streets without wires,
the wires coming in end at an insulated terminal (a dual-mode trolleybus
lowers its poles there) and the wires going out start with a pole funnel,
the pole switch whose splayed wires guide the poles back up. A junction of
two wired streets just carries the wires across.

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
street with tram track; tram stops are the ordinary bus stops, beside
tram track. Trolleybuses use bus depots and stops. Who builds tram depots is
the ruleset's `rail.tram` network owner; their cost is
`transport_facilities.tram_depot` (docs/RULESETS.md).

**Island stops.** A stop placed over a street's tram track (or within a
platform's width of it) goes on an island in the street instead of the
pavement, facing the track (`TransportEditor.SnapStop`, `TramStops.Island`):
on the median between the two tracks when the street has one at least 2 m
wide (a central platform both directions use), otherwise on a 2.5 m
platform beside the outer track on the side pointed at, between the track
and the traffic lane. A stop is on an island when it stands inside the
street's width; nothing else marks it, so saves are unchanged. Only trams
call there: a new bus line through an island stop is refused (as a new
tram line through a stop away from track is).

**Termini.** Tram track that ends at a junction where the street goes on
without it ends in a turning loop (a U-turn from the arriving track onto
the leaving one, `LaneNetworkBuilder`); at a dead end the tram turns there
as before. Trams are double-ended unless their asset says `cabs = 1`
(docs/ASSETS.md). At a terminus a double-ended tram changes ends at the
crossover and leaves on the other track when only that way goes on, or when
it is quicker by more than the minute the driver takes to change cabs
(`TramStops.ChangesEnds`); otherwise, and always for a single-ended tram,
it drives on round the loop. Elsewhere on the line a tram never reverses.

## Coaches and the coach terminal

Long-distance coaches (issue #185) are road lines like any other: the same
rounds, stops, timetables, operators, fares and riders, run by `BusService`,
with the coach (`coach.standard`, 53 seats) as their vehicle. What sets them
apart is where they start and where they go.

**The coach terminal** (`coach.terminal`, `TransportFacilityKind.CoachTerminal`;
the bus interchange model of core.europe-transit, three bays under a
canopy) is both a depot and a stop: it keeps 12 coaches, which lay over in
its coach park between runs, and coaches call at its bays. A line made from
a terminal is a coach line, there and back, with the terminal as its first
stop (added when the player names other stops first). A terminal's lines run
coaches only; a bus depot may still run coaches too. It is the bus
operator's to build (`transit.bus` in the ruleset's networks); its cost is
`transport_facilities.coach_terminal` (by default €1.5 million and €50 000
for each coach it keeps). Buses may call at a terminal as at any stop.

**Lines out of the map.** A coach line may leave the map through an
external connection: a road end at the map edge (the economy's road links,
#210; `TransportEditor.MapEdgeRoadEnds`). The player picks a point, and the
line leaves by the road end nearest it within 150 m (`CoachLinks.Nearest`),
to a town some distance beyond (60 km by default, 5 to 800). The line then
runs there and back whatever shape it had: from the terminal through its
stops to the edge, which is its far terminus, and back through the stops.
At the edge a coach is away: it is out of sight for the trip to the far
town and back at 75 km/h plus a 20-minute rest there (`CoachLinks.OutsideSeconds`;
60 km is 1 h 56 min), then comes in by the same road and waits for its
departure on the timetable. The time away counts in the leg back from the
edge, so the service plan and the fleet the timetable needs include it, and
the kilometres beyond the map are paid as running costs with the leg. Should
the road leaving the map go, the line is suspended ("cannot get from stop n
to the edge of the map") until a road leaves near there again.

The edge has a stop key of its own per line (`CoachLinks.EdgeKey`, below
every facility key), kept in saves; the journey planner leaves it out, so
nobody in town walks to the map edge to catch a coach, and riders in town
use coach lines between their stops in town only. Day visitors and fans
from outside also come in at the line's stops in town as people of their own
(#212, docs/PEOPLE.md "People from outside").

Saved with the line (`BusLine.OutsideAt`, `BusLine.OutsideKm`;
`transport.facilities` version 6, older lines stay in town). Set it with
`SetBusLineOutsideCommand` (permission `transport.lines`), `bus outside
<line> <x> <z> [km]` / `bus outside <line> off` in the console, or the
globe row under a coach line's stops in the lines panel (leave by the road
nearest the middle of the screen; a nearer or further town; stay in town).

## Lines beyond the map: trains and passengers (issue #211)

Train lines leave the map as coach lines do, by a railway instead of a road.
The shared rules are `Core/Transit/OutsideLinks.cs` (pure, tested in .NET
in `RailLinksTests`); `CoachLinks` keeps the edge key and the snapping both
use.

**Which lines.** Coaches by a road end at the edge, and commuter, intercity
and high-speed trains (`OutsideLinks.CanLeaveMap`) by a railway end: a node
within 40 m of the map edge that railway track meets
(`TransportEditor.MapEdgeEnds(em, TrackNetwork.Rail)`; OSM railways come in
to the edge with the street import, #206). Road ends for coaches are now
only nodes a road meets, so a coach no longer snaps to a railway. Metro,
light rail, trams and buses stay in town. A line that leaves by a railway
keeps to commuter, intercity or high-speed trains; changing its vehicle to
another of those is fine.

**Running.** The same machinery as coaches: the edge is the far terminus of
a there-and-back round, the train is away for the run to the far town and
back plus a rest, then comes in again and waits for its departure on the
timetable (intercity and high-speed lines start with clock-face timetables,
`LineKinds`), so trains enter and leave the map on their timetable. A train
away beyond the map lets go of the track block at the edge, so the next one
may run in behind it.

| Kind | Speed beyond the map | Rest at the far town | Distance (default, range) |
| --- | --- | --- | --- |
| Coach | 75 km/h | 20 min | 60 km, 5 to 800 |
| Commuter train | 60 km/h | 10 min | 30 km, 5 to 150 |
| Intercity train | 110 km/h | 30 min | 150 km, 5 to 1 500 |
| High-speed train | 220 km/h | 30 min | 300 km, 5 to 1 500 |

**Passengers to and from outside.** Each vehicle of a line that leaves the
map (coaches too) carries passengers of the outside world, as groups of
riders tagged in their trip id (`OutsideLinks.RiderTag`) that need no trip
in town. When it calls at a stop before the edge, that stop's share of the
passengers going beyond the map waits behind everyone already there and
gets on if there is room; at the edge those from the far town get on, a
group for each stop back in town, and get off there. How many: the
vehicle's places times a load by the calendar hour
(`OutsideLinks.LoadPermille`): into town 70 % full in the morning peak
(7-9, commuter trains 85 %), out of town the same in the evening one
(16-19), 40 % in the day, 25 % in the evening, 10 % at night. They board
like everyone else (capacity, dwell, crowding, the line's statistics); those
who do not fit are not carried and do not wait for the next one. Each pays
a ticket by distance (`OutsideLinks.FareCents`: coaches €2 + 6 c/km,
commuter €1.50 + 8 c/km, intercity €3 + 9 c/km, high-speed €5 + 13 c/km),
booked like other fares under the line's operator terms. Totals in
`BusStats.OutsideIn`, `OutsideOut`, `OutsideTurnedAway` (`bus stats` in the
console); saved in `transport.runs` version 3, and the groups on board are
saved as riders. All in whole numbers from the vehicle, the hour and the
place in the round, so runs replay the same.

**Capacity for the economy.** A railway leaving the map is also an
external link of the economy (`RailLinkCapacity`, see
[design/TRAFFIC.md](design/TRAFFIC.md), "Railways at the map edge"): its
in-commuter capacity is the seats of the morning trains that leave the map
by it.

Set it as for coaches: `SetBusLineOutsideCommand`, `bus outside <line> <x>
<z> [km]`, or the globe row under the stops of a coach or main-line train
line in the lines panel ("leave the map by the railway nearest the middle of
the screen").

**Later.** In-commuters and visitors from outside as people of their own on
the networks (#212), so the economy's in-commuters by rail are the riders on
the trains; a line passing through the map (in by one edge, out by
another); freight trains that run to the economy's summed capacity (they run on
the track since #207, see "Freight trains", but to a fixed headway); outside demand scaled by the size of the city and the far
town.

## High-speed lines and stations (issue #209)

High-speed lines are a line kind (`TransitMode.HighSpeedRail`, "Kinds of
line" above), run on high-speed and main-line track (`TrainRoutes`), start
with a clock-face timetable and leave the map by a railway to a town 300 km
away by default ("Lines beyond the map" above). What #209 adds is the main
station for long trains and the long trains themselves. The pure rules are
`Core/Transit/RailStations.cs` and `TransitVehicleCatalog.Coupled` (tested
by `HighSpeedRailTests` in .NET).

**Stations by platform length.** A train calls only where the platform is
as long as the whole train (0.5 m over for the buffers;
`RailStations.Fits`, used by the line checks in `TransportEditor`). The
surface stations, shortest first (`RailStations.Surface`):

| Station | Id | Platform | Price (ruleset `transport_facilities`) |
| --- | --- | --- | --- |
| Rail station | `rail.station` | 160 m | €2.5 million, €40 000 a year |
| Main rail station | `rail.station.main` | 240 m | €4.2 million, €65 000 a year |
| High-speed station | `rail.station.highspeed` | 400 m (the European standard for high-speed platforms) | €9.5 million, €140 000 a year |

The high-speed station is in the buses menu beside the others (train
pictogram), `bus place hs-station` in the console, or
`PlaceTransportFacilityCommand("rail.station.highspeed", ...)`; it is
placed like any rail station, its building behind its platform along the
railway, and saved like them (the type id in `transport.facilities`; nothing
new in the save format).

**Coupled trainsets.** The busiest high-speed services run two units
coupled as one train. `TransitVehicleType.Units` is how many; `Cars`
counts every car of them all and `EndCars` the end cars of each unit.
`TransitVehicleCatalog.Coupled(unit, n, id, name)` makes such a train from
one unit: seats, standing room, doors, price, maintenance, energy and
emissions times n, the same top speed, acceleration and gauges, and the
hourly crew cost of one train (one driver drives both). The base game has
`highspeed.8car.x2`, "High-speed train, two 8-car units": 400 m, 720
places. It is offered after the single unit, so a new high-speed line still
starts with one unit (200 m, which fits the 240 m main station); choosing
the pair in the lines panel needs every station of the line to be a
high-speed station. The trains are drawn as their units, each with a power
car at either end (`TransitVehicleCatalog.CarsPerUnit`, read by the traffic
presenter from the model and car count, so saved trains need nothing new).

**Imported lines.** A real line imported from GTFS or OpenStreetMap
("Real lines" below) reuses a station near each real stop only if its first
train fits the platform, and places new stations long enough
(`RailStations.ForMode`): the high-speed station for high-speed lines, the
main station for intercity lines (175 m trains), the plain one otherwise.

**Later.** Coupled versions of the country packs' high-speed trains (they
carry `max_units = 2`) with names of their own; a station model as long as
its platform (the building is the ordinary station's, the platform drawn
in 20 m sections); several platforms and through tracks in one station, so
a non-stopping train passes a stopping one; lines passing through the map
(in by one edge, out by another) and through-running between two lines.

## Underground stations

An underground station (issue #203; `rail.station.underground`, "Underground
station, 120 m platforms") is a rail station
(`TransportFacilityKind.RailStation`, `TransportFacilityType.BelowGround`)
dug round railway or metro track in a tunnel ([TUNNELS.md](TUNNELS.md)).
Trains call there as at any rail station: lines take it as a stop, its
platforms limit the trains, and malls near it are linked by a passage. The
pure arithmetic is `Core/Underground/UndergroundStations.cs` (tested by
`UndergroundStationTests` in .NET); the simulation is
`Simulation/Underground/UndergroundStationEditor.cs`.

**Placing.** The player points at a railway tunnel; the station snaps to the
nearest tunnelled railway within 40 m (on the ground plane), its middle over
the track, along it, its front towards the cursor's side. The box is cut and
cover:

| Part | Size |
|---|---|
| Under the rails | track bed 1 m, base slab 1.5 m |
| Platform level | 6 m from the rails to its ceiling; a 6 m platform each side of the tracks, 0.5 m from them, 1 m walls |
| Concourse (ticket hall) | 5 m over the platforms, when the rails are at least 14 m down |
| Roof | 1 m slab under at least 2 m of ground |
| Length | the platforms (120 m) and 15 m of stairs, escalators and plant at each end |

So the rails must lie 9 to 60 m below ground (shallower: "too shallow for a
station box"; deeper ones would be mined caverns, not boxes), and the box
may not go under open water. Its width follows the tracks it is built round
(`UndergroundStations.BoxWidth`, from the railway's half width).

**Entrances.** A stair head (the metro-entrance model of
core.europe-transit, 4.17 x 9 m) near each end of the box, 12 m in from it,
beside the box on the cursor's side first, then the other, 3 m out and then
9 m out: the first spot with room (no road, building, utility, car park or
stop on it, on dry land) that is within 25 m of a street. Each faces out
along the track, so people come in from the street end. A station needs at
least one; with none: "Its entrances must reach a street." Its shaft goes
from the street down to the box's roof (at least the stairs' 6 m).

**Below ground.** The box and the stair shafts are `UndergroundKind.Station`
envelopes (index source `75 underground stations`; details 2 and 3), so the
underground view shows them, basements, car parks, malls and new tunnels are
kept out of them, and the utility lines they cut are moved at the station's
expense (`ClashCheck`). The running tunnels of the railway it is built round
are its own and do not block it; any other tunnel, car park, basement, mall
or station in the way does.

**Walking routes.** Passengers walk the streets to a stair head, then down
to the platform: along the box to the nearer end of the platforms and a
quarter of their length on, across to the platform, at 1.3 m/s; the height
from the street to the platform (the rails' depth less the 1 m platform) at
0.3 m/s on stairs and escalators; and 15 s through the gates
(`UndergroundStations.Route`, `InsideSeconds`). The transit graph's stop
keeps its ways in (`TransitGraph.Stop.Entrances`, set by `TransportSystem`
through `BusService.StopAccess` on every rebuild): the journey planner
measures a stop's walking reach from the nearest stair head and adds the
walk down on boarding and up on alighting (and both when changing there);
the door-to-door router links the streets to each stair head with the same
time. A station whose stair heads are far from its middle so serves a wider
catchment, and a deep one costs its riders minutes.

**Price.** The ruleset's fit-out (`transport_facilities.rail_station_underground`;
by default €25 million: platforms, systems, signalling; upkeep €1.2 million
a year), plus the box at €600 a m³ scaled by the ground from its roof to its
base (`Excavation.GroundFactorBp`: rock and water dearer), plus €1.5 million
a stair head (stairs, escalators, lift), plus moving the lines in its way.
A shallow two-track station is some €60 million.

**Saved** in `underground.stations` ([SAVES.md](SAVES.md)): the rails' level,
the box's width and each stair head's place and facing, on the station's
transport facility. Everything else (the box's length, levels, envelope and
the walks) is derived again.

### A metro underground (#16)

End to end, a metro below the streets is built from the pieces above:

1. **Track.** Draw metro track (the `metro` rail preset: third rail, 750 V
   DC, standard gauge) with the road tool in tunnel mode (G). Where it runs
   deep enough it is in a tunnel sized as a metro bore
   ([TUNNELS.md](TUNNELS.md), "Bore sizes"), dug over its construction time,
   with its shafts and cross-passages; metro and third-rail track never
   crosses a street on the level (`RailCrossSection.AllowsLevelCrossings`),
   and in a tunnel it passes under the streets instead.
2. **Stations.** Place `rail.station.underground` on the tunnelled track (9
   to 60 m down). Track laid **later through an existing box** is the
   station's own when it runs through it as the box's tracks would: wherever
   it is inside the box on the map it lies within 1 m of the rails' level and
   between the platforms (its own half width inside the room the box was
   built for, give or take 1 m across), so it passes through or ends at the
   platforms (`UndergroundStations.RunsThrough`; the tunnel's clash check,
   `UndergroundTunnels.Assess`, leaves such a box out). Track that would cut
   its walls, roof, floor or platforms, or is wider than the room between
   them, is still refused ("Runs into a station."). So a line can be
   extended from a station at either end, or relaid through it.
3. **Lines.** A line from a train depot whose trains are metro trains
   (`kind metro`, or automatic on metro track; the `transport.metro`
   feature) calls at underground stations like at any rail station: the
   stop is matched to the tunnelled track below it, the 120 m platforms
   take the 72 m metro trains, and riders walk down from the stair heads.
4. **Seeing it.** Trains below ground are drawn at their own depth (the
   traffic presenter keeps a lane's height when it runs more than 3 m under
   the ground, as it does over a viaduct), so they show in the depth slice
   of the underground view (U). The view draws each station box open (no
   roof, walls seen from both sides) with its two platforms inside
   (`UndergroundStations.Platforms`, light stone), the bores pale, and every
   train below ground car by car in cyan, running or standing at a
   platform, in x-ray and in the slice (below the cut).

Nothing new is saved: the tunnels are the road network's
(`core.tunnels`), the stations `underground.stations`, the lines
`transport.lines`; whether a railway runs through a box is worked out again
from them. Moving blocks for metros come with #205.

**Not yet:**
- The box is not drawn at street level (only the stair heads); the
  platforms and trains inside it are drawn in the underground view only,
  as plain shapes (no platform furniture, no train models there).
- The station does not check the track's grade or curve along the
  platforms (only that it lies within 1 m of the rails' level), and one box
  serves the tracks it was built for: a second line beside them (a
  cross-platform interchange) needs a box of its own. The road tool does not
  snap new track to a station's axis; drawing from the track's end node in
  the box keeps it aligned. The underground view names rail tunnels "Road
  tunnel" when hovered.
- Stair heads are kept, not moved, when roads change later; a road drawn
  over one is not refused yet. No lifts or step-free routes are told apart.
- No station staff (the stair head model has no jobs), no ticket halls
  shared between lines, no transfers between stations by passage beyond the
  transfer walk.

## Hubs

Issue #195. A multimodal hub is one named place grouping a rail or metro
station, bus interchange bays, tram stops, a coach terminal, a cable car or
funicular station, a taxi rank (#184), a bike share station (#175) and a car
park (park-and-ride). Code: `Core/Transit/TransitHubs.cs` (`TransitHubs`,
`TransitHub`, `HubMember`), `Simulation/Transport/TransitHubSystem.cs`,
`Commands/HubCommands.cs`; tests: `Tests/EditMode/TransitHubTests.cs`.

- **Members** are keyed as public transport knows them, so the stop keys are
  shared across modes: a placed facility by its persistent id (bus stop or
  interchange, tram stop, station, coach terminal, car park), a people
  mover station by its (negative) station key, a taxi rank by its kerb key,
  a bike share station by its id. Each member has a part (bus, tram, rail,
  coach, mover, taxi, bike share, car park) for the hub's card. A member is
  in one hub at most. Depots are never members.
- **Made** by grouping (`GroupHubCommand`: everything within 250 m of a
  point, at most 600 m, that is in no hub yet) or placed as a unit
  (`PlaceHubCommand`: a list of facilities placed and paid for together,
  then grouped with the ranks and docks around them). A hub needs a stop or
  station and something to group with it. `RenameHubCommand`,
  `RemoveHubCommand` (the parts stay, ungrouped) and `SetHubMemberCommand`
  (join a hub, or leave with hub 0) change it. Free: signs and timetables.
- **Changing inside a hub**: `TransitHubs.ApplyTo` marks each stop of the
  public transport graph with its hub (`TransitGraph.Stop.Hub`) before every
  route search. The route graph (docs/design/ROUTING.md) gives each hub stop
  a transfer node that riders getting off there land on; from it they walk
  straight to the hub's other stops (no street detour, at any distance,
  plus the way down to an underground platform) and board with the hub
  change penalty, `RouteCosts.HubTransferPenaltySeconds` (60 s instead of
  300 s: signposted, under one roof, departures shown). Setting off from a
  hub or arriving at one costs nothing extra; a first boarding is never a
  change.
- **Saved** in `transport.hubs` (see docs/SAVES.md). Stops, stations and car
  parks demolished drop out of their hub when the facilities change; a hub
  left without a stop, or alone, goes.

Not yet: a hub panel and a tool for grouping and naming (the commands are
there), a hub building or concourse model and its sign, the old
`JourneyPlanner` (kept for comparisons) knowing hubs, mover stations, taxi
ranks and bike docks dropping out by themselves when removed (they are
dropped only with the hub), and timed transfers (connections held for a
late arrival).

## Demand: where riders come from

Every trip the people model hands out (commutes, school, shopping, leisure
and the trips home) chooses how it is made in `TransitDemandSystem`:

- The **route graph** ([design/ROUTING.md](design/ROUTING.md), issue #181)
  finds the best way by public transport on the lines running now: walk to
  a stop (through the streets, or straight to a stop in reach), wait half
  the headway, ride, change (walking through the streets or up to 250 m
  between stops), ride, walk to the door. It minimises generalised time as
  transport planners do: walking and waiting count double, each change adds
  five minutes. (`JourneyPlanner`, the same with straight-line walks only
  and at most three changes, is kept for tests and tools.)
- **Mode choice** (`ModeChoice`) is a multinomial logit on generalised minutes
  and money at the traveller's value of time: walking the whole way, cycling
  (issue #177: over the streets, `TransitDemandSystem.CycleOverStreets`: a
  `Walk | Bike` route search on the cycling layer, hills slowing the climbs
  and cycle lanes preferred over busy carriageways, see "Cycling for mode
  choice" in [design/ROUTING.md](design/ROUTING.md); no cycling where the
  streets offer no way, as across a motorway; the straight-line estimate
  only without streets), driving (only with a household car; driving time from the road network,
  plus parking time, running costs, and the tolls on the way and the parking
  charge where it parks, issue #176, see "Parking charges and tolls" in
  [design/ROUTING.md](design/ROUTING.md)) and public transport (the journey plus its
  fare for this person: children free, students and over-65s less, commuters
  at the pass price). The draw comes from the trip's own seeded random number,
  so replays choose the same. Country tastes are ruleset biases.
- **Comfort** (issue #178; `TripComfort`, `RouteComfort`) adds generalised
  time, never takes it away. Crowding: each line's rides feel longer by the
  load its vehicles carry now (the mean over vehicles carrying anyone, from
  the saved runs) against the vehicle type's seats, comfort and crush
  capacities: 1 up to 80 % of the seats, 1.1 with every seat taken, 1.4 at
  comfort capacity (half standing, on average over those seated and
  standing), 2 packed (UK WebTAG A5.3 crowding multipliers). The weather
  (`WeatherEffects.WalkWeatherFactor`, issue #339) weighs on the walks to,
  between and from stops and on half of each wait (stops without a
  shelter). Hills: the rise from door to door costs 8 felt seconds a metre
  on foot, 12 on a bike (straight-line cycling only: routed cycling has its
  hills in its times, #177), more in bad weather; going down is free. On the
  route graph the walking edges climb by the ground heights at their ends.
  So people pass a packed bus for a calmer parallel line, and leave a crowded
  line or an uphill walk for another mode. Driving and taxis are neutral;
  changes keep their five-minute penalty. The comfort is computed each tick
  from saved state (riders aboard, weather, terrain): nothing new is saved.
- **Taxis** are a fifth choice when one waits at a rank in reach (see
  "Taxis" below): the wait for it, the ride (the driving time) and the
  meter at the value of time, no parking, and the ruleset's `taxi_bias`.
  Without a taxi the choice draws exactly as before.
- **Shared bikes and e-scooters** are a sixth choice when a station in
  walking reach has one and a station near the door has room (see "Bike and
  scooter sharing" below). Only `own_bike_share` of households (half, in
  Portugal; a fixed draw per household, issue #177) own bikes, and everyone
  aged 8 to 80 in them has one: the others cycle only on a shared one, and
  younger children and the very old do not cycle at all. Without one in reach the choice draws exactly
  as before.
- Trips that go by public transport pay their fare at once. Walking, cycling
  and driving trips go on to traffic (or the stand-in) with their mode set.
  Taxi trips are hailed and reported back when the taxi drops them off.

### Taxis

Taxis (issue #184; `Core/Transit/Taxis.cs`, `Simulation/Transport/TaxiSystem.cs`)
wait at **taxi ranks**: the kerb bays a road reserves for taxis (the "Taxi
rank" kerb supplement, `BayUse.Taxi`; each road's taxi bays are one rank).
The municipality issues **licences** for its population (`transit.taxis` in
the ruleset: Portugal about 1.3 per 1 000 residents, at least two), and that
many taxis (divided by the trip sampling, like the riders) take the ranks,
spread by their bays. No ranks, no taxis.

- **Mode choice** asks the fleet for a quote (`TaxiFleet.Quote`): the nearest
  rank with a waiting taxi not yet promised to a hail, within 4 km, gives the
  wait (a minute to call plus the drive over); the fare is the meter for the
  trip.
- **Dispatch** works like the service vehicles' (`ServiceDispatcher`): each
  hail, first come first served, gets the nearest waiting taxi (straight
  line, ties by id). It drives to the passenger, carries them, is paid the
  meter (flag fall, per km, and per hour of the time slower than about
  15 km/h) and drives back to the nearest rank with a bay free. Each leg is a
  car trip of role `taxi` on the traffic, or an estimate where traffic cannot
  carry it; road edits are followed as for service vehicles.
- A hail no taxi takes within `max_wait_minutes` (15) gives up: the trip is
  reported as not arrived and counted in `ModeSplit.TaxiGaveUp`.
- Taxis are private: the fares go to the drivers (`TaxiStats.FareCents`),
  not the budget. Fewer licences take waiting taxis off at once and busy ones
  after their fare.
- `bus stats` in the console shows the taxi share and the fleet.

Not yet: taxis cruising for fares or hailed in the street away from a rank,
the taxi-rank prop (`core.europe-transit/taxi-rank`) counting as a rank,
taxis on bus lanes (`VehicleMask.Taxi` allows it; the profile has no lane
filter yet), night and luggage surcharges, ride-hailing apps, licence fees
in the budget, and taxis as a leg of a multi-modal journey (#181: the mode
is `TripMode.Taxi`, and `TaxiFleet.Quote` is the hook).

### Bike and scooter sharing

Shared bikes and e-scooters (issue #175; `Core/Transit/BikeShare.cs`,
`Simulation/Transport/BikeShareSystem.cs`) live at **stations**: every placed
`core.europe-transit/bike-share-dock` is one, with ten docks, and the
operator's parking zone for dockless e-scooters around it. The core also
knows dockless bike zones (`BikeShareSite.Dockless`: no dock limit), which
nothing places yet.

- A new station is **stocked** by the operator: `target_fill` of its docks
  with bikes (six of ten) and `scooters_per_station` scooters.
- **Mode choice** asks for a quote (`BikeShareFleet.QuoteBest`): a vehicle at
  the nearest station within `max_walk_m` of the origin, a station within
  reach of the destination with a dock free (any, for a scooter), a ride 1.2
  times the straight line at 16 km/h (bike) or 20 km/h (scooter, at most
  `scooter_max_km`) plus a minute to unlock and dock, the fare (unlock plus
  each started minute), and the better of bike and scooter. It weighs the walk
  double, the ride as cycling (in the weather) and the fare at the value of
  time, with `shared_bias`.
- A trip that chooses one **takes** as many vehicles as it stands for
  (sampled trips), keeps a dock at the far end for each bike, and the vehicles
  arrive there when the ride ends, so stations empty and fill with use.
  The trip is reported at once with its planned time (walk plus ride), as a
  bike trip; `ModeSplit.SharedBike` counts it.
- Every `rebalance_minutes` the operator's **vans** (one per
  `stations_per_van` stations, `van_capacity` vehicles each) move vehicles
  from the stations furthest over their target to those furthest under.
- **Money**: a `municipal` operator (Lisbon's GIRA) puts the fares under
  transit fares and pays `vehicle_per_day` a vehicle and
  `rebalance_per_vehicle` a move under transit operations; any other operator
  is private and keeps both (`BikeShareStats` still counts them).
- A dock removed hands its bikes to the nearest station with room; rides
  heading to it end at the nearest with room.
- **Routing hook** (issue #181): `BikeShareFleet.TryPickUp` and `TryDropOff`
  give the station a vehicle is taken from near a place and the one it is
  left at near another, for a shared-bike leg in the multi-modal route graph
  (walk, unlock, ride on the bike layer under `BikeRules`, dock, walk).

Not yet: shared riders as traffic agents on the cycle lanes (and drawn), the
dock asset showing its stock, a tool to draw dockless zones, scooter
batteries and charging, the route graph's shared-bike edges (the hook
above), a stats panel (the `bus stats` console line does not show the
shared share yet), and stations full of docks from other packs.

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
| Municipal company (default) | to the municipality (`fee:transit_fares`) | paid per bus-km and bus-hour (`transit:operations`); its vehicles bought (`transit:vehicles`), repaired (`transit:repairs`) and kept up monthly (`transit.fleet`) | none |
| Concession, gross cost | to the municipality | the operator's | the municipality pays a price per bus-km (`transit:concessions`) |
| Concession, net cost | the operator keeps them | the operator's | a smaller price per bus-km |
| Authority (region, state) | not the municipality's | not the municipality's | none |

Running costs come from the vehicle spec: maintenance and energy per km
(diesel at €1.50 a litre, electricity at €0.15 a kWh), a driver at €28 an
hour with overheads. The municipal company buys its vehicles and pays
their yearly maintenance (growing with age) and €3 000 insurance each (see
"Fleet"). Depots and stops keep their own upkeep (`transport.facilities`).

## Freight: loading and unloading

Road shipments of the economy become vehicles (`Deliveries`,
`TrafficFreightCarrier`). A shipment a local haulier carries (issue #301,
[ECONOMY.md](ECONOMY.md), "Hauliers") reaches the carrier only once the
haulier's vehicles are at the seller's door, so a busy fleet delays it:

- **Vehicles by weight**: full 25 t articulated lorries while the goods fill
  them, then the smallest that takes the rest: a van (1.4 t), a rigid lorry
  (9 t) or another articulated lorry. Vans drive as cars but are drawn as
  vans (role `van`, `core.europe-vehicles/panel-van`); rigid lorries carrying
  liquids, gases or dangerous goods (a tunnel code, issue #235) are drawn as
  `core.europe-vehicles/tank-lorry` (`TrafficFreightCarrier.InTank`; articulated
  tankers keep the articulated lorries), the
  ordinary lorries while the catalog has none.
- **Bays** come from what a firm does and its floor area: producers a dock
  per 2 000 m² (at least one), shops a yard per 2 500 m² (smaller shops unload
  at the kerb), offices and services the kerb. External links have 8 docks.
- **Handling time**: a few minutes to pull in and do the paperwork (3 for a
  van, 6 for a rigid lorry, 10 for an articulated one), then the goods at the
  bay's rate: about 100 kg a minute by hand trolley at the kerb, 400 with a
  pallet truck in a yard, 1.5 t with a forklift at a dock; bulk tips, liquids
  pump, cold chain is a fifth slower.
- Vehicles **queue** for a free bay; at the kerb, a vehicle that finds the
  loading zone taken double-parks instead (counted).
- **Loading zones** are the kerb bays reserved for loading (`road bays loading
  <per 100 m>`, or the loading pictogram). A kerbside delivery uses the nearest
  zone within 80 m of the door, as many vehicles at once as the zone has bays,
  shared by every shop around it; when they are all taken, it double-parks.
  With no zone near, it stops at the shop's own frontage (one vehicle at a
  time; the next one double-parks).
- **Kerbside loading blocks a lane** (issue #182). A van or lorry unloading
  at the kerb with no loading bay to use (none near, or all taken: it stops
  at the frontage or double-parks) stands in its traffic lane at the door
  for its whole handling time (`TrafficSim.StandAtEnd`,
  `TrafficAgent.StandingUntil`, `Deliveries.StandsInLane`). It keeps its
  place in the lane's queue, so the traffic behind queues at it, or changes
  lanes round it where the street has another lane the same way (moved
  every tick: MOBIL sees a stopped vehicle ahead); a vehicle standing to
  load is never taken off as stuck, though the traffic held behind it can
  be. Yards, docks and a free loading bay keep it out of the traffic, which
  is what loading bays are for. Loading at the seller's kerb does not stand
  in the lane yet (the vehicle joins the traffic once loaded; sellers are
  mostly producers, with docks). Saved with the traffic (traffic.agents 10).
- **Delivery windows** (issue #182). A district can keep lorries (over
  3.5 t; vans may come at any time) to delivery hours: the district panel's
  clock button, or `SetDistrictDeliveryWindowCommand` (planning districts
  permission), with the ruleset's hours (`traffic.lorry_delivery_window`,
  07:00 to 11:00 when it gives none) or the command's own; past midnight
  when the end comes first (night deliveries). Hours are the calendar's. A
  lorry loading in such a district starts when the window opens; one bound
  for such a district sets off so as to arrive when it opens (by the
  door-to-door estimate), and one that gets there with it shut (slower than
  the estimate) waits off the street and unloads when it opens again. The
  windows are saved with the districts (core.districts 2).
- Goods are delivered when the last vehicle of the shipment is unloaded.

`transit freight` shows the vehicles, bays, loading zones used (and deliveries with none near), double-parking and queuing, the vehicles that stood in the lane at the kerb and the lorries that waited for a delivery window.

## Freight trains

The economy's rail shipments (imports and exports by a railway leaving the
map, #211) go by train on the track (issue #207; `Core/Transit/RailFreight.cs`,
`Simulation/Transport/BusService.Freight.cs`, the carrier's side in
`TrafficFreightCarrier`):

- **Freight services.** Each railway end at the map edge
  (`TransportEditor.MapEdgeEnds`, in id order) gets a freight service when
  freight trains can run from it to a yard in town and back: the freight yard
  (see "Freight yards" below) nearest that railway end, of the first six tried
  (`TransportSystem.AddFreightServices`); with none in reach, the rail station
  nearest the middle of the map of the first six tried stands in as the yard.
  A service is a line of the transit service like any other (line numbers from
  `RailFreight.LineNumberBase` = 2^24, one per railway end), so its trains
  hold blocks, wait at signals and passing places, and close level crossings
  with the passenger trains; it is not the city's fleet, takes no passengers,
  is in no journey plan or accessibility graph, and costs the city nothing
  (the freight operator pays). It depends only on the network and the
  stations, so a loaded game builds the same services.
- **The trains** (`RailFreight.Train`, `freight.container`): an electric
  locomotive and 16 container wagons of core.europe-vehicles, 334 m, 960 t of
  goods, 100 km/h at most and 0.3 m/s² (slower than the passenger trains), a
  diesel engine for track without wires; main-line and commuter track only.
  Two trains a service, a train from each end at most every 30 minutes, day
  and night; beyond the map they run 40 km out to a far yard and back at
  70 km/h with half an hour there.
- **Goods** (`RailFreightBook`): an import waits at the railway end for the
  next train in, comes off at the yard and goes on by lorry to the buyer
  (loaded at the yard's docks); an export goes by lorry to the yard and is
  handed in there as each lorry is unloaded, then out on the next train.
  Trains load first come first served up to 960 t; what does not fit is split
  and the rest waits for the next train (the shipment arrives in one more
  part). Goods handed in while a train stands at a terminus go with it when
  it leaves.
- **Handling**: 5 minutes to stop, uncouple and do the paperwork, then the
  yard's seconds a wagon used (30 at a station standing in for a yard: reach
  stackers working along the train), to unload and again to load; the train
  stands that long (at least its layover), in the yard's sidings when they
  hold it, else on the track the passenger trains also need.
- **No service** (no rail station, or no main-line track from the railway end
  to one): the shipment arrives after the rail estimate, as before. Goods of a
  service that goes (the railway cut, the station removed, a train fewer) are
  handed on at once, never lost.
- **Saved** in `transport.runs` version 4 (the goods waiting, aboard each
  train, unloaded and on lorries to a yard); the services are rebuilt.

`transit freight` adds the freight trains' line: services, shipments by
train, loadings, tonnes carried and waiting, splits and goods handed on. The
vehicle panel shows a freight train's goods on board.

**Later**: goods by commodity in the right wagons (tank and
hopper wagons are in the pack); trains run to demand rather than to a fixed
headway; freight trains through the map (in by one edge, out by another);
freight paths given way by passenger trains in timetables.

## Freight yards

Where freight trains load and unload (issue #208; `TransportCatalog`,
`Core/Transit/RailFreight.cs` `FreightYard`, `BusService.Freight.cs`). A
freight yard is a transport facility (`TransportFacilityKind.FreightYard`)
the player places beside the railway, from the transport tools, priced in the
ruleset's `transport_facilities` table and built by whoever builds rail
stations (`rail.commuter` in the ruleset's networks):

| Type | Model | Sidings | Trains held | Seconds a wagon | Lorry gates | Cost, upkeep a year |
|---|---|---|---|---|---|---|
| `rail.freight.sidings` | `freight-sidings` | 4 × 120 m | 1 | 30 (reach stackers) | 4 | €6.5 M, €120 000 |
| `rail.goods.shed` | `goods-shed` | 1 × 60 m | 0 | 90 (forklifts through the doors) | 3 | €2.8 M, €50 000 |

- **Placing**: its front (the sidings' side) faces railway track, like a
  station's platform side; its back, the lorry gates, must face a road within
  40 m.
- **Which yard**: each railway end's freight service goes to the yard
  nearest that end that its trains can reach and come back from
  (`RailFreight.NearestFirst`: whole metres, then the lower key); several
  services may share one. With no yard in reach, a rail station stands in as
  before (#207), worked at 30 s a wagon, the lorries at the rail link's docks.
- **Sidings**: a yard holds as many whole trains as fit in its sidings
  together, the train split over the roads, 10 m of each road lost to the buffer
  stop and the points (`FreightYard.Hold`; a 334 m train in four 120 m roads:
  one). A train that pulls in at its yard and finds room runs into the
  sidings: it lets go of the track it held (`Run.InSiding`), so passenger
  trains pass and call while it is worked and while it waits for its next
  departure; it claims its way back onto the line when it leaves, waiting at
  the signal if a train holds it. A goods shed's siding is too short for the
  train, which stands on the line while it is worked, as at a station.
- **Lorry gates**: lorries to and from a yard drive to the middle of its back
  edge and are loaded or unloaded there, as many at once as it has gates
  (docks, booked as a site of their own; the rest queue).
- **Saved**: the yards are transport facilities (`transport.facilities`, by
  type id, nothing new); a train in the sidings is a freight train standing at
  its yard that holds no track in `transport.runs` (its held blocks are saved),
  so a loaded game puts it back there; the gates' bookings are saved with the
  freight carrier's bays. No section version changed; older saves have no
  yards and run as before.
- `transit freight` adds how many services run to a freight yard or a
  station, and the trains in sidings now.

**Later**: the trains drawn on the sidings rather than on the running line
beside them; sidings as real track (points and roads the trains drive into,
and sorting wagons between trains); yards that handle some cargo only (bulk,
tanks); jobs at the sidings (the model has none).

## Ports and piers

Quays, ferry terminals, ro-ro linkspans, marina pontoons and port cranes
(issue #213; the models of `core.europe-ports`) are placed by hand with the
props tool like any asset, and work as facilities: their asset.toml
`[port]` table (see [ASSETS.md](ASSETS.md) "Ports and piers") says what
each is, what it handles, its berths along its front (+Z) edge, the water
they need and how much it handles an hour.

**Placing at the shore, by depth.** A facility goes on the shore: its back
on dry land (dry at high tide), its front to the water. Each berth is
sounded every 5 m along its stretch of the edge, a few metres out
(`berth_offset_m`), at low tide (mean level less the tide's rise; a lake or
reservoir has no tide). Water shallower than `min_depth_m` anywhere along a
berth refuses the placing; otherwise the berth takes ships up to the design
draught, or the water less the keel clearance where that is less (#38's
quays by depth). A crane goes on a quay, facing the same way within 10°,
and adds what it handles (containers, or general cargo and bulk) to that
quay. The tool's hint shows each berth's depth and the deepest ship it
takes, or why not, before the click (`PortSession.Preview`); the command
refuses the same (`PlaceAssetsCommand.Reason`). The depths are sounded
again whenever the ground, the water or the placed assets change, so a
berth that silts up or is dug out changes with it.

**Lines.** Quay sections placed end to end in a straight line, facing the
same way (within 2 m and 2°), make one quay: a long ship lies along several
sections. Every other facility is a line of its own. A line handles what
its facilities and the cranes on them handle, and as much an hour as they
do together (TEU, tonnes, passengers, vehicles; boats are not limited).

| Model | Kind | Handles | Berths | Ships up to | An hour |
| --- | --- | --- | --- | --- | --- |
| `quay-section` | quay | general, bulk, fish | 1 of 50 m (sections join) | 11 m draught, needs 4 m | 100 t (ships' gear) |
| `container-crane` | crane | containers | on a quay | | 35 TEU |
| `harbour-crane` | crane | general, bulk | on a quay | | 250 t |
| `ferry-terminal` | ferry terminal | passengers, cruise | 1, 130 m alongside | 6 m, needs 5 m | 1,200 passengers |
| `ferry-pier` | ferry terminal | passengers | 1, 45 m alongside | 2.5 m, needs 2.5 m | 600 passengers |
| `car-ferry-pier` | linkspan | vehicles | 1, 130 m stern-to | 5.5 m, needs 5 m | 240 vehicles |
| `linkspan` | linkspan | vehicles | 1, 130 m stern-to | 6 m, needs 5 m | 300 vehicles |
| `marina-pontoon` | marina | leisure | 6 of 10 m, stern-to | 2.5 m, needs 1.5 m | |

**For the ships.** `PortSession.Refresh(em)` (or `PortSession.Current`,
refreshed every tick by `PortSystem` before the economy and the traffic)
gives the `PortFacilities`: `All`, `Lines`, `Handling(cargo)`,
`Nearest`, `NearestBerth`; `FindBerth(cargo, length, draught, beam, now,
near x, z)` finds the fewest free berths in a row deep and long enough
on a line that handles the cargo (alongside berths of one quay join;
stern-to and single berths do not) and where the ship lies; `Book(…, vessel,
now, until)` and `Release(vessel)` hold them; `Take(line, cargo, amount,
now)` handles cargo within the line's hourly capacity. Berth keys are
`facility id << 8 | index`, stable while the facility stands. The ports
report themselves to the sea lanes (#223, `PortSession.Sites`, an
`ISeaAirSites`: one `PortSite` per line, cargo berths on lines that handle
containers, general cargo or bulk, passenger berths on ferry lines; the
airports, #219, plug theirs in at `Sites.Airports`), to the cargo ships
(#216, `TrafficFreightCarrier.CargoPorts`: a cargo berth per 150 m of quay,
the line's container cranes, the shallowest berth, a gate behind the quay),
to the fishing fleets (#218, `FishingSession.Harbours`: the nearest berth
that handles fish) and to the cranes' moving parts (#390,
`CraneParts.Source`: working while a ship is booked at the line or a cargo
ship of #216 is berthed at its port; until any ship has, the cranes keep
their own driver). Bookings and the hour's handling are saved
(`transport.ports`, [SAVES.md](SAVES.md)).

Not yet: ports' jobs and upkeep as facilities of the budget (the models'
`jobs` stand), a cruise terminal for large cruise ships (cruise passengers
are handled at the ferry terminal, ships up to 130 m and 6 m), dredging a
berth deeper as a works, a quay line round a corner, and the linkspan and
terminal pairing into one ferry berth (each is its own line: the ferries
of #215 take both).

Code: `Core/Transport/Ports.cs` (`PortSpec`, `PortSiting`,
`PortFacilities`; tested by `PortFacilitiesTests`),
`Simulation/Transport/PortSession.cs` (`PortSession`, `PortSystem`,
`PortSaveSection`), `Commands/AssetCommands.cs` (refusing a placing),
`Presentation/Tools/PropTool.cs` (the hint),
`Presentation/Assets/PortCraneWork.cs` (the cranes' hook).

## Boats and the water network

Boats sail a water network over the map's water as agents of their own
(issue #214; `Core/Shipping/Waterways.cs`, `Core/Shipping/Boats.cs`, the
game's side in `Simulation/Shipping/ShippingSystem.cs`, drawn by
`Presentation/Transport/BoatView.cs`). Ferries (#215), cargo ships (#216),
cruise ships (#217), fishing boats (#218) and the sea lanes at the map's
edge (#223) put their boats on it.

- **The network** (`WaterwayNetwork`, built once a map is open by
  `WaterwayBuilder` from the map's water depth and water lines; same map,
  same network): a grid over the open water (the sea, estuaries, lakes),
  about 200 points along the longer side, 100 m to 1 km apart; each point
  with at least 1 m of water is a node, joined to its eight neighbours when
  the water half way is deep enough too (the lane keeps the least depth;
  its width is the grid's spacing). The grid's outer ring is the map's edge
  (`WaterwayNode.AtEdge`, `EdgeNodes`), where sea lanes leave the map. Every
  river and canal of the map at least 8 m wide and 1 m deep is a lane along
  its centre line with its own width and depth, at 18 km/h on rivers and
  7 km/h on canals; river ends within 30 m (or their width) of each other
  join, and each end joins the open water within one and a half grid
  spacings when the water between allows. (Rivers meeting other than end to
  end, mid-course, do not join yet.)
- **Bridges** (`WaterwayCrossing`): the decks of road and rail bridges over
  the water, in runs of up to 40 m, each with the headroom from the water to
  its underside, rebuilt whenever the roads change (`ShippingSession.RefreshCrossings`;
  never saved). Their key is the segment's persistent id
  (`ShippingSession.CrossingKey`).
- **Boats** (`BoatType`, `BoatTypes`): length, beam, draught, air draught,
  speed and how quickly they speed up and slow down; the vehicle model they
  are drawn with. The game has a motor launch, a sailing yacht, the ro-pax
  ferry, the container feeder, a river barge, a cruise ship, the fishing
  trawler and a harbour tug, each drawn with the `core.europe-vehicles`
  model of its id (a plain hull only for a type without one); systems and
  mods add theirs (`BoatTypes.Register`).
- **Routes** (`WaterwayNetwork.FindRoute`, A* by time, ties to the lower
  node): only lanes with the boat's draught plus a tenth (at least 0.3 m)
  under its keel, and 1.5 times its beam wide; only under bridges with 1 m
  over its air draught, or that open for it (a movable bridge's gate, #39,
  counted as 5 minutes more). Corners of the open-water grid are straightened
  where the water between allows and no bridge is crossed. A route between
  two places starts and ends at the nearest node the boat floats at.
- **Moving** (`BoatTraffic.Step`, every movement tick, boats in id order):
  each boat speeds up to the lower of its speed and the lane's limit, slows
  to stop at the end, and stops short of a movable bridge it does not fit
  under closed (half its length and 30 m before it), asking the bridge's
  gate every tick until it opens (`IBoatGate.RequestPassage`), then saying
  when its stern is through (`IBoatGate.Passed`). The boats waiting at a
  bridge are `BoatTraffic.WaitingAt`. Boats do not keep apart from each
  other yet.
- **For the systems that run boats**: register as an owner
  (`BoatTraffic.SetOwner(name, IBoatOwner)`), spawn with
  `BoatTraffic.Spawn(type, from, to, owner, tag)` (a node or a place; null
  and `LastRefusal` when there is no way for its size, at most 2 000 boats)
  or `SpawnOnRoute`, keep your own state by the boat's `Tag`; on arrival
  your `IBoatOwner.Arrived` sends it on (`SendTo`), moors it (`Dock`) or
  takes it out (`Despawn`); a boat left as it is leaves the game. Systems
  that spawn boats run after `ShippingSystem` in the tick.
- **For facilities**: put a berth or pier head on the network with
  `WaterwayNetwork.Attach(place, depth, key, reach)` (a node there joined by
  fairways to the nearest nodes the water reaches), or lanes of your own
  with `AddNode`/`AddLane` under a non-zero key (a dug canal, #38); take
  them away with `RemoveAdded(key)`. Find them again by `FindNode(key)`:
  node ids are not kept across a load. Movable bridges register a gate with
  `BoatTraffic.SetGate(ShippingSession.CrossingKey(segment), gate)`: each
  movable bridge (#39, `MovableBridgeSystem`) registers a `MovableBridgeGate`
  under the key of every segment it carries (a road built with a movable
  span; for Tower Bridge, the roads under its opening), which asks the bridge
  to open with the boat's air draught and lets it shut once the boat has
  passed (see [ROADS.md](ROADS.md), "Movable bridges").
- **For views and estimates**: `ShippingSession.RouteBetween(from, to, fit)`
  gives the route a boat of that size takes now, kept until the network or
  the gates change (the cargo ships are drawn along it, see "Cargo ships").
- **Saved** in `shipping.boats` (version 1, see [SAVES.md](SAVES.md)): what
  facilities added to the network, then every boat with its route. The map's
  own network and the bridges are rebuilt.

**Later**: boats keeping apart and overtaking, and queues at a bridge or a
berth in line; the tide in the depth (today mean water: a deep ship never
waits for high water); boats waiting at the locks of a dug canal (#38: a
navigable canal the player digs joins the network as a `Canal` lane at its
narrowest width and shallowest depth, its ends joined by fairways to the
water within 300 m, under `Waterworks.ShippingKey(id)`; its locks are
passed without waiting for now); the network
following water the game changes (a reservoir filled behind a new dam,
dredging); rivers joining mid-course; wakes and sounds.

## Cargo ships

The economy's sea shipments (imports and exports by a port's sea lane, #223)
go by container ship, in the same shipment model as the freight trains
(issue #216; `Core/Transit/SeaFreight.cs`, the carrier's side in
`TrafficFreightCarrier`, "cargo ships"):

- **Sea services.** Each sea link that carries freight (a port with cargo
  berths whose sea reaches the map edge, see [ECONOMY.md](ECONOMY.md), "Sea
  lanes and air routes") gets a sea service to the nearest cargo port deep
  enough for the ship (`SeaFreight.Services`: whole metres, then the lower
  key; line numbers from `SeaFreight.LineNumberBase` = 2^25, one per sea
  link). A port is a `CargoPort`: its quay, its lorry gate, its cargo berths,
  the cranes at each and their seconds a container, and the depth alongside.
  Until the ports say more of themselves (#213, `TrafficFreightCarrier.CargoPorts`),
  each sea link stands for its port (`CargoPort.FromLinks`: at the link, its
  berths from the link's freight a day, 2 cranes a berth, 40 moves an hour,
  6 lorry gates, depth not surveyed and so taken as deep enough). A service
  runs 2 ships a berth, 8 at most.
- **The ship**: the container feeder of core.europe-vehicles, 140 m, 12 000 t
  of goods in 1 000 containers of 12 t, 26 km/h (14 knots) at sea; it draws
  8.5 m and wants 1 m under its keel, so a port shallower than 9.5 m
  alongside cannot take it (`CargoPort.Takes`; the shipping lanes check the
  same draught and the bridges' clearance on the way, #214).
- **The round** (`SeaFreightFleet`, event by event in tick order, then line,
  then ship): beyond the map out 300 km to the far port, 12 hours there and
  back (35 hours); in at the sea link, where it takes the imports waiting
  there (loaded at the far port); the voyage in the map, from where the
  port's sea lane leaves the map to the quay (`RoadExternalConnections.SeaLinks`,
  1.3 times the straight line; 5 km when nothing says, `TrafficFreightCarrier.SeaMetres`
  for the shipping lanes' own lengths); then the port. New services start
  their ships spread over the round, so they come in one after another.
- **Port handling**: a ship finding every berth taken waits at anchor
  (first come first served; the time is counted). Alongside it takes 30
  minutes to moor, unloads the goods for the port (they come off when the
  cranes have lifted the last of them), loads the exports waiting and ready,
  and 30 minutes to leave: the cranes' time is the containers moved over the
  cranes at the berth at the port's seconds a move (`SeaFreight.BerthSeconds`;
  a full ship off and on with 2 cranes, about 26 hours). Exports handed in
  while it was worked go with it, as far as it has room. Lorries to and from
  the port load and unload at its gate, as many at once as it has gates.
- **Goods** (the same `RailFreightBook` as the freight trains, one for the
  ships): an import waits at the sea link for the next ship in, comes off at
  the port and goes on by lorry to the buyer; an export goes by lorry to the
  port's gate, waits there for the next ship and leaves the map when the ship
  passes the sea link on its way out. Ships load first come first served up
  to 12 000 t; the rest of a load is split and waits for the next. Goods of
  a service that goes (the port removed, its sea lane closed) are handed on
  at once, never lost.
- **No service** (no port deep enough, no sea link with freight): the
  shipment arrives after the sea estimate, as before.
- **Saved** in `freight.sea` (version 1, after `transport.runs`): the
  services, each ship's phase and when it began and ends, the totals, and the
  goods (waiting, aboard, unloaded, on lorries to a port). A save without it
  starts the ships from the next sea shipment.

`transit freight` adds the cargo ships' line: services, ships at sea,
alongside and at anchor, shipments by sea, port calls and tonnes lifted off
and on, tonnes waiting, waits at anchor.

The ships are drawn on the water network (#214, `CargoShipView`): inbound
and outbound along the container feeder's route between the sea link and
the quay, as far through the voyage as `CargoShip.Progress` says (a straight
line when the water does not join them), at anchor in line 400 m off the
port, and alongside at the quay. The voyage's length inside the map is that
route's (`ShippingSession.CargoLaneMetres`, through `TrafficFreightCarrier.SeaMetres`),
or 1.3 times the straight line when there is none.

**Later**: the cargo ships as boats of `BoatTraffic` (stopping for movable
bridges and taking the time they really sail; today the fleet keeps its own
clock and the view only places them); ports placed with their own berths, cranes and depth (#213, through
`CargoPorts`); bulk carriers and tankers for bulk and liquid cargo (today
every sea shipment goes in containers); port dues and a port handling charge
in the economy's freight price; tides (a deep ship waiting for high water).

## Funiculars

Two cars on one cable over a pulley at the top: as one goes up the other
comes down, each balancing the other, so the haulage only lifts the
difference in load. They stand at the stations together, set off together
and meet half way, at the passing loop. Lisbon's ascensores (Glória, Bica,
Lavra: 190 to 270 m of street track at 11 to 23 %) are the model.
Code: `Core/Transit/Funiculars.cs` (the arithmetic, tested by
`FunicularTests`), `Simulation/Transport/FunicularLines.cs` (placing,
running), `FunicularSaveSection.cs`, `Commands/FunicularCommands.cs`,
`Presentation/Transport/FunicularView.cs` (the cars and stations as the
type's models, `car_asset` and `station_asset` (each type its own station,
centred on its car's berth), tilted to the track; boxes
for the track and while a model loads), console
`funicular` (see [COMMANDS.md](COMMANDS.md)). Mode `TransitMode.Funicular`.

| Type | Id | Track | Cars | Speed | Average gradient | Length |
| --- | --- | --- | --- | --- | --- | --- |
| Street funicular (ascensor) | `funicular.street` | in the street, following the ground; 900 mm | 2 x 42 places, 90 s at the stations | 3 m/s | 6 to 25 % | 60 to 600 m |
| Hill funicular | `funicular.hill` | own formation, one steady grade between the stations; 1000 mm | 2 x 120 places, 60 s | 6 m/s | 8 to 60 % | 100 to 2 500 m |

**Building.** A line runs straight across the map from one point to
another; the lower end becomes the bottom station. The ground is surveyed
every 10 m. A street line must climb all the way (no dips) and no stretch
may be steeper than its type takes; an own-formation line runs on one
grade, at most 20 m above or below the ground (embankments, short viaducts,
cuttings), and the further it is from the ground the dearer its track
(15 % more a metre per metre of average height). Gentler than the type's
least gradient, a tram would do and it is refused. The track may not cross
water, buildings (3 m either side) or another funicular, and protected land
refuses its stations as it does other transport buildings. It costs its
track by the metre, two stations and two cars (`PlaceFunicularCommand`,
permission `transport.facilities`; `RemoveFunicularCommand`,
`transport.remove`).

**Running.** Where the cars are follows from the movement clock and the
tick the line opened: both stand for the dwell, then the cable runs (speeding
up, at speed, slowing down) and they swap ends. A Glória-sized line sets off
about every 3 minutes and carries about 1 600 riders an hour, both ways
together.

**Riders and money.** A funicular is a people mover (`IPeopleMover`, see
"Cable cars"): `FunicularSystem` puts its two stations and the line between
them in the journey planner's network (line id
`PeopleMovers.LineId(Funicular, number)`, negative station keys), a trip each
way, a car leaving each end every dwell and trip (about every 3 minutes on a
Glória-sized line) from 07:00 to 23:00 and none at night. Trips choose it as
a leg like any other line, alone or with changes to buses, trams and trains;
such a journey reports back at once with its planned time. Each journey that
rides it counts its riders on the line; the fare of a journey whose first
ride is on it goes to the municipality (`fee:transit_fares`). Each service
hour costs a crew member in each car (EUR 28 an hour), the haulage's
electricity (3 or 6 kWh per km the cable moves, at EUR 0.15) and the hour's
share of the yearly upkeep (2 % of the price), to `transit:operations`.
`funicular` lists today's riders and yesterday's riders, fares and costs.
Each funicular keeps its number (from 1) while it stands, saved, so the
planner's network is the same after a load.

**Not yet.** Riders are not limited by the cars' places (as with cable cars:
the planned time stands). No click tool (the console builds them), no
modelled track (boxes along the line), no curved lines, no intermediate stops, no ruleset numbers (the
types and prices are package data, not the ruleset's) and no network owner (the municipality
builds and runs them). GTFS `route_type` 7 and OSM `route=funicular` are not
imported.

## Street lifts

Public lifts that link a lower street to an upper one, free to ride, as
Lisbon's Elevador de Santa Justa takes people from the Baixa (Rua do Ouro)
up its iron tower and over a walkway to the Largo do Carmo (issue #198).
A lift is part of the **walking network**, not a transit line: nobody
plans a journey "by lift"; people on foot take it when it is the quicker
way. Code: `Core/Transit/StreetLifts.cs` (types, timing, price, placement,
which corner each end joins; tested by `StreetLiftTests`),
`Core/Roads/Lanes/StreetLiftLinks.cs` (the walkway; `StreetLiftLinkTests`,
Unity only), `Simulation/Transport/StreetLiftEditor.cs` (placing, upkeep),
`StreetLiftSaveSection.cs`, `Commands/StreetLiftCommands.cs`,
`Presentation/Transport/StreetLiftView.cs` (the tower's and the cabins'
models, `asset_id` and `cabin_asset`; the footbridge drawn as long as the
lift needs; boxes while a model loads), console
`lift` (see [COMMANDS.md](COMMANDS.md)).

| Type | Id | Cabins | Speed | Doors and boarding | Climb | Footbridge |
| --- | --- | --- | --- | --- | --- | --- |
| Street lift tower | `lift.tower` | 2 x 24, counterbalanced | 1.0 m/s | 25 s | 4 to 50 m | up to 40 m |
| Panoramic street lift | `lift.panoramic` | 1 x 16 | 1.6 m/s | 15 s | 4 to 35 m | up to 20 m |

**Building.** A lift goes between two points; heights come from the
terrain and the lower one becomes the foot of the shaft, the upper one
where the footbridge from the top of the tower lands. The climb must be at
least 4 m (less is a flight of stairs) and no more than the type's, the
footbridge no longer than the type's, neither end in the water or off the
map, and no other lift's foot within 10 m. Each end needs a street corner
(a junction with a sidewalk) within 60 m on the map and within 5 m of its
own height, the foot's corner another than the top's: a tower standing in
the lower street finds that street, not the one overhead. It costs a base
(machinery, cabins, landings) plus a price per metre of climb and per metre
of bridge: a Santa Justa (45 m up, 25 m of walkway) costs about EUR 3.4
million (`PlaceStreetLiftCommand`, permission `transport.facilities`;
`RemoveStreetLiftCommand`, `transport.remove`; paid as
`construction:transport`). Attendants, power, inspections and maintenance
cost 6 % (the tower) or 5 % (panoramic) of the price a year, the monthly
recurring line `transport.lifts`.

**Timing.** A run is the climb at the cabin's speed plus 3 s to speed up
and slow down; a cabin's round is two runs and two stands at the landings.
With two cabins one leaves each landing every half round, so the average
wait is a quarter of the round. The crossing is the wait, the stand, the
run and the footbridge at 1.3 m/s: about 2 minutes for a Santa Justa
against nearly 4 minutes up the stairs. Capacity each way is cabins x
places per round (about 1 180 people an hour for the Santa Justa).

**Walking through it.** When traffic builds its lanes from the roads it
adds each lift, after every road lane and turn (so their numbers do not
change), as one walkway from the foot's corner to the top's: to the foot,
up the shaft, over the bridge, to the corner. Its pace is slowed so that
walking it takes the crossing plus the walks to and from the corners
(`StreetLifts.PathSpeed`; `TrafficNetworkBuilder.SetWalkSpeedLimit`), and
sidewalk corners join it to every sidewalk at both corners. So the
pedestrians' routes, the people walking in traffic and the walking and
public transport accessibility layers all use it where it saves time, both
ways. Nothing starts or ends a trip on it (`LaneLocator` leaves it out). Its
lane is keyed by the lift's persistent id (`StreetLiftLinks.KeyOf`), so
saved pedestrians on it are put back on it; traffic rebuilds its network
when a lift is built or removed. `StreetLiftEditor.Version` is one counter
for the whole process (loading a game touches it too), so it only tells
traffic to look: a world rebuilds its network only when its own lifts
differ from those the network was built with (`StreetLifts.SameSpans`), and
a game loaded beside a running one (tests, previews) leaves that one's
traffic alone, so it replays the same. Saved in
`transport.lifts` (see [SAVES.md](SAVES.md)).

**Drawing.** The towers (`core.europe-transit/street-lift-tower`,
`street-lift-panoramic`) are modelled for one climb, the type's
`model_rise` (30 m and 20 m), as the game never scales a model: the view
stands the tower with its upper landing at the upper street, so a shorter
climb sinks its foot into the ground and a taller one gets iron legs drawn
under it. The cabins (`street-lift-cabin`) ride the open shafts; the
footbridge past the model's stub is drawn with a deck, parapets and posts.

**Not yet.** No click tool (the console builds them), no queue at the door
(the cabins' capacity does not limit the walkers; the crossing is the
average), no fares, no hours (it runs day and night), no ruleset numbers
(types and prices are package data, `core.transport`), no import of OpenStreetMap's public
lifts (`highway=elevator`), and the walking estimate of a trip's mode
(straight-line distance) does not know the lift saves the climb.

## Cable cars

Aerial cable car lines (issue #196): detachable gondolas whose cabins
leave the stations every few seconds, unclip from the haul rope to creep
through each station with their doors open, and clip on again; out on one
rope, back on the other, round and round while the line is open (07:00 to
23:00). Urban gondolas (La Paz, Medellín, Koblenz, London, Lisbon's Parque
das Nações) are the model. Code: `Core/Transit/Ropeways.cs` (types, the
tower layout, the cabins' motion and the line in the journey planner;
tested by `RopewayTests`), `Simulation/Transport/RopewayEditor.cs`
(checks, building, removing), `RopewaySystem.cs` (in service),
`RopewaySaveSection.cs`, `Commands/RopewayCommands.cs`,
`Presentation/Transport/RopewayTool.cs` and `RopewayView.cs`, the toolbar
buttons in the public transport menu (`UI/Hud/RopewayHud.cs`) and console
`cablecar`. Mode `TransitMode.CableCar`, guideway `Guideway.Cable`;
scenarios lock it with the feature `transport.cable_car`.

| Type | Id | Cabins | Speed | Capacity | Longest span | Towers | Price |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Gondola lift | `cable.gondola` | 10 places, every 12 s, 50 s through a station | 6 m/s | 3 000 an hour each way | 600 m | 20 m (up to 60 m) | EUR 9 000 a metre, 350 000 a tower, 4 M a station |
| Tricable gondola | `cable.tricable` | 30 places, every 30 s, 60 s through a station | 7.5 m/s | 3 600 an hour each way | 2 500 m | 40 m (up to 120 m) | EUR 20 000 a metre, 2.5 M a tower, 8 M a station |

**Building.** Click the stations in order (two to eight, at least 150 m
apart; six, 300 m apart for the tricable; no hairpins back at a station) and press
Enter. The line runs straight from station to station; the towers go where
the ground needs them (`RopewayLayout.Plan`): the rope runs straight from
support to support, sagging 3 % (4 %) of the span in the middle, and must
keep 8 m (10 m) over the ground or water, less on the 120 m approach to a
station, where it comes down to the platform 6 m (8 m) above the floor.
From each support the next tower goes as far on as the rope may span, as
short as it can be there; only where no tower of ordinary height (the usual
plus 15 m) will do is a taller one looked for. No span may be steeper than
1 in 1. Where no tower can carry the rope (a cliff) the line is refused, as
it is where a station would stand on a road, building, utility, another
cable car station, water or protected land, or a tower on a road, building
or water. The preview shows the towers and ropes as they would be, with the
length, towers, end-to-end time and price. The line is kept as built: later
terraforming does not move its towers.

**Riders.** Each line is a two-way line of the journey planner
(`RopewayRun.GraphLine`): its stations are stops (people walk up to 800 m to
them, and change to buses, trams and trains within 250 m), each section
takes its length at line speed plus the time through the next station, and
the wait is half the cabin interval while it is open (closed at night).
Mode choice weighs it like any other public transport journey. Cabins come
so often that riders are not simulated cabin by cabin: a journey that uses a
cable car reports back at once with its planned time. Riders are counted on
every cable car they ride, by calendar month (`cablecar` lists them).

**People movers.** Cable cars, funiculars, street lifts and monorails run on their own
guideway, so the bus service does not drive them. A system that runs any of
them implements `IPeopleMover` (`Core/Transit/PeopleMovers.cs`): its lines and
stations as a `TransitGraph` (line ids `PeopleMovers.LineId`, stop keys
`PeopleMovers.StationKey`, negative so never a bus stop's), whether it runs a
line, and the fares and riders it is given. `TransitDemandSystem` finds every
such system in the world, merges their graphs with the buses' (rebuilt only
when one changes) and plans journeys on the whole network.

**Money.** The city pays the price when it builds the line
(`construction:transport`) and the upkeep every month (budget line "Cable
cars": EUR 250 (500) a metre and EUR 400 000 (600 000) a station a year:
staff, power, the yearly rope inspection). The fare of a journey whose first
ride is a cable car is the city's (`fee:transit_fares`).

**Drawn.** `RopewayView` draws the stations, towers and cabins with the
models the type names (`station_asset`, `tower_asset`, `cabin_asset`;
core.europe-transit's `gondola-station`, `ropeway-station` (the
tricable's), `ropeway-tower`, `tricable-tower`, `gondola-cabin` and
`tricable-cabin`); the ropes are thin bands. The models are built for their
type's figures: a station stands with its rope (`station_rope_height` above
its floor) at the line's, a terminus facing the line, on a plinth where the
ground is lower; a tower with its rope (`tower_height` above its foot) at
the line's, its mast carried on down to a footing as a box (a lower tower
stands into the ground). The cabins are drawn instanced from the model's
own meshes, their `line_livery` material in the line's colour
(`LiveryModels`). Boxes stand in while a model loads. No crowding (capacity is
never the limit), no lines panel entry or colour picker in the HUD (the
`SetCableCarColourCommand` exists), no operators or concessions (the
municipality runs them), no politics vote for a new line, station staff are
not jobs in the employment model, no curved lines or angle stations without
passengers, and the ruleset's `transit.cable` part does not set the types
and prices yet (they are package data, `core.transport/transport/cable-cars.toml`). The accessibility overlay (#117)
does not count cable cars yet. GTFS `route_type` 6 and OSM
`aerialway=gondola` are not imported.

## Flights (issue #220)

Planes as agents, landing, taxiing, turning round and taking off on their
flight paths: see "Flights" in [AVIATION.md](AVIATION.md).

## Balloons and airships

Pleasure flights for tourists (issue #222): a hot-air balloon field whose
balloons go up at dawn and before dusk and drift wherever the wind takes
them, and an airship's mooring mast and hangar whose airship flies a
sightseeing round from the mast and back (the Zeppelin NT's flights from
Friedrichshafen are the model). Code: `Core/Transit/AirTours.cs` (the types,
the weather that grounds them, who flies each round, the schedule and where
a craft is during its flight; tested by `AirTourTests`),
`Simulation/Transport/AirTourEditor.cs` (checks, building, removing, the
sites as attractions), `AirTourSystem.cs` (the flights), `AirTourComponents.cs`,
`AirTourSaveSection.cs`, `Commands/AirTourCommands.cs`,
`Presentation/Transport/AirTourTool.cs` and `AirTourView.cs`, the toolbar
buttons in the public transport menu (`UI/Hud/AirTourHud.cs`) and console
`airtour`. Scenarios lock it with the feature `transport.air_tours`.

| Type | Id | Craft | Rounds | Flight | Grounded above | Ticket | Price | Upkeep a year |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Hot-air balloon field | `air.balloon-field` | 3 balloons, 4 passengers and a pilot each (the `core.europe-vehicles/hot-air-balloon` model) | 07:00, 18:00 | 60 min at about 450 m | 4.5 m/s wind or 7 m/s gusts at 10 m; any rain; under 5 km visibility; thunder | EUR 180 | EUR 600 000 (80 × 120 m) | EUR 250 000 |
| Airship mast and hangar | `air.airship-mast` | 1 airship, 12 passengers and 2 crew, 19 m/s through the air | 10:00 to 17:30, every 90 min | 45 min at about 300 m | 10 m/s wind or 14 m/s gusts; over 0.5 mm/h of rain; under 5 km; thunder | EUR 350 | EUR 25 M (120 × 200 m) | EUR 3 M |

**Building.** Pick the tool, move the footprint (Q and E turn it by 15°)
and click. It is refused on a road, building, utility, another launch site,
water or protected land, before the year its kind first flew for tourists
(1960 for balloons, 1997 for the airship), and when the city cannot afford
it. The city pays the price (`construction:transport`) and the upkeep every
month (budget line "Balloon and airship flights": pilots, fuel or helium,
insurance and the chase crews).

**Passengers.** A launch site is an attraction (`AttractionSource.AirTour`,
key `Attraction.AirTourKey`, open air, 45 or 90 points, as many visitors a
day as its flights take), so it brings hotel guests to town and the
tourism plan sends tourists to it like to any sight (docs/ECONOMY.md,
"Tourists and attractions"). The tourists who chose it wait for the day's
rounds: each round takes its share of those still waiting (rounded up; the
day's last round all of them), and residents besides, one a day for every
10 000 (15 000) people in town, spread over the rounds (`AirTourSlot.Plan`).
At each launch time the hour's weather decides (`AirTourWeather.Verdict`:
thunder, rain, visibility, mean wind, gusts, in that order). A round that
flies takes as many as the seats allow, with as few craft as they fit in;
the tickets come in on the budget then (`attractions:tickets`), not when the
visit was planned. A grounded round sends its share home, as do full
flights; both are counted as turned away. `airtour` lists each site's last
round, the craft in the air, the next launch time and its flights,
passengers, grounded rounds, turned away and tickets this month (and
passengers last month).

**Flights.** A flight lasts its minutes of the calendar, so it lands on
time at any pace; the craft moves at its true speed on the movement clock,
like every vehicle (`AirTourPath`), so at the default pace a balloon covers
about a twenty-fourth of its real hour's drift. A balloon drifts downwind
at the wind at its cruising height (the hour's 10 m wind by the log law over
open country), fixed at take-off; a field's balloons take off side by side
across the wind, 25 m apart, and each flies a little higher and drifts a
little differently, turning slowly. Height climbs over the first 15 % of the
flight and comes down over the last 20 %, to the ground where it lands. The
airship sets off into the wind on a circuit of 1.5 km radius at its
airspeed and heads back to its mast for the last fifth of the flight; it
rides at the mast when it is not flying. Each craft in the air is saved
with its take-off on both clocks and its wind; where it is follows from them.

The view (`AirTourView`) draws a site's craft, mast and hangar with the
package models its type names (`vehicle_asset`, `mast_asset`,
`hangar_asset` in `air-tours.toml`: `core.europe-vehicles/airship`,
`core.europe-airports/airship-mast` and `airship-hangar`), boxes and
spheres until they load. The hangar stands at the far end of the site, its
door towards the field; the mast stands 20 m out from the door, and the
moored airship lies nose in its cup, the envelope away from the hangar.

**Not yet.** A placeholder shape for the balloon field; no chase vehicles
on the roads to bring the balloons back, no landing-site choice (a balloon
may come down on a roof or in a lake), no sunrise-following launch times
(fixed times every day), no noise or air pollution from the burners, the
site's staff are not jobs in the employment model, no operators or
concessions, the ruleset does not set the types and prices yet (they are
package data, `core.transport/transport/air-tours.toml`), and planes and airports (#219, #220) do not yet keep their
approaches clear of the balloons.

## Monorails

Trains on a beam held up on piers above the streets (issue #199): two
beams side by side, one each way; the trains run out along one, stopping
at every station, cross to the other at the far end and come back. Two
kinds: straddle-beam lines, whose cars sit astride the beam (the ALWEG
type: Tokyo Haneda, Chongqing, Las Vegas), and suspended ones, whose cars
hang under it (Wuppertal's Schwebebahn, Chiba, Dortmund's H-Bahn). Code:
`Core/Transit/Monorails.cs` (types, the beam's layout, the trains' motion,
the line in the journey planner and the costs; tested in .NET by
`MonorailTests`), `Simulation/Transport/MonorailEditor.cs` (checks,
building, trains, removing), `MonorailSystem.cs` (in service),
`MonorailComponents.cs`, `MonorailSaveSection.cs`,
`Commands/MonorailCommands.cs`, `Presentation/Transport/MonorailView.cs`
(the models, below) and console `monorail` (see
[COMMANDS.md](COMMANDS.md)). Mode `TransitMode.Monorail`, guideway
`Guideway.Beam`, people mover kind `PeopleMoverKind.Monorail`; scenarios
lock it with the feature `transport.monorail`.

| Type | Id | Trains | Speed | Beam | Curves, grade | Stations | Price |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Straddle-beam monorail | `monorail.straddle` | 4 cars, 380 places, driverless; 30 s at a station, 2 min to turn back; every 5 min (down to 2) from 06:00 to midnight | 22 m/s (80 km/h), 1 m/s² | 10 m up, piers at most 30 m apart and 30 m tall | 100 m radius, 6 % | 70 x 18 m, at least 400 m apart, up to 16 | EUR 45 000 a metre, 300 000 a pier and 10 000 a metre of its height, 25 M a station, 12 M a train |
| Suspended monorail | `monorail.suspended` | 2 cars, 180 places, a driver; 25 s, 2.5 min; every 4 min (down to 90 s) from 05:30 to 23:30 | 16.7 m/s (60 km/h), 1 m/s² | 12 m up, piers (portals) at most 33 m apart and 35 m tall | 90 m radius, 4 % | 40 x 14 m, at least 300 m apart, up to 20 | EUR 38 000 a metre, 400 000 a pier and 12 000 a metre, 15 M a station, 9 M a train |

**Building.** The player gives the points in order: stations, and bends
the beam curves round (the first and last points are stations). The beam
runs straight between the points and round each bend on an arc of the
type's least radius; a bend may turn at most 120 degrees and its curve must
fit its legs (with half a platform's length straight beside a station),
and a station stands on a straight stretch (it may turn 15 degrees at
most). Stations are at least the type's spacing apart along the beam and at
most 6 km (`MonorailLayout.Plan`). A pier stands at every station and
evenly between them, no further apart than a beam may span. Each pier is
tall enough for the beam to keep its height over the highest ground (or
water) of the half spans either side; then, raising only, no span may be
steeper than the type's grade, and wherever the straight beam between two
piers would come lower over the ground than its height both piers go up.
A pier taller than the type allows (a gorge, a steep valley) refuses the
line, naming the section. The beam may run over roads and its piers stand
in them (as in a median), but not over or on buildings (1.5 m clear beside
the beams), across or beside another monorail, with a station in water or
on protected land, or off the map (`MonorailEditor.Check`). It costs the
beam by the metre, each pier and its height, the stations and the trains
(`AddMonorailLineCommand`, permission `transport.facilities`;
`RemoveMonorailLineCommand`, `transport.remove`; paid as
`construction:transport`, reported as a transport and transit project). The
line is kept as built: later terraforming does not move its piers.

**Trains.** A new line gets enough trains for one every 5 (4) minutes or
better; `SetMonorailTrainsCommand` (permission `transport.lines`) sets how
many it runs, from one to a train every 2 minutes (90 s) round its cycle,
buying the new ones (nothing comes back for trains taken off). The cycle is
every section both ways (speeding up, at speed, slowing down), a dwell at
each station on the way and the turn back at both ends; the trains are
spaced evenly round it, so the headway is the cycle over the trains, and
where each is follows from the movement clock alone (`MonorailRun`, nothing
to save). Overnight they wait where they stopped.

**Riders.** Each line is a two-way line of the journey planner
(`Monorails.GraphLine`): its stations are stops (people walk up to 900 m to
them, as to a metro), each section takes its trip plus the dwell at the
next station, and the wait is half the headway while it is open (none at
night). `MonorailSystem` is a people mover (`IPeopleMover`, see "Cable
cars"), so trips choose it like any other line, alone or with changes to
buses, trams, trains and cable cars; a journey that uses it reports back at
once with its planned time. Riders are counted on every monorail they ride,
by calendar month; the fare of a journey whose first ride is a monorail is
the city's (`fee:transit_fares`).

**Money.** Each service hour costs the trains' electricity (8 or 5 kWh a
train-kilometre at EUR 0.15) and, on a suspended line, a driver per train
(EUR 28 an hour), to `transit:operations`; the beam and stations cost a
yearly EUR 500 (450) a metre and EUR 800 000 (600 000) a station, the
monthly recurring line "Monorails" (`transport.monorails`). `monorail`
lists riders, fares and running costs this month.

**Drawn.** `MonorailView` draws the beams as bands and the trains,
stations and piers with the models the type names (`car_asset`,
`station_asset`, `pier_asset`; core.europe-transit's
`monorail-train-straddle`, `monorail-train-suspended`, `monorail-station`,
`monorail-station-suspended`, `monorail-pier` and
`monorail-pier-suspended`): `cars_per_train` car models one after another,
each on the running surface at its middle, drawn instanced with their
`line_livery` material in the line's colour; the station with its
platforms (7.5 m above its origin) at the cars' floor, 0.75 m over a
straddle beam or 4.5 m under a suspended rail; a pier with the running
surface `beam_height_m` above its foot at the line's (a straddle column
under the beams, a suspended portal over them). Columns, legs, lifts and
the foot of the stairs are carried on down to the ground as boxes. Boxes
stand in while a model loads.

**Not yet.** No click tool or toolbar button (the console builds them),
no crowding
(the trains' places do not limit the riders), curves do not slow the trains,
no switches or branches (each line runs end to end on its own beams), no
shared stations or interchange with another monorail, no lines panel entry
or colour picker (`SetMonorailColourCommand` exists), no operators or
concessions, no ruleset part of its own (types and prices are package data,
`core.transport/transport/monorails.toml`;
`TransitModes.RulesetPart` names light rail's), station staff are not jobs
in the employment model, and GTFS `route_type` 12 and OSM
`railway=monorail` are not imported.

## Ferry lines

Ferry lines between piers on the water's edge (issue #215) carry foot
passengers and, on car ferries, cars. Lisbon's Tagus crossings (Transtejo
and Soflusa catamarans, the car ferries to Seixal and Trafaria), the Sado
ferry at Setúbal, Hamburg's HADAG and the Helsingør sound ferries are the
model. Code: `Core/Transit/Ferries.cs` (types, the way over the water, the
line in the transit model and the journey planner, fleet and costs, car
crossings and the vessels' places; tested by `FerryTests`),
`Simulation/Transport/FerryEditor.cs` (checks, opening, closing,
timetables), `FerrySystem.cs` (in service), `FerryComponents.cs`,
`FerrySaveSection.cs`, `Commands/FerryCommands.cs`,
`Presentation/Transport/FerryTool.cs` and `FerryView.cs`, the toolbar
buttons in the public transport menu (`UI/Hud/FerryHud.cs`) and console
`ferry`. Mode `TransitMode.Ferry`, guideway `Guideway.Water`, people mover
kind `PeopleMoverKind.Ferry`; scenarios lock it with the feature
`transport.ferry`; the achievements' `ferry_lines` counts them.

| Type | Id | Carries | Speed | Draught, air draught | At each pier | Price |
| --- | --- | --- | --- | --- | --- | --- |
| Passenger ferry, catamaran | `ferry.passenger` | 450 people (400 seated) | 12 m/s (23 knots) | 1.8 m, 9 m | 90 s coming alongside and away, 3 min berthed | EUR 3 M a pier; EUR 8 M a vessel, paid over its life |
| Car ferry, ro-pax | `ferry.ropax` | 800 people, 120 cars | 9 m/s (17.5 knots) | 4.5 m, 24 m | 3 min, 10 min berthed; cars check in 10 min before | EUR 15 M a pier (linkspan, marshalling lanes); EUR 60 M a vessel |

**Opening a line.** Click the piers in order (two to six, at least 200 m
apart, at most 25 km between two) and press Enter. A pier stands at the
water's edge: dry land and water deep enough for the ferry (its draught
and 0.5 m under the keel) both within 80 m of where it is clicked; one out
in the water, inland, or by water too shallow is refused, as is one on a
building or protected land. The way from pier to pier (`FerryRoute.Plan`)
is the shortest over water deep enough: an A* search with eight
neighbours (never cutting a corner of land) on a 20 m grid round the two
piers (coarser for long crossings, kept under 400 000 cells), widened
twice (three times the margin each time) before it gives up, then pulled
straight wherever the water lets it. The bridge decks over the water are
the shipping lanes' crossings (#214, `WaterwayNetwork.Crossings`, as
`FerryBridge`s with the headroom under each, the most a movable bridge's
gate opens to): one lower than the ferry's air draught and a metre closes
the cells under it and any straight stretch across it, so the way goes
round its end or not at all. A pier clicked within 150 m of a usable berth
of a port (#213, `PortFacilities.NearestBerth`) that handles what the
ferry carries (a ferry terminal's passengers for a catamaran, a linkspan's
vehicles for a car ferry) and is deep enough for it stands at that berth:
it costs nothing more (the terminal was built with the props tool) and
skips the pier's own checks. The preview shows the way, the time end to
end, the vessels the standard timetable needs and the price. The line is
kept as built, each pier with the berth it stands at.

**Timetables and fleet.** A line has a timetable of the transit model
(`Timetable`, saved as a bus line's periods): passenger ferries start at
every 15 minutes in the weekday peaks (7-10, 17-20) and 30 otherwise from 6
to midnight, every 30 minutes on Saturdays and hourly on Sundays from 7;
car ferries every 30 minutes in the peaks and hourly otherwise, 6 to 23.
`SetFerryTimetableCommand` (console `ferry every <number> <peak> <other>`)
changes it. The round is planned as any line's (`ServicePlan`, mode
`Ferry`: at least ten minutes' rest at each end), and the line runs as
many vessels as its busiest headway needs (`FerryService.Vessels`).

**Passengers.** Each line is a two-way line of the journey planner
(`FerryService.GraphLine`), merged with the buses', trams', trains' and the
other people movers' (`IPeopleMover`): its piers are stops (people walk up
to 800 m to them and change within 250 m), each crossing takes its length
at cruise speed, the manoeuvres and the berth at the next pier, and the
wait is half the timetable's headway now (no ferries at night). Mode
choice weighs it like any public transport journey, and the fare is the
transit fare (`FareRules`, flat, by distance or by zone, passes and
concessions alike). Until boats are agents (#214), riders are not carried
vessel by vessel: a journey that uses a ferry reports back at once with
its planned time.

**Cars.** A car ferry offers every pier-to-pier crossing of its line
(`FerryService.CarCrossings`): check in, half the headway, the crossing.
For each car trip `TransitDemandSystem` asks `FerrySystem.QuoteCar` for the
best way by car with a crossing (the drive to a pier on the way and on
from the other, by traffic's road times, the fare at the value of time,
`FerryService.BestCarTrip`); it is the trip's car time and charge when
there is no way by road, or when it beats the road
(`FerryService.BeatsRoad`). A car ferry's decks fill: at most twice its
cars times the departures an hour, both ways, booked hour by hour on the
line (saved), and at a pier standing at a port's linkspan the linkspan's
vehicles an hour (`PortFacilities.Handled`, `Take`: the cars rolled on and
off count in the port's hour). A car trip that takes the ferry is not
driven through traffic yet: it reports back with its planned time.

**Money.** The city pays for the piers when it opens the line
(`construction:transport`) and the running costs every month (budget line
"Ferries", `FerryService.YearCents`): each vessel's fixed costs a year
(EUR 520 000 for a catamaran, 3.5 M for a ro-pax: its price over its life,
surveys, insurance), the piers' upkeep (EUR 150 000, 600 000), and each
round of the timetable, its kilometres (EUR 12, 135 a km: fuel and
maintenance) and crew hours (EUR 160, 1 400 an hour). Passengers' fares
(of journeys whose first ride is a ferry) and car fares (EUR 10 a car,
driver included) are the city's (`fee:transit_fares`). `ferry` lists the
lines: piers, length, vessels, the headway now, riders, cars and fares this
month and last.

**Not yet.** Vessels are drawn on the clock (`FerryService.VesselAt`,
spread evenly round the cycle; the catamaran is drawn with
`core.europe-vehicles/passenger-catamaran`, the car ferry with the ro-pax) rather than spawned as boats of the water network
(`BoatTraffic`, #214: sailing its lanes, waiting at movable bridges,
booking the port's berths), and the way is the line's own fine grid, not
the network's lanes. A line's own piers are drawn as models of
`core.europe-ports`, `ferry-pier` for a passenger line and
`car-ferry-pier` (a linkspan up to the ro-pax's car deck, marshalling
lanes, a ticket booth and a shelter) for a car ferry, facing the way out
with their landing or apron at the water's edge (found along that way from
where the pier stands; boxes while the model loads); a pier at a port's
berth is that port's terminal or linkspan. Berthed, a vessel lies at its
pier's berthing face (the model's front, as the view draws it, passed to
`FerryService.VesselAt` as `faces`; the pier's point without them): a
catamaran alongside, half its beam (the type's `beam_metres`) and the
fenders' 0.5 m out (`BerthGapMetres`), a car ferry stern-to, its stern
door on the linkspan and its bow out (`FerryService.BerthPose`). It
leaves and comes alongside over half its manoeuvre time at each end of a
crossing, easing between the way over the water and the berth, place and
heading (the shorter turn), so it never jumps;
foot passengers are not counted in a ferry terminal's hour, and a berth
booked by another ship does not keep a ferry out. No crowding aboard for passengers (the car decks fill), no
operators or concessions (the municipality runs them, whatever the
ruleset's `default_operator` for `ferry`), no lines panel entry or colour
picker in the HUD (`SetFerryColourCommand` exists), no weather closing the
crossing, pier staff are not jobs in the employment model, and real
ferry lines from GTFS (`route_type` 4) and OSM (`route=ferry`) are
recognised but left out of the import (`RealLines.Supported`), not opened
as ferry lines.

## Real lines from GTFS and OpenStreetMap

On a map of a real place the city's real lines and stops can be opened
(issue #186): from GTFS feeds the player adds to the map's `gtfs` folder
(any `*.zip`, read in name order), and from the OpenStreetMap route
relations that `RealMapBuilder` downloads with the streets (one Overpass
query for the map's rectangle: the `type=route` relations of bus,
trolleybus, coach, tram, light rail, subway, train and ferry, their
`route_master`s and their member nodes; cached in `Cache/osm/transit_*.osm`
and stored as `transit.osm` in the map's folder). A line in both keeps the
feed's (same mode and number); the rest come from OSM.

Reading is pure (`Core/Transit/GtfsFeed.cs`, `OsmTransitRoutes.cs`,
`RealLines.cs`, tested in .NET with small fixtures, no network):

- **GTFS.** `stops`, `routes`, `trips`, `stop_times` and `shapes` (CSV with
  quoted fields; the files may sit in a folder inside the zip). A route
  becomes one line: the stops of its most common trip in its busier
  direction (`direction_id`); a loop when that trip ends where it began;
  trains call at a `parent_station` once whatever the platform. Its number
  is `route_short_name` (else the long name), its colour `route_color`,
  its mode from `route_type`, basic or extended (`RealLines.ModeOfGtfs`:
  0 tram, 1 metro, 2 commuter rail, 3 bus, 11 trolleybus, 101 high-speed,
  102-105 intercity, 2xx coach, 4xx metro or light rail...). Headways come
  from the route's busiest `service_id`: departures in its direction from
  7:00 to 9:00 give the peak, from 10:00 to 16:00 the off-peak (1 to 240
  minutes). The shape's length is kept (`PathMetres`).
- **OpenStreetMap.** Each route relation of a known `route` (with
  `service` and `highspeed` telling trains apart) gives a line: the member
  nodes with a stop role in order, else its platforms, else (old-style
  routes) member nodes tagged as stops; `ref`, `name`, `colour` and
  `interval` from the route or its master; a loop when it is a
  `roundtrip` or ends where it began. OSM draws one relation per
  direction: the one with the most stops is kept.

`RealLines.Plan` fits the lines to the map: stops projected as the
streets are, each line keeping its longest run of stops on the map; each
stop snapped to the nearest road (tram stops to tram track, stations to
railway track) or left out when there is none within 60 m (150 m for
track); stops of one line closer than 40 m are one; stops of different
lines within 30 m (stations 250 m) are one; lines of modes with no depot
(ferries, cable cars), lines with fewer than two stops left and repeats
are left out. Each starts with the vehicles its peak headway needs (the
mode's usual headway when unknown) over the round at the mode's average
speed, at most 20.

`ImportTransitLinesCommand` then places them as the scenario editor does
(no cost, no vote): a stop reuses the stop or station already there, else a
bus stop (tram stop) or rail station is placed beside the road or track; the
line runs from the nearest depot of its kind with room, else from a new
one placed near its first or last stop; it opens as its own kind
(`AddLine`'s `kind`, else whatever its depot runs), then takes its shape,
colour and headways. A new game that imports the existing city runs it last,
ten lines a batch (see [MAPS.md](MAPS.md)); `transit import` in the console
runs it on any real-place map and posts what it did. Nothing new is saved:
the stops, depots and lines are ordinary ones.

**Not yet.** A line keeps the game's number, not its real `ref` (lines have
no label of their own yet); the return direction is the outbound one
reversed, not the real one across the street; GTFS calendars are not read
(the busiest service stands for a weekday), nor frequencies.txt, nor
weekend timetables; one representative pattern per route (branches and
short workings are dropped); stops keep no names; GTFS shapes and OSM ways
are not used to route the line, which takes the game's shortest path
between stops; ferries and cable cars are left out.

## Next

- Trolleybus wires: choosing which turns at a junction are wired (today
  every way between wired streets is), the time a trolleybus stands to put
  its poles up at a pole funnel, and masts or span wires holding the
  junction wires. Island stops and turning loops drawn as such (the
  platform, and the loop's track round the block, are not modelled yet:
  the stop stands on the road and the loop turns inside the junction);
  the player choosing a terminus layout, and crossovers only where track
  has been laid for them.
- Car trips through traffic instead of the stand-in. (Vehicles on their
  rounds, riders aboard and people waiting are saved: `transport.runs`.)
- Kerbside loading at the seller's end standing in the lane too; vehicles
  squeezing past a standing van by the oncoming lane on a street of one lane
  each way (today they wait, or change lanes where there is another the same
  way); a lorry that misses its delivery window going round the block or
  parking up nearby as a vehicle (today it waits off the network);
  delivery windows by zone kind or by street, and for vans.
- Coaches (#185): riders to and from the far town as people of their own
  (#212; today summed groups, "Lines beyond the map"), a coach line leaving by one edge and coming in
  by another or calling at towns on the way, and a terminal model of its
  own with a coach park, waiting hall and staff (today the bus
  interchange's canopy stands in, with no jobs).
- Rail, metro and ferries: the same lines, rounds, timetables, operators and
  riders, on their own guideways; stations with platforms as stop keys.
  Ferry lines (#215, "Ferry lines") run as people movers until boats are
  agents (#214) and piers are the ports' facilities (#213).
