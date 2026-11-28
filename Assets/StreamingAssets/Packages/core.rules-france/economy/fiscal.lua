-- Fiscal profile for France (core.rules-france/france): the money matters
-- the ruleset does not set itself. Format: core.economy/economy/fiscal.lua.
-- Figures for 2026, rounded, in euros.
--
--   CGCT L2334-1 and after   dotation globale de fonctionnement (DGF)
--   CGCT L2334-32 to L2334-42  DETR and DSIL investment grants
--   Code de l'environnement L213-9-2  the agences de l'eau's grants

return {
  {
    ruleset = "core.rules-france/france",
    -- No fees: waste is paid through the TEOM, a tax in the ruleset;
    -- communes that charge a redevance (REOM) instead are the minority.
    transfers = {
      -- DGF: the dotation forfaitaire, about 100 € a resident, and the
      -- equalisation dotations (DSU, DSR, DNP), about 60 € on average.
      { id = "dgf_forfaitaire", name = "DGF, dotation forfaitaire", base_per_year = 50000, per_resident_per_year = 100 },
      { id = "dgf_perequation", name = "DGF, dotations de péréquation", per_resident_per_year = 60 },
    },
    grants = {
      -- The préfet awards them; they cover 20 to 80 % of a project, so the
      -- commune usually pays about half.
      { id = "detr_schools", name = "DETR: school buildings", amount = 600000, co_funding = 0.5,
        deadline_months = 30, requires = "school" },
      { id = "dsil_mobility", name = "DSIL: transport and mobility", amount = 1500000, co_funding = 0.5,
        deadline_months = 36, requires = "transit" },
      { id = "agence_eau", name = "Agence de l'eau: water and sanitation", amount = 1200000, co_funding = 0.5,
        deadline_months = 48, requires = "water" },
      { id = "fonds_vert_housing", name = "Fonds vert: renovating social housing", amount = 1000000, co_funding = 0.6,
        deadline_months = 36, requires = "social_housing" },
    },
    -- Long fixed-rate loans from the Banque des Territoires, the Agence
    -- France Locale and the banks; short-term cash lines (lignes de
    -- trésorerie) cost little more than the market rate.
    bank = { base_interest = 0.035, risk_premium = 0.02, max_years = 30, overdraft_interest = 0.05 },
    -- SMIC brut, 35 hours: 1 867.02 € since 1 June 2026 (2.41 % up from
    -- 1 823.03 € on 1 January; info.gouv.fr, checked 28 November 2026, issue #588).
    minimum_wage_month = 1867,
    starting_cash = 3000000,
    -- No ruleset tax has the base "income_tax_collected": communes get no share of the income tax.
    state_income_tax = 0,
    -- After a natural disaster the state's dotation de solidarité (DSEC, CGCT L1613-6)
    -- helps rebuild the commune's own roads, networks and buildings, at rates that
    -- fall with its size; private owners are covered by their insurers under the
    -- régime des catastrophes naturelles (CatNat), not by the state. Rounded game values.
    recovery = { id = "dsec", name = "Solidarity grant for local authorities (DSEC)", min_loss = 250000,
                 public_share = 0.4, private_aid = 0.0, delay_days = 120 },
  },
}
