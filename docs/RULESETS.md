# Writing rulesets and scenarios

A guide for script authors. Rulesets are the country and local rules of a
game: elections, what needs a vote, taxes, debt, the land-use plan, who
runs each service and network, and the road code. Scenarios add a starting
point, features that unlock as the game goes on, and objectives. Both are
Lua files inside a package (see [MODDING.md](MODDING.md) for packages and
the Lua sandbox).

The game ships three packages you can read as examples:

| Package | What it holds |
| --- | --- |
| `core.rules` | `core.rules/default`: the municipality runs every service and sets every tax |
| `core.rules-portugal` | `core.rules-portugal/portugal`: Portuguese local government, with the laws named; building times (RJUE), setbacks (RGEU), road, bridge and tunnel prices and the tunnel safety rules of Decreto-Lei 75/2006 |
| `core.rules-france` | `core.rules-france/france`: French communes (elections with the majority bonus, votes, taxes, debt, PLU zones, costs, road code, owners, hierarchy) and their fiscal profile |
| `core.scenarios` | `core.scenarios/river-town`: a village that unlocks services as it grows |

All three live in `Assets/StreamingAssets/Packages/`.

## Units

Scripts use the units people use; the game turns every number into fixed
point (cents, basis points, centimetres) once, when the file loads or a
hook returns, rounding half to even.

