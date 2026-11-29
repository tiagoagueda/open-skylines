# Economy

How the economy is built: goods, firms, households, trade, labour and the
municipal budget. The design it follows is in
[design/ECONOMY.md](design/ECONOMY.md); console commands are in
[COMMANDS.md](COMMANDS.md).

## Shape

Hybrid, as decided. Inside the governed municipality every firm is an agent
with its own stock, prices, workers and cash, and every household earns and
shops. Outside it, **regions** (the outside world, and neighbouring districts)
are summed markets: each buys and sells every good at its own price up to a
daily limit, lends workers who commute in and employs residents who commute
out. They trade with the city only
through **external links**: roads and rail lines that leave the map, and
ports' sea lanes and airports' air routes (see "Sea lanes and air routes").

```mermaid
flowchart LR
  HH[Households\npeople model] -- wages --> HH
  F1[Producers] -- shipments --> F2[Producers]
  F1 -- shipments --> R[Shops]
  R -- purchases --> HH
  S[Services] -- visits --> HH
  O[Offices] -- business services --> F1
  F1 -- exports via link --> X[Regions]
  X -- imports via link --> F1
  X -- in-commuters --> F1
  HH -- out-commuters --> X
  F1 & HH -- taxes, fees --> B[Municipal budget]
  G[Higher government] -- transfers, grants --> B
  K[Banks] -- loans --> B
```

## Units

Everything is a whole number, so every machine computes the same city
(`Core/Economy/EconomyMath.cs`):

| Quantity | Unit |
| --- | --- |
| Money | cents (`long`) |
| Goods | milli-units: 1 t = 1000 (a kilogram), 1 h of service = 1000 |
| Prices | cents per whole unit (per tonne, hour, item) |
| Rates and shares | basis points (100 = 1 %) |
| Positions | whole metres on the map |

Decimal numbers in content files and rulesets become fixed point once, when
they load (halves round to even).

## Time

`EconomySystem` (Simulation) calls `EconomyWorld.Step` every tick; the world
does its work once per **calendar hour**:

- **Every hour**: deliveries that arrived; then a 1/24 slice of firms
  (by id) produce a day's output, restock their inputs and export surplus,
  and a 1/24 slice of households do their daily shopping. Slicing spreads
  trips and shipments over the day, as the traffic thread will see them.
