-- Sports venues and their events as public services (issue #295;
-- docs/design/SERVICES.md, "Sports venues and events").
--
-- Pitches, courts and halls serve the homes around them like any service:
-- households they serve make their leisure trips there, and the `leisure`
-- points add a little to quality of life and health. Venues with `events`
-- also hold matches on set days: residents in the catchment come as trips
-- (crowds, traffic and parking at kick-off and the final whistle), fans from
-- outside fill a share of the seats, tickets come in and each event's cost
-- goes out on the budget ("events:sports").
--
-- An event: kind, name, days (mon ... sun), every (one week in so many),
-- start ("HH:MM"), duration (minutes), seats, draw (per thousand residents
-- aged 12 and over in the catchment who go), visitors (per cent of the seats
-- taken by fans from outside), ticket and cost (euros), season ({ first
-- month, last month }), outdoor (bad weather keeps some at home) and
-- catchment (metres; 0 for the whole city).
--
-- The assets are in three packages: the stadium here, the sports hall in
-- core.europe-city, pitches and courts in core.europe-parks. Amounts are
-- euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "sports", name = "Sports", icon = "trophy" },
  },
  services = {
    { id = "sports.court", name = "Sports court", category = "sports",
      assets = { "core.europe-parks/tennis-court", "core.europe-parks/basketball-court" },
      demand = "residents", capacity = 400, staff = 0,
      upkeep = 400, build_cost = 45000,
      range = 600, travel = "walk",
      effects = { leisure = 15, quality = 2 } },

    { id = "sports.five-a-side", name = "Five-a-side pitch", category = "sports",
      assets = { "core.europe-parks/five-a-side-pitch" },
      demand = "residents", capacity = 700, staff = 1,
      upkeep = 700, build_cost = 90000,
      range = 800, travel = "walk",
      effects = { leisure = 20, quality = 2 } },

    { id = "sports.pitch", name = "Football ground", category = "sports",
      assets = { "core.europe-parks/football-pitch" },
      demand = "residents", capacity = 2500, staff = 3,
      upkeep = 2500, build_cost = 400000,
      range = 1500,
      effects = { leisure = 25, quality = 3 },
      events = {
        { kind = "match", name = "Club match", days = { "sun" }, start = "11:00", duration = 105,
          seats = 400, draw = 4, visitors = 10, ticket = 3, cost = 400,
          season = { 9, 5 }, outdoor = true, catchment = 3000 },
      } },

    { id = "sports.hall", name = "Sports hall", category = "sports",
      assets = { "core.europe-city/sports-hall" },
      demand = "residents", capacity = 4000, staff = 10,
      upkeep = 9000, build_cost = 2800000,
      range = 2000,
      shelter = 400,                     -- a pavilion opened as an emergency shelter (issue #358)
      effects = { leisure = 35, quality = 4 },
      events = {
        { kind = "match", name = "League game", days = { "sat" }, start = "18:00", duration = 100,
          seats = 500, draw = 8, visitors = 10, ticket = 8, cost = 1500,
          season = { 9, 5 } },
      } },

    -- A stadium serves nobody day to day (no capacity): it is there for its events.
    { id = "sports.stadium", name = "Football stadium", category = "sports",
      assets = { "core.europe-landmarks/football-stadium" },
      demand = "residents", capacity = 0, staff = 150,
      upkeep = 120000, build_cost = 90000000,
      range = 5000,
      -- Stadium tours for hotel guests between matches (issue #308).
      attraction = { kind = "venue", points = 40, capacity = 1500, ticket = 15, stay = 75,
                     hours = { open = 10, close = 18, days = "daily" } },
      events = {
        { kind = "match", name = "Home match", days = { "sun" }, every = 2, start = "17:00", duration = 115,
          seats = 30000, draw = 40, visitors = 40, ticket = 20, cost = 60000,
          season = { 8, 5 }, outdoor = true },
        { kind = "concert", name = "Stadium concert", days = { "sat" }, every = 8, start = "21:00", duration = 150,
          seats = 35000, draw = 15, visitors = 50, ticket = 45, cost = 90000,
          season = { 6, 8 }, outdoor = true },
      } },
  },
}
