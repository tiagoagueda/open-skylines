-- District heating: pre-insulated flow and return pairs, 40 K apart at
-- 1.5 m/s, and the plants and exchangers that feed them
-- (docs/design/NETWORKS.md). Format in Core/Utilities/UtilityContentReader.cs.
--
-- Capacities are watts of heat; a pipe's rating is its diameter, mm. Money is euros.
-- 'family' is the menu button a type is a variant of (Core/Utilities/UtilityFamilies.cs;
-- "retired": no menu offers it) and 'order' its place there (else the order here).
-- A copy of this is built into Core/Utilities/UtilityCatalog.cs; change both.
return {
  lines = {
    { id = "heat.pipe_100", name = "District heating pipe, {0}", name_millimetres = true, kind = "heating", layer = "heating_distribution", family = "heat.pipe",
      rating = 100, capacity = 2000000, cost_per_km = 1200000 },
    { id = "heat.pipe_200", name = "District heating pipe, {0}", name_millimetres = true, kind = "heating", layer = "heating_distribution", family = "heat.pipe",
      rating = 200, capacity = 8000000, cost_per_km = 1800000 },
    { id = "heat.pipe_300", name = "District heating pipe, {0}", name_millimetres = true, kind = "heating", layer = "heating_distribution", family = "heat.pipe",
      rating = 300, capacity = 17000000, cost_per_km = 2600000, service_connections = false },
    { id = "heat.pipe_400", name = "District heating pipe, {0}", name_millimetres = true, kind = "heating", layer = "heating_distribution", family = "heat.pipe",
      rating = 400, capacity = 31000000, cost_per_km = 3400000, service_connections = false },
  },

  facilities = {
    -- It burns gas from the gas network, 92 % efficient (issue #251, DistrictHeating).
    { id = "heat.boiler_plant", name = "District heating boiler plant, 30 MW", kind = "heating", layer = "heating_production", family = "heat.plant",
      role = "producer", capacity = 30000000, size = 40, cost = 6000000, fuel = "gas", efficiency_permille = 920 },
    { id = "heat.biomass_plant", name = "Biomass heating plant, 10 MW", kind = "heating", layer = "heating_production", family = "heat.plant",
      role = "producer", capacity = 10000000, size = 50, cost = 12000000 },
    -- Waste heat (issue #250): plate exchangers and pumps taking the heat of the plants and industry around it.
    { id = "heat.waste_heat_exchanger", name = "Waste heat exchanger, 20 MW", kind = "heating", layer = "heating_production", family = "heat.plant",
      role = "producer", capacity = 20000000, size = 20, cost = 2500000, heat_recovery = true },
  },
}
