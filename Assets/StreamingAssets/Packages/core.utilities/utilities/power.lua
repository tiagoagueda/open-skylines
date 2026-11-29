-- Electricity: the lines from 400 V to 400 kV, the national grid's connections
-- and substations, transformers, power plants, storage and wind farms
-- (docs/design/NETWORKS.md). Format in Core/Utilities/UtilityContentReader.cs.
--
-- Ratings are voltages in units of 100 V (4 is 400 V, 150 is 15 kV, 4000 is
-- 400 kV); capacities are watts. Money is euros: cost once, cost_per_km a
-- kilometre of line. Losses follow the voltage unless a line gives 'loss'.
-- 'family' is the menu button a type is a variant of (Core/Utilities/UtilityFamilies.cs;
-- "retired": no menu offers it) and 'order' its place there (else the order here).
-- A copy of this is built into Core/Utilities/UtilityCatalog.cs; change both.
return {
  lines = {
    { id = "power.lv_cable", name = "Low-voltage cable, 400 V", kind = "power", layer = "power_low_voltage", family = "power.cable",
      rating = 4, capacity = 200000, cost_per_km = 60000 },
    { id = "power.lv_overhead", name = "Low-voltage overhead line, 400 V", kind = "power", layer = "power_low_voltage", family = "power.overhead",
      rating = 4, capacity = 120000, overhead = true, cost_per_km = 25000 },
    { id = "power.mv_cable", name = "Medium-voltage cable, 15 kV", kind = "power", layer = "power_medium_voltage", family = "power.cable",
      rating = 150, capacity = 7000000, cost_per_km = 150000 },
    { id = "power.mv_overhead", name = "Medium-voltage overhead line, 15 kV", kind = "power", layer = "power_medium_voltage", family = "power.overhead",
      rating = 150, capacity = 8000000, overhead = true, cost_per_km = 45000 },
    { id = "power.hv_overhead", name = "High-voltage overhead line, 60 kV", kind = "power", layer = "power_high_voltage", family = "power.overhead",
      rating = 600, capacity = 60000000, overhead = true, cost_per_km = 200000 },
    { id = "power.hv_cable", name = "High-voltage cable, 60 kV", kind = "power", layer = "power_high_voltage", family = "power.cable",
      rating = 600, capacity = 50000000, cost_per_km = 900000 },

    -- The national grid (issue #249): 150, 220 and 400 kV, single circuits on
    -- lattice pylons (cables at 150 and 220 kV, under towns); nothing taps them
    -- on the way, only substations.
    { id = "power.vhv_150_overhead", name = "Transmission line, 150 kV", kind = "power", layer = "power_transmission", family = "power.overhead",
      rating = 1500, capacity = 200000000, overhead = true, cost_per_km = 350000, service_connections = false },
    { id = "power.vhv_150_cable", name = "Transmission cable, 150 kV", kind = "power", layer = "power_transmission", family = "power.cable",
      rating = 1500, capacity = 180000000, cost_per_km = 2000000, service_connections = false },
    { id = "power.vhv_220_overhead", name = "Transmission line, 220 kV", kind = "power", layer = "power_transmission", family = "power.overhead",
      rating = 2200, capacity = 400000000, overhead = true, cost_per_km = 450000, service_connections = false },
    { id = "power.vhv_220_cable", name = "Transmission cable, 220 kV", kind = "power", layer = "power_transmission", family = "power.cable",
      rating = 2200, capacity = 350000000, cost_per_km = 3000000, service_connections = false },
    { id = "power.vhv_400_overhead", name = "Transmission line, 400 kV", kind = "power", layer = "power_transmission", family = "power.overhead",
      rating = 4000, capacity = 1500000000, overhead = true, cost_per_km = 800000, service_connections = false },

    -- A wind farm's array cable (issue #43): buried on land, laid on the sea bed
    -- offshore, joining the turbines to the farm's substation only.
    { id = "power.wind_array_cable", name = "Wind farm array cable, 30 kV", kind = "power", layer = "power_generation", family = "power.wind.cable",
      rating = 300, capacity = 40000000, cost_per_km = 300000, service_connections = false },
  },

  facilities = {
    { id = "power.grid_hv", name = "National grid connection, 60 kV", kind = "power", layer = "power_transmission", family = "power.connection", order = 20,
      role = "outside_connection", rating = 600, capacity = 60000000, size = 60 },
    -- Where the national grid's 150, 220 and 400 kV lines reach the map (issue
    -- #249); the state's substations step them down to 60 kV.
    { id = "power.grid_150", name = "National grid connection, 150 kV", kind = "power", layer = "power_transmission", family = "power.connection", order = 30,
      role = "outside_connection", rating = 1500, capacity = 200000000, size = 70 },
    { id = "power.grid_220", name = "National grid connection, 220 kV", kind = "power", layer = "power_transmission", family = "power.connection", order = 40,
      role = "outside_connection", rating = 2200, capacity = 400000000, size = 90 },
    { id = "power.grid_400", name = "National grid connection, 400 kV", kind = "power", layer = "power_transmission", family = "power.connection", order = 50,
      role = "outside_connection", rating = 4000, capacity = 1500000000, size = 120 },
    { id = "power.substation_150", name = "Substation, 150/60 kV, 2 × 63 MVA", kind = "power", layer = "power_transmission", family = "power.transformer", order = 50,
      role = "transformer", rating = 1500, low_rating = 600, capacity = 126000000, size = 70, cost = 9000000 },
    { id = "power.substation_220", name = "Substation, 220/60 kV, 2 × 126 MVA", kind = "power", layer = "power_transmission", family = "power.transformer", order = 60,
      role = "transformer", rating = 2200, low_rating = 600, capacity = 252000000, size = 90, cost = 14000000 },
    { id = "power.substation_400", name = "Substation, 400/60 kV, 2 × 170 MVA", kind = "power", layer = "power_transmission", family = "power.transformer", order = 70,
      role = "transformer", rating = 4000, low_rating = 600, capacity = 340000000, size = 110, cost = 25000000 },
    { id = "power.substation_400_220", name = "Autotransformer substation, 400/220 kV, 450 MVA", kind = "power", layer = "power_transmission", family = "power.transformer", order = 80,
      role = "transformer", rating = 4000, low_rating = 2200, capacity = 450000000, size = 120, cost = 30000000 },
    { id = "power.substation_400_150", name = "Autotransformer substation, 400/150 kV, 450 MVA", kind = "power", layer = "power_transmission", family = "power.transformer", order = 90,
      role = "transformer", rating = 4000, low_rating = 1500, capacity = 450000000, size = 120, cost = 28000000 },
    { id = "power.grid_mv", name = "Distribution feeder connection, 15 kV", kind = "power", layer = "power_medium_voltage", family = "power.connection", order = 10,
      role = "outside_connection", rating = 150, capacity = 10000000, size = 12 },
    { id = "power.substation", name = "Substation, 60/15 kV, 2 × 20 MVA", kind = "power", layer = "power_high_voltage", family = "power.transformer", order = 30,
      role = "transformer", rating = 600, low_rating = 150, capacity = 40000000, size = 50, cost = 4000000 },
    { id = "power.transformer", name = "Transformer kiosk, 15 kV/400 V, 630 kVA", kind = "power", layer = "power_low_voltage", family = "power.transformer", order = 10,
      role = "transformer", rating = 150, low_rating = 4, capacity = 630000, size = 4, cost = 35000 },
    -- Smaller works drawn as the starter pack's models (#436): a single-transformer substation and a kiosk.
    { id = "power.substation_compact", name = "Substation, 60/15 kV, 1 × 20 MVA", kind = "power", layer = "power_high_voltage", family = "power.transformer", order = 40,
      role = "transformer", rating = 600, low_rating = 150, capacity = 20000000, size = 40, cost = 2500000,
      model = "core.europe-starter/substation" },
    { id = "power.transformer_compact", name = "Compact substation, 15 kV/400 V, 250 kVA", kind = "power", layer = "power_low_voltage", family = "power.transformer", order = 20,
      role = "transformer", rating = 150, low_rating = 4, capacity = 250000, size = 3, cost = 20000,
      model = "core.europe-starter/compact-substation" },
    { id = "power.solar", name = "Solar farm, 5 MW", kind = "power", layer = "power_generation", family = "retired",
      role = "producer", rating = 150, capacity = 5000000, output = "solar", size = 320, cost = 4000000 },
    -- Drawn solar plants (issue #42): the player draws the site, the game lays
    -- out the panels (SolarFarm). This is the service building with the 15 kV
    -- transformer; the panels are paid for on top.
    { id = "power.solar_plant", name = "Solar power plant", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 150, capacity = 0, output = "solar", size = 16, cost = 1200000, solar_site = true },
    -- About 22 % electric, two of heat for one of power as combined heat and power (issue #250).
    { id = "power.waste_to_energy", name = "Waste-to-energy plant, 10 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 150, capacity = 10000000, size = 120, cost = 90000000, waste_heat_permille = 2000 },
    { id = "power.small_hydro", name = "Small hydro plant, 2 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 150, capacity = 2000000, output = "river_flow", site = "fresh_water", size = 30, cost = 6000000 },

    -- Dispatched plants (issue #247, PowerPlants): merit order, ramp rates, fuel
    -- and emissions. Sized for a town's 60 kV and 15 kV networks; coal and
    -- nuclear plants need cooling water, the others are air-cooled.
    { id = "power.gas_ccgt", name = "Combined-cycle gas plant, 50 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 600, capacity = 50000000, output = "dispatched", fuel = "gas",
      efficiency_permille = 520, min_load_permille = 400, ramp_permille_per_minute = 40, waste_heat_permille = 600,
      size = 160, cost = 45000000 },
    { id = "power.gas_peaker", name = "Gas turbine peaking plant, 20 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 150, capacity = 20000000, output = "dispatched", fuel = "gas",
      efficiency_permille = 350, min_load_permille = 300, ramp_permille_per_minute = 200, waste_heat_permille = 1200,
      size = 60, cost = 12000000 },
    { id = "power.coal", name = "Coal-fired power plant, 50 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 600, capacity = 50000000, output = "dispatched", fuel = "coal", site = "any_water",
      efficiency_permille = 360, min_load_permille = 400, ramp_permille_per_minute = 20, waste_heat_permille = 1400,
      size = 220, cost = 100000000 },
    { id = "power.nuclear", name = "Small modular reactor, 60 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 600, capacity = 60000000, output = "dispatched", fuel = "uranium", site = "any_water",
      efficiency_permille = 330, min_load_permille = 500, ramp_permille_per_minute = 10,
      size = 200, cost = 480000000 },
    { id = "power.biomass", name = "Biomass power plant, 10 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 150, capacity = 10000000, output = "dispatched", fuel = "biomass",
      efficiency_permille = 280, min_load_permille = 400, ramp_permille_per_minute = 30, waste_heat_permille = 2000,
      size = 110, cost = 35000000 },
    -- Fuel oil (issue #428): through an oil products pipeline from a tanker jetty's
    -- tank farm, else by road tanker. Drawn with the combined-cycle plant's model.
    { id = "power.oil", name = "Oil-fired power plant, 40 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 600, capacity = 40000000, output = "dispatched", fuel = "oil",
      efficiency_permille = 380, min_load_permille = 300, ramp_permille_per_minute = 50, waste_heat_permille = 1200,
      size = 160, cost = 32000000, model = "core.europe-utilities/power-gas-ccgt" },
    -- The powerhouse of a large hydro scheme, at a dam's reservoir (issues #394 to #396).
    { id = "power.large_hydro", name = "Hydroelectric power station, 40 MW", kind = "power", layer = "power_generation", family = "power.plant",
      role = "producer", rating = 600, capacity = 40000000, output = "reservoir", fuel = "water", site = "fresh_water",
      min_load_permille = 100, ramp_permille_per_minute = 500, size = 70, cost = 100000000 },

    -- Storage (issue #248, PowerStorage): charges from cheap surplus, gives it
    -- back when power is dear or short. Lithium-ion containers with their
    -- inverters and a 15 kV transformer: two hours at full power.
    { id = "power.battery", name = "Battery storage, 20 MW / 40 MWh", kind = "power", layer = "power_generation", family = "power.storage",
      role = "producer", rating = 150, capacity = 20000000, output = "storage",
      energy_wh = 40000000, round_trip_permille = 880, size = 40, cost = 14000000 },
    -- A reversible pump-turbine between two reservoirs, eight hours at full power.
    { id = "power.pumped_storage", name = "Pumped-storage hydro station, 40 MW / 320 MWh", kind = "power", layer = "power_generation", family = "power.storage",
      role = "producer", rating = 600, capacity = 40000000, output = "storage", fuel = "water", site = "fresh_water",
      energy_wh = 320000000, round_trip_permille = 780, size = 70, cost = 90000000 },

    -- Wind farms (issue #43): turbines placed one by one, joined by array cables
    -- (30 kV, rating 300) to the farm's substation (see WindFarms). Size is the
    -- rotor's span across, so the site keeps the blades clear of anything else.
    { id = "power.wind_turbine", name = "Wind turbine, 3 MW", kind = "power", layer = "power_generation", family = "power.wind",
      role = "producer", rating = 300, capacity = 3000000, output = "wind",
      hub_height = 80, rotor_diameter = 100, size = 86.8, cost = 3600000 },
    { id = "power.wind_turbine_offshore", name = "Offshore wind turbine, 8 MW", kind = "power", layer = "power_generation", family = "power.wind",
      role = "producer", rating = 300, capacity = 8000000, output = "wind", site = "open_sea",
      hub_height = 110, rotor_diameter = 164, max_water_depth = 50, size = 142.2, cost = 24000000 },
    { id = "power.wind_substation", name = "Wind farm substation, 30/60 kV, 60 MVA", kind = "power", layer = "power_generation", family = "power.wind.substation",
      role = "transformer", rating = 600, low_rating = 300, capacity = 60000000, size = 40, cost = 4500000 },
    { id = "power.wind_substation_mv", name = "Wind farm substation, 30/15 kV, 20 MVA", kind = "power", layer = "power_generation", family = "power.wind.substation_mv",
      role = "transformer", rating = 150, low_rating = 300, capacity = 20000000, size = 25, cost = 1800000 },
  },
}
