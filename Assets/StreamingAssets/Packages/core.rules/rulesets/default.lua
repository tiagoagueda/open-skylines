-- Default ruleset: a generic European municipality, loosely modelled on
-- Portuguese local government. Rates are fractions (0.0035 = 0.35 %),
-- heights in metres, floor area ratios as floor area per plot area.
-- Rulesets are data plus optional hooks; the game converts every number to
-- fixed point once, when the ruleset loads.

return {
  id = "default",
  name = "Default rules",

  -- Local elections every four years.
  election_term_years = 4,

  -- Taxes the municipality sets, within the range national rules allow.
  taxes = {
    { id = "property_residential", name = "Property tax, homes",
      default_rate = 0.0035, min_rate = 0.003, max_rate = 0.0045 },   -- per year, on assessed value
    { id = "property_business", name = "Property tax, business",
      default_rate = 0.004, min_rate = 0.003, max_rate = 0.008 },
    { id = "business_surcharge", name = "Business profit surcharge",
      default_rate = 0.01, min_rate = 0, max_rate = 0.015 },           -- on taxable profit
  },

  -- Zone types of the land-use plan. Groups: residential, commercial,
  -- industrial, mixed, agricultural, natural, protected.
  land_use_classes = {
    { id = "residential_low",    name = "Houses",                group = "residential", max_height_m = 10, max_floor_area_ratio = 0.6 },
    { id = "residential_medium", name = "Terraces and low flats", group = "residential", max_height_m = 20, max_floor_area_ratio = 1.5 },
    { id = "residential_high",   name = "Apartment blocks",       group = "residential", max_height_m = 60, max_floor_area_ratio = 3.0 },
    { id = "mixed_centre",       name = "Town centre",            group = "mixed",       max_height_m = 35, max_floor_area_ratio = 3.0 },
    { id = "commercial",         name = "Shops and offices",      group = "commercial",  max_height_m = 25, max_floor_area_ratio = 2.0 },
    { id = "industrial_light",   name = "Light industry",         group = "industrial",  max_height_m = 20, max_floor_area_ratio = 1.0, max_pollution_class = 1 },
    { id = "industrial_heavy",   name = "Heavy industry",         group = "industrial",  max_height_m = 45, max_floor_area_ratio = 0.8, max_pollution_class = 3 },
    { id = "agricultural",       name = "Farmland",               group = "agricultural", max_height_m = 10, max_floor_area_ratio = 0.05 },
    { id = "natural",            name = "Natural area",           group = "natural" },
    { id = "protected",          name = "Nature reserve",         group = "protected" },
  },

  -- Optional hook: tax owed on a base amount (in cents) at a rate. Without
  -- it the game charges base * rate. A ruleset can add allowances or
  -- brackets here, for example:
  --   tax_due = function(tax_id, base, rate)
  --     if tax_id == "property_residential" then base = math.max(0, base - 12500000) end
  --     return base * rate
  --   end,
}