| Kind | In scripts | Example |
| --- | --- | --- |
| Rates and shares | fractions | `0.0045` is 0.45 % |
| Money | euros (the game's base money, whatever a ruleset shows: [Currency](#currency)) | `149639.37` |
| Lengths and heights | metres | `max_height_m = 25` |
| Speeds | km/h, whole numbers | `speed_limit = 50` |
| Grades | fractions | `max_grade = 0.08` is 8 % |
| Blood alcohol | grams per litre | `0.5` |
| Words | snake_case strings | `"dhondt"`, `"fewer_votes"`, `"state"` |

## A ruleset

A package lists its rulesets in `manifest.toml`:

```toml
rulesets = ["rulesets/portugal.lua"]
```

Each file returns one table. Only `id` is required; everything else has a
default. A ruleset's full id is `<package id>/<id>`.

```lua
return {
  id = "portugal",
  name = "Portugal",
  country = "PT",                  -- ISO code, or leave out for a generic ruleset; invented maps build in its regional style (design/LAND.md) and places are named in it (MAPS.md "City names")
  currency = { ... },              -- how money is shown ("Currency" below)
  description = "...",
  governance = "portugal",         -- the government hierarchy (GOVERNANCE.md); default core.rules/generic
  elections = { ... },
  approvals = { ... },
  taxes = { ... },
  tax_due = function(tax_id, base, rate, details) ... end,
  debt = { revenue_multiple = 1.5, years = 3 },
  land_use_classes = { ... },
  services = { ... },
  networks = { ... },
  traffic = { ... },
  school_calendar = { ... },
  disasters = { ... },
  on_new_day = function(date) end,
  on_new_month = function(date) end,
  on_new_year = function(date) end,
}
```

A scenario imposes its ruleset; otherwise the player picks one on the
new-game screen; otherwise `core.rules/default` applies.

### Currency

```lua
currency = { code = "EUR", symbol = "€", format = "{amount} {symbol}", price_scale = 1 },
```

How the game shows money while the ruleset is in force (`Core/Setup/Currency.cs`,
`DisplayUnits.Money`). **Display only:** every amount in the simulation, the
saves, the content files (rulesets, services, utilities, scenarios), the
scripts' API and the console's arguments stays in the base money, the euro the
game's prices are in.

| Key | Meaning |
| --- | --- |
| `symbol` | Required: 1 to 8 characters (`"€"`, `"$"`, `"kr"`) |
| `code` | Optional: the ISO 4217 code |
| `format` | Optional, at most 32 characters with one `{amount}` and the `{symbol}`: `"{symbol}{amount}"` (the default) or `"{amount} {symbol}"`. Its spaces do not break; a negative amount's sign goes before both |
| `price_scale` | Optional, default 1, above 0 and at most 1 000 000 (to 4 decimals): how many units of this currency are shown for one of the base money, as 160 for a yen ruleset. Prices keep their real-world proportions; only the numbers shown change |

The thousands and decimal separators are the player's language's. Portugal and
France show euros; the default ruleset declares no currency and shows bare
numbers. Policies' charges ("€/h" in their definition) show in the currency
too. Not scaled: the scenario editor's money fields, the console's arguments,
and amounts written into content texts (an achievement's "25 million euros").

### Elections

```lua
elections = {
  term_years = 4,
  cycle_year = 2025,                                    -- a year with an election; leave out to hold the first one term after the game starts
  window = { from = { month = 9, day = 22 }, to = { month = 10, day = 14 } },
  weekday = "sunday",                                   -- first such day in the window; leave out for the window's first day
  max_consecutive_terms = 3,                            -- 0 or left out: no limit
  mayor_from = "camara",                                -- the body whose winning list gives the mayor
  bodies = {
    { id = "camara", name = "Câmara Municipal", method = "dhondt", tie_break = "fewer_votes",
      threshold = 0,                                    -- share of votes a list needs to win seats
      majority_bonus = 0,                               -- share of seats the first list takes outright (France: 0.5)
      seats = function(electors, municipality) return electors > 50000 and 9 or 7 end },
    { id = "assembleia", name = "Assembleia Municipal", seats_from = "camara", seats_multiple = 3 },
  },
}
```

- `method`: `dhondt` (default), `sainte_lague`, `modified_sainte_lague`,
  `hare_largest_remainder`.
- `tie_break`, when two lists are level for the last seat: `fewer_votes`
  (Portuguese law, the default), `more_votes`, `lot`. Draws use the game's
  seeded random stream, so every machine gets the same result.
- `majority_bonus`: a prime majoritaire. The list with the most votes first
  takes this share of the seats (rounded up when there are more than four
  seats, down when fewer, as French law does), then every list, the winner
  included, shares the rest by `method` and `threshold`. Lists level in
  first place are settled by a seeded draw. France uses `0.5` with a
  `threshold` of `0.05` (Code électoral, L262); 0 or left out: no bonus.
- `seats` is a number, a list of brackets
  (`{ { up_to_electors = 10000, seats = 5 }, { seats = 7 } }`, the last
  with no limit), a function of the number of electors and the
  municipality's name, or `seats_from` another body times `seats_multiple`.
- A ruleset with no `elections` table may give just
  `election_term_years = 4`: one assembly of 21 seats by D'Hondt.

### What needs a vote

`approvals` maps a kind of decision to who must approve it. A decision can
have tiers by cost: the first tier whose `up_to` (euros) covers the cost
applies; the last tier has no `up_to`.

```lua
approvals = {
  budget = { by = "assembleia" },
  works  = { { up_to = 149639.37, by = "mayor" }, { by = "camara" } },
  land_use_plan_change = { by = "assembleia", consultation_days = 30, state_opinion = true },
  contested_project = { by = "assembleia", majority = "absolute", referendum_allowed = true },
  merger = { by = "state" },
}
```

- `by`: `"mayor"`, `"referendum"`, `"state"` (the player can only ask), or
  the id of an elected body.
- `majority`: `simple` (default), `absolute` (more than half of all seats),
  `two_thirds`.
- `consultation_days`: public consultation before the decision.
- `state_opinion`: a national body must give its opinion first.
- `referendum_allowed`: the player may call a local referendum instead.

The kinds of decision the game asks about are `budget`, `tax_rate`,
`fees`, `loan`, `land_use_plan_change`, `expropriation`,
`contested_project`, `works`, `service_level`, `transit_line`,
`sell_land`, `concession`, `annexation`, `merger`,
`heritage_demolition`, `policy` (putting a policy in force or repealing it, docs/POLITICS.md "Policies"; parking charges are decided as `fees` and property tax by district as `tax_rate`), `bankruptcy` (declaring the insolvent municipality
bankrupt, issue #306: left out, the mayor's body votes on a motion from
outside the mayor's side, and the mayor's own needs nothing more),
`environmental_permit` (opening a quarry, clay pit, mine, oil and gas field
or geothermal wells, issue #136, see [GEOLOGY.md](GEOLOGY.md#environmental-permits);
always contested), `agreement` (an agreement with a neighbouring
municipality or the region, issue #336, tiered by what it is worth over its
term; see "Agreements with the neighbours and the region" in
[POLITICS.md](POLITICS.md)), and
`office_appointment` and `office_dismissal`
for offices of the hierarchy marked `appointment_vote` or
`dismissal_vote` (see [GOVERNANCE.md](GOVERNANCE.md)). A kind the ruleset leaves out is the mayor's alone.
Mods may add new kinds.

#### Contested projects

`contested_projects` lists what needs the consent of those affected
(issue #315). Building one of them puts a `contested_project` decision to
the approvers above (public consultation, a vote or a local referendum,
then perhaps a court challenge, see [POLITICS.md](POLITICS.md)); nothing is
built or paid until it is enacted, and then it is built from the player's
command as it was asked. The scenario editor, the state's own work and god
mode skip it.

```lua
contested_projects = {
  "service:garbage.landfill",    -- a public service type (services/*.lua)
  "utility:power.coal",          -- a utility facility type (UtilityCatalog)
  "utility:power.gas_*",         -- a trailing * matches every name it starts
}
```

Names are `service:<service type id>` (a public service building) or
`utility:<facility type id>` (a plant, works or other utility facility);
mods may add families of their own through `ContestedProjects` in C#.
Left out, the game's list applies: the landfill, coal, nuclear and
waste-to-energy power stations and large sewage works. `{}` makes nothing
contested. Dams decide it themselves (a large dam, or one drowning homes
or much farmland, see [design/DAMS.md](design/DAMS.md)), and quarries and
mines need an `environmental_permit` instead.

#### Public works

The `works` tiers apply to what the municipality builds and pays for
(issue #323): a public service building (`PlaceServiceBuildingCommand`) or
a utility facility (`PlaceUtilityFacilityCommand`), by what the city pays
for it (its share of a shared service; nothing for a concession's or the
state's work). Within the mayor's own tier it is built at once and leaves no
proposal behind; above it the player's command becomes a `works` proposal
and is built, and paid, from its approved copy once enacted. A contested
project goes through `contested_project` instead, never both. The scenario
editor and god mode skip it. Roads, transit and the other networks are not
put to a vote yet (a drawn road's cost is only known once it is built).

### Taxes

```lua
taxes = {
  { id = "imi_urban", name = "IMI, urban property", base = "assessed_value",
    default_rate = 0.003, min_rate = 0.003, max_rate = 0.0045 },
  { id = "iva", name = "IVA", base = "sale_price", period = "transaction",
    set_by = "state", default_rate = 0.23, municipal_share = 0 },
}
```

- `set_by`: `municipality` (the default: the player sets the rate inside
  `min_rate` and `max_rate`) or `state` (`default_rate`, which the mayor
  cannot change; only god mode's state does, with `state.taxes`, inside
  `min_rate` and `max_rate`, by default 0 and 1; issue #329).
- `municipal_share`: the share of the revenue that reaches the municipal
  budget (1 for local taxes, 0 for state taxes unless given).
- `base`: what the rate applies to, for the economy: `assessed_value`,
  `taxable_income`, `taxable_profit`, `sale_price`,
  `income_tax_collected`, `room_price` (the tourist tax on hotel rooms,
  paid by the guests each night), ... A `sale_price` tax whose id has
  `transfer` or `mutation` in it, or Portugal's `imt`, is the property
  transfer tax: the buyer of a home pays it on the price (issue #275), and
  the hook's `details` say `use = "own_home"` and `own_home = true` for a
  home bought to live in.
- `period`: `year` (default), `month` or `transaction`.

Without a hook, the tax owed is `base * rate`. A `tax_due` hook can add
brackets, allowances and deductions. It gets the tax id, the base in
euros, the rate as a fraction and a `details` table of what the game knows
about the case (for example `use = "own_home"`, `dependents = 2`,
`own_home = true`), and returns euros:

```lua
tax_due = function(tax_id, base, rate, details)
  if tax_id == "imi_urban" and details.own_home and (details.dependents or 0) > 0 then
    return base * rate - 70
  end
  return base * rate
end,
```

Negative results count as 0.

### Debt

`debt = { revenue_multiple = 1.5, years = 3 }`: total debt may reach 1.5
times the average yearly revenue of the last three years. Leave it out
for no legal limit. A country with no ceiling but a prudential rule can
translate it: France watches debt against 12 years of gross savings, which
`core.rules-france` writes as `revenue_multiple = 1.8`.

Fees, transfers from higher government, grants, bank terms, the minimum
wage and starting money are not in the ruleset: a package lists them as a
fiscal profile for the ruleset (`fiscal = ["economy/fiscal.lua"]` in its
manifest; format in `core.economy/economy/fiscal.lua`, a French example in
`core.rules-france/economy/fiscal.lua`).

### Land-use plan zones

```lua
land_use_classes = {
  { id = "habitacional", name = "Espaço habitacional", group = "residential",
    max_height_m = 16, max_floor_area_ratio = 1.6, max_pollution_class = 0,
    other_use_share = 0.2, front_setback_m = 3, parking_per_100m2 = 1 },
}
```

Groups: `residential`, `commercial`, `industrial`, `mixed`,
`agricultural`, `natural`, `protected`. Zones are not exclusive:
`other_use_share` is the floor area that may go to other uses (shops under
flats). `max_pollution_class` runs from 0 (none) to 3 (heavy industry).

That short form is enough; zoning and the building generator also read a
full form (any key may be left out, and wins over the short one):

```lua
{ id = "residential_low", name = "Houses", group = "residential",
  icon = "house", colour = "#9be07a",                  -- toolbar pictogram (Lucide name), map colour
  plan = { "residential" },                            -- land-use plan classes it may be painted on
  max_height_m = 10, max_floor_area_ratio = 0.6,
  max_site_coverage = 0.4,                             -- share of the plot the building covers
  setbacks_m = { front = 5, side = 3, rear = 6 },
  plot_m = { min_frontage = 12, max_frontage = 20, min_depth = 25, max_depth = 40 },
  main_use = "housing",
  uses = { housing = { min = 0.85, max = 1 }, shops = 0.15, offices = 0.1 },  -- a number is a maximum
  parking = { per_home = 1.5, per_100m2_shops = 2, per_100m2_offices = 1.5 } },
```

Plan classes: `residential`, `commercial`, `industrial_light`,
`industrial_heavy`, `agricultural`, `natural`, `protected`, `park`,
`transport`; without `plan` a zone sits on its group's classes. Uses:
`housing`, `shops`, `offices`, `industry`, `farming`; the minimums must fit
in 100 % and the maximums must reach it. Parking keys: `per_home`,
`per_100m2_housing`, `per_100m2_shops`, `per_100m2_offices`,
`per_100m2_industry`. How long building takes is ruleset-wide:
`construction = { base_days = 120, days_per_basement_level = 25,
days_per_floor = 30, days_per_100m2 = 1 }`. Demolition has its own rates in
the same table: `demolition_base_days = 7, demolition_days_per_floor = 4,
demolition_days_per_basement_level = 6, demolition_days_per_100m2 = 0.3`
(a house two to three weeks, a six-storey block about two months, a tower
half a year). Building permits (issue #323) come before the works:

```lua
building_permits = {
  days = { { up_to_m2 = 300, days = 120 }, { up_to_m2 = 2200, days = 150 }, { days = 200 } },  -- or days = 60 for all
  fee_per_m2 = 8, min_fee = 150,                                  -- euros, per m² of floor, basements included
},
```

A private building site waits the permit's days for its gross floor area
(the first band whose `up_to_m2` it does not pass; the last band has none)
before work starts, and the application pays the municipality the fee
(budget line `fee:building_permits`, current revenue). Without the table
there is no permit step and no fee, and `base_days` should include the
licensing. See
[design/LAND.md](design/LAND.md) for how the game uses them.

### Services and networks

```lua
services = {
  health = "state",
  police = { owner = "state", municipal_option = true },   -- the town may add its own
  education_primary = { owner = "shared", municipal_cost_share = 0.4 },
},
networks = {
  power = { transmission = "state", high = "state", medium = "state", low = "municipality" },
  rail = { heavy = "state", metro = "state", tram = "municipality" },
},
```

Owners: `municipality`, `intermunicipal` (an association of municipalities
or a metropolitan authority), `state`, `shared`, `private`. The player
builds a service when the owner is the municipality, shared or
intermunicipal, or when `municipal_option` is true, and every state or
private service in god mode (permission `state.services`; the others need
`services.build` and `services.level`; a public service category takes
the owner of the entry with its id, see "Services by who runs them" in
[GOVERNANCE.md](GOVERNANCE.md)). Services and network
parts the ruleset leaves out are the municipality's. The service ids the
game uses: `police`, `fire`, `health` (clinics), `hospitals` (hospitals and their ambulances), `education_primary`,
`education_secondary`, `higher_education`, `garbage`, `parks`,
`deathcare`, `civil_protection`, `social_housing`, `post`, `courts`,
`prisons` (`social_housing`'s owner and `municipal_cost_share` decide whether the player takes buildings into social housing and the city's share of its costs; see "Social housing" in [PEOPLE.md](PEOPLE.md)). Network parts: `power` (`generation`, `transmission`, `high`,
`medium`, `low`), `gas` (`transmission`: city gate stations and high-pressure pipelines,
`distribution`: mains in the streets), `telecom` (`backbone`: fibre and telephone exchanges and cable television headends, `access`: fibre,
telephone and cable television cables, `radio`: television transmitters and mobile masts, which the player asks for wherever its owner is), `heating` (`production`: district heating plants, which the municipality may build whoever
owns the rest, `distribution`: its pipes), `water` (`sources`, `bulk`, `distribution`), `sewage` (`treatment`:
works and interceptors, `collection`: street sewers and lift stations, `storm`: storm drains,
outfalls and retention basins), `waste`, `rail` (`heavy`, `commuter`, `high_speed`, `metro`, `light_rail`, `tram`),
`transit` (`authority`, `integrated_fares`, `bus`: the buses, their depots and
stops), `parking` (`off_street`: public car parks; `street`: kerbside
parking). The player builds car parks when `parking.off_street` is the
municipality's, bus depots and stops when `transit.bus` is, and tram depots
when `rail.tram` is.

#### Rivers below dams

```lua
rivers = {
  minimum_flow = 0.1,        -- share of the river's mean flow a dam must let through (never more than comes in)
  minimum_flow_fine = 0.05,  -- euros for each cubic metre the river below went without, charged monthly
},
```

The minimum (ecological) flow below dams (issue #395, see "The reservoir
as a water account" in [design/DAMS.md](design/DAMS.md)). Fines fall on the
municipality's dams, not those the state keeps. Both keys are optional; the
values above are the game's defaults.

#### Regional utility networks

```lua
regional_networks = {
  cost_share = 0.25,  -- the municipality's share of the upkeep and running of regional bodies' lines and works
},
```

Where the `networks` table gives a layer to an `intermunicipal` body, its
lines and works cost the municipality this share of their upkeep, staff,
energy and fuel (issue #578, `UtilityRules.RegionalCostShareBp`,
`UtilityCosts.Month`). Left out: 0, the regional body recovering its costs
through what it sells (bulk water is bought by the unit at the connection).

#### Utility concessions

```lua
concessions = {
  term_years = 25,         -- how long a contract runs
  rent = 0.05,             -- share of what the concessionaire bills its customers, paid to the city each month
  service_target = 0.95,   -- least share of its connected customers it must keep served
  penalty = 0.10,          -- a month below the target: this share of that month's billing
  compensation = 0.10,     -- taking the layer back early: this share of a month's billing for each month left
  default_months = 6,      -- months in a row below the target that put it in default (0: never)
  renew = true,            -- renewed for another term at the end (never when in default); false: the layer returns to the city
},
```

The terms of a contract handing a municipal utility layer to a
concessionaire (`utility operator <layer> concession`, issue #243). A
contract keeps the terms it was signed under for its whole term. All keys
are optional; the values above are the game's defaults. See "Concession
contracts" in [design/NETWORKS.md](design/NETWORKS.md).

### Car parks, depots and stops

```lua
transport_facilities = {
  surface_parking = { cost_per_space = 2500, upkeep_per_space = 100 },
  parking_garage = { cost_per_space = 20000, upkeep_per_space = 400 },
  underground_parking = { cost_per_space = 30000, deeper_level_premium = 0.15, upkeep_per_space = 600 },
  bus_depot = { cost_per_bay = 200000, upkeep_per_bay = 6000 },
  tram_depot = { cost_per_bay = 1500000, upkeep_per_bay = 25000 },
  bus_stop = { cost = 2000, upkeep = 150 },
  bus_shelter = { cost = 12000, upkeep = 600 },
  parking_fee_per_hour = 1.00,          -- municipal car parks
  street_parking_fee_per_hour = 0,      -- the kerbs
  charging_fee_per_kwh = 0.35,          -- municipal kerb chargers, AC (7.4 and 22 kW)
  fast_charging_fee_per_kwh = 0.55,     -- DC (50 and 150 kW)
  ev_share = 0.10,                      -- private cars that are electric
  home_charger_share = 0.60,            -- electric cars with a wallbox at home
  work_charger_share = 0.25,            -- ... and a charger at work
},
```

Building costs are in euros (`cost_per_space` for each bay on a level,
`cost_per_bay` for each bus or tram a depot holds, `cost` for the whole thing);
`upkeep*` are euros a year, paid monthly. An underground car park pays
`cost_per_space` for every bay of every level, each level below the first
`deeper_level_premium` dearer than the one above (0.15: the second level costs
115 %, the third 130 %). Every entry and key is optional: what is left out
keeps the game's defaults, which are the ones above. A car parked in a
municipal car park, or on a kerb where `street_parking_fee_per_hour` is set,
pays the charge for its stay into the municipal budget (`fee:parking`).
An electric car that charges at a kerb charger pays for the energy it took,
at `charging_fee_per_kwh` on AC or `fast_charging_fee_per_kwh` on DC, into
`fee:charging`. `ev_share` is the share of private cars that are electric;
`home_charger_share` and `work_charger_share` say how many of them charge at
home or at work, so need the kerb chargers less (docs/ROADS.md, "Electric cars").

### Roads: costs and owners

Who owns each kind of road comes from the `owner` of the road classes in
`traffic.road_classes` (the first class naming a `game_class` wins; kinds no
class names keep the default: `trunk` and `motorway` the state's, the rest
the municipality's). Only the owner builds, rebuilds and removes them, and
pays: the player is the municipality, and the state only in god mode.

What roads cost is the `road_costs` table, in euros (see docs/ROADS.md for
what each price covers):

```lua
road_costs = {
  -- Per road class (local, collector, arterial, rural, footway, trunk, motorway):
  -- structure under strips that carry vehicles per m², and wear on surface upkeep.
  classes = {
    { class = "local", structure = 60, wear = 1.0 },
    { class = "motorway", structure = 110, wear = 2.0 },
  },
  footway_structure = 25,              -- under pavements, verges, medians, per m²
  surfaces = { asphalt = { cost = 45, upkeep = 1.2 }, setts = { cost = 120, upkeep = 1.0 } },   -- per m², upkeep a year
  planting = 150,                      -- street trees, per m² of planted strip
  noise_walls = 350,                   -- noise walls, per m² of wall face
  lines = { water = 450, gas = 250, fibre = 80, telephone = 60, cable_tv = 60, low_voltage = 150, medium_voltage = 300, sewer = 900, storm = 800, heating = 1800 },   -- per metre
  tram_track = 1500, tram_wire = 600,  -- per metre of track
  trolleybus_wire = 400,               -- per metre and direction
  chargers = { ac7 = 3000, ac22 = 6000, dc50 = 35000, dc150 = 90000 },   -- per charge point
  upkeep = { trees = 0.04, utilities = 0.01, track = 0.03, wires = 0.03, chargers = 0.08, noise_walls = 0.01 },   -- of the price, a year
  bulk_supply = { electricity = 0.10, water = 0.60, gas = 0.04 },   -- bought through outside connections: a kWh, a m³, a kWh
  tariffs = { electricity = 0.20, electricity_standing = 6.0, water = 1.50, sewage = 1.20, gas = 0.08, heating = 0.10 },   -- what customers pay: a kWh, a month per connection, a m³, a m³ of water, a kWh, a kWh
  demolition = { refund_days = 1, refund = 1.0, later_refund = 0, cost = 0.05 },
  rework = 0.15,                       -- rebuilding with new lanes re-lays this share of the paving
},
```

Every entry is optional and defaults to the values above (surfaces not
listed: concrete 70/0.8, calçada 90/2.5, gravel 12/1.5, dirt 4/1.0, pavers
60/1.0, grass 8/0.6; classes: collector 70/1.2, arterial 80/1.4, rural
50/1.0, footway 25/0.5, trunk 85/1.6). Within `refund_days` of building a road
gives back `refund` of its price when removed; later it gives back
`later_refund` and removal costs `cost`. `tariffs` are the utility bills
households and firms pay each month for what they used (see ECONOMY.md,
"Utility bills"); the city is paid for the networks it runs itself or
through an intermunicipal company. Portugal: the regulated low-voltage
tariff with 10 euros a month of contracted power, typical municipal water
and sanitation tariffs, the regulated gas tariff.

### Public transport

```lua
transit = {
  fares = {
    kind = "flat",              -- flat, distance or free
    single = 1.80,              -- a single ticket (the base of a distance fare)
    per_km = 0,                 -- distance fares: per kilometre ridden
    max_single = 0,             -- cap on a single (0: none)
    integrated = true,          -- one ticket covers changes within transfer_minutes
    transfer_minutes = 60,
    monthly_pass = 40.00,       -- 0: no pass
    child_max_age = 12, senior_min_age = 65,
    child_discount = 1.0, student_discount = 0.25, senior_discount = 0.5,
  },
  mode_choice = {
    value_of_time = 10.00,      -- euros an hour
    car_cost_per_km = 0.12,
    car_park_minutes = 5,
    walk_bias = 0, bike_bias = -15, car_bias = 0, transit_bias = -5,   -- minutes
    taxi_bias = -5, shared_bias = -10,   -- minutes
    ride_hail_bias = -4, car_share_bias = -8,   -- minutes (issues #422 to #424)
    own_bike_share = 0.5,       -- share of households with bicycles (everyone aged 8 to 80 in them has one)
  },
  taxis = {
    licences_per_1000 = 1.3,    -- residents
    min_licences = 2, max_licences = 0,   -- 0: no cap
    flag_fall = 3.25, per_km = 0.50, per_hour = 15.00,   -- euros
    max_wait_minutes = 15, max_pickup_km = 4,
  },
  bike_share = {
    operator = "municipal",     -- or "concession" / "authority": private, the city neither earns nor pays
    bike_unlock = 0, bike_per_minute = 0.10,          -- euros
    scooter_unlock = 0.50, scooter_per_minute = 0.15,
    scooter_max_km = 5, max_walk_m = 400,
    target_fill = 0.6, scooters_per_station = 4,
    rebalance_minutes = 60, van_capacity = 20, stations_per_van = 10,
    rebalance_per_vehicle = 1.50, vehicle_per_day = 1.50,
  },
  on_demand = {                 -- issues #422 to #424; the policies of the same names change them in play
    autonomous = "safety_operator",   -- "banned", "safety_operator" or "driverless": self-driving vehicles
    ride_hail_cap_per_1000 = -0.1,    -- ride-hailing cars per 1 000 residents; negative: no cap, 0: banned
    levy = 0,                   -- euros a ride-hailing or robotaxi trip, to the municipality
    car_share_licence = 200,    -- euros a shared car a year, to the municipality
    residents_per_km2 = 4000,   -- the area the cars serve, for waits and walks
    safety_operator_per_hour = 20.00,
    car_share_forgo = 0.2,      -- households near shared cars that keep one car fewer
    private_autonomous_from = 2035, private_autonomous_per_year = 0.03, private_autonomous_max = 0.6,
    autonomous_park_factor = 0.3,     -- parking time left with a self-driving car
    min_driver_hour = 0,        -- euros a ride-hailing driver earns at least an online hour; 0: no rule
  },
  helicopters = {               -- issue #425: flight paths over the dense town
    dense_floor_area_ratio = 1.0,     -- a 200 m cell is dense built-up from this floor area to ground
    min_clearance_m = 300,      -- least height over the tallest building of a dense area
    no_corridor = "fly_high",   -- or "refuse": where no corridor (water, main roads) goes round it
    max_detour = 1.6,           -- longest a corridor's way may be, against the straight line
    climb_rate = 5,             -- m/s, for the longer climb of flying high
  },
  operators = {
    municipal = { name = "Municipal transport company", kind = "municipal" },
    concession = { name = "Concessionaire", kind = "concession", contract = "gross_cost", price_per_km = 3.20 },
  },
  default_operator = { bus = "municipal" },
  max_wait_minutes = 30,
},
```

Fares are the same for every mode; a commuter pays a 44th of the monthly
pass a trip when that is cheaper than singles. Discounts are fractions off
the price (1.0 is free). `mode_choice` sets how people choose between walking,
cycling, driving and public transport: the biases are minutes a person would
travel longer to use the mode (a cycling country might set `bike_bias = 5`).
Operators are `municipal` (the municipality keeps the fares and pays every
cost), `concession` (a private company paid `price_per_km` a bus-km: on a
`gross_cost` contract the municipality keeps the fares, on `net_cost` the
operator does) or `authority` (a regional or state operator: the municipality
neither pays nor earns). `default_operator` names the operator new lines of a
mode get (`bus`, `trolleybus`, `coach`, `tram`, `light_rail`, `metro`,
`commuter_rail`, `heavy_rail`, `high_speed_rail`, `ferry`, `cable_car`).
People give up waiting after `max_wait_minutes`. `taxis` sets the taxi
licences the municipality issues for its population and the meter (flag
fall, per km, per hour of slow or standing time); people wait for one at most
its own `max_wait_minutes`, and a taxi comes from at most `max_pickup_km`
away (see "Taxis" in [TRANSIT.md](TRANSIT.md)). `bike_share` sets who runs
the shared bikes and e-scooters, their fares (unlock plus each started
minute), how the stations are stocked and how often vans rebalance them; and
`mode_choice.own_bike_share` how many households own bikes (everyone aged 8 to 80 in them has one, issue #177; see
"Bike and scooter sharing" in [TRANSIT.md](TRANSIT.md)). `on_demand` sets
the defaults for ride-hailing, robotaxis, car sharing and self-driving cars
before any policy (see "On-demand mobility" in [TRANSIT.md](TRANSIT.md));
the services themselves are content (core.transport's `mobility.toml`).
`helicopters` sets where passenger helicopter lines may fly over the town:
what is dense built-up, the height over it, and whether a line with no
corridor round it is refused or flies higher at a cost (see "Passenger
helicopters" in [TRANSIT.md](TRANSIT.md)). Every entry is optional; what
is left out keeps the defaults above. See [TRANSIT.md](TRANSIT.md).

### Telecommunications

The `telecom` table says when each telecommunications technology comes
into service and, with `<key>_until`, when it is switched off, as calendar
years. Lines, exchanges and masts can be built only while their technology
is in service, and what buildings get follows the game date (see
docs/design/NETWORKS.md). A technology left out keeps the game's European
default; an unknown key is an error.

```lua
telecom = {
  telephone = 1882, dial_up = 1995, adsl = 2001, adsl2 = 2005, vdsl = 2008, fibre = 2009, iptv = 2008,
  analog_tv = 1957, analog_tv_until = 2012, dvb_t = 2009,
  gsm = 1992, umts = 2004, lte = 2012, nr = 2021,
  umts_until = 2024,      -- switch 3G off (default 2025); 0 keeps it on
}
```

Defaults: `telephone` 1880, `dial_up` 1991, `adsl` 1999, `adsl2` 2004,
`vdsl` 2008, `fibre` 2007, `analog_tv` 1936 until 2012, `dvb_t` 2009,
`iptv` 2006, `gsm` 1991 until 2030, `umts` 2001 until 2025, `lte` 2009, `nr` 2019, `cable_tv`
1980, `docsis` 1998, `satellite_tv` 1989, `satellite_broadband` 2011 and
`leo_broadband` 2021.

### Rooftop solar

The `rooftop_solar` table (issue #36) says from which year households put
panels on their roofs, and the state's subsidy for medium- and low-income
households: a share of the install cost, optionally only between two years
(inclusive). The city's own subsidy is a policy the player sets in the game
(see "Rooftop solar for households" in docs/design/NETWORKS.md). Every key
is optional; an unknown key is an error.

```lua
rooftop_solar = {
  from = 2000,                 -- first year (default 2000)
  state_subsidy = 0.5,         -- the state pays half the cost (default 0: none)
  state_subsidy_from = 2020,   -- from this year (default 0: always)
  state_subsidy_until = 2023,  -- until this year (default 0: no end)
}
```

The Portuguese ruleset gives Programa de Apoio a Edifícios Mais Sustentáveis
(2020 to 2023) as half the cost.

### Railways

```lua
rail = {
  gauges = { metre = 1000, cape = 1067, standard = 1435, iberian = 1668 },   -- the gauges presets come in (mm); cape: Japan's narrow gauge (#568)
  dual_gauge = { "iberian+standard" },             -- gauges that can share a track (a third rail)
  dual_gauge_premium = 1.5,      -- dual-gauge track costs 150 % more to build and keep
  dual_gauge_max_speed = 160,    -- km/h
  third_rail_max_speed = 160,    -- km/h; kinds faster than this get no third-rail presets
  narrow_gauge_max_speed = 100,  -- km/h, track narrower than standard gauge
  narrow_gauge_min_radius = 60,  -- metres: narrow gauge may curve tighter than the kind's min_radius
  heavy = {
    gauge = "iberian",           -- a gauge name or millimetres: the kind's own gauge
    other_gauges = { "standard", "metre" },   -- other gauges offered; left out, the default (every one in gauges, and for light_rail also 900 mm, Lisbon's trams)
    overhead = { "25kV 50Hz", "3kV DC" },   -- systems offered as presets, the kind's own first
    third_rail = { "750V DC" },
    design_speed = 160,          -- km/h
    track_spacing = 4.0, cess = 1.75, mast_width = 0.6, interspace = 1.5,   -- metres
    max_grade = 0.0125, min_radius = 190,
    max_cant = 160, max_cant_deficiency = 130,   -- mm: R = 11.8 V^2 / (cant + deficiency)
    clearance = 4.8, overhead_clearance = 6.0, contact_wire = 5.5,   -- metres above the rails
    cost_per_track_metre = 3000, overhead_per_track_metre = 700, third_rail_per_track_metre = 500,
    upkeep_per_track_km = 35000, electrified_upkeep_premium = 0.2,
  },
}
```

Kinds: `light_rail`, `metro`, `commuter`, `heavy`, `high_speed`, `rack`,
`maglev` and `vacuum_tube` (trams are road lanes; rack railways #427,
maglev and vacuum tubes #420). What a kind is can be retuned too:

```lua
  maglev = {
    electrification = { "none" },   -- the electrifications its presets come in (left out: all three)
    powered_guideway = true,        -- the guideway drives the trains: no wire or third rail is checked
    level_crossings = false,        -- never across a road on the level (metro, high_speed, maglev, vacuum_tube)
    max_tracks = 2,                 -- presets of 1 to this many tracks
  },
  rack = { also_runs_on = { "light_rail", "commuter" } },   -- rack trains on adhesion track too
  light_rail = { also_runs_on = { "commuter" } },           -- tram-trains (Karlsruhe): their track joins the main line too
  metro = { joins_with = { "commuter" } },                   -- a link track the rail editor allows though no train runs on both (#433)
  vacuum_tube = { airlocks = true, available_from = 2045 },  -- calls only at stations with airlocks; offered from 2045
  -- Rack systems (#427), one rack preset each: retune or add (speed km/h, cost_premium a share of the track's price).
  rack_systems = { locher = { max_grade = 0.48, speed = 12, cost_premium = 0.8 }, abt = { max_grade = 0.25 } },
```

`max_grade` goes up to 0.5 and `design_speed` to 1200 km/h. The game makes
a railway preset for every kind, 1 to 4 tracks (up to its `max_tracks`),
no electrification, each `overhead` system and each `third_rail` system,
and each gauge (the kind's own first, the other `gauges`, then each
`dual_gauge` pair): see [design/NETWORKS.md](design/NETWORKS.md). Power
systems are written as voltage and frequency (`"25kV 50Hz"`, `"15kV
16.7Hz"`) or DC (`"3kV DC"`, `"1.5kV DC"`, `"750V DC"`). Every key is
optional; left out, the game's European defaults apply (standard gauge
everywhere; see `RailRules.Default`). Owners come from `networks.rail`.
Running sides come from the game's setup (`traffic.sides` is where the
new-game screen starts).

### Tunnels

```lua
tunnels = {
  road_max_grade = 0.05,                    -- steepest grade inside a road tunnel
  road_max_length = 25000,                  -- metres
  single_bore_two_way_max_length = 10000,   -- longer two-way roads need twin bores
  single_bore_max_lanes_each_way = 1,       -- more lanes each way: twin bores
  rail_twin_bore_from = 15000,              -- double-track lines this long get a bore per track
  lighting_from = 100,                      -- lit inside from this length
  mechanical_ventilation_from = 500, jet_fan_spacing = 120,
  ventilation_shaft_from = 4000, ventilation_shaft_spacing = 3000,
  emergency_exits_from = 500, emergency_exit_spacing = 500,
  emergency_station_spacing = 150,
  lay_by_from = 1500, lay_by_spacing = 1000,   -- two-way bores without a hard shoulder
  immersed_tube_cover = 1.5,                -- metres of backfill over an immersed tube
  subsea_rock_cover = 25,                   -- metres of rock over a tunnel blasted under water
  exit_shaft_max_depth = 30,                -- deeper single bores get an escape gallery, not stairs
  fit_out_per_metre = 4000, jet_fan_pair = 250000, shaft_head = 3000000, shaft_per_metre_deep = 30000,
  cross_passage_per_metre = 60000, exit_shaft = 800000, exit_shaft_per_metre_deep = 20000,
  escape_gallery_per_metre = 25000, lay_by = 1500000, portal = 2500000,
  upkeep_per_metre = 150,                   -- euros a year per metre of bore, before energy
  lighting_kw_per_metre = 0.05, threshold_zone_kw = 120, jet_fan_pair_kw = 60, shaft_fans_kw = 600,
  ventilation_duty = 0.15,                  -- share of the time the fans run
  one_way_speed_limit = 100, two_way_speed_limit = 80,   -- km/h inside
  no_lane_changes = true,                   -- solid lines: traffic keeps its lane in road tunnels
  headway = 1.2,                            -- time gap in road tunnels against the open road (1 to 3)
  -- Dangerous goods (ADR categories A to E) of tunnels the traffic office has not set (issue #235)
  adr_under_water = "E", adr_very_long_from = 5000, adr_very_long = "D",
  adr_long_from = 1000, adr_long = "C", adr_short = "A",
  car_fires = 1.5, lorry_fires = 8,         -- fires a hundred million vehicle-km of cars, of lorries and buses
  major_fire_share = 0.03,                  -- of lorry fires, the share that become major (A to C)
  major_fire_share_restricted = 0.01,       -- the same in tunnels closed to goods that burn fiercely (D, E)
  car_fire_closure_hours = 2, lorry_fire_closure_hours = 8,
  major_fire_damage = 200,                  -- metres of lining a major fire damages (twice without jet fans)
  fire_repair_days = 30, fire_repair_days_per_metre = 0.2, fire_repair_per_metre = 30000,
  maintenance_interval_days = 365,          -- 0: no maintenance closures
  maintenance_days_per_km = 1,              -- closed this long a km (at least a day)
}
```

Money in euros, lengths in metres. Defaults follow the EU road tunnel
directive (2004/54/EC) and the rail tunnel TSI; every key is optional. See
[TUNNELS.md](TUNNELS.md) for what each one does.

### The road code

```lua
traffic = {
  sides = { road = "right", heavy_rail = "left", light_rail = "right", tram = "right", metro = "right" },
  junction_priority = "right",          -- right, left, first_to_arrive
  roundabout_priority = "circulating",  -- circulating (entries give way), entering (the ring gives way)
  turn_on_red = "where_signed",         -- never, where_signed, kerb_side_after_stop
  pedestrian_priority_at_crossings = true,   -- at zebras; crossings without markings never give priority
  emergency_signal_preemption = true,  -- emergency vehicles turn signals green for their approach (default true)
  transit_signal_priority = true,      -- trams, and buses on bus lanes, get green held or brought forward (default true)
  tram_priority = true,                -- trams have right of way at junctions without signals (default true)
  min_driving_age = 18,
  blood_alcohol_limit = 0.5, novice_blood_alcohol_limit = 0.2,
  lorry_delivery_window = { from = 7, to = 11 },   -- hours a district's delivery window takes when turned on (issue #182)
  min_curve_radius = { [40] = 55, [60] = 130, [120] = 700 },   -- design speed (km/h) = metres
  road_classes = {
    { id = "autoestrada", name = "Autoestrada", owner = "state", urban = false, game_class = "motorway",
      speed_limit = 120, heavy_speed_limit = 90, design_speed = 120,
      max_grade = 0.04, min_clearance = 5.0, lorry_offside_ban_from = 3 },
  },
}
```

`sides` is what the new-game screen starts from; the player can still
change the side per mode. `turn_on_red` lets a vehicle facing red turn to
the near side (right where traffic keeps right, left where it keeps left)
after stopping and giving way to the traffic and pedestrians the signal
lets go: `kerb_side_after_stop` at every signal unless a sign forbids it
(US-style), `where_signed` only where a sign or flashing arrow allows it
(Portugal and the default ruleset), `never` (when left out) nowhere. A
ruleset without a `traffic` table (France, for now) never allows it.
`emergency_signal_preemption` (default true) lets emergency vehicles turn
signals green for their approach; turned off, they still go through red
with care and others still give way to them (design/TRAFFIC.md
"Junctions"). `transit_signal_priority` (default true) holds a green for
an approaching tram, or a bus on a bus lane, or ends a conflicting green
early once it has had its shortest green, within limits (trams before
buses); `tram_priority` (default true) gives trams right of way at stop and
give-way signs, roundabouts and junctions without control (design/TRAFFIC.md,
"Transit priority"). `lorry_delivery_window` (hours, decimals for minutes; `to`
before `from` runs past midnight) is the window a district gets when the
players keep lorries to delivery hours there without giving their own
(docs/TRANSIT.md, "Freight"); left out, 07:00 to 11:00. A road class without `min_curve_radius` takes
it from the table at its design speed (or the next faster speed listed);
with neither, the standard R = V² / (127 (e + f)) with e = 0.07 and side
friction f falling from 0.16 at 40 km/h to 0.09 at 120 km/h. For a class
that names a `game_class`, a road curve tighter than that radius is refused
by the road tool unless the class is `urban`; on urban streets it is built,
and cars and buses slow on it to the design speed × √(R / R_min) (never
under 15 km/h). A road signed slower than its class's design speed is held
to the radius of its own limit (the class's radius × (limit / design)²).
The road class decides who may build the road: the player builds only
municipal classes and lobbies for the others. `game_class` names the game's
own kind of road the class governs (`local`, `collector`, `arterial`,
`rural`, `motorway` or `footway`): roads of that kind are held to its
`max_grade` and `min_clearance` when built (see [ROADS.md](ROADS.md),
"Heights and slopes"). The first class naming a kind wins; collectors and
footways no class names take the local street's limits.

New roads of that kind get the class's `speed_limit`: a preset signed at
its kind's usual limit (50 km/h in town, 90 on rural and trunk roads, 120
on motorways) takes the class's instead. Presets signed otherwise (the
narrow street at 30, the expressway at 100), limits the player sets,
tunnel limits and the speeds of structures such as the Ponte 25 de Abril
keep their own, and roads already built keep theirs. Lorries, buses and
coaches keep to `heavy_speed_limit` where it is lower than the road's
limit (it defaults to `speed_limit`); a road signed lower holds for
everyone. Footways never take a class's limit. `design_speed` (defaulting
to `speed_limit`) does not change the signs: it sets the least curve radius.
`bus_stops` (true or false) says whether buses and trams may stop on roads of
that kind (the first of the two rules of a stop, [TRANSIT.md](TRANSIT.md),
"Where a bus stop may go"); left out, true except for the class whose
`game_class` is `motorway` (slip roads are motorway roads too). A road
preset's own `bus_stops` comes first ([MODDING.md](MODDING.md)).
`lorry_offside_ban_from` (2 to 8; left out or 0 for none) keeps lorries
(goods vehicles over 3.5 t) out of the overtaking lane of a road of that kind
with at least that many driving lanes one way: the leftmost where traffic
keeps right (Portugal's `autoestrada` and France's `autoroute`: 3). Routes and
lane changes for lorries then leave that lane alone (issue #166, see
design/TRAFFIC.md, "Lorries").

### Bridges

```lua
bridges = {
  viaduct_from = 6.0,        -- metres above the ground from which a road goes on a bridge
  min_span = 12, viaduct_spacing = 30, pier_margin = 2.0,   -- metres
  building_clearance = 2.5, freeboard = 1.0,                -- metres over roofs and still water
  per_metre_high = 60,       -- EUR per square metre of deck for each metre of pier height
  water_pier = 900000,       -- EUR per pier standing in water
  types = {                  -- max_span and main_span in metres, cost_per_m2 in EUR
    viaduct = { max_span = 50, cost_per_m2 = 2500 },
    girder = { max_span = 260, main_span = 80, cost_per_m2 = 3800 },
    arch = { max_span = 550, main_span = 150, cost_per_m2 = 5500 },
    cable_stayed = { max_span = 1100, main_span = 300, cost_per_m2 = 7000 },
    suspension = { max_span = 2000, main_span = 600, cost_per_m2 = 9500 },
    bascule = { max_span = 100, main_span = 60, cost_per_m2 = 12000 },   -- movable bridges (#39)
    swing = { max_span = 160, main_span = 80, cost_per_m2 = 10000 },
    vertical_lift = { max_span = 170, main_span = 100, cost_per_m2 = 13000 },
  },
  navigation = {             -- by width of water crossed: headroom and a channel free of piers
    { width = 25, clearance = 5.0, channel_share = 0.6, max_channel = 40 },
    { width = 80, clearance = 9.1, channel_share = 0.5, max_channel = 80 },
    { width = 300, clearance = 25, channel_share = 0.4, max_channel = 200 },
    { width = 1000, clearance = 45, channel_share = 0.3, max_channel = 300 },
  },
}
```

Every key is optional; the values above are the defaults (`BridgeRules.Default`).
`navigation` replaces the whole list when given. How bridges use them is in
[ROADS.md](ROADS.md), "Bridges".

### School calendar

```lua
school_calendar = {
  holidays = {                          -- schools and universities closed
    { from = "12-20", to = "01-02" },   -- "MM-DD", inclusive, may run over the new year
    { easter = -48, days = 3 },         -- days from Easter Sunday: Carnival
    { easter = -6, days = 12 },
    { from = "06-24", to = "09-13" },
  },
  day_care_closed = {                   -- day care closed (open through other school holidays)
    { from = "08-01", to = "08-15" },
  },
}
```

Weekends are always off. Each list holds at most 21 periods; a list left
out keeps the default's, and without a `school_calendar` the default closes
schools in July and August and from 24 December to 1 January, and day care
from 1 to 15 August and on 25 December and 1 January. Easter is the
Gregorian one. The day planner reads it as `SchoolCalendar.Current`
([PEOPLE.md](PEOPLE.md), "Every day: plans and trips").

### Public holidays

```lua
public_holidays = {
  { name = "New Year's Day", date = "01-01" },        -- "MM-DD"
  { name = "Good Friday", easter = -2 },              -- days from Easter Sunday
  { name = "Bastille Day", date = "07-14", festival = true },
  { name = "Memorial Day", month = 5, weekday = "monday", week = -1 },  -- week 1 to 4, or -1 for the last
  { name = "Christmas Day", date = "12-25", substitute = "next_monday" },  -- or "nearest_weekday"
  { name = "Eid al-Fitr", islamic = "10-01" },        -- Islamic "MM-DD": month 1 to 12, day 1 to 30
  { name = "Chinese New Year", chinese_new_year = 0 },  -- days from it, -20 to 60
  { name = "Saint Stephen's Day", date = "12-26", region = "Alsace-Moselle" },
}
holiday_regions = { "Alsace-Moselle" }  -- the regions and municipalities the city lies in
```

At most 64. Each needs a `name` (in English; the shipped rulesets' names are
translated with the game) and one of `date`, `easter`, or `month`, `weekday`
and `week`, or `islamic`, or `chinese_new_year`. `festival = true` marks a
day of celebrations. Left out, the game's default is New Year's Day only; an
empty list means none. Easter is the Gregorian one. `substitute` (`"none"`,
`"next_monday"` or `"nearest_weekday"`) also keeps a holiday that falls on a
weekend on a weekday. `region` ties a holiday to a region or municipality
(a municipality's own day is one such); it counts only when `holiday_regions`
lists it, and `holiday_regions` is empty when left out. `islamic` uses the
tabular Islamic calendar, so a date can be a day or two off the announced one;
`chinese_new_year` is known for 1900 to 2100. There are no years from which a
holiday counts. What a holiday does is in
[PEOPLE.md](PEOPLE.md), "Public holidays". School closures stay in
`school_calendar`.

The game's lists: **Portugal** has the thirteen compulsory holidays of the
Código do Trabalho, art. 234.º (Lei 7/2009, with the four Lei 8/2016 brought
back), without the optional Carnival Tuesday and municipal days (art. 235.º);
**France** has the eleven of the Code du travail, art. L3133-1 (as
service-public.gouv.fr, F2405, lists them), and the two of Alsace-Moselle
(art. L3134-13) for `holiday_regions = { "Alsace-Moselle" }`, without those
overseas. 25 April and 14 July are festivals.

### Calendar hooks

`on_new_day`, `on_new_month` and `on_new_year` get a `date` table
(`year`, `month`, `day`) and run on the main thread at the start of each
calendar day, after player commands. They act through `game.command`, and
they are the only place a ruleset or scenario may: it is refused while the
file is read (every package's rulesets are read at every start and load,
chosen or not), in `tax_due`, seat functions and conditions (#509). Only
the chosen ruleset's and the running scenario's hooks run.

### Disasters

How often disasters happen under the ruleset (issue #342, see
[design/DISASTERS.md](design/DISASTERS.md)), on top of the frequency the
player chose when the game started (off, or 0.1 to 5 times the realistic
rate):

```lua
disasters = {
  frequency = 1.0,                                       -- times the new-game frequency, 0 to 100
  kinds = { earthquake = 2.0, ["flood.river"] = 0.5 },   -- per disaster kind id, 0 to 100; 0 stops one
},
```

Both default to 1. The player's own choice per kind (never to very often,
on the new-game screen and in the game; issue #765) multiplies these. Disasters set off by hand in god mode
(`Cheats.GodModeDisasters`) ignore them.

### Earthquakes

The country's seismic hazard and building codes (issue #346, see
"Earthquake" in [design/DISASTERS.md](design/DISASTERS.md)):

```lua
earthquakes = {
  reference_pga = 0.15,   -- g: the 475-year shaking on rock of the national seismic code (10 % in 50 years); sets how often quakes come
  max_magnitude = 8.7,    -- the largest quake the region's faults make (4 to 9.5)
  b_value = 1.0,          -- Gutenberg-Richter: each magnitude up is this power of ten rarer (0.5 to 2)
  region_km = 300,        -- quakes are counted this far from the map (10 to 1000)
  depth_km = 15,          -- typical focal depth (1 to 100)
  codes = {               -- the building codes by the year they came into force, in year order
    { from = 1958, code = "low" },        -- "pre_code", "low", "moderate", "high"
    { from = 1983, code = "moderate" },
    { from = 2019, code = "high" },
  },
},
```

Every key is optional; without the table a game uses 0.10 g, magnitude
7.0, b = 1, 150 km, 10 km and the codes low from 1960, moderate from 1985
and high (Eurocode 8) from 2010. Buildings and bridges built (or last
renovated) before the first code have none. `core.rules-portugal` has
Lisbon's hazard and the RSCCS (1958), RSA and REBAP (1983) and Eurocode 8
(2019); `core.rules-france` metropolitan France's moderate zone and PS 69,
PS 92 and Eurocode 8 (2011).

### God mode

With the god-mode cheat (`Cheats.GodModeGovernment`, chosen when a game
starts) the player also acts as the central government. Everything a
ruleset gives to the `state` becomes the player's to build, demolish, buy
and sell: national roads and motorways, heavy rail, the national grid,
state health, police, courts and the rest (roads: `state.roads`, see
"Roads: costs and owners"). Decisions with `by = "state"`
become the player's alone. Local votes still apply, and intermunicipal and
private assets are still negotiated or bought. The exceptions to the local
votes: placing services, utility works and dams, expropriating, and listing
or delisting heritage skip contested-project consent and the other approvals
altogether. Rulesets need nothing extra
for this; the game reads it through `Rules.GodMode`, `PlayerBuilds`,
`PlayerControlsNetwork` and `PlayerApprovalFor`.

**What god mode does not lift** (decided for issue #616, and said on the
new-game screen):

- a scenario's locked features (`RulesState.IsUnlocked`), and what an
  achievement unlocks;
- co-op roles: in multiplayer the state's offices go to one player, and
  every player's permissions still hold ([GOVERNANCE.md](GOVERNANCE.md));
- track eras: a railway preset is not offered before the first year of its
  kind (or rack system) in `RailRules`; only the scenario editor offers
  everything. The "every asset at any date" cheat covers assets
  ([ASSETS.md](ASSETS.md), "Overriding dates"), not track.

## A scenario

A package lists its scenarios in `manifest.toml` and depends on the
package of the ruleset the scenario imposes:

```toml
scenarios = ["scenarios/river-town.lua"]

[dependencies]
"core.rules-portugal" = "^1.0"
```

```lua
return {
  id = "river-town",
  name = "River town",
  description = "...",
  ruleset = "core.rules-portugal/portugal",        -- imposed: the player cannot change it
  start = { year = 2026, month = 1, day = 1, money = 2000000,
            city_name = "Vila Nova do Carvalhal" },  -- optional: the city's name (MAPS.md "City names")
  pace = "month",                                  -- optional: "day", "week" or "month" per hour of play
  construction_speed = "brisk",                    -- optional: "realistic", "brisk" or "fast"
  continue_with = "scenario",                      -- after a win: "scenario" (default) or "sandbox"
  map = "maps/river-town",                         -- optional: the map it starts on (a folder with map.json)
  city = "cities/river-town.ossave",               -- optional: the starting city, built on that map

  unlocks = {
    { feature = "service.fire", at_least = { population = 1000 }, message = "A fire station can now be built." },
    { feature = "transport.bus", at_least = { population = 3000, road_length_m = 20000 } },
    { feature = "service.education_secondary", at_least = { population = 4000 }, after = { "service.fire" } },
    { feature = "zone.industria_pesada", at_least = { jobs = 1500 }, date = { year = 2028 } },
    { feature = "service.parks", condition = "population >= 500 or households >= 200" },
    { feature = "service.deathcare", when = function() return game.stat("households") >= 800 end },
  },

  objectives = {
    { id = "town", text = "Reach 10 000 residents by 2036", at_least = { population = 10000 },
      by = { year = 2036, month = 1, day = 1 } },
    { id = "solvent", text = "No debt at 5 000 residents", at_least = { population = 5000 },
      at_most = { debt = 0 }, optional = true },
  },

  asset_dates = {                       -- assets offered or withheld whatever their dates
    ["core.europe-vehicles/diesel-bus"] = "never",
    ["core.europe-transit/*"] = "1990..",
  },

  on_new_year = function(date) end,     -- calendar hooks work as in rulesets
}
```

- Every feature in `unlocks` starts locked; everything else is available.
  Sandbox games have everything unlocked. A locked tool's tooltip puts its
  rule's condition in words ([ACHIEVEMENTS.md](ACHIEVEMENTS.md) "What a
  locked thing says").
- A condition is any mix of `at_least` and `at_most` (statistics, in
  script units), `condition` (a text in the achievements' condition
  language, [ACHIEVEMENTS.md](ACHIEVEMENTS.md): comparisons with `>=`,
  `<=`, `>`, `<`, `==`, `!=` joined by `and` and `or`; a statistic nothing
  provides yet never satisfies it, while `at_least`/`at_most` read it as
  0), `after` (features that must be unlocked first), `date` (on or after)
  and `when` (a function returning true). All parts must hold. The game checks once per calendar day; each feature unlocks once.
- An objective is met when its condition holds, and missed when its `by`
  date passes first. The scenario is won when every objective that is not
  `optional` is met, and lost when one of them is missed.
- When the scenario is won or lost the game pauses and asks the player
  whether to keep playing or go back to the main menu (asking to save
  first, as leaving always does). Until they answer, unlock rules,
  objectives and the scenario's hooks wait; a saved game that was never
  answered asks again when it opens. Keeping playing after a loss makes
  the game a sandbox (everything unlocked). After a win, `continue_with`
  decides: `"scenario"` (the default) keeps the scenario's rules, so
  features still locked unlock as their rules are met; `"sandbox"`
  unlocks everything. The choice is a command (`PlayOnAfterScenarioCommand`)
  and is kept in saves (`RulesState.PlayingOn`). The question also offers a
  debrief ([UI.md](UI.md#scenario-debrief)).
- `asset_dates` overrides asset dates for this scenario: keys are
  `"package/asset"` or `"package/*"`, values `"always"`, `"never"` or dates
  (`"1950..1990"`, `"1950.."`, `"..1990"`, a side left out keeping the
  asset's own). In force from the first day and saved with the game. A
  policy's ban and the "every asset at any date" cheat come before it; mods
  and achievements after (docs/ASSETS.md "Overriding dates"). A malformed
  entry stops the scenario loading.

`pace` and `construction_speed` (issue #653) set how fast the story plays:
the new game starts with them, whatever the player had chosen, and the player
can still change both during the game. Left out, the player's choice on the
new-game screen stands. Any other word stops the scenario loading. The
words are `"day"`, `"week"`, `"month"` and `"quarter"` (3 months, 90 days, an
hour; `CalendarPace.QuarterPerHour`). River town runs at a quarter an hour,
building brisk (a house in about a month of calendar): its ten years take
about 10 hours of play at 4× and under 3 at 16× (30 and 8 hours at a month an
hour). At a quarter an hour one trip in 90 is made on the streets, as
`TripSampling` does at the other paces. The clock button and F6 cycle day,
week and month only; the quarter is chosen on the new-game screen, by a
scenario, with the console's `pace quarter` or the script command
`set_calendar_pace`. See [design/LAND.md](design/LAND.md) "Construction
speed".

A saved scenario game names its scenario (#443, save section
`scripting.scenario`), and opening it starts the scenario's script again from its package,
read with the same clock as a new start, so its unlock rules, objectives
and calendar hooks go on after a load, in single player and for every
player who joins a multiplayer game. Nothing is queued again: what it
locked, unlocked and decided is in the save's rule state. A scenario that
is no longer installed is reported and the game goes on without it.
What a script keeps in its own Lua variables between hooks is **not**
saved: keep no state of your own across days, or read it back from the
game (statistics, the date, what is unlocked), so a loaded game goes on as
one played through. Plugins' calendar hooks run after a load too (every
load loads the plugins, as a new game does), with the same caveat.

### A scenario's map and city

Without `map` the player picks the map on the new-game screen. With it,
the scenario starts on its own map and the screen's map choice is not
used (its card says "Own map"):

- `map` is a folder inside the scenario's package holding a map as
  [MAPS.md](MAPS.md) describes it (`map.json`, `layer0/`, `layers/`,
  `water/`...), or `"package.id:maps/x"` for a map in another package,
  which the scenario's package should then depend on. A missing folder or
  `map.json` stops the scenario loading. A package that is a folder is
  used where it is; a packed `.osmod` is unpacked once into
  `<persistent data>/Cache/PackageMaps/<id>-<version>/` (unpacked again
  whenever the scenario starts, so games saved on it find it).
- `city` is a save game in the scenario's own package, made on that map
  (it needs `map`). A new game starts from it rather than an empty map
  (`GameFlow.RestoreStartingCity`): everything in the city comes from the
  save, and the new game keeps its own setup (cheats, pace), editor or game
  mode, an empty timeline and nothing terraformed so far. The city goes on
  from the day it was saved on, which wins over `start`'s date. The
  scenario's locks are queued before and apply on the first tick; real
  landmarks and the existing-city import are not placed again.

Code: `Scenario.MapPath`/`CityPath`, `ScenarioContent` (finding and
unpacking them), `ScenarioPackage.TryParseReference`.

### Exporting from the scenario editor

In the scenario editor the pause menu has **Export scenario** (or the
console: `exportscenario <package.id> [name] [--nocity]`). It writes a
package to the content folder (`<persistent data>/Mods/<id>-<version>/`, so it is
listed with the scenarios straight away) and a packed copy for sharing to
`<persistent data>/Exports/<id>-<version>.osmod` (`ScenarioExporter`):

| File | What |
| --- | --- |
| `manifest.toml` | Id, name, categories Scenarios and Maps, the scenario, and a dependency (`>=` the version used) on every non-core package the game loaded |
| `maps/<id>/` | The map as it is now (`MapStorage.WriteEdited`): layer 1 folded into layer 0, so the terraforming is the new map's original ground; the category layers with their changes (land-use plan, zoning, geology, the territory), tiles that are all 0 left out; the rest of the source map's folder (water, buildings, census, climate, territory names) copied. Districts are left to the city (their names belong to it); so is the terrain detail layer, finer than a map's cells. An untouched invented map stays a generator and a seed. It is an ordinary map: copy the folder into `Maps/` to start sandbox games on it |
| `cities/<id>.ossave` | With "Start from this city": the city saved now, its map reference pointed at `maps/<id>` with layer 1 emptied (`MapChunk.Rebase`); layer changes and the detail layer stay as they were, since they read the same over the new ground |
| `scenarios/<id>.lua` | The scenario. When the editor has a draft (the Scenario panel) or was opened on an installed scenario, that scenario's Lua runs first, unchanged, as a function, and the file then sets `id`, `name`, `map`, `city` and the start date on the table it returns; otherwise a new file with an empty `objectives` and `unlocks` |

With a city the start date is the day of the export. The package is read
back as the game will (the manifest parsed, the scenario loaded with the
game's packages, its map and city found) before it replaces anything in
the content folder; exporting the same id and version again asks first.
Opening the exported scenario in the editor opens its map and city, so
work goes on from there; export the result as a new version (each
version has its own folder and games load the newest), since the open
map reads its tiles from the old one and is never replaced under it.

**A map alone** (issue #574): the same page's "The map alone, with no
scenario" (or the console: `exportmap <package.id> [name]`) writes a map
package instead (`ScenarioExporter.ExportMap`, `MapExport`): a manifest
(id, name, version, the Maps category, nothing to run) and `maps/<id>/`,
the map written as above, with no scenario and no city. Before it goes to
the content folder it is read back: the manifest must be the export's and
run no script, the package must hold exactly that map, and its `map.json`
must read as a map (`MapExport.CheckWritten`, `MapCreation.ReadListing`);
the same id and version is replaced only when asked, never the version
the open map comes from. A packed copy goes to the exports folder. The
new-game screen lists the maps of every installed community package after
the player's own, marked "(from <package>)" (`MapCreation.ListPackaged`,
`ScenarioPackage.MapFoldersIn`; a packed package's map is unpacked once into
the cache, as a scenario's is).

Not yet: exporting runs on the main thread, so folding layer 1 into a
large map (every tile of every level is written) freezes the game for a
while; and saves of a game on an unpacked `.osmod` map need the unpacked
copy in the cache (it is made again when the scenario starts).

### The scenario editor

In the scenario editor (a new game opened with "Open in the editor") the
City toolbar has a Scenario panel (`UI/Hud/ScenarioEditorPanel.cs`) with
three pages, so nobody has to write the file by hand:

- **Start**: id, name, description, the ruleset it imposes, start date and
  money (empty keeps the new-game setting), the pace and construction speed
  (`pace`, `construction_speed`; or the player's choice), and what happens
  after a win (`continue_with`).
- **Objectives**: id, text, condition, deadline (`by`), optional.
- **Unlocks**: feature, condition, message.

A condition is typed as statistics in the condition language
(`population >= 1000 and jobs >= 200`), features unlocked first
(comma-separated) and a "not before" date. The panel lists what would stop
the file loading as the player types (unknown statistics, features
`after` names that are never locked, unlocks waiting for each other in a
circle, duplicates, bad dates). **Check** writes the Lua and loads it the
way the game does; **Copy Lua** puts it on the clipboard; **Save Lua file**
writes `<persistent data>/Scenarios/<id>.lua`, ready to be listed under
`scenarios` in a package.

The model is `ScenarioDraft` (`Core/Rules/ScenarioDraft.cs`, Unity-free),
and `ScenarioLuaWriter` writes it: plain bounds joined by `and` become
`at_least`/`at_most`, anything else a `condition` text. `Scenario.ToDraft()`
reads a loaded scenario back into a draft, so opening the editor with a
scenario chosen starts from that scenario; writing a draft and loading it
gives the same draft. Lua functions (`when`, calendar hooks) cannot be
shown: the draft flags them, the panel says so, and the written file has a
comment where they were; an unlock or objective whose only condition was a
function needs one the editor can show before it can be written. The
draft is kept with the city in saves (`rules.scenario-draft`, see
[SAVES.md](SAVES.md)). Exporting a package with the map and city
(issue #73, "Exporting from the scenario editor" above) writes the same
draft with `ScenarioLuaWriter`.

### Features

Feature ids name what a scenario can lock: `service.<service id>`
(`service.police`), `transport.<mode>` (`transport.bus`, `transport.tram`,
`transport.metro`, and `transport.parking` for car parks), `utility.<network>` (`utility.electricity`,
`utility.water`, `utility.sewage`), `zone.<land-use class id>`,
`policy.<id>` and `tool.<id>` (`tool.terraform`). Systems check them with
`RulesStateAccess.IsUnlocked`.

## What scripts can call

| Function | What it does |
| --- | --- |
| `game.tick()` | The simulation tick |
| `game.date()` | `year`, `month`, `day`, `hour`, `minute` |
| `game.stat(name)` | A statistic, in script units (below) |
| `game.has_stat(name)` | Whether anything provides that statistic yet |
| `game.is_unlocked(feature)` | Whether a feature is available |
| `game.log(text)`, `print(...)` | Write to the log |
| `game.command(name, args)` | Queue a command for the next tick, like a player action |
| `game.can(name, args)` | Whether the command would be accepted now; `false` and why not ([PLUGINS.md](PLUGINS.md)) |
| `game.query(name, args)` | Read-only data: taxes, fees, loans, policies and more ([PLUGINS.md](PLUGINS.md)) |
| `game.api` | `{ version = "1", level = ... }`, the plugin API's version |
| `sortedpairs(t)` | `pairs` in a fixed key order: numbers, strings, then `false` and `true`; other keys are an error |

### Commands

| Command | Arguments | Effect |
| --- | --- | --- |
| `set_calendar_pace` | `pace`: `"day"`, `"week"` or `"month"` | Calendar time per hour of play |
| `set_tax_rate` | `tax`, `rate` | Sets a municipal tax inside the ruleset's range; state taxes refuse |
| `unlock` | `feature`, optional `message` | Unlocks a feature the scenario locked |
| `post_notification` | `title`, optional `body`, `importance` (`info`, `notable`, `warning`, `critical`), `area` (`general`, `finance`, `planning`, `transport`, `utilities`, `services`, `politics`, `environment`, `citizens`), `source` | A message on the notification timeline |
| `set_fee` | `fee`, `amount` (euros) | Sets a municipal fee inside the fiscal rules' range |
| `take_loan` | `amount` (euros), `years` | Borrows from the bank, within the debt limit |
| `repay_loan` | `loan` (its id, from the `loans` query), optional `amount` (euros; all of it when left out) | Repays a loan |
| `apply_for_grant` | `grant` | Applies for one of the fiscal rules' project grants |
| `enact_policy` | `policy`, optional `district` (0, the default, for the whole municipality), `value` | Puts a policy in force or changes its value |
| `repeal_policy` | `policy`, optional `district` | Repeals a policy there |
| `set_weather` | `weather` (`none`, `clear`, `cloudy`, `fog`, `rain`, `heavy_rain`, `snow`, `storm`, `wind`, `heat`, `cold`), optional `hours` (default 24) | Forces the weather for a while; `none` hands it back |
| `build_road` | `from`, `to` (places `{ x, z }`, metres, with `y` optional: the ground's height when left out), optional `via` (a place the road bends towards); at most 2 km, ends at least 1 m apart | Builds a road of the default kind, as the road tool does: graded, priced and paid by its owner |
| `zone` | `at` (a place), `radius` (1 to 1000 m), `zone` (a zone id of the ruleset, or `"none"`) | Paints a zone, or removes zoning, where the land-use plan allows it |
| `place_service_building` | `service` (a service type id or an asset's full id), `at` (a place), optional `yaw` (degrees, -360 to 360) | Places a service building as the service tool does; a contested one goes to politics first (from the rules it is already approved) |
| `demolish_building` | `at` (a place) | Starts pulling down the building or site standing there; a protected historic building goes to a vote |

A command with bad arguments stops the script with a message saying what
is wrong. From rulesets and scenarios these changes are the rules' own: no vote,
never refused by an office. From a plugin they go through politics and the
offices like the player's, and `unlock` is not available
([PLUGINS.md](PLUGINS.md)).

### Statistics

| Name | Unit in scripts | Meaning |
| --- | --- | --- |
| `population` | people | People living in the municipality |
| `households` | households | Households living in the municipality |
| `electors` | people | Residents old enough to vote in local elections |
| `jobs` | jobs | Jobs in the municipality, filled or not |
| `workers` | people | Residents with a job anywhere |
| `unemployed` | people | Residents looking for work |
| `buildings` | buildings | Finished buildings |
| `homes` | dwellings | Dwellings in finished buildings |
| `road_length_m` | metres | Length of road (every owner) |
| `transit_lines` | lines | Public transport lines of every mode |
| `bus_lines` | lines | Bus, trolleybus and coach lines |
| `tram_lines` | lines | Tram and light rail lines |
| `metro_lines` | lines | Metro lines |
| `rail_lines` | lines | Commuter, main-line and high-speed train lines |
| `ferry_lines` | lines | Ferry lines |
| `districts` | districts | Districts drawn on the map |
| `player_is_mayor` | 0 or 1 | 1 while the player's party holds the mayor's office |
| `mayor_terms` | terms | Terms in a row the player's party has held the office (0 out of office) |
| `promises_kept` | promises | Promises the player's party made and kept |
| `money` | euros | The municipality's cash |
| `debt` | euros | Outstanding loans |
| `monthly_income` | euros | Income over the last full month |
| `monthly_spending` | euros | Spending over the last full month |
| `approval` | fraction | Share of residents who approve of the mayor |
| `unemployment_rate` | fraction | Unemployed as a share of the labour force |
| `power_supplied` | fraction | Share of electricity demand met |
| `water_supplied` | fraction | Share of drinking water demand met |
| `sewage_collected` | fraction | Share of wastewater the sewers carry away |
| `sewage_treated` | fraction | Share of collected sewage treated rather than spilled |

A statistic no system provides yet reads 0, and `game.has_stat` says
false. Naming a statistic that does not exist is an error, so typos show
up when the file loads.

## For the game's own systems (C#)

Other systems read the rules in force through `Rules.Current`
(`Assets/OpenSquare/Scripting/Ruleset.cs`) and the rule state of the
saved game through `RulesStateAccess` (`Core/Rules/RulesState.cs`).

| System | Calls |
| --- | --- |
| Economy and budget | `Tax(id)`, `TaxDue(...)`, `Debt.LimitCents(...)`, `RulesStateAccess.TaxRateBp(...)`, `SetTaxRateCommand` |
| Politics | `Elections.NextElection(...)`, `SeatsFor(...)`, `AllocateSeats(...)` (or `SeatAllocation.Allocate`), `ApprovalFor(action, cents)` |
| City services | `Service(id).Owner`, `.PlayerBuilds`, `.MunicipalCostShareBp` |
| Utilities, rail, roads | `NetworkOwner(network, part)`, `PlayerControlsNetwork(network, part)`, `RoadClass(id).Owner`, `.PlayerBuilds` |
| Anything the player is about to decide | `PlayerApprovalFor(action, cents)` (god mode turns state decisions into the player's) |
| Traffic | `Traffic.Sides`, `JunctionPriority`, `RoundaboutPriority`, `TurnOnRed`, `RoadClass(id).SpeedLimitCmPerS`, `MaxGradeBp`, `MinCurveRadiusCm` |
| Zoning | `LandUse(id)` |
| Any tool or building | `RulesStateAccess.IsUnlocked(entityManager, Features.Police)` |
| Disasters | `Ruleset.DisasterFrequency`, `DisasterKindFactor(id)`; the game reads `Core.Disasters.DisasterRules.Current` |
| Owners of statistics | `RuleStats.Register("population", () => count)` in `OnCreate`, `Unregister` in `OnDestroy` |

A scenario starts with `GameContent.StartScenario(requests, "package/id",
errors)`, which imposes its ruleset and queues the command that locks its
features; `ScenarioSystem` then checks its unlocks and objectives once per
calendar day. Politics ([POLITICS.md](POLITICS.md)) puts a vote, a
consultation or a referendum behind `ApprovalFor` wherever the ruleset
asks for one.

## Testing a ruleset

`Assets/OpenSquare/Tests/EditMode/RulesetTests.cs` loads every shipped
package, checks that they resolve and that every scenario's ruleset is
shipped, and tests the two rulesets and the example scenario. Copy its
patterns for your own package: `Ruleset.FromSource(packageId, source,
chunkName, clock)` and `Scenario.FromSource(...)` load a file without a
game, and `RuleStats.Register` stands in for the systems that provide
statistics.
