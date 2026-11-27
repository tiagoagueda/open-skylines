# Saved games

How a city is written to disk and read back. Code: `Core/Saving` (format,
sections, migrations), `Simulation/Roads/RoadSaveSection.cs`, `UI/Saves`
(files, autosave, console commands) and `UI/GameFlow.cs` (`LoadGame`).

## What a save holds

| Part | Where | How |
| --- | --- | --- |
| Both clocks | `core.clock` | Tick, calendar time, previous calendar time, pace |
| Random state | `core.clock` | Nothing extra: every stream is derived from the world seed, a stream id and the tick (`SimRandom`, Lua's `math.random`), so seed and tick are the whole state |
| Game setup | `core.game` | Mode, scenario, cheats, pace, traffic sides, disasters, seed, start date, ruleset, mods switched on; editor or game, terraforming spent; (version 2) the achievements whose unlocks the game has (`GameSetup.Achievements`, see [ACHIEVEMENTS.md](ACHIEVEMENTS.md) "Unlocks"; a version 1 save takes the local player's profile) |
| Layer 0 | `core.map` | **Referenced, never copied**: the map's folder and its `map.json` text (an invented map's `map.json` is just its generator settings, so it is rebuilt exactly). A scenario's starting city exported by the scenario editor refers to the map exported with it, with no folder and layer 1 empty (`MapChunk.Rebase`; see "Exporting from the scenario editor" in [RULESETS.md](RULESETS.md)); games started from it refer to the scenario package's map folder |
| Layer 1 | `core.map` | **Delta**: only the terraformed 256x256 tiles (`MapStorage.WriteLayer1`) |
| Terrain detail | `core.map` | From version 2, after the category layers: the detail layer's 64 m tiles at 4, 2 or 1 m, each with its spacing and residual heights, by Z then X (`MapStorage.WriteDetail`, issue #127; see "The detail layer" in [MAPS.md](MAPS.md)). A version 1 save has no detail |
| Category layers | `core.map` | Only the changed tiles of each layer, such as the land-use plan, the district layer, a scenario's redrawn municipal boundary (the territory layer) and the scenario editor's geology: units, strata depths and water table (`geology`, `geology-strata`, `geology-water`; see [GEOLOGY.md](GEOLOGY.md)) (`MapStorage.WriteLayerChanges`). Which municipality is governed comes with the map: an invented map's description says `"Territory": "default"`, a real map has `territory.json` |
| Districts | `core.districts` | Each district's number, name and colour, in number order (`Core/Saving/DistrictSaveSection.cs`, Order 5, right after the map); where they are is the district layer in `core.map`. A save without it opens with no districts |
| Number layers | `core.number-layers` | Each saved number layer (`NumberLayerKind.Saved`: fields that build up, such as ground contamination and the sewage in rivers and the sea, `water-pollution`, issue #114; the accessibility layers `access-walk`, `access-bike`, `access-transit`, `access-car` and `walkability`, issue #117, saved because their sweep fills them a few cells at a time; older saves open with them empty and they fill as the sweep goes round; crime, `crime`, issue #287, older saves open without crime and it builds up over the first months), by name: its settings (cell shift, cells, baseline, range) and only its tiles not at the baseline, as raw floats (`Core/Saving/NumberLayerSaveSection.cs`, Order 7, after the districts; `NumberLayerSet.Write`). Read into the layers already made, so owners' references stay good. Derived number layers (noise) are not saved: their owners rebuild them; land value has its own section (`zoning.land-value`). A save without it opens with every saved layer empty. See [design/LAYERS.md](design/LAYERS.md) |
| Play-time water | `core.play-water` | Water that changes in play (issue #392, `TerrainMap.PlayWater`): format version, the next body id, then each body by id: id, kind, seed sample, extent (samples), full level, level, and its barrier samples (`Core/Saving/PlayWaterSaveSection.cs`, version 1, Order 8, after the map so the ground is final; `PlayWater.Write`). Wet cells and level-to-volume tables are not written: they are worked out again from the ground on reading, in id order, so they come out bit for bit the same. A save without it opens with only the map's own water. See "Water that changes in play" in [MAPS.md](MAPS.md) |
| Neighbouring municipalities | `territory.neighbours` | Whether the neighbours were seeded yet; then the months advanced and, per neighbour by number, name, OSM id, how it was seeded, residents, jobs (and jobs per thousand residents), unemployment, quality of life, attractiveness, growth rate, migration booked this month, the carried fraction of a person and the last twelve months' populations (`Core/Saving/NeighbourSaveSection.cs`, Order 6; layout `NeighbourSet.SaveVersion`; issue #334, see [PEOPLE.md](PEOPLE.md)). A save without it, or written before they were seeded, seeds them from the map and seed on the next month |
| Mods and ruleset | header | The exact packages and versions in load order (`ModSetRecord`) and the ruleset's full id, and whether a scenario imposed it |
| Weather and climate change | `sky.weather` | This hour's weather, the day's plan, snow on the ground, forced weather, and the climate-change setting (see [SKY.md](SKY.md)) |
| Road tunnels | `core.tunnels` | Each tunnelled segment, by entity: dig method and bore layout, (version 2) its share of the tunnel's upkeep and electric load, (version 3) whether it is a stretch split from its approaches, and (version 4, issue #225) its construction: the calendar time the works started and their days, 0 once open (`Simulation/Underground/TunnelSaveSection.cs`, Order 105, after the roads). Older saves read their tunnels as open. What the works close (the tunnel, the roads over a cut and cover trench) is derived again. See [TUNNELS.md](TUNNELS.md) |
| Road works | `core.roadworks` | Each segment under works (issue #152), by entity: kind (construction, rebuild, repair, bridge inspection, bridge repair), the calendar time they started, their days, whether phased and the half being worked on (`Simulation/Roads/RoadWorksSaveSection.cs`, Order 106, after the roads and tunnels). A save without it opens with every road open. What the works close is derived again. See "Construction and roadworks" in [ROADS.md](ROADS.md) |
| Solar power plants | `utilities.solar-plants` | Each drawn solar plant (issue #42) by its service building's facility: panels, peak watts, tilt, facing, row pitch, the panels' depth and what it cost, then its outline's corners and its rows of panels (each run's ends, its row and its panels) (`Simulation/Utilities/SolarPlants.cs`, `SolarPlantSaveSection`, version 1, Order 151, after `utilities.networks`). The layout is saved, not worked out again, so later roads and buildings round it do not move its panels. A save without it has no drawn plants |
| Utility galleries | `utilities.galleries` | Each gallery's type, ends on the ground, length and what it cost (its upkeep follows), and which drawn lines are laid in which gallery, by persistent id (`Simulation/Underground/GallerySaveSection.cs`, Order 160, after `utilities.networks`). A save without it opens with no galleries |
| Transit fleet | `transport.facilities` (version 9) | After the car parks, depots, stops, lines and fares of that section: every operator's transit vehicles (issue #188, `TransitFleet.Write`): the next fleet number, the day of the last daily step, then each vehicle's fleet number, type, operator, day bought, price, odometer, metres run since the last step, condition, line, state, day out of the workshop and breakdowns. Read before the traffic builds the lines, so they get the same vehicles. A version 6 or older save has its lines' vehicles handed over new, free, on loading. Version 8 adds, after each line's stops, its mixed fleet (issue #190): the count, then each other vehicle type and how many it runs; an older line runs its own type only. Version 9 (fleet format 2, issue #189) adds after each vehicle its battery charge in Wh (-1 unknown, 0 none), and after the vehicles the calendar ms the batteries were last stepped to; an older fleet loads every battery full. See "Fleet" and "Battery buses" in [TRANSIT.md](TRANSIT.md) |
| Underground stations | `underground.stations` | Each underground station's box (issue #203), by its transport facility: the rails' level and the box's width, then each stair head's place on the ground and facing (`Simulation/Underground/UndergroundStationSaveSection.cs`, Order 162, after the transport facilities). The box's length, levels and envelope and the walk to the platform are derived again. A save without it had none. See "Underground stations" in [TRANSIT.md](TRANSIT.md) |
| Funiculars | `transport.funiculars` | Each funicular's type, number (its line in the journey planner), bottom and top stations, the track as surveyed (length, climb, steepest stretch), the tick it opened (the cars' places follow from it and the clock), its price, and today's and yesterday's riders, fares and costs (`Simulation/Transport/FunicularSaveSection.cs`, Order 166). A save without it opens with no funiculars |
| Street lifts | `transport.lifts` | Each street lift (issue #198) by persistent id: its type, the foot of the shaft and the footbridge's landing on the upper street (both on the ground) and its price (`Simulation/Transport/StreetLiftSaveSection.cs`, Order 167, before the traffic). Its walkway in the walking network is derived again when traffic builds its lanes, keyed by the lift's id, so pedestrians saved on it are put back on it. A save without it opens with no lifts |
| Underground malls | `underground.malls` | Each mall's type, centre on the ground, heading, levels and price, and each shop unit's firm site id and the firm renting it (`Simulation/Underground/UndergroundMallSaveSection.cs`, Order 165, after the stations). The link to a station is derived again. A save without it opens with no malls |
| Snow on the roads | `traffic.road-snow` | The winter service level, the weather hour last stepped, and each road with snow, salt or ice: loose and packed snow, salt hours and the speed it takes, by persistent id (`Simulation/Traffic/RoadSnowSaveSection.cs`, Order 158). A save without it opens with clear roads and the basic service |
| Road wear | `roads.wear` | The calendar hour last stepped, what resurfacing has cost, and each worn road or road being repaired: its wear and whether it is being repaired, by persistent id (`Simulation/Roads/RoadWearSaveSection.cs`, Order 159). The repair works themselves are road works, saved with them. A save without it opens with new roads |
| Traffic noise | `traffic.noise` | The calendar hour last counted, how many hourly counts are pending, then each segment's mean traffic (cars, lorries and buses, trains, trams on it at a time) and each segment's pending counts, by persistent id (`Simulation/Traffic/NoiseSaveSection.cs`, version 1, Order 161). The noise layers are derived and rebuilt from these after a load. A save without it starts quiet |
| Road settings | `core.junctions` | Junction control, right of way, crossings, signal timings and tolls per node; then, per segment that has any, its overhead wires, (version 2) tram gauge, (version 3) kerb parking layout and reserved bays and (version 4, issue #111) its noise walls: which edges and their height; per node (version 5, issue #162) the signals' mode (fixed time, actuated, adaptive) and the player's signal stages: each stage's green, then each movement (stage, from and to segment, crossing, giving way); per node (version 6, issue #160) the player's lane rules in order: from segment (none for any) and lane index (255 for any), to segment and lane, kind (connect, disconnect) and the vehicles it is for (none for all) (`Simulation/Roads/JunctionSaveSection.cs`, Order 101). A save before version 4 has no noise walls; before version 5, fixed-time signals with the game's stages; before version 6, the game's lane connections |
| Air pollution | `environment.air` | The calendar hour the air was last stepped (`Simulation/Air/AirPollutionSaveSection.cs`, version 1, Order 170). The field itself is the saved number layer `air-pollution`, written by `core.number-layers` (issue #112, see [design/ENVIRONMENT.md](design/ENVIRONMENT.md)). A save without it starts stepping from the hour it opens at |
| Bridges | `roads.bridges` | The calendar day last stepped, what bridge inspections and repairs have cost, and each bridged segment by persistent id: the day it was built, its last inspection, its decay, whether repairs are called for and the works under way (`Simulation/Roads/BridgeUpkeepSaveSection.cs`, Order 159, issue #153). The works themselves are road works. A save without it opens with its bridges as new as that day |
| Shared structures | `roads.shared-structures` | Each deck carried by another segment's bridge or tunnel (issue #34, `SharedStructure`), by entity: the segment whose structure carries it, its level (beside, below, above) and its offset or rise (`Simulation/Roads/SharedStructureSaveSection.cs`, version 1, Order 106, after the roads and tunnels). The deck's own spans and tunnel are saved with the roads and tunnels as any segment's. A save without it has no shared decks. See "Bridges and tunnels carrying more than one kind of transport" in [ROADS.md](ROADS.md) |
| Politics | `politics` | Parties, seats, coalition, proposals, promises, elections, news, households' opinions (outside ECS, see [POLITICS.md](POLITICS.md)); open proposals' payloads, the commands they carry out once approved (`IProposalPayload`: tax, loan, fee, transit line, appointments), from version 2. A payload nothing loaded can read (a mod removed) loads as null with a warning and the proposal falls back to its effect |
| Asset date overrides | `assets.dates` | The scenario's and policies' overrides of asset dates, in deciding order: source, source id, assets, value (`Core/Saving/AssetDateSaveSection.cs`, Order 25, after `core.game`). The packages', the cheat's and the achievements' are not written: they follow the loaded packages and the setup. A save without it has none (see [ASSETS.md](ASSETS.md) "Overriding dates") |
| Rule state | `rules.state` | The `RulesState` singleton (`Core/Rules/RulesSaveSection.cs`, Order 550): sandbox or scenario unlocks, the scenario's outcome and whether the player chose to keep playing after it (version 2; a version 1 save that was won or lost asks again), the features it locked and those unlocked since (with when), objectives met or failed (with when) and the tax rates the municipality set. A save without it opens with no rule state: everything unlocked, default tax rates |
| Scenario being made | `rules.scenario-draft` | In the scenario editor, the scenario's start, objectives and unlocks as the Scenario panel edits them (`ScenarioDraft`, written by `Core/Rules/ScenarioDraftSaveSection.cs`, Order 555; layout `ScenarioDraft.SaveVersion`). Not read while playing. A save without it opens with no draft; the panel then starts one from the game's setup |
| Notification timeline | `core.notifications` | The newest 200 entries (`NotificationSaveSection.Kept`), each with its id, calendar time, area, importance, title, body, place and advisor, and the id counter. Texts are translated when posted, so they are saved as they read. A save without it opens with an empty timeline |
| Camera bookmarks | `camera.bookmarks` | The nine slots: empty, or name and view (`Presentation/Cameras/CameraBookmarksSaveSection.cs`). A save without it opens with the map's bookmarks from this computer (see [CAMERA.md](CAMERA.md)) |
| Cinematic camera path | `camera.cinematic` | Whether the path loops, the seconds back to the first keyframe, and each keyframe with its time and view (`CinematicPath.Write`, with its own layout version; `Presentation/Cameras/CinematicSaveSection.cs`, Order 951). A save without it opens with no path |
| Zoned buildings and their sites | `zoning.buildings` | Every building with its plot (and plot key), footprint, ground level, zone, storeys and basements, floor area by use, homes, jobs, parking, roof, style seed, package model (`AssetKey`) and (version 3) the year it went up, for its regional style's era (older saves read it as 0: the game's start year); (version 5) its real outline when it is not a rectangle (`FootprintPoint`: the rings' points in order, holes marked; issue #263; older saves have none, every building is its footprint rectangle); (version 6) its condition, last renovation year and whether it is abandoned (`BuildingCondition`, issue #269; older saves have none, and each building gets one from its age the next month); the building site (start and end) or demolition (start, end, height standing, and (version 4) for a redevelopment the zone the bigger building goes up under and the floor area it replaces; older saves read plain demolitions) on it, so work in progress carries on where it was; its firm premises (site id, which the economy's firms refer to, and the firm in it) and when its power, water and sewage outages began; the registry's version and next site id (`Simulation/Zoning/BuildingSaveSection.cs`). Buildings get their persistent id when placed. Plots and the utility consumer are derived and rebuilt. A save without it opens with no buildings |
| Land value | `zoning.land-value` | The `land-value` number layer (issue #109) and the key it was built with: the road network's version, a hash of the service buildings (ids, types, places) and the calendar month (`Simulation/Zoning/LandValueSession.cs`, `LandValueSaveSection`, version 1, Order 100000, read after every other section). Saved although it can be worked out again, so a loaded game keeps the values it had and rebuilds on the same tick as the game that was never saved (a rebuild at load would read that moment's noise, air and demand). A save without it rebuilds the layer when first read. See [design/LAND.md](design/LAND.md) |
| Public service buildings | `services.buildings` | The id counter, then every service building by persistent id: its id, its service type (by id, and the type's key), asset key, position, heading, open or closed, staffing, staff at work, load and the day it was built; then who is served by what: the category ids, each home site's key with the building serving it per category, and each building's load (`ServiceCoverageMap.Write`; `Simulation/Services/ServiceBuildings.cs`, Order 430, after the zoned buildings and before the households). A building whose type no loaded package declares stays and serves nobody. A save without it opens with no service buildings (see [design/SERVICES.md](design/SERVICES.md)) |
| Service levels | `services.levels` | Each service category set below full service, by id, with its level in basis points (`ServiceLevels.Write`; `Simulation/Services/ServiceLevelState.cs`, Order 431, after the service buildings; issue #282). A save without it opens with every category at full service |
| Sports events | `services.events` | The sports event log: format version, the last day events were held (a loaded game does not hold that day again), city totals (events, attendance, tickets, costs), totals per venue by service building id, and the latest 32 events (day, venue, service type id, kind, name, start, residents, visitors, trips sent, tickets, cost) (`SportsEventLog.Write`; `Simulation/Services/SportsEventSystem.cs`, Order 432; issue #295). The day's event trips are in the people's schedule. A save without it had no events held (see [design/SERVICES.md](design/SERVICES.md)) |
| Courts and prisons | `services.justice` | The justice ledger (issue #286, `JusticeLedger.Write`; `Simulation/Services/JusticeSystem.cs`, Order 436, after the service levels): a version, the months run, the backlog, the prisoners, the deterrence, the cases filed this month, the carried remainders of baseline cases and prison sentences, the totals (filed, heard, imprisoned, suspended), the last month (filed, heard, sentenced, suspended, released, court capacity, prison places, whether each was the state's stand-in), then each release month with its prisoners. A save without it opens with an empty backlog and no prisoners (see [design/SERVICES.md](design/SERVICES.md) "Courts and prisons") |
| Social housing | `people.social-housing` | The home numbers of the buildings in the municipality's social housing stock, lowest first (`Simulation/People/SocialHousingStock.cs`, Order 440, after the buildings; issue #267). Tenancies are the households' homes; rents follow from their incomes. A save without it opens with no social housing |
| Households and people | `people.households` | Every household (id, home and its building, months of eviction notice left (version 5), months homeless and whether in a shelter bed (version 6), money, rent, satisfaction, commute, cars owned and how many electric, shops and leisure) with its people (id, birth day, education, skill, activity, health, job, wage, workplace, school, and from version 7 months at school in the current level and the mean quality of their school places, issue #292); what waits for them: today's planned trips and how far through them, trips handed to traffic, outcomes not yet read, job leavers the economy has not heard about yet; which stand-in homes and jobs are taken; the stand-in shelters' beds (version 6); the people settings, the household id counter and the population statistics and history (`Simulation/People/HouseholdSaveSection.cs`, Order 450, after the buildings). Household and person ids are kept, so the economy and politics still point at the right households; households get their persistent id when they settle. A save without it opens with nobody |
| Traffic | `traffic.agents` | Every vehicle and pedestrian on the road or about to leave: its route, step, place and speed, its junction request, the queues on lanes and turns, room promised on lanes, who waits at which junction, level-crossing barriers, events still to come, totals and the weather factors in force, the detail mode and area with the players' camera views (`DetailViews`, written after the area only when there are any and flagged in the mode byte's top bit, so older saves read unchanged), (version 2) each trip's gridlock retries and the recent gridlock spots, (version 3) the measured lane speeds the route costs use, by lane and road key, (version 4) the lane-change totals and each agent's last lane change, and (version 5, issue #143) the count of agent ids handed out, then only the agents still kept, each with its id: those on their way and those whose trip ended within the last hour of the movement clock, with the tick it ended, and (version 6, issue #158) traffic beyond the governed municipality: the hand-over totals, each trip out there or handed over before (`Beyond`, hand-overs) and the summed counts on outside lanes, by lane and road key, and (version 7, issue #174) the cycling totals: rides that arrived and metres ridden on cycle lanes and among cars, and (version 8, issue #179) the congestion commuters expect (`TrafficSim.CommuteCongestion`), by lane and road key as the measured speeds (`TrafficSim.WriteState`; versions 1 and 2 still read, with free-flow costs, 1 to 3 with nobody having changed lanes lately, 1 to 4 with their finished agents forgotten on loading, 1 to 5 with nobody beyond the municipality, 1 to 6 with the cycling totals at nought, and 1 to 7 with the expected congestion taken from the measured lane speeds); the vans and lorries carrying the economy's goods with their bay bookings; parked cars by place (kerbs, car parks and, from issue #172, buildings' yards and basements, keyed by the building's persistent id), car trips heading for a bay, stays, the electric fleet with every battery's charge, cars on charge and cars waiting for recovery (`Simulation/Traffic/TrafficSaveSection.cs`, Order 520). Read at once: the lanes are built from the loaded roads and the traffic put back on them, then the parking and lines. Lanes are numbered and keyed by the roads' persistent ids, so a loaded game's lanes match the saved ones; if they do not, agents are put back by road key and those whose lane has gone are dropped. A demo grid is not saved. A save without it opens with empty roads |
| Actuated and adaptive signals | `traffic.signal-control` | The running state of every junction whose signals are actuated or adaptive (issue #162, `SignalControl.Write`; `Simulation/Traffic/SignalControlSaveSection.cs`, Order 522, after the traffic and its pre-emptions): the cycles worked out so far, then per junction (in junction order) its stage, phase, when the phase began and ends, when the cycle began, and per stage adaptive control's green and the vehicles it let through this cycle. Junctions the loaded traffic no longer runs that way, or whose stage count changed, are dropped and start where their fixed-time plan is. A save without it had none running |
| Signal pre-emption | `traffic.preemption` | Junctions whose signals an emergency vehicle has called green (issue #157, `SignalPreemption.Write`; `Simulation/Traffic/SignalPreemptionSaveSection.cs`, Order 521, right after the traffic): the count of pre-emptions so far, then per junction (in junction order) the stage called, the stage being cleared, when its amber and all-red end, the last call, when the release began, the amber and all-red times, and the end of a cool-down. Pre-emptions of junctions the loaded traffic no longer has signalled are dropped. A save without it had none |
| Cable cars | `transport.ropeways` | Issue #196 (`Simulation/Transport/RopewaySaveSection.cs`, version 1, Order 161, after the transport facilities): the network's version, next line number and the calendar month riders are counted for; then every line by persistent id with its number, type, colour, cost, riders and fares this month and last, and its stations and towers as built (position, rope height, station or tower). Cabins are not saved: where they are follows from the clock. A save without it opens with no cable cars |
| Public transport in motion | `transport.runs` | Each line's vehicles (on their way, as a trip of the saved traffic, or standing at a stop or depot), learnt leg times, departures, riders aboard and the track blocks they hold (each block's holders in the order they took it: several metro trains on moving blocks, #205, in the same layout); the people waiting at each stop; riders whose journey just ended; fares and costs not yet booked; the trip each rider stands for; cut lines and the wires' load; (version 2, issue #194) the stop-bay totals and the bay each vehicle stands in or the wait for one, at the end of the lines' block, so version 1 saves read with every bus out of a bay; (version 3, issue #211) after the bays, the totals of passengers to and from beyond the map (`BusStats.OutsideIn`, `OutsideOut`, `OutsideTurnedAway`), older saves reading with none so far (their groups aboard are riders, tagged in their trip id) (`Simulation/Transport/TransitRunsSaveSection.cs`, Order 530). A line that came back different starts afresh and its riders are set down. A save without it opens with every vehicle at its depot |
| Taxis | `transport.taxis` | The taxi fleet (issue #184, `TaxiFleet.Write`; `Simulation/Transport/TaxiSystem.cs`, Order 535, after the traffic and the transit runs): next taxi and ride ids, the licences in force, the totals (hails, pick-ups, rides, gave up, fares, waiting time, legs by estimate); every taxi (id, status, rank, ride, the traffic agent driving it, when an estimated leg ends, where it is or goes); every ride not over (id, status, from, to, when hailed and picked up, its taxi); rides ended but not yet reported; the trip each ride stands for; and whether the agents are on the saved traffic. The ranks are read again from the kerbs. A save without it had no taxis out: they take the ranks at the next tick |
| Bike and scooter sharing | `transport.bike-share` | Shared bikes and e-scooters (issue #175, `BikeShareFleet.Write`; `Simulation/Transport/BikeShareSystem.cs`, Order 536): next ride id, when the next rebalancing round is due, the cost clock, money not yet booked, the totals (bike and scooter rides, vehicles rebalanced, fares, costs); every station (placed asset id, position, docks, dockless, bikes, scooters, docks kept for bikes on their way); every ride under way (id, kind, count, from, to, when it ends). The stations are matched to the placed docks again at the next tick. A save without it had no scheme: docks placed in it are stocked afresh |
| Park-and-ride | `transport.park-and-ride` | Issue #180 (`ParkAndRideSites.Write`; `Simulation/Transport/TransitDemandSystem.ParkAndRide.cs`, Order 537): every car or bike a person left at a park-and-ride site (person id, kind, site key, where, how many real trips it stands for, the day), and the totals (car and bike trips, ways home, vehicles fetched, fees). The sites are rebuilt from the car parks and lines. A save without it had none left anywhere |
| Multimodal hubs | `transport.hubs` | Issue #195 (`TransitHubs.Write`; `Simulation/Transport/TransitHubSystem.cs`, version 1, Order 537): the next hub id, then every hub by id with its name and members (kind, key, part, position), by kind and key. A save without it had no hubs |
| Household trips in traffic | `people.trips-in-traffic` | Each household trip on the road (walking, cycling, driving) with the traffic agent that carries it, the tick it left and its walk between door and lane; outcomes traffic reported that the people systems have not read yet; the totals; and which traffic it follows (the saved one, or one road edit behind); (version 2) the bay each car trip holds, and where every household car stands, at home or where its driver went (bay key, place, home, driver, since when), with the day of the last daily round; (version 3) cruising for a space: the totals (trips that cruised, found a bay, were left at the roadside unlawfully; time and distance cruising), each car trip's cruise so far (destination building, still looking, loops, since when, metres) and the cars stopped between two loops with the lane and place they stopped at (`Simulation/People/HouseholdTrafficSaveSection.cs`, Order 540, after the traffic). Held bays are taken again on the loaded supply; trips whose agent the loaded traffic does not have are settled with an estimate. A version 1 save had no parked household cars: they appear at home on the first day. In a version 2 save nobody cruised: car trips with no bay stand at the roadside by the door. Cars stopped between two loops on traffic the game no longer follows give up and stand where they are. A save without it had no household trips in traffic |
| Service vehicles | `services.dispatch` | The dispatcher's counters (next job and vehicle ids) and totals (calls, dispatched, completed, no fleet, expired, cancelled, legs by estimate, response time, and from version 2 calls chained on rounds); every service call not yet over (id, status, when called and when reached, vehicle and building answering it, and the call: category, kind, place, emergency, service time, the service's target and amount, how long it may wait; from version 2 what it loaded on its vehicle); every vehicle out (id, building, service type id, job, leg, the traffic agent driving it, when an estimated leg or work on site ends, where it goes, its building's place; from version 2 its load, the stops it made and the jobs of its round it carries home); and whether those agents are on the saved traffic (`ServiceDispatcher.Write`; `Simulation/Services/ServiceDispatchSystem.cs`, Order 545, after the traffic). Legs whose agent the loaded traffic does not have end at once. Handlers are code and register again. A save without it had no service vehicles out (see [design/SERVICES.md](design/SERVICES.md)) |
| Health service | `services.health` | Issue #289 (`HealthCare.Write`; `Simulation/Services/HealthSystem.cs`, Order 546, after the service vehicles whose jobs it refers to): the next emergency id, the day, this and last month's numbers (calls, answered by the city or the region, response time, on time, admitted, in corridors, deaths, life-threatening); emergencies not yet called and those an ambulance is on (household, person, age, cause, life-threatening, place, time due, draw, driven or estimated, job, response time); the patients in hospital (hospital, household, person, last day, corridor); outcomes not yet applied (household, person, health lost, died, cause); each hospital's beds and background patients; extra inpatients by source (disease, #290). A save without it had no emergencies under way (see [design/SERVICES.md](design/SERVICES.md)) |
| Disease | `services.disease` | Issue #290 (`Epidemics.Write`; `Simulation/Services/DiseaseSystem.cs`, Order 547): the flu vaccination campaign; this and last month's numbers (infections in billionths of a person, cases, days off work and school, ambulances, admissions, deaths, most ill on one day); every disease with its rates (id, name, spread, R0, infectious and immune days, season, imports, symptomatic share, hospital, ambulance and fatality rates, stay, vaccine, environmental rate), whether its outbreak was announced, and its neighbourhoods by cell (people, shares infected and immune and today's new infections, parts per billion); cases seeded for the next morning (disease, cell, people); disease's patients in hospital by the day they go home. Who is ill today is worked out each morning, not saved. A save without it had no disease (see [design/SERVICES.md](design/SERVICES.md) "Disease") |
| Post | `services.post` | The post (issue #296): the next round id; this month's mail, the part no post office serves and the share sorted in the city; totals (items due, delivered, rounds missed); this month's delivery rounds (id, office, parking place, stops, items a month and a day, time on site); the van call each round has out (job id, round); items due and delivered per office this month; and each office's reliability last month (`PostalLedger.Write`; `Simulation/Services/PostalSystem.cs`, Order 548, after the service vehicles whose job ids it names). A save without it has no rounds until the next month and every office at full reliability (see [design/SERVICES.md](design/SERVICES.md)) |
| Police | `services.police` | The arrests made but not yet filed with the courts; the police's counters and totals (next incident id, the game hour incidents were last drawn for, incidents, answered, arrests, unanswered, patrols, response time); every incident not yet over (id, place, severity, its dispatcher job, when reported) (`PoliceDepartment.Write`; `Simulation/Services/PoliceSystem.cs`, Order 546, after the service vehicles). Incidents whose job the loaded dispatcher lacks count as unanswered. The `police-presence` layer is saved with the number layers. A save without it had no police (see [design/SERVICES.md](design/SERVICES.md) "Police") |
| Fires | `services.fires` | Building fires (issue #288, `CityFires.Write`; `Simulation/Services/FireSystem.cs`, Order 546, after the service vehicles): the totals (started, spread, lost, put out, fought by the neighbouring towns), then every fire burning by the building's persistent id: its place, when it broke out, strength and damage, the seconds a crew needs, its fire engine's call (a dispatcher job), when the neighbours' brigade comes, when it was fought from and until and from what strength, whether the building is lost and since when, and whether it was put out; then every building marked by fire (`BuildingFire`), by entity in persistent-id order: burning, scorched or burnt out, strength, damage and the condition the fire left it at. A save without it had no fires (see [design/SERVICES.md](design/SERVICES.md) "Fire") |
| Waste | `services.waste` | Waste at the buildings (issue #283, `WasteLedger.Write`; `Simulation/Services/WasteCollectionSystem.cs`, Order 547, after the service vehicles): the totals (grams generated, collected, delivered, lost; disposal cost), then every building with waste by plot key: its place, the grams waiting, what it makes a day, the days since its last collection and its open collection call (a dispatcher job). Version 1 of `services.dispatch` (before rounds) reads with no load and nothing carried. A save without it had no waste anywhere (see [design/SERVICES.md](design/SERVICES.md) "Garbage") |
| Waste facilities | `services.waste-facilities` | Where waste goes (issue #284, `WasteFacilities.Write`; `Simulation/Services/WasteFacilitySystem.cs`, Order 548): the totals (grams recycled, composted, incinerated, landfilled, rejected, through transfer stations, exported in bulk; cents paid and earned), then by facility key (a service building id, or a negative key for a waste-to-energy plant's persistent id) the grams each landfill holds, and each facility's intake today and yesterday. The sites are not saved: read from the buildings. A save without it had empty landfills (see [design/SERVICES.md](design/SERVICES.md) "Waste facilities") |
| Deathcare | `services.deathcare` | Cemeteries, crematoria and hearses (issue #291, `DeathcareLedger.Write`; `Simulation/Services/DeathcareSystem.cs`, Order 549, after the service vehicles): the next id and the last day run; totals (deaths, buried, cremated, taken by the region, of those overdue); graves taken per cemetery and cremations this month per crematorium, by building id; then every deceased not yet laid to rest, by id: place, day of death, household id, state (at home, called, in a hearse, kept), hearse job and the building keeping them. A save without it had nobody waiting and every grave free (see [design/SERVICES.md](design/SERVICES.md) "Deathcare") |
| Floods and sanitation | `utilities.groundwater-works` | its system does not run there | `GroundwaterWorksTests` (the model's write and read) |
| `utilities.sanitation` | The water standing on each street (by the road's persistent id, micrometres), the sanitation field's cells and levels, and (version 2, issue #240) the water standing in each junction (by the road node's persistent id); a version 1 save has dry junctions until the next utility solve (`Simulation/Utilities/SanitationSaveSection.cs`, Order 156). A save without it opens with dry streets and a clean field |
| Flood damage | `utilities.flooddamage` | Each building and street a flood damaged while the water stands or the repair goes on (by its persistent id: the deepest water charged for, the damage, what it cost, when the repair ends, whether it is under water, whether its basement cars were charged), the flood under way and every flood since the game began (buildings, streets and cars damaged; what the city, households, firms and owners not in the game paid), and whether a flood is being charged (issue #241; `Simulation/Utilities/FloodDamageSession.cs`, Order 415, after the buildings). A save without it opens with nothing damaged |
| ECS entities | one section per system | Roads (`core.roads`, with the cables and mains under them), utilities (`utilities.networks`: points, lines, facilities, reservoir levels, operators); every new system adds its own |

Not saved: commands queued but not yet applied (a save is taken between
ticks, after the last one), the command history, timeline entries older
than the newest 200, and derived data (meshes, lanes), which is rebuilt. Lua rulesets, scenarios
and plugins must keep no state of their own: state belongs in the world, changed through commands.
Nothing in a Lua state is saved, so a plugin that counts days in a global or an upvalue behaves
differently after a save is opened; it must decide every hook from the world as it is (see
MODDING.md, "Plugins"). Plugins are loaded again, `on_load` included, when a save is opened, which
is why `on_load` and `on_unload` may not issue commands.

## The file

`<persistent data>/Saves/<name>.ossave`:

```
uint32  "OSSV"
int32   format version (SaveFile.CurrentFormatVersion, 1)
int32   header length, header      uncompressed, so the load page reads it fast
deflate:
  int32   chunk count
  chunk   string id, int32 version, int32 length, bytes     (one per section)
  uint64  FNV-1a hash of the chunks                           (catches damaged files)
```

The first chunk, `core.entities`, lists the persistent id of every entity a
section owns, and the id counter. Files are written to `name.ossave.tmp`
first and then renamed, so a crash never leaves half a save.

## Adding your system to saves

Every thread that adds state (traffic, zoning, utilities, people, the
economy...) writes one section. Nothing else needs editing: sections are found
by their attribute, also in C# mods.

```csharp
[SaveSection]
public sealed class HouseholdSaveSection : SaveSection
{
    public override string Id => "people.households";   // unique, never changes
    public override int Version => 1;                    // bump when the layout changes
    public override int Order => 300;                    // after the map (0), clock (10), game (20), roads (100)

    // Entities with any of these are this section's: they get persistent ids,
    // are destroyed before a load and exist (empty) before any section reads.
    public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<Household>() };

    public override void Write(SaveWriter w)
    {
        List<Entity> households = w.Owned(ComponentType.ReadOnly<Household>()); // persistent-id order
        w.Out.Write(households.Count);
        foreach (Entity h in households)
        {
            Household data = w.EntityManager.GetComponentData<Household>(h);
            w.WriteOwned(h);              // the record's key
            w.Out.Write(data.People);
            w.WriteEntity(data.Home);     // a reference: a building owned by the zoning section
        }
    }

    public override void Read(SaveReader r)
    {
        int count = r.In.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            Entity h = r.ReadEntity();    // already created, with its PersistentId
            r.EntityManager.AddComponentData(h, new Household { People = r.In.ReadInt32(), Home = r.ReadEntity() });
        }
    }

    // Optional: a save made before this system existed.
    public override void ReadMissing(SaveReader r) { }
}
```

Rules:

- **Give your entities persistent ids when you create them**:
  `PersistentIds.Assign(em, entity)`, or add `PersistentId` and set it from
  `PersistentIds.Take(em)` (see `RoadNetworkEditor.CreateNode`). Ids come
  from a counter that is saved, so they are the same on every replay, and
  sections write entities in id order: the same city always saves to the same
  bytes, which is what the determinism check compares. An owned entity
  without an id gets one at save time, in entity order, which is not stable
  across loads.
- **References are persistent ids.** `WriteEntity` / `ReadEntity` for any
  entity, yours or another section's. An entity nobody owns is written as
  `Entity.Null` with a warning.
- **Write every field explicitly** with `w.Out` (a `BinaryWriter`).
  `WriteRaw<T>` dumps an unmanaged struct as bytes; quick, but then any change
  to the struct needs a version bump.
- **Singletons that nothing refers to** (like `RoadNetwork`) need not be
  owned: write their values and set them on read.
- **Static state** (outside ECS) can be saved the same way, as
  `GameSaveSection` does for `GameSetup` and `GameSession`.
- Sections are read in `Order`, map first. Reading leaves unknown chunks out
  with a warning (a mod that was removed) and refuses chunks newer than the
  game.

## Versions and migrations

Two levels, both in `SaveMigrations`:

- **A section's layout.** Bump `Version`. Then either read the old layout in
  `Read` (`r.Version` says which) or register a byte upgrade, so `Read` only
  knows the current layout:
  `SaveMigrations.RegisterSection("people.households", 1, bytes => ...)`
  turns version 1 bytes into version 2.
- **The container**, or data moving between sections (a rename, a split).
  Bump `SaveFile.CurrentFormatVersion` and register the step from the old
  version in the `SaveMigrations` static constructor:
  `RegisterFile(1, file => file.Find("core.roads").Id = "roads.graph")`.

Steps chain (1 to 2 to 3...) and are kept forever, so a save from any earlier
version opens. A save from a newer version is refused with a message.

## Loading

`GameFlow.LoadGame(path, errors)` checks everything that can fail before it
changes anything:

1. Read the file and its check sum; upgrade it to this version's format.
2. Find the map: the folder it was played on; else any folder under
   `<persistent data>/Maps` with the same `map.json` (the map was moved);
   else, for an invented map, its description alone. A missing real map is
   an error that names it.
3. Resolve exactly the saved package versions and the saved ruleset; missing
   packages are listed.
4. Leave the running city if there is one, make a fresh ECS world, open the
   map, restore every section, and open the city, paused.

## Autosave and quick saves

- **Autosave** every 10 minutes of play (time while not paused) into
  `Autosave 1` to `Autosave 3`, overwriting the oldest. Settings > General >
  Autosave sets the interval or switches it off; the `autosave` console
  command too.
- **F5** saves to `Quicksave`, **F8** opens it.
- The pause menu (Esc) has **Save** (a name, the map and date by default;
  pressing again replaces an existing save) and **Load** (the same list as the
  start menu's Load page, with Delete).
- **Leaving asks to save.** Quitting to the main menu or the desktop (pause
  menu, the window's close button, Alt+F4) and opening another save from a
  city (Load, F8, the `load` command) first ask: save (the Save page, then
  leave; a failed save stays), don't save, or cancel. Nothing is asked when
  the city has not changed since it was last saved, autosaved or opened:
  `SaveGames.HasUnsavedChanges` compares the tick and the command count with
  those at that moment. The HUD shows the question
  (`GameFlow.AskBeforeLeaving`); unattended runs (`-batchmode`,
  `-osscreenshot`) quit without asking.

## Determinism checks

`WorldSaver.StateHash(em)` is a hash of everything the sections save. Two
worlds with the same hash save to the same bytes. The `statehash` console
command prints it; `SaveLoadTests` saves a city mid-game, loads it into a
fresh world, plays the same commands on both and checks the hashes match,
and that saving a loaded game gives the same bytes again. Every system that
adds a section is covered by those tests as soon as the scripted actions
reach it, so extend `SaveLoadTests.PlayerActions` when you add one.

The round trip runs the commands, lanes, traffic, transport, weather and
clock systems, with politics started from a test ruleset. Before the save
the scripted actions build and bulldoze roads, set a junction's lights and a
crossing, zone and start buildings, settle households, send traffic, open a
bus line whose first bus is on its way, place a utility connection and line,
place benches, lock and unlock scenario features, record an objective, set a
tax, force rain, and leave a transit line and a tax change open as proposals
(with their payloads); after it they add a bus, remove a bench, unlock
another feature and build on. Some sections are saved as they start, because
no command reaches them in that test; each has its own round-trip test:

| Section | Why not reached | Covered by |
| --- | --- | --- |
| `core.tunnels` | needs a hill the test map cannot promise | `UndergroundTests` |
| `core.roadworks` | the test opens its roads as they are built, for its bus line and traffic | `RoadWorksTests.WorksUnderWaySurviveSaveAndLoad` |
| `utilities.galleries` | no gallery is built there | `UtilityGalleryTests` |
| `transport.funiculars` | no command builds a funicular there (it needs a hill) | `FunicularTests` (the arithmetic only; the section by reading) |
| `transport.lifts` | no command builds a lift there (it needs two streets at different heights) | `StreetLiftTests`, `StreetLiftLinkTests` (the arithmetic and the walkway; the section by reading) |
| `transport.hubs` | no command groups a hub there | `TransitHubTests.HubsSurviveWritingAndReading` (the hubs' write and read; the section only calls them) |
| `underground.malls` | no command places a mall there | `UndergroundMallTests` (the arithmetic only; the section by reading) |
| `underground.stations` | needs a railway tunnel the test map cannot promise | `UndergroundStationTests` (the arithmetic only; the section by reading) |
| `roads.shared-structures` | no command adds a deck there (it needs a bridge or tunnel stretch) | `SharedStructuresTests` (the arithmetic only; the section by reading) |
| `governance` | needs a government hierarchy | `PendingDecisionsSaveTests` |
| `economy.world` | no economy runs in the test | `EconomyModelTests` (the model's write and read) |
| `utilities.groundwater` | its system does not run there | `TheGroundwaterSurvivesSaveAndLoad` (the section), `GroundwaterTests` (the field's write and read, and version 1's 500 m grid) |
| `utilities.sanitation` | its system does not run there | none yet: saved untouched, compared in the hash |
| `utilities.flooddamage` | its system does not run there | `StreetWaterAndTheSanitationFieldSurviveSaveAndLoad` writes and reads it with every section; saved untouched otherwise, compared in the hash |
| `camera.bookmarks` | not a command | `TheTimelineAndCameraBookmarksComeBack` |
| `camera.cinematic` | not a command | `CinematicPathTests.ItSurvivesWritingAndReading` (the path's write and read; the section only calls them) |

Bus riders in `transport.runs` need `TransitDemandSystem`, so the test's bus
runs empty; `TransitSaveTests` covers riders and people waiting.