- **Every day**: prices adjust to stock (or, for services, to how much of
  the day's capacity sold); the labour market matches job seekers to
  vacancies.
- **Every month**: wages (net of local income tax), rents, business taxes,
  household property tax and fees; each firm reviews last month and grows,
  shrinks, moves or closes; wages follow supply and demand; new firms are
  founded; the budget closes the month (transfers, upkeep, loan instalments,
  grants, the debt limit).

At 1 day per hour a calendar hour is 2.5 real
minutes; at 1 month per hour (a new game's default) it is 5 seconds. A shipment takes the time a
lorry or train really needs, in calendar time.

## Goods and industries

Content, not code: package `core.economy` lists `economy = ["economy/goods.lua"]`
in its manifest, and mods add goods and industries the same way (their own
`economy` files, loaded in package order; an id defined twice is an error).
The format is documented at the top of that file and in
`GoodsContentReader`. The base game has 34 goods (11 primary, 15
manufactured, 8 services, 3 of them private alternatives to public services)
and 38 industries:

- **Producers** turn inputs into outputs at a rate per worker and day;
  primary producers need a natural **resource** at their site (aggregates,
  clay, metal ore, oil and gas, forest, fish).
- **Retail** buys goods in and sells them to households with a markup, up to
  what its staff can handle in a day.
- **Services** (restaurants, salons) make hours of service households come in
  for; private schools, clinics and security firms are services households
  subscribe to (see "Private services"); **offices** make business services firms buy. Services are never
  stored or shipped: what does not sell today is lost. **Bars and clubs**
  (`nightlife`) are the night venues: a service open 21:00 to 04:00 from
  Wednesday to Saturday night. **Hotels** are services too: they let rooms
  (`lodging`, a night) to guests from outside (see "Hotels and tourism").

Recipes are calibrated so the value a worker adds in a day (outputs minus
inputs at world prices) is near the real figure for the sector (about 100 in
farming, 150 to 350 in most manufacturing, 500 to 900 in pharmaceuticals and
oil), so profits, wages and taxes come out in sensible proportions.

## Trade

A buyer takes the cheapest **delivered** offer: a local firm's price plus
freight from its site, or a region's price plus freight from the link the
goods come in by. Freight costs a handling charge plus a rate per tonne and
kilometre by mode (road 0.12, rail 0.05, sea 0.02, air 1.50, pipeline 0.02),
over the straight distance times 1.3. These are the outside carriers' rates;
on the road a local haulier may carry the goods for less (see "Hauliers"). Air carries only goods worth 20 or more
a kilogram; pipelines only liquids and gas. Business services from outside
need no link (remote work).

Goods leave the seller when the buyer pays and reach the buyer when the
carrier reports them delivered. Producers with more than six days of output
in stock export through the link that pays best. A producer never asks more
locally than the import price when a link exists.

Households buy each consumer good daily: an amount per person (from the
content) scaled by income with the good's elasticity, at the shop within
6 km with the best price, counting 5 % per kilometre of the way. When money is
short they give things up in order of necessity. What no local shop has is
bought outside (a neighbouring town, online) at a markup: the money leaves,
and the purchase shows as room for a local shop.

A household whose shopping trip goes to a shop today buys there
(issue #303): every good that shop offers and has in stock, at its price, so the
sale, the stock taken and the revenue land on the firm the person went to;
goods it does not sell are bought as above. Each hour, before the slice
shops, the economy reads the planned shopping trips from the people model
(`IShoppingTrips`, an optional interface of the household directory beside
`IWorkShifts`; `HouseholdDirectory` reads the day's saved schedule, leaving
out visitors from outside) and keeps the first per household whose
destination is that firm's premises (a trip to the household's stand-in
shops is passed over). The trips are saved with the schedule, so nothing new
is saved and a loaded game buys where the one never saved did. A household
without a trip today (no shopping trip planned, kept in by the weather or
illness, or not in the trip sample at faster paces, see
[PEOPLE.md](PEOPLE.md)) buys at the economy's own pick; a city without shops,
or a directory without trips (the stand-ins, tests), is unchanged. Code:
`EconomyWorld.ReadShoppingTrips` and `TripShop` (`Core/Economy/TripVenues.cs`).

### Sea lanes and air routes (issue #223)

Beside the roads and railways at the map edge, ports and airports link the
city to the outside world (region 0 only, never a neighbour). The ports
(#213) and airports (#219) report themselves as `PortSite`s and
`AirportSite`s through `ISeaAirSites`, set on the traffic's external
connections (`RoadExternalConnections.Sites`; `FixedSeaAirSites` stands in
for tests). Code: `Core/Economy/SeaAirLinks.cs`,
`Simulation/Traffic/SeaAirConnections.cs`.

- **Sea lanes.** A port is a sea link only when its sea reaches the map
  edge: on a grid of the map (cells of 32 m up to 400 to a side) whose cells
  are sea where the fixed water stands at sea level, the lane starts in the
  first sea cell within 300 m of the quay and goes breadth-first over the sea
  to the nearest edge cell (`SeaLanes.TryFindExit`). A port on a lake or a
  bay closed off from the edge has none. The link stands at the port's quay
  (goods land there); the lane's exit is only shown on the map. Each cargo
  berth carries 3 000 t a day both ways (`SeaLinkCapacity`), each ferry or
  cruise berth brings 2 000 passengers a day.
- **Air routes.** An airport is an air link at its terminal. Its longest
  runway says what lands there (`AirLinkCapacity`): from 800 m regional
  turboprops (40 movements a runway a day, 50 seats, 200 kg of cargo each),
  from 1 800 m narrow-body jets (150, 150 seats, 1 t), from 2 800 m
  wide-bodies too (300, 200 seats, 3 t); a shorter strip or a heliport is no
  link. Half the movements land, 80 % full; the terminals may take fewer.
  Only goods worth 20 or more a kilogram fly.
- **What they carry.** Freight follows the trade rules above: by sea at
  0.02 a tonne-kilometre, bulk and containers often go by the port. The goods
  go by cargo ship between the port and the open sea, wait at the port for a
  ship and are worked by its cranes (issue #216, see "Cargo ships" in
  [TRANSIT.md](TRANSIT.md)). The
  passengers who can come by a port or airport are kept as the link's
  `CommutersPerDay`, but they are travellers, not in-commuters (no
  in-commuter comes by sea or air). Hotel guests come by them (see
  [PEOPLE.md](PEOPLE.md), "People from outside"): with a port or airport,
  `OutsideVisitors.PickKind` for those who stay adds 7 shares by sea and 33
  by air to road 70, rail 20 and coach 10, and the party lands at the port or
  airport nearest its hotel and goes on without a car. Day visitors and fans
  still come by land.
- Ids: road links from 0, railways from 2^20, sea links from 2 × 2^20, air
  links from 3 × 2^20, each in position order. Links are a view of the
  networks, saved with the economy as before; nothing new is saved.

### Hauliers (issue #301)

Freight firms are agents too. An industry with a `fleet` in the content (the
base game's `haulier`: a depot with 0.25 vans, 0.3 rigid lorries and 0.25
articulated lorries per worker, `Core/Economy/Hauliers.cs`) runs that many
vehicles (rounded, at least one) and sells `haulage`, a service by the
thousand tonne-km (world price 120: the outside road rate of 0.12 a tonne-km).

- **Jobs.** Each road shipment a city firm pays for (a local purchase, or
  the leg between a road link and the firm) goes to the local haulier that
  quotes least, handling plus its price per tonne-km over the route, at no
  more than the outside rate, and whose vans and lorries can be at the
  seller's door within 12 hours; at the same price, the one there first.
  The shipment is split into vehicle loads as the traffic splits it
  (`Deliveries.Split`), and each load goes on the vehicle free soonest that
  takes it (the smallest on a tie): out from the depot to the pickup,
  loaded to the delivery (30 minutes of loading plus the trip), and back to
  the depot, at 40 km/h over the straight distance times 1.3.
- **Delays.** The goods leave when the last vehicle is at the door (in the
  economy's hour in which it arrives before the half hour); until then the
  shipment waits, sold and counted as on its way. A busy or distant fleet
  makes deliveries late; one booked 12 hours ahead turns the job down.
- **Money.** The payer is charged the haulier's quote (and gets back what
  it saves on the outside rate); the haulier takes it as sales, and the
  tonne-km count as its haulage sold, so its price moves with how much of a
  day's capacity (2 000 tonne-km a worker) sold, and it grows, shrinks or
  closes like any office. When no local haulier takes a job, outside
  hauliers carry it at the outside rate: the money leaves the city and
  counts as haulage bought outside, which is room for a new haulier.
- **Reading.** `EconomyWorld.FleetOf(firm)` gives a haulier's vehicles, when
  each is free, and its jobs, loads, tonne-km and waiting; `IsWaitingForVehicles`
  and `ShipmentsWaitingForVehicles` the shipments not yet collected;
  `HaulsByLocalHauliers` and `HaulsByOutsideHauliers` the totals.

### Oil pipelines (issue #255)

Crude oil and refined fuel can go by pipeline instead of by tanker lorry
(`Core/Economy/OilPipelines.cs`). A good's `pipeline` in the content says
which lines carry it: `"crude"` for `crude_oil`, `"products"` for `fuel` (only
liquids and gases may have one). Natural gas has its own grid (the utilities'
gas network), not these lines.

- **Laying.** A pipeline is straight segments between map points, of three
  kinds: crude oil 300 mm (8 000 t a day, about 60 000 barrels), crude oil
  600 mm (40 000 t a day) and oil products 250 mm (5 000 t a day). A new end
  within 25 m of an end of a line of the same product joins it; segments
  sharing ends make a **network**, as wide as its narrowest segment, named by
  its first segment's id. Crude and products lines never join. The oil
  companies build and pay for them; the city grants the route
  (`BuildOilPipelineCommand`, `RemoveOilPipelineCommand`, needing
  `planning.land_use_plan`; the `pipeline` console command lists, lays and
  takes out lines).
- **Who is on it.** Premises within 250 m of a network's end or joint are on
  it: an oil field, a refinery, a chemical plant, a fuel station. A line is
  reached at its ends and joints, not along it (there are no taps midway).
- **Trade inside the city.** When a seller and a buyer of a good are on the
  same network of its product and it has room today, the good goes through it
  at the pipeline rate (0.02 a tonne-km, against 0.12 by road) with no lorries
  (traffic counts it arriving at 8 km/h over the straight line times 1.3, in
  one part); otherwise by road as before.
- **Tank farms** (issue #428). A sea shipment of crude or fuel lands at a
  tanker jetty; when a network reaches the jetty's gate (its tank farm)
  and the firm, its land leg goes through the pipeline instead of by tank
  lorry, booked on the same daily capacity (see "Tankers and their
  terminals" in [TRANSIT.md](TRANSIT.md)).
- **Outside connections.** An end within 40 m of the map edge links the
  network to the outside world: an external link of mode pipeline (ids from
  2^24: 2^24 + segment id × 2 + end) with the network's capacity, which
  imports and exports its product only, and only for premises on that
  network. A network's daily capacity is shared by the trade inside the city
  and its links: what goes through either is booked on it.
- **Saved** in its own section, `economy.pipelines` (version 1, Order 173):
  the segments, the next id, the version (so a loaded economy does not read
  its links again), what each network moved today and the total carried. A
  save without it has no pipelines. The links are a view, saved with the
  economy as before.

### Neighbouring municipalities (issue #304)

Each neighbouring municipality around the governed one (the coarse
neighbours of issue #334, `NeighbourSet`) is a trade region of its own,
next to region 0, the outside world. `EconomySystem` hands their figures to
`EconomyWorld.SyncNeighbours` whenever they move on (once a game month),
the territory changes, or a game starts or loads; nothing until the
neighbours are first seeded. Per region:

- **Limits from its size.** Per good, a person's daily need (as for the
  demo's neighbouring town: at least 1 milli-unit) times *residents + 2 x
  jobs* is what it buys from the city a day, and times *2 x jobs* what it
  sells: its households and firms buy, its firms sell. It lends 1.2 %, 1.4 %,
  0.7 % and 0.2 % of its residents as in-commuters by skill level (those
  already working in the city stay counted when its size changes), asking
  the city's going wage less 0.1 % per tenth of a percent of unemployment
  above 6.5 % (up to 10 % less, or more where work is plentiful). It buys
  and sells at world prices.
- **Links nearest it.** Where it lies is its anchor
  (`NeighbourAnchors.Find`): the middle of its land along the map edge,
  sampled every 50 m just inside the edge on the territory layer, or the
  middle of its land on the map if it does not reach the edge. Every road
  and railway to the outside world also leads to the neighbour whose anchor
  is nearest it; a neighbour nearest to none still trades through the road
  or railway nearest its anchor (`ExternalLink.Regions`). Ports, airports
  and pipelines lead only to the world. A link's freight and commuter
  capacity is shared by everyone it leads to.
- **Nearer than the world.** At the same delivered price, a neighbour sells
  to and buys from the city before the world market does; past its daily
  limits, trade goes to the world.

Region ids never move: a neighbour gets its region the first time it is
seen and keeps it. A region whose municipality is no longer in the summed
set (one a player or AI mayor came to govern, issue #305) keeps its id, so
in-commuters saved with it still point at it, but its limits and commuters
drop to nought, it offers no jobs to out-commuters (those working there are
laid off from the last hired) and no link leads to it any more; its land is
then simulated in full (see "Governed neighbours" in
[PEOPLE.md](PEOPLE.md)). Summed again, it gets the same region back, scaled
from its figures. Syncing the same figures changes nothing, so a loaded game
trades exactly as the saved one.

## Weather

Farms make less in downpours, snow, hard frost, storms and great heat, and
households buy fewer non-essentials (goods of necessity 20 or more) in bad
weather: `EconomySystem` sets `EconomyWorld.WeatherFieldWorkPermille` and
`WeatherSpendingPermille` from the hour's simulated weather before each step
(issue #339; see [SKY.md](SKY.md#weather-in-peoples-days-building-sites-and-the-economy-issue-339)).
Not saved: they follow the saved weather.

Farms' output also follows their fields' harvests: `FarmingSystem` sets each
farm site's yield (`EconomyWorld.SetFarmYields`, thousandths of a farm on
prime farmland in a good year, from the soil, the climate and the season's
weather) every day, and agricultural producers there make that share
(issue #310; see [design/FARMING.md](design/FARMING.md)). Not saved here:
it follows the saved fields.

## Firms

- **Founded** monthly where there is room: the value of imports and of
  household purchases made outside, compared with what a new firm would
  turn over. Producers whose goods pay at world prices are also founded for
  export, if a link exists. A firm only starts if job seekers (or
  in-commuters) could staff it twice over, and only on a site zoning offers:
  the nearest free one, weighed by its broadband (offices strongly, shops
  less; see design/NETWORKS.md, "Broadband draws offices and shops").
  Incentives raise the chance, cheap land on the industry's land use too
  (see "Incentives" under "Player actions"). The site must have business
  floor of at least the starting staff times the industry's
  `floor_area_per_worker`, so every industry of `goods.lua` is sized to start
  on the largest premises some zone of the default ruleset allows (issue
  #432, `EconomyContentTests.EveryIndustryCanStartUnderTheDefaultRules`):
  heavy industry offers at most 14 400 m² (a 120 × 150 m plot at a floor
  area ratio of 0.8), farmland 1 000 m² (5 % of a 100 × 200 m plot). So a
  refinery starts with 18 workers (min 12), a car plant with 80 (min 50), a
  steel mill with 36, and a farm's floor area per worker counts its
  buildings (barns, sheds, glasshouses: 200 to 300 m²), not its fields. Farmland
  takes pollution class 1 (default, French and Portuguese rulesets), so a
  livestock farm (class 1) has somewhere to open at all.
- **Grow** by a tenth when staffed, profitable (margin above 5 %) and selling
  out; **shrink** when losing money or overstocked, laying off the newest
  workers; **move** to bigger premises when they outgrow theirs.
- **Close** after four idle months, three loss-making months with no cash,
  or debts above three months of wages.
- **Outages** at their premises slow or shut them (`FirmOutages`), checked
  every morning through `ISiteServices`. Without power, factories, shops,
  services and offices stop; farms carry on at 70 %, quarries and forestry
  at 50 %. Without water, services (restaurants, clinics) shut, factories run
  at half, farms at 80 %, shops and offices at 90 %. With broadband slower
  than expected that year, offices work at half, shops and services at
  90 %, producers at 95 %. While flood repairs go on at their premises
  (issue #241, `SiteServices.FloodDamagePermille`), shops and services lose
  four times the share of the premises the flood damaged (a quarter shuts
  them), offices and producers twice; the firm pays the repairs when the
  water gets in (`EconomyWorld.ChargeFloodRepairs`, counted with its
  inputs). Failures multiply. A firm makes only its share
  (`Firm.WorkPermille`, with the reason in `Firm.Hindered`); a shop or
  service at 0 is shut, so households shop elsewhere. When outages first
  shut firms, the player hears of it once, until every firm works again.
- **Opening hours** (issue #272, `OpeningHours`). Each industry has hours
  from content (`hours = { open = 9, close = 20, days = "mon-sat" }`; a
  close at or before the open is after midnight), else its kind's: shops
  09:00 to 20:00 Monday to Saturday, services 10:00 to 23:00 every day,
  offices 08:00 to 19:00 and works 07:00 to 19:00 on weekdays. The base
  game gives supermarkets 08:00 to 21:00 and fuel stations 07:00 to 23:00
  every day, refineries, steel, paper and chemical works round the clock,
  livestock farms and fishing fleets early hours. Each firm moves them by
  half an hour either way, or not, by its id (`Firm.Hours`), so a street's
  shops don't all open on the same minute. Not saved: derived from the
  content and the firm. `Firm.IsOpenAt(calendarMs)`,
  `EconomyWorld.IsFirmOpen(firmId, calendarMs)` and
  `EconomyWorld.TryIsSiteOpen(siteId, calendarMs, out open)` (false when no
  active firm works at the premises) say whether it is open now; a firm an
  outage shuts today is closed. Buildings' shutters, doors and other
  `hours`-driven parts follow the firm inside (issue #384,
  `SiteOpenHours`, see [ASSETS.md](ASSETS.md) "Shutters and opening hours"). People's shopping trips, nights out and evening meals go to the shops, bars and restaurants open when they get there (issue #297, `TripVenues`, see [PEOPLE.md](PEOPLE.md) "Where trips go"). **Shifts** follow the hours: after each
  hire the economy tells the people model when the person starts
  (`IWorkShifts.SetShiftStart`, implemented by `HouseholdDirectory`, saved
  with the person): round the clock, three shifts (06:00, 14:00, 22:00);
  shops, services and bars, half an hour before opening (an hour for night
  venues), or, when the day is longer than nine hours, a late shift to
  closing; offices and works, flexibly, from opening to an hour and a half
  after. Sales are still reckoned by the day, not by the hour.
- **Natural resources.** A quarry, clay pit, mine, oil and gas field,
  forestry or fishery (`IndustryDef.Resource`) needs a site that reaches
  its deposit. The deposits are counted per 32 m cell and used up
  (`ResourceDeposits`, issue #121, see [GEOLOGY.md](GEOLOGY.md#resource-amounts);
  `ForIndustryResource` maps a resource to its deposit kinds). Issue #134
  (`EconomyServices.Resources`, `INaturalResources`, the map's
  `ExtractionSites`; see [GEOLOGY.md](GEOLOGY.md#extraction-sites)): a
  quarry, clay pit, mine or field opens only on industrial premises where
  a survey shows a deposit within reach and inside an environmental permit
  for its resource, decided through politics (issue #136, see
  [GEOLOGY.md](GEOLOGY.md#environmental-permits)), takes each day's output out of
  the deposits there (by the goods' mass), slows over its last year of
  them and stops below 5 % of its rate (`EconomyTuning.ExhaustedPermille`);
  its inputs are used only for what it made. Forestry (issue #311, see
  [design/FORESTRY.md](design/FORESTRY.md)) works from a yard on
  agricultural premises and fells the mature woods within 2.5 km of it
  (`ForestResources`, the map's `ForestStands`), which are replanted and
  grow back. Fishing fleets (issue #218, see
  [design/FISHING.md](design/FISHING.md)) work from industrial premises
  with water deep enough to moor a trawler within 300 m (or a port's berth
  within 2 km) and catch from the fish stocks within 15 km of it
  (`FishingResources`, the map's `FishingGrounds`), which grow back by the
  logistic curve; a ground is not fished below a fifth of what it holds,
  marine reserves not at all, and gales keep the boats in
  (`WeatherSeaWorkPermille`). Fish processing plants make food from the
  catch.
  With `Resources` null (the stand-in) nothing runs out.
  **The unlimited-resources cheat** (`Cheats.UnlimitedResources`, decided
  27 November 2026) covers natural resources only: every site reaches
  every deposit (`EconomyWorld.UnlimitedResources`, `ResourceNeeded`, set
  each tick from the game's setup, so loaded games keep it), and pumping
  never lowers the groundwater table, and extraction takes nothing out of
  the deposits (sites make their full rate). Money is the separate
  unlimited-money cheat; goods made from the resources (aggregates, logs,
  ore) are still produced, shipped and bought as usual.

## Private services

Private schools, clinics and security firms (issue #298) are ordinary
**service firms** (`private_school`, `private_clinic`, `security_firm` in
`core.economy`), founded, staffed, priced, grown and closed like any other.
What they sell is a service good with a `private` table (format at the top
of `goods.lua`; `PrivateServiceDef`, `Core/Economy/PrivateServices.cs`), and
households do not shop for it: they **subscribe by income**.

| Good | Clients | Use a day | Fee a month (world price) | Who subscribes (income per person, times the reference) | Effect |
| --- | --- | --- | --- | --- | --- |
| `private_schooling` | pupils (primary and secondary) | 4 h each, at 4 | about 480 a pupil | from 1.4, up to 60 % of households at 3 | the pupil's school quality is at least 85 |
| `private_healthcare` | everyone in the household | 0.1 h each, at 20 | about 60 a person | from 1.2, up to 70 % at 2.5 | healthcare access is at least 80 |
| `private_security` | the household | 0.2 h, at 20 | about 120 | from 1.8, up to 50 % at 3.5 | 60 % of the crime penalty on the home's quality of life is taken away |

- **Who**: each morning (`EconomyWorld.PlanPrivateServices`, after the
  households are read) a household subscribes when its own draw for the
  good (`PrivateServices.Draw`: the world seed, the household id and the
  good, the same every day) is below the take-up at its income: none below
  `income`, rising in a straight line to `share` at `full_income`. So a
  household keeps its school or plan while its income holds, and the richer
  subscribe first. Clients are counted from the household
  (`HouseholdView.Pupils`, filled by the people model).
- **Paying and capacity**: in its shopping slice the household buys the
  day's use (clients times `use`) from one firm with room for **all** of it
  (its service capacity left today), the cheapest within the shopping
  distance counting 5 % a kilometre, and pays its price (no sales tax:
  education and health care are exempt). With no such firm it is not
  served; the fee it would have paid counts as unmet demand and as room for
  a local firm (`ImportValueCents`), which is what founds schools, clinics
  and security firms where the better-off live. A full school's price rises
  as it sells out and its owner hires, as for any service.
- **Effects**: last month's days served (`PrivateServiceUse`, rolled when the
  month closes) give the points: all of them from 28 days, in proportion
  below (`PrivateServices.PointsFor`). They sit **alongside** the public
  services, never below them: health takes the better of the public access
  and the plan (`HealthcareFor`, in `HouseholdMonthSystem`), a pupil the
  better of the public school place and the private school
  (`SchoolQualityFor`, in `HouseholdOps.UsePlaces`, so it moves the chance of
  finishing school), and the security firm takes its share off the crime
  penalty (`CrimePenaltyFor`). A month paid for is felt the month after.
- **Saved** in `economy.private-services` (`PrivateServicesSaveSection`,
  Order 401, right after the economy): per household and good, the clients
  planned today and the days served this month and last, goods by id.
- **Not yet**: pupils travel to their public (or stand-in) school place,
  not to the private one; day care and universities have no private
  alternative; private clinics do not take emergencies or hospital
  patients (#289's hospitals stay public); security does not lower crime
  itself, only how much it spoils subscribers' lives; the stand-in
  households (the demo) report no pupils; no panel lists subscribers yet
  (`PrivateServiceUse.SubscribersLastMonth`).

## Private construction

Developers' building sites (issue #276; the sites themselves are zoning's,
see design/LAND.md) buy **hours of building work**, the service good
`construction` (45 an hour), once a calendar day: `PrivateConstructionWork`
(Simulation/Zoning, run by `ConstructionSystem` on the first tick of each
day) hands every site under way, in persistent-id order, to
`EconomyWorld.WorkSites` (Core/Economy/PrivateConstruction.cs). A site
wants its floor area (basements included) times 15 hours a square metre
(`EconomyTuning.ConstructionMilliHoursPerM2`), spread over its planned
build time, so a 1000 m² block built in 120 days wants 125 hours a day.

- **Building firms** (`builder`, kind office, on industrial land) are
  firms like any other: founded when sites buy work from outside or go
  short, they hire from the labour market (mostly basic and skilled
  workers), grow when they sell out, pay wages, rent and taxes. Each
  worker offers 8 hours a day. They buy building materials (a tonne a
  worker-day), metals (40 kg) and lumber (30 kg) like any firm's inputs,
  from local plants or imports, but use them only as the work is sold
  (`IndustryDef.InputsOnSale`, content key `inputs_on_sale = true`): about
  1.9 t of materials, 75 kg of steel and 55 kg of timber a square metre.
  What they hold limits the work they can offer that day.
- Sites buy from local building firms first, cheapest (then nearest)
  first; then from **builders outside** the municipality, at a quarter
  over the outside price, up to 8000 hours a day in all
  (`OutsideBuildersMuPerDay`, `OutsideBuildersMarkupBp`). That work is an
  import, and a signal for founding a local building firm.
- **Shortages slow sites.** The share of a site's day nobody could do (no
  builder with room, materials short) pauses it for that share of a day:
  its start and end both move on, as the weather's delays do (issue
  #339), so it finishes later. It shows in the goods figures as unmet
  demand for `construction`, which also draws building firms.
- **Developers pay** the builders what the work costs, from outside the
  city's accounts (they are not agents yet); the builders' takings are
  their sales. `EconomyWorld.LastConstructionDay` has the last day's
  figures (sites, hours wanted, done locally and from outside, short, paid;
  not saved).

Deterministic and saved without a new save section: the delays are in the
sites' saved times, the firms, their stock and the goods figures in the
economy's. Without an economy, without a `construction` good (a mod that
drops it), or with the instant-construction cheat, sites are not held up.
Not yet: the player's own projects (roads, services) still pay the budget
and need no builders; developers do not weigh the cost of building (only
the ground, issue #232); repairs and renovation buy no work.

## Hotels and tourism

Issue #307 (`Core/Economy/Hotels.cs`). A **hotel** is a firm of any industry
that makes `lodging` (a room for a night; the base game's `hotel`, a
round-the-clock service on commercial land, 100 m² and about 2.4 rooms a
worker, so a 60-room city hotel has some 25 staff). Its **rooms** tonight are
its lodging rate times its workers, as far as outages let it work
(`EconomyWorld.HotelRooms`). Households never buy lodging: the guests come
from beyond the neighbours (day visitors from the neighbours are #212's).

Each morning, after prices and hiring (`RunHotelNight`):

1. Parties that left before today are dropped (today's leavers stay listed
   for their trips); a hotel that closed sends its guests away.
2. **Tonight's guests pay** the room price they booked, for each room: the
   hotel's exports (the money comes from outside), counted as sold
   (`SoldToday`), so occupancy drives its price (above 90 % it rises 2 % a
   day, under 50 % it falls) and its staff (it grows above 85 %, shrinks
   under 40 %) as for any service. On top they pay the sales taxes and the
   ruleset's **tourist tax** (`base = "room_price"`; the default ruleset's
   `tourist` 3 %, France's `taxe_sejour`, Portugal's `taxa_turistica`, none
   until the assembleia creates it), through the ruleset's `tax_due` hook.
3. **Tomorrow's arrivals book.** Business parties: 30 a day per 10 000 jobs
   in town arriving Sunday to Wednesday, 15 on Thursday, 3 to 4 at
   weekends; one guest, one to three nights, paying up to 1.3 to 1.9 times
   the world price of a night (90). Leisure parties: 7 a day per 10 000
   residents, 10 on Thursday, 22 on Friday, 14 on Saturday, 6 on Sunday,
   raised by `TourismAttractionPermille` (what draws visitors, set by the
   simulation: issue #308) and scaled by `TourismSeasonPermille` (issue
   #309, see "Seasons of tourism"; business parties by
   `TourismBusinessSeasonPermille`); one to four guests two to a room, one
   to five nights, paying up to 0.7 to 1.6 times the world price. Each
   party takes a hotel with the rooms free on its first night whose price
   with taxes is within its budget, drawn by free rooms times what the
   budget leaves over; since every later booking checks its own first
   night, no night is overbooked. A party that finds none stays in another
   town: its room-nights count as unmet and as room for a local hotel, so
   hotels are founded where guests are turned away. No way in (no link off
   the map), no guests.

`EconomyWorld.HotelGuestMoves(day)` lists the parties arriving and leaving
on a day, the same before and after the economy's morning since they book
a day ahead; `OutsideVisitorSystem` turns them into trips from and to the
ways in (`OutsideVisitors.PlanHotelGuests`, see
[PEOPLE.md](PEOPLE.md) "People from outside"). `LastHotelNight` has the
city's figures (hotels, rooms, occupancy, guests, booked, turned away,
revenue, tourist tax). Draws are keyed by seed and day, stays kept in
booking order: deterministic, and saved (version 8).

Not yet: hotels take any commercial premises, not the hotel buildings
(`hotel`, `hotel-small`, `hotel-midrise`) in particular; the firm panel does not show occupancy yet. Guests' days in town are
below.

## Tourists and attractions

Issue #308 (`Core/People/Tourism.cs`, `Core/Services/Attractions.cs`,
`Simulation/People/TourismSystem.cs`). Hotel guests are agents: every
party in town (`Tourism.InTown`: from the day it arrives to the day it
leaves, at a hotel still open, in booking order) spends its day as one
group making ordinary trips from and back to its hotel.

**Attractions** are what draws them (`AttractionSpec`): a kind (landmark,
museum, park, beach, venue, other), **points** (how much it draws, 1 to
1000), a **capacity** (visitors a day), **opening hours**, a **ticket**
price and how long a visit lasts, and whether it is open air. They come
from:

- a service type's `attraction` (`ServiceContentReader`), on its open,
  staffed buildings:

  ```lua
  attraction = { kind = "museum", points = 60, capacity = 1500,
    hours = { open = 10, close = 18, days = "tue-sun" },   -- default 09:00 to 18:00 daily
    ticket = 8, stay = 120, outdoor = false }              -- euros; minutes; parks, beaches and landmarks are open air
  ```

  The base game gives one to the town square (12 points) and the town park
  (25) in `core.europe-parks`, and stadium tours (40, a 15 euro ticket) in
  `core.europe-landmarks`;
- assets with an `[attraction]` section (#418, `AssetAttraction`, any asset
  type; see ASSETS.md "Roles"), placed by hand or as a service building
  with no `attraction` of its own, on the terms they declare; `none = true`
  takes a landmark out (a tower closed to the public);
- landmark assets (`[landmark]`, `BuildingType.Landmark`) that declare no
  `[attraction]`, read from the asset catalogue by their size
  (`AttractionSpec.ForLandmark`): 10 points,
  one more for each 2 m of height and each 2 m of the side of the footprint,
  half as much again for a real building (one with a real name), up to 250;
  free, seen from outside 08:00 to 20:00, an hour's visit, a visitor a day
  for each 2 m² of footprint (at least 300). An `[attraction]` with
  `points = "auto"` takes these points with its own terms;
- balloon fields (45 points) and airship masts (90), by number
  (`AttractionSource.AirTour`, issue #222): open air, as many visitors a day
  as their flights take; the ticket is sold when the flight goes up, and a
  grounded flight sends its tourists home (docs/TRANSIT.md, "Balloons and
  airships").

The attractions' points together bring more leisure guests: at the start
of each day, before the economy's morning, `TourismSystem` sets
`EconomyWorld.TourismAttractionPermille` to `2000 x points / (points +
1500)` thousandths (a cathedral of 80 points: some 10 % more; 1500
points: twice as many; never more than three times). The value is kept in
the tourism log, so a loaded game books as the one never saved.

**A day in town** (`Tourism.PlanDays`, called by `OutsideVisitorSystem`
each new day, see [PEOPLE.md](PEOPLE.md) "People from outside"):

- A full day on holiday (and on business at weekends): out of the hotel
  between 09:30 and 11:00 to a sight; lunch at a restaurant nearby; the
  afternoon at a second sight or the shops (half and half); back to the
  hotel; dinner between 19:30 and 20:30 (one leisure party in four goes on
  to a bar), then back.
- Three parties in ten with a full day go to one of the day's sports
  events (#295) when it has room: an afternoon event instead of the
  afternoon's sight (dinner after only if it ends early), an evening one
  instead of dinner. They are counted among the event's fans from outside,
  which come in from beyond the map that many fewer; their tickets are the
  event's.
- On business on weekdays, and on holiday the evening they arrive, dinner
  only; the day they leave, nothing (they leave in the morning).
- A sight is drawn among those open on arrival and through the visit,
  with room left today (each party's guests count against its capacity),
  by its points, nearer ones more (`4 km / (4 km + distance)`), open-air
  ones less in bad weather (the weather's leisure share,
  `WeatherEffects.LeisureTripPercent`). Restaurants, shops and bars are
  the economy's venues (`TripVenues`, #297) open then, within 8 km, by
  size and distance (`1.5 km / (1.5 km + distance)`).
- Trips are household 0's with the party's guest id
  (`OutsideVisitors.GuestId`), as one trip a leg, without the car (a party
  that drove in leaves it at the hotel: they walk, take transit or a taxi):
  to a shop `Shopping`, back to the hotel `Home` (to a `Leisure` place, the
  hotel, so the car stays put), else `Leisure`. Sampled at faster paces by
  party and day; the picks are made for every party and only the sampled
  trips added, so the attractions' visitors do not depend on the pace.
- **Tickets** (guests times the ticket) come in on the municipal budget,
  line `attractions:tickets`, the first time a day is planned: only the
  tickets of attractions the city runs (`owner`, #418; a state or private
  attraction keeps its own). Rents of business units the city lets inside
  its own assets (`[commerce]`, ASSETS.md "Roles") come in on `assets:rents`.

The tourism log (`TourismLog`, saved as `people.tourism`) keeps the last
day planned, the attractions' draw, city totals (party-days, visits, meals
out, guests at events, tickets), the last day's figures and each
attraction's visitors and tickets (by service building id, or minus one
minus the placed asset's id). The trips are saved with the day's schedule.
Draws are keyed by seed, day and party, inputs in id order: deterministic.

Not yet: guests' meals and shopping are trips only, not sales of the
restaurants and shops (the guests' money is the hotels' and the tickets');
there is no museum or beach building in the base game yet (a package adds
one with `attraction`).

## Seasons of tourism

Issue #309 (`Core/People/TourismSeason.cs`). How many of an average day's
hotel guests arrive on a day, in thousandths, worked out by `TourismSystem`
at the start of each day for the next day's arrivals (the ones the
economy's morning books) and handed to the hotels as
`EconomyWorld.TourismSeasonPermille` (leisure) and
`TourismBusinessSeasonPermille` (business):

- **Leisure** = climate x school holidays x festivals, between 200 and
  3000. The **climate**'s part takes each month of the map's climate
  normals (`SkySession.Climate`): warmth (1000 at a mean of 24 °C, 40 less
  a degree away from it, at least 150) times dryness (less half the share
  of wet days), blended with the next or last month towards a month's
  ends, over the year's average, so it averages 1000 over the year. A city
  without beaches feels 40 % of that swing; one whose attraction points
  are all beaches (`AttractionKind.Beach`) all of it. Without a climate, a
  temperate curve, six months on south of the equator (the normals of a
  southern map already have their summer in January). **School holidays**
  (the ruleset's `school_calendar`, #270) bring 25 % more (families
  travel). **Festivals**: Good Friday to Easter Monday 20 % more, 30
  December to 1 January 30 % more, Christmas Eve and Day 40 % fewer.
  Sports events (#295) bring their own fans and the guests who join them.
- **Business** travel: 30 % of the usual between 22 December and 2
  January, 70 % in the Easter week (Thursday to Monday), 60 % in the summer
  holiday month (August, January in the south) and 85 % the month before.

Hotels follow by themselves: a high season fills them (prices rise above
90 % occupancy, staff are hired above 85 %), a low one empties them
(prices fall, staff are let go under 40 %), so the seasonal jobs come and
go with the guests; guests turned away in the peak show as room for more
hotels. The values are kept in the tourism log with the day they were
worked out (version 2), so a loaded game books as the one never saved; a
save from before works them out on loading. Deterministic: only the day,
the climate (rounded to tenths of a degree and thousandths), the calendar
and the attractions built.

Not yet: festivals of the ruleset or of the city (a town's own feast day,
carnival); the season does not change what tourists do in town (only how
many come), nor day visitors from the neighbours.

## Tourism panel

Issue #752 (`UI/Hud/TourismPanel.cs`, its rows in
`Core/People/TourismReport.cs`). **Tourism** in the toolbar's City group
opens a frame that reads again every three seconds while open and changes
nothing:

- **Visitors:** the hotel parties in town and out on the last day planned,
  their visits, meals, guests at events and tickets; party-days, visits and
  tickets so far.
- **Cruise ships** (once any has come or been turned away): the day's calls,
  each with its size, passengers, those ashore, its hours and Go to; those
  turned away; calls, passengers, fees and turned away so far.
- **Hotels:** last night's rooms taken, occupancy, guests, what the rooms and
  the tourist tax took, bookings and parties turned away; the eight largest
  hotels with tonight's rooms and guests, each with Go to.
- **Attractions:** the extra holiday guests they bring together, and the 15
  most visited with visitors and tickets so far and Go to.
- **Seasons:** tomorrow's holiday and business arrivals against an average
  day, and the twelve months of this year, each the mean of its days with
  the map's climate and hemisphere, the school holidays and the beaches'
  share (this month stands out).

A service building that is an attraction also has a **Visitors** section on
its card (hours, ticket, visitors and tickets so far), as a placed landmark
has had.

## Cruise ships

Issue #217 (`Core/People/CruiseCalls.cs`, `Core/People/CruiseFleet.cs`,
`Simulation/People/TourismSystem.cs`, `Simulation/People/CruiseShipSystem.cs`).
Cruise ships bring tourists for a day.

**Where they berth** (`ICruiseBerths`), tried in this order:

- **Cruise terminals**: open, staffed service buildings whose type has a
  `cruise` table (`CruiseBerthSpec`, `ServiceContentReader`):

  ```lua
  cruise = { berths = 2, length = 340, depth = 10.5, fee = 8 }   -- ships at once; longest ship, m; water at the quay, m; euros a passenger
  ```

  A ship takes the shortest free berth it fits: no longer than it, its
  draught and a metre under the keel within its depth (`TerminalCruiseBerths`).
- **Port facilities** (#213, `PortSession`): lines whose facilities handle
  `cruise` (the base game's `ferry-terminal` does). A ship is placed by
  `PortFacilities.FindBerth` (the fewest free berths in a row long enough,
  each deep enough at low tide for its draught) and booked from the start
  of the day until it sails, so ferries and freighters keep off it
  (`PortCruiseBerths`, 8 euros a passenger). If the day is drawn again (a game
  loaded at midnight), its ships let go of their berths first, so the day
  comes out the same.

With a water network (#214) a ship also needs **a way in**: a node it
floats at within 1.5 km of the berth and a route there from one of the
three edge nodes nearest it that fits its draught, beam and height under
the bridges, movable ones opening (`CruiseFleet.CanReach`). A city behind a
low fixed bridge only gets the small ships.

**How many call.** At the start of each day (`TourismSystem.PlanDay`,
before the tourists' days are planned) the expected ships are 0.15 a day
(about one a week) plus 0.6 for each 1000 thousandths of the attractions'
draw (`AttractionSpec.DrawPermille`: some 1 500 points of sights, 0.75 a
day, about 270 a year), times the **cruise season**: the climate's swing in
full, as for a city of beaches (`TourismSeason.ClimatePermille` with all
beaches, between 150 and 2500 thousandths; six months on south of the
equator). The whole part calls, the fraction calls with that chance; at most
40 a day. Each is drawn from the world's fleet by its share:

| Class | Length | Beam | Draught | Air draught | Passengers | Share |
| --- | --- | --- | --- | --- | --- | --- |
| Expedition | 110 m | 18 m | 5.0 m | 30 m | 200 | 6 % |
| Small | 180 m | 25 m | 6.2 m | 40 m | 700 | 16 % |
| Mid-sized | 240 m | 32 m | 7.5 m | 52 m | 1 800 | 28 % |
| Large (`cruise-ship`) | 290 m | 36 m | 8.5 m | 60 m | 3 000 | 34 % |
| Giant | 360 m | 47 m | 9.3 m | 72 m | 5 500 | 16 % |

A ship with no berth it fits, or no way in, goes elsewhere: it counts as
turned away (a longer, deeper quay brings the big ones). One that calls is
alongside from 07:00 to 08:30 for nine or ten hours (all aboard by 19:00 at
the latest; it sails half an hour after all aboard), with 90 to 105 % of its
passengers aboard; 70 to 85 % of them go ashore in fine weather, down to
half of that in the rain (the weather's leisure share). The city charges the
**fee** for every passenger aboard: budget line `fee:cruise-passengers`
(current revenue, as the other fees).

**A day ashore** (`CruiseCalls.Parties`, `Tourism.PlanDays`): the passengers
ashore go in parties of one to four (mostly couples), off the ship 30 to 90
minutes after it is alongside, with person ids of their own
(`OutsideVisitors.CruiseId`, `IsCruisePassenger`). They are planned after the
hotel guests (who have first pick of the sights' room for the day): a sight
(or the shops), lunch nearby, a second sight or the shops, and back aboard;
nothing that would get them back after all aboard (a visit's travel back is
counted before it is chosen). Their trips are ordinary trips without a car
from and to the terminal (`TouristStopKind.Ship`; back aboard is a trip
`Home`), sampled at faster paces like the hotel guests'; their tickets are
the attractions' as anyone's. `OutsideVisitorDay` counts the ships and
parties.

**On the water** (`CruiseFleet`, run once a second by `CruiseShipSystem`):
each call is a boat of its class (`CruiseFleet.BoatTypeOf`; the large class
is the boats' own `cruise-ship`, the others are added as boat types) under
the owner `cruise`, tagged with the call's vessel id: it comes in from the
nearest edge node it can up to two hours before it is due (not if more than
an hour late), lies at its berth, sails out to the edge when its passengers
are aboard, and leaves the game there. A ship lying at a berth with no call
today sails. The boats are only drawn: the passengers' day does not wait for
them (at fast paces a ship may not reach its berth in time).

The calls are kept in the tourism log (`TourismLog.Cruise`, `CruiseLog`,
version 3): totals (calls, passengers, ashore, turned away, fees), the last
day's calls (vessel, terminal or facility, berth, class, passengers, ashore,
times, fee, where they land and where the ship lies) and the last day's
cruise parties, out and visits. Draws are keyed by seed and day, so the same
city, season and weather give the same ships.

Not yet: turnaround calls
(passengers starting or ending a cruise here, staying in hotels and coming by
air or rail) and shore excursions by coach beyond the map; passengers' meals
and shopping are trips only, not sales (as the hotel guests'); a ruleset's
own cruise passenger tax (Lisbon's, Venice's) and the port's fee as a player
setting; the base game has no cruise terminal service building (the
`ferry-terminal` port facility takes cruise ships).

## Labour

Four skill levels (no qualification, vocational, degree, expert). Each day
every vacancy goes to the nearest job seeker of that skill (or one level
above) whose commute is under 45 minutes (the better of driving at the
congestion commuters expect and public transport door to door with its waits
and changes, issue #179: see [design/TRAFFIC.md](design/TRAFFIC.md) "Expected
congestion and commute times"); failing that, to an in-commuter
from a region linked by road or rail (a neighbouring municipality through
the road or railway nearest it, see "Neighbouring municipalities"). Each month the wage of a level moves by
up to 3 % with the gap between vacancies and seekers, never below the
ruleset's minimum wage. Rises reach people already in work; cuts only reach
new hires.

**Hiring without stalling** (issue #441). The whole day's matching runs in
one step (on a new game, every resident looks for work at the first hour),
and each commute asked is a route search in the game, so it asks as few as
it can without changing who is hired: a vacancy tries the seekers within
reach nearest first (ties to the lower person id) and stops at the first
who can get there (`SeekerGrid.TakeNearest`, a heap per ring of 2 km
squares; before, every seeker nearer than the best so far was asked, so a
vacancy next to a block cut off from the roads asked about all of them for
each hire); and each pair of home and workplace is asked once a day
(`EconomyWorld.CommuteQueries`: flats share a home, and the next vacancy
asks about the same unreachable neighbours). The commute times themselves
are cached by stretches of lane and last a day (they route at the traffic's
daily copy of the expected congestion), answer drives between roads not
joined at all without a search, and the public transport times refresh the
lines once a tick (design/TRAFFIC.md, "Expected congestion and commute
times"; issues #550 and #551). Where the travel times can answer many
commutes to one place in one search (`ICommutesTo`, the traffic's
`TrafficTravelTimes`: one search backwards from the place), a workplace
refused by `EconomyWorld.BatchAfterRefusals` (8) candidates asks about every
free seeker within reach at once, and the out-commuters' trips to each road
or railway they would leave by are asked in one search a link (with at least
`BatchMinHomes` homes; `EconomyWorld.CommuteBatches`). The same seekers are
hired as before but for exact ties on the edge of a 2 km ring, where the
lower person id now always wins, and where a search for many gives a drive a
second or so different from the one-by-one search's (the latter crosses the
route hierarchy's cells on a large network). The first hour of the benchmark
town asks 652 questions and 3 searches for many rather than 4 399 questions
for the same 690 hires (see [PERFORMANCE.md](PERFORMANCE.md)). The first
day's matching still runs in one step: spreading it over the day's hours
would change who is hired on a new game's first day and need the half-done
matching saved, and what is left is about one short search a hire.

**Public service staff** (issue #299). Every public service building's
staff are jobs in the same market: the services post them
(`EconomyWorld.SetPublicPosts`, from `ServiceStaffing.Posts`: the type's
staff at its service level, split by its `staff_skills` mix) and each
morning they are filled before the firms', by the same rules (the nearest
seeker of the skill or one above within the commute, else an in-commuter),
at the going wage. Their job ids start at `PublicStaff.JobIdBase` (2^29 plus
the building's id), so people know where they work and leavers free the
post. Shifts follow the service: round the clock for those with vehicles,
beds or inmates, 08:00 to 18:00 on weekdays for schools and day care, office
hours otherwise. Fewer posts (a cut, a closed or pulled-down building) lay
off the last hired. Wages are credited at the month's end net of income tax
like any other; the city pays them through the services' monthly cost
(design/SERVICES.md, "Staff and upkeep"), and they count in the labour
figures and wage pressure. Saved with the economy (version 7).

**Commuting out** (issue #302, `Core/Economy/OutsideJobs.cs`). Residents
the city's employers could not hire that morning take jobs in the regions:
each region offers the city's residents, per thousand of its jobs, 20 jobs
with no qualification, 20 vocational, 10 for graduates and 4 for experts
(`OutsideJobs.PerThousandJobs`; the outside world has no jobs of its own
and offers none). Each resident still looking, in person-id order, takes
the best one within reach: at their own skill before one level below, then
the higher wage (the region's, `ExternalRegion.WageCents`, never under the
minimum wage), the shorter trip, the lower region id. The trip is the
commute (as above) from home to the region's road or railway nearest home
that carries commuters both ways (a one-way road out does not; for a
neighbouring municipality, those of the outside world's links that lead to
it), plus 15 minutes beyond the map edge, and must be under an hour
(`EconomyTuning.OutCommuteBeyondEdgeSeconds`, `MaxOutCommuteSeconds`).
The people model is told they work at that link (job id
`OutsideJobs.JobIdBase`, 2^28, plus the region's id; their workplace is a
`PlaceKind.Outside` place at the link), so they drive or take the train to
the edge in the morning, starting office hours less the leg beyond, and
come back in the evening. Their wage is credited at the month's end net of
the local income tax like any resident's (it counts in the household's
income and the income tax, but no firm of the city pays it and it raises
no business tax). They are not in `SkillMarket.Employed` (`OutCommuters`
counts them) nor among the seekers. A region with fewer jobs than people
working there (a neighbour shrinking, or one the player came to govern)
lets the last hired go; one whose road goes is reached by its next nearest,
or the job is lost. At the month's end a region's pay rises reach those
working there, and, for each skill with jobs open in the city, as many of
them (last hired first) give up their job outside to look in the city: the
next morning the city's employers hire before the regions. They count as
workers a new firm could hire. Saved with the economy (version 9).

## Municipal budget

`MunicipalBudget` keeps the balance, a ledger per month (lines named
`kind:id`: `tax:income`, `fee:waste`, `transfer:general_fund`,
`grant:urban_mobility`, `loan:3`, `interest:3`, `principal:3`,
`upkeep:<id>`, `construction:ground`, `construction:surveys` (resource surveys, issue #133), `incentive:rent`, `incentive:land`,
`incentive:training`, `incentive:renovation`, `overdraft`,
`clawback:<id>`, `backlog:<department>`, `tariff:electricity` and the other
utility bills) and three years of history.

**Taxes and the legal debt limit come from the ruleset** (see
[RULESETS.md](RULESETS.md)); the rate the player sets lives in the game's
rule state (`SetTaxRateCommand`, `RulesStateAccess.TaxRateBp`), and the
economy reads it every hour. How each tax's `base` is charged:

| `base` | Charged on | When |
| --- | --- | --- |
| `assessed_value` | Homes (household pays) and business premises (firm pays), rate per year. The id decides which: `residential`/`home` homes only, `business`/`commercial`/`industrial` premises only, `rural` farmland and natural land, `urban` everything else, otherwise all | Monthly, a twelfth |
| `taxable_income` | Residents' wages; workers are paid net of it | Monthly |
| `income_tax_collected` | The state's income tax on residents' wages (wages times the profile's `state_income_tax`); paid by the state, not the worker | Monthly |
| `taxable_profit` | Firms' monthly profit, when positive | Monthly |
| `sale_price` | Shop and service sales to households, on top of the price | Each sale |
| `room_price` | The tourist tax: hotel rooms let to guests from outside, on top of the price (the sales taxes are charged too) | Each night |

Property transfer taxes (`sale_price` with `transfer` or `mutation` in the
id, or Portugal's `imt`: France's droits de mutation, the default ruleset's
property transfer tax) are charged when a household buys a home, on the
price, paid by the buyer (issue #275; `TaxBase.PropertyTransfer`,
`Core.Zoning.PropertyTransferTax`; the hook sees `details.use = "own_home"`,
so IMT applies its own-home brackets). See [design/LAND.md](design/LAND.md),
"Owners". Whoever pays a tax pays all of it; only its
`municipal_share` reaches the budget, the rest goes to the state. State-set
taxes (`set_by = "state"`) are shown in the budget panel but cannot be
changed, and incentives cannot waive them.

**Everything else comes from a fiscal profile** for the ruleset in force,
in the packages' `fiscal` files (`core.economy/economy/fiscal.lua` has a
profile for any ruleset and one for Portugal; a mod adds or replaces
profiles the same way):

| Key | What |
| --- | --- |
| `fees` | Per household and month (waste collection) |
| `transfers` | From higher government by formula: `base_per_year` plus `per_resident_per_year` (Portugal: FEF and FSM) |
| `grants` | `amount`, `co_funding` share, `deadline_months`, `requires` (a project tag), `min_population` |
| `bank` | `base_interest`, `risk_premium`, `max_years`, `overdraft_interest` |
| `minimum_wage_month`, `starting_cash`, `state_income_tax` | A scenario's `start.money` replaces `starting_cash` |
| `recovery` | The state's help after a disaster (issue #360): `min_loss` for a calamity, `public_share` of the city's repairs refunded (income `recovery:<id>`), `private_aid` to owners, `delay_days`. See "Recovery funds" in [design/DISASTERS.md](design/DISASTERS.md); disaster repairs are paid on `damage:buildings`, `damage:roads` and `damage:networks` |

The economy gives rulesets and scenarios the statistics `money`, `debt`,
`monthly_income`, `monthly_spending` and `jobs` (`RuleStats`).

The ruleset's `tax_due` hook, if any, computes every tax (brackets,
allowances). The bank's rate on a new loan follows the city's **credit
rating** (see "Credit rating"). **The debt limit** is the ruleset's `debt` rule applied to the
budget's yearly revenue (taxes, fees, utility tariffs and transfers), with at least the
starting cash, so a new town can borrow to start. **Loans** are annuities;
the bank's rate is the base rate plus what the credit rating costs, and no
loan may take debt over the limit.
**Grants** are decided about two months after applying, paid at once, and
clawed back unless the whole project (grant plus co-funding) is reported spent
on the required tag by the deadline. The state's co-funding the mayor
lobbied for (issue #325, [POLITICS.md](POLITICS.md)) is paid the same way
once the state grants it (`MunicipalBudget.AwardGrant`, line
`grant:state_<tag>`, 24 months); the city's share of state works it
granted is paid as `cofunding:state_works`. A negative balance pays overdraft
interest. The unlimited-money cheat never charges the balance.

The tags a finished project reports (`ProjectTags`), and so what a grant's
`requires` can name:

| Tag | Reported by |
| --- | --- |
| `roads` | Every road, track and viaduct the municipality pays for |
| `transport` | Every car park, depot, stop and station |
| `utilities` | Every utility facility and line the municipality pays for |
| `transit` | Bus and tram depots, stops, rail depots and stations; tram and railway track (a road carrying it counts too) |
| `water` | Water sources and treatment, mains, reservoirs and pumps; sewers, sewage works and storm drains |
| `social_housing` | A building taken into the municipality's social housing stock: its whole price (the state's share included) (issue #267; see "Social housing" in [PEOPLE.md](PEOPLE.md)) |
| `services` | Every service building the city builds (`ProjectTags.ForService`) |
| (its category id) | The same building also reports its service category, such as `education.primary` |
| `school` | Schools: every `education.*` category but day care and higher education, as promises count them (issue #577) |

A project's cost counts once, towards the first approved grant that requires
any of its tags. Every shipped grant must name one of the fixed tags
(`ProjectTags.All`) or a tag a shipped service building reports; the test
`EconomyContentTests.EveryShippedGrantCanBeMet` checks it.

Other systems put their costs on the budget:

```csharp
EconomyWorld w = EconomySession.Current;
w.Budget.SetRecurring("water", "Water network", monthlyCents);   // upkeep line, every month
w.Budget.Pay("construction:roads", cents);                       // one-off
w.Budget.ReportProject(costCents, ProjectTags.ForTransport(kind)); // counts towards grants
if (!w.Budget.CanAfford(cents)) { /* refuse the build */ }
```

Terraforming and road grading (`GameSession.TerraformSpent`) are charged as
`construction:ground` automatically.

**Utility bills** (issue #242): when the month closes, each household and
each firm's premises pays a month of what it used at the last utility solve,
at the ruleset's `road_costs.tariffs` (`Core/Utilities/UtilityTariffs.cs`;
the prices are in [RULESETS.md](RULESETS.md)): electricity a kWh plus a
standing charge for each grid connection, water a m³, sewage a m³ of the
water let into a sewer that takes it, gas and district heat a kWh. A
household pays the whole bill or none of it; when it cannot, the city's part
is uncollected, like an unpaid tax. Firms pay from their cash, and the bill
counts with their inputs (before the tax on profit). Whoever runs the network
that reaches the customer is paid (low voltage, water distribution, sewage
collection, gas distribution, district heating pipes): the city, as
`tariff:electricity`, `tariff:water`, `tariff:sewage`, `tariff:gas` and
`tariff:heating` income, when it runs that layer itself or through an
intermunicipal company (the rule for bulk supply); a concessionaire or the
state's companies otherwise, and their part leaves the economy (a
concessionaire pays the city a monthly rent on what it bills,
`concession:rent`, and penalties when it misses its service standard,
`concession:penalties`; buying a concession out early is the expense
`concession:compensation`; see "Concession contracts" in
[design/NETWORKS.md](design/NETWORKS.md), issue #243). Tariffs and the
concession rent count as revenue for
the debt limit. A household in a residential building pays its home's share
of that building's meter (the meter over its homes, issue #257); one
elsewhere (a stand-in flat, a flat above shops) pays the typical home's bill:
what the residential buildings used, shared equally over their homes (homes
off a network bring the average down). Premises in a
block of homes are on the homes' meters. The bills are not saved: the next
solve meters everyone again.

### Credit rating

`Core/Economy/CreditRating.cs` (issue #747). The municipality is graded AAA,
AA, A, BBB, BB, B or CCC from points against it (`CreditRating.Assess`):

| What | Points |
| --- | --- |
| Debt against the legal limit | The square of the share used: 250 at half the limit, 1000 at it (no more past twice it) |
| An overdraft | 400, plus up to 400 as it nears a year's revenue |
| A reserve of three months of the operating budget | -100 |
| Running spending above running income over the last 12 closed months (3 needed) | 100 for each tenth of the income it is short, up to 300. Money that comes or goes once (loans, grants, building: the forecast's one-off lines) and repayments of principal do not count |

The grades take up to 50, 150, 300, 500, 700 and 950 points; CCC is above.
Insolvency holds the grade at B or worse, the state's recovery programme at
CCC. A new loan costs the bank's `base_interest` plus the grade's share of
its `risk_premium` (both from the ruleset's fiscal profile, so a region sets
its own terms): 0, 8, 20, 35, 60, 90 and 150 %, at most 50 % a year in all.
The rate is that of the debt with the new loan in it; loans already running
keep theirs. The budget panel shows the grade, what moves it, and the grade
each offered loan would leave; `loan` on the console prints it. It is worked
out from the budget's saved state, so it needs nothing in the save.

### Budget shares per department

With the `finance.budget` permission the player shares the operating budget
out between departments (`SetBudgetSharesCommand`, Core/Economy/BudgetDepartments.cs).
The operating budget is the average monthly revenue (taxes, fees and
transfers) of the closed months of the last year (this month's so far before
any month has closed); each share is a percentage of it, the shares add up
to at most 100 % (the rest is not spent), and a department's allocation is
its share of that. Every monthly cost (`SetRecurring`) belongs to a
department by its id, and at the month's end each department pays its costs
within its allocation, or does what its rule says:

| Department | Its costs | Over its allocation |
| --- | --- | --- |
| Roads | `roads`, `roads.*` (road and tunnel upkeep) | **Puts maintenance off**: pays up to its allocation; the rest becomes a backlog, paid first (`backlog:roads`) in a month with room |
| Transport | `transport.*`, `transit.*` (car parks, depots and stops; the transit fleet's maintenance and insurance) | **Cuts its service**: pays up to its allocation, costs in id order; nothing is carried over. `ServiceLevelBp("transport")` is the share of its costs it paid |
| Utilities | `utilities.*` (networks, works, bought-in supply) | **Overspends with a warning**: the water and power cannot stop |
| Services and administration | everything else | **Overspends with a warning** |

A department going over is announced once, when it starts. Until the
budget is shared out (and after the player stops sharing it out) every
department pays what it needs, any roads backlog included. A change of
shares goes through politics under the ruleset's `budget` approvals (the
assembly by default), like a fee; see [POLITICS.md](POLITICS.md). Transit
running costs paid as the buses run, and one-off costs, are not shared out.

### Insolvency and bankruptcy

`Core/Economy/Bankruptcy.cs` (issue #306; the design is in
[design/ECONOMY.md](design/ECONOMY.md), "Bankruptcy"). At each month end,
after the debt limit, the budget counts the months in a row it has been
overdrawn and over the limit (`StepStanding`). Its `Standing` is `Sound`,
`Insolvent` (overdrawn `OverdrawnMonthsToInsolvency` = 6 months, over the
limit `OverLimitMonthsToInsolvency` = 12 months, or overdrawn by more than
`DeepOverdraftBp` = half a year's revenue) or `Bankrupt`. Insolvency is
announced and lifted with notifications; nothing else happens on its own.

`DeclareBankruptcyCommand` (`Commands/BankruptcyCommands.cs`) declares it,
from the player (budget panel, `bankruptcy accept`) or from politics (the
approved copy of a `bankruptcy` proposal, kept in saved games). Politics
moves it in `PoliticsSystem` once the municipality has been insolvent
`MotionAfterMonths` = 3 months, at most every `MotionEveryDays` = 365 days:
the sponsor is `PoliticsWorld.BankruptcyMover()`, the largest party outside
the government with seats in the mayor's body, or an AI mayor's office
(`PlayerRequests.Bankruptcy`). `MunicipalBudget.DeclareBankruptcy`:

- receives a restructuring loan (`loan:<id>`, `RestructuringLoanId`) of all
  debt plus the overdraft, at `Debt.BaseInterestBp`, over
  max(`RestructuringMinYears` = 20, `Debt.MaxYears`) years, and pays every
  other loan off (`principal:<id>`): the balance ends at 0;
- sets every municipal tax to its `MaxRateBp`; `TaxFloorBp` keeps it there
  (`SetTaxRate`, `SyncTaxRate` and `SetTaxRateCommand` refuse to go below);
  the command also writes the maxima into the rule state;
- withdraws the incentives and refuses new ones and new loans;
- under oversight `CanAfford` also needs the month's `construction:` lines
  plus the cost to stay within `OversightSpendingCapCents` (`OversightSpendingBp`
  = 10 % of the operating budget). Everything that asks `CanAfford`
  (repairs, vehicle purchases) waits for the next month once the ceiling is
  spent.

The command also ends a scenario still running as lost
(`ScenarioEnd.OutcomeAfterBankruptcy`) and plays on in sandbox (everything
unlocked, `PlayingOn`). The programme ends after `MinOversightMonths` = 36
months once `RecoveryMonths` reach `RecoveryMonthsNeeded` = 12 (balance
positive and debt within the limit). Saved by `economy.bankruptcy`
([SAVES.md](SAVES.md)).

## Seams to the other systems

`Core/Economy/Seams.cs` holds the interfaces; `Stubs.cs` the stand-ins the
economy uses until the real systems plug in through
`EconomySession.Services`:

| Interface | Owner | Stand-in |
| --- | --- | --- |
| `IHouseholdDirectory`: households (home, persons, cash, income, home value), job seekers, `Credit`/`TryDebit`, `SetEmployment(person, firm, workplace, wage)`, `TakeLeavers` (people who died, retired or moved away; drained daily, their jobs reopen) | People | `NoHouseholds` (empty); `SyntheticHouseholds` for the demo and tests |
| `IFirmSites`: find a free site by land use, pollution class, floor area and resource; its rent and assessed value; occupy and vacate | Zoning and buildings (`FirmSites`), with the shop units of underground malls (see design/UNDERGROUND.md) | `VirtualSites`: premises on demand, typical rents and values per m², resources only where listed |
| `IFreightCarrier`: `Dispatch(shipment)`, `CollectDelivered(now, ids)` | Traffic | `DirectFreight`: arrival after the trip time at typical speeds plus 30 minutes of loading |
| `ITravelTimes`: commute seconds between two points | Traffic, pathfinding: `TrafficTravelTimes`, the better of driving at the expected congestion and public transport (issue #179) | `StraightLineTravel`: 30 km/h door to door plus 5 minutes |
| `IExternalConnections`: links out of the map, with mode, region and capacity | Networks | `RoadExternalConnections` (traffic): every road within 40 m of the map edge leads to the outside world, carrying freight and in-commuters by its class and lanes (`RoadLinkCapacity`, see [design/TRAFFIC.md](design/TRAFFIC.md) "Roads at the map edge"); a full link is passed over for the next one, and what none can take waits for another day |
| `IPipelines`: the oil pipeline network premises are on for a good, its room today, its links at the map edge (issue #255, see "Oil pipelines") | The city's `OilPipelines` (`OilPipelineSession`, set by `EconomySystem`) | none (null): nothing goes by pipeline |
| `ISiteServices`: power, water and broadband at a site now | Utilities (`FirmSiteServices`, from each building's `UtilityService` after the last solve; a building off the water mains uses its own well) | `AllServices`: everything everywhere |
| `IUtilityBilling`: a month's utility bill for a household or a site, with the lines the city collects | Utilities (`UtilityBilling`, from each building's `UtilityService.Meter` after the last solve) | `NoUtilityBills`: nobody is billed |
| `IFiscalRules` | Rules | `RulesetFiscalRules` over the ruleset and its fiscal profile; `FixedFiscalRules` in tests |

A household directory that also implements `IShoppingTrips` (the people
model's `HouseholdDirectory`) says where today's shopping trips go, and those
households buy there (issue #303, see "Trade").

A service that also implements `IEconomyMonthListener` hears when a month
closes. All calls come on the main thread, at a fixed point in the tick, in
a fixed order.

## Player actions

Commands, from the panels and the console: the rules' `SetTaxRateCommand`,
and in `Commands/EconomyCommands.cs` `SetFeeCommand`, `TakeLoanCommand`, `RepayLoanCommand`,
`ApplyForGrantCommand`, `SetIncentiveCommand`, `SetLandIncentiveCommand`,
`SetTrainingProgrammeCommand`, `SetRenovationGrantCommand`, `SetBudgetSharesCommand`, and the developer
`StartEconomyDemoCommand`; `DeclareBankruptcyCommand` in `Commands/BankruptcyCommands.cs`.
A refusal is posted to the timeline.

### Incentives

All need the `finance.incentives` permission, are saved with the economy
(`economy.world` version 10) and cost the budget on their own lines:

- **Tax relief and rent subsidy by industry** (`SetIncentiveCommand`,
  `Incentive`): firms of the industry (or every industry, `*`) founded while
  it is on pay a share of their business taxes for its years, and the budget
  pays a share of their rent then (`incentive:rent`).
- **Cheap or free land by land use** (`SetLandIncentiveCommand`,
  `IncentiveProgrammes.LandOffer`, issue #312): a firm founded on premises
  of the land-use group (`industrial`, `commercial`, `office`...) while the
  offer is on takes a lease: the budget pays that share of its rent
  (100 % is free land) for the offer's years (`incentive:land`), until it
  moves premises or closes. Firms of industries on that land are founded
  more often, by the discount's share of their chance.
- **Training** (`SetTrainingProgrammeCommand`, issue #312): each month, up
  to the seats given, unskilled job seekers (in person-id order) take a
  course at the given cost (`incentive:training`) and come out skilled. The
  people model (`ISkillTraining`, `HouseholdDirectory.Train`) gives them a
  secondary-level vocational qualification and counts the course as three
  years' experience, so the monthly skill update keeps them skilled. No
  courses run while the budget cannot pay one. Courses do not make
  graduates: professional and expert skills still need university.
- **Renovation grants** (`SetRenovationGrantCommand`, issue #312): the
  budget pays the share given of private owners' renovations (landlords,
  firms, owner-occupiers; `incentive:renovation`), which makes them
  renovate more often: 1000 plus a tenth of the share in basis points,
  thousandths of the usual chance (half paid is 1.5 times as likely;
  `IncentiveProgrammes.RenovationChancePermille`, read by
  `BuildingAgeingSystem` through `BuildingOwners.RenovationGrantPermille`).
  None are paid while the municipality is overdrawn.

**Open:** proposals through politics where a ruleset wants a vote on them,
programmes by district, the budget panel's controls (console only now),
training for employed workers and a cap on renovation grants a month.

## Panels

Two toolbar buttons in the City group (UI/Economy/EconomyPanels.cs; tourism
has its own, see "Tourism panel"):

- **Budget**: balance, income, spending, debt against the limit and the
  credit rating; each tax and
  fee with − and + inside its legal range and what it raised; each
  department's share with − and + (5 % a step) and last month's spending
  against it, or a button to start sharing the budget out; last month's
  income and spending by line; running loans with repay; new loans with the
  rate a bank offers; grants with their conditions and status; the next
  twelve months, with a line at the top naming the month the money runs out
  when it will (see "Budget forecast").
- **Economy**: firms, jobs, job seekers, in-commuters and shipments; wage,
  open jobs and seekers per skill level; each good's local price, output,
  use, imports and exports; industries by workers and profit; the trade
  with outside (see "Trade dashboard"); the firms that closed and why (see
  "Why firms close").

The top bar's money figure is the municipal balance.

The statistics window (see [UI.md](UI.md), "Statistics window") charts the
budget's three years of `BudgetMonth` history and the economy's own monthly
history, `EconomyWorld.History` (Core/Economy/EconomyHistory.cs): when each
month closes, the firms open, residents working, workers commuting in, jobs
open, people looking for work and what the month's imports cost are noted;
the last 36 months are kept.

### Trade dashboard (issue #748)

Each good's `GoodStats` counts the money that crossed the city's edge:
`ImportCents` (goods and services firms and builders bought outside, at the
price paid with freight apart; household shopping and car costs paid outside,
sales tax apart; outside hauliers' charges) and `ExportCents` (what outside
buyers paid at their price, before freight, and hotel guests' rooms).
`ImportValueCents` is something else: it also counts shortages, as room for
a new firm. The panel shows last month (the running one in a city's first
month): total exports, imports and balance, then each traded good, the most
traded first, with the quantities in its tooltip
(`EconomyWorld.TradeLines`). Not yet: trade by partner region or by link,
and a chart of the balance over months.

### Why firms close (issue #749)

Each closure at the monthly review is noted (`FirmClosures.cs`,
`EconomyWorld.Closures`): month, industry, place, jobs lost, cash, last
month's books, and the reason from the figures the review went by: no
workers for four months, no sales for four months, losses with no cash left,
or debts above three months of wages. Twelve months are kept, at most 400.
The panel counts them by reason, with what would help in each tooltip, and
lists the latest eight, each with its books and a "Go to" button. Not yet:
what lay behind a reason (an outage, a rent or tax rise, a lost supplier),
and closures charted over time.

### Budget forecast (issue #667)

`MunicipalBudget.Forecast` (`BudgetForecast.cs`; read only) projects twelve
months from the one now running (what it already took in is not counted
again). Taxes, fees, utility tariffs and concession rent are last month's,
scaled to today's tax rates and fees, and grow in a straight line by the
change in filled jobs a month over the last seven closed months
(`BudgetForecast.GrowthFrom`, within ±2 %; jobs, so a tax change is not
taken for growth). Transfers follow the rules' formula with the residents
growing the same way. Upkeep is today's monthly costs within the
departments' shares, with maintenance put off and caught up; each loan pays
its own instalments; overdraft interest is added below zero. Other
recurring lines are the average of the last three months. One-off money is
left out: building, new loans, grants and their clawback, sales, floods,
disasters and the like. It starts when the first month has closed, and
names the first month that ends below zero. Not yet: planned commands (a
proposal under way), seasons (tourism, heating, snow), a tax whose rate was
nothing last month (it adds nothing until a month has charged it), and a
chart.

## Saves

`EconomySaveSection` (`economy.world`, Simulation/Economy) writes the whole
economy through `EconomyWorld.Write`: firms, regions, links, labour, goods
figures, shipments on the way, the day's households and job seekers, and the
budget with its history, loans and grants, and the monthly history (save
version 2; a version 1 save opens with none), and the budget shares with
each department's backlog (version 3; an older save has no shares), the
commuter capacity of each link (version 4), and the floor area firms
looked for and did not find, by use (version 5, `PremisesWantedM2`, the
demand developers build for: design/LAND.md, "Who builds: demand"; an older
save starts with none), and each region's neighbouring municipality
(territory number), jobs, unemployment and anchor (version 6, issue #304; an
older save's regions stand for no municipality, a neighbour's jobs half its
residents, and the neighbours get regions of their own at the next sync), and
the public services' posts and staff (version 7, `PublicStaff`, issue #299; an
older save has none, and the services post their jobs again on the first tick), and
the hotels' guests: every party booked, staying or leaving today, the party
counter and the last night's figures (version 8, `HotelStays`,
`LastHotelNight`, issue #307; an older save has no guests, and they book
again the next morning), and the residents working in the regions (version
9, `OutsideJobs`, issue #302: each one's person, household, skill, wage,
region, link and home, in hiring order; an older save has nobody working
outside, and those looking take jobs there the next morning), and (version 11,
`Hauliers.cs`, issue #301) the hauliers' fleets (each vehicle's kind and when
it is free), their totals and the shipments waiting for their vehicles (an
older save has no fleets and nothing waiting), and (version 12, issues #748,
#749 and #667) each good's trade in money this month and last, the firms
closed in the last year, and the tax rates and fees the last month closed at
(an older save has no trade money or closures yet, and its forecast takes
last month as charged at today's rates). Goods and industries are written
by id, so a save opens after a mod adds goods; a firm whose industry is gone
stays closed. Stand-ins in use (the demo's households, sites, freight and
links) are saved under their type name and come back on load; real systems
save themselves in their own sections. A loaded game plays on exactly like
the original (`ASavedEconomyPlaysOnTheSame`).

## Performance

A three-year run of a town of 7,600 people (3,000 households, about 130
firms) takes about 15 seconds of CPU outside Unity, under a millisecond per
calendar hour: well inside a tick even at 1 month per hour. The model is
plain C# so it can be measured and tested outside Unity; moving the per-agent
loops to Burst jobs is the path if cities of hundreds of thousands need it.

## Not yet

- Oil pipelines (#255): laid with the click tools in the Gas menu (issue
  #569: one per kind, click the two ends; `PathToolsHud`) or the console, and
  drawn as a pipe on concrete saddles a metre off the ground (`NetworkLinesView`, #569);
  "Take out an oil pipeline" removes the stretch clicked; segments are straight and join only at their ends;
  the oil companies' investment and the pipeline operator's tariff are not
  modelled beyond the freight rate the shippers pay (it leaves the city);
  a route does not yet go through politics as a contested project, and a
  network's capacity is its narrowest segment's, with no pumping stations,
  storage tanks or flow solved along it.
- Sea lanes and air routes (#223): sea freight is charged at the sea rate
  over the straight line from the port to the buyer, though the in-map leg
  goes by road; ferries carry no in-commuters; the sea-lane search uses a
  coarse grid and ignores bridges' clearance and depth (the boats' waterways,
  #214, check those for the ships themselves); an airport's routes do not yet
  depend on the airlines or destinations it has.
- Commuting out: out-commuters use no road capacity at the edge (in-commuters
  fill the morning peak inward, they go the other way); a city post is filled
  by an in-commuter before a resident working outside is called back, which
  only happens at the month's end; the Economy panel and statistics do not
  show out-commuters yet (`SkillMarket.OutCommuters`, `EconomyWorld.OutsideJobs`
  have the figures); regions' jobs do not move with whom they hire from the city.
- A governed neighbour (#305) retires its region, but its coarse residents
  and jobs do not yet become households and firms of their own (see
  "Governed neighbours" in [PEOPLE.md](PEOPLE.md)); in-commuters it lent
  before stay hired. Neighbouring regions trade at world prices; their
  own prices moving with their supply and demand are not modelled.
- Housing market (rents and prices of homes) is the zoning and people
  threads'; the economy reads the assessed value they report.
- Hauliers carry only road shipments (and the in-city leg of road imports and
  exports); the lorry leg to and from a rail yard, port or airport still goes
  with outside carriers. Their vehicles' times are straight-line estimates, not
  the traffic's real trips, and the traffic does not yet drive their empty
  legs to and from the depot; the buyer still picks a seller by the outside
  road rate (the haulier's discount comes after).
- The player's own projects built by building firms (private construction buys work and
  materials since issue #276, see "Private construction").
