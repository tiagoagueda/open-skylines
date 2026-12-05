-- France: local government of a commune as French law has it (2026),
-- simplified only where the game does not model the thing yet. It sets the
-- elections, what needs the conseil municipal, the local taxes, the debt
-- rule, the PLU zones, costs, who runs which service and network, the road
-- code, and the government hierarchy (governance/france.lua). Money matters
-- the ruleset leaves to the economy (DGF, grants, bank terms, SMIC) are in
-- economy/fiscal.lua in this package.
--
--   Code électoral, L252 to L262   municipal elections (list vote, majority bonus)
--   CGCT L2121-2                   size of the conseil municipal
--   CGCT L2121-29, L2122-22        what the council decides, what it may delegate to the maire
--   CGCT LO1112-1                  local referendum
--   CGCT L1612-2, L1612-4          budget by 15 April; the "règle d'or" (balanced budget, loans only for investment)
--   Code général des impôts 1639 A  the council votes the local tax rates each year
--   CGI 1636 B septies             rate caps: 2.5 times the national average
--   Code de l'urbanisme R151-17 to R151-25   PLU zones U, AU, A and N
--   Code de la route R413-2 to R413-8, R415-5, R415-10, R234-1   speed limits, priorities, alcohol
--   SETRA ARP (1994), ICTAAL (2000)  road design: radii and grades
--
-- Units: rates are fractions, money in euros. Format: docs/RULESETS.md.

-- Seats of the conseil municipal by population (CGCT L2121-2). The game
-- passes the number of electors; a commune has about 4 electors for every
-- 5 residents, so the table is read at electors / 0.8.
local SEATS_BY_POPULATION = {
  { 100, 7 }, { 500, 11 }, { 1500, 15 }, { 2500, 19 }, { 3500, 23 }, { 5000, 27 },
  { 10000, 29 }, { 20000, 33 }, { 30000, 35 }, { 40000, 39 }, { 50000, 43 },
  { 60000, 45 }, { 80000, 49 }, { 100000, 53 }, { 150000, 55 }, { 200000, 59 },
  { 250000, 61 }, { 300000, 65 },
}

local function council_seats(electors, commune)
  if commune == "Paris" then return 163 end
  if commune == "Marseille" then return 111 end
  if commune == "Lyon" then return 73 end
  local population = electors / 0.8
  for _, row in ipairs(SEATS_BY_POPULATION) do
    if population < row[1] then return row[2] end
  end
  return 69
end

