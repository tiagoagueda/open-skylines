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
daily limit, and lends workers who commute in. They trade with the city only
through **external links**: roads (and later rail lines, ports and airports)
that leave the map.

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

At the default pace (1 hour of play = 1 day) a calendar hour is 2.5 real
minutes; at 1 month per hour it is 5 seconds. A shipment takes the time a
lorry or train really needs, in calendar time.

## Goods and industries

Content, not code: package `core.economy` lists `economy = ["economy/goods.lua"]`
in its manifest, and mods add goods and industries the same way (their own
`economy` files, loaded in package order; an id defined twice is an error).
The format is documented at the top of that file and in
`GoodsContentReader`. The base game has 28 goods (11 primary, 15
manufactured, 2 services) and 32 industries:

- **Producers** turn inputs into outputs at a rate per worker and day;
  primary producers need a natural **resource** at their site (aggregates,
  clay, metal ore, oil and gas, forest, fish).
- **Retail** buys goods in and sells them to households with a markup, up to
  what its staff can handle in a day.
- **Services** (restaurants, salons) make hours of service households come in
  for; **offices** make business services firms buy. Services are never
  stored or shipped: what does not sell today is lost. **Bars and clubs**
  (`nightlife`) are the night venues: a service open 21:00 to 04:00 from
  Wednesday to Saturday night.

Recipes are calibrated so the value a worker adds in a day (outputs minus
inputs at world prices) is near the real figure for the sector (about 100 in
farming, 150 to 350 in most manufacturing, 500 to 900 in pharmaceuticals and
oil), so profits, wages and taxes come out in sensible proportions.

## Trade

A buyer takes the cheapest **delivered** offer: a local firm's price plus
freight from its site, or a region's price plus freight from the link the
goods come in by. Freight costs a handling charge plus a rate per tonne and
kilometre by mode (road 0.12, rail 0.05, sea 0.02, air 1.50, pipeline 0.02),
over the straight distance times 1.3. Air carries only goods worth 20 or more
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

## Weather

