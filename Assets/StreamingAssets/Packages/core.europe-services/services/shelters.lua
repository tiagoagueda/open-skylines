-- Emergency shelters as public services (issue #358; docs/design/SERVICES.md
-- "Emergency shelters and evacuation").
--
-- Part of civil protection (the "civil_protection" category, also declared by
-- services/warning.lua; the ruleset's services.civil_protection owner, the
-- municipality's by default). When an area is evacuated (a warning of a
-- flood, a dam break, a tsunami or a wildfire, or the mayor's order), its
-- households drive or walk to the nearest open shelter with room outside the
-- danger; those it has no room for leave town by the nearest road out, to
-- family and friends. When the order is lifted they go home.
--   demand = "evacuees"   capacity is people taken in (cots, blankets, a
--                         canteen); it serves no homes day to day
-- Other buildings open as shelters too: a type's `shelter = <people>` (schools
-- and sports halls, as Portuguese civil protection plans use them).
-- Its model is core.europe-services/emergency-shelter. Amounts are euros
-- (upkeep a month, build cost once).
return {
  categories = {
    { id = "civil_protection", name = "Civil protection", icon = "siren" },
  },
  services = {
    { id = "civil_protection.shelter", name = "Emergency shelter", category = "civil_protection",
      assets = { "core.europe-services/emergency-shelter" },
      demand = "evacuees", capacity = 400, staff = 3,
      upkeep = 4000, build_cost = 1500000,
      range = 5000, travel = "drive" },
  },
}
