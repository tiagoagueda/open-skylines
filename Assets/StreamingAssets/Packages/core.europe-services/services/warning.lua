-- Warning systems as public services (issue #357; docs/design/DISASTERS.md
-- "Warning systems").
--
-- One category, "civil_protection", which takes the ruleset's
-- services.civil_protection owner (the municipality's by default).
-- A warning facility's `warning` table says what it does:
--   senses       the disaster kinds (docs/design/DISASTERS.md "Ids", or a
--                family: "flood") its sensors detect, within sense_range
--                metres of the hazard's origin: a working sensor gives the
--                kind's longer, sensed lead time (WarningRules in
--                Core/Disasters/Warnings.cs) instead of the national notice
--   sirens       metres its sirens are heard: everyone there is warned
--   centre       a civil protection centre: beyond the sirens, alerts on
--                radio, television and phones reach 80 % instead of 40 %
-- A facility closed or staffed below half is out of order. They serve no
-- homes (capacity 0); range is for the coverage map. Their models are in
-- core.europe-services (the siren, the gauges, the camera, the radar and the
-- centre). Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "civil_protection", name = "Civil protection", icon = "siren" },
  },
  services = {
    { id = "civil_protection.siren", name = "Warning siren", category = "civil_protection",
      assets = { "core.europe-services/warning-siren" },
      demand = "residents", capacity = 0, staff = 0,
      upkeep = 250, build_cost = 30000, range = 1500,
      warning = { sirens = 1500 } },

    { id = "civil_protection.river_gauge", name = "River gauge station", category = "civil_protection",
      assets = { "core.europe-services/river-gauge" },
      demand = "residents", capacity = 0, staff = 0,
      upkeep = 600, build_cost = 80000, range = 500,
      warning = { senses = { "flood.river", "dam.break" }, sense_range = 30000 } },

    { id = "civil_protection.fire_watch", name = "Wildfire watch camera", category = "civil_protection",
      assets = { "core.europe-services/fire-watch-camera" },
      demand = "residents", capacity = 0, staff = 0,
      upkeep = 900, build_cost = 120000, range = 500,
      warning = { senses = { "wildfire" }, sense_range = 15000 } },

    { id = "civil_protection.seismic", name = "Seismic monitoring station", category = "civil_protection",
      assets = { "core.europe-services/seismic-station" },
      demand = "residents", capacity = 0, staff = 1,
      upkeep = 3000, build_cost = 350000, range = 500,
      warning = { senses = { "earthquake", "volcano", "landslide" }, sense_range = 80000 } },

    { id = "civil_protection.tide_gauge", name = "Tsunami and tide gauge", category = "civil_protection",
      assets = { "core.europe-services/tide-gauge" },
      demand = "residents", capacity = 0, staff = 0,
      upkeep = 1500, build_cost = 250000, range = 500,
      warning = { senses = { "tsunami", "flood.coastal", "monster" }, sense_range = 200000 } },

    { id = "civil_protection.weather_radar", name = "Weather radar", category = "civil_protection",
      assets = { "core.europe-services/weather-radar" },
      demand = "residents", capacity = 0, staff = 3,
      upkeep = 20000, build_cost = 3000000, range = 500,
      warning = { senses = { "storm", "tornado" }, sense_range = 150000 } },

    { id = "civil_protection.centre", name = "Civil protection centre", category = "civil_protection",
      assets = { "core.europe-services/civil-protection-centre" },
      demand = "residents", capacity = 0, staff = 15,
      upkeep = 45000, build_cost = 2500000, range = 1000,
      warning = { sirens = 1000, centre = true } },
  },
}