Farms make less in downpours, snow, hard frost, storms and great heat, and
households buy fewer non-essentials (goods of necessity 20 or more) in bad
weather: `EconomySystem` sets `EconomyWorld.WeatherFieldWorkPermille` and
`WeatherSpendingPermille` from the hour's simulated weather before each step
(issue #339; see [SKY.md](SKY.md#weather-in-peoples-days-building-sites-and-the-economy-issue-339)).
Not saved: they follow the saved weather.

## Firms

- **Founded** monthly where there is room: the value of imports and of
  household purchases made outside, compared with what a new firm would
  turn over. Producers whose goods pay at world prices are also founded for
  export, if a link exists. A firm only starts if job seekers (or
  in-commuters) could staff it twice over, and only on a site zoning offers:
  the nearest free one, weighed by its broadband (offices strongly, shops
  less; see design/NETWORKS.md, "Broadband draws offices and shops").
  Incentives raise the chance.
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
  its deposit; until the map's deposits feed the sites, none does.
  **The unlimited-resources cheat** (`Cheats.UnlimitedResources`, decided
  27 November 2026) covers natural resources only: every site reaches
  every deposit (`EconomyWorld.UnlimitedResources`, `ResourceNeeded`, set
  each tick from the game's setup, so loaded games keep it), and pumping
  never lowers the groundwater table. When extraction uses deposits up,
  they will not run down under the cheat either. Money is the separate
  unlimited-money cheat; goods made from the resources (aggregates, logs,
  ore) are still produced, shipped and bought as usual.

## Labour

Four skill levels (no qualification, vocational, degree, expert). Each day
every vacancy goes to the nearest job seeker of that skill (or one level
above) whose commute is under 45 minutes (the better of driving at the
congestion commuters expect and public transport door to door with its waits
and changes, issue #179: see [design/TRAFFIC.md](design/TRAFFIC.md) "Expected
congestion and commute times"); failing that, to an in-commuter
from a region linked by road or rail. Each month the wage of a level moves by
up to 3 % with the gap between vacancies and seekers, never below the
ruleset's minimum wage. Rises reach people already in work; cuts only reach
new hires.

## Municipal budget

`MunicipalBudget` keeps the balance, a ledger per month (lines named
`kind:id`: `tax:income`, `fee:waste`, `transfer:general_fund`,
`grant:urban_mobility`, `loan:3`, `interest:3`, `principal:3`,
`upkeep:<id>`, `construction:ground`, `incentive:rent`, `overdraft`,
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

Property transfer taxes (`sale_price` on property, such as Portugal's IMT)
are left to the housing market. Whoever pays a tax pays all of it; only its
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

The economy gives rulesets and scenarios the statistics `money`, `debt`,
`monthly_income`, `monthly_spending` and `jobs` (`RuleStats`).

The ruleset's `tax_due` hook, if any, computes every tax (brackets,
allowances). **The debt limit** is the ruleset's `debt` rule applied to the
budget's yearly revenue (taxes, fees, utility tariffs and transfers), with at least the
starting cash, so a new town can borrow to start. **Loans** are annuities;
the bank's rate is the base rate plus a premium growing with the square of
debt over the limit, and no loan may take debt over the limit.
**Grants** are decided about two months after applying, paid at once, and
clawed back unless the whole project (grant plus co-funding) is reported spent
on the required tag by the deadline. A negative balance pays overdraft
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

A project's cost counts once, towards the first approved grant that requires
any of its tags. The base game's `school` grants cannot be met until schools
can be built.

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
concessionaire's rent to the city is #243). Tariffs count as revenue for
the debt limit. A household in a residential building pays its home's share
of that building's meter (the meter over its homes, issue #257); one
elsewhere (a stand-in flat, a flat above shops) pays the typical home's bill:
what the residential buildings used, shared equally over their homes (homes
off a network bring the average down). Premises in a
block of homes are on the homes' meters. The bills are not saved: the next
solve meters everyone again.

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
| `ISiteServices`: power, water and broadband at a site now | Utilities (`FirmSiteServices`, from each building's `UtilityService` after the last solve; a building off the water mains uses its own well) | `AllServices`: everything everywhere |
| `IUtilityBilling`: a month's utility bill for a household or a site, with the lines the city collects | Utilities (`UtilityBilling`, from each building's `UtilityService.Meter` after the last solve) | `NoUtilityBills`: nobody is billed |
| `IFiscalRules` | Rules | `RulesetFiscalRules` over the ruleset and its fiscal profile; `FixedFiscalRules` in tests |

A service that also implements `IEconomyMonthListener` hears when a month
closes. All calls come on the main thread, at a fixed point in the tick, in
a fixed order.

## Player actions

Commands, from the panels and the console: the rules' `SetTaxRateCommand`,
and in `Commands/EconomyCommands.cs` `SetFeeCommand`, `TakeLoanCommand`, `RepayLoanCommand`,
`ApplyForGrantCommand`, `SetIncentiveCommand`, `SetBudgetSharesCommand`, and the developer
`StartEconomyDemoCommand`. A refusal is posted to the timeline.

## Panels

Two toolbar buttons in the City group (UI/Economy/EconomyPanels.cs):

- **Budget**: balance, income, spending, debt against the limit; each tax and
  fee with − and + inside its legal range and what it raised; each
  department's share with − and + (5 % a step) and last month's spending
  against it, or a button to start sharing the budget out; last month's
  income and spending by line; running loans with repay; new loans with the
  rate a bank offers; grants with their conditions and status.
- **Economy**: firms, jobs, job seekers, in-commuters and shipments; wage,
  open jobs and seekers per skill level; each good's local price, output,
  use, imports and exports; industries by workers and profit.

The top bar's money figure is the municipal balance.

The statistics window (see [UI.md](UI.md), "Statistics window") charts the
budget's three years of `BudgetMonth` history and the economy's own monthly
history, `EconomyWorld.History` (Core/Economy/EconomyHistory.cs): when each
month closes, the firms open, residents working, workers commuting in, jobs
open, people looking for work and what the month's imports cost are noted;
the last 36 months are kept.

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
save starts with none). Goods and industries are written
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

- Commuting out of the city to jobs in regions; regions switching to full
  agents when someone governs them (M4).
- Housing market (rents and prices of homes) is the zoning and people
  threads'; the economy reads the assessed value they report.
- Freight firms (hauliers) as agents; freight charges leave the city today.
- Construction buying building materials, and municipal service staff hired
  from the labour market.
