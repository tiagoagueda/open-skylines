-- France: local government of a commune, a first version. It sets the
-- elections, what needs the conseil municipal, the local taxes, who runs
-- which service and network, and the government hierarchy
-- (governance/france.lua). The road code, land-use zones and building
-- costs are not written yet: the game's defaults apply until they are.
--
--   Code électoral, L252 to L262   municipal elections (list vote, majority bonus)
--   CGCT L2121-2                   size of the conseil municipal
--   CGCT L2121-29, L2122-22        what the council decides, what it may delegate to the maire
--   CGCT LO1112-1                  local referendum
--   Code général des impôts 1639 A  the council votes the local tax rates each year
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
  description = "French communes: a conseil municipal elected every six years that elects the maire and the adjoints, " ..
    "taxe foncière set locally, intercommunal transport, and the préfet checking decisions for the État.",

  -- The hierarchy: maire, adjoints with délégations, intercommunalité,
  -- département, région, État (governance/france.lua in this package).
  governance = "france",

  -- Elections ------------------------------------------------------------
  -- Municipales every six years (last held 15 and 22 March 2026), on
  -- Sundays in March. Since 2026 every commune votes for lists. The list
  -- that wins gets half the seats as a bonus and shares the rest
  -- proportionally; the game does not model the bonus yet, so seats are
  -- shared by D'Hondt (the highest average the law uses for the rest).
  elections = {
    term_years = 6,
    cycle_year = 2026,
    window = { from = { month = 3, day = 8 }, to = { month = 3, day = 31 } },
    weekday = "sunday",
    -- The council elects the maire from its members: the head of the winning list.
    mayor_from = "conseil_municipal",
    bodies = {
      -- A tie for the last seat goes to the list with the oldest average age,
      -- which the game does not know; it draws lots instead.
      { id = "conseil_municipal", name = "Conseil municipal", method = "dhondt", tie_break = "lot",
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
    -- it sets; 221 000 € is the EU threshold for supplies and services (2024).
    works = { { up_to = 221000, by = "mayor" }, { by = "conseil_municipal" } },
    service_level        = { by = "mayor" },
    transit_line         = { by = "mayor" },
    sell_land            = { by = "conseil_municipal" },
    concession           = { by = "conseil_municipal" },
    annexation           = { by = "state" },
    merger               = { by = "conseil_municipal", majority = "two_thirds" },                       -- commune nouvelle: the préfet then decrees it
    heritage_demolition  = { by = "state" },                                                            -- architecte des Bâtiments de France
    -- The government hierarchy's own decisions (governance/france.lua):
    -- the council elects adjoints and votes on keeping one whose
    -- délégation the maire withdrew.
    office_appointment   = { by = "conseil_municipal" },
    office_dismissal     = { by = "conseil_municipal" },
  },

  -- Taxes ------------------------------------------------------------------
  -- The commune votes the taxe foncière rates; the rates here apply to the
  -- game's assessed value (about twice the French "valeur locative" base,
  -- so they are half the voted rates).
  taxes = {
    { id = "tfpb", name = "Taxe foncière, built property", base = "assessed_value",
      default_rate = 0.0045, min_rate = 0, max_rate = 0.012 },
    { id = "tfpnb", name = "Taxe foncière, land", base = "assessed_value",
      default_rate = 0.002, min_rate = 0, max_rate = 0.006 },
    { id = "dmto", name = "Droits de mutation", base = "sale_price", period = "transaction",
      set_by = "state", default_rate = 0.012, municipal_share = 1 },   -- the commune's share of the transfer taxes
    { id = "is", name = "Impôt sur les sociétés", base = "taxable_profit",
      set_by = "state", default_rate = 0.25 },
    { id = "tva", name = "TVA", base = "sale_price", period = "transaction",
      set_by = "state", default_rate = 0.20 },
  },

  -- Services and networks -----------------------------------------------------
  services = {
    police = { owner = "state", municipal_option = true },   -- Police nationale and gendarmerie; a police municipale is optional
    fire = "intermunicipal",                                  -- SDIS, run by the département
    health = "state",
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
}
