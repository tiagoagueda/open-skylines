# Tunnels

Road and rail tunnels under land and water.
Everything is at true scale: a bore is as wide as what runs in it needs, a
portal stands where the road meets the ground. The pure model lives in
`Assets/OpenSkylines/Core/Underground` (tested by `TunnelDesignTests`, also
in `dotnet test DotNet/OpenSkylines.Pure.sln`); the road tool and the build
use it through `Simulation/Underground/UndergroundTunnels.cs`.

## Building one

Pick the fourth slope mode in the road tool (G, "tunnel where deep"). Where
the road runs at least its clear height, a 1 m roof and 2 m of ground below
the surface (or the river or sea bed), it is in a tunnel; shallower, it runs
in a cutting.

Each tunnel is a stretch of road of its own: the build puts a node at each
portal (where the road is exactly deep enough), so the tunnel's segments
carry `RoadTunnel` and the tunnel's limits, and the approaches are ordinary
open roads (elevated where high, in a cutting where low; built as
`ConstantSlopeElevated`). A portal closer than 8 m to a junction or an end
moves to it.

Under water the road dives: where its even grade would run through open
water (neither tunnel-deep under the bed nor bridge-high over the surface),
it drops from its start at 90 % of the steepest grade allowed (the tunnel
rules' 5 % for roads) to tunnel depth under the deepest of the bed, plus
1 m, runs level and climbs back to its end (`TunnelDive`, `TunnelDives`).
The bends are nodes, so each piece keeps an even grade; ramps too short to
reach the level meet in a vee. Only when no dive fits between the road's
ends and the water (the water reaches too close to an end) is the road
refused ("cannot run through water"); then lower its ends (Page Up and Page
Down) or start further back.

- **M** cycles the dig method: the one the ground suggests, cut and cover,
  tunnel boring machine, drill and blast, immersed tube.
- **Shift+M** cycles the bore layout: as the rules suggest, one bore, twin bores.
  The roads menu's bores row picks it too (#617).
- The hint gives length, ground, method, days, water table, metres under
  water, bores and their size, the safety works, the speed limit inside and
  the price.

## Bore sizes (`TunnelProfiles`)

The structure's figures (segment lining share, least lining and grouted gap
of a round bore, box walls and the twin box's central gallery, the
horseshoe's lining, and how high trolleybus and tram wires hang in a road
tunnel) are package data (issue #79): `core.transport/transport/tunnel-profiles.toml`,
which a mod may override figure by figure (docs/MODDING.md "Transport
types"). The allowances around the traffic are the ruleset's tunnel rules.

A round bore is the smallest circle around the traffic envelope (lanes and
edge strips, clear height and equipment space, jet fans when ventilated),
the walkways (1 m wide, 2.25 m headroom) and the deck, plus a segment lining
of 4 % of the diameter and a grouted gap. Boxes (cut and cover, immersed
tubes) and horseshoes (drill and blast) are the same envelope with walls.

| Tunnel | Inside | Real examples |
|---|---|---|
| Road, 1 lane, one way | 8.0 m | |
| Road, 1 lane each way, one bore | 10.8 m | 10-11 m two-lane road TBM tunnels |
| Road, 2+2 lanes | twin bores of 10.8 m, a diameter of soil between (0.5 in hard rock) | |
| Road, 3+3 lanes | twin bores of 13.9 m | 14-15 m three-lane bores |
| Metro, 1 track, third rail | 6.2 m | 5.5-6.3 m |
| Metro, 2 tracks | 9.6 m | 8.5-9.5 m |
| Main line, 2 tracks, overhead | 10.2 m | 9.5-11 m |
| High speed (300 km/h), 1 track | 9.4 m (55 m² free) | 8.5-9.5 m |

Rail: the kinematic envelope is the gauge plus 1.7 m wide (3.15 m standard,
3.38 m Iberian), as high as the kind's clearance, or its overhead clearance
less 0.4 m (rigid conductor rail) under wire. Fast lines get the free area
the air pushed by trains needs (`rail_free_area`, by design speed). A
railway laid in tunnel mode (any section on the rail network) is sized by
`TunnelProfiles.Rail` from its preset: kind, tracks, electrification and
gauge (the wider one of dual-gauge track), with `RailRules` giving spacing,
clearances and design speed. Its bore, dig volume, price and clash
envelopes all come from that profile, and the safety works follow the rail
rules (no jet fans, lay-bys or road speed limit). A gauge changer, which is
not a preset, is sized from its own tracks, wire and gauge. Bores hold one
or two tracks: a three- or four-track railway is sized as two. Road and
tram-track tunnels keep the road profile.

Twin bores: one per direction for roads with more than one lane each way,
two-way roads longer than `single_bore_two_way_max_length`, or when asked.
Double-track rail gets a bore per track beyond `rail_twin_bore_from` or
when asked. An immersed tube or cut-and-cover box is one box with a cell per
direction and a 1.5 m gallery between.

## Digging (`DigPlanner`)

| Method | Where | Notes |
|---|---|---|
| Cut and cover | dry land, floor no deeper than 25 m | closes the surface while it lasts |
| Tunnel boring machine | needs a diameter of ground above; one machine per bore | under open water, +25 % for face pressure; the shallow approaches (up to half the length) are dug as boxes |
| Drill and blast | rock only, half a diameter above; 25 m of rock under water | the approaches as boxes too |
| Immersed tube | needs open water on the route, 1.5 m of backfill over it on the bed, its floor no more than 30 m under the bed | elements cast in a basin (60 M€, 300 days), sunk into a dredged trench (6 m a day); the land approaches are cut and cover |

The cheapest feasible method is suggested.

## Construction takes time (`TunnelConstruction`)

The days below are the realistic ones: the game's construction speed
shortens them ([design/LAND.md](design/LAND.md) "Construction speed"), and
the phases keep their shares.

A tunnel is laid at once but built over the days its design gives (the
hint's days): the dig method's days in its ground (`DigRates`, metres a day
by method and dig class, slower below the water table) plus the fit-out, a
quarter of that again and at least 60 days. The works go in three phases:

| Phase | What happens |
|---|---|
| Setting up | the method's set-up days: a boring machine's launch shaft and assembly (120), blasting gear (20), a casting basin for tube elements (300); none for cut and cover |
| Digging | a boring machine bores from the start portal to the other; drill and blast attacks from both portals, a face at each; tube elements are sunk from the start shore; cut and cover digs its trench from the surface |
| Fitting out | lining, deck, lights, fans and the safety systems |

Until the works are done the tunnel carries nothing: its segments keep
their lanes but as roadworks (`LaneType.Construction`), so cars, buses,
trains and walkers route round it and the approaches end at the portals.
A cut and cover tunnel also closes the roads over it while it is dug: any
road within the box, its walls and 3 m of site either side, and at least
3 m above the tunnel's road (`TunnelConstruction.Over`). A tunnel being
built draws no power and pays no upkeep yet; its price is paid when it is
laid.

Each tunnel segment keeps when its works started and how many days they
take (`RoadTunnel.WorksStartMs`, `WorksDays`, saved in `core.tunnels` v4;
older saves' tunnels are open). `TunnelConstructionSystem` checks the
calendar every game second, opens the tunnels whose days are up, rebuilds
the lanes and posts "Tunnel open". `TunnelConstructionSystem.Closed` is the
set of segments a tunnel's works close; the lane network reads it through
`RoadWorksSystem.Closures`, with the works on ordinary roads (#152, see
"Construction and roadworks" in [ROADS.md](ROADS.md)). The scenario editor and
the instant-construction cheat build tunnels open.

The road tool's hint says a tunnel is closed until built (and, for cut and
cover, the roads over it while it is dug); the `tunnel` console command
lists the tunnels under construction with their phase, share done, days to
go and, while digging, how much is dug from which portal and how fast.

## Safety and equipment (`TunnelSafety`)

By the EU road tunnel directive and the rail TSI, adjustable per ruleset
(`tunnels` table, [RULESETS.md](RULESETS.md)):

- Lit inside from 100 m; a bright threshold zone at each road portal.
- Jet fans from 500 m, a pair every 120 m in each bore.
- Ventilation shafts every 3 km beyond 4 km, on land only; a long crossing
  under water gets a service bore alongside instead.
- Emergency exits every 500 m from 500 m: cross-passages between twin bores;
  stairs to the surface from a shallow single bore; an escape gallery from
  a deep one or under water.
- Emergency stations every 150 m; lay-bys every 1 km in two-way bores
  without a hard shoulder from 1.5 km.
- Two portals with control buildings.
- Limits: 5 % grade, 10 km for two-way traffic in one bore, 25 km overall.
- Speed limit inside: 80 km/h two-way, 100 km/h one-way; the tunnel stretch
  is signed down to it when built, the approaches keep the road's own.
- Traffic inside keeps to its lane and keeps further apart (#227): the
  driving and bus lanes of a tunnelled segment are solid-lined
  (`no_lane_changes`, `Lane.NoLaneChange`, so routes pick their lane before
  the portal), and cars, buses and bikes keep a time gap `headway` times the
  open road's (1.2 by default, `Lane.HeadwayFactor`, on top of the weather's).
  The lane network marks a segment as in a tunnel by its vertical mode
  (`NetworkInput.Segment.Tunnel`, `NetLane.Tunnel`); traffic lanes are
  derived from the roads, so nothing new is saved.

The Portugal ruleset follows Decreto-Lei 75/2006 (the directive in
Portuguese law): jet fans only from 1 km, the directive's threshold for
mechanical ventilation, and fit-out prices about 15 % lower.

Price is digging plus all of the above, paid by the road's owner (the
state for trunk roads and motorways). Each segment of a tunnelled road keeps
its share, by length, of the tunnel's yearly upkeep and electric load
(`RoadTunnel.UpkeepPerYearCents`, `LoadKw`, saved in `core.tunnels` v2);
the approaches pay none. The
upkeep goes into the monthly road upkeep (`RoadUpkeepSystem`, booked to the
road's owner). When a road is split (a junction, toll or crossing on it),
both pieces stay tunnelled and share the upkeep and load by length.

## Dangerous goods, fires and closures (#235)

`Core/Underground/TunnelHazards.cs` holds the pure rules (tested by
`TunnelHazardsTests`); `Simulation/Underground/TunnelOperationsSystem.cs`
runs them. A *tunnel* here is the tunnelled segments joined end to end
(`TunnelOperationsSystem.Tunnels`); its category, closures and fires hold on
all of them. Railway-only tunnels have none of this.

### Dangerous goods

Every road tunnel has a dangerous-goods category, after ADR 1.9.5
(`TunnelAdr`):

| Category | Keeps out |
|---|---|
| A | nothing |
| B | goods that may explode violently (code B: LPG, natural gas in tanks) |
| C | as B, and goods that may explode or release toxic gas (code C: many chemicals) |
| D | as C, and goods that may burn fiercely (code D: petrol, diesel, crude oil in tanks) |
| E | every dangerous good (code E too) |

Left to the rules (`auto`, the default), a tunnel's category follows the
ruleset's `tunnels` table: E under water (an immersed tube), D from 5 km, C
from 1 km, A shorter (`TunnelDangerousGoods.Suggested`). The traffic office
sets it per tunnel (`SetTunnelDangerousGoodsCommand`, `roads.traffic`; the
state's on its roads), on the tunnel's card (#617: click the road over it;
"Rules" or A to E) or from the console with `tunnel adr <letter>`.

A good's load carries its tunnel restriction code (ADR 8.6.4) in the goods
catalogue (`adr = "D"` in `goods.lua`, `GoodDef.Adr`): fuel and crude oil D,
chemicals C, natural gas B. A van or lorry carrying it has the code's vehicle
class bit on top of its own (`VehicleClasses.DangerousB` to `DangerousE`,
`DangerousGoodsClasses`); the lane network closes a tunnel's lanes to the
codes its category keeps out (`NetworkInput.Segment.DangerousGoods`, through
`Lane.ClosedTo`), so their routes go round, as under a lorry ban. Goods handed
on from a rail yard are known only by their cargo: gas counts as B, any
liquid as D (milk too). The class is saved with each vehicle's profile, so a
loaded game routes them the same.

### Fires

Once a calendar day each open road tunnel may catch fire, at most once,
with the chance of the traffic through it: its segments' mean traffic
(`NoiseSession.Average`, the counts the noise maps use) times the speed
limit gives vehicle-kilometres a day of light and heavy vehicles, at 1.5
fires a hundred million vehicle-km for cars and 8 for lorries and buses
(PIARC). A city tunnel of 1 km carrying 40 000 vehicles a day, a tenth of
them heavy, burns about once every three years, mostly a car. Rolls hash the world seed, the day and the tunnel
(`TunnelFires.Roll`), so a replay burns the same.

| Fire | What it does |
|---|---|
| Car | closes the tunnel for 2 hours |
| Lorry | closes it for 8 hours (clearing, cleaning, checks) |
| Major (3 % of lorry fires; 1 % in tunnels of category D or E, which keep fuel out) | damages 200 m of lining (400 m without jet fans, never more than the tunnel) and closes it for repairs: 30 days plus 0.2 a damaged metre, at 30 000 € a metre, paid at once by the road's owner (`repairs:tunnels` for the city's) |

A fire's closure is kept on the segments (`RoadTunnel.Fire`,
`ClosedUntilMs`) and closes their lanes through `RoadWorksSystem.Closures`;
`TunnelOperationsSystem` reopens the tunnel when its hours are up (checked
every game second) and posts "Tunnel open again". A major fire's repairs are
road works (`RoadWorksKind.TunnelFireRepair`). No fire breaks out in a tunnel
already closed or under works. `tunnel fire [car|lorry|major]` sets one off
(`StartTunnelFireCommand`, the scenario's or the console's, like a flood).

Tunnel fires are accidents of the traffic, like building fires, so they
happen whether or not natural disasters are on and are not in the disaster
registry ([design/DISASTERS.md](design/DISASTERS.md)); nobody is hurt in the
game's fires yet, and the fire brigade does not drive to them.

### Closing for works

Every equipped tunnel (lit, from 100 m) closes once a year
(`maintenance_interval_days`) for cleaning, equipment tests and an
inspection of its lining: a day a kilometre, at least one (the nights of a
real programme put together; `TunnelMaintenance`). A tunnel with two or more
lanes each way, or twin bores, keeps half its lanes open (phased road works,
as one bore at a time); a single bore closes. Each tunnel's first closure is
spread over the first year by its id, so a city's tunnels do not all close
at once; the day is kept on the segments (`RoadTunnel.NextMaintenanceDay`).
The works are road works (`RoadWorksKind.TunnelMaintenance`), closed and
saved like any; their price is in the tunnel's upkeep. The roads department
can also close a tunnel for works at once (`CloseTunnelForWorksCommand`,
`roads.build`; `tunnel close <days> [half]`). The tunnel's card (#617,
`UI/Inspect/RoadInspector.cs`) shows whether it is closed (after a fire, or
for works and the days left) and closes it for 1, 7, 30 or 90 days, or half
its lanes at a time where it can; a refusal is shown on the card.

Saved in `core.tunnels` v5 (category, fire and its end, next maintenance;
then the day last checked and the fires so far). `tunnel` lists each road
tunnel's category, closure and next maintenance, and the fires so far.

## Power

Open roads draw nothing; a tunnel draws all the time: lighting (the bright
threshold zones at the portals, day and night inside), jet fans and shaft
fans at their duty, drainage pumps and the safety systems. Each tunnelled
segment is a consumer of the power network (`TunnelPower`), fed from a
medium- or low-voltage line within 300 m of either end, or from the lines
the tunnel carries itself. In a shortage tunnels are shed after homes, shops
and traction, before water works. Without power a tunnel is dark: its lamps
go out, and `tunnel` counts it. The road tool's hint says how many kW a
tunnel will draw.

## Services: utility lines through the tunnel

Tunnels carry utility lines in cable troughs under the walkways and pipes in
the invert. In tunnel mode the roads menu row and `road services` choose a
preset; it adds lines to the road's own (`TunnelServicePresets`):

| Preset | Lines |
|---|---|
| road | only the road's own lines |
| own | low voltage and fibre: the tunnel's own supply and control network |
| utilities | medium and low voltage, fibre, a water main |
| energy | a 60 kV cable with 15 kV beside it, fibre, gas main, district heating |
| all | 60 kV and 15 kV, fibre, water, gas, district heating |

The lines are the road's utility modules, so they join the networks at the
road's ends like any other road's, and a tunnel with `own` or `utilities`
powers itself once its lines reach the grid. Every network flows through
them: power, water, gas, district heating, fibre, telephone and cable TV
each join their own network at the portals, so a gate, plant or exchange
on one side of a hill serves the streets on the other.

Inside the bore a line is *enclosed*: it carries its network end to end but
nothing on the surface can tap it. Homes on a hill over the tunnel take no
service connection, no plant draws power from a cable in the bore, and only
the open approaches of a tunnelled road serve the buildings beside them
(`UtilitySystem`, each 20 m piece of a road's lines is checked against the
ground above it, and marked `Edge.Enclosed`). Utility galleries share the
model: a line routed through a gallery is enclosed except where the gallery
opens to the street.

Sewers and storm drains under a tunnelled road are not yet enclosed: the
drainage network still lets buildings over the bore connect to them.

## Saving and showing

Each tunnelled segment keeps `RoadTunnel` (method and layout), saved in the
`core.tunnels` section; v3 adds `Stretch`, set on segments split from their
approaches (the whole segment is in the tunnel). Older saves keep their
roads as built, one segment from approach to approach, its tunnel part found
from the ground above it. `UndergroundTunnels.IsInTunnel(em, segment)` says
whether a segment's lanes run in a tunnel (a tunnelled segment with its
`RoadTunnel`: the stretch, or in older saves the whole segment); the
presenter draws a stretch's portals at its ends unless another tunnelled
segment goes on from there (`PortalAtEnd`). The underground index holds one envelope per bore,
so the underground view draws twin bores side by side and clash checks see
both. `TunnelPresenter` draws portals (headwall, wing walls, a dark mouth
per bore) and the strip of lights in each bore's crown.

