# People and households

How the population simulation works and how other systems plug into it. The
design behind it is in [design/PEOPLE.md](design/PEOPLE.md).

## The model

- **One agent per household.** A household is an entity with a `Household`
  component and a `Person` buffer: a household of four is four `Person`
  entries, so every resident is counted exactly.
- **A person** has a birth day (age follows from the calendar), sex (for
  births and life expectancy only), role in the household, education
  (none, basic, secondary, university), skill (the economy's four
  `SkillLevel`s), what they do (infant, pupil, student, working, looking for
  work, retired), health (0 to 100), and whether they are religious (one
  generic yes or no, no specific faiths). Ethnicity is not modelled.
- **A household** has its home, savings and income in cents, rent,
  satisfaction (0 to 100), commute time, the cars it owns (and how many are
  electric), and the shops and leisure place it uses.

## Life cycle (every calendar day)

`LifeCycleSystem` runs a parallel Burst job over every household. For each
person it draws from their own random stream
(`SimRandom.ForKey(seed, stream, day, personId)`):

- **Death** from an age and sex life table (Portugal 2022: life expectancy
  78.6 for men and 84.0 for women as simulated), raised or lowered by health.
- **Birth** for women aged 15 to 49 from fertility by age (Portugal 2022,
  1.43 children per woman), more with a partner at home, less with two
  children already.
- **Birthdays** move people on: school at 6, basic school done at 15,
  secondary at 18 (then university for about half, or work), a degree at
  22, retirement at the ruleset's age (66 by default). Health drifts towards
  what is normal for the age.

Every person draws every day, so births and deaths never come in waves. The
tables are integer thresholds out of 2^32, built by `Tools/people/tables.py`,
so results are the same on every machine.

## Every month

`HouseholdMonthSystem`, on the main thread in household id order:

1. **Jobs.** Jobs held by people who no longer work go back; about 0.8% of
   workers lose their job each month; job seekers are hired from the job
   market for their skill or a lower one.
2. **Money.** Income (wages, pensions, benefits), rent and living costs. With
   the economy connected, the economy pays wages and charges shopping during
   the month; the people model only adds pensions and benefits and pays rent.
3. **Satisfaction** from work, rent against income, quality of life,
   commute, health, and a place of worship for religious people.
4. **Leaving.** Unhappy and homeless households leave the city; evicted
   households on notice do not (see "Moving within the city").
5. **Moving out.** Grown-up children with work leave home, about 1% of
   couples a year separate, and people living alone pair up; each needs a
   vacant home it can afford.
6. **Moving within the city.** Homeless households look for a home, and
   households with a reason move to a better one (see below), before
   newcomers get the vacant homes.
7. **Newcomers.** If homes are vacant, households arrive in proportion to the
   city's attraction: unemployment and quality of life here against outside
   (`PeopleSettings`), and whether jobs are open.

**Cars** (after step 3, `Core/Transport/CarOwnership.cs`). Each household wants a
number of cars: per adult, about a third on pensions or benefits (under 600 a
month per adult), 0.6 under 1 000, 0.8 under 1 600 and 0.95 above; a tenth
more with children; times 0.6 where shops are under 500 m away (dense), 0.85
under 1 500 m and 1.05 further or with no shops (the walk to the household's
shops stands in for density until buildings know theirs). Never more than its
adults, nor three. The household's seed (from its id) rounds the fraction, so
the same household always wants the same and the city averages out. Each
month a household short of cars buys one with a 20 % chance if it has 2 000
saved; one with a car too many sells one with a 15 % chance, at once when in
debt (combustion cars first). Newcomers arrive with the cars they want;
someone leaving home starts with none and buys later. **Electric cars:** a new
car is electric at the year's share of sales (5 % in 2020, 20 % in 2024, 55 %
in 2030, all from 2035), arriving households' cars at the fleet's share
(about 4 % in 2024), and each car is replaced with a 0.7 % chance a month
(about twelve years), electric at that year's sales share. Running costs and
car prices are not charged yet.

