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
  what is normal for the age. Whether basic (97 %) and secondary (85 %)
  school are finished depends on how good the pupil's schools were: the
  city's own primary and secondary schools, by age, or the neighbouring
  towns' where it has no place for them (#292, see
  [design/SERVICES.md](design/SERVICES.md#education-day-care-primary-and-secondary-schools-292)).
  Likewise the degree (80 % elsewhere) depends on the city's university or
  polytechnic, where it has room for the student (#293, see
  [design/SERVICES.md](design/SERVICES.md#higher-education-universities-and-polytechnics-293)).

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
   Rent goes to the building's owner (issue #274). The homes of
   owner-occupied buildings are bought and sold (issue #275): a household
   moving into one buys it when its savings cover the deposit and the
   property transfer tax and its income the mortgage, otherwise rents it;
   an owner pays its home's upkeep and its mortgage instalment instead of
   rent, and sells when it moves within the city (households from older
   saves pay 40 % of the market rent as before; see "Owners" and "Home
   sales" in [design/LAND.md](design/LAND.md)).
3. **Satisfaction** from work, rent against income, quality of life,
   commute, health, and a place of worship for religious people.
4. **Leaving.** Unhappy households leave the city; homeless ones mostly
   stay, fewer in a shelter, and evicted households on notice do not (see
   "Homelessness" and "Moving within the city"). Neighbouring
   municipalities with fewer people out of work or a better life than a
   home pull its household away: the leave chance goes up 2% per point of
   quality of life or 0.4 points of unemployment they are ahead, down as
   they are behind, between half and double (`NeighbourMigration`, issue #271).
5. **Moving out.** Grown-up children with work leave home, about 1% of
   couples a year separate, and people living alone pair up; each needs a
   vacant home it can afford.
6. **Moving within the city.** Homeless households look for a home, and
   households with a reason move to a better one (see below), before
   newcomers get the vacant homes.
7. **Newcomers.** If homes are vacant, households arrive in proportion to the
   city's attraction: unemployment and quality of life here against outside
   (`PeopleSettings`), and whether jobs are open. With neighbouring
   municipalities, "outside" is half the settings and half the neighbours,
   weighted by population.

**Neighbours** (`Core/People/NeighbourMigration.cs`, issue #271). Migration
reads the neighbouring municipalities through `CityMarkets.Neighbours`, an
`INeighbourOutlooks` listing each neighbour's population, unemployment and
quality of life in a fixed order. The coarse neighbour simulation (issue #334,
below) installs its `NeighbourSet` there; on a map with no neighbours, or
before they are seeded, `NoNeighbours` stands in and migration is exactly as
it was (compared with `PeopleSettings` only). Nothing new is saved by
migration itself.

**The neighbouring municipalities** (`Core/Territory/Neighbours.cs`, issue
#334; `NeighbourMonthSystem`, `territory.neighbours` in saves). Every
municipality of the map's territory other than the governed one is simulated
summed: residents, jobs, unemployment, quality of life (0 to 100),
attractiveness and its yearly growth, whole numbers only. Seeding
(`NeighbourSet.Seed`, from the territory and the world seed, so the same map
and seed always give the same region): a neighbour named like a municipality
in the shipped census figures (`CensusCatalog`, Portugal) starts with its
census population; others with 8 000 to 60 000 residents drawn from the seed.
Each gets 360 to 460 jobs per thousand residents and a quality of life within
8 points of 50. Every calendar month, before the households decide
(`NeighbourSet.AdvanceMonth`):

- quality of life takes a step one month in four (up, down or back towards
  50, never more than 15 away);
- unemployment moves a sixth of the way to what the jobs give (65 per
  thousand at 0.85 jobs per worker in the labour force, 48 % of residents;
  3 per thousand more for each hundredth fewer; 20 to 300);
- attractiveness is worked out like the city's (`NeighbourSet.Attraction`:
  40, plus unemployment and quality of life against the 65 and 50 of
  `PeopleSettings`' defaults, plus 30 when jobs go begging);
- residents change by natural change (-2 per thousand a year) plus migration
  towards the more attractive places of the region: a thousandth a year per
  point above the region's average (population weighted, the governed city
  counting with its residents, unemployment and households' average
  satisfaction), at most 3 % a year either way; fractions of a person are
  carried over so small towns change too;
- jobs move a twenty-fourth of the way to what the residents carry, with a
  0.2 % shock either way.

**Governed neighbours** (issue #305). When a player or AI mayor comes to
govern a neighbour as a municipality of its own (`NeighbourSet.Govern`;
`GovernNeighbourCommand`, console `territory govern <number>`, from the
scenario editor and the console, later multiplayer; in a game the
governed way to take land is annexation or merger, below), it leaves
the summed model and its land is simulated in full, like the governed
municipality's:

- **The record stands still.** It stays in the set (and the save, layout 2:
  a governed flag per neighbour) with its residents and jobs of the day it
  was taken over, but is left out of `NeighbourSet.Summed`, the totals and
  averages, the monthly advance, what migrants compare the city with
  (`INeighbourOutlooks`), the visitors' region and utility contracts.
- **Its land is governed** (`NeighbourSet.IsGoverned`,
  `NeighbourSession.IsGoverned`, `TerritoryLayer.IsGoverned`): it can be
  zoned, planned and put in districts; its lanes carry agents instead of
  summed flows and no background traffic (design/TRAFFIC.md, "Beyond the
  municipality"); its trade region is retired (ECONOMY.md, "Neighbouring
  municipalities").
- **People and firms**: its record's residents move into the vacant homes of
  the buildings standing on its land as households (issue #576,
  `Simulation/People/TerritorySettlement.cs`): drawn from the place's census
  (its name in the shipped figures, else the country's, else Portugal's) as
  a real city's starting population is, in home number order, the draws
  from the world seed, the territory and the home, so every machine settles
  the same people; homes its land does not have leave the rest uncounted.
  Buildings on its land were always simulated as households and firms, so
  they carry on; empty homes and land there fill as anywhere in the city,
  and its jobs are the firms its buildings hold, founded by the economy as
  anywhere, and its record's jobs become firms on its free sites through the
  economy's founding (`NeighbourFirms.Found`, issue #576). Where players govern it, its census, budget and electorate are
  its own ([GOVERNANCE.md](GOVERNANCE.md#one-government-per-municipality)).
- **Summed again** (`NeighbourSet.Release`, console `territory release
  <number> [residents jobs]`): without figures given, the households living
  on its land leave the full simulation and their people become its
  residents, the jobs of the buildings on it its jobs (`TerritorySettlement.Unsettle`);
  with figures, it takes those. It advances monthly again; its region and
  background traffic come back.
- **Annexed and merged land** (issue #337): the residents the record loses
  with the land move into its homes the same way, before it changes hands
  (see [POLITICS.md](POLITICS.md), "Its residents move in").

Both switches are simulation commands, so every machine makes them on the
same tick; the systems that read the territory notice them through
`NeighbourSet.GovernanceRevision`.

**Annexed and merged neighbours** (issue #337; see "Annexation and merger"
in [POLITICS.md](POLITICS.md)). Annexed land becomes the governed
municipality's on the territory layer, and the neighbour's residents and
jobs (and the populations of its last twelve months) shrink by the share
of its cells it lost (`NeighbourSet.Cede`, `NeighbourSet.ShareOf`: people
spread evenly over its land); those living there are now the full
simulation's to count, as for governed neighbours. A merged neighbour, or
one annexed down to nothing, is taken out of the set (`NeighbourSet.Merge`)
and so out of the save; `territory` lists it as merged. Both bump
`GovernanceRevision`.

What other systems read, from `NeighbourSession.Of(map)` (or
`NeighbourSession.For`, which seeds): each `NeighbourMunicipality`
(`Population`, `Jobs`, `UnemploymentPermille`, `QualityOfLife`,
`Attractiveness`, `GrowthPermillePerYear`, `GrowthOverLastYearPermille`,
`LabourForce`, name and OSM id) and the region's totals and averages
(`TotalPopulation`, `TotalJobs`, `AverageAttractiveness`,
`AverageQualityOfLife`, `AverageUnemploymentPermille`). People moving between
the city and a neighbour can be booked with `RecordMigration` (not yet called:
migration still treats leavers as leaving the map). Not yet: the economy's
trade regions (`ExternalRegion`, #304) are not fed from these figures, and
traffic summed outside the governed municipality (#158) is still to read
them. A save made before neighbours existed seeds them afresh on the next
month, as they would have started.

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
(about twelve years), electric at that year's sales share.

**What cars cost** (#575, `CarCosts` in the same file). Each month a
household pays, per car: owning it (depreciation or the loan, 110 €; an
electric car 40 € more in 2024, falling to the same in 2032), insurance with
road tax and inspection (45 €), upkeep (35 €, electric 20 €); and for the
kilometres its car trips drove that month, fuel or charging at mode choice's
per-km cost (`car_cost_per_km_cents` in
`core.transport/transport/mobility.toml`; an electric car at 40 % of it). The
kilometres are counted as car trips end in traffic (`CarMileage`, kept by
`HouseholdTraffic.Mileage` and saved in `people.car-mileage`): the straight
line between the trip's ends times mode choice's 1.3 road detour, plus what a
car cruised for a space, times the trips a sampled one stands for. Which car
drove is not tracked, so the kilometres are shared by the fleet's mix. Where
nobody counts (no household traffic) a car is taken to drive 1 000 km a
month. A combustion car driving that costs about 340 € a month. A car bought
costs the 2 000 € deposit; one sold fetches 1 500 €.

Buying reads the cost: a household short of cars buys one only if what is
left of its income after rent, living costs and its cars covers the new
car's month (at the usual distance); one whose cars cost more than it has
left sells one (as one with a car too many does: 15 % a month, at once in
debt).

**Where the money goes** (`HouseholdCarBills.Spend`, after the month's
households, in id order): fuel to the fuel stations within shopping reach
of the home, the car (owning, the deposit) and its repairs to car dealers,
the cheapest counting the way first (`EconomyWorld.SellToHousehold`); what
no seller in reach has is bought outside and shows as room for a local one.
Charging goes to whoever sells the `electricity` good (nobody in the base
game: it leaves the city); insurance and road tax always leave. The economy's
daily shopping then leaves fuel and vehicles out for the city's households
(`IGoodsBoughtElsewhere`), so they are not paid twice. No sales tax is added
to the bill.

**Mode choice** weighs a car trip at the same per-km cost over the same
detour, with the household's electric share (`TripOptions.CarElectricPermille`):
its electric cars' kilometres cost less there as on the bill. Owning and
insurance are not per trip, so mode choice does not weigh them; car
ownership does. The household inspector shows the bill so far this month,
part by part. Newcomers still arrive with the cars they want.

## Every day: plans and trips

`DayPlanSystem` has every household plan its day (parallel Burst job,
`DayPlanner`): commutes to work on weekdays (and some weekend shifts) timed to
each job's start, school and university outside the school holidays, day
care, shopping and going out. All the day's trips are sorted into one
schedule by departure time.

**Hours and nights out** (issue #272). Work trips follow each person's
shift, which the economy sets from the firm's opening hours (see
[ECONOMY.md](ECONOMY.md), "Opening hours"). Shoppers leave while the shops
are open (`DayPlanner.ShopsOpenMinute` to `ShopsCloseMinute`, an hour inside
each end). On top of the evening outings (18:00 to 21:00 on weekdays), adults
go out at night (`DayPlanner.NightOutPermille`): on Friday and Saturday
nights a fifth of those under 30, 9 % of those 30 to 44, fewer older, and a
few on other nights; they leave from 22:00 to 23:30 for their leisure place
and come home two and a half to five hours later. A trip home may leave
after midnight, up to 08:00 the next morning (`LatestReturnMinute`, also
for late shifts): `DayPlanSystem` carries the trips of yesterday's schedule
not yet sent that leave today into today's (they are saved with the
schedule, and counted on the day they leave). Night outs go to a bar or
club that is open (see "Where trips go" below). The night before a public
holiday is like a Friday's (see "Public holidays" below).

**Public holidays** (issue #760). The ruleset's `public_holidays`
(`PublicHolidayCalendar.Current`, `Core/People/PublicHolidays.cs`; see
[RULESETS.md](RULESETS.md), "Public holidays") change the day. Without a
list there is New Year's Day only. On a holiday:

- the day is no weekday: 12 % of workers work, as at a weekend, and
  in-commuters from outside likewise; schools, universities and day care are
  closed, and nobody does the school round;
- shopping is as on a Sunday, and people go out by day;
- public transport and ferries run their Sunday timetables
  ([TRANSIT.md](TRANSIT.md), "Timetables by time of day"), day visitors from
  the neighbours come as on a Sunday, and disaster casualties find nobody at
  the usual working-day places;
- the evening before has a Friday night's outings
  (`HolidayDay.NightDayOfWeek`);
- a **festival** holiday (`festival = true`) has a Saturday night's, and each
  adult is 25 % likelier to go out (`DayPlanner.FestivalOutingBonus`);
- the morning it begins, it is news on the timeline and the ticker
  (`ChronicleSystem`).

They follow from the ruleset and the date, so nothing about them is saved. A
save played on with this version takes the holidays from its next planned day.

Also on a holiday (issue #829): the opening hours of shops, firms and
services are a Sunday's (`OpeningHours.EffectiveDayOfWeek`), power and water
demand have the weekend's daily shape (`DemandModel.IsRestDay`), and a
line's or ferry's yearly running cost counts the days of each timetable as the
ruleset's holidays make them (`PublicHolidayCalendar.ServiceDaysPerYear`,
the average of 28 years, so Easter and the moving holidays are counted as
they come).

A holiday can also be:

- **moved off the weekend** (`substitute`): `"next_monday"` keeps a Saturday
  or Sunday holiday on the Monday after too (the United Kingdom);
  `"nearest_weekday"` a Saturday one on the Friday before and a Sunday one on
  the Monday after (the United States). The day itself stays a holiday, and
  two holidays moved to one Monday are not pushed to the Tuesday;
- **regional or municipal** (`region`): kept only when the ruleset's
  `holiday_regions` names that region or municipality, so one ruleset lists
  Alsace-Moselle's extra days or a town's own day and the city takes the ones it
  lies in. The city does not choose its region in the game yet;
- **lunar or lunisolar**: `islamic = "MM-DD"` follows the Islamic calendar
  (Eid al-Fitr is `"10-01"`, Eid al-Adha `"12-10"`, the Islamic New Year
  `"01-01"`), `chinese_new_year = days` follows the Chinese New Year (the
  Lantern Festival is `14`). The Islamic dates are those of the tabular
  calendar (`LunarCalendars.IslamicFromDays`), which can be a day or two off the
  day a country announces by sighting the moon, and an Islamic holiday falls
  eleven days earlier each year. The Chinese New Year is a table for 1900 to
  2100, computed from Meeus, "Astronomical Algorithms", with months by the
  traditional rules in China Standard Time; there is none outside those years.

Not yet: Hindu (Diwali and others), Hebrew, Buddhist and Orthodox Easter
holidays, and Chinese festivals other than those a fixed number of days from
the New Year (the Mid-Autumn Festival); a city choosing its own region or a
municipal day in the game; and no holiday brings parades or other events of
its own.

**School holidays.** Schools and universities close on weekends and in the
holidays of the ruleset's `school_calendar` (`SchoolCalendar.Current`, see
[RULESETS.md](RULESETS.md), "School calendar"): Portugal has Christmas,
Carnival, the fortnight around Easter and summer from late June to
mid-September; France its zone C holidays. Without one, the default closes
schools in July and August and over Christmas.

**Day care.** Infants (under 6) go to day care on weekdays unless the
calendar closes it (by default the first half of August, Christmas and New
Year's Day; day care stays open through the rest of the school holidays).
Whether a child goes is one lifelong draw against the share at its age:
about 30 % under one, 60 % at one and two and 90 % from three (as in
Portugal), and far fewer under three when an adult of the household is
retired or looking for work. Day care is a service (#292,
[design/SERVICES.md](design/SERVICES.md#education-day-care-primary-and-secondary-schools-292)):
an infant's place (`Person.School`, given with the household's other places
each month) is the day care centre serving the home, else the stand-in's
school place. Infants are always taken there; with nobody to take them they
stay home.

**Escorts.** Pupils under 10 (`DayPlanner.EscortAge`) and infants in day
care are taken by an adult of the household: the first adult at home that
morning (not going to work, not at university), else the first commuter
starting work between 8:00 and 10:00. The children ride along and make no
trips of their own; the adult makes `Escort` trips. An adult at home goes
round the schools (at most three different ones, earliest first) and back
home, and again in the afternoon in time for the last child to finish. A
commuter drops the children on the way to work (the commute leaves from the
school) and fetches them after the shift (after-school care meanwhile),
going home from the school. With no one to take them, pupils go alone. The
round is sampled whole at fast paces. Children who ride along are not in
the commute times that feed satisfaction.

**Who gets the car.** A trip's `CarAvailable` is set only when one of the
household's cars is free. The cars go first to the adults who go to work that
day, longest commute first (a household with one car and two commuters gives
it to the one going further); cars nobody took stay at home for school runs,
shopping and going out, and from 18:00 the commuters' cars are back for the
evening.

**The weather** (issue #339) keeps some people in: after planning,
`DayPlanSystem.KeepForWeather` drops shopping and leisure trips (and their
trips home) by the day's outlook, and mode choice puts people off walking and
cycling in rain, snow, heat and wind. Heat waves and hard frost raise the
day's deaths. Details in [SKY.md](SKY.md#weather-in-peoples-days-building-sites-and-the-economy-issue-339).

**Where trips go** (issue #297). Every trip goes to a real place where the
city has one, else to the household's stand-in place as before:
- Work: the firm's premises; school, university and day care (and the
  escort's stops): the building assigned to each child (`Person.School`, the
  school of their level serving the home, #292).
- Shopping, nights out and some evening outings: after the weather,
  `DayPlanSystem` sorts the day's new trips and `TripDestinations.Resolve`
  moves each to a firm of the economy (`TripVenues`, built that morning from
  `EconomySession.Current`) open when the person gets there and for half an
  hour more (travel time estimated from the distance): shopping to a shop
  (retail firm) with a consumer good in stock, within the economy's shopping
  distance (6 km); night outs (leaving from 22:00) to a bar or club (a
  service firm open past midnight or opening from 17:00), else a restaurant
  still open; half of the evening outings (18:00 to 21:00, a draw by person
  and day) to a restaurant, else a bar, within 8 km. Among those the nearest
  wins, less so the busier it already is that day (each visit, by the trip's
  weight, against a capacity from its floor area: 40 visits a day per
  100 m² for shops, 20 for restaurants, 30 for bars; a venue full for the
  day counts as 3 km further, and takes nobody past twice its capacity),
  with up to 400 m of spread by person so neighbours don't all use the same
  door. The trip home leaves from the same place. The trip's `To` is then
  `PlaceKind.Shops` or `Leisure` with the firm's id and premises' position.
  The venues are filed by 1 km squares and a pick looks ring by ring
  outwards from home, stopping once nothing further can beat the best so far
  (a score is at least the distance), so a day's 20 000 outings no longer
  each look at every venue (issue #556); the picks are exactly a full scan's
  (`TripVenuesTests.PicksBySquaresAreThePicksOfAFullScan`).
- Daytime outings, and the other evening outings: the park serving the
  home (#294).
- Viewpoints (issue #790, `Core/People/ViewpointVisits.cs`): one daytime
  outing from home in five (a draw by person and day, 06:00 to 18:00) goes
  instead to one of the city's viewpoints within reach (1.5 km in a straight
  line on foot, 8 km with a car) that has a street within 400 m, and the trip
  home leaves from there. No firm or service takes the visit. See
  [CAMERA.md](CAMERA.md), "Viewpoints".
Where no such firm is open and in reach (no shops yet, Sunday, the middle of
the night) the trip keeps the household's place, so a city without them
lives as before. Deterministic (candidates in firm order, trips in schedule
order); nothing new is saved: the picks are in the saved schedule.
`DayPlanSystem.Venues` holds the day's venues and visits planned to each.
The household then buys at the shop its trip went to (issue #303): the
economy reads the schedule's shopping trips each hour
(`HouseholdDirectory.GetShoppingTrips`, `IShoppingTrips`) and sells every
good that shop has in stock there, so sales, stock and revenue land on that
firm; other goods, and households with no trip to a firm today (none
planned, kept in, or not sampled at faster paces), use the economy's own
choice per good (`EconomyWorld.Shop`). See [ECONOMY.md](ECONOMY.md),
"Trade".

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
  trip's cruise for a space (version 3), and the trips on foot that arrived,
  which the statistics window charts by month (version 4, #590).
- **Cruising for a space** (#173). A car trip with no free bay near where it
  goes drives to the door and cruises from there: it looks again after every
  loop round the block, a little further each time, and after 6 loops or 15
  minutes is left at the roadside unlawfully. The cruise is part of the
  trip's time, and the cruising cars are on the road (see docs/design/TRAFFIC.md,
  "Cruising for a space"; `parking stats` shows the share and averages).

Still to come: trips that start at the building's door rather than its centre.

**Sampling.** At 1 day per hour every trip is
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

### People from outside (#212)

In-commuters, day visitors and fans from outside travel through the city as
trips of their own (`Core/People/OutsideVisitors.cs`,
`Simulation/People/OutsideVisitorSystem.cs`). Each new day, after
`DayPlanSystem` and `SportsEventSystem` and before trips are handed out:

- **Ways in** (`Gateway`): the economy's road links off the map edge that
  bring commuters in (one-way roads out of the map do not), and the stations
  and stops of train and coach lines that leave the map (#211, #185;
  `OutsideLinks`, the edge itself left out); and the economy's sea links of
  ports with passenger berths and air links of airports (#223,
  `GatewayKind.Sea` and `Air`, for hotel guests only).
- **In-commuters**: every worker the economy hired from outside
  (`EconomyWorld.InCommuterPlaces`: firm, shift start, the link they come in
  by) works today on the residents' odds (96 % on weekdays, 12 % at
  weekends). By road they drive in from their link, arriving before their
  shift and leaving 8 h 30 after it starts; by rail they get off at the
  station of a line leaving the map nearest their work and go on foot or by
  transit; with no way in at all they stay summed in the economy.
- **Day visitors**: the neighbouring municipalities' residents
  (`NeighbourSet`; 50 000 when none are known) make 3 visits a thousand a day
  Monday to Thursday, 5 on Friday, 8 on Saturday and 6 on Sunday, at most a
  quarter of what the economy's shops, restaurants and bars take a day. Three
  in four come in the day (to a shop or restaurant), the rest in the evening
  (restaurant or bar), to a venue open on arrival and an hour after, drawn by
  its size, for 1.5 to 4 hours. They come 70 % by road (any road link), 20 %
  by train, 10 % by coach (at the stop nearest the venue), shared out over the
  kinds the city has.
- **Fans from outside** of the day's sports events (`SportsEventRecord.Visitors`)
  come in the same ways to arrive 30 to 75 minutes before the start, and leave
  within half an hour of the end.
- **Hotel guests** (issue #307): the economy's parties from beyond the
  neighbours arriving at and leaving their hotels today
  (`EconomyWorld.HotelGuestMoves`, booked the day before; see
  [ECONOMY.md](ECONOMY.md) "Hotels and tourism"). A party travels together,
  one trip each way: on business arriving 15:00 to 21:00 and leaving 07:00
  to 09:30, on holiday arriving 11:00 to 18:00 and leaving 09:00 to 12:00;
  it comes as day visitors do, drawn once for the party so it leaves the way
  it came (a car parked at the hotel drives out). With a port or airport it
  may also come by ferry or cruise ship (7 shares) or plane (33 shares,
  against road 70, rail 20, coach 10), landing at the one nearest its hotel
  and going on without a car (#223). Person ids carry
  `OutsideVisitors.GuestBit` over the party's number (`GuestId`).
- **Hotel guests' days in town** (issue #308): every party in town between
  arriving and leaving goes out from its hotel to sights, lunch, the shops,
  the day's events and dinner and back, on foot, by transit or taxi (the
  car stays at the hotel); on business on weekdays and the evening they
  arrive, dinner only (`Tourism.PlanDays`, `TourismSystem.PlanDay`; see
  [ECONOMY.md](ECONOMY.md) "Tourists and attractions"). Guests at an event
  are among its fans from outside, who come in that many fewer.

Their trips are ordinary `TripRequest`s of household
`OutsideVisitors.HouseholdId` (0; real households start at 1) and person ids
tagged with `OutsideVisitors.PersonTag`, from an `Outside` place at the
gateway to the place in town and back (`Home` purpose). Mode choice, the
taxi fleet, public transport, traffic and the stand-in carry them as
residents' trips and they count in the day's travel statistics; they have no
household, so no commute average or satisfaction. Visitors by road have a car
(`CarAvailable`): `HouseholdTraffic` brings it in at the edge, parks it in
town like a resident's, and on the way back drives it out to the road at the
edge, where it is gone (no bay is looked for). Sampled at faster paces like
every trip (by person and day). The trips are saved with the day's schedule;
nothing else is (the day's summary, `OutsideVisitorSystem.Today`, is not).
Draws are SplitMix64 keyed by seed, day and person over whole-number inputs in
a fixed order, so replays plan the same trips.

Not yet: rail commuters appear at the station rather than riding the train in
(the trains carry their summed outside riders, `OutsideLinks`, besides);
the summed in-commuters of the economy's labour
market are not checked against how long the trip in takes.

## Homes, jobs and services (for zoning, economy and services)

The people model asks for homes, jobs and services through interfaces in
`Core/People/Markets.cs`, set on `CityMarkets`:

| Interface | Owner | Stand-in |
| --- | --- | --- |
| `IHousingMarket` | Zoning and buildings: vacant homes, moving in and out, rent | `ZonedHousingMarket` over the zoned buildings; `StubHousingMarket` (flats on a grid, added with `people stub`) only as its fallback |
| `IJobMarket` | Firms (the economy) | `StubJobMarket`: jobs by skill at 2025 Portuguese wages, added with `people stub` |
| `ICityLife` | Services and environment: quality of life, healthcare, schools, shops, leisure, places of worship | `ServiceCityLife` over the city's service buildings (installed by `ServiceMonthSystem`, see [design/SERVICES.md](design/SERVICES.md)), with `StubCityLife` (an ordinary town) answering wherever no service does |
| `IShelters` | Services: shelter beds for the homeless (#268) | `StubShelters`: a city-wide count of beds, none until `people shelter` adds some |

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
  not one being demolished, not one abandoned (issue #269; its households
  are evicted as from a demolition). A home's quality follows its
  building's condition, and households weigh worn and derelict buildings as
  if further away (see [LAND.md](design/LAND.md), "Ageing, renovation,
  dereliction and abandonment"). All the homes of a building share one home
  number, `HomeIds.ForBuilding` of its persistent id (from 2^30 up; stand-in
  flats stay below), one position (the footprint centre at ground level),
  one size and one rent. Bedrooms come from the housing floor area per home,
  about 40 m² a bedroom (1 to 4); rent is the stand-in's for that many
  bedrooms (350 € plus 200 € a bedroom), scaled by the plot's land value,
  the building's condition and the housing rent index, which follows the
  vacancy month by month (issue #273; [LAND.md](design/LAND.md), "Rents and
  prices").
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
  the household stays homeless in the city (see "Homelessness") until it
  finds a home or gives up and leaves.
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
  shops, leisure and schools near the new home; jobs are kept. A move for a
  cheaper home, a departure while paying more than the household can afford
  and a lost home are kept for a year for the displacement map mode
  (`DisplacementLog`, saved as `people.displacement`; see
  [LAND.md](design/LAND.md), "Rent and affordability map modes").

### Homelessness

Issue #268; rules in `Core/People/Homelessness.cs`, applied by
`HouseholdMonthSystem`. A household without a home stays in the city as
homeless instead of soon leaving (before, a quarter left every month):

- **Shelters.** At each month's end, in household id order, homeless
  households get a shelter bed for each member while the city's beds last
  (`CityMarkets.Shelters`, an `IShelters`); a household is never split, so a
  smaller one after a big one may still get beds. Until services build
  shelters the stand-in is a city-wide count of beds (`StubShelters`, none to
  begin with, added with `people shelter <beds>` and saved with the
  households).
- **Effects.** Sleeping rough: satisfaction 5, health drifting 15 points
  lower than normal for the age, and 3 % more chance a month that a worker
  loses the job. In a shelter: satisfaction 20 and health 5 points lower.
  Homeless households pay no rent, have no cars in use and make no trips.
- **Staying or leaving.** On notice after an eviction nobody leaves. After
  that 10 % of rough sleepers leave a month, 3 % once they have been homeless
  for six months (the long-term homeless the city keeps), and 2 % of the
  sheltered (scaled by the neighbours, issue #271).
- **Looking for a home.** Every month, before newcomers (as above). Moving in
  ends homelessness: the months homeless (`Household.HomelessMonths`, up to
  255) go back to 0 and the shelter bed is given up.

The household inspector and `people household <id>` say whether the
household sleeps rough or in a shelter and for how long; the `people`
summary counts homeless households and shelter beds.

### Social housing

Issue #267; rules in `Core/People/SocialHousing.cs` (`SocialHousingRules`),
the stock in `Simulation/People/SocialHousingStock.cs`, letting in
`ZonedHousingMarket`. The municipality takes finished residential buildings
into its **social housing stock** (`housing social`, `TakeIntoSocialHousingCommand`):

- **Who runs it.** The ruleset's `services.social_housing`: the player takes
  buildings in when it is the municipality's or shared (Portugal: `shared`,
  with IHRU funding; France: `shared`), a state service only in god mode,
  never an intermunicipal or private one. The municipality pays its
  `municipal_cost_share` (shared: half by default) of the price and upkeep;
  the state pays the rest.
- **Price and upkeep.** Buying and refitting: 1 500 a m² of the building's
  homes; upkeep 60 a home a month (the budget's `social_housing` line, in
  services and administration). The price is paid as
  `construction:social_housing`; the whole price is reported with the
  project tag `social_housing` (so the `social_housing` grants can be met)
  and politics hears `ReportBuilt("social_housing")` (promises).
- **Eligibility.** Households already living in the city (homeless ones
  rehousing, households moving, people leaving home) whose monthly income is
  at most 1.5 minimum wages for one person plus 0.5 for each further member
  (the economy's `minimum_wage_month`; 870 without an economy). Eligible
  households are offered a vacant social home before any other, the
  smallest that fits, near work. Newcomers from outside are never let one,
  and vacant social homes do not count as vacant homes for migration.
- **Rents and tenancies.** A tenant pays 20 % of last month's income (like
  Portugal's renda apoiada), at least 10, at most the home's market rent;
  the rents are the municipality's income (`social_housing:rents`). The
  tenancy is the household's home: a tenant who later earns more stays and
  pays up to the market rent. Sitting tenants of a building taken in stay.
  `housing release` gives a building back to the market (nothing is repaid);
  its tenants pay market rents from the next month.
- **Saved** as the stock's home numbers (`people.social-housing`); the
  building inspector says when a building is social housing.

Not yet: building new social housing (a municipal zone or service
building) rather than taking existing buildings in, waiting lists with
priorities, the ceiling, rent share and prices from the ruleset (they are
`SocialHousingRules` defaults), keeping redevelopment off social housing,
and politics deciding the purchase.

### With the economy

The economy reaches households through `IHouseholdDirectory`
(`Core/Economy/Seams.cs`). While an economy runs (`EconomySession.Current`),
`PeopleCalendarSystem` sets `EconomySession.Services.Households` to the
people model's `HouseholdDirectory` (`PeopleEconomy.Connect`) and replaces
the job market with `EconomyJobs`: people stop hiring themselves
and wait for `SetEmployment`. When someone leaves a job (retires, dies,
moves away, loses the job), `IHouseholdDirectory.TakeLeavers` lists them once so the economy
can free the place.

### With politics

Politics reads the households as its electorate through `IVoterDirectory`
(`Core/Politics/Seams.cs`, issue #314): `PoliticsSystem` sets
`PoliticsSession.Services.Voters` to `PeopleVoters`
(`Simulation/People/PeopleVoters.cs`), which lists every household in id
order with its members of voting age (18), their age, education, religion
and work, its income, housing costs, commute and tenure, and what the city
does at its home (services, air and water, noise, crime, local taxes and
fees). Opinions are kept by `Household.Id`. See [POLITICS.md](POLITICS.md),
"The electorate is the city's households".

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
| `Core/People/TripDestinations.cs`, `Core/Economy/TripVenues.cs` | Shopping and going out to real, open shops, restaurants and bars (#297); households buy at the shop their trip goes to (#303) |
| `Core/People/OutsideVisitors.cs`, `Core/Economy/InCommuterPlaces.cs`, `Simulation/People/OutsideVisitorSystem.cs` | In-commuters, day visitors and fans from outside travelling in town (#212) |
| `Core/Transport/CarOwnership.cs` | Cars a household wants, the monthly buy/sell/replace rule, electric shares by year |
| `Core/People/Census.cs` | `CensusProfile` (a census table), `CensusCatalog` (shipped INE figures), `CensusHouseholds` (how many and who, for a starting population) |
| `Commands/CensusCommands.cs` | `SettleCensusCommand`: a real place's starting population |
| `Core/People/Markets.cs` | Housing, job and city-life interfaces and stand-ins, `HomeIds` |
| `Simulation/People/ZonedHousingMarket.cs` | `ZonedHousingMarket` (homes in zoned buildings) and `HousingMarketSystem` |
| `Core/People/PopulationStats.cs` | Statistics components |
| `Simulation/People/` | The systems, `HouseholdOps`, `HouseholdDirectory`, `HouseholdSaveSection`, `HouseholdTraffic` (trips in traffic) and its save section |
| `Core/People/HomeMoving.cs`, `Core/People/Homelessness.cs` | Moving within the city and eviction (#266); homelessness and shelters (#268) |
| `Commands/PeopleCommands.cs` | `AddStubHomesAndJobsCommand` (also stand-in shelter beds), `SettleHouseholdsCommand` |
| `UI/Hud/PeoplePanel.cs`, `UI/Console/PeopleConsole.cs` | Panel and console command |

## Not yet

- Parking the household's cars in bays: the parking model has kerb bays and
  car parks but no home bays (drives, garages, residents' street parking), and
  household car trips drive door to door without parking (#172). Owned cars stand at home as
  counts (`HouseholdOps.CarsAtHomes`, by home); the owned electric cars are not
  yet the `EvFleet`'s cars (traffic still draws those by `ev_share`).
- Car bills (#575): which of a household's cars drove a trip is not
  tracked (the fleet's mix shares the kilometres); charging has no seller in
  the base game; insurance and road tax do not reach the municipality.

- Census employment and income: a starting population's work follows age
  and education as for newcomers, not the census's employment rate; ages
  match the census's bands only roughly (children a little under, the old a
  little over, as drawn for Portugal); a map covering several municipalities
  uses the governed one's figures everywhere; no shipped figures outside
  Portugal (a `census.csv` brings them).
- Rents differ by land value, condition and demand (issue #273), but one
  index for the whole city, so moving for a cheaper home mostly downsizes or
  moves to cheaper land. Moving for
  a better neighbourhood (quality of life at the home), and moving costs.
- Evictions and moves within the city are not in the population statistics
  yet (only `HouseholdMonthSystem.LastMonth`).
- Shelters as service buildings (#268): the services framework has no
  shelter type yet, so beds are the stand-in's city-wide count; a shelter
  service would set `CityMarkets.Shelters` from its buildings' capacity, and
  then could give beds near where households were. Sheltered and rough
  sleeping counts are not in `PopulationStats` (only `Homeless`), and the
  advisors do not yet ask for shelters. Other help (soup kitchens, outreach,
  benefits for the homeless) are not modelled. Rough sleepers do add to
  crime around their last home (#287, docs/design/LAYERS.md "Crime").
- Escorts are within the household only (no grandparents from elsewhere,
  no school buses, no carpools between households); day care has places only where the city builds day care centres (#292). What public holidays do not
  change yet is listed under "Public holidays" above.
