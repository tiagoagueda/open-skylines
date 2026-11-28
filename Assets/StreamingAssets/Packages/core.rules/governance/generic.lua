-- Generic government: the hierarchy every ruleset uses unless it names
-- another. A state, a region, the municipality the player governs and its
-- districts. The mayor leads a team of department heads (the co-op roles);
-- in a single-player game the mayor runs every department nobody holds.
--
-- Rulesets pick a hierarchy with `governance = "core.rules/generic"` (the
-- default). The full format is in docs/GOVERNANCE.md; permission ids are
-- listed there too. Icons are Lucide names.

return {
  id = "generic",
  name = "Generic local government",
  description = "A mayor elected through the municipal assembly, who appoints a treasurer and heads of planning, works, transport, utilities and services.",

  -- Tiers, from the top. The player governs the municipality.
  levels = {
    { id = "state",        name = "National government", kind = "state" },
    { id = "region",       name = "Region",              kind = "region",         parent = "state" },
    { id = "municipality", name = "Municipality",        kind = "municipality",   parent = "region" },
    { id = "district",     name = "District",            kind = "sub_municipal",  parent = "municipality" },
  },
  player_level = "municipality",

  -- Bodies of several members. `elections` links a body to the ruleset's
  -- elected body of that id (elections.bodies).
  bodies = {
    { id = "parliament", name = "Parliament",         level = "state" },
    { id = "assembly",   name = "Municipal assembly", level = "municipality", elections = "assembly" },
  },

  offices = {
    -- The central government: played only in god mode.
    { id = "head_of_government", name = "Head of government", icon = "landmark", level = "state",
      filled_by = "election", elected_by = "parliament", head = true, playable = "god_mode",
      permissions = { "state.*", "politics.*" } },

    -- The region is run by the game: it gives opinions and funds.
    { id = "regional_president", name = "Regional president", icon = "map", level = "region",
      filled_by = "election", head = true, playable = false,
      permissions = { "state.oversight" } },

    -- The mayor: head of the list that wins the assembly. Leads the team,
    -- decides what is the mayor's to decide, deals with the other parties.
    { id = "mayor", name = "Mayor", icon = "crown", level = "municipality", body = "assembly",
      filled_by = "election", elected_by = "assembly", head = true, playable = true,
      permissions = { "politics.*", "team.*", "services.*", "finance.budget" } },

    -- The team. Each answers to the mayor, who appoints and can dismiss them.
    { id = "deputy_mayor", name = "Deputy mayor", icon = "user-check", level = "municipality",
      appointed_by = "mayor", playable = true,
      permissions = { "politics.vote", "politics.propose", "politics.campaign" },
      -- The mayor hands over any of their areas.
      delegable = { "finance.*", "planning.*", "buildings.*", "roads.*", "terrain.*", "transport.*", "utilities.*", "services.*", "props.*" } },
    { id = "treasurer", name = "Treasurer", icon = "piggy-bank", level = "municipality",
      appointed_by = "mayor", playable = true,
      permissions = { "finance.*", "politics.vote", "politics.campaign" } },
    { id = "planning", name = "Head of planning", icon = "map-pinned", level = "municipality",
      appointed_by = "mayor", playable = true,
      permissions = { "planning.*", "buildings.*", "props.place", "politics.vote", "politics.campaign" } },
    { id = "public_works", name = "Head of public works", icon = "construction", level = "municipality",
      appointed_by = "mayor", playable = true,
      permissions = { "roads.*", "terrain.shape", "props.place", "politics.vote", "politics.campaign" } },
    { id = "transport", name = "Public transport manager", icon = "bus", level = "municipality",
      appointed_by = "mayor", playable = true,
      permissions = { "transport.*", "politics.vote", "politics.campaign" } },
    { id = "utilities", name = "Head of utilities", icon = "zap", level = "municipality",
      appointed_by = "mayor", playable = true,
      permissions = { "utilities.*", "politics.vote", "politics.campaign" } },
    { id = "services", name = "Head of services", icon = "hospital", level = "municipality",
      appointed_by = "mayor", playable = true,
      permissions = { "services.*", "politics.vote", "politics.campaign" } },

    -- Elected members of the assembly outside the government: the seat a
    -- player holds in opposition.
    { id = "councillor", name = "Councillor", icon = "vote", level = "municipality", body = "assembly",
      filled_by = "election", elected_by = "assembly", playable = true, max_holders = 41,
      permissions = { "politics.vote", "politics.propose", "politics.petition", "politics.motion", "politics.campaign" } },

    -- District heads: chosen by the mayor, one for each of the map's
    -- districts; each acts only in their own (a sub_municipal office is
    -- territorial, docs/GOVERNANCE.md "Territory").
    { id = "district_manager", name = "District manager", icon = "house", level = "district",
      appointed_by = "mayor", playable = true, max_holders = 1,
      permissions = { "services.level", "props.place" } },
  },

  opposition_office = "councillor",
}
