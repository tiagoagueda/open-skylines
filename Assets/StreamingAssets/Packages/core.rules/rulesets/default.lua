-- Default ruleset: a generic municipality that runs every city service and
-- sets every tax itself, within wide limits. Good for sandbox games; the
-- Portugal ruleset (package core.rules-portugal) is the realistic option.
--
-- Units: rates are fractions (0.004 = 0.4 %), money in euros, lengths in
-- metres, speeds in km/h, grades as fractions (0.08 = 8 %). The game turns
-- every number into fixed point once, when the ruleset loads.
-- The full format is in docs/RULESETS.md.

return {
  id = "default",
  name = "Default rules",
  description = "The municipality runs every service and sets every tax. Motorways, heavy rail and the very-high-voltage grid belong to the state.",

  -- Elections ------------------------------------------------------------
  -- One municipal assembly, elected every four years by D'Hondt; the head
  -- of the largest list becomes mayor.
  elections = {
    term_years = 4,
    window = { from = { month = 10, day = 1 }, to = { month = 10, day = 7 } },
    weekday = "sunday",
    mayor_from = "assembly",
    bodies = {
      { id = "assembly", name = "Municipal assembly", method = "dhondt", tie_break = "lot",
        -- Seats grow with the town.
        seats = {
          { up_to_electors = 5000,   seats = 9 },
          { up_to_electors = 20000,  seats = 15 },
          { up_to_electors = 100000, seats = 21 },
          { up_to_electors = 500000, seats = 31 },
          { seats = 41 },
        } },
    },
  },

  -- What needs a vote -------------------------------------------------------
  -- The budget, taxes, loans, land-use plan changes, expropriations and
  -- contested projects need the assembly; day-to-day running is the mayor's.
  approvals = {
    budget               = { by = "assembly" },
    tax_rate             = { by = "assembly" },
    fees                 = { by = "mayor" },
    loan                 = { { up_to = 1000000, by = "mayor" }, { by = "assembly" } },
    land_use_plan_change = { by = "assembly", consultation_days = 30 },
    expropriation        = { by = "assembly" },
    contested_project    = { by = "assembly", consultation_days = 30, referendum_allowed = true },
    works                = { { up_to = 5000000, by = "mayor" }, { by = "assembly" } },
    service_level        = { by = "mayor" },
    transit_line         = { by = "mayor" },
    sell_land            = { { up_to = 500000, by = "mayor" }, { by = "assembly" } },
    concession           = { by = "assembly" },
    annexation           = { by = "assembly", majority = "two_thirds", referendum_allowed = true },
    merger               = { by = "referendum" },
    heritage_demolition  = { by = "assembly", consultation_days = 30 },
  },

  -- Taxes ------------------------------------------------------------------
  -- Every tax is local. The municipality picks the rate inside the range.
  taxes = {
    { id = "property_residential", name = "Property tax, homes", base = "assessed_value",
      default_rate = 0.004, min_rate = 0.001, max_rate = 0.02 },
    { id = "property_business", name = "Property tax, business", base = "assessed_value",
      default_rate = 0.006, min_rate = 0.001, max_rate = 0.025 },
    { id = "income", name = "Local income tax", base = "taxable_income",
      default_rate = 0.02, min_rate = 0, max_rate = 0.1 },
    { id = "business_profit", name = "Business profit tax", base = "taxable_profit",
      default_rate = 0.03, min_rate = 0, max_rate = 0.15 },
    { id = "sales", name = "Local sales tax", base = "sale_price", period = "transaction",
      default_rate = 0.01, min_rate = 0, max_rate = 0.05 },
    { id = "property_transfer", name = "Property transfer tax", base = "sale_price", period = "transaction",
      default_rate = 0.02, min_rate = 0, max_rate = 0.08 },
  },

  -- Debt may reach twice the average yearly revenue of the last three years.
  debt = { revenue_multiple = 2.0, years = 3 },

  -- Land-use plan zones ----------------------------------------------------
  -- Groups: residential, commercial, industrial, mixed, agricultural,
  -- natural, protected. other_use_share is the floor area a zone may give
  -- to other uses (zones are not exclusive).
  land_use_classes = {
    { id = "residential_low",    name = "Houses",                 group = "residential", max_height_m = 10, max_floor_area_ratio = 0.6, other_use_share = 0.05, front_setback_m = 5, parking_per_100m2 = 1 },
    { id = "residential_medium", name = "Terraces and low flats", group = "residential", max_height_m = 20, max_floor_area_ratio = 1.5, other_use_share = 0.1,  front_setback_m = 3, parking_per_100m2 = 0.8 },
    { id = "residential_high",   name = "Apartment blocks",       group = "residential", max_height_m = 60, max_floor_area_ratio = 3.0, other_use_share = 0.15, front_setback_m = 3, parking_per_100m2 = 0.8 },
    { id = "mixed_centre",       name = "Town centre",            group = "mixed",       max_height_m = 35, max_floor_area_ratio = 3.0, other_use_share = 0.5,  parking_per_100m2 = 0.3 },
    { id = "commercial",         name = "Shops and offices",      group = "commercial",  max_height_m = 25, max_floor_area_ratio = 2.0, other_use_share = 0.2,  front_setback_m = 3, parking_per_100m2 = 2 },
    { id = "industrial_light",   name = "Light industry",         group = "industrial",  max_height_m = 20, max_floor_area_ratio = 1.0, max_pollution_class = 1, other_use_share = 0.1, front_setback_m = 10, parking_per_100m2 = 1 },
    { id = "industrial_heavy",   name = "Heavy industry",         group = "industrial",  max_height_m = 45, max_floor_area_ratio = 0.8, max_pollution_class = 3, front_setback_m = 15, parking_per_100m2 = 0.5 },
    { id = "agricultural",       name = "Farmland",               group = "agricultural", max_height_m = 10, max_floor_area_ratio = 0.05 },
    { id = "natural",            name = "Natural area",           group = "natural" },
    { id = "protected",          name = "Nature reserve",         group = "protected" },
  },

  -- Who runs what ------------------------------------------------------------
  -- Every city service is the municipality's. Courts and prisons stay with
  -- the state: the player is never central government.
  services = {
    police = "municipality", fire = "municipality", health = "municipality",
    education_primary = "municipality", education_secondary = "municipality",
    garbage = "municipality", parks = "municipality", deathcare = "municipality",
    post = "municipality", social_housing = "municipality", courts = "state", prisons = "state",
  },

  -- Networks: the very-high-voltage transmission grid is national (the
  -- state's); high, medium and low voltage and the other utilities are the
  -- municipality's. Motorways, national roads and heavy rail are the state's
  -- (the player lobbies).
  networks = {
    power = { transmission = "state", high = "municipality", medium = "municipality", low = "municipality" },
    water = { bulk = "municipality", distribution = "municipality" },
    sewage = { treatment = "municipality", collection = "municipality" },
    rail = { heavy = "state", metro = "municipality", light_rail = "municipality", tram = "municipality" },
    transit = { authority = "municipality" },
  },

  -- Road code ---------------------------------------------------------------
  -- Follows Portugal (see core.rules-portugal), the game's reference country.
  traffic = {
    sides = { road = "right", heavy_rail = "left", light_rail = "right", tram = "right", metro = "right" },
    junction_priority = "right",
    roundabout_priority = "circulating",
    turn_on_red = "where_signed",
    pedestrian_priority_at_crossings = true,
    min_driving_age = 18,
    blood_alcohol_limit = 0.5,         -- grams per litre
    novice_blood_alcohol_limit = 0.2,
    -- Tightest curve per design speed (km/h = metres).
    min_curve_radius = { [30] = 25, [40] = 55, [50] = 85, [60] = 130, [70] = 180, [80] = 240, [90] = 320, [100] = 420, [120] = 700 },
    road_classes = {
      { id = "local",      name = "Local street",   owner = "municipality", urban = true, speed_limit = 50,  design_speed = 40,  max_grade = 0.12 },
      { id = "avenue",     name = "Avenue",         owner = "municipality", urban = true, speed_limit = 50,  design_speed = 60,  max_grade = 0.08 },
      { id = "municipal",  name = "Municipal road", owner = "municipality", speed_limit = 90,  heavy_speed_limit = 80, design_speed = 70,  max_grade = 0.08 },
      { id = "national",   name = "National road",  owner = "state",        speed_limit = 90,  heavy_speed_limit = 80, design_speed = 90,  max_grade = 0.07 },
      { id = "expressway", name = "Expressway",     owner = "state",        speed_limit = 100, heavy_speed_limit = 80, design_speed = 100, max_grade = 0.05 },
      { id = "motorway",   name = "Motorway",       owner = "state",        speed_limit = 120, heavy_speed_limit = 90, design_speed = 120, max_grade = 0.04, min_clearance = 5.0 },
    },
  },
}
