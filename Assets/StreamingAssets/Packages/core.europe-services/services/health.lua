-- Health centres, clinics and hospitals as public services (issue #289;
-- docs/design/SERVICES.md "Health").
--
-- Two categories, so a home has a family doctor and a hospital at once:
--   health     primary care (health centres, clinics); capacity counts the
--              residents on their lists (a family doctor has about 1 900)
--   hospitals  hospitals; capacity counts the residents of the catchment,
--              beds the patients they hold at once. Each keeps ambulances
--              (role "ambulance") that answer emergencies (HealthCare in
--              Core/Services/HealthCare.cs)
-- The rulesets' services.health and services.hospitals entries say who may
-- build them (Portugal: the SNS, France: the État and its hospital trusts,
-- both the state's; generic: the municipality's).
--   healthcare  points of healthcare access for the homes served: health
--               drifts towards what is normal for the age plus a fifth of
--               the points over 50; never below the region's 60
--   quality     points of quality of life
-- Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "health", name = "Healthcare", icon = "heart-pulse" },
    { id = "hospitals", name = "Hospitals", icon = "hospital" },
  },
  services = {
    { id = "health.centre", name = "Health centre", category = "health",
      assets = { "core.europe-city/health-centre" },
      demand = "residents", capacity = 12000, staff = 40,
      upkeep = 160000, build_cost = 3500000,
      range = 2500, travel = "drive", minutes = 10,
      effects = { healthcare = 75, quality = 2 } },

    { id = "health.clinic", name = "Medical clinic", category = "health",
      assets = { "core.europe-services/medical-clinic" },
      demand = "residents", capacity = 8000, staff = 45,
      upkeep = 190000, build_cost = 4500000,
      range = 2500, travel = "drive", minutes = 10,
      effects = { healthcare = 80, quality = 2 } },

    { id = "health.hospital", name = "District hospital", category = "hospitals",
      assets = { "core.europe-city/hospital" },
      demand = "residents", capacity = 120000, beds = 350, staff = 1600,
      upkeep = 5500000, build_cost = 90000000,
      range = 12000, travel = "drive", minutes = 20,
      effects = { healthcare = 30, quality = 2 },
      vehicles = { count = 6, kind = "ambulance", length = 6.5, speed = 110,
                   service_time = 180, asset = "core.europe-vehicles/ambulance" } },

    -- An air ambulance (issue #221; docs/design/SERVICES.md "Helicopters and
    -- heliports"): a heliport with one helicopter and its crews round the
    -- clock. It serves no homes itself (capacity 0, no effects): its
    -- helicopter answers the hospitals' emergencies when it gets there
    -- before the nearest free ambulance (far calls, or every ambulance
    -- out), and flies the patient in to the hospital with most beds free.
    -- 250 km/h cruise; 3 minutes to take off; 10 minutes on scene.
    { id = "health.air-ambulance", name = "Air ambulance heliport", category = "hospitals",
      assets = { "core.europe-services/heliport" },
      demand = "residents", capacity = 0, staff = 24,
      upkeep = 210000, build_cost = 10000000,
      range = 1,
      vehicles = { count = 1, kind = "aircraft", length = 13.7, speed = 250, flies = true,
                   launch_time = 180, service_time = 600, asset = "core.europe-vehicles/helicopter" } },
  },
}
