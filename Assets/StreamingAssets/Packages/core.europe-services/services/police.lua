-- Police posts, stations and a headquarters as public services (issue #285;
-- docs/design/SERVICES.md "Police").
--
-- One category, "police", so a home is covered by one police building and
-- the ruleset's services.police entry says who may build them (Portugal:
-- PSP and GNR are the state's, but its municipal_option lets the city run
-- a municipal police; generic: the municipality's).
--   safety   points of safety for the homes served: what the crime model
--            (issue #287) reads to bring crime down
--   quality  points of quality of life
-- Each building keeps patrol cars (vehicles, role "police"): they answer
-- crime incidents as emergencies and patrol the worst streets in between
-- (PoliceDepartment in Core/Services/Policing.cs).
-- Capacity counts residents (about one officer for 250 to 300 people).
-- Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "police", name = "Police", icon = "shield" },
  },
  services = {
    { id = "police.post", name = "Neighbourhood police post", category = "police",
      assets = { "core.europe-services/police-post" },
      demand = "residents", capacity = 4000, staff = 14,
      upkeep = 42000, build_cost = 900000,
      range = 1200, travel = "drive",
      effects = { safety = 55, quality = 1 },
      vehicles = { count = 2, kind = "police", length = 4.8, speed = 120,
                   service_time = 90, asset = "core.europe-vehicles/police-car" } },

    { id = "police.station", name = "Police station", category = "police",
      assets = { "core.europe-city/police-station" },
      demand = "residents", capacity = 20000, staff = 70,
      upkeep = 210000, build_cost = 4500000,
      range = 2500, travel = "drive",
      effects = { safety = 70, quality = 2 },
      vehicles = { count = 6, kind = "police", length = 4.8, speed = 120,
                   service_time = 90, asset = "core.europe-vehicles/police-car" } },

    { id = "police.headquarters", name = "Police headquarters", category = "police",
      assets = { "core.europe-services/police-headquarters" },
      demand = "residents", capacity = 120000, staff = 650,
      upkeep = 1900000, build_cost = 40000000,
      range = 5000, travel = "drive",
      effects = { safety = 80, quality = 3 },
      vehicles = { count = 20, kind = "police", length = 4.8, speed = 120,
                   service_time = 90, asset = "core.europe-vehicles/police-car" } },

    -- Police air support (issue #221; docs/design/SERVICES.md "Helicopters
    -- and heliports"): a heliport with one helicopter. It covers no homes
    -- (capacity 0, no effects) and does not patrol: its helicopter flies
    -- to incidents when it gets there before the nearest free patrol car.
    -- 250 km/h cruise; 5 minutes to take off.
    { id = "police.air-support", name = "Police air support base", category = "police",
      assets = { "core.europe-services/police-heliport" },
      demand = "residents", capacity = 0, staff = 18,
      upkeep = 180000, build_cost = 9000000,
      range = 1,
      vehicles = { count = 1, kind = "aircraft", length = 13.7, speed = 250, flies = true,
                   launch_time = 300, service_time = 90, asset = "core.europe-vehicles/police-helicopter" } },
  },
}
