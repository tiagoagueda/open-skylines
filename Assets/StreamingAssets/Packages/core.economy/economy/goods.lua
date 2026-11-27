-- Goods and industries of the base game. Figures are rough European
-- averages (2026), at true scale: a worker on an arable farm grows about
-- 1 t of grain a day, a supermarket worker handles about 600 of sales.
-- Recipes are set so the value a worker adds in a day (outputs minus inputs,
-- at world prices) is near the sector's real figure: about 100 in farming,
-- 150 to 350 in most manufacturing, 500 to 900 in pharmaceuticals and oil.
--
-- Goods
--   price      world-market price per whole unit (no currency: the ruleset's)
--   mass       kilograms per unit, for freight
--   household  units one person buys a day at the reference income
--   elasticity how demand follows income (0 = not at all, 1 = in proportion)
--   necessity  order households give things up when money is short (low = last)
--   cargo      bulk, liquid, gas, general, refrigerated, vehicles (none for services)
--   icon       Lucide icon name (https://lucide.dev)
--
-- Industries (rates are units per worker per day)
--   kind       producer, retail, service (households come in), office (sells to firms)
--   land_use   land-use plan group it may stand in
--   pollution  0 (none) to 3 (heavy), checked against the land-use class
--   resource   natural resource the site needs: aggregates, clay, metal_ore,
--              oil_gas, forest, fish (sites come from the map's deposits)
--   skills     share of jobs per skill level: basic, skilled, professional, expert
--   floor_area_per_worker  square metres of premises per worker
--   hours      opening hours: open and close as hours of the day (8.5 is 08:30;
--              a close at or before the open is after midnight), days "daily",
--              "weekdays", "mon-sat", "fri,sat"... Without it: shops 9-20
--              Monday to Saturday, services 10-23 daily, offices 8-19 and
--              works 7-19 on weekdays. Workers' shifts follow them.

return {
  goods = {
    -- Primary: grown, caught, felled, quarried, pumped.
    { id = "grain",            name = "Grain",              sector = "primary", cargo = "bulk",         unit = "t",   price = 230,   mass = 1000, icon = "wheat" },
    { id = "livestock",        name = "Livestock",          sector = "primary", cargo = "general",      unit = "t",   price = 1800,  mass = 1000, icon = "beef" },
    { id = "fruit_vegetables", name = "Fruit and vegetables", sector = "primary", cargo = "refrigerated", unit = "t", price = 800,   mass = 1000, icon = "apple",
      household = 0.0004, elasticity = 0.5, necessity = 6 },
    { id = "milk",             name = "Milk",               sector = "primary", cargo = "liquid",       unit = "t",   price = 450,   mass = 1000, icon = "milk" },
    { id = "fish",             name = "Fish",               sector = "primary", cargo = "refrigerated", unit = "t",   price = 3000,  mass = 1000, icon = "fish" },
    { id = "logs",             name = "Logs",               sector = "primary", cargo = "bulk",         unit = "t",   price = 60,    mass = 1000, icon = "tree-pine" },
    { id = "aggregates",       name = "Sand and gravel",    sector = "primary", cargo = "bulk",         unit = "t",   price = 12,    mass = 1000, icon = "mountain" },
    { id = "clay",             name = "Clay",               sector = "primary", cargo = "bulk",         unit = "t",   price = 15,    mass = 1000, icon = "shovel" },
    { id = "metal_ore",        name = "Metal ore",          sector = "primary", cargo = "bulk",         unit = "t",   price = 120,   mass = 1000, icon = "pickaxe" },
    { id = "crude_oil",        name = "Crude oil",          sector = "primary", cargo = "liquid",       unit = "t",   price = 550,   mass = 1000, icon = "droplet" },
    { id = "natural_gas",      name = "Natural gas",        sector = "primary", cargo = "gas",          unit = "MWh", price = 35,    mass = 70,   icon = "flame" },

    -- Manufactured.
    { id = "food",             name = "Food",               cargo = "refrigerated", unit = "t",    price = 3000,  mass = 1000, icon = "utensils",
      household = 0.0012, elasticity = 0.3, necessity = 5 },
    { id = "beverages",        name = "Drinks",             cargo = "general",      unit = "t",    price = 1200,  mass = 1000, icon = "cup-soda",
      household = 0.0006, elasticity = 0.7, necessity = 30 },
    { id = "lumber",           name = "Lumber",             cargo = "bulk",         unit = "t",    price = 400,   mass = 1000, icon = "axe" },
    { id = "paper",            name = "Paper",              cargo = "general",      unit = "t",    price = 900,   mass = 1000, icon = "scroll-text" },
    { id = "building_materials", name = "Building materials", cargo = "bulk",       unit = "t",    price = 100,   mass = 1000, icon = "brick-wall" },
    { id = "metals",           name = "Metals",             cargo = "general",      unit = "t",    price = 900,   mass = 1000, icon = "anvil" },
    { id = "fuel",             name = "Fuel",               cargo = "liquid",       unit = "t",    price = 1000,  mass = 1000, icon = "fuel",
      household = 0.0008, elasticity = 0.6, necessity = 15 },
    { id = "chemicals",        name = "Chemicals and plastics", cargo = "liquid",   unit = "t",    price = 1500,  mass = 1000, icon = "flask-conical" },
    { id = "textiles",         name = "Textiles",           cargo = "general",      unit = "t",    price = 6000,  mass = 1000, icon = "shirt" },
    { id = "machinery",        name = "Machinery",          cargo = "general",      unit = "t",    price = 12000, mass = 1000, icon = "cog" },
    { id = "electronics",      name = "Electronics",        cargo = "general",      unit = "t",    price = 40000, mass = 1000, icon = "cpu",
      household = 0.00003, elasticity = 1.3, necessity = 65 },
    { id = "vehicles",         name = "Vehicles",           cargo = "vehicles",     unit = "item", price = 25000, mass = 1400, icon = "car",
      household = 0.00009, elasticity = 1.5, necessity = 80 },
    { id = "furniture",        name = "Furniture",          cargo = "general",      unit = "t",    price = 4000,  mass = 1000, icon = "sofa",
      household = 0.0001, elasticity = 1.3, necessity = 70 },
    { id = "consumer_goods",   name = "Household goods",    cargo = "general",      unit = "t",    price = 5000,  mass = 1000, icon = "shopping-bag",
      household = 0.0006, elasticity = 1.0, necessity = 40 },
    { id = "medicines",        name = "Medicines",          cargo = "refrigerated", unit = "t",    price = 50000, mass = 1000, icon = "pill",
      household = 0.000025, elasticity = 0.2, necessity = 8 },

    -- Services: used where they are made, never shipped.
    { id = "business_services", name = "Business services", sector = "service", unit = "h", price = 60, icon = "briefcase" },
    { id = "personal_services", name = "Personal services", sector = "service", unit = "h", price = 30, icon = "scissors",
      household = 0.12, elasticity = 1.4, necessity = 60 },
  },

  industries = {
    -- Farming, fishing, forestry and extraction.
    { id = "arable_farm", name = "Arable farm", land_use = "agricultural", floor_area_per_worker = 1500,
      skills = { basic = 0.55, skilled = 0.4, professional = 0.05 },
      inputs = { fuel = 0.03, chemicals = 0.05, machinery = 0.002 }, outputs = { grain = 1.0 }, workers = { min = 1, max = 40, start = 2 } },
    { id = "livestock_farm", name = "Livestock farm", land_use = "agricultural", pollution = 1, floor_area_per_worker = 1200,
      skills = { basic = 0.6, skilled = 0.35, professional = 0.05 },
      inputs = { grain = 0.6, fuel = 0.01, medicines = 0.0002 }, outputs = { livestock = 0.05, milk = 0.4 }, workers = { min = 1, max = 60, start = 3 },
      hours = { open = 6, close = 20, days = "daily" } },
    { id = "market_garden", name = "Market garden", land_use = "agricultural", floor_area_per_worker = 800,
      skills = { basic = 0.75, skilled = 0.25 },
      inputs = { fuel = 0.01, chemicals = 0.03 }, outputs = { fruit_vegetables = 0.2 }, workers = { min = 1, max = 80, start = 3 } },
    { id = "fishery", name = "Fishing fleet", resource = "fish", land_use = "industrial", floor_area_per_worker = 60,
      skills = { basic = 0.5, skilled = 0.5 },
      inputs = { fuel = 0.05 }, outputs = { fish = 0.06 }, workers = { min = 2, max = 120, start = 4 },
      hours = { open = 4, close = 16, days = "mon-sat" } },
    { id = "forestry", name = "Forestry", resource = "forest", land_use = "natural", floor_area_per_worker = 300,
      skills = { basic = 0.5, skilled = 0.5 },
      inputs = { fuel = 0.03, machinery = 0.002 }, outputs = { logs = 3 }, workers = { min = 1, max = 60, start = 3 } },
    { id = "quarry", name = "Quarry", resource = "aggregates", land_use = "industrial", pollution = 2, floor_area_per_worker = 1000,
      skills = { basic = 0.5, skilled = 0.45, professional = 0.05 },
      inputs = { fuel = 0.05, machinery = 0.003 }, outputs = { aggregates = 30 }, workers = { min = 2, max = 80, start = 4 } },
    { id = "clay_pit", name = "Clay pit", resource = "clay", land_use = "industrial", pollution = 2, floor_area_per_worker = 800,
      skills = { basic = 0.6, skilled = 0.4 },
      inputs = { fuel = 0.03, machinery = 0.003 }, outputs = { clay = 20 }, workers = { min = 2, max = 40, start = 3 } },
    { id = "mine", name = "Mine", resource = "metal_ore", land_use = "industrial", pollution = 3, floor_area_per_worker = 400,
      skills = { basic = 0.35, skilled = 0.5, professional = 0.12, expert = 0.03 },
      inputs = { fuel = 0.1, machinery = 0.005, chemicals = 0.05 }, outputs = { metal_ore = 6 }, workers = { min = 10, max = 800, start = 20 } },
    { id = "oil_field", name = "Oil and gas field", resource = "oil_gas", land_use = "industrial", pollution = 3, floor_area_per_worker = 600,
      skills = { basic = 0.2, skilled = 0.5, professional = 0.25, expert = 0.05 },
      inputs = { machinery = 0.03, chemicals = 0.1, fuel = 0.1, business_services = 1 }, outputs = { crude_oil = 2, natural_gas = 15 }, workers = { min = 5, max = 400, start = 8 } },

    -- Manufacturing.
    { id = "food_plant", name = "Food factory", land_use = "industrial", pollution = 1, floor_area_per_worker = 90,
      skills = { basic = 0.5, skilled = 0.38, professional = 0.1, expert = 0.02 },
      inputs = { grain = 0.5, livestock = 0.12, fruit_vegetables = 0.15, milk = 0.25, natural_gas = 0.5, paper = 0.02, business_services = 0.1 },
      outputs = { food = 0.25 }, workers = { min = 5, max = 600, start = 8 } },
    { id = "brewery", name = "Drinks maker", land_use = "industrial", pollution = 1, floor_area_per_worker = 120,
      skills = { basic = 0.45, skilled = 0.4, professional = 0.13, expert = 0.02 },
      inputs = { grain = 0.6, fruit_vegetables = 0.4, natural_gas = 1, paper = 0.1, chemicals = 0.1, business_services = 0.2 },
      outputs = { beverages = 0.9 }, workers = { min = 3, max = 300, start = 6 } },
    { id = "sawmill", name = "Sawmill", land_use = "industrial", pollution = 1, floor_area_per_worker = 150,
      skills = { basic = 0.5, skilled = 0.45, professional = 0.05 },
      inputs = { logs = 2, fuel = 0.02, machinery = 0.002 }, outputs = { lumber = 0.8 }, workers = { min = 3, max = 200, start = 5 } },
    { id = "paper_mill", name = "Paper mill", land_use = "industrial", pollution = 2, floor_area_per_worker = 150,
      skills = { basic = 0.35, skilled = 0.5, professional = 0.13, expert = 0.02 },
      inputs = { logs = 2.5, chemicals = 0.05, natural_gas = 2, business_services = 0.1 }, outputs = { paper = 0.6 }, workers = { min = 10, max = 500, start = 15 },
      hours = { open = 0, close = 24 } },
    { id = "materials_plant", name = "Building materials plant", land_use = "industrial", pollution = 2, floor_area_per_worker = 200,
      skills = { basic = 0.45, skilled = 0.45, professional = 0.1 },
      inputs = { aggregates = 8, clay = 3, natural_gas = 4, fuel = 0.03 }, outputs = { building_materials = 5 }, workers = { min = 5, max = 300, start = 8 } },
    { id = "steel_mill", name = "Steel mill", land_use = "industrial", pollution = 3, floor_area_per_worker = 250,
      skills = { basic = 0.3, skilled = 0.5, professional = 0.17, expert = 0.03 },
      inputs = { metal_ore = 2, natural_gas = 10, chemicals = 0.05, business_services = 0.1 }, outputs = { metals = 1.0 }, workers = { min = 30, max = 3000, start = 40 },
      hours = { open = 0, close = 24 } },
    { id = "refinery", name = "Refinery", land_use = "industrial", pollution = 3, floor_area_per_worker = 500,
      skills = { basic = 0.15, skilled = 0.5, professional = 0.3, expert = 0.05 },
      inputs = { crude_oil = 2.2, chemicals = 0.01, business_services = 0.2 }, outputs = { fuel = 2 }, workers = { min = 50, max = 2000, start = 60 },
      hours = { open = 0, close = 24 } },
    { id = "chemical_plant", name = "Chemical plant", land_use = "industrial", pollution = 3, floor_area_per_worker = 200,
      skills = { basic = 0.2, skilled = 0.45, professional = 0.3, expert = 0.05 },
      inputs = { crude_oil = 1.2, natural_gas = 5, business_services = 0.1 }, outputs = { chemicals = 0.8 }, workers = { min = 20, max = 2000, start = 25 },
      hours = { open = 0, close = 24 } },
    { id = "textile_mill", name = "Textile mill", land_use = "industrial", pollution = 1, floor_area_per_worker = 60,
      skills = { basic = 0.6, skilled = 0.32, professional = 0.07, expert = 0.01 },
      inputs = { fruit_vegetables = 0.05, chemicals = 0.03, natural_gas = 0.3 }, outputs = { textiles = 0.03 }, workers = { min = 5, max = 800, start = 10 } },
    { id = "machine_works", name = "Machine works", land_use = "industrial", pollution = 1, floor_area_per_worker = 100,
      skills = { basic = 0.2, skilled = 0.5, professional = 0.25, expert = 0.05 },
      inputs = { metals = 0.08, electronics = 0.001, chemicals = 0.01, business_services = 0.3 }, outputs = { machinery = 0.03 },
      workers = { min = 5, max = 3000, start = 10 } },
    { id = "electronics_plant", name = "Electronics plant", land_use = "industrial", pollution = 1, floor_area_per_worker = 50,
      skills = { basic = 0.25, skilled = 0.35, professional = 0.3, expert = 0.1 },
      inputs = { metals = 0.01, chemicals = 0.01, business_services = 0.5 }, outputs = { electronics = 0.008 },
      workers = { min = 10, max = 5000, start = 15 } },
    { id = "car_plant", name = "Car plant", land_use = "industrial", pollution = 2, floor_area_per_worker = 120,
      skills = { basic = 0.3, skilled = 0.45, professional = 0.2, expert = 0.05 },
      inputs = { machinery = 0.1, metals = 0.08, chemicals = 0.03, electronics = 0.008, textiles = 0.002, business_services = 1 },
      outputs = { vehicles = 0.08 }, workers = { min = 100, max = 10000, start = 150 } },
    { id = "furniture_workshop", name = "Furniture workshop", land_use = "industrial", pollution = 1, floor_area_per_worker = 80,
      skills = { basic = 0.4, skilled = 0.5, professional = 0.1 },
      inputs = { lumber = 0.15, textiles = 0.005, chemicals = 0.01, metals = 0.005 }, outputs = { furniture = 0.05 }, workers = { min = 2, max = 500, start = 4 } },
    { id = "goods_factory", name = "Household goods factory", land_use = "industrial", pollution = 1, floor_area_per_worker = 80,
      skills = { basic = 0.45, skilled = 0.4, professional = 0.13, expert = 0.02 },
      inputs = { chemicals = 0.03, paper = 0.02, textiles = 0.004, metals = 0.02, business_services = 0.1 }, outputs = { consumer_goods = 0.05 },
      workers = { min = 5, max = 1500, start = 10 } },
    { id = "pharma_plant", name = "Medicines factory", land_use = "industrial", pollution = 1, floor_area_per_worker = 70,
      skills = { basic = 0.1, skilled = 0.3, professional = 0.45, expert = 0.15 },
      inputs = { chemicals = 0.05, paper = 0.01, business_services = 2 }, outputs = { medicines = 0.015 }, workers = { min = 10, max = 3000, start = 20 } },

    -- Shops: buy in, sell to households.
    { id = "supermarket", name = "Supermarket", kind = "retail", land_use = "commercial", floor_area_per_worker = 40,
      skills = { basic = 0.75, skilled = 0.2, professional = 0.05 },
      sells = { "food", "fruit_vegetables", "beverages", "consumer_goods" }, sales_per_worker_day = 600, markup = 0.25,
      workers = { min = 3, max = 200, start = 8 }, hours = { open = 8, close = 21, days = "daily" } },
    { id = "general_store", name = "Department store", kind = "retail", land_use = "commercial", floor_area_per_worker = 60,
      skills = { basic = 0.65, skilled = 0.3, professional = 0.05 },
      sells = { "consumer_goods", "furniture", "electronics" }, sales_per_worker_day = 700, markup = 0.35,
      workers = { min = 3, max = 300, start = 6 } },
    { id = "pharmacy", name = "Pharmacy", kind = "retail", land_use = "commercial", floor_area_per_worker = 30,
      skills = { skilled = 0.5, professional = 0.5 },
      sells = { "medicines" }, sales_per_worker_day = 900, markup = 0.3, workers = { min = 2, max = 20, start = 3 } },
    { id = "fuel_station", name = "Fuel station", kind = "retail", land_use = "commercial", floor_area_per_worker = 80,
      skills = { basic = 0.8, skilled = 0.2 },
      sells = { "fuel" }, sales_per_worker_day = 3000, markup = 0.12, workers = { min = 2, max = 20, start = 3 },
      hours = { open = 7, close = 23, days = "daily" } },
    { id = "car_dealer", name = "Car dealer", kind = "retail", land_use = "commercial", floor_area_per_worker = 150,
      skills = { basic = 0.3, skilled = 0.6, professional = 0.1 },
      sells = { "vehicles" }, sales_per_worker_day = 4000, markup = 0.1, workers = { min = 2, max = 60, start = 4 } },

    -- Services.
    { id = "personal_service", name = "Restaurants and salons", kind = "service", land_use = "commercial", floor_area_per_worker = 25,
      skills = { basic = 0.6, skilled = 0.4 },
      inputs = { food = 0.015, beverages = 0.01, consumer_goods = 0.002 }, outputs = { personal_services = 5 }, workers = { min = 1, max = 80, start = 3 },
      hours = { open = 10, close = 23, days = "daily" } },
    -- Night venues: open late, past midnight, mostly the nights before the weekend (issue #272).
    { id = "nightlife", name = "Bars and clubs", kind = "service", land_use = "commercial", floor_area_per_worker = 30,
      skills = { basic = 0.7, skilled = 0.3 },
      inputs = { beverages = 0.03, food = 0.003 }, outputs = { personal_services = 4 }, workers = { min = 2, max = 60, start = 4 },
      hours = { open = 21, close = 4, days = "wed-sat" } },
    { id = "office", name = "Office", kind = "office", land_use = "commercial", floor_area_per_worker = 12,
      skills = { skilled = 0.35, professional = 0.5, expert = 0.15 },
      inputs = { paper = 0.002, electronics = 0.0002 }, outputs = { business_services = 3.5 }, workers = { min = 2, max = 2000, start = 5 } },
  },
}
