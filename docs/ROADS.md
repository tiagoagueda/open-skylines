# Roads and lanes

How roads are built, what a road's cross-section is, and the lane network
that traffic and pathfinding read. The design is in
[design/NETWORKS.md](design/NETWORKS.md); this file says how the code does it.

The lane, turn and junction-geometry model is ported from
[A/B Street](https://github.com/a-b-street/abstreet) and
[osm2streets](https://github.com/a-b-street/osm2streets) (Apache-2.0, see
`Assets/ThirdParty/ABStreet/NOTICE.txt`). Each ported file says what it came
from and what changed.

## Layers

```
Road graph (ECS)      RoadNode, RoadSegment, NodeSegment          Core/Roads, Simulation/Roads/RoadNetworkEditor
  + cross-section     RoadCrossSectionInfo, SegmentLane,          Core/Roads/SegmentCrossSection.cs
                      SegmentUndergroundModule (utilities read it)
  + junction shape    JunctionOutline, segment trims              Core/Roads/Lanes/IntersectionGeometry.cs
        |
        |  rebuilt whenever RoadNetwork.Version changes (LaneNetworkSystem, start of the tick)
        v
Lane network          LaneNetwork: lanes, turns, conflicts,       Core/Roads/Lanes/LaneNetwork*.cs
                      movements, junction control, signal stages
        |
        v
Traffic, pathfinding  read only; never change roads or lanes
```

The lane network is plain C#: `LaneNetworkBuilder.Build(NetworkInput)` takes
lists of segments and nodes, so it is built and tested without ECS. The ECS
side only reads the road entities into a `NetworkInput`
(`LaneNetworkSystem.ReadInput`).

## Cross-sections

A road is a list of strips from its left edge to its right edge, looking from
the segment's Start to its End, as in osm2streets: `LaneSpec` (type, direction,
width in metres, surface, turn markings). The centre line is the middle of the
total width. Utility lines (`UndergroundModule`, owned by the utilities code)
sit on the same axis, positive to the right, with a depth.

| Lane type | For |
| --- | --- |
| Driving | General traffic: cars, vans, lorries, buses, bikes |
| Parking | Kerbside parking |
| Sidewalk | People walking, both ways |
| Shoulder | Paved edge; walkable |
| Biking | Cycle lane |
| Bus | Buses and taxis |
| SharedLeftTurn | Middle turning lane |
| Construction | Closed for works |
| Buffer, Median, Planting | Kerbs, raised medians, tree verges |
| LightRail | Tram track in the road |

Surfaces: asphalt, concrete, setts, calçada, gravel, dirt, pavers, grass.
`SurfaceInfo.Of` gives speed factor, dry and wet grip, noise, wear, build and
upkeep cost per square metre.

Carriageways, shoulders and other low strips are drawn in their surface's
colour: asphalt dark grey, concrete (and pavers) a pale cool grey, lighter
than the warm pavement grey behind the kerbs, setts (and
calçada) a warm grey-brown, gravel and dirt in their tones, grass and ballast
as before (`RoadMeshBuilder.SurfaceSubMesh`, one submesh and material each).
Raised strips behind kerbs (sidewalks, verges, medians) stay pavement grey. A
junction's plate takes the best-made surface of the roads meeting there
(asphalt, then concrete, setts, gravel, dirt), so a gravel lane joining an
asphalt road meets an asphalt junction; where only gravel roads meet, it is
gravel. Snow whitens a carriageway in its own surface's colour (see
[SKY.md](SKY.md), "Snow on the roads"). The developer switch `-ossurfacedemo`
(with `-osdemo`) lays a street of each surface with its own junction plate,
to look at them in a player build; they have not yet been checked by eye
there (issue #589).

**Presets** (`RoadPresets`) are written for right-hand traffic and mirrored for
left-hand traffic (`CrossSection.Mirrored`, strip order reversed). Built in:
local street (12 m, the original road), local street with parking, one-way
street, collector, avenue, rural road, country lane, motorway, pedestrian
street, narrow street (9 m, setts, 30 km/h), serviced street (local street
with water, sewer, storm drain, low voltage and fibre under it), wide street
(2+2 with parking), tram street (collector with tram tracks and catenary),
trolleybus avenue (bus lanes and overhead wires), trunk road (90 km/h, wide
shoulders), expressway (dual, 100 km/h), gravel road, unpaved track,
cycle track (3 m, two ways) and footpath (2.4 m, gravel).
They are data in the package `core.roads` (`roads/presets.toml`), loaded with
every package's presets when a game starts (`RoadPresetLoader`); the same
presets stay built in (`RoadPresets.BuiltIn`) for tests and an empty content
folder. Mods add or replace presets the same way: the format is in
[MODDING.md](MODDING.md), "Road and rail presets". To lay several roads,
tracks, lines and rows of trees side by side along one path, see the parallel
tool in [PARALLEL.md](PARALLEL.md).

Road classes, from smallest: footway, local, collector, arterial, rural,
trunk, motorway. A ruleset road class names one with `game_class` (`trunk` for
national roads). In normal play the state builds trunk roads and motorways;
the municipality builds the rest (ownership is not enforced yet).

**Composing** (`CrossSectionEdits`): every edit returns a new cross-section.
Whole-road edits: `WithSidewalks`, `WithParking`, `WithBikeLanes`,
`WithMedian`, `Narrow`, `SetSurface(type, surface)`, `WithSpeedLimit`,
`WithModule(kind, on, rating)`. Single-lane edits, as A/B Street's lane
editor: `AddLane`, `RemoveLane`, `SetLaneType` (the new kind's usual width,
a surface that suits it, a direction only when it runs one way),
`SetDirection`, `SetWidth`, `SetSurface(index, surface)`, `SetTurns`,
`ToggleTurn`, `InsertLane(index, type)` (usual width, running with the
traffic beside it), `MoveLane(index, by)` and `Tidy()` (takes down wires with
nothing under them, pulls utility lines back inside a narrowed road). Also `WithBusLanes(side, on)`
(converts the kerbmost general lane when there are two or more that way,
else adds one), `WithSidewalkWidth(m)`, `WithTramTracks(on)` (setts track in
the middle, catenary added) and `WithOverhead(wires, on)`.

**Lane editor** (issue #159, `UI/Hud/LaneEditorHud.cs`): the lane
pictogram in the roads menu's street row opens a panel with the chosen road
(`RoadTool.Section`) as a lane strip, every strip left to right looking the
way the road is drawn, as wide as it is, with its pictogram, direction arrow
and width. Click a strip to retype it, turn it round, narrow or widen it
(0.25 m steps, from the type's minimum to three times its usual width), repave
it, mark its turns, move it, add a strip like it beside it or remove it. What
is offered for each type is `LaneStripChoices` (Core, plain .NET; roadworks
and railway track are not offered). Every change goes through
`CrossSectionEdits`, is tidied, and is taken only when the road stays valid.
Like the rest of the roads menu it edits the road the tool builds: new roads
get it, and the upgrade tool (U) rebuilds a built road with it through
`SetCrossSectionCommand`, so the permission (`roads.build`, the state's office
for state roads), the price of what grows and phased roadworks apply as for
any rebuild. The panel's pick button, or Ctrl+click with the upgrade tool,
takes a built road's lanes to start from (`RoadTool.PickingLanes`,
`RoadTool.LanesPicked`); another button goes back to the preset. For later
tools: `LaneEditorHud.RegisterSection` adds a block under the selected
strip's rows (it gets the road, the selected strip and an `Edit` that
applies a change the same way), and `LaneStrip.Build` draws any road's lanes
(a junction's arms, for the lane connector and turn bans).

**Supplements** (`RoadSupplements`) are the named extras the HUD and console
toggle on any road: under the road water main (150 mm), gas main (110 mm),
fibre, low voltage (400 V), medium voltage (15 kV), sewer (300 mm), storm drain
(400 mm) and district heating (200 mm), at their own depth and offset; on it
kerb parking, cycle lanes, bus lanes, wide (4.5 m) or narrow (1.5 m)
pavements, trees, tram tracks and trolleybus wires. `RoadSupplements.Apply`,
`Toggle`, `Has`, `Of(section)`.

**Kerbside parking** (`CrossSection.Kerb`, `KerbParking` in Core/Transport)
applies to every parking strip of a road: bays parallel (2.2 m strip, 5.5 m
per car), angled at 45° (4.8 m strip, 3.5 m per car) or perpendicular (5 m
strip, 2.5 m per car), and bays reserved per 100 m of kerb for disabled
drivers (longer or wider bays), charging, loading (10 m parallel), taxis,
police and ambulances. Reserved bays come first along each kerb (at least one
when set; the least needed dropped first on a short kerb), general bays after;
private cars only use general bays. `KerbParkingChoices` is the HUD and
console's API. Cars parked at the kerb and in surface car parks are drawn
as the catalog's car models (the traffic's, `TrafficPresenter.ModelsFor`),
one picked for each bay of each place so it keeps its look; a box stands in
while none is loaded (`TransportView`).

**Chargers** at charging bays (`ChargerKind`, `Chargers`): AC 7.4 kW (stays
up to 12 h), AC 22 kW (4 h; cars draw 11 kW), DC 50 kW (1 h) and DC 150 kW
(30 min), giving about 40, 60, 280 and 670 km of range an hour at 0.18 kWh/km.
Each road's chargers are one power consumer on the road's own low-voltage
cable (DC 150 kW needs medium voltage), drawing their average load, shed first;
without the cable they have no power (`UtilityStatus.Chargers`,
`ChargerPower`). While cars are simulated, the load is what the plugged-in
cars draw now (`ChargingGrid`, refreshed at every solve); otherwise each
charger's average over a day.

### Electric cars

Electric cars (`EvFleet`, `EvCar`, `EvBattery` in Core/Transport) keep their
battery from one trip to the next, in whole watt-hours so every machine gets
the same result. A car is drawn from the vehicle packs' battery cars (usable
capacity and Wh/km from `primary_per_km` and `primary_range_km`; the base
estate is 75.6 kWh at 180 Wh/km, 420 km). The share of private cars that are
electric, and of those with a wallbox at home or a charger at work, come from
the ruleset (`ev_share`, `home_charger_share`, `work_charger_share`).

- **Driving** drains the battery by the route's length (`ParkingTraffic`).
  Before a trip the driver checks the charge left after it (the crow-fly
  distance times 1.3): under 50 % they plug in at a free, powered kerb charger
  within 400 m of where they go instead of an ordinary bay; under 20 % they
  walk up to 1 km from one. When nothing is free they park as usual and the
  miss is counted (`EvStats.NoFreeCharger`, unmet demand).
- **Too far for the battery**: the car stops at a charger on the way (within
  reach of where it is, the one that adds least to the trip, DC preferred),
  charges and carries on. With no charger in reach it drives anyway and runs
  flat where the battery ends; a recovery truck takes it away after 90 minutes
  and it comes back with 30 %.
- **Dwell by charger**: a car at its destination stays for the errand, a stop
  on the way until 80 % on DC or 90 % on AC (plus 5 minutes), never longer
  than the bay allows (12 h, 4 h, 1 h, 30 min). AC charges at the car's draw
  (7.4 or 11 kW) to full; DC at 50 or 120 kW to 80 %, half that to 90 %, a
  quarter above.
- **Home and work**: a car with a wallbox charges at 7.4 kW to 90 % for the
  time it stood idle (at least 30 minutes); one with a charger at work charges
  the same way during stays of 3 hours or more. In a city with no kerb chargers
  at all, cars without a wallbox charge outside it after 8 hours idle.
- **Fees and load**: kerb charging is paid per kWh (`charging_fee_per_kwh` on
  AC, `fast_charging_fee_per_kwh` on DC) into `fee:charging`, not per hour.
  While plugged in a car adds its draw to its parking lane's load
  (`ChargingGrid`), which the next power solve puts on the road's cable. A
  charger that loses power gives nothing to the cars plugged in.

Households do not drive in traffic yet: the car trips are the stand-in random
trips (`traffic trips`), a share of them electric, and the fleet is as large
as the most electric cars out at once. When households drive, each one's car
becomes an `EvCar` and the same rules apply. `parking ev` shows the figures.
Electric cars are drawn as battery-car models. The fleet, every battery's
charge and the cars on charge are saved with the traffic (`traffic.agents`).

