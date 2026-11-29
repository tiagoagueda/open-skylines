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
- River flow was one figure a month for the whole map
  (`StandInClimate.RiverFlowPermille`); since #393 each stretch of river
  has its own (below), and the monthly figure is left for maps without river
  lines and for rivers coming in from beyond the map. It drives the producers with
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

**Built (28 November 2026).** `Core/Terrain/RiverFlow.cs`, run by
`Simulation/Utilities/RiverFlowSession.cs` from the utility solve and saved
in `utilities.river-flow`; how it works is in [MAPS.md](../MAPS.md), "River
flow". What the later issues build on:

| For | Use |
| --- | --- |
| #394 placing a dam | `RiverFlowSession.ReachAt(x, z, reach)` (or `RiverFlow.ReachAt`) finds the stretch the wall crosses; `Reach(r).UpstreamM2` is the land above it, `YearlyMeanM3s` and `LowestM3s` size the spillway and the plant |
| #395 the water account | Each step, `Reach(r).InflowM3s` is what reaches the reservoir (from upstream, the edge, its own land, less intakes); `RiverFlow.SetRelease(r, m3s)` sets what the dam lets out from the next step, and the stretches below carry that; `ClearRelease` when the dam goes. `RiverFlow.Revision` moves each step |
| #396, #397, #398 intakes and outlets | `RiverIntakes.Permille` for a plant on a free river; water taken and put back goes through `RiverFlowSession.SetExchanges` (`RiverExchange`, m³/s; takes are cut to what there is, `TakenM3s`) |
| #344, #351 floods and droughts | `FlowM3s` against `YearlyMeanM3s` and `LowestM3s` per stretch |

The whole stretch's land counts as above a dam on it; a dam in the middle
of a long stretch is a simplification for now.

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

**Built (28 November 2026).** The planning and the dams' life are pure
code in `Core/Terrain/Dams.cs`; the game's dams live in
`Simulation/Utilities/DamSession.cs`, saved in `utilities.dams` (see
[SAVES.md](../SAVES.md)); the tool is `Presentation/Utilities/DamTool.cs`
(water menu, "Dam and reservoir"), the walls are drawn by `DamView.cs`.

- **Drawing.** Click the wall's line from bank to bank (more points for a
  curve), Enter fixes it; Page Up and Page Down set the crest (Shift: 5 m),
  T cycles the type (or the cheapest that fits); Enter builds. The game
  carries each drawn end on (up to 400 m) until it meets ground above the
  crest, so the wall always reaches the banks.
