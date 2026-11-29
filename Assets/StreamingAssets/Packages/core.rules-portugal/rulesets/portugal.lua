-- Portugal: local government as Portuguese law has it (2026; the building
-- permit deadlines still as in 2025, see building_permits), simplified
-- only where the game does not model the thing yet. The laws behind each
-- part are named so they can be checked and kept up to date:
--
--   Lei Orgânica 1/2001   local elections (dates, D'Hondt, ties)
--   Lei 169/99, art. 57   size of the câmara municipal
--   Lei 46/2005           limit of three consecutive terms for mayors
--   Lei 75/2013, art. 25  what the assembleia municipal decides
--   Decreto-Lei 197/99    spending each body may authorise
--   Lei 73/2013           local finances: taxes, debt limit (art. 52)
--   CIMI, CIMT            property tax and property transfer tax
--   Código da Estrada     the road code (Decreto-Lei 114/94, as amended)
--   JAE Norma de Traçado  road design rules (1994)
--   RJUE                  building permits (Decreto-Lei 555/99; Simplex
--                         urbanístico, Decreto-Lei 10/2024)
--   RGEU                  general building regulations (Decreto-Lei 38382/51)
--   Decreto-Lei 75/2006   road tunnel safety (EU directive 2004/54/EC)
--
-- Units: rates are fractions, money in euros, lengths in metres, speeds in
-- km/h. The full format is in docs/RULESETS.md.

-- The municipality applies "IMI familiar" (a fixed deduction for families
-- with dependants living in their own home). Each câmara decides; most do.
local IMI_FAMILIAR = true
local IMI_FAMILIAR_DEDUCTION = { 30, 70, 140 }   -- 1, 2, 3 or more dependants (CIMI, art. 112.º-A)

-- IMT on a buyer's own permanent home (CIMT, art. 17.º, as the Orçamento
-- do Estado para 2026, Lei 73-A/2025, set it): the AT's Ofício Circulado
-- 40129/2026, Tabela I, checked 28 November 2026 (issue #588). Each row: up
-- to this price, the rate, and the amount to deduct.
local IMT_OWN_HOME = {
  { up_to = 106346,     rate = 0,     deduct = 0 },
  { up_to = 145470,     rate = 0.02,  deduct = 2126.92 },
  { up_to = 198347,     rate = 0.05,  deduct = 6491.02 },
  { up_to = 330539,     rate = 0.07,  deduct = 10457.96 },
  { up_to = 660982,     rate = 0.08,  deduct = 13763.35 },
  { up_to = 1150853,    rate = 0.06,  deduct = 0 },        -- single rate on the whole price
  { up_to = math.huge,  rate = 0.075, deduct = 0 },
}
-- Any other home (a second home, a home to let): Tabela III of the same
-- circular. 6.5 % is for urban property that is not housing.
local IMT_HOME = {
  { up_to = 106346,     rate = 0.01,  deduct = 0 },
  { up_to = 145470,     rate = 0.02,  deduct = 1063.46 },
  { up_to = 198347,     rate = 0.05,  deduct = 5427.56 },
  { up_to = 330539,     rate = 0.07,  deduct = 9394.50 },
  { up_to = 633931,     rate = 0.08,  deduct = 12699.89 },
  { up_to = 1150853,    rate = 0.06,  deduct = 0 },        -- single rate on the whole price
  { up_to = math.huge,  rate = 0.075, deduct = 0 },
}
local IMT_OTHER_URBAN = 0.065
local IMT_RURAL = 0.05

local function imt(price, details)
  local use = details.use or "own_home"
  if use == "rural" then return price * IMT_RURAL end
  local table_ = use == "own_home" and IMT_OWN_HOME or (use == "home" and IMT_HOME or nil)
  if table_ == nil then return price * IMT_OTHER_URBAN end
  for _, row in ipairs(table_) do
    if price <= row.up_to then
      return price * row.rate - row.deduct
    end
  end
end

return {
  id = "portugal",
  name = "Portugal",
  country = "PT",
  -- The euro, which the game's prices are in (docs/RULESETS.md "Currency"): shown after the amount.
  currency = { code = "EUR", symbol = "€", format = "{amount} {symbol}" },
  description = "Portuguese municipalities: a câmara and an assembleia elected by D'Hondt every four years, " ..
    "IMI, derrama and a share of IRS set locally, health, police and the high-voltage grid run by the state.",

  -- The hierarchy: Presidente da Câmara and vereadores with pelouros,
  -- freguesias, CIM, CCDR and the Governo (governance/portugal.lua here).
  governance = "portugal",

  -- Elections ------------------------------------------------------------
  -- Autárquicas every four years (last held 12 October 2025), on a Sunday
  -- between 22 September and 14 October. The government picks the Sunday;
  -- the game takes the first one in the window.
  elections = {
    term_years = 4,
    cycle_year = 2025,
    window = { from = { month = 9, day = 22 }, to = { month = 10, day = 14 } },
    weekday = "sunday",
    max_consecutive_terms = 3,
    -- The first name on the most voted list for the câmara is mayor.
    mayor_from = "camara",
    bodies = {
      { id = "camara", name = "Câmara Municipal", method = "dhondt", tie_break = "fewer_votes",
        seats = function(electors, municipality)
          if municipality == "Lisboa" then return 17 end
          if municipality == "Porto" then return 13 end
          if electors >= 100000 then return 11 end
          if electors > 50000 then return 9 end
          if electors > 10000 then return 7 end
          return 5
        end },
      -- Directly elected members: at least three times the câmara. (The
      -- presidents of the parish councils also sit, but parishes are not
      -- modelled yet.)
      { id = "assembleia", name = "Assembleia Municipal", method = "dhondt", tie_break = "fewer_votes",
        seats_from = "camara", seats_multiple = 3 },
    },
  },

  -- What needs a vote -------------------------------------------------------
  -- "camara" is the elected executive (where the mayor may lack a
  -- majority); "assembleia" is the deliberative assembly.
  approvals = {
    budget               = { by = "assembleia" },                       -- Lei 75/2013, art. 25.º 1 a)
    tax_rate             = { by = "assembleia" },                       -- art. 25.º 1 d)
    fees                 = { by = "assembleia" },                       -- taxas: art. 25.º 1 b)
    loan                 = { by = "assembleia" },                       -- art. 25.º 1 f); Lei 73/2013, art. 49.º
    land_use_plan_change = { by = "assembleia", consultation_days = 30, state_opinion = true },  -- PDM: public discussion, CCDR opinion
    expropriation        = { by = "assembleia" },                       -- declaration of public utility
    contested_project    = { by = "assembleia", consultation_days = 30, referendum_allowed = true },  -- local referendum: Lei Orgânica 4/2000
    works = {                                                           -- Decreto-Lei 197/99, art. 18.º
      { up_to = 149639.37, by = "mayor" },
      { by = "camara" },
    },
    service_level        = { by = "mayor" },
    transit_line         = { by = "camara" },
    sell_land = {                                                       -- art. 25.º 1 i): above 1000 minimum monthly wages
      { up_to = 920000, by = "camara" },                                -- 920 € from 1 January 2026 (Decreto-Lei 139/2025; 870 € in 2025)
      { by = "assembleia" },
    },
    concession           = { by = "assembleia" },                       -- art. 25.º 1 p)
    annexation           = { by = "state" },                            -- municipal boundaries are set by Parliament
    merger               = { by = "state" },
    heritage_demolition  = { by = "camara", state_opinion = true },     -- Património Cultural must agree for classified buildings
    bankruptcy           = { by = "assembleia", state_opinion = true }, -- Lei 53/2014: joining the FAM's ajustamento municipal; the fund's opinion
    policy               = { by = "assembleia" },                       -- municipal regulations (trânsito, estacionamento): Lei 75/2013, art. 25.º 1 g)
    -- Quarries: licença de pedreira (Decreto-Lei 270/2001), with the environmental
    -- impact assessment's public consultation and the CCDR's opinion (Decreto-Lei 151-B/2013).
    environmental_permit = { by = "camara", consultation_days = 30, state_opinion = true },
    -- Agreements with other municipalities and the region (contratos
    -- interadministrativos, Lei 75/2013): the câmara negotiates, the
    -- assembleia authorises them.
    agreement            = { by = "assembleia" },
  },

  -- Contested projects (issue #315, docs/RULESETS.md): what needs an
  -- environmental impact assessment with public consultation (Decreto-Lei
  -- 151-B/2013, annex I): landfills, incinerators, thermal and nuclear power
  -- stations and large waste water treatment plants.
  contested_projects = {
    "service:garbage.landfill",
    "utility:power.coal",
    "utility:power.gas_ccgt",
    "utility:power.nuclear",
    "utility:power.waste_to_energy",
    "utility:sewage.treatment_large",
  },

  -- Taxes ------------------------------------------------------------------
  -- The state sets most taxes. The municipality sets IMI on urban property,
  -- the derrama and its share of IRS; it receives IMI and IMT in full.
  taxes = {
    { id = "imi_urban", name = "IMI, urban property", base = "assessed_value",
      default_rate = 0.003, min_rate = 0.003, max_rate = 0.0045 },                    -- CIMI, art. 112.º
    { id = "imi_rural", name = "IMI, rural property", base = "assessed_value",
      set_by = "state", default_rate = 0.008, municipal_share = 1 },
    { id = "irs_participation", name = "Share of IRS", base = "income_tax_collected",
      default_rate = 0.05, min_rate = 0, max_rate = 0.05 },                           -- Lei 73/2013, art. 26.º; the rest goes back to taxpayers
    { id = "derrama", name = "Derrama", base = "taxable_profit",
      default_rate = 0.015, min_rate = 0, max_rate = 0.015 },                         -- Lei 73/2013, art. 18.º
    { id = "imt", name = "IMT, property transfer", base = "sale_price", period = "transaction",
      set_by = "state", default_rate = IMT_OTHER_URBAN, municipal_share = 1 },
    { id = "irc", name = "IRC, corporate income tax", base = "taxable_profit",
      set_by = "state", default_rate = 0.19 },                                       -- 2026 (20 % in 2025; checked 28 November 2026, issue #588)
    { id = "iva", name = "IVA, value added tax", base = "sale_price", period = "transaction",
      set_by = "state", default_rate = 0.23 },
    -- Taxa municipal turística, a taxa set by the assembleia by regulation
    -- (RGTAL, Lei 53-E/2006): a flat 1 to 4 € a guest a night where it is
    -- levied (Lisboa 4 €, Porto 3 €), here as a share of the room price;
    -- none until the municipality creates it.
    { id = "taxa_turistica", name = "Taxa turística", base = "room_price", period = "transaction",
      default_rate = 0, min_rate = 0, max_rate = 0.05 },
  },

  -- IMT brackets and IMI familiar. The game passes details it knows, such
  -- as details.use ("own_home", "home", "other_urban", "rural"),
  -- details.dependents and details.own_home.
  tax_due = function(tax_id, base, rate, details)
    if tax_id == "imt" then
      return imt(base, details)
    end
    local due = base * rate
    if tax_id == "imi_urban" and IMI_FAMILIAR and details.own_home and (details.dependents or 0) > 0 then
      local n = math.min(details.dependents, 3)
      due = due - IMI_FAMILIAR_DEDUCTION[n]
    end
    return due
  end,

  -- Total debt may not pass 1.5 times the average net current revenue of
  -- the three previous years (Lei 73/2013, art. 52.º).
  debt = { revenue_multiple = 1.5, years = 3 },

  -- Land-use plan (PDM) categories, simplified from Decreto Regulamentar
  -- 15/2015. Heights and densities are typical PDM values, not national law.
  land_use_classes = {
    { id = "espaco_central",        name = "Espaço central",            group = "mixed",        max_height_m = 25, max_floor_area_ratio = 3.0, other_use_share = 0.6,  parking_per_100m2 = 0.5 },
    -- Rear and side setbacks: RGEU art. 73.º (a window needs clear ground in
    -- front of it of half the facing wall's height, at least 3 m) and the
    -- Código Civil, art. 1360.º (no window within 1.5 m of the neighbour);
    -- PDMs usually ask 6 m at the back. Blocks share party walls (no side gap).
    { id = "habitacional",          name = "Espaço habitacional",       group = "residential",  max_height_m = 16, max_floor_area_ratio = 1.6, other_use_share = 0.2,  front_setback_m = 3, parking_per_100m2 = 1,
      setbacks_m = { front = 3, side = 0, rear = 6 } },
    { id = "habitacional_baixa",    name = "Habitacional, baixa densidade", group = "residential", max_height_m = 7.5, max_floor_area_ratio = 0.5, other_use_share = 0.1, front_setback_m = 5, parking_per_100m2 = 1,
      setbacks_m = { front = 5, side = 3, rear = 6 } },
    { id = "atividades_economicas", name = "Espaço de atividades económicas", group = "industrial", max_height_m = 15, max_floor_area_ratio = 1.0, max_pollution_class = 2, other_use_share = 0.25, front_setback_m = 10, parking_per_100m2 = 1 },
    { id = "industria_pesada",      name = "Indústria pesada",          group = "industrial",   max_height_m = 40, max_floor_area_ratio = 0.8, max_pollution_class = 3, front_setback_m = 15, parking_per_100m2 = 0.5 },
    { id = "comercio_servicos",     name = "Comércio e serviços",       group = "commercial",   max_height_m = 20, max_floor_area_ratio = 2.0, other_use_share = 0.25, front_setback_m = 3, parking_per_100m2 = 2 },
    { id = "agricola",              name = "Espaço agrícola",           group = "agricultural", max_height_m = 9,  max_floor_area_ratio = 0.03, max_pollution_class = 1 },
    { id = "florestal",             name = "Espaço florestal",          group = "natural",      max_height_m = 6,  max_floor_area_ratio = 0.005 },
    { id = "natural",               name = "Espaço natural",            group = "natural" },
    { id = "rede_natura",           name = "Rede Natura 2000 / REN",    group = "protected" },
  },

  -- How long building takes, once the licence is granted (building_permits
  -- below): site set-up and foundations, then a reinforced concrete frame
  -- with brick infill, about a month a floor; basements behind retaining
  -- walls, often below the water table in Lisbon and Porto. With its
  -- licence a house takes about 7 months, a six-storey block a little over a
  -- year. Demolition needs a licence or prior notice too, an asbestos survey
  -- (Decreto-Lei 266/2007) and a construction waste plan (Decreto-Lei
  -- 102-D/2020).
  construction = { base_days = 50, days_per_basement_level = 30, days_per_floor = 30, days_per_100m2 = 1,
                   demolition_base_days = 21, demolition_days_per_floor = 4,
                   demolition_days_per_basement_level = 6, demolition_days_per_100m2 = 0.3 },

  -- The licence (RJUE, as changed by Decreto-Lei 10/2024): the câmara has
  -- 120, 150 or 200 days to decide by floor area (up to 300 m², 2 200 m²,
  -- above). The application pays the taxas urbanísticas: the licence fee
  -- and the TRIU for the infrastructure the building will use, set by each
  -- municipality's regulation (typical values, euros per m² of floor).
  -- Not yet here: Decreto-Lei 108/2026 (published 29 May 2026, in force from
  -- August 2026) drops these deadlines by floor area for stage deadlines in
  -- working days (20 to check the file, 30 for the architecture, 20 for the
  -- licence of building works), with tacit approval after them (issue #588).
  building_permits = {
    days = { { up_to_m2 = 300, days = 120 }, { up_to_m2 = 2200, days = 150 }, { days = 200 } },
    fee_per_m2 = 8, min_fee = 150,
  },

  -- Who runs what ------------------------------------------------------------
  -- A service category takes the owner of the entry with its id: the state's
  -- (and private ones) are built and run only in god mode (state.services);
  -- the rest need services.build and services.level (docs/GOVERNANCE.md).
  services = {
    police = { owner = "state", municipal_option = true },   -- PSP and GNR; a municipal police is optional (Lei 19/2004)
    fire = "municipality",                                   -- municipal and volunteer firefighters, funded locally
    health = "state",                                        -- SNS; the player lobbies for health centres and hospitals
    hospitals = "state",                                     -- SNS hospitals (EPE) and INEM's ambulances
    education_primary = "shared",                            -- buildings and non-teaching staff local, teachers national (Decreto-Lei 21/2019)
    education_secondary = "shared",
    higher_education = "state",
    garbage = "municipality",                                -- collection; treatment is intermunicipal (networks.waste)
    parks = "municipality",
    deathcare = "municipality",                              -- cemeteries
    civil_protection = "municipality",
    social_housing = "shared",                               -- municipalities with IHRU funding
    post = "private",                                        -- CTT
    courts = "state",
    prisons = "state",
  },

  networks = {
    -- REN runs the very-high-voltage grid; E-Redes holds the national
    -- high- and medium-voltage concession; low voltage is a municipal
    -- concession.
    power = { transmission = "state", high = "state", medium = "state", low = "municipality" },
    gas = { transmission = "state", distribution = "private" },
    -- The operators' fibre runs from their exchanges (state here: they reach the
    -- map at exchanges); municipalities lay ducts in the streets they rent out.
    telecom = { backbone = "state", access = "municipality", radio = "private" },
    heating = { production = "municipality", distribution = "municipality" },
    -- Water is a municipal or intermunicipal company's: bulk supply by an
    -- intermunicipal system, the pipes to homes by the municipality (SMAS
    -- or a municipal company). Multimunicipal systems with Águas de
    -- Portugal still treat much of the sewage.
    water = { bulk = "intermunicipal", distribution = "municipality" },
    sewage = { treatment = "state", collection = "municipality" },
    waste = { treatment = "intermunicipal", collection = "municipality" },
    -- IP and CP for heavy rail; the Lisbon and Porto metros are state companies.
    rail = { heavy = "state", commuter = "state", high_speed = "state", metro = "state", light_rail = "state", tram = "municipality" },
    -- Municipal lines are the municipality's; integrated passes and fare
    -- zones belong to the metropolitan authority (Lei 52/2015). Municipal
    -- bus services, their depots and stops are the municipality's to run.
    transit = { authority = "municipality", integrated_fares = "intermunicipal", bus = "municipality" },
    -- Public car parks and kerbside parking are municipal, often run by a
    -- municipal company (EMEL in Lisbon).
    parking = { off_street = "municipality", street = "municipality" },
  },

  -- Railways (IP's network). Main and suburban lines are Iberian gauge
  -- (1 668 mm) at 25 kV 50 Hz, except the Cascais line at 1.5 kV DC; new
  -- high-speed lines are standard gauge (1 435 mm), as in Spain. Metros and
  -- light rail are standard gauge: Lisbon's metro at 750 V DC third rail,
  -- Porto's and the Metro Sul do Tejo at 750 V DC overhead. Dual gauge
  -- (Iberian and standard on one track, a third rail) can be built where
  -- needed, at a heavy premium. Other presets stay available.
  -- Telecommunications in Portugal: the first telephones in Lisbon and Porto
  -- (1882), RTP's first broadcasts (1957), TMN and Telecel's GSM (1992),
  -- 3G in 2004, digital terrestrial television (TDT) from 2009 with the
  -- analogue switch-off on 26 April 2012, 4G in 2012, MEO's and NOS's fibre
  -- from 2009 and 5G from December 2021.
  telecom = {
    telephone = 1882, dial_up = 1995, adsl = 2001, adsl2 = 2005, fibre = 2009, iptv = 2008,
    analog_tv = 1957, analog_tv_until = 2012, dvb_t = 2009,
    gsm = 1992, umts = 2004, lte = 2012, nr = 2021,
    cable_tv = 1994, docsis = 1999,   -- TV Cabo from 1994, cable internet (Netcabo) from 1999
    satellite_tv = 1989, satellite_broadband = 2011, leo_broadband = 2021,
  },

  -- Rooftop solar (issue #36): small producers from the 2000s, and the
  -- state's Programa de Apoio a Edifícios Mais Sustentáveis (2020 to 2023),
  -- which paid back a large share of panels, heat pumps and solar water
  -- heaters (taken here as half the cost, for medium- and low-income homes).
  rooftop_solar = { from = 2000, state_subsidy = 0.5, state_subsidy_from = 2020, state_subsidy_until = 2023 },

  rail = {
    -- Metre gauge survives on the Linha do Vouga (Espinho - Oliveira de
    -- Azeméis, Aveiro - Sernada do Vouga), unelectrified.
    gauges = { metre = 1000, cape = 1067, standard = 1435, iberian = 1668 },
    dual_gauge = { "iberian+standard" },
    dual_gauge_premium = 1.5,
    commuter = { gauge = "iberian", overhead = { "25kV 50Hz", "1.5kV DC", "3kV DC", "15kV 16.7Hz" } },
    heavy = { gauge = "iberian", overhead = { "25kV 50Hz", "3kV DC", "1.5kV DC", "15kV 16.7Hz" } },
    high_speed = { gauge = "standard", other_gauges = { "iberian" }, overhead = { "25kV 50Hz" } },
    metro = { gauge = "standard", other_gauges = { "iberian" }, third_rail = { "750V DC" }, overhead = { "1.5kV DC", "750V DC" } },
    light_rail = { gauge = "standard", overhead = { "750V DC", "1.5kV DC" } },
  },

  -- Car parks, bus depots and stops, at Portuguese prices (euros; running
  -- costs a year). Kerbside parking in town centres is charged.
  transport_facilities = {
    surface_parking = { cost_per_space = 2000, upkeep_per_space = 80 },
    parking_garage = { cost_per_space = 16000, upkeep_per_space = 350 },
    underground_parking = { cost_per_space = 25000, deeper_level_premium = 0.15, upkeep_per_space = 500 },
    bus_depot = { cost_per_bay = 180000, upkeep_per_bay = 5000 },
    tram_depot = { cost_per_bay = 1300000, upkeep_per_bay = 22000 },
    bus_stop = { cost = 1500, upkeep = 120 },
    bus_shelter = { cost = 9000, upkeep = 500 },
    bus_layby = { cost = 35000, upkeep = 700 },          -- a shelter, the kerb built out round a lay-by
    bus_interchange = { cost = 480000, upkeep = 12000 },  -- three off-street bays under one canopy
    parking_fee_per_hour = 0.80,
    street_parking_fee_per_hour = 0.60,
    charging_fee_per_kwh = 0.30,        -- municipal kerb chargers, AC (7.4 and 22 kW)
    fast_charging_fee_per_kwh = 0.50,   -- DC (50 and 150 kW)
    ev_share = 0.06,                    -- private cars that are electric
    home_charger_share = 0.60,       -- electric cars with a wallbox at home
    work_charger_share = 0.25,       -- ... and a charger at work
  },

  -- Roads at Portuguese prices, in euros (per m², per metre of line; upkeep
  -- a year). Orders of magnitude from municipal paving tenders (base.gov.pt)
  -- and Infraestruturas de Portugal works: construction here costs about
  -- 15 % less than the EU average (Eurostat price levels). A two-lane
  -- municipal street with pavements comes to about 0.8 M€/km before
  -- utilities; a 2x2 motorway's paved width about 3 M€/km before earthworks
  -- and structures (new motorways run 4 to 7 M€/km all in). Street trees
  -- need watering through the dry summers.
  road_costs = {
    classes = {
      { class = "local", structure = 50, wear = 1.0 },        -- arruamento
      { class = "collector", structure = 58, wear = 1.2 },
      { class = "arterial", structure = 68, wear = 1.4 },     -- avenida
      { class = "rural", structure = 40, wear = 1.0 },        -- estrada municipal
      { class = "footway", structure = 20, wear = 0.5 },
      { class = "trunk", structure = 72, wear = 1.6 },        -- estrada nacional (IP)
      { class = "motorway", structure = 92, wear = 2.0 },     -- autoestrada
    },
    footway_structure = 20,
    surfaces = {
      asphalt = { cost = 38, upkeep = 1.0 },    -- three bituminous layers
      concrete = { cost = 60, upkeep = 0.7 },
      setts = { cost = 70, upkeep = 1.0 },      -- granite cubes from the north
      calcada = { cost = 60, upkeep = 2.5 },    -- calçada portuguesa: cheap to lay, often re-laid
      pavers = { cost = 35, upkeep = 0.8 },
      gravel = { cost = 10, upkeep = 1.5 },
      dirt = { cost = 3, upkeep = 1.0 },
    },
    planting = 120,
    lines = { water = 350, gas = 200, fibre = 60, telephone = 50, cable_tv = 50, low_voltage = 120,
              medium_voltage = 250, sewer = 700, storm = 600, heating = 1500 },   -- per metre, trench and reinstatement included
    tram_track = 1300, tram_wire = 500,    -- Porto and Lisbon tram renewals
    trolleybus_wire = 350,                 -- Coimbra (SMTUC)
    chargers = { ac7 = 2500, ac22 = 5000, dc50 = 30000, dc150 = 80000 },   -- Mobi.E points
    upkeep = { trees = 0.05, utilities = 0.01, track = 0.03, wires = 0.03, chargers = 0.08 },
    -- Bought through outside connections: medium-voltage electricity with
    -- access tariffs (ERSE), the multimunicipal bulk water tariff ("em
    -- alta", Águas de Portugal systems) and natural gas at the city gate (MIBGAS).
    bulk_supply = { electricity = 0.11, water = 0.45, gas = 0.04 },
    -- What customers pay: the regulated low-voltage tariff (ERSE, 6.9 kVA
    -- contracted power about 10 euros a month), typical municipal water and
    -- sanitation tariffs (ERSAR), the regulated gas tariff, and district heat
    -- as at Parque das Nações (Climaespaço).
    tariffs = { electricity = 0.16, electricity_standing = 10.0, water = 1.10, sewage = 0.80, gas = 0.10, heating = 0.12 },
    demolition = { refund_days = 1, refund = 1.0, later_refund = 0, cost = 0.05 },
    rework = 0.15,
  },

  -- Bridges and viaducts, deck prices per m² at Portuguese prices: motorway
  -- viaducts run 1 500 to 2 000 €/m² (the Vasco da Gama crossing, mostly
  -- viaduct, came to about 1 700 €/m² of deck in 1998 money).
  bridges = {
    per_metre_high = 50,
    water_pier = 750000,
    types = {
      viaduct = { cost_per_m2 = 1800 },
      girder = { cost_per_m2 = 2800 },
      arch = { cost_per_m2 = 4200 },
      cable_stayed = { cost_per_m2 = 5500 },
      suspension = { cost_per_m2 = 7500 },
    },
  },

  -- Tunnels: Decreto-Lei 75/2006 brings the EU road tunnel directive
  -- (2004/54/EC, annex I) into Portuguese law. Grades above 5 % only where
  -- nothing else fits (2.2); emergency exits at most 500 m apart (2.3.8);
  -- emergency stations at most 150 m apart (2.10.3); lay-bys at most
  -- 1 000 m apart in two-way tunnels over 1 500 m without emergency lanes
  -- (2.4); mechanical ventilation in tunnels over 1 000 m with heavy
  -- traffic (2.9.1). Fit-out prices about 15 % below the European ones
  -- (the Marão tunnel on the A4, 5.7 km of twin bores, is the reference).
  tunnels = {
    road_max_grade = 0.05,
    lighting_from = 100,
    mechanical_ventilation_from = 1000, jet_fan_spacing = 120,
    emergency_exits_from = 500, emergency_exit_spacing = 500,
    emergency_station_spacing = 150,
    lay_by_from = 1500, lay_by_spacing = 1000,
    fit_out_per_metre = 3400, jet_fan_pair = 210000, shaft_head = 2500000, shaft_per_metre_deep = 25000,
    cross_passage_per_metre = 50000, exit_shaft = 700000, exit_shaft_per_metre_deep = 17000,
    escape_gallery_per_metre = 21000, lay_by = 1300000, portal = 2100000,
    upkeep_per_metre = 120,
  },

  -- Earthquakes (issue #346): the Lisbon region's 475-year shaking on rock
  -- under the national annex of Eurocode 8 (NP EN 1998-1, about 1.5 m/s²),
  -- the offshore faults that made the 1755 quake, and the codes: the
  -- RSCCS of 1958, the RSA and REBAP of 1983, Eurocode 8 since 2019.
  earthquakes = {
    reference_pga = 0.15, max_magnitude = 8.7, region_km = 300, depth_km = 15,
    codes = {
      { from = 1958, code = "low" },
      { from = 1983, code = "moderate" },
      { from = 2019, code = "high" },
    },
  },

  -- Public holidays: the thirteen compulsory ones of the Código do Trabalho,
  -- art. 234.º (Lei 7/2009, with the four that Lei 8/2016 brought back).
  -- Left out: the optional ones of art. 235.º (Carnival Tuesday and each
  -- municipality's own day).
  public_holidays = {
    { name = "New Year's Day", date = "01-01" },
    { name = "Good Friday", easter = -2 },
    { name = "Easter Sunday", easter = 0 },
    { name = "Freedom Day", date = "04-25", festival = true },
    { name = "Labour Day", date = "05-01" },
    { name = "Corpus Christi", easter = 60 },
    { name = "Portugal Day", date = "06-10" },
    { name = "Assumption Day", date = "08-15" },
    { name = "Republic Day", date = "10-05" },
    { name = "All Saints' Day", date = "11-01" },
    { name = "Restoration of Independence Day", date = "12-01" },
    { name = "Immaculate Conception Day", date = "12-08" },
    { name = "Christmas Day", date = "12-25" },
  },

  -- School calendar (Despacho do calendário escolar, 2025/26 as the model):
  -- Christmas from about 20 December to 2 January, Carnival Monday to
  -- Wednesday, the fortnight around Easter, and summer from late June to
  -- mid-September. Crèches and jardins de infância close for the first half
  -- of August and on Christmas and New Year's Day.
  school_calendar = {
    holidays = {
      { from = "12-20", to = "01-02" },
      { easter = -48, days = 3 },
      { easter = -6, days = 12 },
      { from = "06-24", to = "09-13" },
    },
    day_care_closed = {
      { from = "08-01", to = "08-15" },
      { from = "12-25", to = "12-25" },
      { from = "01-01", to = "01-01" },
    },
  },

  -- Road code ---------------------------------------------------------------
  traffic = {
    sides = { road = "right", heavy_rail = "left", light_rail = "right", tram = "right", metro = "right" },
    junction_priority = "right",          -- art. 30.º
    roundabout_priority = "circulating",  -- entering traffic gives way
    turn_on_red = "where_signed",         -- only with a flashing amber arrow
    pedestrian_priority_at_crossings = true,
    min_driving_age = 18,
    blood_alcohol_limit = 0.5,            -- art. 81.º
    novice_blood_alcohol_limit = 0.2,     -- first three years, and professional drivers
    -- JAE design norm: tightest curve per design speed.
    min_curve_radius = { [40] = 55, [50] = 85, [60] = 130, [70] = 180, [80] = 240, [90] = 320, [100] = 420, [120] = 700 },
    -- Speed limits from art. 27.º (cars; heavy goods vehicles), grades
    -- approximately from the JAE norm.
    road_classes = {
      { id = "zona_30",    name = "Zona 30",                 owner = "municipality", urban = true, speed_limit = 30,  design_speed = 30,  max_grade = 0.12, min_curve_radius = 25 },
      { id = "arruamento", name = "Arruamento",              owner = "municipality", urban = true, game_class = "local", speed_limit = 50,  design_speed = 40,  max_grade = 0.12 },
      { id = "avenida",    name = "Avenida",                 owner = "municipality", urban = true, game_class = "arterial", speed_limit = 50,  design_speed = 60,  max_grade = 0.08 },
      { id = "em",         name = "Estrada municipal",       owner = "municipality", game_class = "rural", speed_limit = 90,  heavy_speed_limit = 80, design_speed = 60,  max_grade = 0.08 },
      { id = "en",         name = "Estrada nacional",        owner = "state",        game_class = "trunk", speed_limit = 90,  heavy_speed_limit = 80, design_speed = 80,  max_grade = 0.07 },
      { id = "ic",         name = "Itinerário complementar", owner = "state",        speed_limit = 100, heavy_speed_limit = 80, design_speed = 100, max_grade = 0.05 },
      { id = "autoestrada", name = "Autoestrada",            owner = "state",        game_class = "motorway",        speed_limit = 120, heavy_speed_limit = 90, design_speed = 120, max_grade = 0.04, min_clearance = 5.0,
        lorry_offside_ban_from = 3 },   -- pesados de mercadorias keep out of the leftmost lane with three or more each way
    },
  },

  -- Each November the assembly must set next year's IMI rate, and tell the
  -- tax authority by 31 December.
  on_new_month = function(date)
    if date.month == 11 then
      game.command("post_notification", {
        importance = "notable", area = "finance", source = "rules",
        title = "Set next year's IMI rate",
        body = "The Assembleia Municipal must approve the IMI rate for next year before 31 December.",
      })
    end
  end,
}