**Overhead wires** (`CrossSection.Overhead`, flags): trolleybus wires over
driving or bus lanes, tram catenary over tram track. They are saved with the
road and survive mirroring and reversing. Trams and trolleybuses do not run yet.
`OverheadWirePresenter` draws them: a pair of masts on the pavements about
every 30 m with a span wire across at 7 m (the `core.europe-catenary` span pole, or plain boxes without the pack; a street with one trolleybus wire pair only, one way, hangs it from bracket poles at that kerb instead, #436), a tram contact wire over each
tram track at 6 m, zigzagging 0.2 m either side of the track's centre from
mast to mast so it wears the pantograph's carbon strip evenly, and twin trolleybus wires 0.6 m apart over the kerbside
lane each way at 5.8 m. The wires sag between masts (`OverheadSpans`, the
same rule as power lines), and where the street rises under a span so the
wire would come nearer than 5.5 m to the carriageway, another mast pair goes
up where it comes closest. Power lines follow the same rule with their own
clearance by voltage (5.5 m low, 6 m medium, 7 m from 60 kV) and sag
(slacker at low voltage), poles added where a span would cross a rise too
low; the placement preview shows the poles and sag the line will have.
**Noise walls** (`CrossSection.NoiseWalls`: left, right or both edges;
`NoiseWallHeight`, 1 to 8 m, 3 m by default): absorbent panels on posts just
outside the outermost strip, so the road keeps its width; the **Noise walls**
supplement (both edges) or `road walls on`. They survive mirroring and
reversing (left and right swap), are saved with the road (`core.junctions`
version 4), and screen the traffic noise behind them (see "Noise walls and
the ground" in [design/LAYERS.md](design/LAYERS.md)).
**Commands**: `BuildRoadCommand(curve, section)` builds with a cross-section
(null for the default preset); `SetCrossSectionCommand(point, section)` changes
the road nearest a point in place. A wider road grades more ground through
layer 1, at terraforming prices. Splits copy the cross-section, utility lines
included, to both pieces; bulldozing removes them with the segment.

## Starter streets

The plain town streets (local street, local street with parking, one-way
street, narrow street) come with a **water main** (150 mm) and a **400 V
cable** under them when picked in the roads menu (issue #638), so the first
block works without laying networks street by street. The tool starts that
way too. It is data: a preset's `starter` key (`core.roads`, [MODDING.md](MODDING.md)),
so a region with other habits ships its presets with another list or none.

- **The presets themselves stay bare** (`RoadPresets.Get`): saved roads,
  imported OpenStreetMap streets, the console's and tests' roads and other
  tools that name a preset (parallel strands, plugins) gain nothing. Only
  `RoadPresets.WithStarterLines`, which the road tool calls
  (`RoadTool.WithStarterLines`), adds the lines.
- **Bare streets:** the plug switch in the underground row takes them off the
  chosen road and keeps them off the streets picked later (this machine's
  setting, `BareStreets`). Each line's own toggle beside it still works.
- **Left out** when a scenario still locks that utility, and when the ruleset
  gives its distribution layer to another level of government (issue #818:
  the city could not remove a road with such a line under it). The tool
  decides when the preset is picked; pick it again after an unlock.
- **Cost:** the lines are priced and kept like any supplement
  (`BuildRoadCommand`; about €600 a metre more at the default prices), and
  the preview shows it. The upgrade tool (U) rebuilds a road with the whole
  chosen cross-section, so with a starter street chosen it lays them too.

Neither water nor low voltage depends on the year (only telecom does).
Not yet: a lock lifted while the road tool is open changes the chosen road
only when it is picked again.

## Roads near capacity

While the road tool is open, in any of its modes, roads close to capacity at
their busiest hour are marked, orange near it and red over it, and pointing at
one suggests what to upgrade it to (issue #729; how it is judged:
[design/TRAFFIC.md](design/TRAFFIC.md), "Roads near capacity"). A road's card
shows its traffic hour by hour and its rush hours (issue #731, same file,
"Traffic by hour of the day").

## Speed zones

The speed zone tool (roads menu, the gauge; issue #734) paints a speed
limit over an area: hold the left button, and every street the round brush
takes is signed at the limit (`SetSpeedZoneCommand`, `roads.traffic`). The
brush takes a street whose middle is inside the ring, or the one under the
pointer (`SpeedZones.Covers`); the whole stretch between its junctions
changes. The limit starts at 30 km/h (20 mph with imperial units) and steps
like the road panel's (`RoadSpeedSteps`); **back to usual** paints each
street back to its preset's limit under the ruleset. `[` and `]` size the
brush (16 to 500 m). The streets it would change are drawn under the ring.

It changes the municipality's streets only: the state's roads, motorways,
footways, tracks and a landmark's own deck keep their limits (god mode
signs a state road with the upgrade tool). It is free, with no roadworks:
only the signed limit changes (`RoadNetworkEditor.SetSpeedLimits`), which
is saved with the road as before. A `speed_limit` policy
([POLITICS.md](POLITICS.md)) still lowers what traffic keeps to where it
holds. A road later built from a preset takes the preset's limit.

**Signs** are placed on their own, from the roads as they are
(`JunctionFurniturePresenter`): at a junction, a road whose limit none of
the other roads there has is signed for the traffic turning into it
(`SpeedZones.NeedsSign`), so a zone is signed where it is entered and left
and not at the junctions inside it. This holds for every limit change,
painted or not. Which sign is drawn follows the sign style of the player's units
(`SpeedSignStyles`): in km/h the Vienna Convention's red ring, from 10 to 130 in
steps of 10, and in mph the United States' white rectangle reading SPEED LIMIT,
from 5 to 80 in steps of 5. Entering a lower zone of 20, 30, 40 or 50 km/h from
roads that all have a higher limit is signed with a zone plate ("ZONE 30": the
ring over the word) instead of the ring; the US style has no plates. Models are
in `core.europe-signs`, made by `Tools/assets/europe_signs.py`. A limit with no
whole number in the style's units (45 km/h, or 50 km/h read in mph) has no sign.
A region's pack adds a style with `SpeedSignStyles.Register`: its units, the
model prefix, the limits it has signs for and optionally its zone plates.

Not yet: the signs of other regions' packs (only the two styles above), the end
of a zone sign, traffic calming, and a zone that streets built later inside it
join.

## Heights and slopes

Every road keeps a vertical mode (`RoadSegment.Vertical`, saved since
`core.roads` version 3), picked in the road tool with the three pictograms in
the roads menu on the toolbar (its third row) or the G key, or with `road slope`:

| Mode | Profile | Ground |
| --- | --- | --- |
| Follow the terrain (default) | Smoothed ground, never steeper than the class's grade limit, bent onto the junction heights (`RoadGrading.Profile`) | Graded to the profile through layer 1 |
| Constant slope, adapt the terrain | One even grade from junction to junction (`RoadGrading.ConstantProfile`) | Cut and filled to it through layer 1, 1:1.5 side slopes |
| Constant slope, elevated where high | The same even grade | Where the road is 6 m or more above the ground (`RoadEngineering.ViaductFrom`) it is on a viaduct and the ground under it is only cut, never filled; lower down it is graded as above |

All earthworks are priced like terraforming (free in the scenario editor).
"Through layer 1" also means through the detail layer at 2 m (issue #129,
`Terraformer.GradeRoadBed`): layer 1 holds the coarse outline, the detail the
cuttings and embankments starting at the kerb; see "The detail layer" in
[MAPS.md](MAPS.md).
Bridges are paid as `construction:roads` (see "Bridges" below). Elevated
roads may cross water; other roads may not.

**Retaining walls instead of slopes** (issue #571): the brick-wall switch
beside the slope pictograms (or `road walls on`) builds new roads with their
cuttings and embankments held by retaining walls at the kerb, so the road
takes only its own width: the ground is graded flat to the kerb and left as
it is beyond (a step up to 10 m; a higher one keeps its slope), and a wall
goes along each side where the step is 30 cm or more, priced by its height
and the ground under it (`Waterworks.PlanRoadWalls`) and paid with the
road's structures; they are the city's to keep (waterworks upkeep). Not on
the parts on structures or in tunnels. See "Walls, quays and canals" in
[MAPS.md](MAPS.md). A walled road keeps its walls: split by a junction,
each piece takes the walls along it; widened, it gets new walls at its new
kerbs; removed or bulldozed, its walls come down with it, refunded or
charged by the same rules as the road.

**Road ends in the air.** With a constant slope, a new road end that does not
join an existing road stands `RoadTool.Elevation` metres above the ground
([ and ] in the road tool, Shift for 5 m; the height row of the
roads menu; `road height`), 0 to 120 m. Elevated roads are drawn in pieces
from node to node, so this is how a bridge starts high over flat ground or
water. Where elevated roads meet in the air the junction is drawn as a deck.

**Limits** come from the ruleset's road classes (see
[RULESETS.md](RULESETS.md)): a class with `game_class = "local"` (or
`arterial`, `rural`, `motorway`...) gives roads of that kind their `max_grade`
and `min_clearance`; collectors and footways not named take the local
street's. Without a ruleset the limits are 10 % and 4.5 m. A constant slope
steeper than its limit is refused; following the terrain caps the profile at
it instead.

**Curves** (`RoadCurves`): each class has a design speed and a least curve
radius (`min_curve_radius`, or R = V² / (127 (e + f)) without one: about 55 m
at 40 km/h, 130 m at 60, 700 m at 120). A road signed slower than its class's
design speed is held to its own limit's radius. Rural roads, trunk roads and
motorways (classes not `urban`) may not curve tighter: the road tool refuses
with the radius drawn and the least allowed. Urban streets may, so street
corners stay possible: the tool shows the advised speed, and cars and buses
keep to it on that segment (`NetLane.CurveSpeed`, never under 15 km/h).
Junction turns and roundabout rings are never refused; traffic keeps to the
advised speed on a ring as on any tight curve.

**Speed limits.** A road preset signed at its kind's usual limit takes its
ruleset class's `speed_limit` (`RoadSpeedRules`). The speed row of the roads
menu lowers or raises the chosen road's limit by 10 km/h (10 to 130) or 5 mph
(5 to 80), per the units setting (`RoadSpeedSteps`); it shows the limit, the
class default (click it to go back to it) and, read-only, the lower limit
lorries and buses keep to on that kind of road (`heavy_speed_limit`), or "–".
Like `road speed <km/h>` it changes the chosen cross-section: new roads are
built with it, and the upgrade tool (U) signs a built road at it through
`SetCrossSectionCommand` (the whole chosen cross-section, so pick the road's
own preset first). Changing a state road's limit needs the state's office.

**Crossings.** Where a new road crosses an existing one, it passes over it on
a viaduct that clears the lower road's `min_clearance` plus the deck, or under
a viaduct that clears its own; otherwise roads at the same height (within
1.5 m for a constant slope) meet at a junction at the existing road's height,
and anything else is refused. On a viaduct only a road carried on
structures too (elevated where high) joins it, level with it there: a
junction in the air (#164).

**Junctions and ramps on viaducts** (issue #164, `ViaductRamps` in
Core/Roads/Bridges). A road may end on a viaduct, or cross one at its
height while elevated itself; the viaduct is split there and keeps its spans
on both pieces. A road with an end on a road 6 m or more above the ground
(`BridgeRules.ViaductFrom`) is a ramp: whatever slope mode it was drawn
with, it is built as "constant slope, elevated where high", its free end on
the ground, so it comes down at an even grade on structures and then on an
embankment, never as earth piled under the deck (the road tool says so).
A ramp steeper than its class allows is refused, and the road tool says how
long it must be (its rise over the grade limit). Where a bridge ends in the
air, at a junction or a dead end, it stands on a pier rather than an
abutment wall (`RoadMeshBuilder.AddBridges`); the junction is a deck at the
node's height. Slip ramps are ordinary one-way roads joined this way: the
junction's corners are worked out like any other's.

`RoadNetworkEditor.Plan` works all this out without changing anything: the
profile with its viaduct parts, the grade against the limit, the earthworks
and viaduct estimate, the crossings and why a road would be refused. The road
tool draws the plan (viaducts and piers in violet, refused roads in red) and
shows its grade and price; `BuildRoad` refuses any road whose plan is not
valid, so the preview and the build always agree.

## Bridges

Elevated roads are carried on bridges designed from the road's profile by
`BridgeDesigner` (Core/Roads/Bridges, plain .NET, tested without Unity):

1. **Where.** A stretch is on structures where the road is 6 m or more above
   the ground (`BridgeRules.ViaductFrom`), over water, or over something it
   passes over; each bridge runs one profile step further at both ends, onto
   its abutments.
2. **What it passes over** (`BridgeObstacle`): water, from the map, with its
   highest tide where the sea comes in; roads it crosses above (they keep their
   class's `min_clearance`, no pier on them); buildings, public services,
   car parks, depots, stations and utility works under the deck (their roof
   plus 2.5 m, `building_clearance`, no pier on them). Water is classed by the width crossed
   (`BridgeRules.Navigation`): under 25 m no boats, spanned without a pier in it
   and 1 m of freeboard; 25 m and wider keeps a **navigation channel** free of
   piers over its deepest part with headroom above the water: 5 m (canals,
   small rivers), 9.1 m from 80 m (barges), 25 m from 300 m (coasters), 45 m
   from 1 km (ships). Piers may stand in water outside the channel, each with
   a foundation in the bed (EUR 900,000).
3. **Piers.** Zones no pier may stand in (with a 2 m margin) become single
   spans; the free stretches between them get evenly spaced piers, 30 m apart
   low down and up to 70 m apart for tall piers. Spans under 12 m are folded
   into their neighbours.
4. **Type per span** (`BridgeType`), the cheapest that does it: viaduct (beams,
   up to 50 m), girder (haunched box girder, up to 260 m), arch (up to 550 m,
   only where the valley has room for the arch under the deck), cable-stayed
   (up to 1,100 m), suspension (up to 2,000 m). Longer gaps are refused.
5. **Chosen type** (`BridgeStyle`: the B key, the bridge row of the roads
   menu, `road bridge`). Viaduct and girder apply to every span. Arch,
   cable-stayed and suspension make one main span per bridge: an arch springs
   from where the ground lies a sixth of its span under the deck (a tied arch
   over the deck where there is no room under it); cable-stayed and
   suspension take in neighbouring spans up to their preferred main span
   (300 m, 600 m). A type that cannot span the gap is refused, with by how much.
6. **Clearance.** The deck's underside (1.5 m for a viaduct; girders span/40
   at mid-span and span/20 over their piers; 2.5 m cable-stayed; span/120,
   3 to 8 m, suspension) must clear every obstacle; the plan says what it is
   too low over and how much higher the road must be.
7. **Price** per span: deck area times the type's price per square metre
   (EUR 2,500 viaduct, 3,800 girder, 5,500 arch, 7,000 cable-stayed, 9,500
   suspension; longer spans of the last four up to half as much again), plus
   EUR 60 per square metre for each metre of pier height, plus water
   foundations. Free in the scenario editor.

The spans are kept on the segment (`RoadBridgeSpan`, curve parameters, saved
since `core.roads` version 4), so piers stay put: splitting a road maps them
onto both pieces, widening a road prices the extra deck on the same spans,
and a new road may not pass under a bridge where one of its piers stands
(`RoadPlan.Problem.Pier`). Elevated roads saved before version 4 get their
bridges designed afresh when drawn.

Drawn at true scale (`RoadMeshBuilder.AddBridges`): piers (two columns and a
cap beam under decks wider than 18 m), abutments, haunched girders, deck
arches with columns, tied arches with hangers and wind bracing, cable-stayed
pylons with fans of stays on both sides, suspension towers with main cables
sagging a tenth of the span, hangers every 10 m and back stays to anchorages.
The road tool's preview draws the same structures.

Rulesets can change all of it in a `bridges` table (see [RULESETS.md](RULESETS.md)).

### Movable bridges

**Drawn and set** (#564): while a road-built movable span is not shut
(opening, open, closing), its stretch of the road deck is left out of the
road mesh (`RoadMeshBuilder.DeckGaps`), so only the moving leaves, swing span
or lift span drawn by `MovableBridgePresenter` show there. A click on a
movable bridge opens its panel (`MovableBridgeInspector`): where it is in its
cycle, its openings and the traffic stopped, and its opening rules: on a
boat's request or only at its timetable, whether a waiting train and an
emergency vehicle hold an opening back, and for how long at most (1, 2, 5 or
10 minutes; 5 by default). Each change sends `SetMovableBridgeRulesCommand`;
bans and timetables stay with the console. "Open now" (#617) sends
`OpenMovableBridgeCommand`: one opening, once the span is clear and the rules
allow; while it is asked for, the card says so.

Bridges that open for boats (#39), as along the Chicago River. Three more
types the bridge tool builds (`BridgeStyle` and `BridgeType` `Bascule`,
`Swing`, `VerticalLift`, after the fixed ones so older saves keep their
numbers; B key, `road bridge bascule|swing|lift`):

- **Bascule:** two leaves meeting in the middle, tipping up on counterweights;
  up to 100 m (main span 60 m), EUR 12,000 a square metre.
- **Swing:** the span turns on its pier to lie along the channel; up to 160 m,
  EUR 10,000.
- **Vertical lift:** the span rises level between two towers, 40 m
  (`LiftRise`); up to 170 m, EUR 13,000. Its towers are drawn with the road.

Each movable span also costs its machinery (EUR 4 million,
`MovableMachineryCost`) and more upkeep (EUR 100 to 120 a square metre a
year). The designer (`BridgeDesigner.OpenForBoats`) lowers the navigation
channel's headroom to the **closed clearance**, 4 m over still water
(`MovableClosedClearance`), since taller boats ask it to open; the span over
the widest channel is the movable one (without a channel, the longest), and
the rest are the cheapest fixed spans. A channel too wide for the type is
refused (`StyleCannotSpan`). Open, a bascule or a swing leaves the sky clear;
a lift, its rise (`BridgeRules.OpenClearance`). OpenStreetMap's
`bridge=movable` with `bridge:movable=bascule|swing|lift` builds the street
as one (`OsmStreetTags.MovableOf`); movable bridges of other kinds are taken
as bascules.

**Openings** (`Core/Roads/Bridges/MovableBridges.cs`, plain .NET, tested
without Unity). `MovableBridgeSystem` finds the movable spans on the map
(roads built with them, and placed structure assets with a `[movable]` table
such as Tower Bridge; see [ASSETS.md](ASSETS.md)) and runs each once a
simulated second: shut, it carries traffic and boats that fit under it pass;
when a boat that does not fit asks (or the console opens it), it lowers its
barriers and flashes its lights (60 s, Tower Bridge 120 s), waits until
nobody is on the span, opens (90 s; a lift 120 s), stays open while the boats
pass, and shuts. Road and rail traffic and people on foot wait at the
barriers: the lanes on the movable span are barred (`TrafficSim.SetLaneBarred`,
the same `WaitReason.Barrier` as at level crossings), and those already on
it drive off. Each bridge counts its openings, the time the road was shut,
the boats through and the time they waited, and the traffic held
(vehicle-seconds and the longest queue at its barriers).

**Opening rules** (`OpeningRules`, per bridge, the traffic office's
`roads.traffic`: `SetMovableBridgeRulesCommand`, `OpenMovableBridgeCommand`,
the `movable` console command): on request or only at the times of a
timetable (each opening may start up to 15 minutes after its time); bans in
which no opening starts (`rushhour`: 7:30 to 9:30 and 16:30 to 18:30); at
least 5 minutes shut between openings so the queues clear; at most 15
minutes open (boats still waiting wait for the next); a train or an
emergency vehicle waiting at the barriers or on the span, or due there
within 45 s along its route at the limits of its way (#564,
`TrafficSim.DueAt`), holds an opening back, up to 5 minutes.

**The boats' hook** (#214): `MovableBridgeSession.OnPath(x0, z0, x1, z1)`
gives the movable bridges a straight stretch of a boat's course passes under,
nearest first; `MovableBridgeSession.RequestPassage(bridge, boat, airDraft)`
answers `Clear` (go), `Wait` (keep clear; it opens when its rules allow, ask
again while waiting) or `TooTall` (it never fits, or there is no such bridge);
`BoatPassed(bridge, boat)` once through, so it may shut. A request not renewed
for ten minutes lapses.

Drawn (`MovableBridgePresenter`): the barriers at both ends with their red
lights (the post and arm of `core.europe-railways/level-crossing`, as at
level crossings, the arm stretched to half the deck), and on a road the moving span itself (leaves tipping up from their
hinges, a swing span turning, a lift span rising). Saved by
`roads.movable-bridges` (version 1, see [SAVES.md](SAVES.md)).

**Not yet:** the road's own deck under a raised road-built leaf is still drawn
(the moving slab is drawn over it); the bridge tool's panel shows no opening
rules (the console sets them); retractable, pontoon,
tilting and rolling bridges.

### Building under bridges

One rule (issue #35, `OverheadClearance` in Core/Roads/Bridges, plain .NET)
for anything placed under a bridge or viaduct: it may stand where it fits
below the underside of every deck over it less the clearance its kind needs,
and never on a support. `OverheadStructures` (Simulation/Roads) reads the decks
from the kept spans (`RoadBridgeSpan`), cut into pieces at most 4 m long, each
with its lowest underside (haunched girders deeper over their piers, an arch
under the deck filling the room down to its springings); a pier or abutment
stands where each span starts and where a run of spans ends, as wide as the
deck and 2 m thick, kept 2 m clear (`pier_margin`).

- **Roads and railways** under a bridge are checked where they cross it: they
  pass where the deck clears their class's `min_clearance` and no pier stands
  (`RoadPlan.Problem.Pier`); too close under it, the tool says by how much
  (`RoadPlan.ClearanceShort`).
- **Transport facilities** (car parks, depots, stations, lay-bys),
  **public services** and **utility works** are no longer refused merely
  because a road runs overhead in plan: only road on the ground or on an
  embankment runs through them (`TransportEditor.OverlapsRoad(..., underDecks: true)`),
  and under a deck they must fit with `building_clearance` (2.5 m) over their
  roof: "Too tall to fit under the bridge: 1.5 m short of clearance", or "A
  bridge pier stands here". Their height is the model's, or by kind where it
  has none (`TransportEditor.StandingHeight`, `UtilityEditor.StandingHeight`).
- **Placed assets** (props, trees, buildings placed by hand) are left out
  where they do not fit, with the reason on the command; real landmarks
  (unique assets) stand where they stand in reality.
- **Zoned buildings** grow only as tall as fits: under a deck the zone's
  height limit drops to the room left (`ZoneRules.WithMaxHeight`), nothing
  grows with less than 3 m (`BuildingPlacement.MinHeadroom`) or on a pier, and
  the building as shaped is checked again on its graded ground.

Over what is there: a new bridge keeps its clearance over roads and viaducts
below (their class's clearance over their deck, no pier on them) and over
buildings, services, transport facilities and utility works (their roofs plus
`building_clearance`).

**Landmark bridges** (issue #571) take part when their asset declares
`[clearance]` (docs/ASSETS.md): their towers, piers and anchorages are
supports, and their deck's underside is a deck, so everything above is
checked under them as under a road bridge, and the service tool no longer
refuses the whole footprint. A new elevated road keeps clear of their
solids and over their deck where it passes above it. Tower Bridge
(core.landmarks-uk) declares its four towers and its deck. The Ponte 25 de
Abril (core.landmarks-portugal, from Tools/assets/landmarks_portugal.py)
declares its two main towers (190.47 m above the sea, 1,012.88 m apart on
their caissons), the cable bents, Pilar 6, Pilar 7 with its lift, both
anchorages, and the truss's underside from Pilar 7 to the Almada anchorage
(70 m above the water at mid-span, about 60 m at its ends); its north
viaduct declares each pier and the abutment, and its deck's underside along
its curve (a `deck` of `[x, z, underside]` points, issue #591). A new road
under a landmark is checked against its solids and its deck's underside
(`CheckUnderLandmarks`: "A bridge pier stands here", or short of its
class's clearance), curving decks included; a road within 2 m under a
solid's top is on it (the road off the Ponte's Almada anchorage). The
viaduct's declared underside stops 30 m short of where its road lands, so a
road built on from that end at the deck's level is not taken for one
passing under it.

### Landmark structures carry their own networks

A landmark bridge or viaduct placed as an asset carries what it carries in
reality by itself (issue #591): its `[deck-*]` tables (docs/ASSETS.md) put
its roads, railways and paths into the network when it is placed
(`PlaceAssetsCommand`, `RoadNetworkEditor.BuildLandmarkDecks`), each at its
own level. A deck is ordinary road or railway segments, through a node at
each point of its line, elevated and not graded, marked `LandmarkDeck`
(the placed asset's id; saved in `roads.landmark-decks`): lanes, traffic,
trains, pedestrians and utility lines use it as any road's, and the game
draws nothing of it (no surface, junctions between its own pieces, lamps or
masts: the landmark's model is the bridge).

- **Limits.** A road deck takes `[structure] road_speed_kmh` as its limit,
  a railway `rail_speed_kmh` (a deck may set its own `speed_kmh`), and
  drivers keep to `road_advisory_speed_kmh` as on a tight curve (the lanes'
  `CurveSpeed`): the Ponte's motorway is 70 km/h with 40 advised, its
  railway 60 km/h.
- **Ends.** Each end that joins (`join`) takes the nearest node of its own
  network within the snap radius (8 m) across and 2 m up or down, or splits
  a road or railway of its network passing there at that level; a road on
  the ground under the end does not join it, and a railway never joins the
  road above it. Two assets placed end to end make one road and one railway
  (the Ponte and its north viaduct at Pilar 7). An end left free is a node
  in the air the road and rail tools snap to, as any road's end.
- **Utilities.** A deck's `utilities` are lines along it as under a road
  (`UndergroundModule`s of its cross-section), joining the utility networks
  at its nodes like any road's, so a road with the same lines built up to
  its end connects them across the river. A deck with `network = "utility"`
  is a pipe or cable bridge of its own: its one line (the catalogue's buried
  line for its kind and rating) through joints at its points, each joining
  end taking a point of its network and voltage within the utility snap
  radius (12 m); marked `LandmarkUtilityRun`, removed with the asset, and the
  utility tool's removal leaves it.
- **Trams and trolleybuses.** A road deck's preset may be tram track of its
  own (`core.tram-track`, the tram network) or a road with trolleybus wires
  or tram track in it (`core.trolleybus-avenue`, `core.tram-street`).
- **Ends at the ground.** An end that joins and lies under the map's terrain
  is cut back to where its curve comes out of it (`StructureDeck.TrimToGround`),
  so it ends at the ground for a cutting or tunnel built on (the Ponte
  viaduct's railway, under the road, would otherwise end 9 m inside the
  hillside; the bridge's railway, which runs into the Pragal tunnel, ends at
  the cliff's face).
- **Not by the bulldozer.** The road tool's bulldozer leaves a deck: "Part of
  (the landmark): remove the landmark to remove its road" (`BulldozeRoadCommand.RefusedLandmark`),
  as the tool's hint over the deck and by the pointer when it is clicked.
- **Snapping.** A road drawn to a deck's middle node (only the deck's own
  pieces meet there) or onto a deck joins it only at its level, within 2 m
  (`FindJoinableNode`, `FindJoinableSegment`, the road tool's preview alike):
  a street under the viaduct keeps its own end. A deck's free ends are
  joined at any height, as any road's.
- **Bascules.** Tower Bridge's road deck runs over its `[movable]` span at
  its level, so the movable-bridge machinery (`MovableBridgeSystem.LanesOn`)
  bars its lanes while the bascules are raised, as for a road's own bascule.
- **Price and upkeep.** A deck costs nothing on top of the landmark (it is
  the landmark's), but it is road like any other for upkeep: its length and
  cross-section are in the roads' yearly upkeep (`RoadUpkeepSystem`, by
  owner: the Ponte's motorway and railway are the state's).
- **Moved with the asset.** `MovePlacedAssetCommand` (an id, a position and a
  heading; `props.place`) moves a placed asset; its decks are removed and put
  in again where it now stands, joined to what is there. In the game: the
  props menu's move tool (docs/ASSETS.md, "In the game").
- **Removed with the asset.** Removing the placed asset (the bulldozer's
  asset removal, `PlacedAssets.RemoveNear`, `RemoveAll`) removes its decks as
  a demolished road: their segments and the nodes left with nothing; roads
  built up to their ends stay. A deck split by a junction stays the asset's.
- **Every machine alike.** Decks are built inside the placing command, nodes
  and segments take persistent ids in order, and ties between ends to join
  go to the oldest node.

Not yet: monorail beams on a deck (the monorail is a network of its
own, `MonorailEditor`, which no deck feeds); the Third Tagus Crossing
(three sections on one point and heading, road on top and four tracks
inside, in the private package) is not in this repository.

### Bridges and tunnels carrying more than one kind of transport

A bridge or tunnel stretch can carry a second deck (issue #34): a railway
beside a road on one wider deck, a barrier between (a second cell of the
tunnel underground), or a second level under or over the structure's own,
like the railway slung under the road of Lisbon's 25 de Abril bridge. The
console's `structure add <preset> right|left|below|above` adds one to the
structure where the camera looks (`AddStructureDeckCommand`,
`RoadNetworkEditor.AddToStructure`); `structure` lists what it carries.

- **Each deck joins its own network.** The new deck is a segment of its own
  (a railway preset makes a railway, a road preset a road) with new nodes
  at its ends: lay its approaches with the road tool, so road lanes meet
  roads and tracks meet railways. Its `SharedStructure` names the segment
  whose structure carries it (saved in `roads.shared-structures`).
- **Where it runs.** Beside: the length of the bridge (spans end to end,
  the one holding the longest span) or of the tunnel stretch, its centre
  line half of each deck and a 1 m barrier off the structure's
  (`SharedStructures.SideOffset`). Under: the deck's running surface lies the
  lower deck's clearance plus the deck depth below the bridge's (7.5 m for a
  main line under wire), and only where it stays at least `viaduct_from`
  over the ground or water (`LowerDeckReach`); its ends hang in the air for
  ramps to reach (#164). Over: the upper deck's surface stands the lower
  traffic's clearance plus the deck depth above.
- **Strictest rules.** The structure must suit both decks: the steeper
  grade and tighter curve allowed are those of the stricter traffic (a
  road-and-rail bridge keeps to the railway's grade and least radius,
  `SharedStructures.CheckLine`). A deck under an arch under the deck, or
  over cables, stays or a tied arch, does not fit; tunnels take a second
  cell beside, not a second level. What passes under the new deck keeps its
  clearance (roads, roofs, boats), checked as for any bridge.
- **Price.** Beside: the deck at the span's price per square metre (its
  width and the barrier), plus half the price of taller piers (they are
  widened, not built again). A second level: its deck at the span's price
  times 1.25 (the bracing between decks), no piers. A tunnel cell: three
  quarters of digging its own bore; the fit-out and safety works, upkeep and
  power stay the tunnel's. The deck's own paving or track is paid as any
  road's; bridges take their construction days (#152) like a new bridge.
- **Drawn.** Beside: piers widened under the new deck and a barrier wall
  with a fence between the decks; the structure's towers, cables and arches
  are drawn once, with it. Two levels: a Warren truss each side from one
  deck to the other; the structure's piers carry both.
- **Wires.** Trolleybus and tram wires on a bridge hang from masts on its
  parapets (railway masts too, however near the track); in a tunnel there
  are no masts: the wires hang lower (4.7 m for trolleybuses, 4.5 m for
  trams, railway catenary 0.4 m lower) from brackets fixed to the roof, and
  the bore is sized with room for them (`TunnelProfiles.WiredClearance`).

Splitting the structure's segment (a junction on it) hands the decks it
carries to the piece nearest them; a carried deck split in two stays
carried. Demolishing the structure leaves the deck standing as a bridge of
its own.

The Roads menu has four "Second deck" tools (issue #569, `PathToolsHud`):
beside on the right, beside on the left, below and above. Click a bridge or
tunnel: the deck takes the road tool's chosen cross-section
(`RoadTool.Section`), the hint says where it goes, how long it is and what
its paving costs (`RoadCosts.Build` over the structure's length; the
structure's share is added when it is built), or why it cannot go there, and
the click sends `AddStructureDeckCommand` as the console's `structure add`
does. Before the click the road tool's preview draws the deck at its own
heights, along the line the command would build (`RoadNetworkEditor.PlanDeck`,
the same checks as `AddToStructure` without building, planned again only
when the structure, the section or the network changes; `RoadTool.ShowDeck`):
in the structure colour when it can go there, red with the reason in the hint
when not. Not yet: a single cross-section holding road lanes and tracks (each deck is
its own segment); the barrier is drawn, not a lane strip; carried decks are
not drawn in the road tool's preview, and a lower deck under the same plan
line is hard to pick with the mouse (bulldozing or upgrading takes the
nearer in plan); double-deck tunnels; the structure's upkeep is not shared
between its decks (each pays for its own deck area); a roundabout cutting a
structure does not hand its decks on.

## Junction shapes

`IntersectionGeometry.Compute` follows osm2streets: each road is a centre line
with a left and a right edge; where the left edge of one road meets the right
edge of the next one counter-clockwise, both are trimmed back to that point
(plus a 0.5 m margin). Junctions of three or more roads keep a box at least as
deep as each road's half-width; no road loses more than 45 % of its length.
The outline joins the trimmed ends and the kerb corners, counter-clockwise.
The road editor stores the trims on `RoadSegment` and the outline in the node's
`JunctionOutline` buffer.

## Street grid

The roads menu's **Street grid** (issue #686; `RoadTool.Grid.cs`) draws a
rectangle of streets with three clicks: a corner, a point along the first side,
and any point on the other side's reach. The corner and the first side snap to
roads, so a grid can start on the road it adjoins, at any angle. It takes whole
square blocks, the nearest number to what was drawn, from 1 to 32 a side
(`Core/Roads/StreetGrid`, tested in .NET).

- **Block size:** 40, 60, 80, 100, 120, 150, 200 or 300 m, from the menu or
  <kbd>[</kbd> and <kbd>]</kbd>. That is the block's length along the first
  side. Its depth across is a second size of the same list, from the menu or
  with <kbd>Shift</kbd> and the same keys (#828): the blocks are oblong when the
  two differ, square when they are equal (`StreetGrid.BlockDepth`; the command
  carries it too).
- **Roads:** the road chosen in the roads menu, with its supplements. To give
  the four streets round the grid another road, choose it, press "Keep the road
  chosen now for the streets round the grid", then choose the road inside.
- **Preview:** before the last click every street is planned as the road tool
  plans one; those that cannot be built are red, and the hint gives the blocks,
  size, price and upkeep. The price adds each street's own plan, so it is an
  estimate where earthworks of crossing streets overlap.
- **Building:** one `BuildRoadGridCommand`, which builds each street as a
  `BuildRoadCommand` does: priced, paid, with the same construction time, and
  following the ground. The whole grid is refused when the city cannot pay for
  its roads. A street that cannot be built is left out and the reason says how
  many. State roads need the state's office (`state.roads`); unlike the road
  tool, the grid does not send a request to the state. There is no one-step
  undo; "Clear an area" removes it.

The console and the developer switches use the command's short constructor, a
free square test grid of the default road, which is never sent to other
players.

Not yet: streets on a constant slope or on structures, curved grids, one-way
streets alternating in direction, and planning the grid as a whole (each
street is planned alone).

## Clearing an area

**Clear an area** in the roads menu (issue #689; `AreaBulldozeTool`,
`Commands/AreaBulldoze`) removes what a rectangle holds. Drag it along the
map's axes, up to 1000 m a side. Its panel chooses what to take and counts each
kind; what will go is lit. Nothing goes until **Remove** or <kbd>Enter</kbd>;
<kbd>Esc</kbd> or a right click drops the rectangle, then the tool.

| Filter | What it takes | Command |
| --- | --- | --- |
| Roads | Roads and tracks on the ground or on structures, wholly inside | `BulldozeRoadCommand` |
| Buildings | Zoned buildings and public service buildings with their centre inside | `DemolishBuildingCommand`, `RemoveServiceBuildingCommand` |
| Props, Trees | Placed assets with their position inside; trees are the placed assets that count as tree cover (`GreenCover.IsTree`) | `RemovePlacedAssetsCommand` |
| Utilities | Overhead power and other overhead lines wholly inside, utility facilities with their point inside, and oil pipeline segments wholly inside (#828) | `RemoveUtilityCommand`, `RemoveOilPipelineCommand` |
| Underground (off at first) | Road and rail tunnels, buried utility lines, utility galleries and underground malls, wholly inside | `BulldozeRoadCommand`, `RemoveUtilityCommand`, `RemoveUtilityGalleryCommand`, `RemoveUndergroundMallCommand` |

Each thing goes by its ordinary command, so refunds, demolition costs, the vote
on a protected building and the player's offices are as when it is removed by
hand. Things none of the player's offices may remove are counted and left out;
a territorial office's limits are checked as each command applies, and a
refusal shows at the pointer ([UI.md](UI.md), "Refusals at the pointer"). One
confirmation removes at most 500 things (`AreaSelection.MaxItems`); drag again
for the rest. Where one thing lies exactly on another (a tunnel under a road
along the same line, a tree and a prop at one point), only the one a command
can name goes, and the panel counts the other.

Overhead lines, utility facilities and oil pipelines are on by default (the
Utilities filter; #828). A line or facility the state owns is counted and left
out, as for the underground ones.

Not yet: transport stops and stations, walls and canals, natural woodland (only
placed trees), a rectangle turned to the streets, the price or refund shown
before confirming, and undo. Other road tools have no undo either; a removal
is not something the game can take back.

## Roundabouts

A roundabout is a ring of one-way road segments round a central island, with
a node wherever a road joins it, as OpenStreetMap and osm2streets model them
(`junction=roundabout` ways). The ring's segments carry a cross-section whose
preset id starts with `core.roundabout-` (`RoundaboutDesign.IsRing`); that is
all the lane builder needs, so saves need nothing new.

Sizes (`RoundaboutDesign.Spec`, after UK DMRB CD 116 and Portuguese practice;
inscribed circle diameter is kerb to kerb across the ring):

| Size | Across | Ring | Apron (setts) | Footway | Ring speed |
| --- | --- | --- | --- | --- | --- |
| Compact | 26 m | 1 lane, 5.5 m | 1.5 m | 2.5 m | 30 km/h |
| Single-lane | 36 m | 1 lane, 6 m | 2 m | 2.5 m | 30 km/h |
| Two-lane | 50 m | 2 lanes, 4.5 m | 1 m | 2.5 m | 40 km/h |
| Turbo | 46 m | 2 lanes, 5 m, 0.3 m divider | 1 m | 2.5 m | 35 km/h |
| Signalised | 60 m | 2 lanes, 4.5 m | 1 m | 2.5 m | 40 km/h |

The design is part of the ring's preset id (`core.roundabout-two-lane`,
`-turbo`, `-signalised`; `RoundaboutDesign.TryDesignOf`), so saves need
nothing new for these either.

- **Spiral markings** (two-lane and signalised rings,
  `RingLaneDiscipline.Spiral`): where a road leaves the ring, the outer ring
  lane must leave with it, and the inner lane keeps its place or spirals out
  into the outer lane beyond; elsewhere each lane keeps its place. The inner
  lane leaves too only by a two-lane exit's inner lane. An entry's near-side lane joins the outer ring lane and
  its other lane the inner one (A/B Street's lane matching). Drawn as the
  lane line sweeping out to the outer kerb on each ring segment that ends
  where a road joins.
- **Turbo** (CROW's basic turbo, `RingLaneDiscipline.Turbo`): the lanes are
  kept apart by a low kerbed divider (a 0.3 m buffer strip), so drivers pick
  their lane before entering; the same turn rules as the spiral.
- **Signalised**: every ring node where a road enters gets traffic lights
  instead of give way, with stages built as at any signalled junction (the
  entry and the ring before it take turns); the junction panel's signal
  settings apply to each node.

Each ring segment also draws its wedge of the central island: grass a little
above the footway, behind a kerb, from the circle's centre to the inner edge
of the apron, so the island closes into a disc.

Traffic goes round anticlockwise where it drives on the right and clockwise
where it drives on the left, the footway always outside. Each ring segment
spans at most a quarter turn (a cubic Bezier is then a circle to 0.03 %), so
bend nodes are added between roads that join far apart.

`RoadNetworkEditor.BuildRoundabout(point, size)` (the roundabout tool, O, and
`BuildRoundaboutCommand`): the centre snaps to a junction within 12 m (which
the roundabout replaces), or to the nearest point of a road within 8 m (which
it splits), or stays on open ground (roads drawn to the ring later join it at
a new node like any road). Every road that reaches the ring's centre line is
cut there and joins the ring at a node; road inside the ring goes. The ring
takes the class of the biggest road that joins it (never a motorway) and
carries their utility lines round under the footway, and their trolleybus
wires over it. Cut pieces keep their bridges and tunnels,
sharing a tunnel's upkeep and load by length. `PlanRoundabout` works
this out without changing anything, for the preview; it refuses a ring off
the map or in water, on a bridge or over a tunnel, on tram track, crossing a road that would pass too
close without joining, with two roads joining too close together (less than
4 m of ring between their kerbs), or leaving a stub shorter than 8 m between
the ring and a junction just outside it.

## The lane network

`LaneNetwork` is flat arrays of plain structs, so it copies straight into
NativeArrays or blobs for jobs.

- **Lanes** (`NetLane`): one per strip, its curve in travel direction between
  the junction trims, length, width, speed limit, surface, who may use it
  (`VehicleMask`), the junction it leaves and the one it reaches, and the turns
  leaving it (`TurnsFrom`). Sidewalks run Start to End and are walked both ways.
  `Key` survives rebuilding while the segment and the lane index stay.
- **Turns** (`NetTurn`): from the end of one lane to the start of another
  through a junction: straight, left, right, U-turn, crosswalk, sidewalk
  corner. Vehicle turns follow A/B Street: every compatible pair, U-turns only
  at dead ends, lane markings honoured, merging left and right turns matched
  lane to lane in order, and the filtering undone if it would strand a lane.
  Turn curves are A/B Street's: a quadratic through the point where the lane
  lines meet, or a cubic when that point is outside the junction. Pedestrian
  turns (A/B Street's walking turns) join neighbouring sidewalks round the
  corner and cross each road; bends between two roads get no crossing.
- **Conflicts**: two turns conflict when their paths cross or they merge into
  the same lane (not when they start from the same lane); sidewalk corners
  never conflict. `ConflictsOf(turn)`.
- **Movements** (`NetMovement`): turns grouped by the road they come from and
  the road they go to (or one crossing), with a conflict bit mask per junction.
- **Control** (`NetJunction.Control`, `NetArm.Rule`): none for bends and dead
  ends; roundabout on a ring node (the ring is major, the road joining it
  yields); signals where three or more arms are arterials or motorways; priority
  for the bigger road where smaller ones join it (minor roads yield, or stop
  when the major road is 70 km/h or faster); uncontrolled between equals,
  where the ruleset's rule applies (priority to the right in Portugal).
- **Signal stages** (`SignalStage`): A/B Street's greedy assignment, then
  every stage is filled with whatever else fits. Every movement gets green in
  some stage and protected movements never conflict. Green 25 s (longer when a
  crossing needs time to walk across at 1.2 m/s), amber 3 s, all-red 2 s, in
  integer milliseconds of movement time; `StageAt(junction, ms)` gives the
  current stage. Each junction has an offset so they do not switch together.

### Turn pockets

**Drawn** (#563, `RoadMeshBuilder.Pockets.cs`): where the lane network built a
pocket (`NetLane.Pocket`), the road mesh cuts it into the median: the strip is
at carriageway level beside the lane it widens out of over the pocket's
length, a widening wedge of it over the taper, with a kerb along the cut and
a dashed line between the pocket and its lane. A shared turning lane is
already at road level and is left as it is. A segment is drawn again when
the lanes give it other pockets (a new road at the junction).

Before a junction a road widens into a turn pocket for the turn across the
oncoming traffic (left where traffic keeps right, right where it keeps left),
where the cross-section has room for it: the innermost driving lane has a
median or a shared turning lane beside it at least a driving lane wide
(2.75 m: the avenue's median and the collector's turning lane, not the 2 m
medians of the trolleybus avenue or the expressway). There is a pocket only
where the junction has three roads or more, a road with driving lanes out to
turn into on that side and another to carry on along, the lane's markings
allow the turn, and the road is not a motorway (`LaneNetworkBuilder.Pockets.cs`).

- **Geometry**: 15 m of taper, then 30 m at full width (`PocketTaperMetres`,
  `PocketStorageMetres`), beside the parent lane over the median, ending at
  the junction. A median serves both ends of its road, so each pocket takes at
  most half the lane, minus a metre; under 20 m in all there is none.
- **Lane** (`NetLane.Pocket`): a driving lane of its segment, listed after the
  cross-section's own lanes (inside `SegmentLaneStart[s] .. [s + 1]`), with
  `Index` the strip it takes the room from, `PocketParent` the lane it widens
  out of, `PocketTaper`, no `FromJunction`, and a key of its own
  (`LaneNetworkBuilder.PocketKey`). `Curve` is its full-width stretch.
- **Turns**: the pocket takes the turns across the traffic, and the driving
  lanes of its road going the same way lose them (bus lanes keep theirs). A
  pocket with nothing to turn into after all keeps every turn, and a lane
  keeps its turns if it would have none left.

The road is not drawn any wider yet: the pocket lies over the median as drawn.

### Junction settings

The player can change what the game chose, per junction (`JunctionSettings`,
`RoadJunctionSettings` on the node) and per road meeting it (`ArmSettings`,
`JunctionArmSetting` buffer). Both are saved (`core.junctions`) and read by
`LaneNetworkBuilder` through `NetworkInput.Node.Junction`; the default changes
nothing.

- **Control**: no control (give way to the right, or the ruleset's rule),
  priority road, all-way stop, traffic lights, toll barrier, toll gantry
  (`NetJunction.PlayerControl` marks a player's choice). Lights also work
  between two roads, as a signalled crossing; tolls need exactly two.
- **Priority road**: the major pair defaults to the biggest roads (or the
  straightest pair); each road can be set to major, give way or stop.
- **Signals**: green time per stage (5 to 120 s) and cycle offset, for green
  waves.
- **Crossings** per road: automatic, zebra (drivers give way, on a priority
  road too), unmarked (no priority: people wait for a gap) or none. A zebra on a straight road makes a node there.
- **Tolls**: a price per vehicle, paid to the municipal budget (`fee:tolls`).
  A barrier stops every vehicle (12 s by default); a gantry charges at full
  speed. Route choice weighs each cent as 3 s.
- **Roundabout**: the panel's second row rebuilds the junction as a compact,
  single-lane or two-lane roundabout (`SetJunctionRoundaboutCommand`), through
  the roundabout tool's own `BuildRoundaboutCommand` centred on the junction,
  priced and paid the same. It needs a junction of three or more roads, not
  already on a ring; a size that does not fit (the roundabout tool's checks:
  water, a bridge or tunnel, a road or junction too close, roads joining too
  close together, tram track) is greyed with the reason underneath, and the
  command refuses it with the same reason. Built, the ring replaces the
  junction and the panel closes. There is no undo, as for the other choices.

- **Lane connector** (issue #160, `UI/Hud/LaneConnectorHud.cs`): the spline
  button in the junction panel's header opens it beside the panel. Each road's
  lanes coming in are a lane strip (`LaneStrip.Build`), looking towards the
  junction as a driver arriving sees them; pick one and each road's lanes going
  out (looking away) are lit where they are joined to it and outlined where they
  could be; click one to join or part them. The junction's connections are drawn
  over it, the picked lane's in yellow. What the player sets overrides the
  game's connections lane by lane; the rest stay as the turn markings and the
  merging filters made them (`LaneNetworkBuilder.MakeVehicleTurns`).

  The rules are kept per node, in order, as `JunctionLaneRule` (a road entity and
  the lane's index in its cross-section at each end, either one "any"; join or
  part; the vehicles it is for, none for all), saved by `core.junctions`
  (version 6) and read into `JunctionInput.LaneRules` (`LaneRule`, by segment
  index). `LaneConnections.Apply` (Core, plain .NET) applies them to the
  junction's possible connections (`LaneLink`: every turn the lanes allow, the
  game's marked): every join first, then every part, so a ban wins. Parting for
  some vehicles only takes them off the connection. A turn pocket is named by the
  index of the strip it takes its room from. The store is shared with turn bans
  (issue #161): a rule with "any" lane is a movement rule, and the lane
  connector's reset (`ResetLaneConnectionsCommand`) leaves those; the junction
  panel's reset drops them all.

  Checks (`LaneConnectionProblem`, worst last): a lane that is not there, lanes
  that cannot be joined (kinds that do not meet, a U-turn away from a dead end,
  a railway turn sharper than a switch, a banned turn), two lanes from one road
  running into one lane, or crossing on their way to one road (only where the
  player added a connection: the game's own straight-on merges stand), and a
  lane left with no way on or in. `SetLaneConnectionCommand` refuses a change
  from a merge on, with the reason; the builder ignores a junction's rules that
  strand a lane (a road rebuilt since) and keeps the game's, setting
  `NetJunction.LaneProblem` (`PlayerLanes` says the rules are in use). The
  command tries the change on the junction alone (`LaneNetworkBuilder.JunctionOnly`:
  the node, its roads and their far ends, whose turns at the node are the same),
  and stores only what differs from the game. Rules whose road is gone are
  ignored, and those on lanes no longer there are dropped at the next change.
  Not yet: clicking lanes in the world (the panel's strips do it), and keeping
  rules on the right lanes when a road is rebuilt with lanes added or moved
  (they follow the lane index).

- **Turn bans** (issue #161, `Core/Roads/Lanes/TurnBans.cs`): a movement, from
  one road to another (the same road for a U-turn, where the junction has one:
  dead ends and tram loops), banned for every vehicle or for some ("no left
  turn for lorries", buses exempt). In the junction panel, below the roads (at
  junctions of three roads or more), each road coming in has a row: its arrow,
  then a button per way on pointing the way it leaves. Clicking one goes round:
  banned for every vehicle, for lorries only, for every vehicle but buses,
  allowed again; a ban set another way (a policy, a command) is lifted by the
  next click. A refused ban says why under the rows.

  A ban is a movement rule in the lane connector's store: a `Disconnect` rule
  with any lane at both ends (`TurnBans.Ban`), for the vehicles it names, none
  for all. Saved with the rest (`core.junctions` version 6: no format change).
  A ban for every vehicle takes the movement away before the lane markings are
  read (`LaneNetworkBuilder.RemoveBannedMovements`): a lane marked only for
  banned movements (a left-turn lane under "no left turn") counts as unmarked,
  so it gets the junction's other ways on instead of none; a lane whose every
  turn is banned keeps them (old saves, rebuilt roads). A ban for some vehicles
  takes them off the movement's connections (`LaneConnections.Apply`), and the
  traffic network closes those turns to them (`Turn.ClosedTo`, classes car,
  lorry, bus, bike: `TrafficNetworkAdapter.ClassesOf`; taxis route as cars).
  The pathfinder skips a turn closed to the searching vehicle's class
  (`Pathfinder.Find(..., vehicle)`, `AgentProfile.ClassFor`: a lorry drives as
  a car and is told apart by length). A ban for every vehicle wins over the
  lane connector's joins, which then cannot be made ("a banned turn").
  `LaneNetworkBuilder.SetTurnBan` refuses a ban on a movement the junction does
  not have, or one leaving a lane with no way on (`LaneStranded`) or a road
  reached from nowhere (`LaneUnreached`): a ban closes a movement, not a road
  (make the road one-way for that). Lifting a ban is never refused.

  For other code (policies such as heavy-traffic bans, M7): in the simulation,
  `LaneConnectionEditor.SetTurnBan(em, node, fromRoad, toRoad, vehicles, banned,
  out problem)` (checked as above; bumps the road version, so lanes, traffic
  and routes rebuild) and `LaneConnectionEditor.TurnMovements(em, node)` (every
  movement and whom it is banned for); in plain .NET, `TurnBans.WithBan`,
  `BannedFor`, `Movements` and `Check` on a rule list. A policy that bans many
  junctions should set them in one tick, since each change rebuilds the lane
  network. Not yet: bans by time of day (the lane network is built once per
  road version; a timed ban would close turns in the traffic network by the
  clock instead), signs drawn at banned movements, and the hierarchical route
  layer for a class some turn is closed to (those trips keep the plain search).

- **Modal filters** (issue #168, `Core/Roads/Lanes/ModalFilters.cs`; drawn
  by `JunctionFurniturePresenter`, #564: a row of `core.europe-starter` bollards
  1.6 m apart across the carriageway 2 m back from the junction, 1.1 m apart
  under the road-closed sign for a closure, and for a bus gate the
  `core.europe-signs/bus-gate` sign at both kerbs with the carriageway open): bollards,
  bus gates and closures where a road meets a junction, which stop through
  traffic for some modes and let others by, as in a low-traffic neighbourhood.
  In the junction panel each road's row ends with a filter button; clicking it
  goes round: bollards (people and bicycles pass; cars, taxis, lorries and buses
  do not), a bus gate (buses pass too), closed to every vehicle (planters, a
  pocket square: only people pass), no filter. A filter set another way (a
  policy's own set of vehicles, `ModalFilterKind.Custom`) is taken away by the
  next click. A refused filter says why under the roads.

  A filter is kept on the road segment, per end (`RoadModalFilter`: the
  `VehicleMask` stopped at its start node and at its end node), and saved in
  its own section (`core.modal-filters`). The lane network builder reads it as
  `NetworkInput.Segment.FilterAtStart`/`FilterAtEnd` and applies it last, after
  the lane markings and the player's lane rules
  (`LaneNetworkBuilder.ApplyFilters`, `LaneNetworkBuilder.Filters.cs`): every
  turn into or out of the filtered road at that junction loses the vehicles the
  filter stops (`ModalFilters.Through`), and is taken away when it carries no
  vehicle at all. A lane coming in on any road there that has lost its every
  way on for some of them gets a U-turn back onto its own road for those
  vehicles only (to the nearest lane the other way), as at a dead end: drivers
  turn round at the filter, so homes and shops on the filtered road are still
  reached, from its other end. The traffic network closes the turns to the
  classes stopped (`Turn.ClosedTo`), and the
  pathfinder routes round. People always pass (walking turns are not touched);
  trams and trains are never stopped; taxis drive as cars, so a filter that
  stops cars stops them too (`ModalFilters.Normalize`). Emergency vehicles
  drive as cars and are stopped too: removable bollards for them are not
  modelled yet.

  A filter needs a road with traffic both ways (`ModalFilters.CanFilter`), so
  the vehicles turned back are not caught between the filter and the road's
  far end: `SetModalFilterCommand` refuses one on a one-way road (taking a
  filter away is never refused). Splitting a filtered road keeps each end's
  filter at its end; the new node between the pieces has none. A road later
  rebuilt as one-way keeps its filter (vehicles then cannot turn back: take it
  away). The junction panel's reset keeps filters: they are the road's.

  For other code (a low-traffic neighbourhood policy, M7): in the simulation,
  `ModalFilterEditor.Set(em, node, road, stopped, out problem)` (bumps the road
  version, so lanes, traffic and routes rebuild; set many in one tick),
  `ModalFilterEditor.Get`/`KindAt` and `All(em)` (every filter: road, node,
  vehicles); in plain .NET, `ModalFilters.Stops(kind)`, `KindOf`, `Normalize`,
  `Through` and `CanFilter`. Not yet: filters drawn in the world (bollards,
  planters and a bus-gate sign at the road end; the starter pack has a bollard
  prop), a filter part-way along a road in one click (for now, make a node
  there first with the junction tool, a crossing or a toll along the road, and
  filter one of its two roads: traffic turns back at it from both sides), filters by time
  of day (school streets), camera-enforced bus gates that fine drivers, and the
  hierarchical route layer, which car routes skip once any turn is closed to
  cars (as with turn bans).

Commands: `SetJunctionCommand(point, settings, alongRoad)`,
`SetJunctionArmCommand(point, towards, arm)`, `ResetJunctionCommand(point)`,
`SetJunctionRoundaboutCommand(point, size)`,
`SetLaneConnectionCommand(point, fromTowards, fromLane, toTowards, toLane, connected)`
`ResetLaneConnectionsCommand(point)`,
`SetTurnBanCommand(point, fromTowards, toTowards, vehicles, banned)` and
`SetModalFilterCommand(point, towards, stopped or kind)` (permission as for the junction:
`roads.traffic`, the state's office where a state road meets it).

Traffic side matters in two places only: presets are mirrored, and which turn
is the easy, near-side one follows from the geometry. Lanes are matched by
their position across the road, never by "left" or "right" words, so the same
code serves both sides.

## For traffic code

Read the singleton, never cache it across ticks:

```csharp
LaneNetworkSingleton lanes = LaneNetworkSystem.Get(entityManager);
LaneNetwork network = lanes.Network;              // replaced, never changed, after each road edit
int lane = network.NearestLane(p, VehicleMask.Car, out float t);
foreach (int turn in network.TurnsFrom(lane)) { /* network.Turns[turn].To ... */ }
```

Traffic moves on its own `TrafficNetwork` (Core/Traffic).
`TrafficNetworkAdapter.Build(network, priorityRule, pedestriansFirst)` turns
the lane network into one: one intersection per junction, one lane per strip
something travels along (medians, verges, shared turn lanes and tram track are
left out), the same turns and conflicts, stop signs on yielding approaches,
the roundabout entries as give-way lanes, and the signal stages converted to
ticks. `Result.TrafficLane` and
`Result.RoadLane` map lanes between the two, and each traffic lane's `RoadId`
is the road lane's `Key`.

A turn pocket is a traffic lane of its own (`Lane.PocketOf` names the lane it
widens out of) from the junction before, as its parent lane: its path follows
the parent, drifts across over the taper and runs along the pocket. No turn
leads into it (#563): the traffic network makes it its parent's lane-change
neighbour on the side it widens to (`TrafficNetworkBuilder.LinkPockets`), and
vehicles whose turn leaves from it change across from the start of its taper
on (`Lane.PocketChangeFrom`, `TrafficNetwork.ChangeOpenAt`), as routes plan
it (a lane change, as between any two lanes). Nobody changes into a pocket by
choice, only when the route needs it; a vehicle queued short of the taper
waits there without giving up. Trips never start or end on a pocket
(`LaneLocator` leaves them out).

`lanes.Segments[s]` and `lanes.Nodes[j]` map back to the road entities. When
the road version changes, match vehicles to their lanes again by `NetLane.Key`.
Movement code owns how vehicles move, queue, yield and follow signals; this
code owns what the lanes, turns and rules are.

## Costs and ownership

Every road has an owner, from the ruleset's road classes (`owner` of the
class that names the `game_class`): by default trunk roads, expressways and
motorways are the state's and every other road the municipality's. In god
mode the state can sell a whole class (or kind of railway) to the
municipality, a region or a company, or buy one back (issue #330, "National
assets" in [POLITICS.md](POLITICS.md)); from then on the new owner builds,
changes and pays for it.

| What | Who may | Paid by |
| --- | --- | --- |
| Build a road (`BuildRoadCommand`) | `roads.build`; a state road needs `state.roads` | Its owner |
| Rebuild it (`SetCrossSectionCommand`, upgrade tool U) | `roads.build`; `state.roads` when it is, or becomes, a state road | The new owner |
| Build a roundabout (`BuildRoundaboutCommand`) | `roads.build`; `state.roads` when it takes in, or becomes, a state road | The ring's owner, for the ring alone |
| Remove it (`BulldozeRoadCommand`) | `roads.demolish`; `state.roads` for a state road | Its owner |
| Set a junction or a toll (`SetJunctionCommand`, `SetJunctionArmCommand`, `ResetJunctionCommand`) | `roads.traffic`; `state.roads` when any road at the junction is a state road, or for a toll or crossing along one | Nothing to pay |
| Make a junction a roundabout from the junction panel (`SetJunctionRoundaboutCommand`) | `roads.traffic`; `state.roads` when any road at the junction is a state road, or the ring takes in or becomes one | The ring's owner, for the ring alone |

In normal play only the central government holds `state.roads`, so the
mayor cannot build, change or remove trunk roads and motorways (their
pictograms are greyed, "the state's"), nor set the control, priority,
signals, crossings or tolls where one meets a junction (the junction panel
greys them); with the god-mode cheat the player
holds the state's office too and may. The checks run on every command
through the governance permissions (docs/GOVERNANCE.md).

Prices (`Core/Roads/RoadCostRules.cs`, `RoadCosts.cs`), all from the
ruleset's `road_costs` table (docs/RULESETS.md), in euros:

- **Paving**: every strip's area times the road structure under it (per
  class for strips that carry vehicles: €60/m² local to €110/m² motorway;
  €25/m² under pavements, verges and medians) plus its surface (asphalt €45,
  concrete €70, setts €120, calçada €90, gravel €12, earth €4, pavers €60).
- **Street trees**: planted strips at €150/m² (a tree every 10 m).
- **Pipes and cables** per metre: water main €450, gas €250, fibre €80,
  low voltage €150, medium voltage €300, sewer €900, storm drain €800,
  district heating €1 800.
- **Tram track** €1 500 per metre of track, **wires** €600 per metre of tram
  track and €400 per metre and direction of trolleybus wires.
- **Charge points** at the kerb: €3 000 (AC 7.4 kW), €6 000 (AC 22 kW),
  €35 000 (DC 50 kW), €90 000 (DC 150 kW).
- **Noise walls** (issue #111): €350 per square metre of wall face (a 3 m
  wall on both sides is €2 100 a metre of road), 1 % of that a year to keep.

A 12 m local street comes to about €1 100 a metre, €3 400 with water,
sewer, storm drain, low voltage and fibre; a motorway about €3 900 a metre
before earthworks and viaducts, which are priced as before (terraforming,
`RoadEngineering.ViaductCost`) and paid by the same owner.

- **Building** is refused when the city cannot afford the road itself; the
  road tool shows the full price and the yearly upkeep while drawing.
- **Rebuilding** pays only for what grows (extra paving, added pipes, track,
  wires, chargers), plus 15 % of the new paving when the lanes change;
  nothing is paid back for what goes.
- **Upkeep**: surfaces' yearly upkeep per m² times the class's wear (local
  1.0, motorway 2.0), and 1 % a year of pipes and cables, 3 % of track and
  wires, 4 % of trees, 8 % of chargers. `RoadUpkeepSystem` re-prices the
  network when it changes and books the city's share monthly as
  `upkeep:roads`.
- **Demolition**: within a day of building, what was paid for the road
  comes back (a mistake undone); afterwards removing a road costs 5 % of its
  price. Segments remember when they were built (`RoadBuilt`, saved in
  core.roads version 5) and, from version 7 (issue #543), what their owner
  paid and over how many metres (`RoadBuilt.PaidCents`, `PaidMetres`; a
  split piece gets its share by length): drawn roads, parallel strands,
  rebuilt cross-sections and roundabout rings note it, so a road built free
  (the scenario editor, the console's test grid) gives nothing back. Roads
  from older saves count as old; one saved dated but before version 7 is
  refunded at its price, as then. The console's free demo town
  (`utility demo`) builds only in the scenario editor or with the
  unlimited-money cheat.
- Money: the city's roads go to `construction:roads` and `refund:roads` on
  the municipal budget, earthworks to `construction:ground`. The state's
  budget is not modelled: what it spends is totalled in
  `GameSession.StateRoadSpent`.

### Wear and repairs

Roads wear out (`Core/Roads/RoadWear.cs`, stepped hourly by
`Simulation/Roads/RoadWearSystem.cs`). Each segment keeps a wear from 0
(new) to 1 (worn out); its condition is 1 minus that.

- **Age**: every road wears out in 40 years with no traffic at all.
- **Traffic**: once an hour the road vehicles on each segment are counted,
  light (cars, vans, bikes) and heavy (lorries and buses,
  `AgentProfile.IsHeavy`), and turned into vehicles an hour (at 10 m/s, at
  most 2 000 a lane). Each puts standard axles on the road, a car 0.0004, a
  lorry or bus 1.2 (the fourth-power law), against what a lane of its class
  is built to carry over its life: a local street 300 000, a collector or
  rural road 1 million, an arterial 5 million, a trunk road 15 million, a
  motorway 40 million. The surface's `WearRate` scales it (setts and gravel
  wear faster). A busy arterial comes up for repair in about ten years.
- **Maintenance put off**: while the roads department has a backlog
  (budget shares, `DeferMaintenance`), roads wear faster, up to twice as fast
  with a month's upkeep or more behind.
- **Speed**: below 60 % condition road users slow down (potholes, ruts), up to
  30 % slower on a road worn out: the loss is put on each lane
  (`TrafficNetwork.SetWearLoss`), cars and buses all of it, bikes half as
  much again, people on foot and trams none.
- **Repairs**: once a day the roads department starts resurfacing the worst
  roads under 45 % condition, two at once plus one per 200 segments. Each is
  phased road works (`RoadWorksKind.Repair`, see "Construction and roadworks"): half the road
  closed at a time, for `RoadWorksRules.RebuildDays` of its carriageway's
  width; when the works end the road is new. Resurfacing costs the new surface
  per m² of carriageway (driving, bus, turning, parking and cycle lanes) plus
  8 a m² of milling, paid up front on `repairs:roads`. The city's roads wait
  while it cannot pay or the department has a backlog; the state's are
  repaired at the state's expense. Roads under any works do not wear.
- **Ground settlement** (#572): each hour a road reads the worst settlement
  class of the groundwater works' cells under it (`RoadWearSystem.SettlementClassUnder`).
  When the ground sinks a class further under it while it lies there, its
  surface breaks to at least that class's wear (`RoadWear.SettlementWear`:
  slight 0.45, cracked paving, 2.5 % slower; moderate 0.6, broken kerbs and a
  stepped surface, 10 % slower and due for resurfacing; severe 0.85, a sunken
  road, 22.5 % slower), once per class (`RoadWearCell.SettledClass`). The
  slowdown reaches the lanes as wear does, and resurfacing lifts it: the new
  surface is laid over the ground as it lies and breaks again only if it
  sinks further. Ground that had stopped sinking breaks nothing new (a road
  built over it).
- The `roadwear` console command shows how worn the roads are, how many slow
  their traffic and the repairs under way or waiting for money. Saved in
  `roads.wear` (see SAVES.md).

Not yet: frost heave and winter potholes, wear on junctions, a road's
condition in its inspector and as a map overlay, the player choosing which
roads to repair, and patching (cheap, short repairs) before resurfacing.
- The scenario editor builds and removes for free.
- `road cost [metres]` in the console prices the chosen road item by item.

## Streets from OpenStreetMap

A map of a real place keeps its streets in `streets.osm` (see
[MAPS.md](MAPS.md#streets)); a new game that imports the existing city
builds them with `ImportStreetsCommand` (Commands/StreetImportCommands.cs).
The work is split in three, the first two free of Unity and tested in plain
.NET (`OsmStreetsTests`):

**Tags to lanes** (`OsmStreetTags`, after osm2streets' `lane_specs_ltr`).
Each way gives a profile, every strip left to right looking along the way,
laid out for the game's traffic side (forward lanes on the right, or on the
left in left-hand traffic; `:left`/`:right` tags are sides of the drawn way):

| OSM | Becomes |
| --- | --- |
| `highway` | The class: motorway, trunk, primary/secondary (arterial), tertiary (collector), residential/unclassified/service/living_street/busway (local), track (rural), pedestrian (footway). `*_link` take their road's class. Footways, paths, cycleways and bridleways only with `OsmStreetOptions.Paths`; parking aisles and driveways only with `Driveways`; steps never |
| `oneway`, `junction=roundabout` | One-way (motorways and roundabouts are, unless `oneway=no`); `-1` runs against the way |
| `lanes`, `lanes:forward/backward`, `lanes:both_ways` | Lanes each way (odd totals give forward the extra one); both_ways is a shared turn lane in the middle. Untagged: one each way (two on a two-way motorway, two one-way on motorways and trunk roads); one lane both ways is two narrow lanes |
| `turn:lanes`, `:forward`, `:backward` | Turn markings per lane, in the drivers' order (so the backward list is reversed); ignored when the count does not match |
| `busway`, `busway:left/right/both`, `bus:lanes`, `psv:lanes` | Bus lanes: the kerb lane on that side becomes one when there are others that way, else one is added; `opposite_lane` runs against a one-way street; `designated` lanes in `bus:lanes` |
| `cycleway`, `cycleway:left/right/both` (+ `:oneway`, `:width`, `:surface`) | A bike lane beside the traffic, or a track behind parking and a kerb; `opposite_*` against a one-way street |
| `parking:left/right/both` (+ `:orientation`), `parking:lane:*` | A parking strip, 2.2 m parallel, 4.5 m diagonal, 5 m perpendicular |
| `sidewalk`, `sidewalk:left/right/both` (+ `:width`, `:surface`) | Sidewalks, outermost; `separate` keeps one, as the footway drawn beside the street is not imported. Untagged: both sides, except on motorways, trunk and rural roads, links, service roads, tracks and busways |
| `shoulder` (+ `:width`) | Shoulders; motorways and trunk roads get them untagged (a hard shoulder on the kerb side) |
| `width` | The carriageway: the motor lanes share what the fixed strips leave, never under a lane's least width |
| `maxspeed` (numbers, mph, `PT:urban`-style zones, `zone30`, `walk`, `none`), `maxspeed:type`, `source:maxspeed` | The speed limit (capped at 130 km/h); untagged, by kind (120 motorway, 90 trunk, 50 in town, 20 living streets and service roads, 30 tracks) |
| `surface` | The paving of every carriageway strip (`sett` setts, `paving_stones` pavers, `gravel`/`compacted` gravel, `dirt`/`ground` earth...) |
| `bridge`, `tunnel` (not `building_passage`), `layer` | The street's level |

Every imported street gets the cross-section id `osm.street`; streets
with the same lanes share one (`OsmStreetSections`).

**Ways to pieces** (`OsmStreetNetwork`). Ways are split where they share a
node (OSM's junctions), clipped a metre inside the map (a cut is a dead
end), and junctions closer than 9 m (the editor's least segment is 8 m)
merged into one at their middle, as osm2streets collapses short roads; a
loop is split half way round. Lines are simplified (Douglas–Peucker, 1 m),
kept at least 9 m between points, and fitted with as few cubic curves as
stay within 1 m of the OSM line and turn no more than 45 degrees in all
along the curve; each keeps the line's direction at its ends, so streets run on
smoothly. The junctions' shapes come from the cross-sections that meet, as
for any road (see Junction shapes).

A bridge that crosses another street without meeting it is **lifted**: its
ends and points stand one level (the most clearance any road needs, the
deck and half a metre, about 6.5 m by default) above the ground for each
`layer`, and the streets leading to it climb to it. A tunnel under a street
is sunk deep enough to be in a tunnel any road may cross. Lifted and sunk
streets are built first, so streets crossing them later pass under or over;
then the other bridges and tunnels (one even grade between their ends,
which the editor carries on viaducts or digs where it runs high or deep);
then everything else, main roads first.

**Building** (`ImportStreetsCommand`). Each piece goes through
`RoadNetworkEditor.BuildRoad` in the scenario-editor context (the city is
already there: nothing is paid), with ends joining existing nodes only
within 0.5 m (OSM's shared nodes land exactly on each other; streets drawn
side by side, such as dual carriageways, stay apart). A curve the editor
refuses (too tight for its class) is tried as straight pieces along the OSM
line; a bridge or tunnel the editor will not take is laid on the ground; a
street refused over water (an untagged bridge or culvert) becomes a
viaduct. The command counts pieces built and refused. It needs the central
government's permission (it builds state roads); a new game that imports
the existing city queues it from the rules, in batches that never split a
street (`UI/CityImport.cs`, [MAPS.md](MAPS.md#importing-the-existing-city)). The roads are ordinary roads from then on, saved as any.

**Railways** (issue #206; `OsmStreetNetwork.Rail.cs`). The same file holds
the place's railways (`railway=rail|narrow_gauge|light_rail|subway`;
trams stay street track, crossovers and yards are left out), read into the
same network as the streets, so a railway bridge over a street is lifted
like a street's, a street on a bridge over a railway climbs over it, and a
street and a railway that share an OSM node meet at a level crossing. Each
way's profile carries its formation from `OsmRail.Section` (kind, tracks,
gauge, electrification and power, `maxspeed`), and `OsmStreetSections`
turns it into the railway's cross-section (`RailSections.FromRail`, the
preset's id, laid out for the running side of its kind). OSM draws each
track as its own way, so before the ways are split, ways of the same line
(same kind, gauge, power and level) lying side by side, within 1.6 track
spacings and running the same way, are folded into the longest: when it in
turn lies beside them for most of its length they are its other tracks (up
to four in all, its line moved to their middle); otherwise the shorter way
is a passing loop or siding beside it and is left out. Nodes that other
ways use on a folded way are moved onto the line, so branches and level
crossings stay joined. Railways are built with the motorways, before the
streets that cross them. Not yet: a line whose tracks part and rejoin is
laid with one track count all along; passing loops, sidings and yards;
stations and platforms (`railway=station`, `public_transport=platform`);
signals; switches are only where OSM joins ways.

Each lane takes its own width from `width:lanes` (and `:forward`,
`:backward`, in the drivers' order, kept to its type's least and 5 m; it
wins over `width=*`), and a two-way street's `divider` puts a median
between its directions: 0.8 m of concrete for a barrier, 1.2 m for a kerb,
2 m of grass for grass; painted lines leave none (issue #566).

`change:lanes` (and `:forward`, `:backward`, in the drivers' order; a plain
`change`, `change:forward` or `change:backward` for every lane that way)
bans lane changes per lane: `not_left` (or `only_right`) no change to the
drivers' left, `not_right` (or `only_left`) none to their right, `no`
neither (`LaneChangeBan`, on each `LaneSpec` and saved with the road,
`core.roads` version 8). OSM puts the tag on a way, and the importer's
pieces never run across two ways, so the rule starts and ends where the
road's own segments do. The traffic network keeps it per lane
(`Lane.ChangeBan`): `MayChange` refuses a change out of a lane to a banned
side, while the lane beside it may still change into it unless it is banned
too, as with a solid line beside a broken one; a turn pocket the game adds
is still entered from the lane it widens out of. Mirroring a road for the
other traffic side swaps the sides, as it does its turn markings.

`placement` (`left_of:N`, `middle_of:N`, `right_of:N`) moves the street's
line from the OSM line to the street's middle, its two ends left at their
junctions (`OsmStreetProfile.PlacementOffset`, `OsmStreetNetwork.Offset`).

**Signals and crossings** come from OSM's nodes (the Overpass query asks
for `highway=traffic_signals|crossing` nodes; `OsmStreetNetwork.ControlOf`):
signals (or a crossing with `crossing=traffic_signals`) and crossings
within 25 m along the street of a junction are that junction's: signals
set its control to `Signal` (`JunctionSettings.Of`, only where it is still
the game's choice), and a crossing makes that arm's crossing `Marked` (a
zebra, `crossing=marked|uncontrolled`, or plain `highway=crossing`) or
`Unmarked`. Further from a junction the street gets a node of its own
there, with its signals, or a crossing over one of its two arms.

**Tram tracks** in the street: a street tagged `railway=tram` or
`embedded_rails=tram`, or one a `railway=tram` way runs along (most of the
street's nodes within 4 m of it), is built with the street's tram option
(`CrossSection.WithTramTracks`). Tram ways are not streets of their own.

**Dual carriageways** (`OsmStreetNetwork.MergeDualCarriageways`): two
one-way ways of the same class, level and name, running opposite ways at
most 30 m apart over 80 % of each one's nodes, become one two-way street
along their middle line: the lower way id is kept, the other's lanes are
turned round onto its side, and a median takes the room between them (at
least 0.8 m, grass from 2 m); each lane keeps its turn markings and
lane-change bans. A street that met the dropped carriageway meets the
merged street at the same place along it (`JoinOnMerged`): a street that
crosses both carriageways joins at its junction on the kept one (it does not
run along the median between them); otherwise the kept way's node there is
taken (within 2 m, or 9 m of a junction or an end, which the junction merge
would join anyway), or the street's own node is moved onto the merged line
and becomes a junction of it, so a side street never slides to a junction
further along. Pairs are taken by way id, on a 200 m grid of the ways'
boxes, and ties go to the lower node id, so the result depends only on the
data.

Streets and caches downloaded before this keep no signal or crossing nodes
and no tram ways: delete `Cache/osm/streets_*.osm` to fetch them again.

**Street names** (issue #566): each segment may have a name (`RoadName`,
`Simulation/Roads/StreetNameSaveSection.cs`, saved by `core.street-names`).
The import gives every segment of a street its OSM `name` (a merged dual
carriageway the kept way's); both pieces of a split keep it, and so do a
road's pieces outside a new roundabout. `StreetNames.Clean` keeps a name
to 60 characters and 120 bytes of UTF-8, with no control or direction
characters.

**Streets** (issue #627): a street is a run of segments one after the
other with one id and one name (`RoadStreet` on each segment; the name in
each segment's `RoadName`). `StreetNetwork` (`Core/Roads/Streets.cs`,
Unity-free, `StreetsTests`) decides which segment continues which at a
node: the arm that runs on straightest, when each is the other's
straightest, of the same road class, bending at most 45 degrees, and of the
same name when both have one (imported data). Where only two segments meet
(a bend, a road drawn on from an end) one goes on into the other whatever
the angle and class. A roundabout's ring is never the street of the roads
that meet it. A fork's other branch and a road meeting another at a T are
streets of their own.

- **New segments** get their street at the start of the next tick, after
  the commands (`StreetSystem`, `StreetEditor.Assign`): one that continues a
  street (drawn on from its end, or straight on across a junction) joins it
  and takes its name, unless the street already goes on through that node;
  any other starts a new street that runs on through the new segments that
  continue it. Segments with a name of their own (an import's) also take in
  the touching segments of their name. A split's pieces and a road's pieces
  outside a new roundabout stay on its street. Railways and tram track of
  their own are no street.
- **Every street has a name**: an import's, or one generated from the world
  seed and the street's id in the style of the ruleset's country for its kind
  of street (see "Street names" in [MAPS.md](MAPS.md)), never one already in
  use while the style has others.
- **Renaming** acts on the street: a click on a road with no tool in hand
  opens the road card (`RoadInspector`): the street's name, the road's class
  and speed, the street's length and the road's own, and a field to rename
  it, which sends `RenameStreetCommand` with the street's id (validated; the
  `roads.build` permission, the state's on a state road; an empty name is
  refused). At each end of the road the card has a button to split the
  street there, where it goes on past that end (`SplitStreetCommand`: the
  road and the street beyond it on that side become a new street with a new
  name), and one to join each other street that meets it there
  (`JoinStreetsCommand`: that street takes this one's id and name). Both need
  `roads.build`.
- **On the map** each street's name is written along it at close zoom (see
  "Street names on the map" in [UI.md](UI.md)), and buildings have
  addresses: the street their front faces and a house number counted along
  it (`StreetNetwork.HouseNumber`: a pair of numbers every 20 m from the
  street's start, odd on the left going along it, even on the right).

Not yet (issue #627): demolishing the middle of a street leaves its two
halves one street (rename renames both; split one off by hand); names
follow a road's tangent where they stand rather than bending letter by
letter along a curve.

**Building a large city** goes through a spatial index of the road nodes
and segments (`RoadNetworkEditor.WithSpatialIndex`, a `RoadSpatialGrid`),
so each piece looks only at the roads near it; what is built is exactly
what the plain scan builds (ties to the lower entity index in both). See
docs/PERFORMANCE.md for the numbers.

Not yet (issue #566): a `change:lanes` rule that changes part way along a
way (OSM splits the way there, so this only matters if a mapper did not);
lane-change bans shown in the road panel and drawn as solid lines (they act
on traffic only); the rail systems, roundabout and tunnel searches of the
editor still scan every road (the bridge obstacle search is indexed, #592).

## Construction and roadworks

Roads take time to build (issue #152). A road is laid at once and paid
for when it is laid, but in a running game it stays a construction site,
closed to traffic, until its works are done. The days come from
`RoadWorksRules.BuildDays` (`Core/Roads/RoadWorksRules.cs`), in this order:

| Part | Days |
|---|---|
| Site set-up, by kind | footway 1, local 4, collector and rural 6, arterial 10, trunk 14, motorway 21 |
| Earthworks | cut and fill at 2000 m³ a day; the cut slower by how hard the ground is to dig (`RoadGrading.CuttingDigCostBp`: rock up to several times ordinary ground) |
| Paving | the length off viaduct times the cross-section's width, at 400 m² a day (sub-base, surface, kerbs, drains) |
| Bridges | see below; a viaduct known only by its length (not designed as a bridge): 30 days of set-up, then 2 m a day |

At least 2 days. So 300 m of local street takes about 13 days, a kilometre
of motorway on the flat about three months. All the segments of one road
share its works and open together; a tunnel's stretch keeps its own
(see [TUNNELS.md](TUNNELS.md)). The road tool's hint says how many days.

Bridges and viaducts (#153) go by what the designer made of them
(`BridgeQuantities`, `RoadWorksRules.StructureDays`): the site is set up
for the most demanding span type (viaduct 30 days, girder 45, arch 60,
cable-stayed 90, suspension 120); the substructure takes 6 days per
abutment (two per bridge), 5 per pier for its piling and footing, its
height at 2 m a day, and 25 more for each pier standing in water (a
cofferdam and a foundation in the bed); the deck goes at 60 m² a day on
viaduct spans and 25 m² on long spans, plus the longest long span built
out from its supports at 3 m a day. The deck follows the piers along the
bridge, so half the shorter of the two overlaps the longer. A 200 m
viaduct 12 m wide on 10 m piers takes about four months; a river crossing
with piers in the water and a cable-stayed main span a year or more.

Works on a built road close it too. Rebuilding a road to another
cross-section (the `road` command, the roads menu) takes
`RoadWorksRules.RebuildDays`: half the set-up, then the width of the
strips that change (all of it when their number changes) at the paving
rate. Speed limits, turn markings and the lines under the road take no
works. Rebuilds are **phased**: half the cross-section at a time, a
quarter longer than closing it all. `RoadWorksRules.ClosedStrips` decides
the halves: a direction with two or more running lanes keeps half of them
open in each phase; everything else (a single lane each way, pavements,
parking, cycle lanes) is done by halves of the road, the left half first.
So each phase keeps at least one lane and one pavement open.

Each segment under works has a `RoadWorks` component (kind, start, days,
phased, the half being worked on), saved in `core.roadworks`.
`RoadWorksSystem` checks the calendar every game second: it moves phased
works on to their second half halfway through and ends works whose days
are up, rebuilding the lanes and posting "Road open" or "Roadworks
finished". A segment split by a new junction or cut by a roundabout keeps
its works on both pieces. `RoadWorksSystem.Closures` is the one set of
closures the lane network reads (`LaneNetworkSystem.ReadInput`): every
segment under works (all of it, or the strips of the phase) and every
tunnel being dug, with the roads over a cut and cover trench. Closed
strips keep their place and lane keys but become roadworks
(`LaneType.Construction`), which nobody uses, so traffic detours.

Other works close lanes the same way: start them with
`RoadWorksSystem.Start(em, segment, kind, days, phased, context)` (repairs
of worn roads use `RoadWorksKind.Repair`, see "Wear and repairs"; tunnels'
maintenance closures and repairs after a major fire use `TunnelMaintenance`
and `TunnelFireRepair`, see "Dangerous goods, fires and closures" in
[TUNNELS.md](TUNNELS.md); roads a disaster damaged use `DamageRepair`, whole
segments closed while out of use and half at a time while only damaged, see
"Damage, rebuilding and recovery funds" in [design/DISASTERS.md](design/DISASTERS.md))
and commit the network.
Works already under way carry on to the later end. The scenario editor, the
instant-construction cheat (which also finishes works under way when turned
on) and worlds without a calendar build at once.

## Bridge upkeep

Bridges and viaducts cost upkeep and are inspected and repaired (issue
#153; `Core/Roads/Bridges/BridgeUpkeep.cs`, `Simulation/Roads/BridgeUpkeepSystem.cs`).
Once a calendar day, for every segment carried on bridges (`RoadBridgeSpan`)
once it is open:

- **Upkeep** by deck area and span type, EUR 20 a m² a year for a
  viaduct, 30 girder, 45 arch, 60 cable-stayed, 80 suspension (about
  0.8 % of building it), growing with age to twice that at 50 years. The
  city's bridges are a monthly cost of the roads department, "Bridges and
  viaducts" (`roads.bridges`); the state's are the state's. The road tool's
  upkeep for a new road includes its bridges.
- **Decay**: a bridge reaches the end of its life in 60 years without
  repairs, faster (up to twice) while the roads department has maintenance
  put off, as roads wear.
- **Inspections** every 6 years: phased road works
  (`RoadWorksKind.BridgeInspection`, a day per 5 000 m² of deck) costing
  EUR 3 a m². An inspection that finds the bridge under 60 % condition calls
  for repairs (a notification says so).
- **Structural repairs**: phased road works (`RoadWorksKind.BridgeRepair`)
  of 14 days set-up plus the deck at 60 m² a day (long spans half that),
  costing 12 % of building the deck anew; afterwards the bridge is sound
  again (its age, and so its upkeep, stays). One bridge at a time, one more
  per 20 bridged segments, the most decayed first.
- Inspections and repairs are paid up front on `repairs:bridges`; the city's
  wait while it cannot pay (repairs also while the department has a
  backlog). The `bridges` console command sums it all up. Saved in
  `roads.bridges` (see SAVES.md); bridges in older saves count as new from
  the day they are loaded.

Not yet: a segment split by a new junction starts its bridges' age afresh;
bridges' condition does not limit loads or close them; no inspection or
condition in the road inspector; widened decks are priced but not timed.

## Not yet

- Roadworks drawn as such: a road being built or rebuilt looks finished
  apart from its lanes, and has no site, barriers or machines yet. The
  utility lines under a road being built work at once, and buildings along
  it are reached as soon as it opens.
- Phased works cost nothing more than closing the road (only time), and
  the player cannot yet choose between phasing and closing it all.
- A roundabout's ring, the console's test grid and streets imported from
  OpenStreetMap are built at once; so are junctions made where a new road
  crosses an old one (the old road stays open).
- The lane editor edits the road the tool builds, not a built road in
  place: a built road is changed by taking its lanes (pick or Ctrl+click),
  editing them and clicking it with the upgrade tool. It shows no price
  before the click, no per-direction speed limits, and nothing for the
  utility lines under the road beyond the supplements.
- Trams and trolleybuses running on their tracks and wires.
- Turn pockets: arrows on the pocket, pockets on roads with no median or
  turning lane (the kerb moving out), near-side turn lanes and lengths set
  per junction (vehicles change into the pocket over its taper since #563).
  The taper is drawn in 3 m steps, the slices of the road mesh.
- Tunnels. Roundabouts: a turbo's lanes are drawn as concentric circles
  with a straight divider (a real turbo's lanes spiral, with lane arrows and
  raised entry splitters); a spiral line is drawn wherever a road joins at a
  ring segment's end, even a one-way road that only enters; lights on the
  ring itself are not drawn; and the island is plain grass (no planting,
  monument or player decoration). An existing ring cannot be changed to another
  design yet.
- On viaducts: ramps leave or join through a junction, not as a lane
  tapering off beside the deck (no auxiliary lanes or gores yet); junctions
  in the air are drawn as a flat deck on the node's pier, without the
  wider cap beam or extra columns a real one has, and their works are not
  timed apart from the roads' bridges.
- Under bridges (#35): landmark bridges (placed assets such as the Ponte 25
  de Abril) do not yet declare their solid parts (towers, piers, anchorages)
  or their deck's underside in asset.toml, so nothing keeps clear of them or
  under them; a new bridge does not yet see a landmark deck below it. A
  utility facility's footprint is checked as an unturned square. Rail-only
  clearances follow the line's road class as roads do.
- Vertical clearance under viaducts over water for shipping.
- The state's budget (issue #325, [POLITICS.md](POLITICS.md)) pays for the
  roads it grants the mayor's requests at the plan's estimate; what the
  state really spends building them, or in god mode, is only totalled
  (`GameSession.StateRoadSpent`), not taken from its budget.
