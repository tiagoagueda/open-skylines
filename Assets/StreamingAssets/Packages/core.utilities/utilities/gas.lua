-- Natural gas: polyethylene mains at 4 bar in the streets, the steel pipeline
-- at 20 bar from the city gate, the stations between them and the map's own
-- wells (docs/design/NETWORKS.md). Format in Core/Utilities/UtilityContentReader.cs.
--
-- Capacity is the heat the gas carries, watts (natural gas at about
-- 10.5 kWh/m³, 10 m/s); a pipe's rating is its diameter, mm. Money is euros.
-- 'family' is the menu button a type is a variant of (Core/Utilities/UtilityFamilies.cs;
-- "retired": no menu offers it) and 'order' its place there (else the order here).
-- A copy of this is built into Core/Utilities/UtilityCatalog.cs; change both.
return {
  lines = {
    { id = "gas.pipe_63", name = "Gas main, {0}", name_millimetres = true, kind = "gas", layer = "gas_distribution", family = "gas.main",
      rating = 63, capacity = 4000000, cost_per_km = 90000 },
    { id = "gas.pipe_110", name = "Gas main, {0}", name_millimetres = true, kind = "gas", layer = "gas_distribution", family = "gas.main",
      rating = 110, capacity = 12000000, cost_per_km = 140000 },
    { id = "gas.pipe_200", name = "Gas main, {0}", name_millimetres = true, kind = "gas", layer = "gas_distribution", family = "gas.main",
      rating = 200, capacity = 40000000, cost_per_km = 250000 },
    { id = "gas.steel_300", name = "High-pressure gas pipeline, {0}", name_millimetres = true, kind = "gas", layer = "gas_transmission", family = "gas.main",
      rating = 300, capacity = 400000000, cost_per_km = 900000, service_connections = false },
  },

  facilities = {
    { id = "gas.city_gate", name = "Gas city gate station, 200 MW", kind = "gas", layer = "gas_transmission", family = "gas.connection",
      role = "outside_connection", capacity = 200000000, size = 30, cost = 1500000 },
    -- Pressure tiers (issue #254, GasPressure): a district regulating station
    -- takes gas from the 20 bar pipeline down to the 4 bar mains; nowhere else
    -- do they join. Filters, two regulator runs and a meter in a kiosk.
    { id = "gas.regulator", name = "Gas pressure regulating station, 20/4 bar, 40 MW", kind = "gas", layer = "gas_distribution", family = "gas.regulator",
      role = "transformer", capacity = 40000000, size = 8, cost = 250000 },
    -- Gas from the map's own deposits (issue #256, GasWells): a wellhead and its processing, feeding the mains.
    { id = "gas.well", name = "Natural gas well, 20 MW", kind = "gas", layer = "gas_distribution", family = "gas.well",
      role = "producer", capacity = 20000000, size = 30, cost = 8000000 },
    -- LNG from the tankers (issue #428, Regasification): vaporisers beside an LNG
    -- jetty's tanks feeding the 20 bar pipeline. Drawn as the ports pack's tank farm.
    { id = "gas.regasification", name = "LNG regasification terminal, 300 MW", kind = "gas", layer = "gas_transmission", family = "gas.lng",
      role = "producer", capacity = 300000000, size = 110, cost = 60000000, model = "core.europe-ports/tank-farm" },
  },
}
