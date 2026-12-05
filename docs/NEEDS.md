# What each system needs

Generated from the same data as the in-game checklist: do not edit by hand.
`NeedsTests` fails when this page and the data differ; run it with
`OS_WRITE_DOCS=1` to write the page again.

A type's needs are package data: the `needs` table of a utilities file
(`core.utilities/utilities/needs.lua`, [MODDING.md](MODDING.md)) and the
`needs` list of a transport type (`core.transport/transport/facilities.toml`).
The tool lists them before placing; the selected card ticks each one from the
networks and, for a missing one, offers the tool that builds it (an LNG jetty
is picked in the props tool). What is only checked when placing (water by an intake, a
road by a stop) is not listed.

## Electricity

| Type | To work, it needs |
| --- | --- |
| National grid connection, 60 kV (`power.grid_hv`) | A 60 kV power line joined to it |
| National grid connection, 150 kV (`power.grid_150`) | A 150 kV power line joined to it |
| National grid connection, 220 kV (`power.grid_220`) | A 220 kV power line joined to it |
| National grid connection, 400 kV (`power.grid_400`) | A 400 kV power line joined to it |
| Substation, 150/60 kV, 2 × 63 MVA (`power.substation_150`) | A 150 kV power line joined to it; A 60 kV power line on its low-voltage side; A grid connection or a power plant feeding it |
| Substation, 220/60 kV, 2 × 126 MVA (`power.substation_220`) | A 220 kV power line joined to it; A 60 kV power line on its low-voltage side; A grid connection or a power plant feeding it |
| Substation, 400/60 kV, 2 × 170 MVA (`power.substation_400`) | A 400 kV power line joined to it; A 60 kV power line on its low-voltage side; A grid connection or a power plant feeding it |
| Autotransformer substation, 400/220 kV, 450 MVA (`power.substation_400_220`) | A 400 kV power line joined to it; A 220 kV power line on its low-voltage side; A grid connection or a power plant feeding it |
| Autotransformer substation, 400/150 kV, 450 MVA (`power.substation_400_150`) | A 400 kV power line joined to it; A 150 kV power line on its low-voltage side; A grid connection or a power plant feeding it |
| Distribution feeder connection, 15 kV (`power.grid_mv`) | A 15 kV power line joined to it |
| Substation, 60/15 kV, 2 × 20 MVA (`power.substation`) | A 60 kV power line joined to it; A 15 kV power line on its low-voltage side; A grid connection or a power plant feeding it |
| Transformer kiosk, 15 kV/400 V, 630 kVA (`power.transformer`) | A 15 kV power line joined to it; A 400 V power line on its low-voltage side; A grid connection or a power plant feeding it |
| Substation, 60/15 kV, 1 × 20 MVA (`power.substation_compact`) | A 60 kV power line joined to it; A 15 kV power line on its low-voltage side; A grid connection or a power plant feeding it |
| Compact substation, 15 kV/400 V, 250 kVA (`power.transformer_compact`) | A 15 kV power line joined to it; A 400 V power line on its low-voltage side; A grid connection or a power plant feeding it |
| Solar farm, 5 MW (`power.solar`) | A 15 kV power line joined to it |
| Solar power plant (`power.solar_plant`) | A 15 kV power line joined to it |
| Waste-to-energy plant, 10 MW (`power.waste_to_energy`) | A 15 kV power line joined to it |
| Small hydro plant, 2 MW (`power.small_hydro`) | A 15 kV power line joined to it |
| Combined-cycle gas plant, 50 MW (`power.gas_ccgt`) | A 60 kV power line joined to it; Gas at 20 bar: the gas pipeline running past it, with gas in it |
| Gas turbine peaking plant, 20 MW (`power.gas_peaker`) | A 15 kV power line joined to it; Gas at 20 bar: the gas pipeline running past it, with gas in it |
| Coal-fired power plant, 50 MW (`power.coal`) | A 60 kV power line joined to it |
| Small modular reactor, 60 MW (`power.nuclear`) | A 60 kV power line joined to it |
| Biomass power plant, 10 MW (`power.biomass`) | A 15 kV power line joined to it |
| Oil-fired power plant, 40 MW (`power.oil`) | A 60 kV power line joined to it |
| Hydroelectric power station, 40 MW (`power.large_hydro`) | A 60 kV power line joined to it; A dam's reservoir to draw from |
| Battery storage, 20 MW / 40 MWh (`power.battery`) | A 15 kV power line joined to it |
| Pumped-storage hydro station, 40 MW / 320 MWh (`power.pumped_storage`) | A 60 kV power line joined to it |
| Wind turbine, 3 MW (`power.wind_turbine`) | An array cable joined to it; A wind farm substation its array cables reach |
| Offshore wind turbine, 8 MW (`power.wind_turbine_offshore`) | An array cable joined to it; A wind farm substation its array cables reach |
| Wind farm substation, 30/60 kV, 60 MVA (`power.wind_substation`) | A 60 kV power line joined to it; Wind turbines cabled to it; A grid connection: its other side reaching the national grid or a power plant |
| Wind farm substation, 30/15 kV, 20 MVA (`power.wind_substation_mv`) | A 15 kV power line joined to it; Wind turbines cabled to it; A grid connection: its other side reaching the national grid or a power plant |