## Every day: plans and trips

`DayPlanSystem` has every household plan its day (parallel Burst job,
`DayPlanner`): commutes to work on weekdays (and some weekend shifts) timed to
each job's start, school and university outside July and August, shopping
and going out. All the day's trips are sorted into one schedule by departure
time.

**Who gets the car.** A trip's `CarAvailable` is set only when one of the
household's cars is free. The cars go first to the adults who go to work that
day, longest commute first (a household with one car and two commuters gives
it to the one going further); cars nobody took stay at home for school runs,
shopping and going out, and from 18:00 the commuters' cars are back for the
evening.

### The trip exchange (for traffic)

The people singleton (`PeopleSingleton` entity) holds:

| Piece | What |
| --- | --- |
| `TripRequest` buffer | Trips whose departure time has come, appended by `TripDispatchSystem` every tick. Each has a trip id, the household entity and id, the person id, the departure time, from and to (`PlaceRef`: kind, id, position in metres), the purpose, whether a car is available, and a weight |
| `TripOutcome` buffer | Filled by traffic when a trip ends: trip id, household, person, purpose, mode, travel seconds, arrived or not |
| `TripExchange` | `ExternalTraffic` (set it to 1 when traffic consumes the requests), the sampling rate, and today's counters |

Every tick, `TransitDemandSystem` chooses each trip's mode (public
transport trips ride the lines), then `HouseholdTrafficSystem` puts the
walking, cycling and car trips into traffic (below), and
`TripStandInSystem` completes whatever is left at once with a travel time
from the distance. `TripOutcomeSystem` turns commute times into household
satisfaction. A mod or test that wants the requests itself sets
`ExternalTraffic = 1`, reads and clears the `TripRequest` buffer every
tick and appends a `TripOutcome` when each trip ends; the game's traffic and
the stand-in then stand aside.

### Trips in traffic

`HouseholdTrafficSystem` (`Simulation/People/HouseholdTraffic.cs`) hands
household trips to the traffic on the player's roads (not a demo grid):

