-- Courts and prisons as public services (issue #286; docs/design/SERVICES.md
-- "Courts and prisons").
--
-- They serve the whole city, not the homes around them: a courthouse's
-- capacity is the cases it hears a month (demand "cases"), a prison's its
-- places (demand "inmates"), both times their staffing. Cases filed by the
-- police and the rest of the justice system wait in the courts' backlog; a
-- share of the cases heard end in prison sentences, which fill the prisons'
-- places. A long backlog and overcrowded prisons lower deterrence, which
-- crime reads. A city without a courthouse (or prison) sends its cases (or
-- prisoners) to the state's elsewhere.
--
-- The categories are named after the rulesets' "courts" and "prisons"
-- entries: where the state runs them (Portugal, France, the default
-- ruleset) only god mode builds and runs them (issue #282).
-- Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "courts", name = "Courts", icon = "gavel" },
    { id = "prisons", name = "Prisons", icon = "gavel" },
  },
  services = {
    { id = "courts.courthouse", name = "Courthouse", category = "courts",
      assets = { "core.europe-services/courthouse" },
      demand = "cases", capacity = 120, staff = 160,
      upkeep = 520000, build_cost = 28000000,
      range = 20000 },

    { id = "prisons.prison", name = "Prison", category = "prisons",
      assets = { "core.europe-services/prison" },
      demand = "inmates", capacity = 400, staff = 220,
      upkeep = 700000, build_cost = 45000000,
      range = 20000 },
  },
}
