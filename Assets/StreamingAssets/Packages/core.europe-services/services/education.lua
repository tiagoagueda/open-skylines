-- Day care, primary and secondary schools as public services (issue #292;
-- docs/design/SERVICES.md "Education").
--
-- Each level is a category of its own, so a home has one building of each:
-- infants go to day care, pupils of 6 to 14 to a primary school (basic
-- education) and pupils of 15 to 17 to a secondary school. Capacity counts
-- the places; homes are served nearest first while there is room, and the
-- children of a home without a place go to school in the neighbouring towns.
--   school   points of teaching: a pupil's school quality is these points
--            times the staffing; it moves the chances of finishing basic and
--            secondary school (Schooling in Core/Services)
--   quality  points of quality of life for the homes served
-- Pupils walk to school (the catchment is by footway with issue #280).
-- Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "education.daycare", name = "Day care", icon = "baby" },
    { id = "education.primary", name = "Primary schools", icon = "backpack" },
    { id = "education.secondary", name = "Secondary schools", icon = "graduation-cap" },
  },
  services = {
    { id = "education.daycare", name = "Day care centre", category = "education.daycare",
      assets = { "core.europe-city/kindergarten" },
      demand = "infants", capacity = 80, staff = 14,
      upkeep = 28000, build_cost = 1200000,
      range = 800,
      effects = { school = 60, quality = 2 } },

    { id = "education.primary", name = "Primary school", category = "education.primary",
      assets = { "core.europe-city/primary-school" },
      demand = "primary_pupils", capacity = 300, staff = 30,
      upkeep = 70000, build_cost = 4500000,
      range = 1000,
      shelter = 150,                     -- opened as an emergency shelter (issue #358)
      effects = { school = 75, quality = 3 } },

    { id = "education.secondary", name = "Secondary school", category = "education.secondary",
      assets = { "core.europe-services/secondary-school" },
      demand = "secondary_pupils", capacity = 900, staff = 90,
      upkeep = 200000, build_cost = 14000000,
      range = 2000,
      shelter = 300,                     -- its gym and classrooms opened as an emergency shelter (issue #358)
      effects = { school = 75, quality = 3 } },
  },
}