### Safety works along the tunnel (#226)

`TunnelWorks` (Core) places what `TunnelSafety` counts along each tunnel
run: cross-passages and stair shafts evenly between the portals (never more
than the exit spacing apart), ventilation shafts likewise but moved to the
nearest dry ground when their spot is under open water, lay-bys in pairs,
one each side. Each stretch is equipped on its own, from the road and the
ground (`UndergroundTunnels.Works`), so nothing new is saved.

| Works | Below ground | On the surface |
|---|---|---|
| Ventilation shaft | 8 m shaft from the crown up | fan house 16 x 12 m, 7 m high, louvres and an exhaust stack |
| Stair shaft (single bore) | 6 m shaft beside the bore, 2 m out, with an adit to it | exit house 7 x 7 m with a door |
| Cross-passage (twin bores) | 3 m wide passage from wall to wall; none in a box, whose cells share a wall | - |
| Lay-by | 40 m niche, 3.5 m deep, beside the bore | - |

`TunnelPresenter` draws the shafts, houses and passages; the underground
index holds their envelopes (source `55 tunnel works`, owner the segment,
detail `TunnelWorks.Detail` plus the kind), so the underground view shows
and names them and basements, car parks and new tunnels are checked
against them.

## Wires and shared tunnels (#34)

A road tunnel for trolleybuses or trams has no masts: the wires hang from
brackets on the roof, lower than in the street (4.7 m for trolleybus wires,
4.5 m for tram contact wire, as in underpasses), with 0.4 m for hangers and
insulators above them; the bore's clear height grows to fit
(`TunnelProfiles.WiredClearance`, read by `UndergroundTunnels.NeedsOf`).
Railway catenary in a tunnel hangs from roof brackets too, lowered by the
rules' `overhead_reduction`.