- **Worked out from the ground** (`DamPlanner.Plan`): the wall's samples,
  4-connected so no water slips through on a diagonal; the bed (lowest ground
  under it) and the height above it; which side is upstream (against the
  river's flow at the wall, else the side whose valley floor rises); the
  reservoir at full level on a scratch `PlayWater` over the same grid (seed
  just upstream of the bed, extent up to 8 km round it); refused when water
  would run round the wall's ends, when nothing is held, or when the ends do
  not reach the banks.
- **Types from the site.** The geology (`IGroundModel.DigClassAt`, read to
  40 m under the standing wall and its abutments) gives the depth to rock
  and to hard rock. Embankment: anywhere (slopes 1:2.5 and 1:2, 8 m crest,
  a 2 m cut-off trench). Concrete gravity: rock within 12 m (dug to rock and
  a metre into it), from 1850 (masonry first). Arch: hard rock within 6 m
  under it and at both abutments, a gorge at most 5 times as long as high,
  from 1930. Weir: at most 6 m high, its full level its crest. The cheapest
  allowed is suggested; the player may pick another allowed one.
- **Cost and time** (`DamDesign`, today's euros): the wall's material
  (embankment 15 EUR/m³, gravity 150, arch 260, weir 200) plus a tenth for
  the spillway and bottom outlet, the foundation dug (10, 30 or 60 EUR/m³ for
  soil, soft and hard rock) and a fixed 3 million (weir 0.5) for the
  diversion and outlets. Building: 90 days to lead the river round (weir
  20), the foundation at 2 000 m³ a day, the wall at 6 000 m³ a day for an
  embankment (concrete 1 000, arch 600, weir 400). Upkeep 0.5 % of the cost
  a year, a monthly line "Dams: upkeep" on the budget.
- **Preview** (the hint and `DamView`): the reservoir at full level drawn as
  water, the wall's line, length, height, material, area, volume, reach
  upstream, cost, days to build, days to fill at the river's mean flow, and
  what it would drown (`DamSession.Drowned`: buildings, households and
  people, roads, railways, utility facilities, protected land), and whether
  it is the state's to build.
- **Who builds** (`BuildDamCommand`, an `IWorldGovernedCommand`): a large
  dam (ICOLD: 15 m or more, or 5 m and over 3 million m³) where the ruleset
  gives both water sources and generation to the state needs `state.grid`
  (god mode) and is the state's money; everything else needs
  `utilities.build` and is paid from the water sources' budget (or the
  concessionaire's). The scenario editor's dams stand finished and full.
  Refused on protected land, over buildings, where another reservoir already
  reaches, or within 40 m of another dam's wall.
- **Built in stages** (`Dam.StageAt`, `WallShare`): diverting, foundations,
  the wall rising (drawn rising in `DamView`); then the reservoir body is
  made, empty, and fills.
- **The minimal water account** (`DamWorks.Step`, each utility solve, after
  the rivers): inflow is the river stretch at the wall's `InflowM3s` (without
  river lines, a stand-in mean from a catchment twenty times the reservoir's
  area at 300 mm a year, times the season); the dam lets out the smaller of
  the inflow and a tenth of the mean flow (a stand-in minimum flow), keeps the
  rest, and spills everything once full (`RiverFlow.SetRelease` on the
  stretch; cleared while building and when the dam goes).
- **Removing** (`RemoveDamCommand`): a dam still being built goes at once; a
  finished one empties through the bottom outlet (at least twice the mean
  flow, or the whole volume in 120 days), then goes with its reservoir.
  A dam the state keeps (`DamSession.StateOwned`: a large one where the
  ruleset gives the state generation and water sources) needs the state's
  permission (`state.grid`, god mode; the scenario editor may), any other
  the town's `utilities.remove` (`DamDesign.RemovePermission`, issue
  #827). The command asks about the very dam it would remove, and the dam
  tool's remove mode says so in its hint before the click. A dam break is a
  separate thing (`BreakDamCommand`, `state.grid`; the disasters).

What the later issues build on:

| For | Use |
| --- | --- |
| #395 the water account | Replace the account in `DamWorks.Step` (or call it with your own `river` and `setRelease`): `Dam.VolumeM3` is the store, `PlayWater.SetVolume(Dam.BodyId, v)` sets the level, `Dam.InflowM3s` and `ReleaseM3s` the last step's flows; `DamSession.ReachOf(dam, flow)` is the stretch at the wall. (#395 built the full account and the chain of dams on one stretch, below) |
| #396, #397, #398 parts | Find a dam by its wall: `DamWorks.At(x, z, within)`; `Dam.BodyId` for the water's level (`WaterBody.Level`, the head over `Dam.BedLevel`); `Dam.Stage` (`Operating` once full) |
| #399 what is drowned | `DamPlan.Drowns(i, j)` / `Drowns(x, z, y)`, `PlayWater.CellsOf(body)`, `DamSession.Drowned` (a first count; the list, land purchase and approval are yours) |
| #400 real maps' dams | `DamPlanner.Plan` with the OSM wall line and the reservoir's level as crest plus freeboard; `DamWorks.Add(plan, startMs, startFull: true)` |
| #401 safety | `Dam.Type`, `HeightM`, `Large`, `VolumeM3`; `DamWorks.Remove` empties first; a break would remove the body and send a `Flood` body down the valley |

**A crest road** (issue #582): B over a finished dam in the dam tool (the
road tool's bridge key; not R, which rotates in other tools, #485) builds
a road along its crest (`Dam.CrestRoad`): from bank to bank over the wall's
ends (which always meet ground above the crest), 10 m onto each bank so it
joins the roads there, through the wall's middle point when it was drawn
curved. It is an ordinary road (`BuildRoadCommand`, the default cross-section,
priced and permitted as any road) on an even grade on structures (the road
tools' elevated mode), so it rides the crest; the reservoir never reaches it.
The road tool does the same by hand: draw from one bank to the other over the
wall in the elevated mode.

Not yet: curved arch geometry beyond the drawn points, the
lock and fish pass,
removal costs, and terrain under the wall is not reshaped (the wall is a
structure drawn over it).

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

**Built (28 November 2026).** The account is `DamWorks.Step` in
`Core/Terrain/Dams.cs`, run by `DamSession.Step` from the utility solve
(after the rivers) with the weather (`DamWeather`: rain, temperature,
humidity, wind from `WeatherNow`); saved in `utilities.dams` version 2
(version 1 saves read with the default rules). Each step, for a built dam:

- **In:** the river (`Reach(r).InflowM3s`, or the upper dam's release in a
  chain, or the stand-in without river lines) and rain on the surface
  (`RainMmPerHour` × `WaterBody.Area`). Rain on the reservoir is counted on
  top of the land's runoff: a small double count, accepted.
- **Out, first:** evaporation (`DamWeather.EvaporationMmPerDay` × area: about
  7 mm a day on a hot dry summer day, 1 mm in winter) and seepage
  (`DamDesign.SeepagePerDay`: an embankment 2e-5 of the store a day,
  concrete a quarter; it reaches the river below).
- **Then the purposes in the dam's order** (`DamRules.Order`, default
  drinking water, minimum flow, irrigation, power): the minimum flow is the
  ruleset's share of the river's mean flow, never more than comes in, through
  the bottom outlet (it may use the dead storage); each draw (`DamDraw`)
  takes what it asks down to its intake level or the dead storage
  (`DamRules.DeadPermille`, 5 % of full). Turbines get
  `PowerBelowTargetPermille` (half) of what they ask when below the target or
  saving water, and nothing during first filling.
- **Then the rules:** automatic and flood-space modes release what came in
  above the target at once and what stood above it over `RuleDays` (5),
  through the outlet (at least twice the mean flow); manual releases the
  player's flow (the minimum counting within it); conserving releases nothing
  more. Above full level the rest spills.
- **The rule curve** (`DamRules.TargetAt`): a target for the first day of
  each month, thousandths of full, interpolated by day; default 85 % in
  winter, 95 % in April, full in May and June, down to 80 % in October and
  November (flood space). `FloodSpace` mode caps it at 70 %. Northern
  hemisphere only for now.
- **First filling:** the outflow is the minimum flow only (and spill);
  drinking water and irrigation may draw above the dead storage. The dam is
  `Operating` once it reaches the target of the day (or full).
- **The river below** gets minimum flow + turbines + releases + spill +
  seepage (`Dam.ReleaseM3s`); drinking water and irrigation leave the river
  system (their return flows are #397's and #398's `RiverExchange`s).
- **Chains:** dams on one stretch are ordered by `DamWorks.AlongReach`
  (distance from its upstream end); each takes what the one above let out,
  and only the lowest sets the stretch's release (fixing #394's "last one
  set wins"). Dams on different stretches chain through the rivers, one
  river step later.
- **Minimum flow missed:** `Dam.ShortM3` gathers what the river below went
  without; `DamWorks.TakeShortfall` hands it over each new month and
  `DamSession` fines the municipality's dams (budget line
  `fines:river_flow`); `ShortDays` counts the days of the past year it
  happened (for #351 and river ecology).
- **Visible:** hovering a dam's wall with the dam tool (remove mode, or
  build mode before a line is started) shows `DamReadout.Describe`: level,
  volume and percent full against the target, the mode, inflow and each
  outflow, the river below, days of supply left at this use, a drought
  warning (`Drought`: 30 points below the target) and days short; then how
  full it was over the past year, a figure a month (`Dam.History`, a sample
  a day, 366 kept). M cycles the mode (`SetDamRulesCommand`). The `dam`
  console command lists the dams, shows one's account, and sets its mode,
  monthly targets, order of purposes and power share.

| For | Use |
| --- | --- |
| #396 hydropower | `dam.SetDraw(key, DamPurpose.Power, m3s)` each solve (its water goes on down the river); `DamDraw.SuppliedM3s` is what the turbines got; head = `WaterBody.Level - Dam.BedLevel`; `DamRules.PowerBelowTargetPermille` is the power-against-saving rule. Pumped storage puts water back up with a `DamPurpose.Pumping` draw (#396 built both, below) |
| #397 drinking water | `SetDraw(key, DamPurpose.Drinking, m3s, intakeLevel)`; `SuppliedM3s` back; `Dam.DaysOfSupply` and `Drought` for shortage policies |
| #398 irrigation | `SetDraw(key, DamPurpose.Irrigation, m3s)`; `ClearDraw(key)` when the outlet goes |
| #401 flood control | `DamMode.FloodSpace`, `DamRules.SetTarget(month, permille)`, `SpillM3s`; the outlet capacity in `StepOne` |
| #351 droughts | `Dam.Drought`, `ShortDays`, `History(daysAgo)` |
| the ruleset | `rivers = { minimum_flow = 0.1, minimum_flow_fine = 0.05 }` ([RULESETS.md](../RULESETS.md)), `UtilityRules.Current.Rivers` |

A reservoir falling into its drought warning posts "Reservoir drought warning"
(how full it is and the days of supply at this use), and "Reservoir
recovering" once it is back (issue #581, `DamSession.NotifyDrought`), with
hysteresis (`DamDesign.DroughtNotice`, `Dam.DroughtNoticeAfter`): the notice
starts when the reservoir falls 300 ‰ below its target and ends only once it
is back 50 ‰ above that threshold (`DroughtRecoverPermille`), or out of use,
so a reservoir hovering at the threshold posts once. The dams whose notice
stands are saved with the dams (`utilities.dams` version 3; older saves take
them from the reservoirs' state, posting nothing).

The dam's info (`DamSession.Describe`) shows its
stage, level and volume against the target, the operating mode, the order
the purposes are served in when short (`DamReadout.Order`), inflows and
outflows, the days of supply, the drought warning (and while its notice
still stands), what a real map's dam is mapped with, the past year, its
safety (with the last landslide wave over the crest and an inspection
waiting) and the land it drowns. The dam tool shows it on hover; with no
tool in hand a click on the wall opens the dam's own card in the Selected
slot (issue #581, `UI/Inspect/DamInspector.cs`; docs/UI.md, "Inspecting"):
how full against the target, the level and the days of supply on top, then
tabs for the water account (each inflow and outflow, the order of the
purposes, and buttons for the operating mode and the spillway's gates, the
same `SetDamRulesCommand` as the tool's M and Y), the past year drawn as a
chart (how full, a point every few days, the days the river below went
short marked), and every line of `Describe`. Its river's card
(`RiverInspector`) links to it, and its Lens is the river flow map mode
(MAPS.md, "River flow"), where the river carries on across the reservoir
and each dam is marked.

Not yet: natural lakes with the same account;
southern-hemisphere rule curves.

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
  #247 defined the plant: `power.large_hydro` (40 MW, `OutputProfile.Reservoir`),
  dispatched in the merit order with its ramp; its water comes from the
  hook `PowerPlants.ReservoirWater(x, z, riverPermille)` (thousandths of its
  rating), a lake's season until #396 points it at the dam's reservoir.
  #248 defined pumped storage: `power.pumped_storage` (40 MW, 320 MWh, 78 %
  round trip, `OutputProfile.Storage`, see "Battery and pumped-hydro
  storage" in [NETWORKS.md](NETWORKS.md)), charged from cheap surplus and
  given back in the merit order, its charge saved. #396 points the hook
  `PowerStorage.EnergyRatingWh(x, z, type)` (what it can hold, Wh) at the
  upper reservoir, and ties the stored energy to the water in it.

**Built (28 November 2026).** The rules are pure code in
`Core/Utilities/HydroPower.cs`; `Simulation/Utilities/HydroSession.cs` and
`UtilitySystem.Hydro.cs` run them in the utility solve, saved in
`utilities.hydro` (see [SAVES.md](../SAVES.md)).

- **The powerhouse is the plant.** A `power.large_hydro`,
  `power.small_hydro` or `power.pumped_storage` placed within 800 m of a
  dam's wall (`HydroPower.PowerhouseReachM`, plus half its size) works at
  that dam (`HydroSession.Link`, each solve); it joins the grid through its
  transformer point as any plant. Away from every dam the plants keep their
  stand-ins (large hydro a lake's season, small hydro the free river's
  flow, pumped storage its type's 320 MWh), so older towns keep working.
- **Head and flow.** Head = the reservoir's level less the tailwater: the
  dam's bed, or the powerhouse's own ground where it stands lower down the
  valley (a penstock gives more head). Power = 9 810 × flow × head ×
  efficiency (`HydroPower.Watts`, `FlowFor`). The turbine comes from the
  head at full level (`TurbineFor`: Kaplan under 30 m, 90 %; Francis to
  300 m, 92 %; Pelton above, 90 %); the plant's rating at that head sets
  the largest flow (`HydroSite.MaxFlowM3s`), so a low reservoir gives less.
- **Storage (large hydro).** `PowerPlants.ReservoirWater` at a dam is
  `HydroPower.ReservoirPermille`: the largest flow or the water the account
  lets the turbines have (`TurbineWaterM3s`: none while it first fills or
  is emptied; the live water over an hour plus what comes in; halved by
  `PowerBelowTargetPermille` when saving or below target) across the head
  now, then the plant's ramp as before. Its merit is the water value
  (`WaterValueCentsPerMwh`): nought when spilling or 2 points or more above
  its target (better through the turbines than the outlet), €15 a MWh at
  the target, rising to 1.1 times the grid's price 10 points below and 1.5
  times at 30, so a low reservoir only meets peaks the grid connections
  cannot.
- **Run-of-river (small hydro).** At a dam (a weir, or a storage dam's
  compensation flow) its share is what the dam let down the river, less
  seepage, up to its largest flow, across the head (`RunOfRiverPermille`);
  it draws nothing of its own. While the dam is built the river runs free
  and the plant reads it as before.
- **Pumped storage.** At a dam `PowerStorage.EnergyRatingWh` is the live
  volume (full less dead storage) across the head at full level, generated
  back, and the energy it holds (`PowerStorage.StoredWhAt`) is the water
  above the dead storage across the head now: rain and the river fill it
  too. Its discharge is capped by the same turbine water
  (`PowerStorage.DischargeLimitW`). Charging pumps
  (`HydroPower.PumpFlowM3s`) into the reservoir: a `DamPurpose.Pumping`
  draw that the account adds in each step (`Dam.PumpedM3s`), taken from the
  river at the dam (a `RiverExchange`, so the stretch below carries less;
  the take is cut to what there is, the lift is not). Each way loses the
  square root of the round trip (78 %, so 88 % each way).
- **The account follows the power.** After the power solve
  (`UtilitySystem.KeepHydro`, before the rivers' exchanges) each plant's
  output is turned into the turbine flow across the head now and set as
  its dam's `DamPurpose.Power` draw (`hydro:<x>,<z>`), its pumping as a
  `pump:<x>,<z>` draw; the dams' next step lets that water down the river.
  A plant that goes loses its draws (`HydroLedger.End`).
- **Visible.** The dam's readout (the dam tool's hover, the `dam` command)
  adds a line: output now, head, turbine flow and kind, energy this year
  and last, water released for power this year; and pumping when it has.
  Ownership is the plants' own (`power_generation` in the ruleset's
  `networks` table).

Not yet: the powerhouse is not drawn as a part of the dam (it is the plant
placed near the wall) nor tied to a particular dam when two walls are in
reach (the nearest wins); `power.small_hydro` is not yet limited to weirs;
pumped storage's lower reservoir is the river at the dam (not a second
reservoir or dam), and its turbines are halved below the rule curve like
any other (set its dam to manual to swing it freely); pumped storage is not
gated to the 1960s (#31); turbine units are not chosen one by one.

### Drinking water (#397)

- An intake tower at a chosen depth feeding treatment works and a trunk
  main. Stored winter water covers the summer, when a plain river intake
  (`water.river_works`) falls to about a third.
- A high reservoir supplies by gravity, through the existing pressure model.
- Shortage policies (no garden watering, lower pressure at night) before
  taps run dry; a protection zone around the reservoir against pollution.

**Built (28 November 2026).** The rules are pure code in
`Core/Utilities/ReservoirIntakes.cs`; the game's side is
`Simulation/Utilities/ReservoirWaterSession.cs` (with
`UtilitySystem.Reservoirs.cs`), the policy and stage saved in
`utilities.reservoir-water` (see [SAVES.md](../SAVES.md)).

- **The tower.** `water.reservoir_intake` ("Reservoir intake tower, raw water,
  500 L/s", water sources layer, `SiteRequirement.Reservoir`): placed by a
  dam's wall or on ground its reservoir covers when full
  (`ReservoirIntakes.Find`, within 150 m of its edge), so it stands out in
  the water as the level falls. Raw water, so it feeds a treatment works
  (#237) and on into the mains; the works and the tower's pumps need
  electricity, as other water plants. A `water.lake_intake` standing on a
  dam's reservoir draws on the dam the same way (by a natural lake it keeps
  its lake's season).
- **Supply.** Each utility solve the tower may give what the network asks,
  up to its capacity and what stands above its lowest offtake over the solve
  (`AvailableMlPerS`); after the solve what it gave becomes its draw on the
  dam (`Dam.SetDraw(key, DamPurpose.Drinking, m³/s, intakeLevel)`, key
  `water@x,z` from its position), which the next step of the water account
  takes in the dam's order of purposes. Nothing while the dam is building or
  emptying; nothing once the water is below the intake or at the dead
  storage. A tower whose dam is gone gives nothing. Draws of intakes no
  longer there are cleared.
- **Offtakes.** The lowest offtake is the dead storage's level unless set
  (`intake <dam> <level>`, `SetIntakeLevelCommand`; between the bed and the
  full level); the tower has offtakes every 5 m above it and draws from the
  highest at least 2 m under the surface (`ActiveOfftake`, shown in the
  readout; water quality by depth is not modelled yet).
- **Head.** The source stands at the higher of the reservoir's level and the
  tower's own pumping head (10 m over the ground): a high reservoir supplies
  by gravity through the pressure model (the treatment works still pumps to
  its own head).
- **What it can promise** (`FirmYieldM3s`): the river's lowest flow (the
  stretch's `LowestM3s`, else the stand-in mean at the driest month's
  share) less the minimum flow passed on, plus the active storage over a
  183-day dry season, less evaporation (5 mm a day over 70 % of the full
  surface) and the dam's irrigation. Shown in the dam's readout
  (`DamSession.Describe`, the `dam <id>` command) with the intakes' demand,
  what they got, and the offtakes.
- **Shortage.** The city's drought policy (`rationing auto|off|restrict|severe`,
  `SetWaterRationingCommand`, `utilities.operator`): automatic restrictions
  (no garden watering, buildings use 90 % of their water) when a working
  reservoir with drinking water draws would last under 180 days at the last
  step's use (`Dam.DaysOfSupply`) or shows the drought warning; severe
  (lower pressure at night, 75 %) under 60 days; each lifted only at 1.5
  times its threshold. City-wide: the worst reservoir sets it.

Not yet: the protection zone around a drinking water reservoir (polluting
land uses and outfalls upstream raising treatment cost; today the intake
reads #114's river pollution at its site like any surface intake), the
tower drawn as a part of the dam and the firm yield in the dam tool's
preview before building, a state or regional reservoir reaching the city as
a bulk connection (ownership follows the water sources layer as for any
intake), rationing per network instead of city-wide, a notification and an
info-panel control for the policy, and the treatment works using less power
under gravity.

### Irrigation (#398)

- An outlet into irrigation canals (the non-navigable canals of #38),
  serving an irrigation district of farmland.
- Demand follows crops, season and weather; irrigated land yields more and
  can grow irrigated crops. Needs farming (#310).

**Built (28 November 2026), first version.** `Core/Farming/Irrigation.cs`
(`IrrigationScheme`, `Irrigation`, `IrrigationWorks`, tested in .NET by
`IrrigationTests`), `Simulation/Zoning/IrrigationSession.cs` (run by
`FarmingSystem` around the fields' day; saved in `farming.irrigation`),
`BuildIrrigationCommand` / `RemoveIrrigationCommand` and the `irrigation`
console command ([COMMANDS.md](../COMMANDS.md)). The player draws one with
the "Irrigation canal" tool in the water menu (issue #569, `PathToolsHud`):
the first click at a dam (within 150 m of it) gives an outlet at that dam,
anywhere else an intake on a river; then the canal's course, Enter builds,
and the length and price show as it is drawn (`IrrigationSession.Plan`).
Schemes are drawn on the map as light blue bands (`NetworkLinesView`), and
"Remove an irrigation canal" removes the scheme clicked.

- **A scheme** is an outlet at the foot of a dam's wall (taking from
  partway up it: `OutletLevel` = bed + half the height) or an intake on a
  river (within 150 m of a river line), and a main canal drawn as a line of
  points from it (at most 30 km). Its **district** is the farm fields within
  its reach of the canal (300 m, 50 to 1000): each field belongs to the
  first scheme by id that reaches it. Fields higher than the outlet are
  pumped, up to 60 m (`MaxLiftM`); higher ones are out of reach.
- **Demand** (`IrrigationWorks.Plan`, each day from the day's weather):
  for each field, the crop's water use, reference evapotranspiration
  (`Et0MmPerDay`: 0.2 mm a degree of the day's mean + 0.4, none at freezing,
  about 5 mm on a 25 °C day; colder fields by their height) times the crop
  coefficient for its stage (`CropCoefficient`: sown 0.5, growing 0.9 to
  1.15, ripe 0.3, bare 0), less 80 % of the day's rain; times its area, over
  the canals' efficiency (75 %). Nothing in cold or rainy weather or on bare
  fields; most in hot, dry months.
- **The water:** a reservoir scheme asks it of its dam as a steady flow
  (`SetDraw("irrigation:<id>", DamPurpose.Irrigation, m3s)`), taken in the
  dam's order of purposes (after drinking water and the minimum flow by
  default) down to the dead storage; the next day `TakeSupply` reads what
  the draw got (`SuppliedM3s`). A river intake takes up to half of what the
  river carries above its minimum flow (`RiverTakePermille`), as a
  `RiverExchange` from the utility solve (`IrrigationSession.AddRiverTakes`).
  Irrigation water is used up as far as the river goes: no return flow to
  the river yet. **The ground water** gets some back (issue #583,
  `Irrigation.Recharge`, added to the utility solve's pumping as negative
  flows by `IrrigationSession.AddSeepage`): 80 % of the canals' losses seep
  in, and 10 % of what reaches the fields percolates below the roots, spread
  along the canal by the length of each stretch, from what the source gave
  on the last day (saved), so the table rises along a working scheme. The
  groundwater map mode draws each scheme's canal over the table, wider where
  more seeps back a kilometre, dim when it gave nothing (`UtilityView`).
- **Shortage:** every field of a scheme gets the share of the demand it
  was given (`SharePermille`); see "Irrigation" in [FARMING.md](FARMING.md)
  for what it does to the crops.
- **Money:** building costs 50 000 for the works plus 250 a metre of canal
  (`CostCents`), from the water sources' budget; upkeep is 1 % a year
  (`Irrigation: upkeep`, monthly). The farms pay a fee of 0.03 a m³
  delivered (`fees:irrigation`, income); the pumps cost 0.0006 a m³ lifted a
  metre (`utilities:irrigation_pumping`). Booked daily, fractions of a cent
  carried.
- **Deterministic and saved:** schemes and fields in id order; the
  scheme's last day is saved, its draw with the dam.

Not yet: canals as a network (they are lines in the save, each its own
scheme; #38), branches
and gates, the irrigation district drawn as a polygon, pumping stations
as buildings with power from the grid, who runs it by the ruleset (state,
municipality or an irrigators' association: the municipality now), the
fee taken from the farms' accounts (it is the municipality's income only),
an info panel (the console shows the area served and the water), return
flow to the river, small
farm ponds, rice and orchards.

### Flood control (#401)

- Space kept empty before and during the wet season holds back flood peaks.
- The spillway is sized for a flood of a chosen rarity (100, 1 000 or
  10 000 years); gates allow releases ahead of a forecast flood, with a
  warning of what the release would flood below.
- Built with dam safety (#401): design floods, spillways and flood routing
  through the reservoir are in "Safety (#401)" below, gates and the choice of design flood (#584) too.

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

**Built (28 November 2026), a first version.** The pure part is
`Core/Terrain/DamLosses.cs`; the game's part `Simulation/Utilities/DamClearing.cs`,
saved in `utilities.dam-clearing` (see [SAVES.md](../SAVES.md)).

- **The list** (`DamLosses`, from `DamClearing.Losses(em, plan)` for the
  preview or `Losses(em, dam)` for a built dam): buildings below the full
  level (those with homes and the homes, businesses and their jobs, floor
  area), households and people living there, roads and railways the water
  reaches (count and drowned length; samples more than 3 m under the ground
  are in a tunnel and stay dry, a bridge's deck above the water is safe),
  utility facilities, and the land: all of it, farmland and forest or other
  open land (from the land-use plan), protected nature, heritage and flood
  plain. The dam tool's preview shows it with the costs below and whether
  the dam goes to a vote. `DamSession.Drowned` is now its counts.
- **Costs** (`DamLossRules`, today's euros): land bought at 3 EUR/m²
  farmland, 1 EUR/m² forest and open land, 0.5 EUR/m² the rest; buildings at
  800 EUR/m² of floor; roads moved at 1 500 EUR/m, railways at 4 000 EUR/m,
  0.5 million per utility facility. These are added to the dam's cost when
  building starts (`BuildDamCommand`). Each household resettled gets a
  15 000 EUR grant, paid into its cash when its home is cleared (budget line
  `dams:resettlement`; the state pays for its own dams).
- **Approval** (`DamApproval`): a municipal dam that is large, or drowns
  buildings, homes, protected land or 10 ha of farmland or more, is a
  contested project (#315) put to the assembly: jobs, power and water and
  flood protection for it; housing, nature and the cost against, the
  valley's neighbours (within its reach upstream) hit hardest. It is built
  from its approved copy (`BuildDamCommand.AsApproved`, kept in saves as
  payload `utilities.dam`). Flooding protected nature or heritage is refused
  to the municipality: only the state, which protects it, can agree. The
  state's dams (the state's own decision) and god mode skip both.
- **Clearing** (`DamClearing.Step`, at the start of each utility solve):
  dams started in a game are kept in the book; ones set in the scenario
  editor or imported with a map (#400) stand as they are. Once the wall
  stands (the reservoir's outline exists, empty) a warning lists what goes;
  the buildings below the full level are demolished (households evicted
  with notice, the usual way, #266) and each household is paid once. The
  reservoir is held (`Dam.HoldFilling`: the whole river passes through)
  until nobody lives below the full level and every household paid has found
  a home or left; then it fills, with a notice. Since homelessness can last
  (#268), once only households still homeless hold it, it waits at most
  `DamLossRules.MaxRehousingWaitMonths` (12) calendar months, then fills
  anyway with a warning (they stay paid and homeless; `TimedOut` in the
  record). A building or home appearing below the water again restarts the wait. While it fills and after,
  roads and railways the water reaches are removed (journeys reroute), as are
  utility facilities and anything built below the water since. The dam's
  hover readout says where its clearing stands.

**What stays under the water** (issue #583). Each building the clearing or
the rising water demolishes leaves its foundations, and each road and
railway the water reaches leaves its bed (pieces of about 20 m on the ground;
viaducts and tunnels leave nothing): `DrownedRemain`, kept with the dam's
clearing (`DamClearingBook.AddRemain`, at most 4 000 a reservoir, saved in
format 3 of `utilities.dam-clearing`). `DamView` draws them as low stone
blocks and old road strips: under the water when it is high, on the bare
banks when it is low, as Vilarinho da Furna shows again in dry years. Gone
with the dam.

**The land's loss to the farms** (issue #583): farm fields the water
reaches lose their crop at every step it stands on them (`FarmFields.Spoil`),
so the farms' yield falls with the land; the fields are counted once each
(`DamClearingEntry.FieldsLost`, saved) and the dam's readout says how many.

**A new village for the resettled** (issue #583, as Aldeia da Luz for
Alqueva): N over a dam started in a game in the dam tool, then a click on its
site, chooses it (`ChooseDamVillageCommand`, `utilities.build` or
`state.grid` as the dam; `DamClearing.ChooseVillage`): above the reservoir's
full level by 3 m, within 6 km of the wall, for as many homes as households
live below the water (or, while the wall rises, below its full level within
the reservoir's reach) plus those resettled still without a home; its reach
is room for 600 m² a home (120 to 600 m round the site). Chosen again until
its homes are started. Then, as one project paid with the dam
(`dams:resettlement` for the municipality's, the state's own otherwise):
its land is planned residential and zoned for houses, a street is laid
across it (at half a moved road's price a metre), and homes are started on
its free plots, a few each step (`BuildingPlacement.Place`, 120 000 EUR a
home), until it has as many as wanted. The households the dam resettled and
still homeless move into its vacant homes first (in household id order, at
the homes' rents), so the reservoir fills sooner. Saved with the clearing
(`DamVillage`, format 3); the readout shows homes started and households
moved in.

Not yet: the downstream towns' gain and
loss counted in the vote beyond a flat figure; a separate warning just before
the water reaches each road as the reservoir fills; tiers of protection other than the state; the
farms' land itself taken out of their plots (their fields stay, drowned).

## Real maps (#400)

OpenStreetMap `waterway=dam` and `waterway=weir` are imported as working
dams, joined to the water they hold back; crest from the reservoir level;
type and purposes from tags when present. Large dams belong to the state or a
company by the ruleset. Landmark dams (Grande Dixence in
[LANDMARKS.md](../LANDMARKS.md)) work as dams.

**Built (28 November 2026).** Reading and joining are pure code in
`Core/Terrain/Import/OsmDams.cs`; the importer (`MapImporter.Import`) writes
the joined dams into the map folder as `dams.bin`, and the game places them
in `Simulation/Utilities/MapDamSession.cs` (saved in `utilities.map-dams`,
see [SAVES.md](../SAVES.md)).

- **Read** from the water's Overpass answer (`RealMapBuilder.OverpassWaterQuery`
  now asks for them; the cached answer is `water3_*.osm`, so maps built
  again download it afresh): `waterway=dam` lines, and areas as their long
  axis (the two vertices furthest apart); `waterway=weir`; `man_made=dyke`.
  Tags: `height` (metres or feet), `dam:type` (or `dam`, `structure`: arch,
  gravity, buttress, masonry, concrete, embankment, earth, rockfill), a weir
  always a weir; `name`. Still water a dam can hold: `natural=water` lakes,
  ponds and basins, and anything tagged `water=reservoir` or
  `landuse=reservoir` (rivers' areas hold nothing back). Hydro plants
  (`power=plant` + `plant:source=hydro`, `power=generator` +
  `generator:source=hydro`) are read for their centres.
- **Joined** (`OsmDams.Join`): each dam to still water within 50 m of its
  line, a tagged reservoir first, then the nearest; the water's level worked
  out as the water importer works it (`OsmDams.ComputeLevels`: the 20th
  percentile of the ground inside it), so the reservoir is at the level the
  map's fixed water shows; which side is upstream from which side of the
  wall's middle lies in the water (else the side the water's middle is on).
  Purposes (`MapDamPurposes`): power from `generator:source=hydro`,
  `plant:source=hydro`, `power=plant` on the dam or a hydro plant within
  1.5 km; drinking water from `reservoir_type` (or `usage`)
  `water_storage`/`drinking_water`/`water_supply` or `drinking_water=yes`;
  irrigation from `irrigation`; flood control from
  `flood_control`/`retention`. A dam with none only holds water. The
  purposes set its operating rules when it is placed (issue #582,
  `OsmDams.ApplyPurposes`, saved with the dam's rules): flood control only
  keeps its flood space all year (`FloodSpace`); a water store without
  turbines or flood duty saves its water (`Conserve`); the rest follow the
  rule curve; turbines without drinking water put power before irrigation
  when short. The parts its tags give it (a powerhouse, a drinking water
  intake tower, an irrigation outlet, flood control; `MapDamReadout`) are
  kept with what it was in OpenStreetMap (`utilities.map-dams`) and shown in
  its info panel. When the map's dams are placed, a mapped powerhouse
  becomes a hydro power station 60 m below the wall, of the hydro type
  nearest its mapped output (`plant:output:electricity` on the dam, else the
  largest `plant:`/`generator:output:electricity` of the hydro plants mapped
  near it, kept in `dams.bin` from its version 2; `MapDamReadout.PowerhouseFor`,
  on a ratio scale; `power.large_hydro`, 40 MW, when untagged or when the
  smaller type cannot stand there),
  which the hydro model links to the dam and runs on its water (#396), and a
  drinking water reservoir an intake tower (`water.reservoir_intake`) 60 m
  into the lake, drawing through the dam's account (#397)
  (`MapDamReadout.PartSites`, `MapDamSession.PlaceParts`): placed as the
  map's own, free, drawn with their models where the package has them; like
  any plant they work once lines or mains reach them. One that cannot stand
  there is logged and the readout keeps what the dam was mapped with. A dam with
  no water behind it (most weirs and dykes) is logged and left as it is.
- **Planned** (`OsmDams.Plan`, at the first utility solve of the game, with
  the river's mean flow at the wall when river lines give one): the full
  level is the mapped level and the crest the freeboard above it (a weir's
  crest is the level). Copernicus elevation is a surface model and shows the
  wall itself, not the valley under it, so the ground the wall stands on is
  read from the valley's cross-section 50 m below the wall (at least three
  samples), deepened so its lowest point is the crest less the `height` tag
  when there is one. The tagged type is asked for; when the ground the game
  knows does not allow it (an arch without hard rock, a weir over 6 m), the
  cheapest that fits, and never a weir for a mapped dam. A dam that still
  cannot be planned (its ends do not reach the banks within 400 m, no
  valley behind it) is logged and its water stays a lake.
- **Placed** (`MapDamSession.PlaceOnce`): once per game, finished and full
  (`DamWorks.Add(plan, now - BuildDays, startFull: true)`, so the next step
  makes its reservoir body full and `Operating`; the rule curve then brings
  it to the target of the season within days). One working dam per
  reservoir: where several are mapped on one water (a main dam and saddle
  dams) the highest is planned, the others are left to the map's ground.
  Owner, upkeep and fines as for any dam: a large dam where the ruleset gives
  water sources and generation to the state is the state's
  (`DamSession.StateOwned`). `MapDamSession.Info(dam)` gives its
  OpenStreetMap id, name and purposes, for #396, #397 and #398 to give it its
  parts.
- **Older maps and games:** a map imported before has no `dams.bin` and
  keeps its lakes (importing it again adds the dams); a game saved before
  (no `utilities.map-dams`) keeps its lakes too.

- **An irrigation outlet** (issue #582): a dam mapped for irrigation gets an
  irrigation scheme fed from its outlet (#398, `MapDamSession.PlaceIrrigation`),
  its main canal 3 km down the valley's floor below the wall
  (`MapDamReadout.IrrigationCanal`, along `DamBreakPlanner.ValleyPath`, a
  point every 250 m), serving the farm fields within its reach; the map's own,
  free to build, with a scheme's upkeep, saved with the schemes
  (`farming.irrigation`).

Not yet: landmark dams placed as assets (Grande Dixence) are
not joined to their dam; `start_date` is not read, so a scenario set before
a dam was built still has it; reservoirs larger than the 8 km a plan reaches
are cut at its edge, and the stored volume is only what lies above the 2 m
bed the importer carved under the lake (the real depth is not in the data);
owners named in the tags (`operator`) are not read.

## Safety (#401)

- Overtopping by a flood larger than the spillway: concrete usually
  survives, embankments wear away and may break.
- Failure from an earthquake (by geology and the dam's date), poor upkeep
  and missed inspections, or a landslide into the reservoir.
- A dam break releases the stored water as a flood wave down the valley, a
  realistic but very rare disaster (also in god mode). Warning sirens and an
  evacuation plan (#357, #358) are part of the dam's upkeep.

**Built (28 November 2026), with flood control above.** Pure code in
`Core/Terrain/DamSafety.cs` (`DamSafetyWorks`, kept next to `DamWorks`); the
game's in `Simulation/Utilities/DamSafetySession.cs`, run by
`DamSession.Step` around the water account and saved in
`utilities.dam-safety` (see [SAVES.md](../SAVES.md)). Each dam is linked to
its `DamSafety` (`Dam.Safety`, by `DamSafetyWorks.Attach` before each
account step); a dam without one (tests, #395's account) still spills
everything above full at once.

- **The design flood** (`DamFloodDesign`): an index flood (the mean of the
  yearly highest flows) of the river's mean flow at the wall times 60 for a
  square kilometre of catchment, 24 for 100 km², 9.5 for 10 000 km²
  (`IndexFloodRatio`, 20 when unknown), times a Gumbel growth factor (a
  coefficient of variation of 0.6): 2.9 for the 100-year flood, 4.0 for
  1 000 years, 5.0 for 10 000. New dams are sized for 1 000 years, a large
  embankment for 10 000, a weir for 100 (`DefaultReturnYears`); the base
  cost covers a 100-year spillway and each m³/s more costs 30 000 EUR
  (`ExtraCostCents`, added to the plan's cost in `DamSession.Plan`).
  `damsafety <id> spillway 100|1000|10000` re-sizes it, paying the
  difference (`SetDamSafetyCommand`).
- **The spillway** passes its capacity (the design flood's peak) with the
  water two thirds of the freeboard above the full level (its sill), and
  `capacity × (h / design head)^1.5` at other heights. The bottom outlet's
  capacity is fixed at twice the mean flow or the whole reservoir in 120
  days (it no longer grows with the inflow).
- **Flood routing** (`DamSafety.Route`, the hook in `DamWorks.StepOne`
  where the account used to spill all above full): what came in arrives
  evenly over 24 sub-steps of the step, the spillway lets out what stands
  above full by its height, and what is still above full stays
  (`SurchargeM3`, `HeadM`) for the next step: level-pool routing, so a
  flood's peak below is lower and later than above. Flood space below the
  target (#395's rule curve, `FloodSpace` mode) holds floods before any of
  this. `PeakInM3s` and `PeakOutM3s` keep the highest flood in and out.
- **Overtopping**: above the crest, water also goes over the wall's whole
  length at 1.7 · L · d^1.5 (a broad crest). An embankment wears away
  (`ErosionPermille`): it breaks after about 3 hours of 30 cm over the crest
  in good condition, half an hour at a metre (`BreachSeconds`, slower for a
  sounder wall, each wall's resistance from the seed, 0.6 to 1.4). Concrete
  fails with a small chance an hour (0.8 % an hour at 2 m,
  `ConcreteOvertopPerHour`). Weirs are built to be overtopped. After an
  overtopping the dam is inspected.
- **Condition and inspections** (like bridges, #153): the wall's condition
  (thousandths) falls 6 a year for an embankment, 4 for concrete, 5 for a
  weir, three times as fast once inspections are overdue. Inspections come
  every 5 years for a large dam, 10 for others, cost 0.2 % of the dam's
  cost (at least 20 000 EUR) and repair it (a quarter of the dam's cost for
  the whole of the condition) up to 1000 less 2 a year of age (never under
  600); the player may stop them (`damsafety <id> inspections off`). Sirens
  and an evacuation plan cost 0.05 % of the dam's cost a year. Paid monthly
  on the budget line `dams:inspections` for the municipality's dams.
- **Chance of a break** each step, besides overtopping: 2e-5 a year for an
  embankment and 1e-5 for concrete in good condition (ICOLD's statistics),
  times `1 + 1000 × (1 - condition)³` (126 times at half). Chance is a seeded
  hash of the dam, the time and the cause (`DamSafetyWorks.Seed`, saved):
  the same game runs the same way. Earthquakes: `EarthquakeChance` and
  `Shake` (built for 0.05 g before 1930, 0.15 g until 1975, 0.3 g since;
  concrete half as much again, an arch twice): every earthquake and
  aftershock (#346) shakes the dams through `DamSafetySession.Shake` with
  the peak acceleration at each wall.
- **A dam break** (`DamSafetyWorks.Break`; `damsafety <id> break`,
  `BreakDamCommand` in god mode, `state.grid`; `DamSafetySession.Break` for
  scenarios and M9's disasters): the dam and its reservoir go at once
  (`DamWorks.Break`) and the water held (with any flood above full) is let
  out as a triangular outflow peaking at Froehlich's 0.607 V^0.295 H^1.24
  (concrete twice), sent down the river on the stretch below
  (`RiverFlow.SetRelease`, on top of the river's own flow, until it is
  over). The wave (`DamBreakWave`, `DamBreakPlanner`) follows the lowest
  ground away from the reservoir, a station every 250 m (at most 30 km):
  at each a `WaterBodyKind.Flood` body (behind the wall's remains, so it
  does not run back into the empty reservoir) rises as the wave arrives at 4
  m/s to a depth falling off with distance (0.35 · Qp^0.4 at the foot, at
  most 0.7 of the head), then goes down over at least 3 hours. Buildings and
  streets under it are charged flood damage (#241's curves, in
  `UtilitySystem.FloodDamage`). Notices: overtopping, and the break with the
  evacuation warning when the dam kept its warning plan.
- **Visible**: hovering a dam (`DamSession.Describe`) and `damsafety <id>`
  show the spillway's design flood and capacity, the outlet, condition and
  last inspection, the flood standing above full, overtopping and erosion,
  the highest flood in and out, and what a break would flood
  (`DamSafetySession.BreakArea`, the wave planned from the reservoir now:
  its depth at the foot and how far down the valley).

**Landslides into the reservoir** (issue #584): earth a landslide (#350,
`LandslideSession.Apply`) lays inside a dam's reservoir sends an impulse
wave at the wall (`DamSafetySession.SlideInto`, `DamSafetyWorks.Slide`):
twice the depth the earth would make spread over the lake, 250 m at most
(`SlideWaveM`; Vajont, 270 million m³ into about 2.5 km², gives some 220 m).
What it exceeds the freeboard goes over the crest for about ten minutes: an
embankment washes away when its breach time at that depth is shorter (else
it wears by the share), concrete fails by its overtopping chance over the
surge (Vajont's arch held); a weir lets it over. A break is
`DamFailureCause.Landslide`, with the usual notice, wave and disaster; a
dam that held posts "Landslide into a reservoir" and is inspected; its
safety keeps the last such wave (`DamSafety.SlideWaveM`, `SlideDay`, format
2 of `utilities.dam-safety`; older saves have none), shown in its info
panel. **The earth takes room from the reservoir:** the debris is laid in
the terrain (`Terraformer.Deposit`), the reservoir's body is worked out
again from the new ground (`PlayWater.GroundChanged`) and the water account
reads its full volume and area from that table at every step, so the lake
holds less and what no longer fits spills. Nothing more is saved: the
ground is in layer 1.

**The spillway as chosen** (issue #584). Before building, the dam tool's P
picks the design flood (the type's default, or 1 in 100, 1 000 or 10 000
years) and Y the gates (not F, which makes the camera follow, nor G, the
road tools' height key) (none; gated, holding the full level; gated, opened
ahead of a flood). They travel on `BuildDamCommand` as appended, validated
fields (`ReturnYears`, 0 the default; `Gated`; `GateMode`), kept in a
proposal's payload (older payloads read as the defaults), and priced by
`DamFloodDesign.Price`: the spillway beyond the 100-year one as before, and
gates at 15 000 a m³/s of its capacity (never on a weir). The preview says
the design flood and the spillway's capacity for it, what the rarest flood
offered would bring, the gates and what they add (`DamFloodDesign.Describe`).
The dam's safety is sized as chosen when it is started
(`DamSafetyWorks.Configure`, saved in format 3 of `utilities.dam-safety`;
older saves are ungated, as built).

- **Gates** pass the spillway's whole capacity as soon as the water is at the
  full level (a free crest needs its design head over it), so floods stand
  lower and overtop later.
- **Ahead of a flood** (`DamGateMode.AheadOfFlood`): while the river comes in
  at three times its mean or more, the gates let the reservoir down towards
  10 % below full, up to the spillway's capacity, and the city hears "Dam
  gates opened" (what the river below carries) once a flood. `RuleCurve`
  leaves the level to the rule curve. Changed on a built dam with
  `SetDamRulesCommand.GateMode` (the dam tool's Y over a gated dam).

**Release warnings and dam-break evacuation** (issue #584, `DamAlerts` in
`Core/Terrain/DamSafety.cs`, run by `DamSafetySession.Alerts` after each
safety step; zones through the city's evacuation, #358, as a warning's, with
source ids of their own, `DamAlerts.IsDamZone`):

- **Before a large release**: when a dam is about to let three times the
  river's mean flow or more down the river (what it lets out, or a flood that
  big coming into a reservoir at least 97 % full, which it must pass on), the
  city hears "Dam release warning" (the flow, how many times the usual) and
  the banks below are put on alert: an evacuation zone along the first 10 km
  of the valley's path (the stations of the break map, `BreakArea`), 100 to
  400 m either side by how deep the water over the banks would stand
  (0.35 · Q^0.4 of what is beyond twice the mean), heard by the alerts' share
  (no sirens). Lifted with "Dam release over" once the release falls under
  twice the mean.
- **A failing dam**: an embankment overtopped and worn a quarter away, or a
  concrete wall with a metre of water over its crest, has the whole valley
  its break would flood evacuated ("Dam failing", each station as wide as its
  flood), heard by everyone where the dam keeps its sirens and warning plan,
  by the alerts' share where it does not, before it breaks. If it holds and
  the water goes back under the crest the order is lifted ("Dam held"); if it
  breaks, the order stands until its wave has passed (the break's own
  warning orders its zone too, as before).
- What was said is kept with each dam's safety (format 4 of
  `utilities.dam-safety`); the zones are in `people.evacuation`. The warnings'
  own evacuation (`EvacuationWarnings.Follow`) now lifts only its own zones,
  so a river's plain (#580) and a dam's valley stand until whoever ordered
  them lifts them.

- **A day ahead**: each step the weather outlook for tomorrow
  (`WeatherOutlook.TryForDay`, a plain function of the saved weather) gives
  the day's rain; the flood it would bring to each dam
  (`DamAlerts.ForecastPeakM3s`: the mean plus a quarter to six tenths of the
  rain running off the catchment, by how wet the ground is, peaking at twice
  the day's average) makes a large release likely when it is three times the
  mean or more and either the gates open ahead of floods or its water above
  the mean is more than the room left in the reservoir. Then "Dam release
  forecast", once for that day (`DamSafety.ForecastDay`, saved).
- **Roads closed ahead of the water**: the roads whose middle lies where a
  failing dam's break would reach within half an hour, or where a break's
  wave arrives within half an hour until its water has gone, are closed
  (`DamAlerts.ClosingCircles`, `DamSafetySession.CloseRoads`; the road works'
  closures, `RoadWorksSystem.Closures`, leave them out of the lane network)
  and opened again after, with a notice each way. Kept as the segments'
  middles in format 4 of `utilities.dam-safety`.
- **Drawn**: `DamView` draws the dams' zones in force as outlines on the
  ground (a failing dam's valley red, a release's banks amber), and over the
  dam the tool is on, what its break would flood and the banks a large
  release would put on alert, paler.

Not yet: a real flood simulation for the wave (#344 may replace the
stations); the forecast's rain over the catchment is the city's own.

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
