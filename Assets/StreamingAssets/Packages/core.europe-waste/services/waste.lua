-- Waste collection as a public service (issue #283; docs/design/SERVICES.md
-- "Garbage").
--
-- Every home and firm makes waste each day (about 1.3 kg a resident and
-- 0.6 kg a worker). It piles up at the building until a refuse truck from a
-- depot of the "garbage" category takes it; trucks go on rounds of many
-- stops, then bring the load back to the depot, whence it goes to the waste
-- facilities (issue #284) or, by default, is trucked out of the map at a
-- cost a tonne. Waste left lying for more than a few days harms quality of
-- life, health and land value at the building.
--   vehicles  count per depot at full staff; stops per round; capacity in kg;
--             round_range: metres from one stop to the next on a round
--   waste     points of collection cover (shown on the coverage map)
-- Amounts are euros (upkeep a month, build cost once).
--
-- Waste facilities (issue #284; docs/design/SERVICES.md "Waste facilities")
-- take the trucks' loads instead of the region (EUR 140 a tonne trucked out).
-- Each load is split into streams: 40 % recyclable, 35 % organic, 25 %
-- residual. Recycling takes the recyclables and composting the organics (up
-- to their tonnes a day; the rejects go on as residual); the residual goes to
-- the utilities' waste-to-energy plants (which make power), then landfills,
-- which fill up for good. A transfer station near the depots lets the trucks
-- unload close by and a trailer haul on, to the facilities or out of the map.
--   demand = "waste"   capacity in tonnes: in all for a landfill, a day (times
--                      the staff at work) for the others
--   waste     kind: landfill, recycling, composting, incinerator or transfer;
--             recovery: per cent of its stream recovered; fee: euros a tonne
--             paid (landfill tax); price: euros a tonne earned on what it
--             recovers; nuisance: metres around it homes smell and hear it
return {
  categories = {
    { id = "garbage", name = "Waste collection", icon = "trash-2" },
  },
  services = {
    { id = "garbage.depot", name = "Refuse depot", category = "garbage",
      assets = { "core.europe-waste/refuse-depot" },
      demand = "households", capacity = 20000, staff = 40,
      upkeep = 45000, build_cost = 2500000,
      range = 4000, travel = "drive",
      effects = { waste = 100 },
      vehicles = { count = 6, kind = "refuse", length = 10, speed = 60,
                   service_time = 40, stops = 30, capacity = 9000, round_range = 500 } },

    -- A lined landfill: half a million tonnes, some 25 years of a town of 40 000
    -- with nothing recycled. Landfill tax EUR 35 a tonne (Portugal's TGR).
    { id = "garbage.landfill", name = "Landfill", category = "garbage",
      assets = { "core.europe-waste/landfill" },
      demand = "waste", capacity = 500000, staff = 15,
      upkeep = 60000, build_cost = 8000000, range = 10000, travel = "drive",
      waste = { kind = "landfill", fee = 35, nuisance = 600 } },

    -- A household recycling centre: people's sorted waste, about 20 t a day.
    { id = "garbage.recycling_centre", name = "Recycling centre", category = "garbage",
      assets = { "core.europe-waste/recycling-centre" },
      demand = "waste", capacity = 20, staff = 6,
      upkeep = 12000, build_cost = 600000, range = 5000, travel = "drive",
      waste = { kind = "recycling", recovery = 90, price = 30, nuisance = 150 } },

    -- A materials recovery facility: sorts the recyclable stream by machine.
    { id = "garbage.sorting", name = "Materials recovery facility", category = "garbage",
      assets = { "core.europe-waste/materials-recovery-facility" },
      demand = "waste", capacity = 150, staff = 40,
      upkeep = 90000, build_cost = 9000000, range = 10000, travel = "drive",
      waste = { kind = "recycling", recovery = 80, price = 40, nuisance = 250 } },

    -- An open-air composting site for food and garden waste.
    { id = "garbage.composting", name = "Composting site", category = "garbage",
      assets = { "core.europe-waste/composting-site" },
      demand = "waste", capacity = 40, staff = 8,
      upkeep = 15000, build_cost = 1500000, range = 10000, travel = "drive",
      waste = { kind = "composting", recovery = 85, price = 10, nuisance = 500 } },

    -- A transfer station: trucks tip here, a trailer hauls on in bulk.
    { id = "garbage.transfer", name = "Waste transfer station", category = "garbage",
      assets = { "core.europe-waste/transfer-station" },
      demand = "waste", capacity = 300, staff = 12,
      upkeep = 25000, build_cost = 3000000, range = 10000, travel = "drive",
      waste = { kind = "transfer", nuisance = 300 } },
  },
}