## Water

| Type | To work, it needs |
| --- | --- |
| Bulk water connection (`water.bulk_connection`) | A water main joined to it |
| River intake and treatment works, 200 L/s (`water.river_works`) | A water main joined to it; Electricity: a power line of 15 kV or below near it, with power on it |
| River intake, raw water, 300 L/s (`water.river_intake`) | A water main joined to it; Electricity: a power line of 15 kV or below near it, with power on it; A water treatment works on its mains: raw water is not fit to drink |
| Lake intake tower, raw water, 200 L/s (`water.lake_intake`) | A water main joined to it; Electricity: a power line of 15 kV or below near it, with power on it; A water treatment works on its mains: raw water is not fit to drink |
| Reservoir intake tower, raw water, 500 L/s (`water.reservoir_intake`) | A water main joined to it; Electricity: a power line of 15 kV or below near it, with power on it; A water treatment works on its mains: raw water is not fit to drink; A dam's reservoir to draw from |
| Water treatment works, 300 L/s (`water.treatment_works`) | A water main joined to it; A water main on from its outlet; Electricity: a power line of 15 kV or below near it, with power on it; A raw water intake feeding its inlet |
| Borehole well, 15 L/s (`water.well`) | A water main joined to it; Electricity: a power line of 15 kV or below near it, with power on it |
| Well field, 4 boreholes, 60 L/s (`water.wellfield`) | A water main joined to it; Electricity: a power line of 15 kV or below near it, with power on it |
| Desalination plant, 100 L/s (`water.desalination`) | A water main joined to it; Electricity: a power line of 15 kV or below near it, with power on it |
| Service reservoir, 5,000 m³ (`water.reservoir`) | A water main joined to it; A water source feeding it |
| Water tower, 1,000 m³ (`water.tower`) | A water main joined to it; A water source feeding it |
| Pumping station, 150 L/s, 60 m (`water.pump`) | A water main joined to it; A water main on from its outlet; Electricity: a power line of 15 kV or below near it, with power on it; A water source feeding it |
| Pumping station, 50 L/s, 40 m (`water.pump_small`) | A water main joined to it; A water main on from its outlet; Electricity: a power line of 15 kV or below near it, with power on it; A water source feeding it |

## Sewage

| Type | To work, it needs |
| --- | --- |
| Connection to the regional interceptor, 300 L/s (`sewage.connection`) | A sewer joined to it |
| Wastewater treatment works, 50 L/s (`sewage.treatment_small`) | A sewer joined to it; Electricity: a power line of 15 kV or below near it, with power on it |
| Wastewater treatment works, 400 L/s (`sewage.treatment_large`) | A sewer joined to it; Electricity: a power line of 15 kV or below near it, with power on it |
| Sewage lift station, 100 L/s, 15 m (`sewage.lift`) | A sewer joined to it; A rising main on from it; Electricity: a power line of 15 kV or below near it, with power on it |

## Storm drains

| Type | To work, it needs |
| --- | --- |
| Storm outfall (`storm.outfall`) | A storm drain joined to it |
| Stormwater retention basin, 20,000 m³ (`storm.basin`) | A storm drain joined to it |
| Stormwater pumping station, 500 L/s, 8 m (`storm.pump`) | A storm drain joined to it; A storm drain on from its outlet; Electricity: a power line of 15 kV or below near it, with power on it |

## Gas

| Type | To work, it needs |
| --- | --- |
| Gas city gate station, 200 MW (`gas.city_gate`) | A gas main or pipeline joined to it |
| Gas pressure regulating station, 20/4 bar, 40 MW (`gas.regulator`) | The 20 bar gas pipeline joined to it; A 4 bar gas main on from its outlet; A gas supply feeding it: a city gate, a well or an LNG terminal |
| Natural gas well, 20 MW (`gas.well`) | A gas main or pipeline joined to it |
| LNG regasification terminal, 300 MW (`gas.regasification`) | A gas main or pipeline joined to it; An LNG jetty near it |

## District heating

| Type | To work, it needs |
| --- | --- |
| District heating boiler plant, 30 MW (`heat.boiler_plant`) | A district heating pipe joined to it; Gas to burn: a gas main running past it, with gas in it |
| Biomass heating plant, 10 MW (`heat.biomass_plant`) | A district heating pipe joined to it |
| Waste heat exchanger, 20 MW (`heat.waste_heat_exchanger`) | A district heating pipe joined to it |

## Fibre

| Type | To work, it needs |
| --- | --- |
| Fibre exchange, 20 000 premises (`fibre.exchange`) | A fibre cable joined to it; Electricity: a power line of 15 kV or below near it, with power on it |

## Telephone

| Type | To work, it needs |
| --- | --- |
| Telephone exchange, 10 000 lines (`copper.exchange`) | A telephone line joined to it; Electricity: a power line of 15 kV or below near it, with power on it |

