-- Cemeteries and crematoria as public services (issue #291;
-- docs/design/SERVICES.md "Deathcare").
--
-- One category, "deathcare", the ruleset's services.deathcare entry (Portugal:
-- the municipality's). They serve the whole city, not homes in reach: their
-- hearses (vehicles) collect the deceased from their homes, nearest free
-- hearse first, and bring them back to be buried or cremated there (or at the
-- nearest building with room; else kept in the cold room until one has).
--   demand = "graves"      capacity is graves; they fill up for good, so a
--                          full cemetery needs another one beside it
--   demand = "cremations"  capacity is cremations a month, times the staff
--                          at work
-- The deceased left at home lower satisfaction and health nearby. A city with
-- neither leaves its dead to the region's undertakers, as before.
-- A town of 10 000 has about 110 deaths a year: one cemetery lasts it some
-- twenty years without a crematorium.
-- Amounts are euros (upkeep a month, build cost once).
return {
  categories = {
    { id = "deathcare", name = "Deathcare", icon = "flower" },
  },
  services = {
    { id = "deathcare.cemetery", name = "Cemetery", category = "deathcare",
      assets = { "core.europe-services/cemetery" },
      demand = "graves", capacity = 2500, staff = 4,
      upkeep = 9000, build_cost = 1200000,
      range = 5000, travel = "drive",
      vehicles = { count = 1, kind = "car", length = 5.2, speed = 90,
                   service_time = 1200, asset = "core.europe-vehicles/estate" } },

    -- No model of its own yet: placed as a plain building.
    { id = "deathcare.crematorium", name = "Crematorium", category = "deathcare",
      demand = "cremations", capacity = 150, staff = 8,
      upkeep = 30000, build_cost = 3000000,
      range = 5000, travel = "drive",
      vehicles = { count = 2, kind = "car", length = 5.2, speed = 90,
                   service_time = 1200, asset = "core.europe-vehicles/estate" } },
  },
}