A tunnel stretch can carry a second cell beside its own (`structure add
<preset> right|left`): a railway beside a road, each joining its own network
at its portals. The cell is a tunnel segment of its own, opened when the
tunnel is; it pays three quarters of digging its own bore and none of the
fit-out, upkeep or power, which stay the tunnel's. See "Bridges and tunnels
carrying more than one kind of transport" in [ROADS.md](ROADS.md).

## Underground stations

A station box can be dug round a railway tunnel 9 to 60 m down, with stair
heads to the streets (issue #203): see "Underground stations" in
[TRANSIT.md](TRANSIT.md). Its envelope (kind `Station`) keeps other works
out; the running tunnels it was built round are its own, and so is a
railway tunnel laid later that runs through the box at its rails' level
between the platforms (`UndergroundStations.RunsThrough`, #16: "A metro
underground" in TRANSIT.md). The underground view draws the box open with
its platforms and the trains below ground.

## Open

- The lane rules and longer gaps go by the segment's vertical mode, which
  since stretches are split (#224) is the tunnel's alone for new roads; a road
  laid in tunnel mode that never goes deep enough still counts.
  `UndergroundTunnels.IsInTunnel` is the exact test.
- Roads from saves before #224 are not split: their limits still cover the
  whole tunnelled segment until rebuilt.
- A dive under water follows the deepest of the bed along the whole level
  part; it does not yet follow the bed's shape, and the crossings decided
  before the dive (a road crossed under the water) see the undived grade.
- Dangerous goods, fires and closures (#235): a tunnel counts as under water
  for its category only when it is an immersed tube; the card does not
  reopen a tunnel before its works end;
  fires hurt nobody and call no fire engines, and are not drawn (no smoke);
  half-open works close half the lanes each way rather than one bore with
  traffic both ways in the other; rail tunnels have no fires or maintenance
  closures.
- Construction (#225) is not yet drawn: a tunnel being built looks finished
  (portals, lights) apart from its roadworks lanes, and the cut and cover
  trench is not dug out of the ground. Buildings over a cut and cover trench
  stay; the land approaches of an immersed tube do not close the surface.
  Progress is per tunnel by time; split pieces of one tunnel each show the
  whole tunnel's.
- A shared tunnel's cells are sized, drawn and checked for clashes as two
  bores side by side, not one wider box with a dividing wall; the cell
  added is not checked against what is already underground; there are no
  double-deck tunnels; tunnel depth (`TunnelFrom`) does not yet count the
  wires' extra height.
- The safety works are placed on built tunnels only: a planned road's
  clash check sees its bores, not yet its shafts. An escape gallery and
  emergency stations are priced but not drawn; a tunnel split into
  stretches at a junction is equipped stretch by stretch.
