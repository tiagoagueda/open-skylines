-- Fiscal profiles: the money matters a ruleset does not set itself. The
-- ruleset decides the taxes (who sets them, their ranges, what reaches the
-- municipality) and the legal debt limit; a profile adds what else a
-- municipality's money depends on. Each profile names the ruleset it is for
-- (full id, "package/ruleset"); "*" is used when no profile names the ruleset
-- in force. A later package's profile for the same ruleset replaces an
-- earlier one, so a mod can retune them.
--
--   fees               per household and month: default_amount, min_amount, max_amount
--   transfers          from higher government by formula: base_per_year, per_resident_per_year
--   grants             applied for: amount, co_funding (the municipality's share of the
--                      project), deadline_months, requires (a project tag), min_population
--   bank               base_interest, risk_premium (added as debt nears the limit),
--                      max_years, overdraft_interest (all yearly rates)
--   minimum_wage_month lowest monthly wage
--   starting_cash      what a new municipality starts with (a scenario can override it)
--   state_income_tax   effective rate of the state's income tax on wages, for taxes
--                      whose base is "income_tax_collected"
--   recovery           the state's help after a disaster (issue #360): id, name,
--                      min_loss (least loss of the event for a calamity to be declared),
--                      public_share (of the city's repairs refunded), private_aid
--                      (of owners' repairs paid them), delay_days (to the first payment);
--                      without it, half the city's repairs for losses of a million, after 60 days

return {
  {
    ruleset = "*",
    fees = {
      { id = "waste", name = "Waste collection fee", default_amount = 8, min_amount = 0, max_amount = 30 },
    },
    transfers = {
      { id = "general_fund", name = "State general fund", base_per_year = 250000, per_resident_per_year = 150 },
    },
    grants = {
      { id = "urban_mobility", name = "Urban mobility fund", amount = 2000000, co_funding = 0.4,
        deadline_months = 36, requires = "transit" },
      { id = "school_building", name = "School building programme", amount = 1500000, co_funding = 0.3,
        deadline_months = 30, requires = "school", min_population = 2000 },
      { id = "water_network", name = "Water and sanitation fund", amount = 3000000, co_funding = 0.25,
        deadline_months = 48, requires = "water" },
    },
    bank = { base_interest = 0.03, risk_premium = 0.04, max_years = 30, overdraft_interest = 0.12 },
    minimum_wage_month = 870,
    starting_cash = 5000000,
    state_income_tax = 0,
    recovery = { id = "disaster_recovery", name = "Disaster recovery fund", min_loss = 1000000,
                 public_share = 0.5, private_aid = 0.0, delay_days = 60 },
  },

  -- Portugal (core.rules-portugal/portugal). Figures for 2026, rounded.
  {
    ruleset = "core.rules-portugal/portugal",
    fees = {
      -- Waste and sanitation tariffs are set by each municipality; about 10 a month.
      { id = "waste", name = "Waste tariff", default_amount = 10, min_amount = 0, max_amount = 25 },
    },
    transfers = {
      -- Fundo de Equilibrio Financeiro and Fundo Social Municipal (Lei 73/2013), roughly
      -- a fixed part and a part per resident.
      { id = "fef", name = "Financial balance fund (FEF)", base_per_year = 1500000, per_resident_per_year = 120 },
      { id = "fsm", name = "Municipal social fund (FSM)", per_resident_per_year = 20 },
    },
    grants = {
      { id = "prr_housing", name = "Recovery plan: affordable housing", amount = 5000000, co_funding = 0.0,
        deadline_months = 36, requires = "social_housing" },
      { id = "portugal2030_mobility", name = "Portugal 2030: sustainable mobility", amount = 3000000, co_funding = 0.15,
        deadline_months = 48, requires = "transit" },
      { id = "portugal2030_water", name = "Portugal 2030: water cycle", amount = 2500000, co_funding = 0.15,
        deadline_months = 48, requires = "water" },
    },
    bank = { base_interest = 0.035, risk_premium = 0.03, max_years = 20, overdraft_interest = 0.1 },
    minimum_wage_month = 920,
    starting_cash = 3000000,
    -- IRS actually collected is about 13 % of gross wages on average.
    state_income_tax = 0.13,
    -- After a calamity the state's Fundo de Emergência Municipal (Decreto-Lei 225/2009)
    -- co-funds rebuilding the municipality's own works, and the government has opened
    -- support lines for families' homes after the great fires and storms. Rounded game values.
    recovery = { id = "fem", name = "Municipal emergency fund (FEM)", min_loss = 500000,
                 public_share = 0.6, private_aid = 0.2, delay_days = 90 },
  },
}
