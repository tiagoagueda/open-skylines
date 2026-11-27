-- Fire stations as public services (issue #288; docs/design/SERVICES.md "Fire").
--
-- One category, "fire", so a home is covered by one fire station and the
-- ruleset's services.fire entry says who may build them.
--   fire     points of fire prevention (inspections, advice) for the places
--            served: full cover halves a building's chance of catching fire
--            (FireRules in Core/Services/Fires.cs)
--   quality  points of quality of life
-- Each station keeps fire engines (vehicles, role "fire"): a fire calls the
-- nearest free one as an emergency, and its crew fights the fire for the
-- service time the call names (by the building's floor area). With no engine
-- free, the neighbouring towns' brigade comes after 15 minutes, often too late.
-- Capacity counts residents. Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "fire", name = "Fire and rescue", icon = "flame" },
  },
  services = {
    { id = "fire.volunteer", name = "Volunteer fire station", category = "fire",
      assets = { "core.europe-services/fire-station-small" },
      demand = "residents", capacity = 15000, staff = 12,
      upkeep = 30000, build_cost = 1200000,
      range = 2500, travel = "drive",
      effects = { fire = 55, quality = 1 },
      vehicles = { count = 2, kind = "fire", length = 8.5, speed = 90,
                   service_time = 300, asset = "core.europe-vehicles/fire-engine" } },

    { id = "fire.station", name = "Fire station", category = "fire",
      assets = { "core.europe-city/fire-station" },
      demand = "residents", capacity = 50000, staff = 40,
      upkeep = 150000, build_cost = 4000000,
      range = 3500, travel = "drive",
      effects = { fire = 70, quality = 2 },
      vehicles = { count = 4, kind = "fire", length = 8.5, speed = 90,
                   service_time = 300, asset = "core.europe-vehicles/fire-engine" } },

    { id = "fire.main", name = "Main fire station", category = "fire",
      assets = { "core.europe-services/fire-station-large" },
      demand = "residents", capacity = 150000, staff = 110,
      upkeep = 420000, build_cost = 12000000,
      range = 6000, travel = "drive",
      effects = { fire = 85, quality = 3 },
      vehicles = { count = 8, kind = "fire", length = 8.5, speed = 90,
                   service_time = 300, asset = "core.europe-vehicles/fire-engine" } },
  },
}