return {
  id = "france",
  name = "France",
  country = "FR",
  -- The euro, which the game's prices are in (docs/RULESETS.md "Currency"): shown after the amount.
  currency = { code = "EUR", symbol = "€", format = "{amount} {symbol}" },
  description = "French communes: a conseil municipal elected every six years that elects the maire and the adjoints, " ..
    "taxe foncière set locally, intercommunal transport, and the préfet checking decisions for the État.",

  -- The hierarchy: maire, adjoints with délégations, intercommunalité,
  -- département, région, État (governance/france.lua in this package).
  governance = "france",

  -- Elections ------------------------------------------------------------
  -- Municipales every six years (last held 15 and 22 March 2026), on
  -- Sundays in March. Since 2026 every commune votes for lists (loi
  -- 2025-444 brought communes under 1 000 inhabitants into the list vote).
  -- The prime majoritaire (L262): the list in first place takes half the
  -- seats, rounded up when there are more than four; the rest go by the
  -- highest average (D'Hondt) to every list with 5 % of the votes cast, the
  -- winner included. In France the bonus needs an absolute majority in the
  -- first round or the most votes in the second; the game holds one round,
  -- so the list in first place always takes it. (Paris, Lyon and Marseille
  -- have had a 25 % bonus since the 2025 PLM reform; not modelled.)
  elections = {
    term_years = 6,
    cycle_year = 2026,
    window = { from = { month = 3, day = 8 }, to = { month = 3, day = 31 } },
    weekday = "sunday",
    -- The council elects the maire from its members: the head of the winning list.
    mayor_from = "conseil_municipal",
    bodies = {
      -- A tie for the last seat goes to the list with more votes (L262).
      -- Lists level in first place for the bonus are settled by the game's
      -- seeded draw (the law: the oldest average age, which the game does not know).
      { id = "conseil_municipal", name = "Conseil municipal", method = "dhondt", tie_break = "more_votes",
        threshold = 0.05, majority_bonus = 0.5,
        seats = council_seats },
    },
  },

  -- What needs a vote -------------------------------------------------------
  approvals = {
    budget               = { by = "conseil_municipal" },
    tax_rate             = { by = "conseil_municipal" },
    fees                 = { by = "conseil_municipal" },
    loan                 = { by = "conseil_municipal" },
    land_use_plan_change = { by = "conseil_municipal", consultation_days = 30, state_opinion = true },   -- enquête publique; the préfet's opinion
    expropriation        = { by = "state" },                                                            -- declared by the préfet
    contested_project    = { by = "conseil_municipal", consultation_days = 30, referendum_allowed = true },
    -- The council usually delegates contracts to the maire up to a ceiling
    -- it sets; 216 000 € before VAT is the EU threshold for local
    -- authorities' supplies and services in 2026-2027 (221 000 € in
    -- 2024-2025; Commission delegated regulation of 22 October 2025, checked
    -- 28 November 2026, issue #588).
    works = { { up_to = 216000, by = "mayor" }, { by = "conseil_municipal" } },
    service_level        = { by = "mayor" },
    transit_line         = { by = "mayor" },
    sell_land            = { by = "conseil_municipal" },
    concession           = { by = "conseil_municipal" },
    annexation           = { by = "state" },
    merger               = { by = "conseil_municipal", majority = "two_thirds" },                       -- commune nouvelle: the préfet then decrees it
    heritage_demolition  = { by = "state" },                                                            -- architecte des Bâtiments de France
    bankruptcy           = { by = "state" },                                                            -- the préfet, on the chambre régionale des comptes' advice, takes the budget under tutelle
    policy               = { by = "mayor" },                                                            -- traffic and parking orders are the maire's police powers (CGCT L2213-1 to L2213-6)
    environmental_permit = { by = "state", consultation_days = 30 },                                    -- carrières (ICPE): the préfet's authorisation after an enquête publique
    agreement            = { by = "conseil_municipal" },                                                -- conventions and ententes between communes (CGCT L5221-1): each council deliberates
    -- The government hierarchy's own decisions (governance/france.lua):
    -- the council elects adjoints and votes on keeping one whose
    -- délégation the maire withdrew.
    office_appointment   = { by = "conseil_municipal" },
    office_dismissal     = { by = "conseil_municipal" },
  },

  -- Contested projects (issue #315, docs/RULESETS.md): installations classées
  -- under authorisation, with an enquête publique (code de l'environnement,
  -- L. 181-1 and L. 123-2): landfills, incinerators, thermal and nuclear
  -- power stations and large waste water treatment plants.
  contested_projects = {
    "service:garbage.landfill",
    "utility:power.coal",
    "utility:power.gas_ccgt",
    "utility:power.nuclear",
    "utility:power.waste_to_energy",
    "utility:sewage.treatment_large",
  },

  -- Taxes ------------------------------------------------------------------
  -- The commune votes the taxe foncière rates (since 2021 it also takes the
  -- département's share) and, unless its intercommunalité levies it, the
  -- CFE on business premises. The taxe d'habitation now falls only on
  -- second homes, which the game does not tell apart. The rates here apply
  -- to the game's assessed value, not the French "valeur locative", so they
  -- are scaled to give a typical bill: the default is about the national
  -- average and the ceiling is 2.5 times it (CGI 1636 B septies).
  -- The ids carry the game's property scopes: "business" taxes only
  -- business premises, "rural" only farmland, "transfer" is left to the
  -- housing market.
  taxes = {
    { id = "tfpb", name = "Taxe foncière, built property", base = "assessed_value",
      default_rate = 0.0045, min_rate = 0, max_rate = 0.0112 },
    { id = "tfpnb_rural", name = "Taxe foncière, land", base = "assessed_value",
      default_rate = 0.002, min_rate = 0, max_rate = 0.005 },
    { id = "cfe_business", name = "Cotisation foncière des entreprises", base = "assessed_value",
      default_rate = 0.003, min_rate = 0, max_rate = 0.0075 },
    -- TEOM: the waste collection tax, on the taxe foncière base. It may
    -- only pay for the service (CGI 1520), so it stays small.
    { id = "teom", name = "Taxe d'enlèvement des ordures ménagères", base = "assessed_value",
      default_rate = 0.001, min_rate = 0, max_rate = 0.002 },
    -- The commune's share of the transfer taxes: the taxe additionnelle of
    -- 1.2 % (CGI 1584); the département takes its own 4.5 to 5 % besides.
    { id = "dmto_transfer", name = "Droits de mutation", base = "sale_price", period = "transaction",
      set_by = "state", default_rate = 0.012, municipal_share = 1 },
    { id = "is", name = "Impôt sur les sociétés", base = "taxable_profit",
      set_by = "state", default_rate = 0.25 },
    { id = "tva", name = "TVA", base = "sale_price", period = "transaction",
      set_by = "state", default_rate = 0.20 },
    -- Taxe de séjour, decided by the conseil municipal: for lodging without a
    -- classification, 1 to 5 % of the price a person a night (CGCT
    -- L2333-30); classified hotels pay a flat rate by category instead,
    -- which the game takes as the same share of the room price.
    { id = "taxe_sejour", name = "Taxe de séjour", base = "room_price", period = "transaction",
      default_rate = 0.03, min_rate = 0, max_rate = 0.05 },
  },

  -- Debt -------------------------------------------------------------------
  -- French law sets no debt ceiling. The règle d'or (CGCT L1612-4) instead:
  -- the operating budget must balance, loans may pay only for investment,
  -- and repayments must come from the commune's own resources. The State
  -- watches the capacité de désendettement (debt over gross savings): 12
  -- years is the alert line for communes (loi 2018-32, art. 29). With gross
  -- savings at about 15 % of revenue, that is 1.8 times a year's revenue.
  -- (The game does not yet split operating and investment spending, so the
  -- règle d'or itself is not enforced.)
  debt = { revenue_multiple = 1.8, years = 3 },

  -- Land-use plan (PLU) zones ---------------------------------------------
  -- The four kinds of zone of a plan local d'urbanisme (Code de
  -- l'urbanisme, R151-17 to R151-25): U (urban), AU (to be urbanised: 1AU
  -- open now, 2AU only after the plan changes), A (farmland) and N (natural
  -- and forest). Each commune writes its own règlement; the heights,
  -- coverage (emprise au sol) and setbacks here are typical. The loi ALUR
  -- (2014) abolished the COS, so max_floor_area_ratio is what the other
  -- rules allow, not a rule of its own. Parking: at most one space per
  -- social home, half near good public transport (L151-34, L151-35).
  land_use_classes = {
    { id = "ua",   name = "Zone UA, centre ancien",          group = "mixed",        max_height_m = 18,  max_floor_area_ratio = 3.0, max_site_coverage = 0.8, other_use_share = 0.5,  front_setback_m = 0,  parking_per_100m2 = 0.5 },
    { id = "ub",   name = "Zone UB, extension dense",        group = "residential",  max_height_m = 15,  max_floor_area_ratio = 1.8, max_site_coverage = 0.6, other_use_share = 0.3,  front_setback_m = 3,  parking_per_100m2 = 1 },
    { id = "uc",   name = "Zone UC, pavillonnaire",          group = "residential",  max_height_m = 9,   max_floor_area_ratio = 0.5, max_site_coverage = 0.4, other_use_share = 0.1,  front_setback_m = 5,  parking_per_100m2 = 1.5 },
    { id = "uxc",  name = "Zone UXc, commerce",              group = "commercial",   max_height_m = 15,  max_floor_area_ratio = 1.0, max_site_coverage = 0.6, other_use_share = 0.2,  front_setback_m = 5,  parking_per_100m2 = 2 },
    { id = "ux",   name = "Zone UX, activités économiques",  group = "industrial",   max_height_m = 15,  max_floor_area_ratio = 1.0, max_site_coverage = 0.6, max_pollution_class = 2, other_use_share = 0.2, front_setback_m = 10, parking_per_100m2 = 1 },
    { id = "ui",   name = "Zone UI, industrie",              group = "industrial",   max_height_m = 30,  max_floor_area_ratio = 0.8, max_site_coverage = 0.6, max_pollution_class = 3, front_setback_m = 15, parking_per_100m2 = 0.5 },
    { id = "1au",  name = "Zone 1AU, à urbaniser",           group = "residential",  max_height_m = 12,  max_floor_area_ratio = 0.8, max_site_coverage = 0.5, other_use_share = 0.2,  front_setback_m = 5,  parking_per_100m2 = 1 },
    { id = "1aux", name = "Zone 1AUx, activités à urbaniser", group = "industrial",  max_height_m = 15,  max_floor_area_ratio = 0.8, max_site_coverage = 0.5, max_pollution_class = 2, other_use_share = 0.2, front_setback_m = 10, parking_per_100m2 = 1 },
    -- 2AU: kept for later growth; farmed until the plan opens it.
    { id = "2au",  name = "Zone 2AU, urbanisation future",   group = "agricultural", max_height_m = 9,   max_floor_area_ratio = 0.01 },
    { id = "a",    name = "Zone A, agricole",                group = "agricultural", max_height_m = 12,  max_floor_area_ratio = 0.03, max_pollution_class = 1 },
    { id = "n",    name = "Zone N, naturelle et forestière", group = "natural" },
    { id = "np",   name = "Zone N protégée (Natura 2000, espaces boisés classés)", group = "protected" },
  },

  -- Building -----------------------------------------------------------------
  -- The permis de construire comes first (issue #323): the mairie has two
  -- months to examine a house and three for anything else (Code de
  -- l'urbanisme, R423-23), counted here as up to 150 m² of floor. The
  -- application pays the taxe d'aménagement, the commune's share of it:
  -- the 2026 flat value of 892 € a m² outside Île-de-France (1 011 € in
  -- it; 930 € in 2025; service-public.gouv.fr, checked 28 November 2026,
  -- issue #588) at a typical communal rate of 2.5 %. The works then take
  -- the default rates, less the permit the default base includes.
  construction = { base_days = 60 },
  building_permits = {
    days = { { up_to_m2 = 150, days = 60 }, { days = 90 } },
    fee_per_m2 = 22, min_fee = 0,
  },

  -- Costs (euros, 2025, before VAT) ----------------------------------------
  -- Typical French prices: Cerema and IDRRIM ratios for roads and networks,
  -- CETU for tunnel equipment, FNCCR and ADEME for networks and heating.
  -- Left out: the game's European defaults (docs/RULESETS.md).
  road_costs = {
    classes = {
      { class = "local", structure = 55, wear = 1.0 },
      { class = "collector", structure = 65, wear = 1.2 },
      { class = "arterial", structure = 80, wear = 1.4 },
      { class = "rural", structure = 45, wear = 1.0 },        -- voies communales and routes départementales
      { class = "trunk", structure = 90, wear = 1.6 },
      { class = "motorway", structure = 120, wear = 2.0 },    -- autoroutes: thicker pavement, heavy traffic
    },
    surfaces = {
      asphalt = { cost = 40, upkeep = 1.2 },   -- enrobé (BBSG), laid and its yearly share of resurfacing
      setts = { cost = 150, upkeep = 1.0 },    -- pavés de granit, the centres anciens
      pavers = { cost = 70, upkeep = 1.0 },
    },
    lines = { water = 400, gas = 250, fibre = 60, telephone = 60, cable_tv = 60,
              low_voltage = 160, medium_voltage = 250, sewer = 1000, storm = 800, heating = 2000 },   -- per metre, trench included
    -- French tram lines cost 25 to 35 M€ a km all in; track and wires are the part priced here.
    tram_track = 1800, tram_wire = 700,
    chargers = { ac7 = 2500, ac22 = 6000, dc50 = 35000, dc150 = 80000 },   -- before Advenir grants
  },

  -- Tunnels: France follows the EU directive and the circulaire 2000-63
  -- (CETU). Speeds inside are usually 70 to 90 km/h (Mont-Blanc and
  -- Fréjus 70).
  tunnels = {
    emergency_exit_spacing = 400,         -- circulaire 2000-63: at most every 400 m outside towns
    fit_out_per_metre = 5000,
    portal = 3000000,
    upkeep_per_metre = 200,
    one_way_speed_limit = 90, two_way_speed_limit = 70,
  },

  -- Car parks, depots and stops (running costs a year). Shelters are often
  -- provided free by advertising contracts; this is the price when bought.
  transport_facilities = {
    surface_parking = { cost_per_space = 3000, upkeep_per_space = 100 },
    parking_garage = { cost_per_space = 20000, upkeep_per_space = 450 },
    underground_parking = { cost_per_space = 32000, deeper_level_premium = 0.15, upkeep_per_space = 650 },
    bus_depot = { cost_per_bay = 250000, upkeep_per_bay = 6500 },
    tram_depot = { cost_per_bay = 1600000, upkeep_per_bay = 26000 },
    bus_stop = { cost = 2500, upkeep = 150 },
    bus_shelter = { cost = 10000, upkeep = 600 },
    bus_layby = { cost = 50000, upkeep = 900 },          -- a shelter, the kerb built out round a lay-by
    bus_interchange = { cost = 650000, upkeep = 16000 },  -- three off-street bays under one canopy
    parking_fee_per_hour = 2.00,          -- town-centre car parks
    street_parking_fee_per_hour = 1.50,   -- stationnement payant, a municipal charge since 2018 (FPS)
    charging_fee_per_kwh = 0.40,
    fast_charging_fee_per_kwh = 0.55,
    ev_share = 0.04,                      -- electric cars in the fleet, 2025
    home_charger_share = 0.60,
    work_charger_share = 0.25,
  },

  -- Services and networks -----------------------------------------------------
  -- A service category takes the owner of the entry with its id: the state's
  -- (and private ones) are built and run only in god mode (state.services);
  -- the rest need services.build and services.level (docs/GOVERNANCE.md).
  services = {
    police = { owner = "state", municipal_option = true },   -- Police nationale and gendarmerie; a police municipale is optional
    fire = "intermunicipal",                                  -- SDIS, run by the département
    health = "state",
    hospitals = "state",                                      -- établissements publics de santé under the ARS; SAMU
    education_primary = "shared",                             -- écoles: buildings by the commune, teachers by the État
    education_secondary = "intermunicipal",                   -- collèges (département) and lycées (région)
    higher_education = "state",
    garbage = "intermunicipal",                               -- an EPCI competence
    parks = "municipality",
    deathcare = "municipality",
    civil_protection = "municipality",                        -- the maire's police powers
    social_housing = "shared",
    post = "private",
    courts = "state",
    prisons = "state",
  },

  networks = {
    power = { transmission = "state", high = "state", medium = "private", low = "private" },   -- RTE; distribution conceded to Enedis
    gas = { transmission = "state", distribution = "private" },
    water = { bulk = "intermunicipal", distribution = "intermunicipal" },
    sewage = { treatment = "intermunicipal", collection = "intermunicipal" },
    waste = { treatment = "intermunicipal", collection = "intermunicipal" },
    -- Exchanges and the backbone are the operators' (Orange and the rest); the
    -- public fibre networks (réseaux d'initiative publique) are built by groups
    -- of communes and départements; masts and transmitters are the operators'
    -- and broadcasters' (TDF).
    telecom = { backbone = "private", access = "intermunicipal", radio = "private" },
    rail = { heavy = "state", metro = "intermunicipal", light_rail = "intermunicipal", tram = "intermunicipal" },
    -- The intercommunalité is usually the transport authority (AOM).
    transit = { authority = "intermunicipal", integrated_fares = "intermunicipal", bus = "intermunicipal" },
    parking = { off_street = "municipality", street = "municipality" },
  },

  -- Earthquakes (issue #346): metropolitan France's moderate zone (zone 3,
  -- 1.1 m/s² on rock under the 2010 zoning), quakes up to about 6.5 (as at
  -- Lambesc in 1909), and the codes: PS 69, PS 92, Eurocode 8 since 2011.
  earthquakes = {
    reference_pga = 0.11, max_magnitude = 6.5,
    codes = {
      { from = 1969, code = "low" },
      { from = 1993, code = "moderate" },
      { from = 2011, code = "high" },
    },
  },

  -- Public holidays: the eleven fêtes légales of the Code du travail, art.
  -- L3133-1, as service-public.gouv.fr lists them (F2405). The two extra
  -- ones of Alsace-Moselle (art. L3134-13) are kept only when
  -- holiday_regions names it; the overseas departments' are left out.
  public_holidays = {
    { name = "New Year's Day", date = "01-01" },
    { name = "Easter Monday", easter = 1 },
    { name = "Labour Day", date = "05-01" },
    { name = "Victory in Europe Day", date = "05-08" },
    { name = "Ascension Day", easter = 39 },
    { name = "Whit Monday", easter = 50 },
    { name = "Bastille Day", date = "07-14", festival = true },
    { name = "Assumption Day", date = "08-15" },
    { name = "All Saints' Day", date = "11-01" },
    { name = "Armistice Day", date = "11-11" },
    { name = "Christmas Day", date = "12-25" },
    { name = "Good Friday", easter = -2, region = "Alsace-Moselle" },
    { name = "Saint Stephen's Day", date = "12-26", region = "Alsace-Moselle" },
  },
  -- holiday_regions = { "Alsace-Moselle" },

  -- School calendar (zone C, 2025/26 as the model): Toussaint, Christmas,
  -- winter and spring holidays, and summer from early July. Crèches close
  -- for three weeks in August and on Christmas and New Year's Day.
  school_calendar = {
    holidays = {
      { from = "10-18", to = "11-02" },
      { from = "12-20", to = "01-04" },
      { from = "02-21", to = "03-08" },
      { from = "04-18", to = "05-03" },
      { from = "07-04", to = "08-31" },
    },
    day_care_closed = {
      { from = "08-01", to = "08-21" },
      { from = "12-25", to = "12-25" },
      { from = "01-01", to = "01-01" },
    },
  },

  -- Road code ---------------------------------------------------------------
  traffic = {
    -- SNCF main lines run on the left (Alsace-Moselle, on the right, is the
    -- exception); metros and trams on the right.
    sides = { road = "right", heavy_rail = "left", light_rail = "right", tram = "right", metro = "right" },
    junction_priority = "right",            -- priorité à droite, R415-5
    roundabout_priority = "circulating",    -- carrefour à sens giratoire: entering traffic gives way, R415-10
    turn_on_red = "where_signed",           -- only at a flashing amber arrow
    pedestrian_priority_at_crossings = true,   -- R415-11
    min_driving_age = 17,                   -- permis B at 17 since 1 January 2024
    blood_alcohol_limit = 0.5,              -- R234-1
    novice_blood_alcohol_limit = 0.2,       -- permis probatoire (three years) and bus drivers
    -- Tightest curve per design speed: ARP (R60 120 m, R80 240 m, T100
    -- 425 m) and ICTAAL (L1 665 m); below 60 km/h as the game's defaults.
    min_curve_radius = { [30] = 25, [40] = 55, [50] = 85, [60] = 120, [80] = 240, [100] = 425, [130] = 665 },
    -- Speed limits from R413-2 and R413-3 (cars) and R413-8 (heavy goods
    -- vehicles over 3.5 t); 80 km/h on two-way roads outside towns since
    -- 2018, though a département may set 90 on its roads (loi LOM, 2019).
    -- Routes départementales are the département's: "state" here, a level
    -- the player lobbies. Bridges over the main roads leave 4.75 m.
    road_classes = {
      { id = "zone_rencontre", name = "Zone de rencontre", owner = "municipality", urban = true, speed_limit = 20, design_speed = 20, max_grade = 0.12, min_curve_radius = 15 },
      { id = "zone_30",   name = "Zone 30",                 owner = "municipality", urban = true, speed_limit = 30, design_speed = 30, max_grade = 0.12 },
      { id = "rue",       name = "Rue",                     owner = "municipality", urban = true, game_class = "local", speed_limit = 50, design_speed = 40, max_grade = 0.12 },
      { id = "boulevard", name = "Boulevard",               owner = "municipality", urban = true, game_class = "arterial", speed_limit = 50, design_speed = 60, max_grade = 0.08 },
      { id = "vc",        name = "Voie communale",          owner = "municipality", game_class = "rural", speed_limit = 80, heavy_speed_limit = 80, design_speed = 60, max_grade = 0.07 },
      { id = "rd",        name = "Route départementale",    owner = "state", game_class = "trunk", speed_limit = 80, heavy_speed_limit = 80, design_speed = 80, max_grade = 0.06, min_clearance = 4.75 },
      { id = "voie_express", name = "Route express (2x2 voies)", owner = "state", speed_limit = 110, heavy_speed_limit = 80, design_speed = 110, max_grade = 0.06, min_curve_radius = 400, min_clearance = 4.75 },
      { id = "autoroute", name = "Autoroute",               owner = "state", game_class = "motorway", speed_limit = 130, heavy_speed_limit = 90, design_speed = 130, max_grade = 0.05, min_clearance = 4.75,
        lorry_offside_ban_from = 3 },   -- R412-25: over 3.5 t, not in the leftmost lane with three or more each way
    },
  },

  -- The budget and the tax rates must be voted by 15 April (CGCT L1612-2,
  -- CGI 1639 A); remind the player in March.
  on_new_month = function(date)
    if date.month == 3 then
      game.command("post_notification", {
        importance = "notable", area = "finance", source = "rules",
        title = "Vote the budget by 15 April",
        body = "The conseil municipal must adopt this year's budget and vote the taxe foncière and CFE rates before 15 April.",
      })
    end
  end,
}
