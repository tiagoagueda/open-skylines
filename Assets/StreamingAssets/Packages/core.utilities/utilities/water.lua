-- Water, sewage and storm drainage: mains, sewers, rising mains and drains;
-- intakes, treatment works, wells, reservoirs, pumps, outfalls and basins
-- (docs/design/NETWORKS.md). Format in Core/Utilities/UtilityContentReader.cs.
--
-- A pipe's rating is its inner diameter in millimetres; capacities are
-- millilitres a second. Water mains and rising mains carry what 1.5 m/s
-- gives, sewers and drains what they carry flowing full on a 1 % fall, when
-- 'capacity' is left out (UtilityCatalog.PipeCapacityMlPerS,
-- GravityCapacityMlPerS); water mains lose head by Hazen-Williams. Heads are
-- millimetres above the facility's ground. Money is euros.
-- 'family' is the menu button a type is a variant of (Core/Utilities/UtilityFamilies.cs;
-- "retired": no menu offers it) and 'order' its place there (else the order here).
-- A copy of this is built into Core/Utilities/UtilityCatalog.cs; change both.
return {
  lines = {
    -- Street mains (about €150k/km at 100 mm) and trunk mains, which buildings do not tap.
    { id = "water.pipe_100", name = "Water main, {0}", name_millimetres = true, kind = "water", layer = "water_distribution", family = "water.main", rating = 100, cost_per_km = 150000 },
    { id = "water.pipe_150", name = "Water main, {0}", name_millimetres = true, kind = "water", layer = "water_distribution", family = "water.main", rating = 150, cost_per_km = 205000 },
    { id = "water.pipe_200", name = "Water main, {0}", name_millimetres = true, kind = "water", layer = "water_distribution", family = "water.main", rating = 200, cost_per_km = 260000 },
    { id = "water.pipe_300", name = "Water main, {0}", name_millimetres = true, kind = "water", layer = "water_distribution", family = "water.main", rating = 300, cost_per_km = 370000 },
    { id = "water.pipe_400", name = "Water main, {0}", name_millimetres = true, kind = "water", layer = "water_bulk", family = "water.main", rating = 400, cost_per_km = 480000, service_connections = false },
    { id = "water.pipe_600", name = "Water main, {0}", name_millimetres = true, kind = "water", layer = "water_bulk", family = "water.main", rating = 600, cost_per_km = 700000, service_connections = false },
    { id = "water.pipe_800", name = "Water main, {0}", name_millimetres = true, kind = "water", layer = "water_bulk", family = "water.main", rating = 800, cost_per_km = 920000, service_connections = false },

    -- Gravity sewers, deeper than water mains with manholes every 50 m or so;
    -- from 800 mm they are interceptors on the treatment layer.
    { id = "sewage.pipe_200", name = "Sewer, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_collection", family = "sewage.pipe", rating = 200, cost_per_km = 510000 },
    { id = "sewage.pipe_300", name = "Sewer, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_collection", family = "sewage.pipe", rating = 300, cost_per_km = 595000 },
    { id = "sewage.pipe_400", name = "Sewer, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_collection", family = "sewage.pipe", rating = 400, cost_per_km = 680000, service_connections = false },
    { id = "sewage.pipe_600", name = "Sewer, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_collection", family = "sewage.pipe", rating = 600, cost_per_km = 850000, service_connections = false },
    { id = "sewage.pipe_800", name = "Sewer, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_treatment", family = "sewage.pipe", rating = 800, cost_per_km = 1020000, service_connections = false },
    { id = "sewage.pipe_1000", name = "Sewer, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_treatment", family = "sewage.pipe", rating = 1000, cost_per_km = 1190000, service_connections = false },

    -- Rising mains: pressure pipes from a lift station, laid shallow; nothing connects on the way.
    { id = "sewage.rising_150", name = "Rising main, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_collection", family = "sewage.rising", rating = 150, cost_per_km = 240000,
      rising_main = true, service_connections = false },
    { id = "sewage.rising_250", name = "Rising main, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_collection", family = "sewage.rising", rating = 250, cost_per_km = 360000,
      rising_main = true, service_connections = false },
    { id = "sewage.rising_400", name = "Rising main, {0}", name_millimetres = true, kind = "sewage", layer = "sewage_collection", family = "sewage.rising", rating = 400, cost_per_km = 540000,
      rising_main = true, service_connections = false },

    -- Storm drains, separate from the sewers.
    { id = "storm.pipe_300", name = "Storm drain, {0}", name_millimetres = true, kind = "storm", layer = "storm_drainage", family = "storm.pipe", rating = 300, cost_per_km = 535000 },
    { id = "storm.pipe_400", name = "Storm drain, {0}", name_millimetres = true, kind = "storm", layer = "storm_drainage", family = "storm.pipe", rating = 400, cost_per_km = 620000 },
    { id = "storm.pipe_600", name = "Storm drain, {0}", name_millimetres = true, kind = "storm", layer = "storm_drainage", family = "storm.pipe", rating = 600, cost_per_km = 790000 },
    { id = "storm.pipe_800", name = "Storm drain, {0}", name_millimetres = true, kind = "storm", layer = "storm_drainage", family = "storm.pipe", rating = 800, cost_per_km = 960000, service_connections = false },
    { id = "storm.pipe_1000", name = "Storm drain, {0}", name_millimetres = true, kind = "storm", layer = "storm_drainage", family = "storm.pipe", rating = 1000, cost_per_km = 1130000, service_connections = false },
    { id = "storm.pipe_1500", name = "Storm drain, {0}", name_millimetres = true, kind = "storm", layer = "storm_drainage", family = "storm.pipe", rating = 1500, cost_per_km = 1555000, service_connections = false },
  },

  facilities = {
    { id = "water.bulk_connection", name = "Bulk water connection", kind = "water", layer = "water_bulk", family = "water.source",
      role = "outside_connection", capacity = 300000, head_mm = 50000, size = 10 },
    { id = "water.river_works", name = "River intake and treatment works, {0}", name_figures = "flow", kind = "water", layer = "water_sources", family = "water.source",
      role = "producer", capacity = 200000, output = "river_flow", head_mm = 60000, wh_per_m3 = 500,
      site = "fresh_water", size = 120, cost = 25000000 },
    -- Raw water intakes: their water must pass through a treatment works.
    { id = "water.river_intake", name = "River intake, raw water, {0}", name_figures = "flow", kind = "water", layer = "water_sources", family = "water.source",
      role = "producer", capacity = 300000, output = "river_flow", head_mm = 30000, wh_per_m3 = 120, raw_water = true,
      site = "river", size = 30, cost = 4000000 },
    { id = "water.lake_intake", name = "Lake intake tower, raw water, {0}", name_figures = "flow", kind = "water", layer = "water_sources", family = "water.source",
      role = "producer", capacity = 200000, output = "lake_level", head_mm = 30000, wh_per_m3 = 150, raw_water = true,
      site = "lake", size = 20, cost = 3500000 },
    { id = "water.reservoir_intake", name = "Reservoir intake tower, raw water, {0}", name_figures = "flow", kind = "water", layer = "water_sources", family = "water.source",
      role = "producer", capacity = 500000, output = "constant", head_mm = 10000, wh_per_m3 = 60, raw_water = true,
      site = "reservoir", size = 20, cost = 6000000 },
    { id = "water.treatment_works", name = "Water treatment works, {0}", name_figures = "flow", kind = "water", layer = "water_sources", family = "water.treatment",
      role = "water_treatment", capacity = 300000, head_mm = 60000, wh_per_m3 = 400, size = 130, cost = 22000000 },
    { id = "water.well", name = "Borehole well, {0}", name_figures = "flow", kind = "water", layer = "water_sources", family = "water.source",
      role = "producer", capacity = 15000, head_mm = 50000, wh_per_m3 = 600, well_depth = 80, size = 10, cost = 300000 },
    { id = "water.wellfield", name = "Well field, 4 boreholes, {0}", name_figures = "flow", kind = "water", layer = "water_sources", family = "water.source",
      role = "producer", capacity = 60000, head_mm = 50000, wh_per_m3 = 650, well_depth = 120, boreholes = 4, size = 90, cost = 1600000 },
    { id = "water.desalination", name = "Desalination plant, {0}", name_figures = "flow", kind = "water", layer = "water_sources", family = "water.source",
      role = "producer", capacity = 100000, head_mm = 60000, wh_per_m3 = 3500, site = "sea", size = 100, cost = 40000000 },
    { id = "water.reservoir", name = "Service reservoir, {0}", name_figures = "storage", kind = "water", layer = "water_distribution", family = "water.storage",
      role = "reservoir", capacity = 300000, head_mm = 5000, storage_litres = 5000000, size = 40, cost = 2500000 },
    { id = "water.tower", name = "Water tower, {0}", name_figures = "storage", kind = "water", layer = "water_distribution", family = "water.storage",
      role = "reservoir", capacity = 100000, head_mm = 30000, storage_litres = 1000000, size = 16, cost = 1500000 },
    { id = "water.pump", name = "Pumping station, {0}, {1}", name_figures = "flow_and_head", kind = "water", layer = "water_distribution", family = "water.pump",
      role = "pump", capacity = 150000, head_mm = 60000, wh_per_m3 = 235, size = 12, cost = 800000 },
    -- A small booster pumping station, drawn as the starter pack's brick pump house (#436).
    { id = "water.pump_small", name = "Pumping station, {0}, {1}", name_figures = "flow_and_head", kind = "water", layer = "water_distribution", family = "water.pump",
      role = "pump", capacity = 50000, head_mm = 40000, wh_per_m3 = 160, size = 15, cost = 400000,
      model = "core.europe-starter/pumping-station" },

    { id = "sewage.connection", name = "Connection to the regional interceptor, {0}", name_figures = "flow", kind = "sewage", layer = "sewage_treatment", family = "sewage.treatment", order = 30,
      role = "outside_connection", capacity = 300000, size = 10 },
    { id = "sewage.treatment_small", name = "Wastewater treatment works, {0}", name_figures = "flow", kind = "sewage", layer = "sewage_treatment", family = "sewage.treatment", order = 10,
      role = "treatment", capacity = 50000, wh_per_m3 = 450, site = "any_water", size = 110, cost = 15000000 },
    { id = "sewage.treatment_large", name = "Wastewater treatment works, {0}", name_figures = "flow", kind = "sewage", layer = "sewage_treatment", family = "sewage.treatment", order = 20,
      role = "treatment", capacity = 400000, wh_per_m3 = 350, site = "any_water", size = 280, cost = 90000000 },
    { id = "sewage.lift", name = "Sewage lift station, {0}, {1}", name_figures = "flow_and_head", kind = "sewage", layer = "sewage_collection", family = "sewage.lift",
      role = "pump", capacity = 100000, head_mm = 15000, wh_per_m3 = 80, size = 8, cost = 600000 },
    { id = "storm.outfall", name = "Storm outfall", kind = "storm", layer = "storm_drainage", family = "storm.outlet",
      role = "outfall", capacity = 0, site = "any_water", size = 6, cost = 150000 },
    { id = "storm.basin", name = "Stormwater retention basin, {0}", name_figures = "storage", kind = "storm", layer = "storm_drainage", family = "storm.outlet",
      role = "basin", capacity = 2000000, storage_litres = 20000000, drain_ml_per_s = 150000, size = 90, cost = 4000000 },
    { id = "storm.pump", name = "Stormwater pumping station, {0}, {1}", name_figures = "flow_and_head", kind = "storm", layer = "storm_drainage", family = "storm.outlet",
      role = "pump", capacity = 500000, head_mm = 8000, wh_per_m3 = 40, size = 14, cost = 1500000 },
  },
}
