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
in a cutting. Under water a road shallower than that is refused ("cannot run
through water"): lower its ends (the bridges thread's end elevation, Page Up
and Page Down) so it dives under the bed.

- **M** cycles the dig method: the one the ground suggests, cut and cover,
  tunnel boring machine, drill and blast, immersed tube.
- **Shift+M** cycles the bore layout: as the rules suggest, one bore, twin bores.
- The hint gives length, ground, method, days, water table, metres under
  water, bores and their size, the safety works, the speed limit inside and
  the price.

## Bore sizes (`TunnelProfiles`)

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
- Speed limit inside: 80 km/h two-way, 100 km/h one-way; the whole road is
  signed down to it when built.

The Portugal ruleset follows Decreto-Lei 75/2006 (the directive in
Portuguese law): jet fans only from 1 km, the directive's threshold for
mechanical ventilation, and fit-out prices about 15 % lower.

Price is digging plus all of the above, paid by the road's owner (the
state for trunk roads and motorways). Each segment of a tunnelled road keeps
its share, by length, of the tunnel's yearly upkeep and electric load
(`RoadTunnel.UpkeepPerYearCents`, `LoadKw`, saved in `core.tunnels` v2). The
upkeep goes into the monthly road upkeep (`RoadUpkeepSystem`, booked to the
road's owner). When a road is split (a junction, toll or crossing on it),
both pieces stay tunnelled and share the upkeep and load by length.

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
powers itself once its lines reach the grid. Only power and water flow so
far: fibre, gas and district heating are laid (cost, upkeep, underground
view) but carry nothing until those networks exist for all roads.

## Saving and showing

Each tunnelled segment keeps `RoadTunnel` (method and layout), saved in the
`core.tunnels` section. The underground index holds one envelope per bore,
so the underground view draws twin bores side by side and clash checks see
both. `TunnelPresenter` draws portals (headwall, wing walls, a dark mouth
per bore) and the strip of lights in each bore's crown.

## Open

- Tunnel stretches are not yet split from the approaches: the speed limit
  covers the whole road, and a tunnel under water needs its ends placed low.
- The lane-change ban (`no_lane_changes`): traffic changes lanes now and a
  traffic lane can forbid it (`Lane.NoLaneChange`, set with
  `TrafficNetworkBuilder.SetNoLaneChange`), but the road lanes do not yet
  say which stretch is in a tunnel (#227). Longer gaps in tunnels are open.
- Dangerous-goods categories, fire events, tunnel closures for works.
- Shafts and cross-passages are counted and priced but not yet drawn or
  placed as works on the surface.
