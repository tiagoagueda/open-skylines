-- Parks and leisure areas as public services (issue #294; docs/design/SERVICES.md).
--
-- Each park is an area with a capacity: the residents it serves at once.
-- Households it serves make their leisure trips to it, and get its effects:
--   leisure      points of somewhere to go out: trips go there; a share adds
--                to quality of life and to health (ServiceCityLife)
--   quality      points of quality of life, and so of satisfaction
--   green-space  per cent of its grounds that is vegetated, counted into the
--                map's green space layer (issue #115, GreenCover)
-- The town square and the town park are also attractions for hotel guests
-- (issue #308, attraction = { kind, points, capacity, stay, hours }; see
-- docs/ECONOMY.md "Tourists and attractions").
-- All are walked to. Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "parks", name = "Parks and leisure", icon = "trees" },
  },
  services = {
    { id = "parks.playground", name = "Playground", category = "parks",
      assets = { "core.europe-parks/playground" },
      demand = "residents", capacity = 800, staff = 1,
      upkeep = 600, build_cost = 60000,
      range = 400, travel = "walk",
      effects = { leisure = 30, quality = 4, ["green-space"] = 30 } },

    { id = "parks.small", name = "Small park", category = "parks",
      assets = { "core.europe-parks/pocket-park" },
      demand = "residents", capacity = 1500, staff = 1,
      upkeep = 900, build_cost = 120000,
      range = 500, travel = "walk",
      effects = { leisure = 40, quality = 6, ["green-space"] = 85 } },

    { id = "parks.plaza", name = "Town square", category = "parks",
      assets = { "core.europe-parks/town-square" },
      demand = "residents", capacity = 3000, staff = 2,
      upkeep = 2500, build_cost = 600000,
      range = 600, travel = "walk",
      effects = { leisure = 35, quality = 10, ["green-space"] = 8 },
      attraction = { kind = "park", points = 12, capacity = 2000, stay = 45,
                     hours = { open = 0, close = 24, days = "daily" } } },

    { id = "parks.large", name = "Town park", category = "parks",
      assets = { "core.europe-parks/town-park" },
      demand = "residents", capacity = 12000, staff = 8,
      upkeep = 9000, build_cost = 2500000,
      range = 1500, travel = "walk",
      effects = { leisure = 70, quality = 15, ["green-space"] = 85 },
      attraction = { kind = "park", points = 25, capacity = 4000, stay = 90,
                     hours = { open = 7, close = 22, days = "daily" } } },
  },
}
