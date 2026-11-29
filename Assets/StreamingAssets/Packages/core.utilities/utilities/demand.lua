-- Stand-ins for buildings, placed like facilities to try the networks out: a
-- block of homes or jobs that draws water, power and the rest
-- (docs/design/NETWORKS.md). Format in Core/Utilities/UtilityContentReader.cs.
-- 'family' is the menu button a type is a variant of (Core/Utilities/UtilityFamilies.cs;
-- "retired": no menu offers it) and 'order' its place there (else the order here).
-- A copy of this is built into Core/Utilities/UtilityCatalog.cs; change both.
return {
  facilities = {
    { id = "demand.homes", name = "Homes (100 households, stand-in)", kind = "none", layer = "water_distribution", family = "utility.demand",
      role = "consumer", category = "residential", units = 100, floors = 4, size = 40 },
    { id = "demand.shops", name = "Shops and offices (200 jobs, stand-in)", kind = "none", layer = "water_distribution", family = "utility.demand",
      role = "consumer", category = "commercial", units = 200, floors = 3, size = 40 },
    { id = "demand.industry", name = "Industry (100 jobs, stand-in)", kind = "none", layer = "water_distribution", family = "utility.demand",
      role = "consumer", category = "industrial", units = 100, floors = 1, size = 60 },
  },
}
