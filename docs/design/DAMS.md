# Dams and reservoirs design

How dams and the reservoirs behind them work, for electricity, drinking
water, irrigation and flood control. Proposed on 24 November 2026; open
points are marked **Open**. Issues: #392 to #401 (table at the end).

## Where things stand

- The map's water is fixed for the whole game (`IWaterSource` in
  `Core/Terrain/WaterSource.cs`: "it does not change in play"); water that
  changes in play goes in a layer over it (#392, built). Reservoirs
  imported from OpenStreetMap (`landuse=reservoir`, see
  [MAPS.md](../MAPS.md)) are lakes; the dam that holds them is not an object.
- River flow is one figure a month for the whole map
  (`StandInClimate.RiverFlowPermille`). It drives the two producers with
  `OutputProfile.RiverFlow` in `UtilityCatalog.cs`: `power.small_hydro`
  (2 MW) and `water.river_works` (200 L/s), fixed-size buildings placed near
  fresh water (`SiteRequirement.FreshWater`).
- What a dam plugs into already exists or is designed: power and water
  networks with ownership by ruleset ([networks](NETWORKS.md)), geology
  ([GEOLOGY.md](../GEOLOGY.md)), weather (`WeatherNow`, [SKY.md](../SKY.md)),
  contested projects and expropriation ([politics](POLITICS.md)), canals and
  levees (#38), solar farms (#42), wind farms (#43).

## One dam tool, purposes as parts (proposed 24 November 2026)

A dam is a wall and the reservoir behind it. What it is for comes from the
parts added to it, in any mix: a powerhouse, a drinking water intake, an
irrigation outlet, flood space, a lock, a fish pass. One reservoir can serve
several purposes at once, as most real ones do.

## Water that changes in play (#392)

- A play-time water layer sits over the map's fixed water. Each body in it
  (a reservoir, later a dug canal or basin) has one flat surface level that
  rises and falls. Where both layers have water, the play-time level wins.
- A body's wet area at a level is the connected ground below that level,
  behind its barrier, worked out again when the level moves by a step (about
  0.25 m) or the ground changes.
- A level-to-volume table per body, computed from the terrain, turns volume
  into level and back.
- Water is drawn at the current level; ground between it and the full level
  shows as bare bank.
- Not a fluid simulation. Moving flood water belongs to the flood simulation
  (#344), which can draw through the same layer.

**Built (27 November 2026).** `Core/Terrain/PlayWater.cs`, reached as
`TerrainMap.PlayWater`; how it works is in [MAPS.md](../MAPS.md), "Water
that changes in play". The wet area at every level comes from one priority
flood (each sample's fill level), so the level can move each step without
working the area out again; the 0.25 m step only paces redrawing. What the
later issues build on:

| For | Use |
| --- | --- |
| #394 making a reservoir | `PlayWater.Add(WaterBodyKind.Reservoir, seed, extent, fullLevel, level, barrier)`: the wall's samples as the barrier, the crest or spillway sill as the full level; `Table.FullVolume` and `Table.AreaAt` for the preview; `SetBarrier` and `SetFullLevel` when the wall is redrawn or raised |
| #395 the water account | Keep the volume; `SetVolume(id, m3)` sets the level; `Table.AreaAt(level)` for rain on and evaporation from the surface; `Table.Bottom` is dead storage's floor |
| #396, #397, #398 intakes and outlets | `TerrainMap.WaterSurfaceAt` and `WaterDepthAt` at the intake; `WaterBody.Level` for the head |
| #399 what is drowned | `FillLevelAt(i, j, out owner)` below `FullLevel`; `BankSample` shows what lies bare when the level is low |
| #401 floods, dam break | `WaterBodyKind.Flood` bodies through the same layer; `Remove` empties a reservoir |

## Rivers carry real flow (#393)

- Each stretch of river has its own flow, from rain and snowmelt over the
  land that drains to it (its catchment, worked out from the terrain and the
  river lines, which already point downstream), with a delay for water held
  in the ground.
- Rivers entering from beyond the map get an inflow at the edge: the real
  river's mean flow and seasons when known, else an estimate from its size.
- Flows add up downstream. Reservoirs hold water back; intakes take it out;
  effluent and outfalls put it in.
- Producers with `OutputProfile.RiverFlow` read the flow at their own site,
  so a small stream can no longer supply as much as a big river.

## Building a dam (#394)

- **Draw** the wall's line from bank to bank (straight, or curved for an
  arch) and set the crest height.
- **Preview** before paying: the wall (length, height, material), the
  reservoir at full level (area, volume, how far upstream it reaches), what
  it would drown, cost, time to build and to fill, and what each purpose
  would yield.
- **Type from the site.** Geology and the valley's shape decide what is
  allowed:

  | Type | Where | Notes |
  | --- | --- | --- |
  | Embankment (earth or rockfill) | Wide valleys, weak ground | Much material; can wash away if overtopped |
  | Concrete gravity | Sound rock under it | Heavy, robust |
  | Arch | Narrow gorge, strong rock on both sides | Least concrete; from the 1930s (#31) |
  | Weir | Any river | Low, no storage; for run-of-river plants and intakes |

  The game suggests the cheapest type that fits; the player may choose
  another allowed one.
- **Every dam has** a spillway (floods pass without going over the top) and
  a bottom outlet (keeps the river flowing, empties the reservoir). A road
  may run along the crest.
- **Built in stages over years** (river diverted, foundations, the wall
  rises), then the reservoir fills at the pace of the river, often over more
  than one wet season.
- **Who may build** follows the ruleset's `networks` ownership table, as for
  other generation: big dams are usually the state's; the municipality builds
  weirs, small town water dams and irrigation ponds. God mode builds
  anything.

## The reservoir as a water account (#395)

Each step (about a game hour) the stored volume changes by:

- **in:** river inflow, rain on the surface, water pumped up (pumped
  storage);
- **out:** turbine release, drinking water, irrigation, evaporation (hot,
  dry, windy weather), the minimum flow the river below must keep, and spill
  when full.

The level follows from the volume. Below the lowest intake nothing more can
be taken. The river below carries what the dam lets out, not the natural
flow, so dams on one river form a chain.

**Operating rules**, set by the player or left automatic:

- the order of purposes when water is short (default: drinking water,
  minimum river flow, irrigation, power);
- a target level for each month (lower before the wet season for flood
  space, full by early summer);
- how much to generate at peak hours against saving water.

The minimum river flow is a ruleset rule; going below it costs fines and
harms the river.

## Purposes

### Electricity (#396)

- A powerhouse at the foot of the wall, or down the valley fed by a
  penstock for more height, with a transformer to the grid (as #42, #43).
- Power (kW) = 9.81 × flow (m³/s) × height (m) × efficiency (about 0.9). A
  low reservoir makes less power from the same water.
- Three kinds: **run-of-river** (on a weir; `power.small_hydro` becomes its
  smallest plant), **storage** (dispatched to peaks, unlike sun and wind),
  **pumped storage** (spare power pumps water up, about three quarters comes
  back; from the 1960s).
- Turbines by site: Kaplan (low head, large flow), Francis, Pelton (high
  head, small flow).
- Covers the large hydro part of #247 and the pumped-hydro part of #248.

### Drinking water (#397)

- An intake tower at a chosen depth feeding treatment works and a trunk
  main. Stored winter water covers the summer, when a plain river intake
  (`water.river_works`) falls to about a third.
- A high reservoir supplies by gravity, through the existing pressure model.
- Shortage policies (no garden watering, lower pressure at night) before
  taps run dry; a protection zone around the reservoir against pollution.

### Irrigation (#398)

- An outlet into irrigation canals (the non-navigable canals of #38),
  serving an irrigation district of farmland.
- Demand follows crops, season and weather; irrigated land yields more and
  can grow irrigated crops. Needs farming (#310).

### Flood control (#401)

- Space kept empty before and during the wet season holds back flood peaks.
- The spillway is sized for a flood of a chosen rarity (100, 1 000 or
  10 000 years); gates allow releases ahead of a forecast flood, with a
  warning of what the release would flood below.

### Others

- A lock for boats (with navigable canals, #38), a fish pass, beaches and
  boating on the reservoir (land value, tourism).

## What a reservoir drowns (#399)

- The preview lists what lies below the full level: homes and people,
  businesses, farmland and forest, roads, railways, lines and pipes,
  heritage, protected nature.
- Land is bought or expropriated (#324); residents are resettled before
  filling, in homes elsewhere or a new village (as Aldeia da Luz for
  Alqueva). Roads, railways and lines must be moved or are lost.
- A dam is a contested project (#315): assembly vote, sides for and against.
  Flooding protected land needs the protecting tier to agree.
- Drowned villages and roads show again on the banks when the level is low.

## Real maps (#400)

OpenStreetMap `waterway=dam` and `waterway=weir` are imported as working
dams, joined to the water they hold back; crest from the reservoir level;
type and purposes from tags when present. Large dams belong to the state or a
company by the ruleset. Landmark dams (Grande Dixence in
[LANDMARKS.md](../LANDMARKS.md)) work as dams.

## Safety (#401)

- Overtopping by a flood larger than the spillway: concrete usually
  survives, embankments wear away and may break.
- Failure from an earthquake (by geology and the dam's date), poor upkeep
  and missed inspections, or a landslide into the reservoir.
- A dam break releases the stored water as a flood wave down the valley, a
  realistic but very rare disaster (also in god mode). Warning sirens and an
  evacuation plan (#357, #358) are part of the dam's upkeep.

## Open

- **Open:** sediment slowly filling reservoirs over decades, and water
  quality in reservoirs (algae in hot summers). Not in the issues yet.
- **Open:** whether invented maps get generated dams and reservoirs.

## Issues and order

| Issue | What | Milestone | Needs |
| --- | --- | --- | --- |
| #392 | Water that changes in play | M6 | none |
| #393 | River flow from each catchment | M6 | none |
| #394 | Drawing and building dams | M6 | #392 |
| #395 | Reservoir water account and operating rules | M6 | #392, #393, #394 |
| #396 | Hydropower: run-of-river, storage, pumped storage | M6 | #395 |
| #397 | Drinking water from reservoirs | M6 | #395 |
| #398 | Irrigation | M6 | #395, #38, #310 |
| #399 | What a reservoir drowns; approval | M7 | #394, #315, #324 |
| #400 | Real maps' dams become working dams | M6 | #394 |
| #401 | Flood control and dam safety | M9 | #395, #344 |

#392 to #397 make a working dam for power and water. #398, #399 and #401
wait for farming, politics and floods; #400 can follow #394 at any time.
