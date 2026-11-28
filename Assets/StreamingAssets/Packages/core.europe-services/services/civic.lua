-- The town hall, libraries, a care home and places of worship as public
-- services (issue #436; docs/design/SERVICES.md "Civic buildings").
--
-- Three categories; none is named in the rulesets' services tables, so each
-- is the municipality's to build (ServiceOwnership: a category the ruleset
-- does not name is the municipality's):
--   civic        the town hall, the municipality's seat, serving the whole
--                town, and public libraries for their neighbourhood
--   social_care  care homes: residents of the catchment have a place for
--                their elderly (about 5 % are over 80)
--   worship      churches, chapels, mosques and synagogues: a parish's
--                community; the congregation keeps them up, so upkeep and
--                building cost are small
--   quality      points of quality of life for the homes served
--   leisure      somewhere to go out (a library's reading rooms): households'
--                leisure trips go there, as to parks
--   worship      a place of worship within reach: religious people are
--                happier (ServiceEffects.Worship)
--   healthcare   points of healthcare access for the homes a care home serves
-- Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "civic", name = "Civic buildings", icon = "landmark" },
    { id = "social_care", name = "Social care", icon = "hand-heart" },
    { id = "worship", name = "Places of worship", icon = "users" },
  },
  services = {
    { id = "civic.town_hall", name = "Town hall", category = "civic",
      assets = { "core.europe-city/town-hall" },
      demand = "residents", capacity = 250000, staff = 120,
      upkeep = 450000, build_cost = 12000000,
      range = 20000, travel = "drive", minutes = 30,
      effects = { quality = 3 } },

    { id = "civic.library", name = "Public library", category = "civic",
      assets = { "core.europe-city/public-library" },
      demand = "residents", capacity = 20000, staff = 18,
      upkeep = 70000, build_cost = 2500000,
      range = 1500, travel = "walk", minutes = 15,
      effects = { leisure = 30, quality = 3 } },

    { id = "social_care.care_home", name = "Care home", category = "social_care",
      assets = { "core.europe-services/care-home" },
      demand = "residents", capacity = 15000, staff = 75,
      upkeep = 260000, build_cost = 7000000,
      range = 4000, travel = "drive", minutes = 12,
      effects = { healthcare = 15, quality = 3 } },

    { id = "worship.church", name = "Parish church", category = "worship",
      assets = { "core.europe-services/modern-church" },
      demand = "residents", capacity = 6000, staff = 3,
      upkeep = 6000, build_cost = 1800000,
      range = 1500, travel = "walk", minutes = 15,
      effects = { worship = 70, quality = 2 } },

    { id = "worship.chapel", name = "Chapel", category = "worship",
      assets = { "core.europe-services/small-chapel" },
      demand = "residents", capacity = 1500, staff = 1,
      upkeep = 2000, build_cost = 400000,
      range = 1000, travel = "walk", minutes = 12,
      effects = { worship = 60, quality = 2 } },

    { id = "worship.mosque", name = "Mosque", category = "worship",
      assets = { "core.europe-services/mosque" },
      demand = "residents", capacity = 5000, staff = 6,
      upkeep = 8000, build_cost = 2200000,
      range = 2500, travel = "walk", minutes = 20,
      effects = { worship = 70, quality = 2 } },

    { id = "worship.synagogue", name = "Synagogue", category = "worship",
      assets = { "core.europe-services/synagogue" },
      demand = "residents", capacity = 3000, staff = 4,
      upkeep = 7000, build_cost = 1600000,
      range = 2500, travel = "walk", minutes = 20,
      effects = { worship = 70, quality = 2 } },
  },
}
