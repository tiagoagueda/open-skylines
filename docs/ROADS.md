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

**Presets** (`RoadPresets`) are written for right-hand traffic and mirrored for
left-hand traffic (`CrossSection.Mirrored`, strip order reversed). Built in:
local street (12 m, the original road), local street with parking, one-way
street, collector, avenue, rural road, country lane, motorway, pedestrian
street. Packages will register more (`RoadPresets.Register`).

**Composing** (`CrossSectionEdits`): every edit returns a new cross-section.
Whole-road edits: `WithSidewalks`, `WithParking`, `WithBikeLanes`,
`WithMedian`, `Narrow`, `SetSurface(type, surface)`, `WithSpeedLimit`,
`WithModule(kind, on, rating)`. Single-lane edits, as A/B Street's lane
editor: `AddLane`, `RemoveLane`, `SetLaneType`, `SetDirection`, `SetWidth`,
`SetSurface(index, surface)`, `SetTurns`.

**Commands**: `BuildRoadCommand(curve, section)` builds with a cross-section
(null for the default preset); `SetCrossSectionCommand(point, section)` changes
the road nearest a point in place. A wider road grades more ground through
layer 1, at terraforming prices. Splits copy the cross-section, utility lines
included, to both pieces; bulldozing removes them with the segment.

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
Bridges are paid as `construction:roads` (see "Bridges" below). Elevated
roads may cross water; other roads may not.

**Road ends in the air.** With a constant slope, a new road end that does not
join an existing road stands `RoadTool.Elevation` metres above the ground
(Page Up / Page Down in the road tool, Shift for 5 m; the height row of the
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

**Crossings.** Where a new road crosses an existing one, it passes over it on
a viaduct that clears the lower road's `min_clearance` plus the deck, or under
a viaduct that clears its own; otherwise roads at the same height (within
1.5 m for a constant slope) meet at a junction at the existing road's height,
and anything else is refused. A junction is never made on a viaduct.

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
   class's `min_clearance`, no pier on them); buildings under the deck (their
   roof plus 2.5 m, no pier on them). Water is classed by the width crossed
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

## Junction shapes

`IntersectionGeometry.Compute` follows osm2streets: each road is a centre line
with a left and a right edge; where the left edge of one road meets the right
edge of the next one counter-clockwise, both are trimmed back to that point
(plus a 0.5 m margin). Junctions of three or more roads keep a box at least as
deep as each road's half-width; no road loses more than 45 % of its length.
The outline joins the trimmed ends and the kerb corners, counter-clockwise.
The road editor stores the trims on `RoadSegment` and the outline in the node's
`JunctionOutline` buffer.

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
  ends; signals where three or more arms are arterials or motorways; priority
  for the bigger road where smaller ones join it (minor roads yield, or stop
  when the major road is 70 km/h or faster); uncontrolled between equals,
  where the ruleset's rule applies (priority to the right in Portugal).
- **Signal stages** (`SignalStage`): A/B Street's greedy assignment, then
  every stage is filled with whatever else fits. Every movement gets green in
  some stage and protected movements never conflict. Green 25 s (longer when a
  crossing needs time to walk across at 1.2 m/s), amber 3 s, all-red 2 s, in
  integer milliseconds of movement time; `StageAt(junction, ms)` gives the
  current stage. Each junction has an offset so they do not switch together.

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
and the signal stages converted to ticks. `Result.TrafficLane` and
`Result.RoadLane` map lanes between the two, and each traffic lane's `RoadId`
is the road lane's `Key`.

`lanes.Segments[s]` and `lanes.Nodes[j]` map back to the road entities. When
the road version changes, match vehicles to their lanes again by `NetLane.Key`.
Movement code owns how vehicles move, queue, yield and follow signals; this
code owns what the lanes, turns and rules are.

## Not yet

- Composing the cross-section with pictograms in the HUD. The roads menu on
  the toolbar picks the preset; lanes, parking, bikes and surfaces are still
  changed with the `road` console command.
- Surfaces drawn in their own colours (the mesh has asphalt, pavement and
  markings only).
- Presets as data in a `core.roads` package.
- Roundabouts, turn lanes before junctions, tunnels.
- Build time for viaducts (they appear at once, like every road), and junctions or ramps on them.
- Vertical clearance under viaducts over water for shipping.
- Player overrides of junction control and signal timings.
