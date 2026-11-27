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
4. **Leaving.** Unhappy and homeless households leave the city.
5. **Moving out.** Grown-up children with work leave home, about 1% of
   couples a year separate, and people living alone pair up; each needs a
   vacant home it can afford.
6. **Newcomers.** If homes are vacant, households arrive in proportion to the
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

Traffic, in its own system after `TripDispatchSystem`: set
`ExternalTraffic = 1`, read and clear the `TripRequest` buffer every tick,
and append a `TripOutcome` when each trip ends. Until traffic does,
`TripStandInSystem` completes every trip at once with a travel time from the
distance. `TripOutcomeSystem` turns commute times into household
satisfaction.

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
| Traffic counts and tolls | As simulated: traffic does not drive people's trips yet. When it does, toll revenue from a people trip must be booked times its weight, like fares, while the vehicle still counts once on the road |

Weights are fixed when the day is planned and all scaling is integer
arithmetic, so the same seed gives the same figures, and saves keep them.

## Homes, jobs and services (for zoning, economy and services)

The people model asks for homes, jobs and services through interfaces in
`Core/People/Markets.cs`, set on `CityMarkets`:

| Interface | Owner | Stand-in |
| --- | --- | --- |
| `IHousingMarket` | Zoning and buildings: vacant homes, moving in and out, rent | `StubHousingMarket`: flats on a grid, added with `people stub` |
| `IJobMarket` | Firms (the economy) | `StubJobMarket`: jobs by skill at 2025 Portuguese wages, added with `people stub` |
| `ICityLife` | Services and environment: quality of life, healthcare, schools, shops, leisure, places of worship | `StubCityLife`: an ordinary town |

All calls happen on the main thread in a fixed order; implementations must be
deterministic. `CityMarkets.Reset()` puts the stand-ins back when a game
starts.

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
numbers while the stand-in provides them. Version 3 saves each household's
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
| `Core/People/Markets.cs` | Housing, job and city-life interfaces and stand-ins |
| `Core/People/PopulationStats.cs` | Statistics components |
| `Simulation/People/` | The systems, `HouseholdOps`, `HouseholdDirectory`, `HouseholdSaveSection` |
| `Commands/PeopleCommands.cs` | `AddStubHomesAndJobsCommand`, `SettleHouseholdsCommand` |
| `UI/Hud/PeoplePanel.cs`, `UI/Console/PeopleConsole.cs` | Panel and console command |

## Not yet

- Parking the household's cars in bays: the parking model has kerb bays and
  car parks but no home bays (drives, garages, residents' street parking), and
  people's trips are not driven by traffic yet. Owned cars stand at home as
  counts (`HouseholdOps.CarsAtHomes`, by home); the owned electric cars are not
  yet the `EvFleet`'s cars (traffic still draws those by `ev_share`).
- Buying, insuring and running cars does not cost households money yet.

- Starting population from census data on imported maps (INE for Portugal).
- Moving within the city to a better home; eviction when a home is demolished.
- Children escorted to school; day care; school holidays beyond summer.
