-- River town: a Portuguese village of a few hundred people that should
-- grow into a small town within ten years. City services unlock as the
-- population grows, the way a real municipality would only afford them.
--
-- An example for scenario authors; the format is in docs/RULESETS.md
-- ("Scenarios").

return {
  id = "river-town",
  name = "River town",
  description = "Grow a riverside village into a town of 10 000 people by 2036, under Portuguese rules.",

  -- The scenario imposes its ruleset: the player cannot change it.
  ruleset = "core.rules-portugal/portugal",

  start = { year = 2026, month = 1, day = 1, money = 2000000 },

  -- Ten years at a quarter (three months) per hour, building brisk: a house
  -- takes about a month on the calendar, so the village visibly grows as the
  -- years pass, and the story takes about 10 hours at 4x. The player can
  -- change both during the game.
  pace = "quarter",
  construction_speed = "brisk",

  -- Each feature listed here starts locked and unlocks when every part of
  -- its condition holds. Features not listed are available from the start.
  unlocks = {
    { feature = "service.parks", at_least = { population = 500 },
      message = "Parks unlocked: the village has 500 residents." },
    { feature = "service.fire", at_least = { population = 1000 },
      message = "A fire station can now be built." },
    { feature = "service.police", at_least = { population = 2500 },
      message = "The town may now set up a municipal police." },
    { feature = "service.education_secondary", at_least = { population = 4000 }, after = { "service.fire" } },
    { feature = "transport.bus", at_least = { population = 3000, road_length_m = 20000 },
      message = "Enough people and streets for a bus line." },
    { feature = "zone.industria_pesada", at_least = { jobs = 1500 }, date = { year = 2028 } },
    -- Any rule can be a Lua function over the game's statistics.
    { feature = "service.deathcare",
      when = function()
        return game.stat("population") >= 2000 or game.stat("households") >= 800
      end },
  },

  objectives = {
    { id = "town", text = "Reach 10 000 residents by 2036", at_least = { population = 10000 },
      by = { year = 2036, month = 1, day = 1 } },
    { id = "solvent", text = "Have no debt when the town passes 5 000 residents",
      at_least = { population = 5000 }, at_most = { debt = 0 }, optional = true },
  },

  -- Scenarios can have calendar hooks too.
  on_new_year = function(date)
    if date.year == 2030 and not game.is_unlocked("transport.bus") then
      game.command("post_notification", {
        importance = "warning", area = "transport", source = "scenario",
        title = "Still no buses",
        body = "Residents are asking for public transport. Bus lines unlock at 3 000 people and 20 km of streets.",
      })
    end
  end,
}
