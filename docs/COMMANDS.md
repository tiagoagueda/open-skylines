# In-game commands

Every command the player can give the game: console commands, keyboard and
mouse controls, and the developer switches of the game's command line.
**Keep this file up to date in the same commit as any change to them.** A test
(`CommandsDocTests`) fails when a console command is missing here.

## Console

Open and close with **Ctrl+Shift+C**, in the menu or in a city. Enter runs a
command, Up and Down walk the history, Tab completes a command name, Esc
closes. Commands are not case sensitive.

| Command | What it does | Where it acts |
| --- | --- | --- |
| `help [command]` | Lists the commands, or explains one | Console |
| `clear` | Empties the console | Console |
| `debug [on\|off]` | Shows or hides the developer overlay (frame time, tick, map, terrain streaming), as F3 does; without an argument, switches it. Hidden at start, for the session only | This computer |
| `cheats` | Says which cheats the running game has; they are chosen on the new-game screen (see [UI.md](UI.md), "The new-game screen") | This computer |
| `pause` | Pauses or resumes the game | This computer (game speed) |
| `speed <1-16>` | Sets the game speed; the top bar's speed button cycles through pause, 1, 2, 4, 8 and 16 | This computer (game speed) |
| `run-until [info\|notable\|warning\|critical\|off]` | Runs at 16× until a notification of that importance or more, then pauses (warning when not said); `off` stops and goes back to the earlier pace (see [UI.md](UI.md), "Pausing") | This computer (game speed) |
| `pace day\|week\|month` | Calendar time per hour of play: 1 day, 1 week or 1 month (the default); without an argument, says what the pace in force means in play terms | Simulation, through the command queue (`SetCalendarPaceCommand`) |
| `date` | Shows the calendar date, the simulation tick and the pace | Read only |
| `notify info\|notable\|warning\|critical <text>` | Posts a test notification to the timeline | Notification timeline |
| `language [code]` | Lists the languages, or switches to one (`language en-GB`, `language pt-PT`), saved in `settings.json`. `language qps-ploc` is a made-up test language: translated text comes out accented and in brackets, so anything still in plain English skipped the translations | This computer |
| `music [next\|previous\|pause\|list\|play <number>\|rescan]` | Controls the music player; without an argument, says what is playing. `list` numbers the playlist for `play`. While the controls point at another app's music, `next`, `previous` and `pause` go to that app | This computer |
| `music source [game\|system\|auto]` | Shows or sets what the music controls play: the game's music, the music another app plays (through the system's media controls), or that app's music while it plays and the game's otherwise (saved in `settings.json`). Also says which system integration is in use, or why there is none (see [AUDIO.md](AUDIO.md)) | This computer |
| `sound [list [prefix]\|play <id>\|ambience\|reload]` | Lists the sounds of the loaded packages (and their problems), plays one, shows the ambience levels playing now, or reads the sound packages again | This computer |
| `version` | Shows the game and Unity versions | Read only |
| `save [name]` | Saves the city; without a name, under the map's name and date | Saves folder |
| `load <name>` | Opens a saved game, by its name or file | Leaves the city (asking to save first if it has changed) and opens the save |
| `saves` | Lists the saved games, newest first | Read only |
| `exportscenario <package.id> [name] [--nocity]` | Scenario editor only: exports the map and (unless `--nocity`) the city as a scenario package, replacing one with the same id and version (see [RULESETS.md](RULESETS.md) "Exporting from the scenario editor") | Content folder and exports folder |
| `exportmap <package.id> [name]` | Scenario editor only: exports the map alone as a map package, with no scenario or city, replacing one with the same id and version (issue #574; see [RULESETS.md](RULESETS.md) "Exporting from the scenario editor") | Content folder and exports folder |
| `autosave [minutes\|off]` | Shows or sets the minutes of play between autosaves (saved in `settings.json`) | This computer |
| `statehash` | Shows a hash of the whole simulation state, to compare two runs (see [SAVES.md](SAVES.md)) | Read only |
| `time [hh:mm\|+hours]` | Shows the time, the sun's height, sunrise, sunset, the moon's phase and the season; with a time (`time 21:30`) or a number of hours (`time +3`), moves the calendar forward to it, never back | Simulation, through the command queue (`AdvanceCalendarCommand`) |
| `winter [off\|basic\|standard\|full]` | Shows the snow on the roads, the winter service level and the last hour's ploughing and gritting; with a level, sets how many ploughs and gritters the city keeps | Simulation, through the command queue (`SetWinterServiceCommand`) |
| `roadwear` | Shows how worn the roads are, how many slow their traffic, and the repairs under way or waiting for money | Read only |
| `weather [kind] [hours]` | Shows the weather; with a kind (`clear`, `cloudy`, `fog`, `rain`, `heavyrain`, `snow`, `storm`, `wind`, `heat`, `cold`) forces it for some calendar hours (6 by default); `weather auto` hands it back to the simulation | Simulation, through the command queue (`SetWeatherCommand`) |
| `climate` | Shows the map's climate, this month's normals and whether climate change is on | Read only |
| `traffic trips [count]` | Adds trips (default 200, cars and pedestrians) between random points of the roads, leaving over the next five minutes | Simulation, through the command queue (`AddRandomTripsCommand`) |
| `traffic demo [size] [trips]` | Lays a demo street grid (default 4 by 4, 100 m blocks) with lanes, sidewalks and signals where the camera looks, and adds trips (default 400, cars and pedestrians) | Simulation, through the command queue (`StartTrafficDemoCommand`) |
| `traffic detail all\|none\|view` | Where traffic moves every tick: everywhere, nowhere (events only), or within 400 m of where the camera looks | Simulation, through the command queue (`SetTrafficDetailCommand`) |
| `traffic stats` | Agents moving (every tick or by events), arrivals, mean trip time, gridlocks and removals | Read only |
| `traffic clear` | Ends the demo grid or removes all trips; traffic starts over on the player's roads | Simulation, through the command queue (`ClearTrafficCommand`) |
| `parking [stats]` | Kerb bays and car-park spaces taken and in all, cars on their way to a bay, cars parked so far, trips that found no bay near, and parking charges paid | Read only |
| `parking ev` | Electric cars: how many and their average charge, cars plugged in at kerb chargers and the power they draw, charges at the destination and stops on the way, drivers who found no free charger, cars that ran flat, energy charged at the kerb, at home and at work, and charging fees paid | Read only |
| `parking list` | Lists the car parks, numbered by the order they were built, with their levels and positions | Read only |
| `parking place surface\|garage\|underground [levels]` | Places a surface, multi-storey or underground car park beside the road nearest where the camera looks, facing it; `levels` is the number of basement levels of an underground car park (1 to 5, default 2) | Simulation, through the command queue (`PlaceTransportFacilityCommand`) |
| `parking remove` | Removes the car park, depot or stop where the camera looks | Simulation, through the command queue (`RemoveTransportFacilityCommand`) |
| `parking zones` | The districts with kerb parking rules (issue #183) and what the rules did: car trips that passed over residents' bays or bays with too short a time limit, cars that paid and how much, parkings on a permit, permits paid | Read only |
| `parking zone <district #> [fee <cents>\|city] [limit <min>] [permits none\|exempt\|only] [permit <cents a year>]`, `parking zone <district #> off` | Sets a district's rules for the general bays on its kerbs, starting from those it has: the hourly charge (or the city's), a time limit (0 for none), residents' permits (none, residents park free and without the limit, residents only) and a permit's yearly price; `off` takes them away | Simulation, through the command queue (`SetDistrictParkingCommand`, `roads.traffic`) |
| `bus [stats]` | Bus lines, buses on the road and the riders on them, stop calls, riders who arrived or gave up, legs with no route and buses lost on the way; with tram or trolleybus lines, how many have no power on their wires, departures held for want of power or battery, and trolleybus legs run on the battery | Read only |
| `bus lines [yesterday]` | Supply and demand of each line today (or yesterday): shape, bus type, buses running and needed at peak, headway now, round time; riders (real trips and simulated riders), average load and peak load against capacity, people left behind full buses, average wait, busiest hour, people waiting now, fares; operator, bus-km, running cost and the share fares cover (see [TRANSIT.md](TRANSIT.md)) | Read only |
| `bus list` | Lists the depots and stops, numbered by the order they were built (with each depot's free bays), and the lines | Read only |
| `bus place depot\|stop\|shelter\|tram-depot\|rail-depot\|station\|main-station\|hs-station\|coach-terminal` | Places a bus depot (beside the nearest road, facing it), a stop with or without a shelter (beside the nearest road), a tram depot (its gate on a street with tram track), a train depot (its gate on a railway), a rail station with a 160 m platform (`station`), a 240 m one (`main-station`) or a 400 m high-speed one (`hs-station`, #209), its platform along a railway, or a coach terminal (beside the nearest road; a depot for 12 coaches and a stop with three bays), where the camera looks. Trams call at stops beside tram track; a line from a train depot runs trains and calls at rail stations, with trains no longer than their platforms | Simulation, through the command queue (`PlaceTransportFacilityCommand`) |
| `bus line <depot #> <stop #> <stop #>... [buses <n>] [kind <kind>]` | Opens a line from a depot through stops in order and back round to the first (a loop; `bus shape` makes it run there and back), with numbers from `bus list` (default 2 vehicles), run by the rules' default operator: city buses from a bus depot, low-floor trams from a tram depot (every stop must then be beside tram track), trains from a train depot. `kind` chooses the kind of line (`bus`, `trolleybus`, `coach`, `tram`, `metro`, `commuter`, `intercity`, `high_speed`); without it the kind is automatic (a train line takes the first of commuter, metro, intercity and high-speed whose trains fit and reach every station). The kind sets the first vehicle and the starting timetable (see [TRANSIT.md](TRANSIT.md), "Kinds of line") | Simulation, through the command queue (`AddBusLineCommand`) |
| `bus buses <line> <n>` | Sets how many buses a line runs, up to the free bays of its depot | Simulation, through the command queue (`SetBusLineBusesCommand`) |
| `bus shape <line> loop\|twoway` | Runs a line round its stops (`loop`) or out through them to the far terminus and back through them in reverse (`twoway`); buses rest at each terminus | Simulation, through the command queue (`SetBusLineServiceCommand`) |
| `bus timetable <line> standard\|every <min>\|peak <min> offpeak <min>` | Sets how often a line runs: the standard urban timetable (every 8 minutes in the weekday peaks, 12 between, 20 in the evening, less at weekends, 6 to midnight), every N minutes all day, or N minutes in the weekday peaks (7-10, 16-20) and M otherwise. Fewer buses than the headway needs run as evenly as they can | Simulation, through the command queue (`SetBusLineServiceCommand`) |
| `bus timetable <line> preset urban\|frequent\|suburban\|rural\|daynight` | Gives a line a ready-made timetable: frequent (every 5 minutes at peak, 8 between, 15 in the evening), urban (the standard one), suburban (15 at peak, 30 otherwise, hourly on Sundays) or rural (hourly on weekdays 7 to 20, two-hourly on Saturdays, none on Sundays) or daynight (every 10 minutes from 7 to 20 and every 30 at night, round the clock) | Simulation, through the command queue (`SetBusLineTimetableCommand`) |
| `bus timetable <line> weekday\|saturday\|sunday <hh:mm-hh:mm/min>...` | Sets one kind of day's service periods, each from, to and minutes between departures (0: none), e.g. `bus timetable 1 weekday 6-7/15 7-10/6 10-16/10 16-20/6 20-24/20`; nothing after the day: no service that day. Periods must not overlap and end by midnight | Simulation, through the command queue (`SetBusLineTimetableCommand`) |
| `bus stops <line> <stop #> <stop #>...` | Gives a line a new list of stops, in order, with numbers from `bus list`: to add, drop or reorder stops | Simulation, through the command queue (`SetBusLineStopsCommand`) |
| `bus outside <line> <x> <z> [km]` / `bus outside <line> off` | Sends a coach line out of the map by the road end at the map edge nearest (x, z), within 150 m, to a town km beyond (60 by default): the line then runs from its terminal through its stops to the edge and back, its coaches away for the trip beyond. `off` keeps it in town. Coach lines only (#185) | Simulation, through the command queue (`SetBusLineOutsideCommand`) |
| `bus vehicle <line> <type>` | Changes a line's vehicles. From a bus depot: `bus.city` (90 places), `bus.articulated` (140, boarding at every door), `bus.midi` (electric midibus, 55 places), `bus.mini` (electric minibus, 22 places: for low-demand lines to isolated areas), `coach.standard` (53 seats, one door) or `trolleybus.standard` (90, keeps to the wires, 20 km on its battery). From a tram depot: `tram.lowfloor` (200), `tram.heritage` (50), `tram.streetcar` (92) or `tram.hill` (58, metre gauge, climbs 13.5 %); see [TRANSIT.md](TRANSIT.md), "Trams and trolleybuses" | Simulation, through the command queue (`SetBusLineServiceCommand`) |
| `bus vehicles <line>` | Compares every vehicle the line could run on its timetable: vehicles in service and fleet with spares, comfortable places an hour at peak, yearly cost (running and fleet), CO₂, and for battery buses how many the range needs | Read only |
| `bus fleet [line]` | Every transit vehicle owned (or a line's): fleet number, type, operator, line, state (in service, spare, in the workshop, idle), age, km, condition, breakdowns, value, and whether it is past its service life; lines short of vehicles | Read only |
| `bus buy <type> [n] [operator]` | Buys vehicles for an operator's fleet (the municipal company's by default), idle until a line takes them (`BuyTransitVehiclesCommand`) | `transport.lines` |
| `bus sell <#>...\|idle\|old` | Sells vehicles by fleet number, every idle one, or every one past its service life; lines that lose one buy a new one (`SellTransitVehiclesCommand`) | `transport.lines` |
| `bus operator <line> <operator>` | Hands a line to an operator of the rules: `municipal` (the municipality's company: it keeps the fares and pays every cost) or `concession` (a private operator under a gross-cost contract, paid per bus-km) | Simulation, through the command queue (`SetBusLineServiceCommand`) |
| `bus close <line>` | Closes a line; its buses finish the leg they are on | Simulation, through the command queue (`RemoveBusLineCommand`) |
| `bus remove` | Removes the depot or stop where the camera looks (lines that lose their depot, or all but one stop, close) | Simulation, through the command queue (`RemoveTransportFacilityCommand`) |
| `transit [stats]` | How today's trips were made (walking, cycling, car, public transport), trips with no public transport journey, riders who gave up or were stranded, riders on their way, and the fares | Read only |
| `transit yesterday` | The same for yesterday | Read only |
| `transit freight` | Vans and lorries on the road, vehicles sent by size, loadings and unloadings at the kerb, in yards and at docks, kerbside ones at a loading zone and with none near, vehicles that double-parked, time queuing for bays, and shipments delivered | Read only |
| `transit import` | Opens the map's real lines and stops: GTFS feeds (zip) in its `gtfs` folder, else the OpenStreetMap routes downloaded with its streets; posts how many opened and why others could not run (see TRANSIT.md) | Simulation, through the command queue (`ImportTransitLinesCommand`) |
| `follow [vehicle\|citizen\|building\|stop]` | Follows something of that kind near the view, or stops; without an argument, says what the camera follows | This computer (camera) |
| `view orbit\|chase\|eyes` | How the camera follows: around the target, behind it, or through its eyes | This computer (camera) |
| `citizencam` | Looks through the eyes of a resident near the view; again for another one | This computer (camera) |
| `photo` | Opens or closes photo mode | This computer (camera) |
| `screenshot [1\|2\|4] [ui]` | Takes a screenshot at 1, 2 or 4 times the screen size; `ui` keeps the interface in it. Files go to `<persistent data>/Screenshots` | This computer |
| `cinematic [add\|undo\|clear\|play\|stop\|loop\|go <n>\|seconds <s>]` | The cinematic camera: lists the keyframes, or adds the view as the next one, removes the last, clears them, plays or stops the path (Esc stops it too), switches looping, flies to keyframe n, or spaces the keyframes s seconds apart (0.5 to 60); see [CAMERA.md](CAMERA.md) | This computer (camera); the path is saved with the game |
| `bookmark [save\|go\|clear <1-9> [name]]` | Lists the saved camera views, or saves, goes to or clears one (per map, in `<persistent data>/Bookmarks`) | This computer (camera) |
| `camera [goto <x> <z> [yaw] [distance]\|demo]` | Shows where the camera looks; `goto` flies there (map metres); `demo` adds cars, residents and a tower to follow until traffic and people arrive | This computer (camera) |
| `budget` | Shows the municipal balance, last month's income and spending line by line, and debt against the legal limit | Read only |
| `tax [id percent]` | Lists the taxes with their rates and allowed ranges, or sets one (`tax income 2.5`) | Simulation, through the command queue (`SetTaxRateCommand`) |
| `fee [id amount]` | Lists the fees per household and month, or sets one (`fee waste 10`) | Simulation (`SetFeeCommand`) |
| `loan [take amount [years] \| repay id [amount]]` | Lists loans; borrows from a bank (default 20 years) within the legal debt limit; repays part or all of a loan | Simulation (`TakeLoanCommand`, `RepayLoanCommand`) |
| `grant [id]` | Lists the grants the ruleset offers and how each application stands, or applies for one | Simulation (`ApplyForGrantCommand`) |
| `bankruptcy [accept]` | Shows whether the municipality is sound, insolvent or under the state's recovery programme; `bankruptcy accept` accepts bankruptcy while insolvent (issue #306) | Simulation (`DeclareBankruptcyCommand`) |
| `incentive industry\|* relief% years [rent%]` | Offers firms founded from now a business tax break for some years and pays part of their rent (`incentive office 50 5 25`); zeros withdraw it | Simulation (`SetIncentiveCommand`) |
| `landoffer [landuse discount% years]` | Lists the cheap land offers, or offers firms founded from now on premises of a land use part (100 = all) of their rent for some years, paid by the budget (`landoffer industrial 100 10`); a zero discount withdraws it | Simulation (`SetLandIncentiveCommand`) |
| `training [seats cost]` | Shows the training courses, or trains up to that many unskilled job seekers a month at that cost each (`training 20 1500`); 0 seats stops them | Simulation (`SetTrainingProgrammeCommand`) |
| `renovationgrant [percent]` | Shows the renovation grant, or sets the share of private owners' renovations the budget pays (`renovationgrant 30`) | Simulation (`SetRenovationGrantCommand`) |
| `economy [demo [households]]` | Summarises firms, jobs, wages and freight; `economy demo 3000` adds made-up households, premises, road links at the map edges and a neighbouring town, to watch the economy before people, zoning and traffic exist | Read only; `demo` through the command queue (`StartEconomyDemoCommand`) |
| `goods` | Lists every good: average local price, and how much was made, used, imported and exported last month | Read only |
| `firms [industry]` | Counts firms and workers per industry, or lists one industry's firms | Read only |
| `people` | Population at a glance: residents, households, work, births, deaths, migration, today's trips, vacant homes | Read only |
| `people household <id>` | One household and each of its people | Read only |
| `people stub <homes> <jobs>` | Adds stand-in homes and jobs (developer); the homes are only offered while the city has no zoned homes | Simulation, through the command queue (`AddStubHomesAndJobsCommand`) |
| `people shelter <beds>` | Adds stand-in shelter beds for homeless households (developer, issue #268); they last until services build real shelters | Simulation, through the command queue (`AddStubHomesAndJobsCommand`) |
| `housing` | The social housing stock (buildings, homes, vacant) and its rules: income ceiling, rent, upkeep, the municipality's share (issue #267) | Read only |
| `housing social [x z]` | Takes the finished residential building where the camera looks (or at x z) into social housing, paying the municipality's share of its price | Simulation, through the command queue (`TakeIntoSocialHousingCommand`) |
| `housing release [x z]` | Gives that building back to the housing market; its tenants stay at market rents | Simulation, through the command queue (`ReleaseSocialHousingCommand`) |
| `expropriate [demolish] [x z]` | Proposes expropriating the private building where the camera looks (or at x z) for its compensation, and with `demolish` pulling it down afterwards (issue #324); politics decides as the ruleset's `expropriation` says | Simulation, through the command queue (`ExpropriateBuildingCommand`) |
| `people settle <households>` | Moves up to that many households with a census-like mix of ages into vacant homes (developer) | Simulation, through the command queue (`SettleHouseholdsCommand`) |
| `road [list \| cost [metres] \| <preset> \| parking\|bikes\|sidewalks\|median\|narrow on\|off \| <supplement> on\|off \| parking parallel\|angled\|perpendicular \| bays <use> <per 100 m> \| charger ac\|ac22\|dc\|dc150 \| surface <lane> <surface> \| utility <kind> on\|off \| gauge standard\|metre\|<mm> \| speed <km/h> \| slope [terrain\|adapt\|elevated\|tunnel] \| bridge [auto\|viaduct\|girder\|arch\|cable\|suspension] \| height [<m>] \| walls [on\|off] \| dig [auto\|cut\|tbm\|blast\|immersed] \| bores [auto\|one\|twin] \| services [road\|own\|utilities\|energy\|all] \| roundabout [compact\|single\|two-lane\|turbo\|signalised] [here]]` | Chooses the road preset the road tool builds (`road list` names them, `road avenue` picks one) and composes its cross-section; `road slope` shows or sets how new roads meet the ground (follow the terrain, constant slope with the terrain adapted, constant slope elevated where high, or elevated where high and in a tunnel where deep); `road bridge` shows or sets the bridge type of elevated roads (auto picks the cheapest that does each span); `road height 12` stands new road ends 12 m above the ground (constant slopes only, 0 to 120 m; in tunnel mode `road height -20` puts them 20 m below the ground, down to -120 m); `road walls on` builds new roads with retaining walls instead of sloped cuttings and embankments (issue #571); `road dig` shows or sets how tunnels are dug (the method the ground suggests, cut and cover, tunnel boring machine, drill and blast, immersed tube under water); `road bores` shows or sets how their bores are laid out (as the tunnel rules suggest, one bore, or twin bores, one per direction); `road services` shows or sets the utility lines tunnels carry through the bore (only the road's own; own supply: low voltage and fibre; utilities: medium and low voltage, fibre, water; energy: 60 kV and 15 kV, fibre, gas, district heating; all); `road roundabout` shows or picks the size the roundabout tool places, and with `here` places one where the camera looks (on the junction or road there, or on open ground); without arguments, shows the cross-section. Supplements: `water`, `gas`, `fibre`, `telephone`, `cable-tv`, `lv`, `mv`, `sewer`, `storm`, `heating`, `bus`, `wide`, `narrow-pavements`, `trees`, `tram`, `trolleybus` (e.g. `road sewer on`). `road gauge metre` (or `iberian`, `standard`, a number of millimetres) sets the gauge of the road's tram track; trams only run on track of their own gauge Kerb parking: `road parking parallel|angled|perpendicular`, `road bays disabled|ev|loading|taxi|police|ambulance <per 100 m>` (0 removes), `road charger ac|ac22|dc|dc150` (7.4, 22, 50 or 150 kW). `road cost [metres]` prices the chosen road (default 100 m) item by item with its yearly upkeep, says whether it is the state's, and gives the length and upkeep of the city's and the state's roads | This computer (the road tool); building goes through the command queue |
| `underground [xray \| slice [depth] \| off]` | Without an argument, counts what lies below ground (utility lines, basements, underground car parks, tunnels) and says where the ground model comes from; otherwise switches the underground view: see through the ground, cut it away to a depth in metres, or back to normal | This computer (the view); the count is read only |
| `tunnel` | Counts the city's tunnelled road segments, their length and how they were dug, the power they draw, their yearly upkeep, and how many are dark for want of power; then each road tunnel's dangerous-goods category, whether a fire or works close it and when its next maintenance is, and the fires so far (issue #235) | Read only |
| `tunnel adr [A\|B\|C\|D\|E\|auto]` | The road tunnel where the camera looks: without a letter, its dangerous-goods category (ADR) and what it keeps out; with one, sets it (`auto`: as the tunnel rules suggest). See "Dangerous goods" in [TUNNELS.md](TUNNELS.md) | Simulation, through the command queue (`SetTunnelDangerousGoodsCommand`, `roads.traffic`) |
| `tunnel close <days> [half]` | Closes the road tunnel where the camera looks for works now, for 1 to 3650 days; `half` keeps half its lanes open (two or more lanes each way) | Simulation, through the command queue (`CloseTunnelForWorksCommand`, `roads.build`) |
| `tunnel fire [car\|lorry\|major]` | Sets off a fire in the road tunnel where the camera looks, as if it had broken out by itself (a car's by default) | Simulation, through the command queue (`StartTunnelFireCommand`) |
| `tunnel road <lanes> [oneway] [tbm\|box\|blast] [one\|twin]` | Sizes a road tunnel's bores by the tunnel rules: inside and dug sizes, one bore or twin bores (centres apart, width in all), free area. `box` is cut and cover or an immersed tube, `blast` a horseshoe | Read only |
| `tunnel rail <kind> <1\|2> [overhead\|third\|none] [gauge] [tbm\|box\|blast] [one\|twin]` | Sizes a rail tunnel's bores for a kind of line (light, metro, commuter, heavy, hs), one or two tracks, its electrification and gauge (standard, iberian, metre or millimetres); fast lines get room for the air trains push | Read only |
| `tunnel rules` | The tunnel rules in force: grade limit, longest two-way single bore, lighting, ventilation and exit spacing, speed limits | Read only |
| `underground dig <x1> <z1> <x2> <z2> <depth> [width] [height]` | Prices a trial dig between two map points, its floor `depth` metres below the surface (default 10 m wide, 7 m high), with each method (cut and cover, tunnel boring machine, drill and blast; ★ marks the one the ground suggests), and checks it against what is already below ground: what it runs into and what clears it (deeper, shallower, moving the lines in the way) | Read only |
| `mall [arcade \| centre [levels] [heading] \| remove]` | Without an argument, lists the underground shopping malls (levels, shops let, whether a station is linked); otherwise builds an arcade (1 or 2 levels) or a shopping centre (1 to 3) under where the camera looks, its main entrance facing `heading` degrees, after checking a street is near and nothing below ground is in the way, or fills in the mall there | Simulation, through the command queue (`PlaceUndergroundMallCommand`, `RemoveUndergroundMallCommand`) |
| `flights` | The planes (issue #220): how many, the take-offs and landings so far, then each airport with its stands, movements an hour and the heading planes take off and land on, and each of its planes with its type, what it is doing (on the approach, landing, taxiing in, parked, pushing back, taxiing out, holding short, lining up, taking off, climbing out), its stand, speed, height above the runway and place; see "Flights" in [AVIATION.md](AVIATION.md) | Read only |
| `airport [regional \| international [heading] [length] [left \| right] \| remove]` | Without an argument, lists the airports (number, runway, length, stands, passengers an hour and a year and what limits them); otherwise builds a regional or international airport with its runway's middle where the camera looks, on `heading` degrees (0 by default), `length` metres (the type's default by default, whole 60 m pieces), the terminal to the `left` or `right` (default) of the heading, or closes the airport where the camera looks; see [AVIATION.md](AVIATION.md) | Simulation, through the command queue (`PlaceAirportCommand`, `RemoveAirportCommand`) |
| `funicular [street \| hill <heading> <length> \| street \| hill <x1> <z1> <x2> <z2> \| remove]` | Without an argument, lists the funiculars (number, length, climb, yesterday's riders, fares and costs, today's riders); otherwise builds a street funicular (a Lisbon ascensor) or a hill funicular from where the camera looks, `length` metres towards `heading` degrees, or between two points (the lower end becomes the bottom station), after surveying the ground, or takes up the one where the camera looks; see [TRANSIT.md](TRANSIT.md), "Funiculars" | Simulation, through the command queue (`PlaceFunicularCommand`, `RemoveFunicularCommand`) |
| `lift [tower \| panoramic [x z] x z \| remove]` | Without an argument, lists the street lifts (climb, a cabin every so many seconds, people an hour each way, seconds across against the stairs); otherwise builds a street lift tower (after Lisbon's Santa Justa) or a panoramic lift between two points, or from where the camera looks to a point (the lower end becomes the foot of the shaft, the upper where its footbridge lands), after checking the climb and that both ends reach a street with a sidewalk at their level, or takes down the one where the camera looks; see [TRANSIT.md](TRANSIT.md), "Street lifts" | Simulation, through the command queue (`PlaceStreetLiftCommand`, `RemoveStreetLiftCommand`) |
| `cablecar [gondola \| tricable \| chairlift \| chairlift.detachable \| tbar \| carpet <x1> <z1> <x2> <z2> [<x3> <z3>...] \| remove <number>]` | Without an argument, lists the cable cars and ski lifts (stations, length, towers, riders this month and last, fares; for a ski lift the grade of the run beside it and whether it runs now: the wind, the snow); otherwise builds a gondola lift, a tricable gondola or a ski lift (#426: any cable car type by its id, or its word after `cable.` or `ski.`) through stations at the points given, in order (`AddCableCarLineCommand`; the towers go where the ground needs them), or takes down a line by number (`RemoveCableCarLineCommand`); `cablecar run|run-snow <x1> <z1> <x2> <z2> [...]` lays a ski run from its top down, with snowmaking for `run-snow` (`AddSkiRunCommand`), and `cablecar remove-run <n>` removes one (`RemoveSkiRunCommand`). See [TRANSIT.md](TRANSIT.md), "Cable cars" |
| `ferry [passenger \| ropax <x1> <z1> <x2> <z2> [<x3> <z3>...] \| remove <number> \| every <number> <peak minutes> <other minutes> \| every <number> default]` | Without an argument, lists the ferry lines (piers, length over the water, vessels, the headway now, riders, cars and fares this month and last); otherwise opens a passenger (catamaran) or car (ro-pax) ferry line through piers at the points given, in order, after checking each pier is at the water's edge with water deep enough and finding the way over the water (`AddFerryLineCommand`), closes a line by number (`RemoveFerryLineCommand`), or sets how often its ferries sail in the weekday peaks and otherwise, or back to the standard timetable (`SetFerryTimetableCommand`). See [TRANSIT.md](TRANSIT.md), "Ferry lines" | Simulation, through the command queue |
| `airtour [balloon \| airship \| helicopter <x> <z> [<heading>] \| remove <number>]` | Without an argument, lists the balloon fields and airship masts (last round, craft in the air, next launch time, flights, passengers, grounded rounds, people turned away and tickets this month, passengers last month); otherwise builds a hot-air balloon field or an airship mast and hangar with its middle at the point given, its long side facing the heading (degrees from north, 0 if left out) (`AddAirTourSiteCommand`), or takes one down by number (`RemoveAirTourSiteCommand`). See [TRANSIT.md](TRANSIT.md), "Balloons and airships" | At the point given |
| `heli [pads \| corridors \| line <from pad> <to pad> [<type>] \| remove <number>]` | Without an argument, lists the helicopter shuttle lines, their last day and their way over the town; `pads` lists the pads (placed heliports and rooftop helipads by id, airports below 0); `corridors` lists the flight corridors the player drew; `line` opens a shuttle between two pads (`AddHeliLineCommand`, the first `helicopters` type unless one is named); `remove` closes one (issue #425) |
| `robotaxi [whole <type>]` | Lists each robotaxi service's service area (the whole municipality, or its km²) and the rides refused for starting or ending outside it; `whole` gives a service the whole municipality again (`SetServiceAreaCommand`, issue #423) |
| `monorail [straddle \| suspended <x1> <z1> [via] <x2> <z2>... \| trains <number> <count> \| remove <number>]` | Without an argument, lists the monorails (stations, length, trains and how often they come, riders this month and last, fares, running costs); otherwise builds a straddle-beam or a suspended monorail through the points given, in order: each is a station, except one after `via`, a bend the beam curves round (the first and last must be stations); it reports the beam, piers, trains, people an hour each way, time end to end and price (`AddMonorailLineCommand`). `trains` sets how many trains a line runs, buying new ones (`SetMonorailTrainsCommand`); `remove` takes a line down by number (`RemoveMonorailLineCommand`). See [TRANSIT.md](TRANSIT.md), "Monorails" | Simulation, through the command queue |
| `junction [auto \| none \| priority \| stop \| lights \| green <s> \| offset <s\|auto> \| arm <n> major\|yield\|stop\|auto \| crossing <n> marked\|unmarked\|none\|auto \| toll <euros> \| gantry <euros> \| reset]` | The junction where the camera looks: without arguments shows its control and numbers its roads; otherwise sets the control, green time, cycle offset, each road's sign or crossing, or goes back to the game's choice. `toll` and `gantry` put a toll barrier or electronic gantry on the road where the camera looks | Simulation, through the command queue (`SetJunctionCommand`, `SetJunctionArmCommand`, `ResetJunctionCommand`) |
| `structure [add <preset> right\|left\|below\|above]` | The bridge or tunnel where the camera looks: without arguments lists the decks it carries; `add` puts a second deck on it (issue #34): a railway or road beside its own deck on the right or left, a barrier between (in a tunnel, a second cell), or a second level below or above it (bridges only); `<preset>` is any road or railway preset id. The new deck has its own ends: lay its approaches with the road tool. See "Bridges and tunnels carrying more than one kind of transport" in [ROADS.md](ROADS.md) | Simulation, through the command queue (`AddStructureDeckCommand`) |
| `parallel [templates \| use <id> \| add <kind> <preset> <offset> [spacing] \| set <n> offset\|preset\|spacing\|phase\|turn\|reversed <value> \| remove <n> \| save [name] \| delete <id> \| reload \| build <x1> <z1> <x2> <z2> [<bend x> <bend z>]]` | Shows the template the parallel tool lays: each strand left to right with its preset, offset from the path, width and the clear gap to the next. Edits it to the centimetre (kinds `road`, `rail`, `utility`, `props`; offsets in metres right of the path, negative left; rail presets by id or words such as `heavy single none`), saves it as your own (`<persistent data>/ParallelTemplates`), deletes a saved one, reads the folder again, or lays it along a straight or bent path in map metres. See [PARALLEL.md](PARALLEL.md) | This computer (the parallel tool); `build` goes through the command queue (`BuildParallelCommand`) |
| `lanes` | Counts lanes, turns, conflicts and junctions by control | Read only |
| `rail [<kind> <tracks> <electrification> <system> <gauge> \| dual \| <preset>]` | Chooses the railway preset, one axis at a time and in any order: kind (`light`, `metro`, `commuter`, `heavy`, `hs`), tracks (`single`, `double`, `triple`, `quad`), electrification (`none`, `overhead`, `third`), power system (`25kV`, `15kV`, `3kV DC`, `1.5kV DC`, `750V DC`), gauge (`standard`, `iberian`, or millimetres) and `dual` for dual gauge (`single-gauge` to go back); or a preset id. The words change only their own axes of the track tool's railway, and the tool lays the result (as the Tracks menu's rows do, issue #612) when the rules offer it. Shows the preset: width, speed, clearance, tightest curve, steepest grade, cost a km and who builds it; without arguments, the tool's | This computer (the track tool) |
| `rail list [words...]` | Lists the railway presets whose ids contain every word (`rail list heavy quad iberian`) | Read only |
| `power` | Electricity used and available, and how many buildings are powered, tripped, shed or not connected, from the last check of the network; with rooftop solar, the homes with panels, their peak, what they make now and what went back into the grid | Read only |
| `rooftop_solar [subsidy <percent> [yearly cap in euros]]` | Homes with rooftop solar, what a home's panels and heat pump cost this year, the state's and the city's subsidies (issue #36); `subsidy` sets the share of the cost the city pays medium- and low-income households and its yearly cap (0 for none; `subsidy 0` ends it) | `subsidy` through `SetRooftopSolarSubsidyCommand` |
| `water` | Water delivered and asked for, and how many buildings are fine, dry, short, at low or high pressure, or not connected | Read only |
| `sewage` | Sewage let out, collected, treated and spilled untreated, how many buildings are fine, backing up, on sewers leading nowhere or not connected, and what soaks into the ground | Read only |
| `unconnected` | How many buildings the electricity grid, water mains or sewers the city has have never reached (an outage later does not count), for each | Read only |
| `gas` | Gas burned and available, how many buildings get gas, are cut or not connected | Read only |
| `heating` | District heat delivered and what the plants make, buildings heated, cut or not connected, and how many buildings are cold for want of gas or district heat | Read only |
| `fibre` | Premises on fibre and what the exchanges serve, buildings on fibre, over capacity or not connected | Read only |
| `telecom` | Telecommunications as a whole: the year's expected internet speed and the buildings short of it, buildings on fibre, a telephone line or a mobile cell, the average speed, the telephone exchanges' pairs in use, and television (analogue, digital, over broadband, none) | Read only |
| `storm` | The rain now, what runs off roofs and roads, what the drains could not take, how many streets have water on them (and how many of those are closed to cars), and how many buildings are flooded | Read only |
| `flood` | The streets with water standing on them, deepest first, with the depth and who can still use each (everyone slowly, no bicycles, buses and cars, buses only, nobody); how many trips went round flooded streets or gave up; and what the flood under way (or the last) and every flood so far damaged, and who paid: the city, households, firms, owners not in the game (issue #241) | Read only |
| `sanitation [<x> <z>]` | Without a point: how many 64 m areas sewage backing up, cesspits, untreated spills, floods and dirty wells have hit lately, and the lowest land value they leave. With a map point (metres): each level there and what it costs homes in quality of life, health and land value | Read only |
| `groundwater [<x> <z>]` | Without a point: how much groundwater pumping has lowered and sewage has polluted, and how many wells are low, polluted, closed or dry. With a map point (metres): the water table there, its change from natural, and its wastewater share | Read only |
| `utility operator` | Lists each utility layer (power generation to storm drainage) with its owner and, for municipal layers, who runs it; a concession's contract: its end, terms, last month's service, rent and penalties paid and what buying it out costs now (issue #243) | Read only |
| `utility costs` | What the utility networks cost the city a month: upkeep of its lines and works, staff, energy and fuel, and how many lines and works it pays for or another level or a concessionaire does | Read only |
| `utility operator <layer> direct\|concession` | Runs a municipal layer directly or hands it to a concessionaire, as the ruleset allows (layers as `utility operator` lists them, such as `power_low_voltage`); handing it over signs a contract under the ruleset's `concessions` terms, taking it back early pays compensation (refused when the city cannot afford it) | Simulation, through the command queue (`SetUtilityOperatorCommand`) |
| `trade` | The electricity and water contracts with neighbouring municipalities (issue #245): each one's neighbour, direction, capacity, price and months left, and what they bought and sold a month at the last check of the networks | Read only |
| `trade offers` | For each neighbour an electricity or water connection of the city's own networks reaches: the interconnectors' capacity, and what it would sell and buy on a year's contract, up to how much and at what price | Read only |
| `trade sign <neighbour> power\|water import\|export <MW or L/s> <months>` | Signs a contract at the neighbour's price now (6 to 120 months; refused without an interconnector to it or beyond what it takes) | Simulation, through the command queue (`SignTradeContractCommand`) |
| `trade end <contract>` | Ends a contract early | Simulation, through the command queue (`EndTradeContractCommand`) |
| `agreements` | The agreements with neighbouring municipalities and the region (issue #336): each one's number, partner, kind, terms, months left and what it moved last month; then the talks under way, numbered: counter-proposals, the neighbours' own offers, talks broken off | Read only |
| `agreements partners` | Each summed neighbour (number, residents, relations with the city) with what it would open with for taking its waste, emergency cover and shared transit, and the region's opening share and funds left | Read only |
| `agreements propose <partner> waste take\|send <tonnes> <euros a tonne> <months>` / `... transit <share %> <months>` / `... cover give\|get <euros a month> <months>` / `agreements propose <partner\|region> costs roads\|transport\|utilities\|services <share %> <ceiling euros> <months>` | Proposes an agreement: the city takes (`take`) or sends (`send`) waste, its transit serves the neighbour for a share of the running costs, the city gives (`give`) or gets (`get`) emergency cover, or the neighbour (cost sharing) or the region (co-funding) pays a share of a kind of construction up to a ceiling. The partner's answer (accepted, a counter-proposal, refused, talks broken off) goes to the timeline; accepted terms go through the city's `agreement` approval (see "Agreements with the neighbours and the region" in [POLITICS.md](POLITICS.md)) | Simulation, through the command queue (`NegotiateAgreementCommand`, needs `politics.agreements`) |
| `agreements accept <talks>` | Takes the partner's counter-proposal or offer in the numbered talks | Simulation, through the command queue (`NegotiateAgreementCommand`) |
| `agreements end <agreement>` | Ends an agreement early (the partner's relations with the city fall) | Simulation, through the command queue (`EndAgreementCommand`) |
| `utility demo` | Builds a small town at the map centre with cables, mains, sewers and storm drains under its roads, a 15 kV feeder, a transformer, a bulk water connection, a connection to the regional sewage interceptor, a retention basin, and blocks of homes and shops | Simulation, through the command queue |
| `geology [<x> <z>]` | What lies under where the camera looks (or a map point): the geology unit, each layer with its depth and hardness, the water table depth, how much rain recharges it, what a 50 m well yields, what digging the top 10 m costs, the foundations a 30 m building needs, and any deposits | Read only |
| `geology units` | Lists the geology units with their layers, and the ids `geology paint` takes | Read only |
| `dam [<id>]` | Lists the dams (type, stage, how full, inflow and outflow); with an id, that dam's water account: level, volume and percent full against the target, the mode, inflow, rain and each outflow, the river below, days of supply, drought and minimum-flow warnings, the past year a month apart (issue #395) | Read only |
| `intake <dam id> <level m\|lowest>` | Sets the lowest offtake of the drinking water intakes on a dam, metres above sea level (`lowest`: down to the dead storage); they draw nothing from below it (issue #397) | Simulation, through the command queue (`SetIntakeLevelCommand`; `utilities.build`, or `state.grid` for a dam the state keeps) |
| `rationing [auto\|off\|restrict\|severe]` | Shows the drinking water restrictions in force and the drought policy; or sets the policy: automatic as the reservoirs run low, never, restrictions always (no garden watering), severe always (lower pressure at night) (issue #397) | Simulation, through the command queue (`SetWaterRationingCommand`; `utilities.operator`) |
| `drought` | The drought monitor (issue #351): the rain over the last three months and the last year against the normal, the level declared, any dry spell under way (days left, dryness), and what the drought does now: what rivers from beyond the map bring, the recharge the aquifer misses, the drought the fire danger reads, the restrictions it calls for. A drought is set off in god mode with `disaster drought [severity]` | Read only |
| `policy [list \| <id> [town\|<district>] [value] \| repeal <id> [town\|<district>]]` | Shows the policies in force; `list` names every policy with its values; `policy speed_limit 3 20` proposes a 20 km/h limit in district 3 (by number or name), `policy lorry_ban Centro 2` no lorries in Centro, `policy repeal speed_limit town` repeals the city-wide one (issues #318, #319; docs/POLITICS.md "Policies") | Simulation, through the command queue and politics (`EnactPolicyCommand`, `RepealPolicyCommand`; `politics.propose`) |
| `dam <id> mode automatic\|conserve\|flood\|manual [<m3/s>]`, `dam <id> target <month\|all> <percent>`, `dam <id> order <purpose> x4`, `dam <id> power <percent>` | Sets how a dam is operated: the mode (manual with its release through the bottom outlet), a month's (or every month's) target level, the order of purposes when short (`drinking`, `minimum`, `irrigation`, `power`, each once), the share of what turbines ask that they get below the target | Simulation, through the command queue (`SetDamRulesCommand`; `utilities.build`, or `state.grid` for a dam the state keeps) |
| `damsafety [<id>]` | Lists the dams with their condition and the flood each spillway is sized for; with an id, that dam's safety: the spillway's design flood and capacity, the bottom outlet, condition and inspections, the flood standing above the full level, overtopping and erosion, the highest flood in and out, what a break would flood (issue #401) | Read only |
| `damsafety <id> spillway 100\|1000\|10000`, `damsafety <id> inspections on\|off`, `damsafety <id> warning on\|off` | Sizes a dam's spillway for a rarer (or commoner) flood, the larger spillway's extra cost paid from the water sources' budget; stops or restarts its inspections (stopped, the wall ages three times as fast once they are overdue); keeps or drops its sirens and evacuation plan | Simulation, through the command queue (`SetDamSafetyCommand`; `utilities.build`, or `state.grid` for a dam the state keeps) |
| `damsafety <id> break` | Breaks a dam now: it and its reservoir go and the water goes down the valley as a flood wave (issue #401; the disaster's trigger) | Simulation, through the command queue (`BreakDamCommand`; `state.grid`, god mode) |
| `riverflood` | The river flood now (issue #344): stretches over their banks now and in this flood, the highest rise, whether flood gates close on a warning, each stretch warned of or flooding with its flow against bankfull and the water above the banks, and the floods coming from upstream. A flood from upstream is set off in god mode with `disaster flood.river [severity] [x z]` | Read only |
| `riverflood gates on\|off` | Whether the gates of every flood wall and levee close on a river flood warning (and open again when it is over); on in a new game | Simulation, through the command queue (`SetFloodResponseCommand`; `utilities.build`, or `state.grid` where the state keeps storm drainage) |
| `evacuate` | Lists the evacuation orders (in force and the latest lifted) with their households and people, how many went to shelters, elsewhere and stayed, and the people away now (issue #358) | Main thread, read only |
| `evacuate <x> <z> <radius> [hours]`, `evacuate lift <id>` | Orders the homes within a radius (metres) of a point evacuated, for some hours (up to a month) or until lifted: households go to the nearest shelter with room, else out of town; or lifts an order, and its people go home (issue #358, docs/design/SERVICES.md "Emergency shelters and evacuation") | Simulation, through the command queue (`OrderEvacuationCommand`, `LiftEvacuationCommand`; `services.level`) |
| `disaster` | The disaster kinds with how often each happens on this map (once in so many years at the game's frequency, "cannot happen on this map", "god mode only"), whether disasters are on, and the disasters going on with their phase (issue #342, docs/design/DISASTERS.md) | Read only |
| `disaster <kind> [severity] [x z]` | Sets a disaster off now (issue #343): any kind by its id (`earthquake`, `flood.river`, `monster`...), at a severity from 0 to 1 (drawn when left out) and at a point (where the kind would happen when left out) | Simulation, through the command queue (`TriggerDisasterCommand`; god mode disasters, `Cheats.GodModeDisasters`) |
| `disaster end <id>` | Ends a disaster now, whatever its phase | Simulation, through the command queue (`EndDisasterCommand`; god mode disasters) |
| `warnings` | The city's warning facilities (how many, how many working, whether a civil protection centre works), the lead each kind of disaster would get at the map's centre (the city's sensors or the national notice), the warnings out with their stage, lead, sirens and alerts, and the warnings issued and disasters unwarned so far (issue #357, docs/design/DISASTERS.md "Warning systems") | Read only |
| `warnings <x> <z>` | Who the warning out at a point reached: the share of the people there, the lead before the hazard gets there, whether a siren is heard | Read only |
| `volcano` | The map's volcanoes (the vents found on its volcanic ground) and each eruption coming or going on: size (VEI), stage, alert level, the days it erupts and ends, the evacuation zone, lava poured and the area it covers, ash fallen, buildings buried, roofs brought down and damaged, and the airports ash has shut (issue #354, "Volcanic eruption" in docs/design/DISASTERS.md); `disaster volcano [severity] [x z]` sets one off | Read only |
| `storms` | The storms forecast, blowing or just passed (type, peak gust, hours, lines brought down, buildings damaged, fires), the power lines down and mended, and the city's storm readiness (issue #348; a storm is set off in god mode with `disaster storm [severity]`) | Read only |
| `storms trim on\|off`, `storms crews on\|off` | Keeps the trees trimmed back from the overhead pole lines (fewer lines brought down, 400 € a km a year), or six line crews on standby, called in for orange and red warnings and large backlogs (120 € a crew-hour); both on `repairs:storm-lines` | Simulation, through the command queue (`SetStormReadinessCommand`; `utilities.operator`) |
| `irrigation [<id>]` | Lists the irrigation schemes (source, canal length, fields and area served, water asked a day and the share given, water delivered in all); with an id, that scheme (issue #398) | Read only |
| `irrigation add dam <dam id> <x> <z> [<x> <z>...] [reach <m>]`, `irrigation add river <x> <z> <x> <z> [<x> <z>...] [reach <m>]`, `irrigation remove <id>` | Builds an irrigation scheme: an outlet at the foot of a dam's wall (or an intake on a river at the first point) and its main canal through the points, metres east and north; farm fields within reach of it (300 m unless given, 50 to 1000) are its district. Paid from the water sources' budget; or removes one and its draw on the dam | Simulation, through the command queue (`BuildIrrigationCommand`, `utilities.build`; `RemoveIrrigationCommand`, `utilities.remove`) |
| `geology paint <unit> <x> <z> [radius]` | Repaints the geology unit within a radius (200 m by default) of a map point; scenario editor only | Simulation, through the command queue (`PaintGeologyCommand`) |
| `geology strata <scale\|natural> <x> <z> [radius]` | Sets the strata depths within a radius (200 m by default) of a map point: every layer of the unit but the last this many times its typical thickness (0.05 to 12.7), or `natural` for the unit's own; scenario editor only | Simulation, through the command queue (`PaintGeologyOverrideCommand`) |
| `geology water <depth\|natural> <x> <z> [radius]` | Sets the natural water table this many metres below the original ground (0 to 150) within a radius of a map point, or `natural` for the unit's own; the groundwater follows; scenario editor only | Simulation, through the command queue (`PaintGeologyOverrideCommand`) |
| `contamination [<x> <z>]` | The ground contamination over the map (worst value, tiles holding some, sources last month), or at a map point with what cleaning 50 m around it would cost (issue #113) | Read only |
| `contamination clean <x> <z> [radius]` | Cleans up contaminated ground within a radius (50 m by default, at most 200) of a map point, paid by the municipality | Simulation, through the command queue (`CleanUpContaminationCommand`) |
| `heightlimit [<x> <z>]` | The height limits (issue #119): how many runways and protected views, each view with its id, name, ends and length; or at a map point, the room left above the ground there and what sets it (an airport or a protected view) | Read only |
| `heightlimit view <eye x> <eye z> <target x> <target z> [target height] [half width] [name]` | Protects the view from a viewpoint to a landmark: nothing new may rise above the sight line from eyes 1.6 m above the viewpoint's ground to the landmark's ground plus the target height (0 by default), in a corridor 5 m wide each side at the viewpoint widening to the half width at the landmark (40 m by default, 5 to 500) | Simulation, through the command queue (`ProtectViewCommand`) |
| `heightlimit unview <id>` | Lifts that protected view | Simulation, through the command queue (`RemoveProtectedViewCommand`) |
| `contamination seed <x> <z> [radius]` | Lays old contamination under the land-use plan's industry within a radius (50 m by default, at most 5 km): heavy industry past the intervention value, light industry slight; scenario editor only | Simulation, through the command queue (`SeedContaminationCommand`) |
| `wall list` | Lists the retaining walls, flood walls, levees and quays: length, crest, height, gates, breaches, the deepest draught a quay moors (issue #38; see "Walls, quays and canals" in [MAPS.md](MAPS.md)) | Read only |
| `wall flood\|levee <height> <x> <z> <x> <z> [...]`, `wall retaining <left\|right> [gravity\|cantilever\|sheetpile] <x> <z> <x> <z> [...]`, `wall quay <berth depth> <x> <z> <x> <z> [...]` | Builds a flood wall or levee along the points with its crest that height over the highest ground under it; a retaining wall holding the high ground on the side named (seen from the first point) level with its highest; a quay at the water's edge dredged to the berth depth below low water. Prints the plan's length, height and cost, or why not | Simulation, through the command queue (`BuildWallCommand`; `terrain.shape` for retaining walls, else `utilities.build`, or `state.grid` where the ruleset gives the state storm drainage or water sources) |
| `wall gate <id> <x> <z> [width]`, `wall open\|close <id> [gate]`, `wall repair <id>`, `wall remove <id>` | Adds an open gate (10 m by default) to a flood wall or levee at the nearest point of its line; opens or closes its gates (all, or one by number); repairs a breach; removes a wall | Simulation, through the command queue (`FloodGateCommand`, `RepairWallCommand`, `RemoveWallCommand`) |
| `canal list` | Lists the canals: length, pounds, locks or weirs, and for navigable ones the widest and deepest-drawing boat and the waterway class | Read only |
| `canal <navigation\|drainage\|irrigation\|millrace\|storm> <width> <depth> <earth\|walled> <x> <z> <x> <z> [...]`, `canal reshape <id> <width> <depth> [<x> <z>]`, `canal remove <id>` | Digs a canal along the points at that width and depth, filling from the water at its first point, with locks (navigable) or weirs where the ground climbs; reshapes a dug one to that width and depth, all along it or at the point of its line nearest x, z (issue #571); or removes one (its water goes, the channel stays) | Simulation, through the command queue (`DigCanalCommand`, `ReprofileCanalCommand`, `RemoveCanalCommand`; `utilities.build`, or `state.grid`) |
| `highwater <surge\|river> <x> <z> <rise> [hours] [radius]` | Brings a storm surge on the sea at a point (on top of the tide) or a flood on the river line nearest it, rising by that many metres, over `hours` (24) and `radius` metres (1500), to try the flood defences | Simulation, through the command queue (`StartHighWaterCommand`; an event, ungoverned) |
| `pit <x> <z> [radius]` | What restoring the worked-out quarry or clay pit within a radius (150 m by default) of a map point would cost: backfilled, landscaped, or flooded as a lake to the water table (issue #135; see [GEOLOGY.md](GEOLOGY.md), "Open pits") | Read only |
| `pit restore <fill\|landscape\|lake> <x> <z> [radius]` | Restores that pit, paid by the municipality (free in the scenario editor); refused while a quarry still works it | Simulation, through the command queue (`RestorePitCommand`) |
| `permit` | The environmental permits granted (issue #136; see [GEOLOGY.md](GEOLOGY.md), "Environmental permits"): each one's number, resource, radius and centre, and whether it was given to a site working before permits | Read only |
| `permit <aggregates\|clay\|metal_ore\|coal\|salt\|oil_gas\|geothermal> <x> <z> [radius]` | Asks for an environmental permit for extraction sites of that resource within a radius (300 m by default, 50 m to 3 km) of a map point; politics decides (granted at once in the scenario editor) | Simulation, through the command queue (`RequestExtractionPermitCommand`) |
| `permit revoke <number>` | Revokes a permit: no new site opens there, those working carry on | Simulation, through the command queue (`RevokeExtractionPermitCommand`) |
| `survey` | The resource surveys under way (method, disc, cells done, the day each finishes) and how many have finished (issue #133) | Read only |
| `survey quote <geophysics\|boreholes> <x> <z> [radius]` | What surveying a disc around a map point would cost and take, and how close it would be (geophysics 1 km by default, at most 2 km; boreholes 200 m, at most 500 m) | Read only |
| `survey <geophysics\|boreholes> <x> <z> [radius]` | Commissions a resource survey of a disc around a map point, paid by the municipality; free and at once in the scenario editor | Simulation, through the command queue (`CommissionSurveyCommand`) |
| `survey at <x> <z>` | What surveys know of each resource at a map point: the amount left and how far off it may be, or not surveyed | Read only |
| `territory [<x> <z>]` | The governed municipality (its OpenStreetMap level and country on real maps), its neighbours by number, and which municipality is where the camera looks (or at a map point) | Read only |
| `territory govern <number>` / `territory release <number> [residents jobs]` | Takes a neighbouring municipality over, simulating its land in full (zonable, agents on its roads, its trade region retired), or sums it again from the residents and jobs given or those it had when taken over (issue #305; see "Governed neighbours" in [PEOPLE.md](PEOPLE.md)) | Simulation, through the command queue (`GovernNeighbourCommand`) |
| `territory annex <number> <x> <z> [radius]` | Proposes annexing the land of neighbour `<number>` within a radius (300 m by default, at most 2 km) of a map point; only land that borders the municipality. Goes through politics as an `annexation` (issue #337; see "Annexation and merger" in [POLITICS.md](POLITICS.md)); once enacted the boundary is redrawn | Simulation, through the command queue (`AnnexTerritoryCommand`, needs `politics.territory`) |
| `territory merge <number>` | Proposes merging with a neighbouring municipality that borders it: once enacted (decision kind `merger`), all its land is the municipality's (issue #337) | Simulation, through the command queue (`MergeNeighbourCommand`, needs `politics.territory`) |
| `territory paint <number> <x> <z> [radius]` | Redraws the municipal boundary within a radius (200 m by default) of a map point: 1 the governed municipality, 2 to 254 a neighbour, 0 none; scenario editor only | Simulation, through the command queue (`PaintTerritoryCommand`) |
| `protected [<x> <z>]` | The protected areas (heritage, nature reserve, flood plain) where the camera looks (or at a map point), and what they refuse | Read only |
| `protected add\|remove heritage\|nature\|flood <x> <z> [radius]` | Adds or takes off a kind of protection within a radius (200 m by default) of a map point; zoning it now refuses is cleared; scenario editor only | Simulation, through the command queue (`PaintProtectedAreaCommand`) |
| `heritage [<x> <z>]` | Whether the building where the camera looks (or at a map point) is protected heritage (listed, or in a protected heritage area) and what that means, and how many buildings are listed (issue #277) | Read only |
| `heritage list\|delist [<x> <z>]` | Lists that building as heritage, or lifts its listing: at once in the scenario editor (and god mode); in a game listing is proposed as an urban plan change (`land_use_plan_change`) and delisting is decided like a heritage demolition (`heritage_demolition`) | Simulation, through the command queue (`SetHeritageListingCommand`) |
| `gov` | Your offices, the vacant offices you run until someone is appointed, and everything you may do | Read only |
| `gov tree` | The government hierarchy: levels, offices, who each answers to and who holds it | Read only |
| `gov office <id>` | One office: how it is filled, who may dismiss its holder, whether it is playable, what it may do and what can be delegated to it | Read only |
| `gov appoint <office> <player\|ai> [district] [permission...]` | Appoints a player (numbered from 1) or the AI to an office, delegating permissions where the office takes them (`gov appoint vereador_pelouro 2 transport.* roads.*`); a territorial office takes the district's number first (`gov appoint district_manager 2 3`); offices that need a vote become a proposal | Simulation, through the command queue (`AppointCommand`) |
| `gov dismiss <office> <player\|ai>` | Removes a holder from an office | Simulation, through the command queue (`DismissCommand`) |
| `gov delegate <office> <player\|ai> [permission...]` | Changes what a holder of a delegated office may do; no permissions takes everything back | Simulation, through the command queue (`DelegateCommand`) |
| `gov resign <office>` | Leaves an appointed office | Simulation, through the command queue (`ResignCommand`) |
| `gov speak` | Speaks out against the head in public, as a member of the team (at most every 30 days); it is politics news and moves opinion | Simulation, through the command queue (`SpeakOutCommand`) |
| `gov party <id>` | Leaves for party `<id>` (0 is the one players start in), leaving the team | Simulation, through the command queue (`ChangePartyCommand`) |
| `gov run` | Stands against the head at the next election (for the party you changed to, if any), leaving the team | Simulation, through the command queue (`RunAgainstMayorCommand`) |
| `gov team` | The team's politics: each party colleague's loyalty, former members and what they do | Read only |
| `gov role <office> [district]` | Moves you into an office outside the rules, to try its tools (the host only; a territorial office in the district numbered, `gov role presidente_junta 2`); `gov role mayor` takes you back | Simulation, through the command queue (`TakeOfficeCommand`) |
| `nationalassets` | The national assets (trunk roads, motorways, each kind of railway, the high-voltage grid, power generation, gas transmission, every service), who holds each and its book value, and the deals god mode made (issue #330; see "National assets" in [POLITICS.md](POLITICS.md)) | Read only |
| `nationalassets value <asset>` | One asset's holder and book value: half of what building again what stands of it would cost | Read only |
| `nationalassets sell <asset> <municipality\|region\|private> [euros]` | God mode: the state sells an asset it holds (`roads.motorway`, `rail.high_speed`, `grid`, `services.health`...) at its book value or the price given | Simulation, through the command queue (`TransferNationalAssetCommand`, needs `state.roads`, `state.rail`, `state.grid` or `state.services`) |
| `nationalassets buy <asset> [euros]` | God mode: the state buys an asset back, or takes over one the municipality, a region or a company holds | Simulation, through the command queue (`TransferNationalAssetCommand`) |
| `zones` | Lists the zone types of the ruleset in force with their height, floor area ratio, coverage and uses | Read only |
| `zone <zone\|none> <x> <z> [radius]` | Paints a zone (or removes zoning) around a map point, where the land-use plan allows | Simulation, through the command queue (`PaintZoneCommand`) |
| `build <x> <z>` | Starts a building on the free plot at a map point | Simulation, through the command queue (`PlaceBuildingCommand`) |
| `growth [on\|off]` | Turns developers building on zoned plots on or off | This computer |
| `demand` | Shows what developers are asked to build, by use, and the single biggest reason (design/LAND.md, "Who builds: demand") | Read only |
| `buildings` | Counts buildings, building sites, homes, jobs and free plots | Read only |
| `assets [buildings\|props\|vehicles\|errors]` | Counts the assets of the loaded packages (buildings that grow on zoned land, props and trees, vehicles, others) and the models loaded; or lists one kind, or the assets and models that could not be read | Read only |
| `prop <asset> <x> <z> [heading]` | Places a prop or tree at a map point, its front turned to a heading in degrees clockwise from north. The asset is its full id (`core.europe-starter/tree-plane`) or, when only one package has it, its own id (`tree-plane`) | Simulation, through the command queue (`PlaceAssetsCommand`) |
| `props [clear\|remove <x> <z> [radius]]` | Counts the props and trees placed by hand; removes those within a radius (2 m by default) of a map point, or all of them | Read only; `clear` and `remove` through the command queue (`ClearPlacedAssetsCommand`, `RemovePlacedAssetsCommand`) |

Commands that change the simulation always go through the command queue, so
games stay deterministic and replay the same. The queue refuses a command
the issuer's office does not allow, and says so on the timeline (see
[GOVERNANCE.md](GOVERNANCE.md)); toolbar tools that are not your office's
are greyed, with "not your office's" in their tooltip. Systems add commands with
`ConsoleCommands.Register` (see [UI.md](UI.md)); add them here too.

## Keyboard and mouse

### Anywhere

| Keys | Action |
| --- | --- |
| Ctrl+Shift+C | Open or close the console |
| Esc | Close the console; in the menu, back to the main menu page |

### In a city

| Keys | Action |
| --- | --- |
| W A S D, arrow keys | Move the camera |
| Mouse at the screen edge | Move the camera (not in photo mode; can be switched off in Settings, Camera, with speeds and inverted mouse) |
| Middle button drag | Grab the ground and drag it |
| Q, E | Turn the camera |
| Right button drag | Turn (sideways) and tilt (up and down) the camera; when following, look around |
| Page Up, Page Down | Tilt the camera |
| Home | Back to the normal tilt for this distance |
| Mouse wheel | Zoom towards the cursor, from street level to the whole map |
| - and = (also on the keypad) | Zoom on the middle of the screen |
| Shift (held) | Move the camera faster |
| F | Follow the vehicle, person or building under the cursor; over nothing, click something to follow (again: stop) |
| Ctrl+F (or the magnifier on the toolbar) | Tool search: type to find any tool, submenu option, map mode or panel; Up and Down pick, Enter chooses, Esc closes. What is locked is listed greyed with the reason |
| City problems (toolbar, City group) | The five worst problems by people affected, each with Go to and Lens (the map mode that explains it) |
| V | While following: change the view (around, behind, through the eyes) |
| C | Citizen cam: through the eyes of a resident; again for another one |
| Mouse wheel in, all the way, while following a person or vehicle | Through their eyes; wheel out steps back behind them |
| Esc | Stop following (before the pause menu) |
| Ctrl+1 to Ctrl+9 | Save the camera view in that bookmark |
| Alt+1 to Alt+9 | Fly back to that bookmark |
| F11 | Photo mode on or off |
| F12 | Screenshot without the interface (`<persistent data>/Screenshots`) |
| Shift+F12 | Screenshot with the interface |
| Space | Pause or resume |
| , and . | Slower or faster game speed (1×, 2×, 4×, 8×, 16×) |
| / | Run at 16× until something needs you (a notification of the importance chosen, warnings at first), or stop doing so; also the button beside the speed button |
| Speed button (top bar) | Shows the speed now (pause, or one to three arrows, with the figure past 4×); click for the next (pause, 1×, 2×, 4×, 8×, 16×, pause...), right-click for the one before |
| F6 | Change the calendar pace (1 day, 1 week or 1 month per hour); the clock button's tooltip says what each means in play terms |
| Esc | Cancel the current road or tool; with no tool on, close the open toolbar menu, or else open the pause menu |
| F10 | Open or close the pause menu (its Quit buttons ask to save first if the city has changed) |
| F5 | Quicksave (to the city's save called Quicksave) |
| F8 | Open the city's quicksave (asks to save the running city first if it has changed) |
| 1 | Road tool (straight); opens the roads menu on the toolbar |
| 2 | Road tool (curved) |
| 3 | Bulldoze |
| O | Roundabout tool: click a junction, a road or open ground to place a roundabout of the size picked in the last row of the roads menu |
| G (road tool) | Change how the road meets the ground: follow the terrain, constant slope adapting the terrain, constant slope elevated where high, constant slope elevated where high and in a tunnel where deep (also the third row of the roads menu) |
| B (road tool) | Change the bridge type of elevated roads: chosen by span, viaduct, girder, arch, cable-stayed, suspension (also the bridge row of the roads menu) |
| [ and ] (road tool) | Lower or raise new road ends by 1 m above the ground (Shift: 5 m), for constant slopes; in tunnel mode they go below the ground too (down to 120 m), so a tunnel can start low, e.g. on the shore of a river it passes under; also the height row of the roads menu |
| M (road tool, tunnel slope) | Change how its tunnels are dug: the method the ground suggests, cut and cover, tunnel boring machine, drill and blast, immersed tube (under open water) (also the fourth row of the roads menu). The hint shows the tunnel's length, ground, method, days, water, bores, safety works, speed limit inside and price |
| Shift+M (road tool, tunnel slope) | Change how its tunnels' bores are laid out: as the tunnel rules suggest, one bore, twin bores (one per direction, joined by cross-passages) |
| Click a road pictogram (roads menu) | Build that road preset next, as `road <preset>`. Trunk road, expressway and motorway are greyed ("the state's") unless you hold the state's office (god mode) |
| Click a supplement pictogram (roads menu, underground and street rows) | Add or remove that supplement on the roads you build next: pipes, cables, sewer, storm drain, district heating; parking, cycle lanes, bus lanes, wide or narrow pavements, trees, tram tracks, trolleybus wires |
| Click a parking pictogram (roads menu, parking and chargers rows) | Parallel, angled or perpendicular bays; bays for disabled drivers, charging, loading, taxis, police or ambulances (one per 100 m, two for charging; click again to remove); the charger at charging bays (AC 7.4 kW, AC 22 kW, DC 50 kW, DC 150 kW). Each adds parking if the road has none |
| U | Upgrade tool: click a road to rebuild it with the chosen preset and supplements; you pay for what grows (wider paving, added pipes, track, wires, chargers) and for re-laying the paving when the lanes change |
| Click the lane editor pictogram (roads menu, street row) | Open or close the lane editor: the chosen road's strips left to right with pictograms. Click a strip, then retype it, turn it round, narrow or widen it (0.25 m steps), repave it, mark its turns, move it, add a strip beside it or remove it. Its buttons take a built road's lanes (then click the road), switch to the upgrade tool, go back to the preset and close it. Shown while drawing or upgrading roads |
| Ctrl+click (upgrade tool) | Take that road's lanes into the lane editor (opening it) without changing the road |
| J | Junction tool: click a junction (or a point on a road) to open its panel |
| Click in the junction panel | Choose the control (dice: the game's choice, outlined; no control, priority road, stop, lights, toll barrier, toll gantry); minus and plus for green time, offset, toll price and booth time; per road, its sign (major, give way, stop) and crossing (zebra, unmarked, none). On a point along a road: toll barrier, gantry, zebra or signalled crossing |
| Esc (junction tool) | Close the junction panel; again, leave the tool |
| Right click | Cancel the road being drawn; again, leave the tool |
| 4, 5, 6, 7, 8 | Terrain: raise, lower, flatten, smooth, restore the original ground; opens the terraforming menu on the toolbar |
| [ and ] | Smaller or bigger brush (terrain, land-use plan, geology, zoning, speed zone); zoning along a road: shallower or deeper strip; for terrain also the minus and plus of the terraforming menu |
| L | Show or hide the land-use plan; pick a class in its legend, then hold the left button to paint (scenario editor: at once; in a game each stroke is a proposal politics decides as the ruleset says) |
| Ctrl+Z (land-use plan shown) | Undo the last land-use plan stroke (through politics in a game, like the stroke) |
| Ctrl+Z (geology shown, scenario editor) | Undo the last geology stroke |
| P | Open or close the politics panel (assembly, parties, opinion, proposals, campaign) |
| 9 | Overhead power line tool (400 V, 15 kV or 60 kV with [ and ]); opens the electricity menu on the toolbar |
| 0 | Water main tool (100 to 800 mm with [ and ]); opens the water menu on the toolbar |
| [ and ] (utility tools) | Change the voltage, pipe size or facility type of the utility tool that is on (also sewer and storm drain sizes, treatment works, outfalls and basins); the same variants are the named buttons in the utility's menu while the family is on |
| R (utility tools) | Turn the facility being placed by 15° |
| Shift + click (cables and mains under roads) | Take the cable or main out of the road |
| Click (parking and bus tools) | Place the car park, depot or stop shown; car parks and depots turn to face the nearest road, stops snap beside it |
| R (parking and bus tools) | Turn the car park or depot by 15° (it then stops facing the road by itself) |
| [ and ] (underground car park) | Fewer or more basement levels (1 to 5), with the spaces, depth and price in the hint |
| Click, then Enter (bus line tool) | Click the depot, then the stops in order; Enter opens the line (a tram line when the depot is a tram depot). [ and ] set its buses; right click or Esc takes back the last stop |
| Z | Zoning: paint the last zone type used (pick others on the toolbar) |
| Left button (zoning) | Paint the zone, remove zoning, start a building on the plot, or demolish, depending on the tool |
| Y | Networks in parallel: lay the strands of a template (street, trees, cycle track, tracks, lines) side by side along one path, straight; opens the parallel menu on the toolbar, which also has curved and beside existing roads |
| Left button (parallel) | Straight or curved: click the start (and the bend), then the end; the next stretch carries on from there. Beside roads: click a road, Shift+click the next one on, then click a chosen road again or press Enter to build |
| Tab, Shift+Tab (parallel) | Pick the next or previous strand (also a click on its pictogram in the menu) |
| [ and ] (parallel) | Move the picked strand 0.5 m left or right; with Shift, 0.1 m |
| M, R, N, Shift+N (parallel) | Mirror the picked strand to the other side; build it the other way round; its next or previous preset |
| Insert, Delete (parallel) | Copy the picked strand 4 m to its right; remove it |
| X (parallel) | Turn the path round, so left and right swap |
| G (parallel) | How roads in the template meet the ground, as with the road tool |
| Ctrl+S (parallel) | Save the template as your own |
| Right click, Esc (parallel) | Drop the path being drawn; again, leave the tool |
| T | Props and trees: place one at a time (pick the prop in the props menu on the toolbar) |
| Left button (props) | Place the prop; in a row, click the start, then the end (the next row carries on from there); remove takes the props within the reach |
| R, Shift+R (props) | Turn the prop 15°, or 1°; in a row, turn every prop from the row's direction |
| G (props) | Snap the position to a grid: none, 0.5, 1, 2 or 5 m |
| [ and ] (props) | Closer or further apart in a row (0.5 m steps, 1 m above 10 m); for remove, a smaller or bigger reach |
| Right click, Esc (props) | Drop the row being drawn; again, leave the tool |
| Left button (public services) | Put up the service building picked in the public services menu, where its footprint shows green; in pull-down mode, pull down the building under the cursor |
| R, Shift+R (public services) | Turn the building 15°, or 1° (it stops facing the road by itself) |
| O (public services) | Turn the building to face the nearest road again |
| Right click, Esc (public services) | Leave the tool |
| \` (the key left of 1, whatever the layout prints on it) | Pick from the world: take up the tool, with its options, for what is under the cursor (also with no tool in hand). A prop or tree (and its heading when placing one at a time), a public service building, a parking, stop, depot or station (its heading and basement levels; a station below ground only while the underground view shows), a utility facility (its family at that variant and its heading), a dam (its type), a utility line (its family at that variant), a road or track (its cross-section, how it meets the ground and its bridge type; the road tool stays straight or curved) or, on open ground, the painted zone. When several are there, the first of that list wins. Buried lines and tunnels are picked only while a utility map mode (lines) or the underground view shows them. The hint under these tools names the key |
| Left button (measure tool) | Add a point; on the first point, close the outline. The hint gives distance on the map and along the ground, the height difference and slope, climbing and falling, and the area inside the outline, in your units. Enter finishes the path open; the next click starts another |
| Right click, Esc (measure tool) | Right click takes back the last point (a finished measurement is cleared); Esc clears it; with no points, either leaves the tool |
| F9 | Switch between scenario-editor and game pricing (developer shortcut; players open the editor from the start menu's Scenario editor) |
| F3 | Shows or hides the developer overlay: frame time, tick, map and terrain streaming (hidden at start; console `debug`) |
| U | Underground view: see through the ground, then cut it away to a depth, then back to normal (also the underground menu on the toolbar, and the overlays) |
| I, K (underground view) | Cut the ground away less deep or deeper (0 to 100 m below the surface, in steps); hover anything below ground to see what it is, how deep and in what ground |
| H | Show or hide the population panel (also a click on the residents count) |
| B | Show or hide the lines and timetables panel (also in the buses menu; while the road tool draws roads, B only changes the bridge type and leaves this panel alone): pick a line by its coloured number; its vehicle, buses, shape, operator, timetable, stops and yesterday's figures |

### Photo mode

| Keys | Action |
| --- | --- |
| F11, Esc | Leave photo mode |
| H | Hide or show the photo mode panel |
| Esc (while a cinematic path plays) | Stop the path; Esc again leaves photo mode |
| F12 | Take the picture (at the size chosen in the panel: 1, 2 or 4 times the screen) |
| Mouse and camera keys | As in a city; the camera may also tilt up to the sky |

The panel sets the field of view, depth of field (aperture, and focus on what
the camera looks at or by hand), exposure, time of day and weather. The game
stays paused while it is open.

While the console or any text field has the focus, these keys are ignored.

### Place picker (new game, a real place)

| Keys | Action |
| --- | --- |
| Drag | Move the map |
| Mouse wheel | Zoom |
| Shift + drag, or the draw button then drag | Draw the area of the new map |
| Click | Move the area there, keeping its size |
| Enter in the search box | Search for a place |

## Command-line switches (developers)

Given to the game's executable, for scripted checks.

| Switch | Effect |
| --- | --- |
| `-osmap folder` | Open a map folder and skip the menu; on a map of a real place, its real-world landmarks are placed as in a new game |
| `-osnewmap width,length[,seed]` | A new invented map, sizes in metres; skips the menu |
| `-osrealmap lat,lon,width,length[,name]` | A real place, downloaded and built on first use (kept by name; an existing name is opened, not rebuilt); skips the menu; its real-world landmarks are placed as in a new game |
| `-osdemo` | Build a small demo town; skips the menu |
| `-oszoningdemo` | With `-osdemo`: plan, zone and build up the demo town, some buildings still being built |
| `-ossitedemo` | With `-osdemo`: the zoning demo, then every third building demolished and the sites moved on, to show every stage of building and demolition sites |
| `-ospropdemo` | With `-osdemo`: rows of trees, street lamps, benches and bins beside a street of the demo town, and a traffic demo grid (3 by 3, 600 trips) 700 m west of the start point |
| `-osmotiondemo` | 650 m east and 220 m south of the start point: buses, trams, trains, a car and a lorry at rest and with doors open and wheels turning; people standing and walking, and cyclists riding; a playground, park gates, a windmill and a fire station shut and moving |
| `-osraildemo` | Beside the wire demo, on a levelled corridor: a double-track commuter railway with signals, a local street crossing it on the level at 60 degrees (barriers and lights), a branch leaving through a switch, and tram track on grass carrying on from the wire demo's tram street; a train depot, two rail stations with platforms and a two-train commuter line whose trains change ends at the far station. The demo logs where the trains are for its first minute |
| `-oswiredemo` | A tram street over a raised hump and a trolleybus avenue, 500 to 800 m east of the start point, to see the overhead wires, their sag and the extra mast pair at the crest |
| `-ostunneldemo` | A hill 600 m west of the start point, raised through layer 1, with a road tunnel through it and a street over the top |
| `-osunderground xray` or `-osunderground slice,depth` | Start in the underground view: see through the ground, or cut it away to a depth in metres |
| `-ossurfacedemo` | With `-osdemo`: north of the start point, five local streets 100 m apart with carriageways of asphalt, concrete, setts, gravel and earth, each crossed by a short street of its own surface (a junction plate of that surface), and all crossed by one asphalt street (plates where asphalt wins) |
| `-oscamera x,z,yaw,distance[,tilt]` | Start the camera there, relative to the start point; the optional tilt (degrees on the automatic pitch, negative towards the horizon) lets a far view show the sky: `0,0,250,1500,-54` looks level to the west-south-west |
| `-oscameraat x,z,yaw,distance[,tilt]` | The same, in map coordinates |
| `-osscreenshot file.png` | Screenshot of the city after a few seconds, then quit; the camera does not edge-scroll meanwhile, wherever the pointer is |
| `-osscreenshotdelay seconds` | Wait before that screenshot (default 3) |
| `-oseditor` | Scenario-editor pricing (terraforming is free); without it the city keeps the mode it was opened or loaded in |
| `-oslanduse` | Start with the land-use plan shown |
| `-osuioverlays` | Open the overlay list once the city runs (for a screenshot) |
| `-osterraformdemo` | Raise a mound and dig a terrace by the start point |
| `-osdate yyyy-mm-dd` | Move the calendar forward to that date once the city runs |
| `-ostime hh:mm` | Move the calendar forward to that time of day (with `-osdate`, on that date) |
| `-osweather kind` | Force the weather for a day (the kinds of the `weather` command) |
| `-oscamerademo` | Cars, residents and a tower to follow, until traffic and people arrive |
| `-ostransportdemo` | With `-osdemo`: multi-storey, underground and surface car parks, a bus depot, four stops, a bus line with three buses and 400 car trips that park |
| `-osfollow kind[,view]` | Follow a `vehicle`, `citizen` or `building` near the view; view `orbit`, `chase` or `eyes` |
| `-osuipage new\|editor\|load\|content\|achievements\|tutorials\|settings\|credits` | Open a menu page (`mods` still opens Content; `editor` is the Scenario editor) |
| `-osuitab real\|generated\|existing` | Open a new-game tab |
| `-osuitab graphics\|camera\|sound\|music` | Open a settings tab (with `-osuipage settings`) |
| `-osuitab licence\|credits\|thirdparty\|support` | Open a credits tab (with `-osuipage credits`) |
| `-osuiconsole "command"` | Open the console and run a command |
| `-osuiconsoleclose` | With `-osuiconsole`: close the console once the command has run (to screenshot what it did) |
| `-osuistart` | Press Start on the new-game page |
| `-osuishot file.png` | Screenshot of the menu after a few seconds, then quit |
| `-osuitool road.straight` | Turn a toolbar tool on in the city, by its `HudTool.Id` (opens its submenu) |
| `-osuipanel people\|notifications\|pause` | Open a panel that has no toolbar tool in the city: residents, the notification timeline or the pause menu |
| `-osuiscript file [-osuireport file]` | Play a script of HUD actions, the way a person would, and write a report (see UI.md, "Scripted HUD runs") |

### Multiplayer

See [MULTIPLAYER.md](MULTIPLAYER.md), "Running a game".

| Switch | Effect |
| --- | --- |
| `-osplayername NAME` | The name the other players see |
| `-oshost [port]` | Host a serverless game (default port 47625, TCP); with `-oskind server`, a server game you play in |
| `-osserver [port]` | A dedicated server: a server game with no player of its own, for `-batchmode -nographics` with `-osload`, `-osnewmap` or `-osmap` |
| `-osjoin host:port` | Join a game, whichever kind it is |
| `-oslisten port` | The port a joiner listens on for the other players of a serverless game (default: any); give a fixed one to forward it on a router |
| `-osmaxplayers N` | Players at most, when hosting (default 8, at most 16) |
| `-osload path` | After hosting, open this saved game |
| `-osroles plan\|file` | A dedicated server's seating plan: who gets which office, as `who=what` entries (`"Ana=mayor,Rui=treasurer,#3=watch"`), or a file of them, one a line. `who` is a name or a slot (`#1` to `#16`); `what` is `mayor`, `watch` or an office id of the ruleset. With a mayor named, the game waits for that mayor before it starts. A wrong plan stops the server with the reasons (see MULTIPLAYER.md, "Lobby") |
| `-osannounce` | A dedicated server shows itself in the Multiplayer page's list of games on the local network (off by default for one) |
| `-osnoannounce` | A host does not show its game on the local network (shown by default) |

## Asset editor

The asset editor is a separate program (`OpenSquareAssetEditor.exe`, see
[ASSETS.md](ASSETS.md)). Every toolbar button has its name in a tooltip.

| Keys | Action |
| --- | --- |
| Left or right button drag | Orbit around the model |
| Middle button drag | Pan |
| Mouse wheel | Zoom |
| F | Frame the model |
| Ctrl+S | Save the package folder |

| Switch | Effect |
| --- | --- |
| `-osassetfolder folder` | Open a package folder |
| `-osassetimport model.glb` | Import a .glb or .gltf as a new asset of that package |
| `-osassetunderground` | Start in the underground view |
| `-osassetpack folder` | Check and pack the package into that folder, then quit (exit code 1 if a check fails) |
| `-osassetshot file.png` | Screenshot once the model has loaded, then quit |

Unity's own switches work too, for example
`-screen-fullscreen 0 -screen-width 1600 -screen-height 900`.