## Cable television

| Type | To work, it needs |
| --- | --- |
| Cable television headend, 20 000 homes (`coax.headend`) | A cable television cable joined to it; Electricity: a power line of 15 kV or below near it, with power on it |

## Radio and mobile phones

| Type | To work, it needs |
| --- | --- |
| Television transmitter (`radio.tv_transmitter`) | Electricity: a power line of 15 kV or below near it, with power on it |
| Mobile phone mast (`radio.cell_mast`) | Electricity: a power line of 15 kV or below near it, with power on it |
| Small cell, 4G and 5G (`radio.small_cell`) | Electricity: a power line of 15 kV or below near it, with power on it |

## Public transport

Car parks and freight yards list nothing. Ferries, monorails, cable cars,
funiculars, lifts and air services are built whole by their own tools, with no
checklist ([TRANSIT.md](TRANSIT.md)).

| Type | To work, it needs |
| --- | --- |
| Bus depot, 40 buses (`bus.depot`) | Two bus stops to run between; A line running from it |
| Bus stop (`bus.stop`) | A depot to run its lines: a bus or tram depot, or a coach terminal; A line calling here |
| Bus stop with a shelter (`bus.shelter`) | A depot to run its lines: a bus or tram depot, or a coach terminal; A line calling here |
| Bus stop with a shelter in a lay-by (`bus.layby`) | A depot to run its lines: a bus or tram depot, or a coach terminal; A line calling here |
| Bus interchange, 3 bays (`bus.interchange`) | A depot to run its lines: a bus or tram depot, or a coach terminal; A line calling here |
| Bus terminus with a fast charger (`bus.charger`) | A depot to run its lines: a bus or tram depot, or a coach terminal; A line calling here; Electricity: a power line of 15 kV or below near it, with power on it |
| Bus rapid transit station, 3 bays (`bus.brt`) | A depot to run its lines: a bus or tram depot, or a coach terminal; A line calling here |
| Tram depot, 12 trams (`tram.depot`) | Electricity: a power line of 15 kV or below near it, with power on it; Two bus stops to run between; A line running from it |
| Rail station, 160 m platform (`rail.station`) | A train depot to run its lines; A line calling here |
| Main rail station, 240 m platform (`rail.station.main`) | A train depot to run its lines; A line calling here |
| High-speed station, 400 m platform (`rail.station.highspeed`) | A train depot to run its lines; A line calling here |
| Underground station, 120 m platforms (`rail.station.underground`) | A train depot to run its lines; A line calling here |
| Coach terminal, 3 bays, 12 coaches (`coach.terminal`) | Two bus stops to run between; A line running from it |
| Train depot, 6 trains (`rail.depot`) | Two rail stations to run between; A line running from it |
| Metro depot, small, 12 trains (`metro.depot.small`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations to run between; A line running from it |
| Metro depot, 24 trains (`metro.depot`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations to run between; A line running from it |
| Metro depot, large, 48 trains (`metro.depot.large`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations to run between; A line running from it |
| Underground metro depot, 12 trains (`metro.depot.underground`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations to run between; A line running from it |
| Light rail depot, 10 trains (`lightrail.depot`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations to run between; A line running from it |
| Combined metro and light rail depot, 16 + 8 trains (`metro.lightrail.depot`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations to run between; A line running from it |
| Combined metro and tram depot, 16 trains + 10 trams (`metro.tram.depot`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations, or two tram stops for its trams, to run between; A line running from it |
| Maglev depot, 6 trains (`maglev.depot`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations to run between; A line running from it |
| Vacuum tube depot, 12 pods (`tube.depot`) | Electricity: a power line of 15 kV or below near it, with power on it; Two rail stations to run between; A line running from it |
| Vacuum tube station, 4 airlocks (`tube.station`) | A train depot to run its lines; A line calling here; Electricity: a power line of 15 kV or below near it, with power on it |

## Lines

A line needs a depot that runs its kind and two stops to call at
(`LineNeeds`); the line tool lists them for the kind chosen. A line whose depot
or stops its kind cannot use does not run.

| Kind | To work, it needs |
| --- | --- |
| Bus line | A depot that runs this kind of line; Two stops to call at |
| Trolleybus line | A depot that runs this kind of line; Two stops to call at |
| Coach line | A depot that runs this kind of line; Two stops to call at |
| Tram line | A depot that runs this kind of line; Two stops to call at |
| Light rail line | A depot that runs this kind of line; Two rail stations to call at |
| Metro line | A depot that runs this kind of line; Two rail stations to call at |
| Commuter rail line | A depot that runs this kind of line; Two rail stations to call at |
| Intercity line | A depot that runs this kind of line; Two rail stations to call at |
| High-speed line | A depot that runs this kind of line; Two rail stations to call at |
| Rack railway line | A depot that runs this kind of line; Two rail stations to call at |
| Maglev line | A depot that runs this kind of line; Two rail stations to call at |
| Vacuum tube line | A depot that runs this kind of line; Two rail stations to call at |
