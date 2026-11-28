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

  -- The hierarchy: a mayor and a team of department heads (the co-op
  -- roles). See governance/generic.lua in this package.
  governance = "generic",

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
    bankruptcy           = { by = "assembly" },
    policy               = { by = "assembly" },                       -- speed limits, permits, bans, low-traffic neighbourhoods (docs/POLITICS.md "Policies")
    -- Opening a quarry, clay pit, mine, oil and gas field or geothermal wells (issue #136).
    environmental_permit = { by = "assembly", consultation_days = 30 },
    -- Agreements with neighbouring municipalities and the region (issue #336),
    -- by what they are worth over their term.
    agreement            = { { up_to = 1000000, by = "mayor" }, { by = "assembly" } },
  },

  -- Contested projects (issue #315): building one of these goes through
  -- the contested_project approval above (consultation, the assembly or a
  -- local referendum, then perhaps a court) and is built once approved.
  -- "service:<service type>" or "utility:<facility type>"; a trailing *
  -- matches every name it starts ("utility:power.gas_*"). Leave it out for
  -- the game's list (this one); {} for none.
  contested_projects = {
    "service:garbage.landfill",
    "utility:power.coal",
    "utility:power.nuclear",
    "utility:power.waste_to_energy",
    "utility:sewage.treatment_large",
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
    -- Paid by hotel guests on top of the room price each night (as Berlin's
    -- city tax or Amsterdam's toeristenbelasting).
    { id = "tourist", name = "Tourist tax", base = "room_price", period = "transaction",
      default_rate = 0.03, min_rate = 0, max_rate = 0.125 },
    { id = "property_transfer", name = "Property transfer tax", base = "sale_price", period = "transaction",
      default_rate = 0.02, min_rate = 0, max_rate = 0.08 },
  },

  -- Debt may reach twice the average yearly revenue of the last three years.
  debt = { revenue_multiple = 2.0, years = 3 },

  -- Zone types of the land-use plan. Groups: residential, commercial,
  -- industrial, mixed, agricultural, natural, protected.
  --
  -- Each zone carries real planning rules (in the spirit of a French PLU):
  --   plan               land-use plan classes it may be painted on (default: its group's)
  --   max_height_m       ground to the top of the roof
  --   max_floor_area_ratio  floor area above ground per plot area
  --   max_site_coverage  share of the plot the building may cover
  --   setbacks_m         gaps to the street (front), the neighbours (side) and the back
  --   plot_m             sizes of generated plots along the street
  --   uses               shares of floor area per use: housing, shops, offices,
  --                      industry, farming. A number is a maximum; { min, max } both.
  --                      Zones are not exclusive: homes may have shops below.
  --   main_use           the use the zone is for (default: the one with the largest maximum)
  --   icon, colour       Lucide pictogram name and map colour for the zoning tool
  --   parking            spaces required per home and per 100 m2 of each use
  -- Short forms other rulesets use: front_setback_m, other_use_share (share
  -- the other uses may take) and parking_per_100m2 (spaces per 100 m2 of any use).
  land_use_classes = {
    { id = "residential_low", name = "Houses", group = "residential", icon = "house", colour = "#9be07a",
      other_use_share = 0.05, front_setback_m = 5, parking_per_100m2 = 1,  -- short summary for systems that read only these
      max_height_m = 10, max_floor_area_ratio = 0.6, max_site_coverage = 0.4,
      setbacks_m = { front = 5, side = 3, rear = 6 },
      plot_m = { min_frontage = 12, max_frontage = 20, min_depth = 25, max_depth = 40 },
      main_use = "housing",
      uses = { housing = { min = 0.85, max = 1 }, shops = 0.15, offices = 0.1 },
      parking = { per_home = 1.5, per_100m2_shops = 2, per_100m2_offices = 1.5 } },

    { id = "residential_medium", name = "Terraces and low flats", group = "residential", icon = "building", colour = "#5cbf4a",
      other_use_share = 0.1, front_setback_m = 3, parking_per_100m2 = 0.8,  -- short summary for systems that read only these
      max_height_m = 20, max_floor_area_ratio = 1.5, max_site_coverage = 0.6,
      setbacks_m = { front = 3, side = 0, rear = 5 },
      plot_m = { min_frontage = 8, max_frontage = 16, min_depth = 20, max_depth = 35 },
      main_use = "housing",
      uses = { housing = { min = 0.7, max = 1 }, shops = 0.3, offices = 0.15 },
      parking = { per_home = 1, per_100m2_shops = 2, per_100m2_offices = 1.5 } },

    { id = "residential_high", name = "Apartment blocks", group = "residential", icon = "building-2", colour = "#2f8f2a",
      other_use_share = 0.15, front_setback_m = 3, parking_per_100m2 = 0.8,  -- short summary for systems that read only these
      max_height_m = 60, max_floor_area_ratio = 3.0, max_site_coverage = 0.5,
      setbacks_m = { front = 3, side = 5, rear = 8 },
      plot_m = { min_frontage = 25, max_frontage = 50, min_depth = 30, max_depth = 50 },
      main_use = "housing",
      uses = { housing = { min = 0.7, max = 1 }, shops = 0.3, offices = 0.2 },
      parking = { per_home = 1.2, per_100m2_shops = 2, per_100m2_offices = 1.5 } },

    { id = "mixed_centre", name = "Town centre", group = "mixed", icon = "blocks", colour = "#c878d2", plan = { "residential", "commercial" },
      other_use_share = 0.5, parking_per_100m2 = 0.3,  -- short summary for systems that read only these
      max_height_m = 35, max_floor_area_ratio = 3.0, max_site_coverage = 0.8,
      setbacks_m = { front = 0, side = 0, rear = 4 },
      plot_m = { min_frontage = 8, max_frontage = 20, min_depth = 15, max_depth = 35 },
      main_use = "housing",
      uses = { housing = 0.9, shops = 0.6, offices = 0.6 },
      parking = { per_home = 0.5, per_100m2_shops = 1, per_100m2_offices = 1 } },

    { id = "commercial", name = "Shops and offices", group = "commercial", icon = "store", colour = "#5082e6",
      other_use_share = 0.2, front_setback_m = 3, parking_per_100m2 = 2,  -- short summary for systems that read only these
      max_height_m = 25, max_floor_area_ratio = 2.0, max_site_coverage = 0.7,
      setbacks_m = { front = 3, side = 0, rear = 3 },
      plot_m = { min_frontage = 15, max_frontage = 40, min_depth = 25, max_depth = 50 },
      main_use = "shops",
      uses = { shops = 1, offices = 1, housing = 0.2 },
      parking = { per_home = 1, per_100m2_shops = 3, per_100m2_offices = 2 } },

    { id = "industrial_light", name = "Light industry", group = "industrial", icon = "warehouse", colour = "#e6c83c",
      other_use_share = 0.1, front_setback_m = 10, parking_per_100m2 = 1,  -- short summary for systems that read only these
      max_height_m = 20, max_floor_area_ratio = 1.0, max_site_coverage = 0.6, max_pollution_class = 1,
      setbacks_m = { front = 10, side = 5, rear = 5 },
      plot_m = { min_frontage = 30, max_frontage = 60, min_depth = 40, max_depth = 80 },
      main_use = "industry",
      uses = { industry = { min = 0.6, max = 1 }, offices = 0.3, shops = 0.1 },
      parking = { per_100m2_industry = 0.5, per_100m2_offices = 1.5, per_100m2_shops = 2 } },

    { id = "industrial_heavy", name = "Heavy industry", group = "industrial", icon = "factory", colour = "#c8742a",
      front_setback_m = 15, parking_per_100m2 = 0.5,  -- short summary for systems that read only these
      max_height_m = 45, max_floor_area_ratio = 0.8, max_site_coverage = 0.6, max_pollution_class = 3,
      setbacks_m = { front = 15, side = 10, rear = 10 },
      plot_m = { min_frontage = 50, max_frontage = 120, min_depth = 60, max_depth = 150 },
      main_use = "industry",
      uses = { industry = { min = 0.9, max = 1 }, offices = 0.1 },
      parking = { per_100m2_industry = 0.3, per_100m2_offices = 1.5 } },

    { id = "agricultural", name = "Farmland", group = "agricultural", icon = "tractor", colour = "#cdbe78",
      max_height_m = 10, max_floor_area_ratio = 0.05, max_site_coverage = 0.05, max_pollution_class = 1,  -- livestock farms (issue #432)
      setbacks_m = { front = 10, side = 10, rear = 10 },
      plot_m = { min_frontage = 40, max_frontage = 100, min_depth = 80, max_depth = 200 },
      main_use = "farming",
      uses = { farming = { min = 0.6, max = 1 }, housing = 0.4 },
      parking = { per_home = 2 } },

    { id = "natural",   name = "Natural area",   group = "natural",   icon = "trees" },
    { id = "protected", name = "Nature reserve", group = "protected", icon = "leaf" },
  },

  -- How long building takes: the building permit first (building_permits
  -- below), then site and foundations, each basement level, each floor, and
  -- the fit-out per 100 m2. A house takes about 7 months with its permit, a
  -- six-storey block a little over a year, a tower two to three years.
  -- Demolition likewise: set-up and strip-out, each storey taken down, each
  -- basement broken out, and carting away per 100 m2. A house takes two to
  -- three weeks, a six-storey block about two months, a tower half a year.
  construction = { base_days = 60, days_per_basement_level = 25, days_per_floor = 30, days_per_100m2 = 1,
                   demolition_base_days = 7, demolition_days_per_floor = 4,
                   demolition_days_per_basement_level = 6, demolition_days_per_100m2 = 0.3 },

  -- Building permits: a private site waits this long for its permit before
  -- work starts (bigger buildings take longer to examine), and the
  -- application pays the municipality a fee per m2 of floor, basements
  -- included (euros).
  building_permits = {
    days = { { up_to_m2 = 500, days = 45 }, { up_to_m2 = 5000, days = 75 }, { days = 120 } },
    fee_per_m2 = 4, min_fee = 100,
  },

  -- Who runs what ------------------------------------------------------------
  -- Every city service is the municipality's. Courts and prisons stay with
  -- the state: the player is never central government.
  -- A service category takes the owner of the entry with its id: the state's
  -- (and private ones) are built and run only in god mode (state.services);
  -- the rest need services.build and services.level (docs/GOVERNANCE.md).
  services = {
    police = "municipality", fire = "municipality", health = "municipality", hospitals = "municipality",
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
    -- Gas arrives from the national grid at city gate stations; the mains in
    -- the streets, the fibre ducts and district heating are the municipality's.
    gas = { transmission = "state", distribution = "municipality" },
    -- Masts and transmitters are the operators' and broadcasters': the
    -- player asks for one where it is wanted, as for a grid connection.
    telecom = { backbone = "state", access = "municipality", radio = "private" },
    heating = { production = "municipality", distribution = "municipality" },
    rail = { heavy = "state", commuter = "state", high_speed = "state", metro = "municipality", light_rail = "municipality", tram = "municipality" },
    transit = { authority = "municipality", bus = "municipality" },
    parking = { off_street = "municipality", street = "municipality" },
  },

  -- Railways: gauges presets come in, and per kind (light_rail, metro,
  -- commuter, heavy, high_speed) the gauge it is built to and the power
  -- systems offered, the first being the kind's own. Every network differs,
  -- so each system is a preset. Left out: the game's European defaults
  -- (docs/RULESETS.md lists every field: speeds, spacing, grades, curves,
  -- clearances, costs).
  -- When each telecommunications technology comes into service and, with
  -- <key>_until, is switched off. These are the game's European defaults;
  -- a technology left out keeps its default.
  telecom = {
    telephone = 1880, dial_up = 1991, adsl = 1999, adsl2 = 2004, vdsl = 2008, fibre = 2007,
    analog_tv = 1936, analog_tv_until = 2012, dvb_t = 2009, iptv = 2006,
    gsm = 1991, gsm_until = 2030, umts = 2001, umts_until = 2025, lte = 2009, nr = 2019,   -- 2G and 3G switched off
    cable_tv = 1980, docsis = 1998,
    satellite_tv = 1989, satellite_broadband = 2011, leo_broadband = 2021,   -- Astra, KA-SAT, low-orbit constellations
  },

  rail = {
    gauges = { metre = 1000, cape = 1067, standard = 1435, iberian = 1668 },   -- metre and cape gauge (Japan's 1067 mm): narrow lines; light rail also 900 mm (Lisbon's trams)
    dual_gauge = { "iberian+standard" },   -- a third rail; costs 150 % more
    dual_gauge_premium = 1.5,
    third_rail_max_speed = 160,
    narrow_gauge_max_speed = 100, narrow_gauge_min_radius = 60,   -- metre gauge: slower, tighter curves
    light_rail = { gauge = "standard", overhead = { "750V DC", "1.5kV DC" } },
    metro = { gauge = "standard", other_gauges = { "iberian" }, third_rail = { "750V DC", "1.5kV DC" }, overhead = { "1.5kV DC", "750V DC" } },
    commuter = { gauge = "standard", overhead = { "25kV 50Hz", "15kV 16.7Hz", "3kV DC", "1.5kV DC" } },
    heavy = { gauge = "standard", overhead = { "25kV 50Hz", "15kV 16.7Hz", "3kV DC", "1.5kV DC" } },
    high_speed = { gauge = "standard", other_gauges = { "iberian" }, overhead = { "25kV 50Hz", "15kV 16.7Hz" } },
  },

  -- Tunnels (docs/TUNNELS.md): limits, safety equipment, fit-out prices in
  -- euros, power in kW, speeds in km/h. Defaults follow the EU road tunnel
  -- directive 2004/54/EC and the rail tunnel TSI; left out keeps the default.
  tunnels = {
    road_max_grade = 0.05,
    single_bore_two_way_max_length = 10000,   -- longer two-way roads need twin bores
    single_bore_max_lanes_each_way = 1,
    lighting_from = 100,
    mechanical_ventilation_from = 500, jet_fan_spacing = 120,
    ventilation_shaft_from = 4000, ventilation_shaft_spacing = 3000,
    emergency_exits_from = 500, emergency_exit_spacing = 500,
    emergency_station_spacing = 150,
    lay_by_from = 1500, lay_by_spacing = 1000,
    immersed_tube_cover = 1.5, subsea_rock_cover = 25,
    one_way_speed_limit = 100, two_way_speed_limit = 80,
  },

  -- Car parks, bus depots and stops: building and running costs in euros
  -- (running costs a year), and what a car pays an hour to park.
  transport_facilities = {
    surface_parking = { cost_per_space = 2500, upkeep_per_space = 100 },
    parking_garage = { cost_per_space = 20000, upkeep_per_space = 400 },
    underground_parking = { cost_per_space = 30000, deeper_level_premium = 0.15, upkeep_per_space = 600 },
    bus_depot = { cost_per_bay = 200000, upkeep_per_bay = 6000 },
    tram_depot = { cost_per_bay = 1500000, upkeep_per_bay = 25000 },   -- track, wires, substation and workshop share per tram
    bus_stop = { cost = 2000, upkeep = 150 },
    bus_shelter = { cost = 12000, upkeep = 600 },
    bus_layby = { cost = 45000, upkeep = 900 },          -- a shelter, the kerb built out round a lay-by
    bus_interchange = { cost = 600000, upkeep = 15000 },  -- three off-street bays under one canopy
    parking_fee_per_hour = 1.00,
    street_parking_fee_per_hour = 0,
    charging_fee_per_kwh = 0.35,        -- municipal kerb chargers, AC (7.4 and 22 kW)
    fast_charging_fee_per_kwh = 0.55,   -- DC (50 and 150 kW)
    ev_share = 0.10,                    -- private cars that are electric
    home_charger_share = 0.60,       -- electric cars with a wallbox at home
    work_charger_share = 0.25,       -- ... and a charger at work
  },

  -- Roads: what building, keeping and removing them costs, in euros. Left
  -- out: the game's European defaults (docs/RULESETS.md lists every field).
  -- Who owns each kind of road is the owner of its class in traffic.road_classes:
  -- only the owner builds, changes or removes it, and pays.
  road_costs = {
    demolition = { refund_days = 1, refund = 1.0, later_refund = 0, cost = 0.05 },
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
      { id = "local",      name = "Local street",   owner = "municipality", urban = true, game_class = "local", speed_limit = 50,  design_speed = 40,  max_grade = 0.12 },
      { id = "avenue",     name = "Avenue",         owner = "municipality", urban = true, game_class = "arterial", speed_limit = 50,  design_speed = 60,  max_grade = 0.08 },
      { id = "municipal",  name = "Municipal road", owner = "municipality", game_class = "rural", speed_limit = 90,  heavy_speed_limit = 80, design_speed = 70,  max_grade = 0.08 },
      { id = "national",   name = "National road",  owner = "state",        game_class = "trunk", speed_limit = 90,  heavy_speed_limit = 80, design_speed = 90,  max_grade = 0.07 },
      { id = "expressway", name = "Expressway",     owner = "state",        speed_limit = 100, heavy_speed_limit = 80, design_speed = 100, max_grade = 0.05 },
      { id = "motorway",   name = "Motorway",       owner = "state",        game_class = "motorway",        speed_limit = 120, heavy_speed_limit = 90, design_speed = 120, max_grade = 0.04, min_clearance = 5.0 },
    },
  },
}
