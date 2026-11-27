-- Universities and polytechnics as public services (issue #293;
-- docs/design/SERVICES.md "Higher education").
--
-- One category, so a home's students have one place: the nearest building
-- with room for all of them. Capacity counts student places; the city's own
-- students are served first, and the room they leave is taken by students
-- from the neighbouring towns and the rest of the country
-- (HigherEducation in Core/Services). A student without a place studies
-- elsewhere, at the stand-in's quality.
--   university  points of teaching: a student's study quality is these points
--               times the staffing; it moves the chance of finishing a degree
--               (80 % elsewhere), and a degree makes a professional worker
--   quality     points of quality of life for the homes served
-- Students come by transit or car from across the city (a long range).
-- Amounts are euros (upkeep a month, build cost once): the city's share; in
-- Portugal the state pays most of a public university's running costs.
return {
  categories = {
    { id = "education.higher", name = "Higher education", icon = "landmark" },
  },
  services = {
    { id = "education.university", name = "University faculty", category = "education.higher",
      assets = { "core.europe-services/university-faculty" },
      demand = "students", capacity = 2500, staff = 320,
      upkeep = 450000, build_cost = 60000000,
      range = 8000,
      effects = { university = 85, quality = 4 } },

    { id = "education.polytechnic", name = "Polytechnic institute", category = "education.higher",
      assets = { "core.europe-services/campus-research-block" },
      demand = "students", capacity = 1200, staff = 240,
      upkeep = 260000, build_cost = 35000000,
      range = 6000,
      effects = { university = 75, quality = 3 } },
  },
}
