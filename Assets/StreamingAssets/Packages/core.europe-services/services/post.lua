-- Post offices and sorting centres as public services (issue #296;
-- docs/design/SERVICES.md "Post").
--
-- One category, "post", so the ruleset's services.post entry says who runs
-- it (generic: the municipality; Portugal's CTT and France's La Poste are
-- private: only god mode builds them).
--   post     points of postal service for the homes a post office serves;
--            times the office's reliability last month (mail delivered on
--            the day), 5 % of them add to quality of life
--   quality  points of quality of life (the counter: parcels, pensions, bills)
-- Every household (25 items a month) and firm (20 a worker) gets mail. Each
-- month a post office's homes and firms are cut into delivery rounds; every
-- day each round is one call for a van (vehicles, role "van"), which drives
-- to the round, stands while it is walked, and drives back.
-- A sorting centre (demand "mail": items sorted a month, city-wide) sorts the
-- city's mail; mail it has no room for is sorted out of town and arrives on
-- the day only 60 % of the time.
-- Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "post", name = "Post", icon = "mail" },
  },
  services = {
    { id = "post.office", name = "Post office", category = "post",
      assets = { "core.europe-services/post-office" },
      demand = "households", capacity = 5000, staff = 45,
      upkeep = 95000, build_cost = 2500000,
      range = 2000, travel = "drive",
      effects = { post = 70, quality = 2 },
      vehicles = { count = 4, kind = "van", length = 5.9, speed = 90,
                   service_time = 600, asset = "core.europe-vehicles/panel-van" } },

    { id = "post.sorting", name = "Mail sorting centre", category = "post",
      assets = { "core.europe-workplaces/warehouse-large" },
      demand = "mail", capacity = 3000000, staff = 220,
      upkeep = 520000, build_cost = 18000000,
      range = 5000, travel = "drive" },
  },
}
