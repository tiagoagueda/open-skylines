-- Portugal: the hierarchy of Portuguese government as it bears on a
-- município, simplified only where the game does not model the thing yet.
-- The laws behind it:
--
--   Constituição, art. 235-262   local government: freguesias, municípios, regiões
--   Lei 169/99                   câmara and assembleia: composition, who presides
--   Lei 75/2013, art. 33-36      what the câmara and its presidente do; the
--                                presidente gives vereadores "pelouros" by
--                                delegação and may take them back at any time
--   Lei 75/2013, art. 63-82      áreas metropolitanas and CIM (intermunicipal)
--   Decreto-Lei 27/2020          CCDR presidents chosen by the region's autarcas
--
-- Mapping to the game: the player governs the município as Presidente da
-- Câmara. Vereadores are elected on the câmara lists; the presidente hands
-- areas (pelouros) to some of them, which is how co-op roles work here. The
-- intermunicipal, regional and national tiers are run by the game (the
-- national one is playable in god mode). Districts (distritos) are left out:
-- since 2011 they have no government of their own.
--
-- Format: docs/GOVERNANCE.md. Icons are Lucide names. Office names are
-- Portuguese proper names and are not translated.

-- Everything a presidente can hand to a vereador with a pelouro.
local PELOUROS = {
  "finance.*", "planning.*", "buildings.*", "roads.*", "terrain.*",
  "transport.*", "utilities.*", "services.*", "props.*",
}

-- What every elected member of a body can do in politics.
local MEMBRO = { "politics.vote", "politics.propose", "politics.petition", "politics.motion", "politics.campaign" }

return {
  id = "portugal",
  name = "Portugal",
  country = "PT",
  description = "Presidente da Câmara and vereadores with pelouros; assembleia municipal; juntas de freguesia; CIM or área metropolitana; CCDR; the Governo.",

  levels = {
    { id = "estado",    name = "Estado",                    kind = "state" },
    { id = "regiao",    name = "Região (CCDR)",             kind = "region",         parent = "estado" },
    { id = "cim",       name = "Entidade intermunicipal",   kind = "intermunicipal", parent = "regiao" },
    { id = "municipio", name = "Município",                 kind = "municipality",   parent = "cim" },
    { id = "freguesia", name = "Freguesia",                 kind = "sub_municipal",  parent = "municipio" },
  },
  player_level = "municipio",

  bodies = {
    { id = "assembleia_republica", name = "Assembleia da República", level = "estado" },
    { id = "conselho_ccdr",        name = "Conselho regional",        level = "regiao" },
    { id = "conselho_cim",         name = "Conselho intermunicipal",  level = "cim" },
    -- `elections` links to the ruleset's elected bodies (elections.bodies).
    { id = "camara",               name = "Câmara Municipal",         level = "municipio", elections = "camara" },
    { id = "assembleia",           name = "Assembleia Municipal",     level = "municipio", elections = "assembleia" },
    { id = "junta",                name = "Junta de Freguesia",       level = "freguesia" },
    { id = "assembleia_freguesia", name = "Assembleia de Freguesia",  level = "freguesia" },
  },

  offices = {
    -- Estado ---------------------------------------------------------------
    { id = "primeiro_ministro", name = "Primeiro-Ministro", icon = "landmark", level = "estado",
      filled_by = "election", elected_by = "assembleia_republica", head = true, playable = "god_mode",
      permissions = { "state.*", "politics.*", "team.*" } },

    -- Região: the CCDR plans regional funds and gives opinions on plans.
    { id = "presidente_ccdr", name = "Presidente da CCDR", icon = "map", level = "regiao",
      filled_by = "election", elected_by = "conselho_ccdr", head = true, playable = false,
      permissions = { "state.oversight" } },

    -- CIM or área metropolitana: the presidentes of its câmaras meet in the
    -- conselho; one of them presides. Transport authority in the AML/AMP.
    { id = "presidente_cim", name = "Presidente do Conselho Intermunicipal", icon = "network", level = "cim",
      filled_by = "election", elected_by = "conselho_cim", head = true, playable = false,
      permissions = {} },
    { id = "membro_conselho_cim", name = "Membro do Conselho Intermunicipal", icon = "users", level = "cim",
      body = "conselho_cim", holder_of = "presidente_camara", playable = true,
      permissions = { "politics.vote" } },

    -- Município ------------------------------------------------------------
    -- First name on the most voted câmara list. Holds the executive powers
    -- the law gives the câmara and its presidente, hands areas to vereadores
    -- as pelouros and keeps the right to act in them (Lei 75/2013, art. 35
    -- and 36; spending limits are in the ruleset).
    { id = "presidente_camara", name = "Presidente da Câmara", icon = "crown", level = "municipio", body = "camara",
      filled_by = "election", elected_by = "camara", head = true, playable = true,
      permissions = { "politics.*", "team.*", "finance.*", "planning.*", "buildings.*", "roads.*", "terrain.*",
                      "transport.*", "utilities.*", "services.*", "props.*" } },

    -- The vice-presidente: a vereador the presidente picks to stand in.
    { id = "vice_presidente", name = "Vice-Presidente da Câmara", icon = "user-check", level = "municipio", body = "camara",
      appointed_by = "presidente_camara", chosen_from = "camara", playable = true,
      permissions = MEMBRO, delegable = PELOUROS },

    -- Vereadores with pelouros: what each may do is what the presidente
    -- delegated (one area or several). Taking the pelouros back leaves them
    -- vereadores, so dismissal here means "pelouros withdrawn".
    { id = "vereador_pelouro", name = "Vereador com pelouro", icon = "briefcase", level = "municipio", body = "camara",
      appointed_by = "presidente_camara", chosen_from = "camara", playable = true, max_holders = 16,
      permissions = MEMBRO, delegable = PELOUROS },

    -- Every elected vereador, government or opposition: votes in the câmara.
    -- The seat a player holds in opposition.
    { id = "vereador", name = "Vereador", icon = "vote", level = "municipio", body = "camara",
      filled_by = "election", elected_by = "camara", playable = true, max_holders = 17,
      permissions = MEMBRO },

    { id = "presidente_assembleia", name = "Presidente da Assembleia Municipal", icon = "gavel", level = "municipio", body = "assembleia",
      filled_by = "election", elected_by = "assembleia", playable = false,
      permissions = { "politics.vote" } },
    { id = "deputado_municipal", name = "Deputado Municipal", icon = "users", level = "municipio", body = "assembleia",
      filled_by = "election", elected_by = "assembleia", playable = true, max_holders = 150,
      permissions = MEMBRO },

    -- Freguesia -------------------------------------------------------------
    -- The presidente da junta runs local services the câmara delegates
    -- (green spaces, street cleaning, small works) and sits, ex officio, in
    -- the assembleia municipal.
    { id = "presidente_junta", name = "Presidente da Junta de Freguesia", icon = "house", level = "freguesia", body = "junta",
      filled_by = "election", elected_by = "assembleia_freguesia", playable = true,
      permissions = { "services.level", "props.place", "politics.vote", "politics.campaign" } },
    { id = "deputado_municipal_inerente", name = "Deputado Municipal (por inerência)", icon = "users", level = "municipio", body = "assembleia",
      holder_of = "presidente_junta", playable = true,
      permissions = MEMBRO },
  },

  opposition_office = "vereador",
}