- **What goes.** Trips whose mode is Walk, Bike or Car. Each becomes one
  agent from the lane nearest its start to the lane nearest its end (within
  500 m, by the mode's lanes), leaving at the tick it is handed out.
- **Cars only when free.** A car trip needs the day planner's
  `CarAvailable` and a car of the household not on the road already: no more
  of its cars drive at once than `Household.Cars`. Without one it walks (up
  to 3 km) or goes by public transport through the stand-in.
- **Parking** (#172). Every owned car stands somewhere: at home in the home
  building's basement or yard (`Household.HomeBuilding`), else the nearest
  public bay, else at the door. A car trip from home takes a car standing at
  home and starts from its bay; it holds a bay at or near where it goes (the
  destination building's own bays first, then the nearest kerb or car park
  within 400 m; none free: the roadside by the door) and the walks between
  bays and doors count in its time. The car waits there for its driver's
  trip home, which drives it back whatever mode was drawn; a car with no way
  home, or left out a whole day, is fetched home by estimate. A car is free
  for another trip only while it stands at home. Once a calendar day cars
  bought or sold, households that moved or left are put in order
  (`HouseholdTraffic.Sweep`). See TRAFFIC.md, "Parking".
- **What comes back.** When the agent arrives, or is taken off for good
  (stuck, or gave up after gridlocks), a `TripOutcome` with the request's
  `Weight`, the mode, and the travel time on the movement clock from the
  tick it left plus the walk between door and lane at 1.4 m/s. Outcomes are
  queued in the order traffic reports them and handed to the people systems
  at the next update.
- **Not carried.** No lane near either end, or no route: the trip stays in
  the buffer for the stand-in (counted in `HouseholdTraffic.Stats`).
- **Road edits.** Trips keep their agents in the rebuilt traffic, as freight
  does; trips whose way went are settled with an estimate (arrived, in the
  larger of the time so far and the planned time).
- **Sampling.** Only the sampled trips are driven (one agent each, whatever
  its weight); outcomes carry the weight, so statistics scale as below. Tolls
  a sampled car paid are booked once by the traffic and `Weight - 1` more
  times by `HouseholdTraffic` (`fee:tolls`), counted on the route the car
  finished on.
- **Saved** in `people.trips-in-traffic` (after the traffic): every trip on
  the road with its agent and held bay, outcomes not yet handed over, the
  totals, and where every household car stands (version 2), and each car
  trip's cruise for a space (version 3).
- **Cruising for a space** (#173). A car trip with no free bay near where it
  goes drives to the door and cruises from there: it looks again after every
  loop round the block, a little further each time, and after 6 loops or 15
  minutes is left at the roadside unlawfully. The cruise is part of the
  trip's time, and the cruising cars are on the road (see docs/design/TRAFFIC.md,
  "Cruising for a space"; `parking stats` shows the share and averages).

Still to come: trips that start at the building's door rather than its centre.

**Sampling.** At the default pace (1 hour of play = 1 day) every trip is
driven. At 1 week per hour only 1 in 7 trips is handed to traffic, at 1 month
per hour 1 in 30, each with `Weight` 7 or 30 for statistics (see the roadmap
Decisions). A person's trip out and trip home are sampled together, by a draw
from the person's own seeded stream, so replays sample the same trips.

### Sampling and statistics

The rule (`Core/Calendar/TripSampling.cs`): **statistics count weights,
agents count once.** A sampled trip's `Weight` is the real trips it stands
for, and every statistic of trips adds the weight instead of 1, so the
figures for a day are the same at every pace (give or take the sample's
noise). What the trip does as an agent happens once, as simulated.

| Figure | How it scales |
| --- | --- |
| Trips planned today (`PlannedToday`) | Counted in full when the day is planned (every trip, sampled or not) |
| Trips handed out (`RequestedToday`) | Not scaled: the agents actually sent |
| Trips completed and their travel time (`CompletedToday`, `TravelSecondsToday`) | Weighted by the outcome's `Weight` (the request's, copied by whoever reports it; 0, from older saves, counts as the day's rate); `TripSampling.AverageSeconds` gives the average trip |
| Mode share, trips with no transit journey | Weighted (`ModeSplit`, by `TransitDemandSystem`) |
| Fares | Each request pays its fare times its weight |
| Transit ridership (boardings, alightings, passenger-km, riders who gave up) | Simulated riders times `TransitStatsBook.TripsPerRider` = `TransitSampling.RealTripsPerRider`: 24 requests per rider times the weight (24, 168, 720 by pace), see [TRANSIT.md](TRANSIT.md) |
| A household's commute (`CommuteMinutes`) and satisfaction | Agent-level: each outcome counts once in its household's moving average |
| Vehicles on roads, congestion, bus loads and crowding | As simulated, never scaled |
| Traffic counts and tolls | Vehicles count once on the road, as simulated; the tolls a sampled household car pays are booked times its weight, like fares (the traffic books one, `HouseholdTraffic` the other `Weight - 1`) |

Weights are fixed when the day is planned and all scaling is integer
arithmetic, so the same seed gives the same figures, and saves keep them.

## Homes, jobs and services (for zoning, economy and services)

The people model asks for homes, jobs and services through interfaces in
`Core/People/Markets.cs`, set on `CityMarkets`:

| Interface | Owner | Stand-in |
| --- | --- | --- |
| `IHousingMarket` | Zoning and buildings: vacant homes, moving in and out, rent | `ZonedHousingMarket` over the zoned buildings; `StubHousingMarket` (flats on a grid, added with `people stub`) only as its fallback |
| `IJobMarket` | Firms (the economy) | `StubJobMarket`: jobs by skill at 2025 Portuguese wages, added with `people stub` |
| `ICityLife` | Services and environment: quality of life, healthcare, schools, shops, leisure, places of worship | `StubCityLife`: an ordinary town |

All calls happen on the main thread in a fixed order; implementations must be
deterministic. `CityMarkets.Reset()` puts the stand-ins back when a game
starts.

### Homes in zoned buildings

Households live in the homes of zoned buildings (`Building.Homes`, issue
#257; `Simulation/People/ZonedHousingMarket.cs`). `HousingMarketSystem`
puts a `ZonedHousingMarket` in `CityMarkets.Housing` (wrapping whatever
stand-in was there) and refreshes it whenever the buildings change
(`BuildingRegistry.Version`), before households look for homes.

- **Which homes.** Every finished building with homes: not a building site,
  not one being demolished. All the homes of a building share one home
  number, `HomeIds.ForBuilding` of its persistent id (from 2^30 up; stand-in
  flats stay below), one position (the footprint centre at ground level),
  one size and one rent. Bedrooms come from the housing floor area per home,
  about 40 m² a bedroom (1 to 4); rent is the stand-in's for that many
  bedrooms (350 € plus 200 € a bedroom) until the economy sets rents.
- **Moving in.** The smallest home that fits and that the household can
  afford, nearest to `HomeSearch.NearPosition` when the search gives one,
  then the lowest number. The household keeps the number (`HomeId`), the
  building (`HomeBuilding`) and its position (`HomePosition`), so trips,
  districts, services and cars at home (`HouseholdOps.CarsAtHomes`, per
  building) all start from the real building.
- **Who lives where** belongs to the households and is saved with them; the
  market only counts, recounting from the households after a load or when
  the buildings change.
- **Losing a home.** When a building starts coming down or disappears, its
  households are evicted at the next refresh (`HouseholdOps.LoseHome`, in
  household id order): see "Moving within the city".
- **The stand-in flats** are a fallback: offered only while the city has no
  zoned homes at all (tests, developer demos with `people stub`), and kept by
  whoever lives in one. A new game has no flats, so people arrive as soon as
  the first homes are built.
- **Utility bills.** A household in a residential building pays its share of
  that building's meter (`UtilityBilling`); others pay the typical home's
  bill (see [ECONOMY.md](ECONOMY.md), "Utility bills").

### Starting population

A new game on a real place that imports the existing city (issue #151,
[MAPS.md](MAPS.md#importing-the-existing-city)) starts with the households
living in its buildings, from the place's census (issue #265; where the
figures come from and the `census.csv` table: [MAPS.md](MAPS.md#census-starting-population)).
`SettleCensusCommand` runs right after the last batch of OpenStreetMap
buildings is placed (`UI/CityImport.cs`):

- **How many.** The homes standing on the map times the census's share of
  dwellings that are a usual residence (69 % in Portugal: the rest are
  second homes or vacant), never more than the census's households.
  `CensusHouseholds.Plan` spreads them over the buildings in proportion to
  their homes, in home number order, so the total is exact and no building
  is over-full.
- **Who.** `CensusHouseholds.Draw` (pure, `Core/People/Census.cs`) draws
  each household's size from the census's household sizes (1 to 5+), the
  head's age from the census's adults weighted by how often each age heads
  a household, then a partner (most households of two or more), children
  for the rest of a family (born when the head was 20 to 42, grown-up ones
  at home until about 34, as is common in Portugal), a lone parent in some,
  older relatives or flatmates otherwise. `HouseholdGenerator.FromCensus`
  makes them people like any resident (sex, education by cohort, work,
  health, religion, savings), and `HouseholdOps.Spawn` moves them in with
  the cars they want. Rent is not checked: they already live there.
- **Deterministic.** Draws come from the world seed, the building's home
  number and the household's place in it (`CensusRandom`, SplitMix64, and
  `SimRandom` stream `SettleCensusCommand.StreamId`), so the same map and
  seed give the same people. Invented maps keep starting empty.
- **Saved** like any households (`people.households`); the command only
  runs for a new game.

For Portugal (Censos 2021) the drawn population has about 2.44 people a
household (census 2.5), 10.5 % aged 0-14 (12.9 %) and 25 % aged 65 or over
(23.4 %).

### Moving within the city

Issue #266; rules in `Core/People/HomeMoving.cs`, applied by
`HouseholdOps.LoseHome` / `TryRehouse` and `HouseholdMonthSystem.MoveHomes`.

- **Eviction.** A household whose building is being demolished (or has gone)
  is evicted with `HomeMoving.EvictionNoticeMonths` (2) months of notice
  (`Household.NoticeMonths`, saved) and at once looks for another home in the
  city: the smallest it needs that its income (40 %) or its savings (a
  twelfth) can pay, nearest to where its first worker works. If there is
  none it stays homeless where it was, looks again every month, and does not
  leave while on notice; the notice runs down one each month, and after it
  the household leaves like any homeless one (a quarter of them a month)
  unless it finds a home first.
- **Homeless households** (evicted or not, e.g. from older saves) look for a
  home every month, before newcomers are offered the vacant ones.
- **Moving to a better home.** Once a month, in household id order, a
  household that has lived in its home for half a year (`SettleDays`) and has
  a reason looks with a chance from its own random stream (`HomeMoving.StreamId`,
  so other draws are not disturbed): too few bedrooms for its people (15 %
  a month), rent above what it can afford (10 %) or a commute over 40 minutes
  (4 %). It reserves the home the market offers for that search (more
  bedrooms; a lower rent; near work) and moves only if it is better for that
  reason (more bedrooms; enough bedrooms and cheaper; enough bedrooms and at
  most three quarters of the distance to work). Otherwise the home goes back.
  Moving updates the home, building, position, rent and moving day, and the
  shops, leisure and schools near the new home; jobs are kept.

### With the economy

The economy reaches households through `IHouseholdDirectory`
(`Core/Economy/Seams.cs`). While an economy runs (`EconomySession.Current`),
`PeopleCalendarSystem` sets `EconomySession.Services.Households` to the
people model's `HouseholdDirectory` (`PeopleEconomy.Connect`) and replaces
the job market with `EconomyJobs`: people stop hiring themselves
and wait for `SetEmployment`. When someone leaves a job (retires, dies,
moves away, loses the job), `IHouseholdDirectory.TakeLeavers` lists them once so the economy
can free the place.

## Statistics and the info panel

`PopulationStatsSystem` recounts everything each day into `PopulationStats`,
an `AgePyramidBand` buffer (21 five-year bands by sex) and a
`PopulationMonth` history (ten years). Rulesets read `population`,
`households`, `electors`, `workers`, `unemployed` and `unemployment_rate`
(`Scripting/PeopleRuleStats.cs`).

The residents count on the top bar opens the population panel (also **H**):
pictograms with numbers, names in tooltips, education and skill bars, the age
pyramid and the last two years. One tile counts the cars households own, the
share electric and (in its tooltip) the households without a car. The statistics window's Population tab
charts the whole history (see [UI.md](UI.md), "Statistics window"). The `people` console command prints the same
figures and one household (see [COMMANDS.md](COMMANDS.md)).

The eye button on the population panel opens the inspect panel on a
household (each click the next one); a building's panel lists the households
living in it (`Household.HomeBuilding`). The household and person
panels show money, satisfaction, members, jobs, schools and the day's trips
(`UI/Inspect/HouseholdInspector.cs`; see [UI.md](UI.md), "Inspecting").
People travelling on the map cannot be picked as people yet; the vehicle inspector can open a household with `HouseholdInspector.Open`.

## Saved games

The `people.households` section (`Simulation/People/HouseholdSaveSection.cs`)
saves every household and its people with their ids unchanged (the economy
and politics refer to households by `Household.Id`), and everything still
pending: today's schedule (`ScheduledTrip`) and the cursor through it, the
`TripRequest` and `TripOutcome` buffers, the job leavers the economy has not
taken yet, and which stand-in homes and jobs are taken. Settings, the id
counter and the statistics and history come back too. Households are owned by
the section: `HouseholdOps.Spawn` gives each a persistent id, so other
sections can refer to them with `WriteEntity`. A household that left the city
after planning its day is saved as no household on its trips, which are then
dropped when due, as they would have been. Homes are the housing market's
numbers (`HomeId`) and, from version 4, the zoned building as an entity
reference (`WriteEntity`); older saves had households only in stand-in
flats, so their homes load as they were. Version 3 saves each household's
cars and electric cars (and the car counts in the statistics); a version 2
save only knew whether a household had a car, so one that had gets the cars
it would want now (at least one), electric at the fleet's share, from its
own seed. See [SAVES.md](SAVES.md).

## Code

| Where | What |
| --- | --- |
| `Core/People/PeopleComponents.cs` | `Person`, `Household`, `PeopleSettings`, enums |
| `Core/People/Demography.cs` | Life tables, `LifeCycle.StepDay` |
| `Core/People/Households.cs` | `HouseholdRules` (kind, rooms, income, satisfaction), `HouseholdGenerator` |
| `Core/People/Trips.cs` | `TripRequest`, `TripOutcome`, `TripExchange`, `DayPlanner` |
| `Core/Transport/CarOwnership.cs` | Cars a household wants, the monthly buy/sell/replace rule, electric shares by year |
| `Core/People/Census.cs` | `CensusProfile` (a census table), `CensusCatalog` (shipped INE figures), `CensusHouseholds` (how many and who, for a starting population) |
| `Commands/CensusCommands.cs` | `SettleCensusCommand`: a real place's starting population |
| `Core/People/Markets.cs` | Housing, job and city-life interfaces and stand-ins, `HomeIds` |
| `Simulation/People/ZonedHousingMarket.cs` | `ZonedHousingMarket` (homes in zoned buildings) and `HousingMarketSystem` |
| `Core/People/PopulationStats.cs` | Statistics components |
| `Simulation/People/` | The systems, `HouseholdOps`, `HouseholdDirectory`, `HouseholdSaveSection`, `HouseholdTraffic` (trips in traffic) and its save section |
| `Commands/PeopleCommands.cs` | `AddStubHomesAndJobsCommand`, `SettleHouseholdsCommand` |
| `UI/Hud/PeoplePanel.cs`, `UI/Console/PeopleConsole.cs` | Panel and console command |

## Not yet

- Parking the household's cars in bays: the parking model has kerb bays and
  car parks but no home bays (drives, garages, residents' street parking), and
  household car trips drive door to door without parking (#172). Owned cars stand at home as
  counts (`HouseholdOps.CarsAtHomes`, by home); the owned electric cars are not
  yet the `EvFleet`'s cars (traffic still draws those by `ev_share`).
- Buying, insuring and running cars does not cost households money yet.

- Census employment and income: a starting population's work follows age
  and education as for newcomers, not the census's employment rate; ages
  match the census's bands only roughly (children a little under, the old a
  little over, as drawn for Portugal); a map covering several municipalities
  uses the governed one's figures everywhere; no shipped figures outside
  Portugal (a `census.csv` brings them).
- Rents set by the economy (zoned homes charge the stand-in's rent by
  bedrooms), so moving for a cheaper home only downsizes for now. Moving for
  a better neighbourhood (quality of life at the home), and moving costs.
- Evictions and moves within the city are not in the population statistics
  yet (only `HouseholdMonthSystem.LastMonth`).
- Children escorted to school; day care; school holidays beyond summer.
