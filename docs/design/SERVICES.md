# Public services

How schools, clinics, police stations, parks and every other public
service plug into the city (issue #279). The framework is generic: each
service is **data**, a service type, and nothing in the framework knows
about health or education as such. The individual services (garbage,
police, fire, health, education, parks, post, deathcare...) are later
issues that add types, and where they need it, their own systems on top.

Code: `Core/Services` (pure, linked into the .NET tests),
`Simulation/Services` (ECS, saves, the monthly system, `ICityLife`),
`Commands/ServiceCommands.cs`, `Scripting/ServiceContent.cs`. Tests:
`Tests/EditMode/ServiceFrameworkTests.cs`.

## The pieces

| Piece | Where | What |
| --- | --- | --- |
| Service category | `ServiceCategory` | A family (health, education, police). A home is served by at most one building per category. Upkeep is booked per category |
| Service type | `ServiceType` | One kind of building, as data: category, assets, demand, capacity, staff, upkeep, build cost, range, effects |
| Registry | `ServiceRegistry.Current` | Every category and type of the running game, filled from the packages when a game starts |
| Service building | `ServiceBuilding` (ECS) | One building in the city: type, asset, position, open or closed, staffing, load. Persistent id, saved |
| Coverage | `ServiceCoverageMap` | Who is served by what, assigned monthly; the effects at any place |
| Reach | `IServiceReach` | How far a building reaches: by travel time over the networks (`TravelTimeReach`, #280), straight line where there are none |
| City life | `ServiceCityLife : ICityLife` | What the people simulation reads: quality of life, healthcare, school, leisure, worship |
| Monthly system | `ServiceMonthSystem` | Installs the city life, books upkeep, staffs the buildings and assigns coverage each month |
| Vehicles | `ServiceVehicles`, `ServiceDispatcher`, `ServiceDispatchSystem` | A type's vehicles; calls answered by the nearest free one, driven through traffic (#281, below) |

## A service type

Packages declare types in Lua files listed in their manifest
(`services = ["services/health.lua"]`, see MODDING.md), read in load order
by `ServiceContent` into a fresh registry; a later package replaces a type
or category with the same id. The format (`ServiceContentReader`):

```lua
return {
  categories = {
    { id = "health", name = "Healthcare", icon = "heart-pulse" },
  },
  services = {
    { id = "health.clinic", name = "Health centre", category = "health",
      assets = { "core.europe-services/health-centre" },  -- placed, these assets are this service
      demand = "residents",            -- residents, households, pupils, primary_pupils, secondary_pupils, infants or students; city-wide: cases, inmates, mail, graves, cremations, waste, evacuees
      capacity = 8000, staff = 25,     -- served at once; workers at full capacity
      upkeep = 60000, build_cost = 1500000,   -- money a month; once
      range = 1500,                    -- metres
      travel = "drive", minutes = 6,   -- optional: walk or drive; catchment (else from range)
      effects = { healthcare = 70, quality = 5 } },  -- 0 to 100 points each
  },
}
```

- **Demand** says what capacity counts and who is a client: a school
  (`pupils`) serves only homes with pupils, a clinic (`residents`) everyone.
  Schools by level (#292, below): `primary_pupils` (6 to 14),
  `secondary_pupils` (15 to 17) and `infants` (those who go to day care).
- **Effects** are named points, 0 to 100, at full staff and close by. The
  framework reads `quality`, `healthcare`, `school`, `university`,
  `leisure` and `worship` (`ServiceEffects`); any other name (`safety`,
  `fire`, `waste`, `post`...) is kept and can be read by the service that
  needs it (`ServiceCoverageMap.Score`, `ServiceCityLife.Score`).
- **Attraction** (issue #308, optional): `attraction = { kind = "museum",
  points = 60, capacity = 1500, hours = { open = 10, close = 18, days =
  "tue-sun" }, ticket = 8, stay = 120 }` makes its open, staffed buildings
  a sight hotel guests spend their days at, and their points bring more
  leisure guests to the hotels (see docs/ECONOMY.md "Tourists and
  attractions").
- C# mods may also call `ServiceRegistry.Current.Register(...)` after the
  packages are loaded and before the city opens.

The individual services ship their types in the asset package that has
their buildings: parks in `core.europe-parks` (below, issue #294), day care
and schools in `core.europe-services` (below, issue #292); the others
(`core.europe-services`, `-waste`) as their issues land.

## Service buildings

`ServiceBuilding` entities, one per building, with a never-reused `Id`
(households refer to it: a pupil's school is `PlaceRef(School, id, ...)`)
and a persistent id. Only commands change them:

| Command | Permission | Does |
| --- | --- | --- |
| `PlaceServiceBuildingCommand(service, position, yaw)` | `services.build` | Puts one up; `service` is a type id or an asset's full id. Pays the build cost (not in the scenario editor) and reports the project with the tags `services` and the category id, for grants |
| `SetServiceBuildingOpenCommand(id, open)` | `services.level` | Opens or closes it. Closed: serves nobody, costs nothing |
| `RemoveServiceBuildingCommand(id)` | `services.build` | Pulls it down |
| `SetServiceLevelCommand(category, levelBp)` | `services.level` | Sets a category's service level (below) |

A service the ruleset gives the state (or a private concession) needs
`state.services` instead, held only in god mode, and the commands refuse
it outside god mode even without governance (issue #282; `ServiceOwnership`,
docs/GOVERNANCE.md). A category takes the owner of the ruleset's
`services` entry with its id, so name categories after those entries
(`police`, `fire`, `health`, `garbage`, `parks`, `deathcare`, `post`,
`courts`, `prisons`...).

`ServiceBuildingRegistry.Version` changes with every one of these. The
placement tool (#278, below) issues `PlaceServiceBuildingCommand`; the
building's model is the asset (`AssetKey`), drawn by
`ServiceBuildingPresenter`.

## Placing them: the services menu (#278)

The toolbar's **Public services** button (`UI/Hud/ServicesHud.cs`) opens
a menu: *place* and *pull down*, then one row per category (in registry
order) listing its types, each with its building's pictogram (else its
category's) and its build cost beside it, then the heading and *face the
nearest road*. A type is offered only while its category's feature
(`service.<category>`) is unlocked in a scenario.

The tool (`Presentation/Tools/ServiceTool.cs`, pure maths in
`ServicePlacement.cs`) puts up the type's first asset the catalog has and
the calendar offers today (a type with no asset at all gets a plain box
of 20 m). While placing:

- the model is drawn where it will stand, on the lowest ground under its
  footprint; the footprint and its entrance (the middle of the front) are
  outlined green where it may go and red where it may not, and the hint
  says why;
- its reach is drawn on the ground: with coverage by travel time (#280,
  any reach that is an `IServiceReachArea`) the area it reaches over the
  networks, as a ring for the walk round it and a ring round every network
  node it reaches (as wide as the walk left there), asked again when the
  cursor has moved 10 m; with the straight-line reach, or where there is
  no network for the type yet, two rings: the edge of its range and, inside,
  where it serves at full strength (half the range);
- **who it would reach** (#677, `Core/Services/CoveragePreview.cs`): the
  hint counts the households in its reach that have clients for it (and the
  pupils, students, infants or residents among them, beside its capacity)
  and how many of them are **new**, reached by no open building of the
  category that takes the same clients; those homes are dotted yellow on
  the ground (at most 1500 dots; the counts are of all of them). It also
  says how many households another building reaches but had no place for at
  the last monthly assignment. A service whose clients are not homes
  (courts, cemeteries, waste sites...) says it serves the whole city. It is
  reach as the simulation measures it, not a forecast of who gets a place.
  Asked again with the area; the homes are read again every 5 s;
- it turns to face the nearest road; R turns it by hand 15° (Shift+R 1°),
  O faces the road again; Esc or a right click leaves the tool;
- the hint gives the build cost, the upkeep a month and the range.

The site check (`ServiceTool.Check`), in order: who runs it
(`ServiceOwnership`, as the command), the scenario's lock, an asset the
calendar offers, the footprint inside the map, protected areas (as the
command), no water under it, a slope of at most 20 % (as steep as shops
build on, `SlopedSite`), nothing standing there (another service
building, a road or track, a zoned building's plot, a utility facility, a
stop or depot, a placed landmark; props and trees do not count), the
entrance within 40 m of a road (`TransportEditor.EntranceReach`, as car
parks and depots), and the money. The scenario editor skips who runs it,
the calendar, protected areas, the road and the money, as the command
skips the cost. The command itself checks only the service, who runs it,
the map, protected areas and the money, so scripts and the console may
place anywhere.

Click a service building with no tool in hand to **inspect** it
(`UI/Inspect/ServiceBuildingInspector.cs`, texts in `ServiceFacts.cs`):
its service and category, open or closed with a button to change it,
clients taken at the month's assignment out of its room (capacity times
staffing), staff at work, upkeep, reach, its effects, and a button to
pull it down.

Not yet: dragging a row of buildings, snapping to a road's edge (the
building faces the road but is not moved onto it), the reach drawn as one
shape rather than overlapping rings, a forecast of who would get its
places (the preview counts reach, not the capacity-limited assignment),
and an upgrade or relocate action.

## Staff and upkeep

- **Upkeep**: every open building costs its type's upkeep each month. The
  sum per category is the budget's recurring cost `services.<category>`
  (`ServiceUpkeep.MonthlyByCategory`, booked by `ServiceMonthSystem`
  whenever the buildings, the registry or the economy change), which
  `Departments.ForCost` gives to the **services and administration**
  department. Budget shares and overruns follow its `OverrunRule`. The
  city books only its share (`ServiceOwnership.CityCost`, from the
  ruleset's `services` entry: its `municipal_cost_share`, by default all
  for the municipality's, half for shared and intermunicipal, nothing for
  the state's and private ones, all with a `municipal_option`). So a
  state-run category costs the city nothing, in god mode too, and the
  same share applies to a new building's build cost.
- **Staff** (issue #299): a building's staff are real jobs, filled from
  the economy's labour market. Its **posts** are its type's staff times its
  service level (the services department's `MunicipalBudget.ServiceLevelBp("services")`
  times its category's), split by skill level by the type's
  `staff_skills` (basic, skilled, professional, expert; default 0.2, 0.4,
  0.3, 0.1; `ServiceStaffing.Posts`). `ServiceMonthSystem.PostStaff` hands
  them to `EconomyWorld.SetPublicPosts` whenever the buildings, the registry
  or the level change (a closed or pulled-down building has none, and its
  staff are let go); each morning the economy fills them before the firms'
  vacancies, from residents of that skill (or one above) within the commute
  (issue #179), else in-commuters (docs/ECONOMY.md, "Labour"). Each month a
  building's `Staffed` is the people working there and its `StaffingBp`
  that over its type's staff, at most its level
  (`ServiceStaffing.StaffingBp`): a building that could not hire runs
  short, and staffing scales both its capacity and its effects. Without a
  running economy (tests, tools) it is staffed at its level as before. The
  department overspends rather than cuts today; a ruleset or a later issue
  that gives it `CutService` makes budget cuts bite at once.
- **Wages on the budget**: with the labour market, a category's monthly
  cost `services.<category>` is its buildings' running costs apart from
  wages (the upkeep less its `staff_share`, default 0.7;
  `ServiceStaffing.RunningCostCents`) at the service level, plus the wages
  of the staff actually employed (`PublicStaff.MonthlyWagesCents`), booked
  again whenever staff are hired, leave or get a rise. Understaffed
  buildings cost less; the city's share (`ServiceOwnership.CityCost`)
  applies to the whole. The workers are paid their wage, net of income
  tax, by the economy at the month's end.
- **Service level per category** (issue #282): `SetServiceLevelCommand`
  sets the share of a category's staff the city pays for, 0 to 100 %
  (`ServiceLevels`, full by default, saved in `services.levels`). The
  category's upkeep is booked at that share at once, and its buildings'
  staffing is the department's level times the category's, at once and
  every month after. 0 % keeps the buildings standing but serving nobody.
  No panel sets it yet (the budget panel's services rows are the natural
  place).
- **Not yet**: the base game's services declare no `staff_skills` of
  their own yet (all use the default mix); a new building is counted fully
  staffed until the first month's staffing; the inspector shows the
  staff at work but not their wages or the posts left open.

## Coverage

At the start of each month, before households take stock,
`ServiceCoverageMap.Assign` shares capacity out:

1. **Sites**: every household's home position (homeless excluded); the
   households at one spot (a residential building) form one site, keyed to
   the decimetre, with their residents, households, pupils and students.
2. **Category by category** (registry order), each site lists the open
   buildings in reach for which it has clients, nearest first (ties by
   building id). Sites are served nearest first (ties by key); each takes
   the first building with room for **all** its clients of that demand.
   Room is capacity times staffing.
3. The result: for each site, the building serving it per category (0 for
   none), and each building's `Load`.

The effect at a place is the sum, over the buildings serving it, of the
effect's points times the reach's strength there times the building's
staffing, at most 100. A place that was not a home at the last assignment
(a building finished mid-month, an inspector query) gets an estimate: per
category, the nearest open building in reach, without capacity. A
building removed or closed mid-month stops serving at once; a new one
takes clients from the next month.

The assignment is deterministic (fixed orders, integer arithmetic for
loads and scores) and saved, so a loaded game goes on with the month's
assignment and gets the same answers.

### Reach: travel time over the networks (#280)

`IServiceReach.TryReach(type, building, x, z, out strengthBp, out order)`
is the one place distance is decided. `StraightLineReach`: within the
type's range, full strength to half the range, fading to half at the edge;
ordered by distance.

The game uses `TravelTimeReach` (`Core/Services/TravelTimes.cs`), set in
`ServiceBuildings.Reach` by `ServiceReachSystem` when the world is made:

- **Networks**: #117's travel graphs (`Core/Accessibility`, built by
  `AccessGraphBuilder` from the traffic network): walking along pavements
  and shoulders both ways at 1.3 m/s, driving along driving lanes at their
  speed limits, a few seconds per junction; free flow, no turn bans.
  `ServiceReachSystem` (before `ServiceMonthSystem`) rebuilds them whenever
  traffic takes up a new lane network (a road change) and drops the
  catchments it keeps at the start of each month.
- **Mode and budget**: a type's `travel` (`walk` or `drive`; by default
  pupils walk to school and everything else drives) and its catchment in
  `minutes`; without `minutes`, the time to cover its `range` along the
  streets (times 1.3) on foot or at 8 m/s by car
  (`ServiceType.TravelBudgetSeconds`).
- **Time to a place**: from the building, a walk (1 s per straight metre,
  the detour included) to up to four network nodes within 100 m, one
  bounded Dijkstra search (`TravelSearch`, to the budget, kept per
  building), then a walk from the nodes near the place; walking straight
  across the ground also counts, so next door is always served. Times run
  from the building out.
- **Strength**: full to half the budget, fading to half at its end; order
  is the time in whole milliseconds (deterministic, the same graph gives
  the same times).
- **No network** for the type's mode (no roads yet, test worlds): the
  straight line, as before.

Nothing new is saved: the graphs come from the roads, so a loaded game
gets the same times; the month's assignment is saved as before.

### The coverage map mode

"Service coverage" in the overlay menu (`UI/Hud/ServiceCoverageOverlay.cs`)
shows one category at a time; the legend's last row moves on to the next.
`ServiceCoverageLayer.Paint` fills the derived number layer
`service-coverage` (32 m cells, 0 to 100): per cell, the best over the
category's open buildings of reach strength times staffing, asked only
where a building can reach (`IServiceReachArea`: its walking disc and a
disc round every node it reaches). It shows catchments before capacity: a
full school's area still shows. The note gives the share of households
with a place at a building of the category. Redrawn when the buildings,
staffing, roads or category change, at most once a second.

## Effects on households

`ServiceCityLife` is `CityMarkets.Life` while a city runs. Where the city
has no building with an effect, or none serves the home, the stand-in
(`StubCityLife`, an ordinary town) answers, so a city without services
lives exactly as before:

| `ICityLife` | From services | Used by |
| --- | --- | --- |
| `QualityOfLife` | Stand-in baseline (50) + 40 % of the `quality` points + 10 % of the `leisure` points (`LeisureEffects.QualityBonus`); less the uncollected deceased near it (#291, "Deathcare") | Satisfaction (`HouseholdRules.Satisfaction`), migration, the building inspector |
| `HealthcareAccess` | The `healthcare` points, never below the stand-in's 60 (the region's health service), + 15 % of the `leisure` points for an active life (`LeisureEffects.HealthBonus`) | Health over the years (`HouseholdMonthSystem.Health`) |
| `School(home, university)` | The building with the `school` (`university`) effect serving the home; by level with `ISchoolPlaces.SchoolFor` (below) | Infants' day care, pupils' and students' trips, school quality |
| `Leisure` | The building with the `leisure` effect serving the home | Leisure trips |
| `ReligiousServiceNear` | A `worship` building in reach, or the stand-in's (true) | Satisfaction of religious people |
| `Shops` | Not a public service: the stand-in's | Shopping trips |

The floors (healthcare 60, worship everywhere) are the stand-in standing
for what neighbouring towns provide; health (#289, below) keeps the floor:
a city without clinics uses the region's. An overcrowded hospital takes
points off `HealthcareAccess` (below).

## Parks and leisure areas (#294)

The first service built on the framework: `core.europe-parks` lists
`services = ["services/parks.lua"]` (written by hand; the generator
`Tools/assets/europe_parks.py` writes the manifest line and the models).
One category, `parks` ("Parks and leisure"), and four types, each an area
with a capacity (residents served at once), all walked to:

| Type | Model | Capacity | Range | Effects (leisure / quality / green-space %) | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- |
| `parks.playground` Playground | `playground` (20 x 15 m) | 800 | 400 m | 30 / 4 / 30 | 600 | 60 000 |
| `parks.small` Small park | `pocket-park` (30 x 30 m) | 1 500 | 500 m | 40 / 6 / 85 | 900 | 120 000 |
| `parks.plaza` Town square | `town-square` (40 x 30 m) | 3 000 | 600 m | 35 / 10 / 8 | 2 500 | 600 000 |
| `parks.large` Town park | `town-park` (120 x 90 m) | 12 000 | 1 500 m | 70 / 15 / 85 | 9 000 | 2 500 000 |

What a park does for the homes it serves:

- **Leisure trips** go to it (`ServiceCityLife.Leisure`, as for any
  `leisure` building), instead of the stand-in's place.
- **Satisfaction**: its `quality` points (40 %) and 10 % of its `leisure`
  points add to quality of life.
- **Health**: 15 % of its `leisure` points add to healthcare access, and so
  to the health people tend towards (an active life outdoors).
- **Land value**: its quality and leisure points pull land values up around
  it (`LandValueSession`, issue #109).
- **Green space**: `green-space` is not a points effect on homes but the
  per cent of the park's own grounds (its model's footprint) that is
  vegetated. `GreenCoverSession` stamps every service building's footprint
  into the map's `green-space` number layer (issue #115) by that share
  (`GreenCover.ServiceSource`; a type without it counts as its asset would
  placed as a prop), rebuilt whenever a service building is put up or pulled
  down or the types change. So the heat island, wellbeing and anything else
  reading the layer see parks.

As every category serves a home from one building, a home is served by the
nearest park with room, of whatever size; a home next to a playground and
in reach of a town park gets the playground. Not yet: separate catchments
for children's playgrounds (an `infants` or `pupils` demand would make a
playground serve only families with children, but then those families
would not be served by a park as well); the park trees drawn into the
models count as green space, not as tree cover; parks hire no gardeners
from the job market (as for every service); people do not choose between
several parks in reach, nor crowd one beyond its capacity.

## Education: day care, primary and secondary schools (#292)

`core.europe-services` lists `services = ["services/education.lua"]`
(written by hand; `Tools/assets/europe_services.py` writes the manifest
line). Each level is a **category of its own**, so a home has one building
of each, and each type's demand counts only its own children:

| Type | Category | Model | Demand | Places | Staff | Range | Effects (school / quality) | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `education.daycare` Day care centre | `education.daycare` | `core.europe-city/kindergarten` | `infants` | 80 | 14 | 800 m | 60 / 2 | 28 000 | 1 200 000 |
| `education.primary` Primary school | `education.primary` | `core.europe-city/primary-school` | `primary_pupils` | 300 | 30 | 1 000 m | 75 / 3 | 70 000 | 4 500 000 |
| `education.secondary` Secondary school | `education.secondary` | `core.europe-services/secondary-school` | `secondary_pupils` | 900 | 90 | 2 000 m | 75 / 3 | 200 000 | 14 000 000 |

All are walked to (`ServiceTravel.Auto` walks for every pupil and infant
demand). The pure rules are `Core/Services/Schooling.cs`:

- **Levels by age** (`Schooling.LevelOf`): infants are `DayCare`, pupils
  of 6 to 14 `Primary` (basic education, to `Demography.BasicSchoolEndAge`),
  pupils of 15 to 17 `Secondary`, students `University`. Coverage sites
  count `PrimaryPupils`, `SecondaryPupils` and the `Infants` who go to day
  care (the lifelong draw `DayPlanner.InDayCare`), besides all `Pupils`.
- **Places** (`ServiceCityLife.SchoolFor`, through the optional interface
  `ISchoolPlaces` beside `ICityLife`): each month
  `HouseholdOps.UsePlaces` gives every child the building serving the home,
  in any category, whose demand takes their level (`Schooling.Serves`:
  `pupils` takes both pupil levels, so a combined school still works) and
  which has the `school` effect (`university` for students). With none (no
  school of that level in reach, or all full: a building is never filled
  past its places) the child goes to the stand-in's place, the neighbouring
  towns' schools, with longer trips. An infant without day care goes to the
  stand-in's school place, as before #292.
- **Quality** (`Schooling.PlaceQuality`): a city school's `school` points
  times its staffing (a budget cut that leaves it short of staff teaches
  worse); a place elsewhere counts `Schooling.StandInQuality` (50).
  Distance does not change the teaching, only the trip.
- **Outcomes**: every month a pupil counts their place's quality into a
  running mean (`Person.SchoolMonths`, `Person.SchoolQuality`, over about
  two years, restarted when basic school ends and when secondary does).
  At 15 the chance of finishing basic education is
  `Schooling.BasicChancePercent` (91 % at quality 0, 97 % at the stand-in's
  50, as before, 99 % at most); at 18 the chance of finishing secondary is
  `Schooling.SecondaryChancePercent` (65 %, 85 %, at most 97 %). So a city
  without schools, or whose children all study elsewhere, educates exactly
  as before; good, fully staffed schools raise attainment (and so skills,
  `Demography.SkillFor`, and who goes to university); understaffed ones
  lower it. The budget books each level's upkeep as its own line
  (`services.education.primary`...).

Not yet: overcrowding beyond the places (a full school turns the further
homes away whole, as every service does, rather than taking them at a
lower quality); day care has no outcome of its own. (The placement
command reports a new primary or secondary school to politics, keeping the
promise "Build a school", and a park the promise "Add a park"; issue #316,
`PromiseTags.ForService`.)

## Higher education: universities and polytechnics (#293)

`core.europe-services` also lists `services/higher-education.lua`. One
category, `education.higher` ("Higher education"), so a home's students
have one place; both types take the `students` demand (people whose
activity is `Student`, 18 to 21) and have the `university` effect:

| Type | Model | Places | Staff | Range | Effects (university / quality) | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `education.university` University faculty | `core.europe-services/university-faculty` | 2 500 | 320 | 8 000 m | 85 / 4 | 450 000 | 60 000 000 |
| `education.polytechnic` Polytechnic institute | `core.europe-services/campus-research-block` | 1 200 | 240 | 6 000 m | 75 / 3 | 260 000 | 35 000 000 |

Students drive or take transit (`ServiceTravel.Auto`), so the range is
long. The amounts are the city's share: in Portugal the state pays most of
a public university's running costs. The pure rules are
`Core/Services/HigherEducation.cs`:

- **Students from the city** are coverage clients like any other: the
  nearest building with room for all the students of a home, else the next
  (`ServiceCoverageMap.Assign`). `HouseholdOps.UsePlaces` gives each student
  that building (`ISchoolPlaces.SchoolFor` with `SchoolLevel.University`),
  or the stand-in's university elsewhere when the city has none or all are
  full.
- **Study quality**: every month a student counts their place's quality
  (`university` points times staffing; 50 elsewhere) into the same running
  mean as pupils (`Person.SchoolMonths`, `Person.SchoolQuality`, restarted
  at 18 when secondary school ends and again at the degree).
- **Graduates**: at 22 (`Demography.DegreeAge`) the chance of a degree is
  `HigherEducation.DegreeChancePercent` (60 % at quality 0, 80 % at the
  stand-in's 50, as before #293, 95 % at most). A degree makes a
  professional, later an expert (`Demography.SkillFor`), and the economy's
  labour market hires by skill (`EconomyWorld`: local people of the skill,
  else commuters), so a good, fully staffed university raises the
  education of the city's workforce and fills its professional jobs from
  its own residents. A city without one graduates exactly as before.
- **Students from outside** (`HigherEducation.OutsideStudents`): the room
  the city's own students leave (capacity times staffing, less the load) is
  taken by applicants from outside, building by building in id order:
  `NeighbourDrawPercent` (25 %) of the neighbouring municipalities'
  students (`StudentsPerThousand`, 42 per thousand residents, of their
  summed population, `CityMarkets.Neighbours`, #334) plus
  `CountryApplicants` (400) from the rest of the country. Worked out
  whenever asked from the month's assignment and the neighbours, both
  saved, so it needs no save of its own. The building inspector shows them
  beside the city's students.

Not yet: students from outside are a number only (no daily trips into the
city, no spending or rents); who goes on to university (half of those who
finish secondary) does not depend on a university nearby; there is no
vocational school type (post-secondary vocational courses), for want of a
model: a package can add one with `demand = "students"` and the
`university` effect; universities do no research and have no effect on
firms beyond their graduates.

## Service vehicles

Garbage trucks, police cars, fire engines, ambulances, hearses and post vans
drive through traffic to their calls (issue #281). The layer is generic:
a service declares vehicles and makes calls; what a call *does* is the
service's own handler. Code: `Core/Services/ServiceVehicles.cs` and
`ServiceDispatch.cs` (pure), `Simulation/Services/ServiceTrafficRoads.cs`
and `ServiceDispatchSystem.cs`. Tests: `Tests/EditMode/ServiceDispatchTests.cs`.

**Declaring them.** A type's `vehicles` table, per building at full staff:

```lua
vehicles = { count = 2, kind = "ambulance",   -- a vehicle role: refuse, police, fire, ambulance, van...
             length = 6.5, speed = 80,        -- metres on the road; top speed in km/h
             service_time = 300,              -- seconds on site when a call names none
             asset = "my.pack/ambulance" },   -- optional: the exact model, else any of the kind
```

A building has `count` times its staffing (rounded up) vehicles, none
while closed. The kind is the traffic agent's `AgentProfile.Role`, so the
traffic presenter draws a model of that role; 7.5 m or longer drives as a
heavy vehicle.

**Calls.** A service (a simulation system, deterministic) calls
`ServiceDispatchSystem.Of(world).Call(new ServiceCall { Category = "waste",
Kind = "waste.collect", X = x, Z = z, Emergency = false, ServiceSeconds = 0,
Target = buildingId, Amount = kg, ExpiresAfterTicks = 0 }, tick)` and gets a
job id. `Category` picks the fleet; `Kind` (or the category) picks the
handler; `Target` and `Amount` are the service's own, kept and saved.

**Dispatch**, every movement tick after traffic (`ServiceDispatchSystem`):

1. Legs that ended move on: a vehicle that reached its call works there for
   the service time (`Arrived`), then sets off back (`Completed`); one back
   at its building is free again (`Returned`).
2. Waiting calls, emergencies first, then oldest first, take the free
   vehicle nearest them (straight line from its building, ties by building
   id) among the open buildings of the category whose type has vehicles.
   With no such building at all, a call fails at once (`NoFleet`); otherwise
   it waits, up to `ExpiresAfterTicks` when set (`Expired`).
3. `Cancel(job)` ends a waiting call; a vehicle already out turns back when
   it gets there (`Failed` with `Cancelled`, at once).

Each leg is a traffic agent (`ServiceTrafficRoads`: the road nearest each
end within 500 m, a few lanes tried). With no traffic, no road or no route
the leg is timed by an estimate (1.3 times the straight line at top speed,
at least 5 s). Across a road edit agents the rebuilt traffic kept drive on;
legs whose agent is gone end at once, as in a loaded game whose traffic
lacks them. A vehicle whose building was pulled down ends its run after the
call, without `Returned`; one whose building closed still comes back.

**Handlers.** `ServiceJobHandler` (override `Arrived`, `Completed`,
`Returned`, `Failed`), registered with `dispatcher.Handle(kind, handler)`.
They are code, not state: register them when the world is created, so they
are there again after loading. They run inside the dispatcher's update, in a
fixed order, and may make or cancel calls.

**Rounds** (issue #283). A type whose `vehicles` has `stops` above 1
makes rounds: when a call is done, the vehicle goes on from there to the
nearest waiting call of the same category and handler key (not an
emergency) within `round_range` metres (straight line; ties by job id),
while it has stops left and room in its `capacity` (in the calls'
`Amount` units: kilograms for refuse trucks); otherwise it goes home.
On arrival a job loads its `Amount`, at most the room left
(`ServiceJob.Loaded`); a handler may set what it really took
(`dispatcher.SetLoaded(job, n)`, with `RoomLeft(job)`). Each stop's
handler hears `Arrived` and `Completed` there, and every job of the round
hears `Returned` when the vehicle is back, in the order done (the
vehicle's `Carried` jobs, then its last). `Stats.Chained` counts the calls
taken on a round. Waiting calls go to vehicles on rounds before free ones
at a building (vehicles finishing work move on first in each update).
Any service with many small calls can use it: declare `stops`,
`capacity` and `round_range`, and make one call per stop.

```lua
vehicles = { count = 6, kind = "refuse", stops = 30, capacity = 9000, round_range = 500 },
```

**Emergencies.** `ServiceCall.Emergency` puts a call first in the queue and
marks its vehicle, while on its way, as an emergency vehicle:
`ServiceDispatcher.IsEmergency(agent)` (and `VehicleOfAgent`) for signal
pre-emption and giving way (#157). `ServiceTrafficRoads` hands it to the
traffic it drives on (`TrafficSim.IsEmergency`): signals turn green for the
vehicle's approach, others give way to it at junctions, and it goes through
red with care (docs/design/TRAFFIC.md, "Junctions": emergency vehicles).

**Saved** in `services.dispatch` (docs/SAVES.md): calls, vehicles out with
their agents, totals (`ServiceDispatcher.Stats`, with the mean response
time). The buildings are read from the ECS whenever their ids, places,
opening or staffing change (a hash, so a loaded game resyncs on the same
tick as the running one).

**Not yet:** nearest is straight line, not travel time (#280's reach could
pick it); rounds pick the next stop greedily, nearest first, not a planned
route; vehicles
are not reassigned on the way to a closer emergency; no UI for the calls
or the vehicles beyond the traffic's drawing; vehicles ahead don't pull
aside for an emergency vehicle on the lane (#157 did pre-emption, giving
way at junctions and going through red).

### Response times (#741)

The dispatcher keeps its latest 2,000 emergency calls (`ResponseLog`,
`Core/Services/ResponseTimes.cs`): where each was, its service, and the
seconds (movement clock) from the call to the first vehicle there, or that
none came (no fleet, or none free before the call expired). Calls cancelled
on the way are not counted, nor are emergencies the dispatcher never saw
(patients treated by the region or by estimate). Places are kept, not
districts, so districts drawn or redrawn later count the same calls
(`ResponseReport`). Saved in `services.dispatch` version 4; older saves
start with none.

- **Map mode** "Emergency response times" (`UI/Hud/ResponseTimeOverlay.cs`):
  each district painted by its mean, all services or one at a time (the
  legend's last row moves on); the note gives the city's mean. Land in no
  district and districts with no answered call are left bare.
- **Statistics**, Services tab: the city, then each district, a line per
  service (mean, slowest, answered, no vehicle came), and a chart of the
  means of the eight districts with the most calls.

Tests: `ServiceFiguresTests` (pure).

**Not yet:** a history of response times by month; a target per service;
the unanswered calls on the map.

## Helicopters and heliports (#221)

A service type whose `vehicles` has `flies = true` keeps helicopters: its
buildings are heliports, and its vehicles fly instead of driving. Code:
`ServiceVehicles.Flies` and `LaunchSeconds`, `ServiceDispatcher`
(`FlightTicks`, the choice in `TryNearest`), `Core/Services/ServiceFlight.cs`
(the pose, pure) and `Presentation/Traffic/ServiceFlightPresenter.cs`.
Tests: `Tests/EditMode/HeliportTests.cs`.

```lua
vehicles = { count = 1, kind = "aircraft", length = 13.7, speed = 250,   -- up to 400 km/h when flying
             flies = true, launch_time = 180,                           -- seconds from the call to take-off
             service_time = 600, asset = "core.europe-vehicles/helicopter" },
```

- **Emergencies only.** A helicopter answers only calls with
  `Emergency`; a category whose only fleet flies has no fleet for the
  others (`HasFleet(category, emergency)`: they fail with `NoFleet`). It
  makes no rounds (`stops` must be 1) and police air support never
  patrols (`PoliceDepartment.PlanPatrols` skips flying types).
- **Who goes.** For an emergency the dispatcher finds the nearest free
  ground vehicle as before, and the free helicopter that would get there
  first (its flight time, ties by building id). The helicopter goes when
  its flight beats the ground vehicle's estimate (1.3 times the straight
  line at its top speed) or when no ground vehicle is free. With the base
  game's numbers (an ambulance at 110 km/h, a helicopter at 250 km/h with
  3 minutes to launch) that is calls more than about 6 km from the
  nearest free ambulance when the heliport stands beside its hospital,
  and any emergency while all of them are out.
- **Flights.** A leg flown is never on the roads: it takes the straight
  line at top speed (at least 5 s), plus `launch_time` on the way out
  (`ServiceDispatcher.FlightTicks`); `Stats.Flights` counts them. On site it
  works the call's service time like any vehicle, then flies home.
- **Drawn** by `ServiceFlightPresenter`: on its heliport's pad while the
  crew launches, then along a `FlightPath` (#220's flying model, heights
  above the ground): straight up 25 m, climbing over 750 m to 150 m,
  straight across, down the same way and onto the ground; landed at the
  call while on site (`ServiceFlight.TryPose`). The model is the type's
  vehicle asset, else any air vehicle of its kind.
- **Saved** in `services.dispatch` (version 3 adds the legs flown and
  where and when each vehicle's leg started; older saves read with the leg
  starting at the vehicle's building).

The base game (`core.europe-services`) has two heliports, both on the
ground heliport models of `europe_services.py` (a 22 m raised pad with
its H, a hangar, a crew building, a fuel tank, a windsock):

| Type | Category | Model | Staff | Helicopters | Launch | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `health.air-ambulance` Air ambulance heliport | `hospitals` | `core.europe-services/heliport` | 24 | 1 | 3 min | 210 000 | 10 000 000 |
| `police.air-support` Police air support base | `police` | `core.europe-services/police-heliport` | 18 | 1 | 5 min | 180 000 | 9 000 000 |

Both serve no homes themselves (capacity 0, no effects); they are built
from the services menu under their category, by whoever the ruleset lets
build hospitals or police. The air ambulance's patients are flown to the
hospital with most beds free (`HealthCare.PickHospital`: the heliport has
none); its response time counts like an ambulance's.

**Not yet:** helicopters on the hospital and police headquarters roofs
(their models have pads, but a type keeps one kind of vehicle: a second
fleet per type would do it); the flight goes straight home from the call,
not by the hospital; no firefighting helicopters (water bombing for the
wildfires of M9); no night or weather limits; their noise is not on the
noise layer; no civil heliport with passenger or sightseeing flights
(balloons and airships are #222's); no inspector line for a heliport's
helicopter.

## Police: stations, patrols and calls (#285)

`core.europe-services` declares the police in `services/police.lua`: one
category, `police`, so a home is covered by one police building, with three
types:

| Type | Model | Residents | Staff | Patrol cars | Range | Effects |
| --- | --- | --- | --- | --- | --- | --- |
| `police.post` | `core.europe-services/police-post` | 4 000 | 14 | 2 | 1.2 km | safety 55, quality 1 |
| `police.station` | `core.europe-city/police-station` | 20 000 | 70 | 6 | 2.5 km | safety 70, quality 2 |
| `police.headquarters` | `core.europe-services/police-headquarters` | 120 000 | 650 | 20 | 5 km | safety 80, quality 3 |

All drive (catchment by road), and their cars are `core.europe-vehicles/police-car`
(role `police`, 120 km/h, 90 s on site).

- **Coverage: safety.** The standing effect of the police is the `safety`
  coverage of the homes they serve, at their staffing; crime (#287,
  docs/design/LAYERS.md "Crime") reads it each month and takes up to 70 %
  off a cell's target.
- **Incidents** (`PoliceDepartment.RollIncidents`, `PoliceSystem`): each new
  game hour, every cell of the `crime` layer has an incident with a chance
  of its index / 100 x 0.007 calls per hectare an hour (about three calls
  for every crime #287 records, at some 100 residents a hectare), at most 48
  an hour, drawn from the world seed, the hour and the cell; 70 % are
  minor, 25 % serious, 5 % violent. Each is an **emergency call**
  (`police.incident`) to the nearest free patrol car; unanswered after
  240 s of the movement clock (or with no police building at all) it is
  given up (`Unanswered`). No police building with cars: no incidents are
  drawn. Crime or a mod may report incidents of its own with
  `PoliceDepartment.Report`.
- **Arrests.** When the car gets there the incident ends in an arrest with
  a chance of 70 % within a minute, falling straight to 10 % at ten
  minutes. Each arrest raises `PoliceDepartment.Arrested` (a
  `PoliceArrest`: incident, place, severity, building, tick) and is filed
  with the courts as one case (`JusticeStore.FileCases`, #286), at
  the end of the tick it was made.
- **Patrols** (`PoliceDepartment.PlanPatrols`): every 30 s of the movement
  clock, while no police call waits for a car, each police building keeps
  half its cars (rounded down) for calls and sends the rest on patrol
  (`police.patrol`, not an emergency, 45 s at the stop): to the worst cell
  of the crime layer within its range (at most 2.5 km), counting crime less
  recent presence, the stops of one round at least 250 m apart; with no
  crime about, to a point of its area. A post with two cars patrols with
  one and keeps one back.
- **Presence**: patrols (60) and answered incidents (30) mark the saved
  number layer `police-presence` (64 m cells, 0 to 100, a 200 m disc,
  keeping the larger), which halves each game day. Patrols avoid streets
  just patrolled; crime reads it as deterrence (a quarter of it adds to
  the safety points, `Crime.Safety`, #287).
- **Who builds them.** The ruleset's `services.police` entry: generic, the
  municipality's; Portugal and France, the state's (PSP and GNR, Police
  nationale and gendarmerie) with `municipal_option`, so the city may run
  its own (a polícia municipal, a police municipale) with `services.build`
  and `services.level` (#282, docs/GOVERNANCE.md). The base types are one
  police for all three rulesets: a separate state-run category
  (`police.state`, built in god mode) with the municipal police only
  allowed to keep order and not answer crime calls is left for later.
- **Saved** in `services.police` (docs/SAVES.md): the totals, the hour last
  drawn, the open incidents and the arrests not yet filed; their calls
  are in `services.dispatch`. Stats: `PoliceDepartment.Stats` (incidents,
  answered, arrests, unanswered, patrols, mean response).

Code: `Core/Services/Policing.cs` (pure), `Simulation/Services/PoliceSystem.cs`.
Tests: `PoliceTests` (pure), `PoliceServiceContentTests` (Unity).

**Not yet:** a police panel (calls, arrests; response times are in
"Response times" above, #741) and an
inspector line for a station's cars; the presence layer's map mode; the dispatcher still picks the car by its building, not
where a patrolling car is; specialised units. Police helicopters: see
"Helicopters and heliports" above (#221).

## Sports venues and events (#295)

Pitches, courts, sports halls and stadiums are services of the category
`sports`, declared in `core.europe-landmarks/services/sports.lua` (the
stadium is in that package, the sports hall in `core.europe-city`, pitches
and courts in `core.europe-parks`). Code: `Core/Services/SportsEvents.cs`
(pure), `Simulation/Services/SportsEventSystem.cs`. Tests:
`Tests/EditMode/SportsEventsTests.cs`.

**Venues** serve the homes around them like any service: courts and
five-a-side pitches by walking, the football ground and sports hall by
driving, with the `leisure` effect, so households they serve make their
leisure trips there (and get the leisure share of quality of life and
health, as parks do). A stadium has no capacity: it serves nobody day to
day and is there for its events. Upkeep is the category's
`services.sports`, as for every service.

| Type | Asset | Leisure | Events |
| --- | --- | --- | --- |
| `sports.court` | tennis court, basketball court | 15 | none |
| `sports.five-a-side` | five-a-side pitch | 20 | none |
| `sports.pitch` | football pitch | 25 | club match, Sundays 11:00, 400 standing, September to May, within 3 km |
| `sports.hall` | sports hall | 35 | league game, Saturdays 18:00, 500 seats, September to May |
| `sports.stadium` | football stadium | none | home match every other Sunday 17:00 (30 000 seats, August to May); concert every eighth Saturday 21:00 (35 000, June to August) |

**Events** are a type's `events` list (format in `ServiceContentReader.ReadEvent`):

```lua
events = {
  { kind = "match", name = "Home match", days = { "sun" }, every = 2,  -- weekdays; one week in every 2
    start = "17:00", duration = 115, seats = 30000,  -- kick-off; minutes; spectators at most
    draw = 40, visitors = 40,       -- per thousand residents (12 and over) in the catchment; per cent of seats from outside
    ticket = 20, cost = 60000,      -- euros: a ticket; the city's cost of each event
    season = { 8, 5 }, outdoor = true, catchment = 0 },  -- months; open air; metres (0: the whole city)
}
```

Each new day, after households plan theirs and before trips go out,
`SportsEventSystem` holds the events that fall that day at every open,
staffed venue (`SportsEvents.IsHeld`: the weekday, the venue's week of every
`every` weeks, staggered by its id so two stadiums take turns, the season,
not on the day it was built):

1. **How many**: the residents aged 12 and over in the catchment times the
   draw; open air, half the weather's cut to outings
   (`WeatherEffects.LeisureTripPercent`) keeps fans home; seats are cut by
   staffing; fans from outside take their share of the seats; residents
   first, all within the seats (`SportsEvents.Attendance`).
2. **Who**: among those not away from home from 90 minutes before the start
   to 30 after the end (by the day's schedule: work, school, other outings),
   and not at another event that day, those with the lowest draws
   (`SportsEvents.Choose`: a hash of seed, venue, day, event and person, so
   the same city always sends the same crowd).
3. **Trips**: each goes as a leisure trip to the venue, leaving their travel
   time and 15 to 44 minutes before the start, and a trip home 0 to 24
   minutes after the end, with the household's car if it has one. They join
   the day's schedule (sorted and numbered again), so crowds drive, park,
   cycle, walk and take transit through the ordinary traffic, mode choice
   and parking: the queues at kick-off and the final whistle are real. At
   faster paces one attendee in 7 or 30 travels, standing for that many,
   like every other trip.
4. **Money**: tickets for everyone who came (residents and visitors) are
   income, the event's cost an expense, both on the budget line
   `events:sports` ("Sports events" in the budget), booked on the day.
5. **Log**: `SportsEventLog` keeps city totals, totals per venue and the
   latest 32 events; the inspector shows each event's next date, the last
   one's crowd and the venue's totals.

**Saved**: the trips with the people's schedule (`people.households`); the
log, with the last day events were held so a loaded game never holds a day
twice, in `services.events` (docs/SAVES.md).

**Not yet:** fans from outside pay but don't travel (they could come in
through the outside connections); no swimming pool (no
model yet: a pool type is one more entry once an asset exists); no player
control of the fixtures or ticket prices, and no team, league or results;
events don't use the venue's opening hours (#272) and don't add noise or
crime around the venue; transit lines get no extra services for a match.

## Courts and prisons (#286)

`core.europe-services` declares them in `services/justice.lua`: two
categories, `courts` and `prisons`, named after the rulesets' `services`
entries, so where the state runs them (the default ruleset, Portugal,
France) only god mode builds, opens, closes and staffs them (#282,
`ServiceOwnership`, docs/GOVERNANCE.md).

| Type | Model | Capacity | Staff | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- |
| `courts.courthouse` | `core.europe-services/courthouse` | 120 cases a month | 160 | €520 000 | €28 M |
| `prisons.prison` | `core.europe-services/prison` | 400 places | 220 | €700 000 | €45 M |

They serve the whole city, not the homes about them: their demands are
`cases` and `inmates` (`ServiceDemand.Cases`, `.Inmates`), which no home
has, so coverage never assigns them; they have no effects on homes.

**The path from arrest to sentence** (`JusticeLedger`, pure, monthly):

1. **Filed.** Cases enter the courts' backlog through
   `JusticeStore.FileCases(em, n)`: the police file one per arrest (#285,
   above); crime (#287) or a mod may file offences brought to court the
   same way. Every month the rest of the justice system (the state's police,
   private complaints) files a baseline of 3 cases per 10 000 residents
   (remainders carried, so small towns get theirs too).
2. **Heard.** At the start of each month (`JusticeMonthSystem`, right after
   `ServiceMonthSystem` staffs the buildings) the courts hear up to their
   capacity: each open courthouse's capacity times its staffing. A city
   with **no** courthouse (the usual case where the state runs them) sends
   its cases to the district court elsewhere, which hears 4 a month per
   10 000 residents (at least 1); one whose courts are closed or unstaffed
   hears none, and the backlog grows.
3. **Sentenced.** 20 % of the cases heard end in prison; the rest are
   acquittals, fines and suspended sentences. Sentences are 6, 12, 24 and
   60 months (40, 30, 20 and 10 % of them; the rounding goes to the short).
4. **Imprisoned.** Prisoners whose sentence is over go free first; the new
   ones then take places up to 150 % of the prisons' places (each open
   prison's capacity times its staffing; with no prison in the city, the
   state's elsewhere: 12 places per 10 000 residents, at least 10). Beyond
   that their sentences are suspended.

**Deterrence** (`JusticeStore.Deterrence(em)`, `JusticeLedger.Deterrence`),
0 to 100, reckoned every month: 100 less
- 6 points per month of backlog beyond three months (the backlog over the
  courts' monthly capacity), at most 50;
- 1 point per 2 % of prison occupancy over 100 %, at most 25;
- up to 25 points for the share of the month's prison sentences suspended.

**For crime (#287):** read `JusticeStore.Deterrence(em)` each month; 100 is
a justice system that works (no change to crime), lower is more crime. That
and `FileCases` are the whole interface.

The courts' and prisons' `Load` is the month's cases heard and the
prisoners held, shared between the city's buildings by their room; the
building inspector shows it, the backlog in months, the occupancy and the
deterrence.

**Saved** in `services.justice` (docs/SAVES.md). Code:
`Core/Services/Justice.cs` (pure), `Simulation/Services/JusticeSystem.cs`.
Tests: `JusticeTests` (pure), `JusticeServiceContentTests` (Unity).

**Not yet:** prisoners are counts, not people taken out of their
households (and back); no remand, appeals, case types or sentence lengths
by severity (the police's `PoliceArrest.Severity` could choose them); the
model's numbers are constants (`JusticeRules`), not ruleset settings; no
justice panel or advisor; when the city builds its first prison the
prisoners the state held for it count against its places.

## Post: post offices, sorting and delivery rounds (#296)

`core.europe-services` lists `services/post.lua` (written by hand;
`Tools/assets/europe_services.py` writes the manifest line). One category,
`post`, so the ruleset's `services.post` entry says who runs it: the
municipality's in the generic ruleset; private in Portugal (CTT) and France
(La Poste), so there only god mode builds them (`ServiceOwnership`).

| Type | Model | Demand | Capacity | Staff | Range | Effects (post / quality) | Vans | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `post.office` Post office | `core.europe-services/post-office` | `households` | 5 000 | 45 | 2 000 m | 70 / 2 | 4 (`van`, `panel-van`) | 95 000 | 2 500 000 |
| `post.sorting` Mail sorting centre | `core.europe-workplaces/warehouse-large` | `mail` (items a month) | 3 000 000 | 220 | | | | 520 000 | 18 000 000 |

`mail` is a city-wide demand (`ServiceDemand.Mail`, like `cases`): no home
is a client, so coverage never assigns a sorting centre. The pure rules are
`Core/Services/PostalService.cs` (`PostalRules`, `PostalLedger`); the
system is `Simulation/Services/PostalSystem.cs`.

- **Mail** (`PostalSystem.PlanMonth`, at the start of each month after
  coverage is assigned): every household gets 25 items a month, every
  active firm 20 per worker (at least 30). Mail goes to the post office
  serving the place (`ServedBy(x, z, "post")`: the month's assignment for
  homes, the nearest office in reach for firms); mail no office serves is
  counted as unserved and is not the city's to deliver.
- **Sorting**: the share of the served mail the city's open sorting
  centres can sort (capacity times staffing over the mail,
  `PostalRules.SortedShareBp`). The rest is sorted out of town and arrives
  on the day only 60 % of the time (`RegionalOnTimePercent`).
- **Rounds** (`PostalRules.Plan`): each office's stops (homes and firms at
  one spot) are swept round it by bearing (a trigonometry-free "diamond
  angle", then distance, then key) and cut into rounds of at most 40 stops
  and 600 items a day. A round parks at its stop nearest its middle and
  stands there 120 s plus 15 s a stop (at most 30 min, movement clock)
  while it is walked.
- **Every day** (`PostalSystem.ReleaseDay`) each round's day of mail falls
  due and the round is one call for a van (`ServiceCall`, category `post`,
  kind `post.round`, `Target` the round, `Amount` its items), expiring
  after one calendar day. The van that does it (`Completed`) delivers that
  day's mail; a round whose van from an earlier day is still out is not
  sent again, and a call that expires or finds no van (`Failed`) is a
  missed round. The dispatcher sends the nearest post office's free van,
  not necessarily the round's own office.
- **Reliability**: at the end of the month, per office, the items delivered
  of those due, with the mail sorted out of town counting at 60 %
  (`PostalRules.ReliabilityBp`); calls still out are cancelled (late).
  `ServiceCityLife.QualityOfLife` adds 5 % of a home's `post` points times
  its office's reliability (`PostalRules.QualityBonus`; full reliability
  before an office has a month behind it). So a post office whose vans
  cannot keep up, or a city that sorts nothing itself, adds less.

Rounds are one call each to the round's parking stop, on the generic
dispatcher with one call per run; they do not use #283's multi-stop rounds
(`ServiceVehicles.Stops`), which would mean one call per stop per day.

**Saved** in `services.post` (docs/SAVES.md). Tests: `PostalServiceTests`
(pure, .NET), `PostServiceContentTests` (Unity).

**Not yet:** firms' business does not depend on the post; no parcel
lockers, post boxes or mail collection from homes (only delivery); mail
volumes do not change with the era (fewer letters, more parcels); no
rounds before the first month after a post office opens; the sorting
centre's model is a zoned warehouse's; a privately run post still books
its upkeep on the city's budget (the framework books every category);
no inspector line yet for an office's reliability or rounds
(`PostalStore.Of(em)` has them); the round times do not scale with the
calendar pace (at a month an hour a van may not finish its rounds).

## Fire: stations, building fires and engines (#288)

Code: `Core/Services/Fires.cs` (`FireRules`, `CityFires`; pure),
`Core/Zoning/BuildingFire.cs` (the per-building state),
`Simulation/Services/FireSystem.cs` (the system and the save section),
`core.europe-services/services/fire.lua`. Tests:
`Tests/EditMode/FireServiceTests.cs`.

**Stations.** One category, `fire` ("Fire and rescue"), three types, all
driven to, each with fire engines (`vehicles`, role `fire`, the
`core.europe-vehicles/fire-engine` model, 8.5 m, 90 km/h):

| Type | Model | Capacity | Range | Engines | Effects (fire / quality) | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `fire.volunteer` Volunteer fire station | `core.europe-services/fire-station-small` | 15 000 | 2 500 m | 2 | 55 / 1 | 30 000 | 1 200 000 |
| `fire.station` Fire station | `core.europe-city/fire-station` | 50 000 | 3 500 m | 4 | 70 / 2 | 150 000 | 4 000 000 |
| `fire.main` Main fire station | `core.europe-services/fire-station-large` | 150 000 | 6 000 m | 8 | 85 / 3 | 420 000 | 12 000 000 |

**Fire risk.** Once a calendar day every finished zoned building, in
persistent-id order, rolls against its risk (`FireRules.DailyRiskPerMillion`;
a roll of its own, `FireRules.Roll` on the world seed, stream, day and
building id): 30 per million a day for a two-storey house as new (about
1 % a year), times its use by floor area (shops 130 %, offices 80 %,
industry 250 %, farming 150 %), its height (+8 % a floor above two, up to
double), its disrepair (`BuildingCondition`, #269: up to three times at
the bottom; +50 % abandoned), less up to half for the `fire` effect at the
place (`ServiceCoverageMap.Score`: prevention and inspections). Buildings
burnt out, being built or pulled down do not catch fire.

**A fire** (`CityFires`, keyed by the building's persistent id) moves on
every second of the movement clock. It starts at 10 % strength and grows to
full in five minutes; it does damage as it burns (a fire at full strength
destroys a building in ten minutes); and every 30 s, while at 60 % or more
and not fought, it may catch each building whose footprint is within 12 m
(1.5 % a check wall to wall at full strength, less with the gap).

**Engines.** A fire calls a fire engine at once as an emergency
(`ServiceCall`: category `fire`, kind `fire.building`, target the building's
persistent id, service time `FireRules.FightSeconds`, 2 to 15 minutes by
floor area). `CityFires` is that call's handler: when the engine arrives the
crew fights the fire down to nothing over the service time and it goes out
when the call completes. With no fire station in the city (`NoFleet`), or
no engine free within 15 minutes (`Expired`), the neighbouring towns'
brigade comes 15 minutes after the alarm, by which time a building is
usually lost. A lost building nobody fights burns out 15 minutes later.

**Damage.** When the fire goes out, the building's condition falls by the
damage (thousandths). A building lost (damage at the whole) or left below
the abandonment line (`BuildingAgeing.AbandonBelow`) is abandoned at once,
as by ageing: its firm premises go and the housing market evicts its
households when it recounts (`BuildingPlacement.Bump`). From there ageing
does the rest: the owner brings it back (rebuilt, as new) when the land and
demand are worth it, or a developer replaces it (#269).

**What the building shows** (`BuildingFire`, on the building entity; for
the `fire` degradation of docs/ASSETS.md, #389): `State` is `Burning` (with
`IntensityPercent` and `DamagePercent`) while it burns, then `Damaged`
(scorched; damage of 5 % or more) or `BurntOut` (a shell), until its
condition rises above what the fire left it (renovated or rebuilt), when
the marks go. `BuildingFire.StateOf(em, e)` reads it. Drawn (#391,
docs/ASSETS.md "Degradation"): flames and dark smoke while it burns,
fiercer with `IntensityPercent`; soot-blackened materials once the fire has
done 25 % or is out; a charred shell with black, empty windows once burnt
out.

**Saved** in `services.fires` (docs/SAVES.md): the totals, every fire
burning with its call, and every building's `BuildingFire`. The engines'
runs are the dispatcher's (`services.dispatch`).

**Fire spread risk** (#125, [LAYERS.md](LAYERS.md) "Fire spread risk"):
each building's site carries the `fire-risk` layer where it stands
(`FireSite.SpreadExtraPercent`, 0 to 100): a fire next door catches it up
to twice as easily in close-built, leafy blocks
(`FireRules.MaxSpreadExtraPercent`). The map mode Overlays › Fire risk
and wildfires shows it.

**Not yet:** one engine per fire, however big; no fire hydrants or water
supply (`core.europe-underground/fire-hydrant-pillar` is a prop); service
buildings and placed assets do not burn; the weather (dry heat, wind) does
not change a building's own risk or the spread between buildings (only
wildfires'); no casualties (the ambulances' issue, #289), no insurance or
costs to the owners, no notifications or fire panel.

## Wildfire (#347)

Wildfires spread through vegetation and into the city. Code:
`Core/Services/Wildfires.cs` (`WildfireRules`, `Wildfires`; pure),
`Core/Disasters/Wildfire.cs` (`WildfireKind`, the disaster; `WildfireSession`,
the game's fires; `IWildfireHost`), `Simulation/Services/WildfireSystem.cs`
(the system, the host, the save section), the layers in
`Core/Terrain/Layers/FireRisk.cs` kept by `Simulation/Zoning/FireRiskSession.cs`
(#125), the map mode `UI/Hud/FireRiskOverlay.cs`. Tests:
`Tests/EditMode/WildfireTests.cs`, `FireRiskTests.cs`.

**Where it burns.** On the cells of the `fire-fuel` layer (16 m): the
vegetation (tree canopy counts whole, other green ground 0.6), less what
roofs and roads seal (firebreaks); water holds none. Ground with less than
0.08 does not burn.

**How it spreads.** Every 10 s of the movement clock each burning cell
may catch each of its eight neighbours: 35 % a step at full fuel and full
danger, times the neighbour's fuel, the danger squared (damp days let a
fire die out, dry ones let it run), the wind (`WildfireRules.WindFactor`:
+15 % per m/s downwind, down to 0.15 upwind, 4 at most) and the slope
(`SlopeFactor`: +300 % per unit of rise uphill, 0.4 downhill), and 70 % for
a diagonal. A cell burns for 60 s plus 300 s times its fuel (grass flashes
by, a wood burns on), then is burnt ground: no fuel, growing back evenly
over two years (`RegrowDays`, 730). Rain of 2 mm/h or more puts each
burning cell out with 25 % a step. Rolls are `FireRules.Roll` on the world
seed, the step and the cells (streams `Wildfires.SpreadStream`,
`BuildingStream`, `RainStream`), cells walked in row order: the same fire
everywhere, saved or not.

**The danger** (`FireRisk.Danger`, 0 to 1): heat (from 5 °C, the whole at
35), dry air (from 90 % humidity, the whole at 20 %) and wind (the whole at
15 m/s), 40/40/20; wet ground or a day's rain damp it (up to 90 % less at
10 mm), rain falling now cuts it to a tenth, lying snow stops it; the
drought (#351, `Drought.Strength`) closes half the gap to 1 at its worst.
Rated low, moderate (0.2), high (0.4), very high (0.6), extreme (0.8).

**Into the city.** A burning cell sets each building it touches (its edge
within 6 m of the footprint) alight with 20 % a step at full fuel (at
least a quarter of that on damp days, twice the fuel capped at 1):
`WildfireEventKind.BuildingCaught`, which the system lights as a building
fire (`FireSystem.Ignite`); from there the building fire model (above)
does the damage and spreads it from house to house. The other way round,
a building fire at 60 % or more and not being fought, next to vegetation
of at least 0.3, lights it with 2 % a step times the fuel and the danger,
from a high danger up.

**Forests.** Each cell burnt takes its share of the forest stand under it
(`ForestStands.BurnAt`: the cell's 1/16 of the 64 m stand times how much of
it burnt): timber lost, not felled, a stand burnt to the last tree
regrows from age 0; the tree cover follows (worked out again at most once a
game hour while forests burn, `ForestStands.CanopyChanged`).

**The response.** Each fire calls fire engines (category `fire`, kind
`fire.wildfire`, emergencies) to its head, the burning cell furthest down
the wind not already held by a crew: one per 10 burning cells, at most 8
(`EnginesFor`). `Wildfires` is the calls' handler: an engine that gets
there holds the burning cells within 40 m (they stop spreading) for three
minutes and then puts them out. With no fire station the city calls none.
From half an hour after it started the regional and national means (water
bombers, crews from round about) put out two cells at the head every step.

**The warning.** With disasters on, once a game day the fire danger rating
is posted when it rises to high or worse (and when it falls back). A fire
that comes within 300 m of a building posts "Wildfire threatens the city"
and marks its disaster warned (`DisasterScheduler.Warn`); when it reaches
the buildings, "Wildfire in the city"; when it is out, the hectares burnt
and the buildings it set alight. The warnings system (#357) also follows
the disaster (`HazardKinds.Wildfire`: 15 minutes' national notice, an hour
with the city's own sensors).

**The disaster** (`WildfireKind`, id `wildfire`; see
[DISASTERS.md](DISASTERS.md)): 0.3 a year at the realistic frequency on a
map with 2 000 ha of full fuel (`ReferenceHectares`; up to three times
that), times the fire weather (`DangerWeight`: nothing below 0.15, then
(danger / 0.4)², at most 4). It needs the `vegetation` feature, which the
system adds to the disaster site (a spot per 128 m square of fuel,
weighted by its hectares). No warning phase: it is lit at its place at
once, at the cell of most fuel nearby (a severe one up to three cells
across), and strikes until it is out (five game days at most), its reach
following the burnt ground; two days of aftermath; its toll (reported when
it is over) is the buildings it set alight that were lost or scorched.
`IntensityAt` is the fuel of its burning cell there (at least 0.3), for
evacuation and response. God mode: `disaster wildfire [severity] [x z]`.

**Map mode.** Overlays › Fire risk and wildfires: the `fire-risk` layer,
or (picked in the legend) the `wildfire` layer: burning cells, burnt
ground fading as it grows back; the legend says today's danger.

**Saved** in `services.wildfires` (docs/SAVES.md, version 1). The layers
are derived. The disaster keeps its fire's id in its data block.

**Not yet:** no flames or smoke drawn on the ground (the map mode shows
them; burning buildings show as building fires); smoke is not air
pollution yet; embers do not jump firebreaks (a fire only catches its
eight neighbours, so a road two cells wide stops it); burnt ground other
than forest stands (parks, fields) keeps its green cover and only loses
its fuel; no aircraft of the city's own, no firebreaks or controlled burns
to order, no fire lookout towers (the warnings system's sensors stand in);
the warning's lead to the city is not computed from the fire's speed; no
casualties of its own (those of the buildings it sets alight are the
building fires').

## Garbage: waste generated and collected (#283)

Homes and firms make waste; refuse trucks collect it on rounds. Code:
`Core/Services/Waste.cs` (pure: `WasteRules`, `WasteLedger`, the sinks,
`WasteCollectionHandler`), `Simulation/Services/WasteCollectionSystem.cs`;
content `core.europe-waste/services/waste.lua`. Tests:
`WasteCollectionTests` (pure, .NET, with the dispatcher's rounds),
`WasteServiceContentTests` (Unity).

- **Content.** The category `garbage` (named after the rulesets' `services`
  entry, so its owner and `state.services` follow #282) and its type
  `garbage.depot` on the refuse depot model: 6 trucks of 9 t on rounds of
  up to 30 stops 500 m apart, 40 s a stop, € 45 000 a month. Its `waste`
  effect only shows on the coverage map; collection is by the trucks.
- **Generation.** At the start of each calendar day (`WasteCollectionSystem`,
  after the dispatcher in the tick) every finished zoned building makes
  1.3 kg a resident (households whose `HomeBuilding` it is) and 0.6 kg a
  worker of the firm in it (`WasteRules`), kept per plot key in the
  `WasteLedger`. Homeless households and stand-in flats make none at a
  building. A building pulled down goes with its waste (counted lost) and
  its call is cancelled.
- **Calls.** A building with 100 kg or more, or with waste 3 days old, and
  no call out, calls a truck: `ServiceCall { Category = "garbage", Kind =
  "waste.collect", Target = plot key, Amount = kg }`, which gives up after
  an hour of the movement clock (the building calls again the next day).
  With no depot at all (`ServiceDispatcher.HasFleet`) no calls are made and
  the waste piles up.
- **Collection** (`WasteCollectionHandler`). On arrival the truck takes
  what is there now, at most its room left, and the building may call
  again; back at the depot each stop's load is delivered.
- **Where it goes: waste sinks.** `IWasteSink.Accept(load)` takes some or
  all of a truckload and says what it costs; the ledger's `Sinks` are tried
  in order, then `ExportWasteSink` takes the rest out of the map at € 140 a
  tonne, booked on the budget line `disposal:export` ("Waste trucked out of
  the city"). #284's landfills, recycling, incineration and transfer
  stations add themselves to `WasteCollectionSystem.Of(world).Sinks` when
  the world is made (code, not state; their own state saved by them), and
  book their costs on `disposal:<kind>` lines or as their buildings' upkeep.
- **Effects.** Waste of more than 3 days' output of the building is a
  nuisance, 0 to 100 at 14 days (`WasteRules.Nuisance`, read by place with
  `WasteLedger.NuisanceAt`): it takes up to 20 points off the home's
  quality of life (satisfaction) and 15 off its healthcare (health) in
  `ServiceCityLife`, and up to 30 % off the plot's value
  (`LandValueSession.PlotPermille`: rents and assessed values).
- **Deterministic and saved**: integer grams, plots in key order, the
  dispatcher's fixed orders; `services.waste` (docs/SAVES.md).

**Not yet:** the fee `fee:waste` is still a flat charge, not tied to the
service; no waste map mode or inspector line (the city's figures are in
"Waste at a glance" below, #743); trucks take
mixed waste only (it is split into streams at the facilities, #284, below); rounds are greedy, not
planned; the rates are constants, not ruleset settings; a pile at a firm
does not yet hinder the firm itself; waste on a truck whose depot is
pulled down is lost without being counted.

## Waste facilities: landfill, recycling, composting, incineration, transfer (#284)

Where collected waste goes, instead of the region at € 140 a tonne. Code:
`Core/Services/WasteFacilities.cs` (pure: `WasteFacilitySpec`,
`WasteFacilityRules`, `WasteFacilities`, the sink),
`Simulation/Services/WasteFacilitySystem.cs`; content
`core.europe-waste/services/waste.lua`. Tests: `WasteFacilitiesTests`
(pure, .NET), `WasteServiceContentTests` (Unity).

- **Content.** A service type with `demand = "waste"` (city-wide: no home
  is a client) and a `waste` table is a facility; its capacity is tonnes in
  all for a landfill, tonnes a day times the staff at work for the others.
  `waste = { kind = ..., recovery = per cent, fee = € a tonne paid,
  price = € a tonne earned, nuisance = metres }`. In category `garbage`
  (the depots' upkeep line):

| Type | Model | Kind | Capacity | Staff | Upkeep a month | Build | Waste table |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `garbage.landfill` Landfill | `landfill` | landfill | 500 000 t | 15 | 60 000 | 8 000 000 | fee € 35 (landfill tax), smell 600 m |
| `garbage.recycling_centre` Recycling centre | `recycling-centre` | recycling | 20 t a day | 6 | 12 000 | 600 000 | 90 % recovered, € 30 a tonne, 150 m |
| `garbage.sorting` Materials recovery facility | `materials-recovery-facility` | recycling | 150 t a day | 40 | 90 000 | 9 000 000 | 80 %, € 40, 250 m |
| `garbage.composting` Composting site | `composting-site` | composting | 40 t a day | 8 | 15 000 | 1 500 000 | 85 %, € 10, 500 m |
| `garbage.transfer` Waste transfer station | `transfer-station` | transfer | 300 t a day | 12 | 25 000 | 3 000 000 | 300 m |

- **Incineration is the utilities' waste-to-energy plant**
  (`power.waste_to_energy`, 10 MW): connected, not duplicated. Each one is
  an incinerator site of 300 t a day (`WasteFacilityRules`), € 10 a tonne
  of waste tax, keyed by its persistent id (`WasteFacilities.UtilityKey`,
  negative, apart from service ids). Its power, air pollution (#112) and
  ground contamination (#113, as a landfill) stay the utilities'. The kind
  `incinerator` may also be given to a service type (no model ships).
- **Flows by type.** `WasteFacilitySystem` puts one sink, `WasteFacilities`,
  first in `WasteLedger.Sinks`. Each load back at a depot is split
  (`WasteFacilityRules.Split`): 40 % recyclable, 35 % organic, 25 %
  residual. Recyclables go to recycling and organics to composting, up to
  each one's room today; what it recovers is sold (income `sales:recycling`,
  `sales:composting`), its rejects join the residual. The residual, with
  whatever found no room, goes to incinerators, then to landfills (the
  waste hierarchy). Each part goes to the working facility cheapest to haul
  to (ties by key); haul is booked on `disposal:haul`, fees on
  `disposal:landfill` and `disposal:incinerator`. What no facility takes
  goes back to the ledger, which trucks it out (`disposal:export`).
- **Haul and transfer stations.** Refuse trucks cost 60 cents a tonne-km,
  roads 1.3 times the straight line. Through a transfer station (when
  cheaper, and while it has room today) the trucks haul only to it, pay
  € 6 a tonne handling, and a bulk trailer at 8 cents a tonne-km hauls on.
  What no facility takes leaves through the station that makes it cheapest
  when that beats the trucks: the export rate less the 40 km the trailer
  hauls instead of the trucks (`ExportHaulKm`), plus the haul to the
  station and its handling.
- **Capacity and filling.** Daily intakes start again each day (yesterday's
  is the inspector's and the building's `Load`); a landfill fills for good
  (its `Load` is the tonnes it holds; it takes nothing when full; staffing
  does not change its room but an unstaffed or closed one takes nothing).
  The fill of a landfill pulled down is forgotten (its contamination stays).
- **Nuisance.** Within its `nuisance` metres a facility costs homes up to
  15 points of quality of life (`ServiceCityLife`) and 25 % of plot value
  (`LandValueSession.PlotPermille`), full at it and none at the edge, the
  worst facility counting; a landfill keeps smelling while it holds waste,
  even closed. Landfills contaminate the ground as landfills, 80 m around
  (`GroundContaminationSystem.Providers`); transfer stations leak a little.
- **Deterministic and saved**: integer grams, sites by key, fixed orders;
  `services.waste-facilities` (docs/SAVES.md). The sites are read from the
  ECS (a hash), also before every load.

**Not yet:** separate collection by stream (bins, trucks per stream); the
waste-to-energy plant's power does not depend on the waste it gets, and its
ash is not landfilled; trucks unload at their own depot, not at the
transfer station (the station changes the haul's cost, not the trucks'
routes); people do not drive to the recycling centre; no waste map mode;
noise is folded into the smell nuisance, not the noise layer;
the rates and the waste's make-up are constants, not ruleset settings.

### Waste at a glance (#743)

The statistics window's Services tab (`WasteGlance`,
`Core/Services/WasteGlance.cs`, only reads):

- **Collection coverage:** the share of buildings with waste whose pile
  still fits in their bins (nuisance 0), with the waste waiting, what is
  made a day and the refuse trucks free.
- **Where waste has gone** since the game began: recycled (recovered),
  composted, burned, landfilled, and sent out of the city (what was brought
  to the depots less the rest: trucked or hauled out, or taken by a
  partner, #579).
- **How full each facility is:** a landfill's fill; the others, yesterday's
  intake against a day's capacity; and whether it is closed or unstaffed. A
  new facility shows once the facilities are read again (the next day or
  truckload).

Tests: `ServiceFiguresTests` (pure).

## Deathcare: cemeteries, crematoria and hearses (#291)

Before #291 deaths removed people with nothing behind them. Now the deceased
are the city's to collect, bury or cremate. Pure rules and state:
`Core/Services/Deathcare.cs` (`Deathcare`, `DeathcareLedger`); the system:
`Simulation/Services/DeathcareSystem.cs`. Tests: `Tests/EditMode/DeathcareTests.cs`
(pure) and `DeathcareServiceContentTests.cs`.

`core.europe-services` lists `services/deathcare.lua`: one category,
`deathcare` (the rulesets' `services.deathcare` entry; Portugal: the
municipality's), and two types that serve the whole city rather than homes
in reach (their demands, like courts', give coverage no clients):

| Type | Model | Demand | Capacity | Staff | Hearses | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `deathcare.cemetery` Cemetery | `core.europe-services/cemetery` (90 x 70 m) | `graves` | 2 500 graves | 4 | 1 | 9 000 | 1 200 000 |
| `deathcare.crematorium` Crematorium | `core.europe-services/crematorium` (44 x 39 m) | `cremations` | 150 a month | 8 | 2 | 30 000 | 3 000 000 |

Hearses are `vehicles` of kind `car` (the `hearse` model), 20 minutes on site.

- **Deaths.** `LifeCycleSystem` keeps the day's deaths with their home
  (`LifeEvent.Home`, `LifeCycleSystem.DeathsToday`); `DeathcareSystem`, right
  after it each day (and before households take stock), hands them to the
  ledger (`Died`). A city with no cemetery or crematorium at all leaves its
  dead to the region's undertakers at once (`Stats.Elsewhere`), as before.
- **Hearses.** Each day (`DeathcareLedger.Day`, in id order) a hearse is
  called (`deathcare` / `deathcare.body`, the deceased's id as `Target`) for
  everyone at home, while some open cemetery or crematorium has room. The
  dispatcher sends the nearest free hearse; on arrival they are collected;
  back at its building they are buried or cremated there, else at the
  nearest building with room, else kept in its cold room until one has. With
  no hearses at all (no type with vehicles) families bring them to the
  nearest building with room at once.
- **Capacity.** A cemetery's graves fill up for good (a town of 10 000 has
  about 110 deaths a year: one cemetery lasts it some twenty years); a full
  cemetery needs another one, as nothing frees a grave. A crematorium does
  its capacity a month times its staffing; the count starts again each month.
  The inspector shows graves taken, or this month's cremations, as the
  building's load (`ServiceBuilding.Load`, set daily), against its capacity
  (graves are not scaled by staffing).
- **Uncollected.** The deceased still at home (no room anywhere, or no free
  hearse) since before today cost every home within 300 m 5 points of
  quality of life each (at most 25; `Deathcare.Penalty`) and half that in
  healthcare access, so satisfaction and, over time, health fall
  (`ServiceCityLife.DeathcarePenalty`). Nobody waits more than 10 days
  (`Deathcare.MaxWaitDays`): then the family turns to the region
  (`Stats.Overdue`), and so do the kept ones.
- **Saved** in `services.deathcare` (docs/SAVES.md): the deceased waiting
  with their hearse calls, graves taken per cemetery, this month's
  cremations, totals. The buildings are read from the ECS by a hash (as the
  dispatcher), also before every hearse event, so a loaded game goes on alike.

Not yet: a family's choice between burial and cremation (the hearse's
building decides), graves freed after the years (Portuguese cemeteries
reuse graves after three to five years), a crematorium model, a deathcare
panel or a notification when every grave is taken, funeral trips of the
mourners, the hearses' cost per run, and deaths outside the home (the
homeless die where their household was last placed).

## Health: clinics, hospitals and ambulances (#289)

`core.europe-services` lists `services/health.lua` (written by hand, the
manifest line also by `Tools/assets/europe_services.py`). Two categories,
so a home has a family doctor and a hospital at once:

| Type | Category | Model | Capacity | Beds | Healthcare / quality | Ambulances | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `health.centre` Health centre | `health` | `core.europe-city/health-centre` | 12 000 residents | | 75 / 2 | | 160 000 | 3 500 000 |
| `health.clinic` Medical clinic | `health` | `core.europe-services/medical-clinic` | 8 000 residents | | 80 / 2 | | 190 000 | 4 500 000 |
| `health.hospital` District hospital | `hospitals` | `core.europe-city/hospital` | 120 000 residents (catchment) | 350 | 30 / 2 | 6 | 5 500 000 | 90 000 000 |

All are driven to (10 and 20 minute catchments). A type's `beds` (new,
`ServiceType.Beds`) are its beds at full staff, separate from its
capacity (the catchment). The rulesets name both categories: `health` and
`hospitals` are the state's in Portugal (SNS, INEM) and France (the
hospital trusts under the ARS, the SAMU), so they are built only in god
mode or by the scenario; the generic ruleset gives them to the
municipality.

**Healthcare.** The `healthcare` points of the clinic and the hospital
serving a home add up (at most 100), never below the region's 60
(`StubCityLife`): a health centre and a hospital give 100, a health centre
alone 75, a hospital alone the region's 60. Health drifts each month
towards what is normal for the age plus a fifth of the points over 50
(`HouseholdMonthSystem.Health`), and health sets the chance of dying
(`Demography.HealthMortalityPercent`). An **overcrowded hospital** (more
patients than beds) loses its points for the homes it serves, all of them
at twice full (`HealthRules.CrowdingPenalty`, in
`ServiceCityLife.HealthcareAccess`).

**Emergencies** (`HealthCare` and `HealthRules` in
`Core/Services/HealthCare.cs`, pure; `HealthSystem` in
`Simulation/Services/HealthSystem.cs`). Every morning each person (homeless
people aside) may need an ambulance today, from their own seeded draw:

- accidents, 79 per million a day at every age (`HealthRules.AccidentPpm`:
  of all 90, the road's 11 are the traffic's own crashes since #580, see
  DISASTERS.md "Road incidents");
- illness, by age (60 per million a day for children to 1 200 at 80 and
  over), times their health against their age (the life table's health
  factor, 40 to 400 %);
- heat or cold among people of 65 and over: twice the day's excess
  mortality (`WeatherEffects.HeatColdMortalityPercent`, #339) of their
  illness rate.

Together about 0.13 calls a person a year (INEM's rate). 15 to 35 % of
them, by cause and age, are life-threatening. Each happens at a random
time of the day; when it is due an ambulance is called
(`ServiceDispatchSystem.Of(world).Call(..., Emergency = true)`, category
`hospitals`, kind `health.emergency`, handler `AmbulanceHandler`). At the
faster paces one call in `TripSampling.SampleEvery` drives; the others take
the month's mean response time.

- **Response**: the time from the call to the ambulance's arrival
  (movement clock). Up to 8 minutes is full care, falling to 30 % at 30
  minutes. With no hospital with ambulances (`NoFleet`), or none free
  within 15 minutes (`Expired`), the region's ambulance comes in 20
  minutes (plus the wait) and takes the patient to the region's hospital.
- **Admission**: every life-threatening patient and 30 % of the others are
  admitted, to the ambulance's own hospital (or the one with most beds
  free) for 7 or 2 days; a full hospital takes them in a corridor (70 % of
  the care), the region's hospital gives 85 %. The rest are treated and
  sent home.
- **Outcome**: an emergency takes 25 health points (8 when not
  life-threatening); good care gives them back, so the points kept lost are
  the hit times what the care fell short of 100 %. A life-threatening
  patient cared for worse than the life table assumes (75 %) dies with
  0.4 % for each point short (about one in five at 30 %): those deaths
  come on top of the life table's. Outcomes are applied to the people the
  next morning (deaths give their job back and count in the population
  statistics).
- **Beds**: a hospital's beds are its type's times its staffing; the
  people of its catchment take 2.7 beds per 1 000 (planned care, chronic
  illness, births: Portugal's 3.2 beds per 1 000 at 85 %), and the
  emergencies admitted the rest.

**Hook for disease (#290).** `HealthSystem.CareOf(world)` is the
`HealthCare`: `Report(...)` adds an emergency (`EmergencyCause.Disease`;
the disaster response's hurt are `EmergencyCause.Disaster`, #359, critical
three times in ten) to be answered like any other, `SetExtraInpatients(source, patients)` puts
an outbreak's patients in the hospitals' beds (shared out by beds, saved),
and `Occupied`, `OccupancyBp` and `CityOccupancyBp` say how full they are.
The month's numbers are `Month` and `LastMonth` (`HealthStats`: calls,
answered by the city or the region, mean response, on time, admitted, in
corridors, deaths).

**Saved** in `services.health` (docs/SAVES.md). **Not yet:** no UI for
the calls, the beds or the month's numbers (the service building inspector
shows the hospital's catchment load, not its beds); no ambulance stations
apart from hospitals (no model; the air ambulance heliport, #221, is the
one other base); health centres have no waiting lists
(their capacity refuses whole homes, as every service); the homeless have
no emergencies; the floors are constants; outcomes do not yet raise
health above the person's level (treatment restores, it does not cure
chronic illness).

## Disease (#290)

Infectious disease on top of the health service (`Pathogen`,
`DiseaseRules` and `Epidemics` in `Core/Services/Disease.cs`, pure;
`DiseaseSystem` and `DiseaseSession` in
`Simulation/Services/DiseaseSystem.cs`). Coarse and deterministic: an SIR
model (shares of people infected and immune, in parts per billion, integer
arithmetic) per **neighbourhood** of 1 km × 1 km (`DiseaseRules.CellOf`),
stepped once a morning.

**Diseases** (`Pathogen`; saved with their rates, so an epidemic's own
survives a save):

| Id | R0 | Infectious | Immune for | Season | Brought in | Ill | Hospital / ambulance / deaths per million infections | Vaccine |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `flu` Influenza | 1.35 | 4 days | a year | ±40 %, peak in January | 300 per billion a day at the winter peak, none from April to September | 60 % | 1 500 / 250 / 80 | 50 % |
| `gastro` Gastroenteritis | 1.2 | 3 days | 180 days | ±15 % | none: from the environment (below) | 70 % | 600 / 60 / 10 | none |

**Spread.** New infections a day are the susceptible share times the
contact rate (R0 over the infectious days) times the infected share felt:
65 % that of the neighbourhood (home, the street, the local school), 35 %
that of the city (work, secondary school, shops: `CityMixPercent`). The
contact rate is scaled by:

- the **season** (`SeasonPercent`, a cosine through the year);
- **crowding**: people per home against 2.5, 70 to 160 % (households sharing
  a home crowd it);
- **clinics**: up to 15 % fewer where a family doctor (category `health`)
  serves every home (earlier diagnosis, advice to stay home);
- the **school holidays**: 90 %.

The **vaccine** takes the protected people out of the susceptible share.
Each season (from October) a person has the flu vaccine by their own draw:
70 % of the over-65s and 15 % of the others where a clinic serves the home,
40 % and 5 % where none does, and 15 points more of each during a
**vaccination campaign** (`SetVaccinationCampaignCommand`, needs
`services.level`, or `state.services` where the state runs the clinics;
`disease campaign on|off`).

A **waterborne** disease is also caught from the place: each point of its
**environmental risk** (`DiseaseRules.EnvironmentRisk`, 0 to 100, mean over
the neighbourhood's people) adds 20 infections per billion a day. The risk
is four times the sanitation hazard's health points (sewage backing up,
cesspits, dirty wells, floods), half the uncollected waste's nuisance
(#283), and the water: none under the bathing limit (100 ppm of raw sewage
in the `water-pollution` layer within 32 m of the home, #114), 10 at it, 40
from 2 000 ppm. People sleeping rough count 50. So gastroenteritis comes
in waves where the town is dirty and stays away where it is clean.

**Who is ill.** Each person has their own episodes of the disease's
infectious days (offset by person); in each, they are ill with the chance
of the neighbourhood's infected share times the symptomatic share (raised
for the unvaccinated by the share the vaccine protects, so the ill come to
that share) (`DiseaseRules.IsIll`). The ill make **no trips** that day
(`DayPlanSystem.KeepForIllness`: no work, school, shopping or outings;
children an ill parent takes to school stay home), counted as days off
work and school.

**What comes of a case** (on the first day of an episode,
`DiseaseRules.Outcome`): the rates are per infection, so per case they are
divided by the symptomatic share, and scaled by **severity**
(`SeverityPercent`): by age (30 % for children, 60 % for adults under 50,
150 % for infants and from 50, 500 % from 65, 1 200 % from 75, 2 500 % from
85) times their health against their age (the life table's health factor,
40 to 400 %: chronic illness makes disease dangerous).

- **Death**: the disease's fatality times severity times the **care**
  (`CarePercent`): 100 % at the region's 60 healthcare points, 70 % with
  full healthcare, up to 160 % with none, and up to half again while the
  city's hospitals are over full. These deaths come on top of the life
  table's (it holds an ordinary year); the person is removed, their job
  given back, and counted in the population statistics.
- Otherwise **an ambulance** (life-threatening): reported to the health
  service (`HealthCare.Report`, `EmergencyCause.Disease`), answered,
  admitted and cared for like any emergency (#289).
- Otherwise **a hospital bed** for the disease's stay: these patients take
  the hospitals' beds through `SetExtraInpatients("disease", n)`, so an
  outbreak fills the hospitals, crowds them into corridors and lowers the
  healthcare of the homes they serve.

**Chronic illness from the environment** lowers the health people drift
towards each month (`HouseholdMonthSystem.Health`): air pollution (#112),
the sanitation hazards, uncollected waste and uncollected dead (through
healthcare) were there already; living by polluted water adds up to 5
points (`DiseaseRules.WaterHealthPenalty`). Poorer health raises the
emergencies (#289) and the severity of every disease.

**Outbreaks.** When the people ill with a disease pass 0.5 % of the city,
a warning notification says so (`Epidemics.Announce`; again only after
they fell under 0.1 %).

**Hook for epidemics (#M9).** `DiseaseSystem.Of(world)` is the
`Epidemics`; `Seed(pathogen, x, z, people)` brings cases into a
neighbourhood (registering a new `Pathogen` with its own rates); they
count from the next morning. `SeedOutbreakCommand` does it as a command
(no office: the console's, the scenario's), and the console's
`disease seed <flu|gastro> <x> <z> [people]`. `Register` adds or changes a
disease; `Infected`, `Immune`, `InfectedPpb` and `Patches` say where it
is; `Month` and `LastMonth` (`DiseaseStats`) count infections, cases, the
most ill on one day, days off work and school, ambulances, admissions and
deaths. The `disease` console command shows them. `Totals(id)`
(`DiseaseTotals`) counts each disease's cases, deaths and most ill on
one day since it was registered (#353).

**Saved** in `services.disease` (docs/SAVES.md). The ill of the day are
worked out each morning from saved state (`DiseaseSession.IllToday`), not
saved. **Not yet:** no UI panel, map mode or info view for disease (the
console only); the campaign costs nothing; the vaccine is for flu only;
contacts at work and school mix the whole city alike, not by workplace or
school; the homeless have no emergencies (as #289); disease deaths are not
collected by the hearses (#291 collects the life table's); absences take
the trips away but the economy does not yet lose the day's work; no
heat-related illness beyond #289's emergencies.

## Epidemics (#353)

An epidemic is a new disease, a disaster (#342, docs/design/DISASTERS.md
"Epidemic"), run by the disease model above (`EpidemicRules`,
`EpidemicLog` and `Epidemic` in `Core/Services/Epidemic.cs`, pure;
`EpidemicDisaster` in `Core/Disasters/EpidemicDisaster.cs`; the morning's
part in `DiseaseSystem`). The scheduler sets one off about every 30
years at the realistic frequency (god mode's `disaster epidemic` at
will; the console's `disease epidemic influenza|cholera [severity 1-3]
[days]`, `StartEpidemicCommand`, chooses the type).

**The diseases** (`EpidemicRules.Strain`, its own `Pathogen` with id
`epidemic-<n>`, saved with its rates; varied a little by the world's
seed; no vaccine):

| Type | Spread | R0 | Ill | Ill for | Immune for | Hospital / ambulance / deaths per million infections, severity 1 / 2 / 3 |
| --- | --- | --- | --- | --- | --- | --- |
| Pandemic influenza (70 %) | person to person, ±20 % season | 2.0 / 2.4 / 2.8 (±0.1) | 65 % | 5 days | 3 years | 4 000, 800, 300 / 8 000, 1 600, 1 000 / 12 000, 2 400, 3 000 |
| Cholera (30 %) | through sewage and dirty water | 1.1 / 1.2 / 1.3 (±0.1) at a risk of 25 | 25 % | 5 days | 3 years | 30 000, 4 000, 2 000 / doubled / tripled |

Cholera's contacts follow the neighbourhood's **environmental risk**
(`Pathogen.RiskContactPercent`, 60 % for cholera:
`DiseaseRules.RiskContactPercent`): 100 % at a risk of 25, 60 % more for
each 25 points above and less below (40 % in a spotless town, 184 % at a
risk of 60). So cholera dies out where the sewers, the water and the
rubbish collection work and runs through the town where they do not.

**How it goes** (`EpidemicLog.Day`, each morning before the step):

1. **Reported**: the national health authority reports it spreading
   abroad; a critical notification says when it is expected (14 days
   from the disaster; 10 to 20 from the console) and what the city can
   do.
2. **Arrives** on that day: 20 cases per severity point of influenza in a
   neighbourhood drawn by its people, 10 per point of cholera in the one with the
   highest environmental risk (`EpidemicRules.StartCell`); a critical
   notification at the place. It waits while nobody lives in the city.
3. **Spreads** through the disease model: the ill stay at home, the
   severe go to hospital or need an ambulance, some die (by age, health
   and the care at home, as every disease); the hospitals fill and
   overflow into corridors, which lowers the care of the next cases.
   The outbreak warning (0.5 % ill) comes as for any disease.
4. **Over** once nobody is infected (or after two years): a notification
   with how many fell ill and died. The disaster ends with it; its toll is
   the dead.

**The response** (`EpidemicResponse`, `SetEpidemicResponseCommand`,
owned like the vaccination campaign by whoever runs the family doctors:
`services.level`, or `state.services`; the console's `disease response
none|advice|schools|lockdown`). Each level keeps the ones below it and
holds for every disease, flu and gastroenteritis too:

| Level | Contacts (`ContactPercent`) | Schools and universities | Outings | Shopping | Journeys to work |
| --- | --- | --- | --- | --- | --- |
| None | 100 % | open | 100 % | 100 % | 100 % |
| Public health advice | 85 % | open | 90 % | 100 % | 100 % |
| Schools shut | 85 %, and the school holiday's 90 % | shut (every day a school holiday; day care stays open for key workers) | 85 % | 100 % | 100 % |
| Lockdown | 50 %, and the school holiday's 90 % | shut | 15 % | 50 % | 55 % (key workers and those who cannot work from home; not those taking children to day care) |

The trips are kept or dropped in `DayPlanSystem`: the shut schools
through the school calendar the planner reads
(`DayPlanSystem.CalendarUnder`), outings and shopping by the same draws
as the weather's (`KeepForWeather`, the two shares multiplied), work by a
draw per person and day (`KeepForLockdown`). The city's other answers are
those of the disease model: clinics (fewer contacts), hospital beds and
ambulances (fewer deaths), and for cholera clean water, sewers and
rubbish collection.

**Saved** in `services.disease` (version 2): the response, each
disease's totals, cholera's risk contacts, and the epidemics (number,
type, severity, phase, disease, report, arrival and end days, starting
neighbourhood, totals, told, disaster id); the last eight that are over
are kept. A version 1 save has no response and no epidemics.

**Not yet:** the response costs nothing and has no say in opinion or
politics (a lockdown is not yet unpopular, nor does it need the council);
people working from home still produce (the economy does not lose the
day's work); no vaccine is developed during a long epidemic; outside
visitors and tourists keep coming; no panel or map mode (the console and
notifications only).

## Disaster response (#359)

Fire, police and health answer the disasters of M9 (docs/design/DISASTERS.md)
with the vehicles they already have, on the one dispatcher ("Service
vehicles" above): no fleet of their own, no parallel dispatch. Code:
`Core/Services/DisasterResponse.cs` (pure), `Simulation/Services/DisasterResponseSystem.cs`.
Tests: `Tests/EditMode/DisasterResponseTests.cs`.

- **Which disasters.** Once a second of the movement clock the system reads
  the disaster scheduler (`DisasterSession.Scheduler.Active`, #342): every
  disaster striking (`Impact`) or in its aftermath whose kind's hazards call
  for crews (water, shaking, fire, wind, ground, impact, ash; not an
  epidemic or a drought, which their own systems answer) is a *scene*
  (`DisasterScene`): its place and reach, its severity (0 to 10 000), the
  buildings needing search and rescue (every one its toll counts destroyed
  and one in four damaged, `RescuesFor`) and the people hurt. A disaster no
  longer listed (over, ended by hand) ends its scene.
- **Who is hurt.** When a scene is first seen and every game hour while
  the disaster strikes, each person at home where it hits
  (`Disaster.IntensityAt`; once it has stopped striking, the plain fall-off
  from its place by its severity) is hurt with a chance of the intensity
  squared times 4 %, half that when the city was warned (`Scheduler.Warn`,
  #357), by their own draw (world seed, disaster, person:
  `DisasterResponseRules.IsHurt`), once per disaster. Each is an emergency
  of the health service (`HealthCare.Report`, cause `Disaster`, critical
  three times in ten): an ambulance takes them to hospital and the outcome
  (lasting harm, death, a bed or the corridor) is the health service's
  ("Health" above). The first 200 of a disaster get an ambulance each; the
  rest are answered at the month's mean response time, as sampled
  emergencies are. The disaster's toll counts the hurt beyond what its kind
  reported (`Scheduler.Report`, `Toll.Injured`). A kind that takes its own
  dead and hurt from the households (`DisasterKind.CountsOwnCasualties`:
  the earthquake, tornado, tsunami, meteor, monster, river and coastal
  floods and dam breaks; issue #580,
  "Casualties" in [DISASTERS.md](DISASTERS.md)) makes its hurt emergencies
  itself, and the response draws none of its own for it.
- **Work.** Each service has work at the scene, in crew-seconds, which
  only grows while the scene lasts (`NeedSeconds`):

  | Service | Category | Work | Unit's shift | Most at once |
  | --- | --- | --- | --- | --- |
  | Fire and rescue | `fire` | 30 min at full severity, plus 15 min per building to search (at most 100) | 10 min | 8 |
  | Police: cordon, evacuation, traffic | `police` | (15 min + 5 min per 100 m of reach) times the severity | 15 min | 6 |
  | Health: triage on the scene | `hospitals` | 5 min per person hurt (at most 100) | 5 min | 8 |

  While the disaster strikes the police keep the cordon: there is always a
  shift more to do, so a car relieves the last one until it is over.
- **Units.** Each second the response keeps enough units called for the
  work left (one call per shift, up to the most at once): emergency calls
  (`disaster.fire`, `disaster.police`, `disaster.health`) to the scene's
  place, with the shift as the service time and 15 minutes to wait for a
  free vehicle. The dispatcher picks them as it picks any emergency: the
  nearest free vehicle, a helicopter when it gets there first (#221), blue
  lights and signal pre-emption on the way (#157). They compete with the
  city's other calls; the work of a shift counts when it is done.
- **The neighbouring towns.** A service the city has no fleet for, or whose
  calls expired unanswered, gets the neighbouring towns' crews 30 minutes
  after the disaster began; they work at two crew-seconds a second until
  the work is done. The city's own units are still called meanwhile.
- **Closing and quality.** Once the disaster is over and the work done (no
  unit still out) the scene closes with a quality, 0 to 10 000: for each
  service needed, weighed by its work, six tenths its arrival (full when
  the city's first unit got there within 8 minutes of the start, nothing at
  32 minutes; the neighbours' only, 2 000) and four tenths the share of the
  work the city's own crews did (`DisasterResponseRules.QualityBp`). The
  outcome (`DisasterResponseOutcome`) has the arrival of each service, the
  units called and the time taken; `DisasterResponse.Stats` the totals and
  the mean quality.
- **Politics.** A closed response to a disaster of at least 30 % severity
  goes to politics as a real failure (`PoliticsWorld.ReportFailure`,
  `FailureKind.DisasterResponse`, expected 7 000, actual the quality, at the
  scene): below 5 500 it is a scandal for the mayor's party
  ("Scandal: the response to the {0} was handled poorly"), the worse the
  bigger. Not in the scenario editor.
- **Saved** in `services.disaster-response` (docs/SAVES.md): the totals,
  then every scene by disaster id: the scene, when it opened, whether it
  ended, when who was hurt was last looked at and who was, and each
  service's work needed and done (the city's and the neighbours'), its first
  arrival, when the neighbours come, the units called and their jobs. After
  the service vehicles (545): jobs the loaded dispatcher lacks are dropped
  and called again.

The fires a disaster lights (an earthquake's, a wildfire's) are building
fires (`FireSystem.Ignite`, "Fire" above) and call their own engines.

**Not yet:** units go to the scene's centre, not to each building hit
(the ambulances go to each person's home); the work does not yet lower the
damage or the deaths beyond the ambulances' care (a quick search and rescue
saving those trapped would read `ServiceResponse.ProgressBp`); the deaths of
the hurt are counted by the health service, not in the disaster's toll; no
dedicated units (urban search and rescue teams, water rescue boats, the
civil protection) or mutual aid the player arranges; no panel of the
response (the console's `disaster` command lists the disasters); the city's
other calls are not held back while a scene needs units.

## Emergency shelters and evacuation (#358)

When an area is in danger its households are told to leave: they go, by
car or on foot through traffic, to a shelter or out of town, and come home
when the order is lifted. Pure rules and state: `Core/People/Evacuation.cs`
(`EvacuationLedger`, `EvacuationZone`) and `Core/People/EvacuationWarnings.cs`;
the system: `Simulation/People/EvacuationSystem.cs`; commands:
`Commands/EvacuationCommands.cs`; console: `evacuate`. Tests:
`Tests/EditMode/EvacuationTests.cs` (pure).

**Shelters.** `core.europe-services` lists `services/shelters.lua`: the
`civil_protection` category (the rulesets' `services.civil_protection`
entry, as the warning facilities of #357) and one type whose demand,
`evacuees`, serves no homes day to day:

| Type | Model | Demand | Places | Staff | Upkeep a month | Build |
| --- | --- | --- | --- | --- | --- | --- |
| `civil_protection.shelter` Emergency shelter | `core.europe-services/emergency-shelter` (32 x 23 m, two levels below ground) | `evacuees` | 400 people | 3 | 4 000 | 1 500 000 |

Other buildings open as shelters too, as Portuguese municipal emergency
plans use pavilions and schools: any type's `shelter = <people>`
(`ServiceType.Shelter`). The base game gives the primary school 150, the
secondary school 300 and the sports hall 400. A shelter's places
(`EvacuationLedger.ShelterPlaces`) count while the building is open, staffed
or not (cots and a roof); a closed one takes nobody, and those in it move on
to family. An emergency shelter's load (`ServiceBuilding.Load`) is the
people in it; the inspector shows "Shelter: n of m places taken by
evacuees" on every building with places.

**Orders.** An evacuation zone is one or more circles (a point and a
radius), why, who ordered it (`EvacuationSource`: the player, a warning, a
disaster, a script, with the source's id), from when and until when (or
until lifted), and who hears it:

- the player's order, `OrderEvacuationCommand(x, z, radius, hours)`
  (`services.level`; console `evacuate <x> <z> <radius> [hours]`): police and
  firefighters go door to door, everyone hears it; `LiftEvacuationCommand(id)`
  (`evacuate lift <id>`) lifts it, and any other;
- the city's warnings (#357): each step `EvacuationSystem` follows the
  game's warnings (`WarningSession.Centre.Active`; a test or a mod may hand
  it others through `EvacuationSystem.Warnings`) through
  `EvacuationWarnings.Follow`: a
  warning out (issued, or struck and still out) of a hazard people should
  leave for orders its area and the places a travelling hazard reaches (a
  dam break's valley, a tsunami's coast) evacuated: floods (`flood.*`), dam
  breaks, tsunamis, wildfires, volcanoes, landslides, meteors and the
  monster. Earthquakes, storms and tornadoes are sheltered from where people
  are, epidemics and droughts are slow: none. Under its sirens everyone
  hears the order; beyond them its alerts' share (`DisasterWarning.BroadcastBp`,
  40 %, 80 % with a civil protection centre). All clear lifts it; a warning
  zone lifted by hand is not ordered again for that warning. The people it
  moved go into the warning's disaster's toll (`DisasterToll.Evacuated`);
- any other code: `EvacuationSystem.Of(world).Order(zone, now)` with its own
  `EvacuationSource` and id, `LiftFrom(source, id, now)` when it is over.

**Who leaves, and where to** (`EvacuationLedger.Step`). At once after an
order or a lift, and every game hour while an evacuation is on, over the
city's housed households in id order:

1. Zones past their end are lifted. Households gone (left the city, died
   out, lost their home) are forgotten.
2. Evacuees of a lifted zone go home, unless their home is in another zone
   in force: a trip back from where they went, leaving within three hours
   (`ReturnWindowMinutes`). Those who had not left yet have their trip out
   called off. A shelter closed or pulled down, or now in a zone in force,
   sends those in it on to family (no trip).
3. Each household living in a zone in force and not yet told is told: it
   hears it at its home's reach (above), and of those who hear it 85 % leave
   (`ComplianceBp`; studies of flood and hurricane evacuations find 70 to
   95 % comply) and the rest stay at home. One draw keyed by the seed, the
   zone and the household. Those who leave go, 10 to 90 minutes later
   (packing, gathering the family), to the nearest open shelter with room for
   all of them outside every zone in force, straight-line distance, else by
   the nearest road out of the map outside every zone (the economy's road
   links that carry people) to family and friends beyond, else to family in
   town without a trip.

**Trips.** `EvacuationSystem` turns each trip out into one
`TripPurpose.Evacuation` trip of the whole household (the head drives,
with a car if it has one; to the shelter as a `Leisure` place with the
building's id, or out of town as an `Outside` place with the link's id),
and each trip back into a `Home` trip, merged into the day's schedule in
departure order (the trips already handed to traffic stay; the households
leaving have the rest of their day dropped), so evacuations jam the roads
like rush hour. At faster paces a sample is driven, as every other trip.
While away, a household plans no trips (`DayPlanSystem`,
`KeepForEvacuation`). Disasters counting casualties ask
`EvacuationSystem.IsAway(world, household, now)`: gone from home, out of
harm's way.

**From the HUD** (issue #615).

- **A warning's notice** has an **Evacuate** button when a warning not yet
  over, of a hazard people leave for, starts where the notice points
  (`EvacuationNotices.For`; a notice keeps only its place). It orders the
  warning's whole zone, area and path (`EvacuateWarningCommand`): the
  player's order, heard by everyone, until lifted (the all clear does not
  lift it). The warning then orders no zone of its own, also after the player
  lifts theirs. While the zone is under an order, the warning's or the
  player's, the button reads **Lift the evacuation**; an evacuation's own
  notice offers the same. A storm surge's notice offers **Evacuate the low
  coast** (`EvacuateCoastCommand`). Only the newest notice about a place
  shows the button; without `services.level` it is greyed.
- **The Evacuation tool** (City group, `EvacuationTool`, `EvacuationHud`):
  drag a circle from its middle. The panel says how many people and
  households live there and are not yet under an order, about how many would
  leave, the shelters out of danger and their free places
  (`EvacuationPreview`, an estimate by the rules below); choose
  until lifted, one day or three, and confirm (the button or Enter). It lists
  the orders in force, each with the people told to leave, Go to and Lift.
  While it is on, the zones in force are outlined in red and each shelter is
  marked: green with its free places, red when it stands in danger.

**Notices.** "Evacuation ordered" (critical) once a zone's households are
told, with how many went to shelters, elsewhere, and stayed; "Evacuation
lifted" when they go home.

**Saved** in `people.evacuation` (docs/SAVES.md): whether a step is
pending, the totals, every zone in force and the latest 16 lifted (circles,
reach, sirens, times, counts, whether announced), and every evacuee (zone,
people, left or stayed, shelter or road out, where to, when it leaves).
The trips are saved with the people's schedule. Deterministic: households
in id order, shelters and roads out by id, draws keyed by seed, zone and
household.

Not yet: shelters' supplies, cost per night and staff called in; a
household's satisfaction and income while away (it keeps its job and its
mood); people away from home when the order comes (at work, at school)
drive from home as if they were there; households told after the first
step of an order (moving in later) are not added to the disaster's toll;
the storm surge's own evacuation
(`EvacuateCoastCommand`, #345) going through the ledger; transit or buses
for those without a car (they walk, or the stand-in carries them); special
needs (care homes, hospitals); a map mode of the zones outside the tool;
zones drawn as other shapes than a circle; the homeless in the zone.

## Civic buildings, social care and worship (#436)

`core.europe-services` `services/civic.lua` makes the models nothing placed
before into services the player places from the services menu, each with its
staff. None of the three categories is in the rulesets' `services` tables, so
each is the municipality's (a category the ruleset does not name is).

| Service | Model | Serves | Effects |
| --- | --- | --- | --- |
| `civic.town_hall`, the municipality's seat | `core.europe-city/town-hall` | the whole town (20 km, 30 min drive), 120 staff | quality 3 |
| `civic.library` | `core.europe-city/public-library` | 20 000 residents within 15 min walk, 18 staff | leisure 30, quality 3 |
| `social_care.care_home` | `core.europe-services/care-home` | 15 000 residents within 12 min drive, 75 staff | healthcare 15, quality 3 |
| `worship.church`, `.chapel`, `.mosque`, `.synagogue` | `modern-church`, `small-chapel`, `mosque`, `synagogue` | 1 500 to 6 000 residents within a walk, 1 to 6 staff | worship 60 to 70, quality 2 |

Places of worship have small upkeep and building costs: their congregations
keep them up. The `worship` effect is the one religious households look for
(`ServiceCityLife`); `leisure` sends households' leisure trips to the library
as to parks. Not yet: one town hall per municipality (the game does not stop
a second one), and the town hall as where the council meets in the politics
model.

## Extension points, by later issue

| Issue | Extends |
| --- | --- |
| #278 placement tool | Done: the services menu, `ServiceTool`, `ServiceBuildingPresenter` and the service building inspector (above) |
| #280 coverage by travel time | Done: `TravelTimeReach` in `ServiceBuildings.Reach`, the "Service coverage" map mode. Left: transit as a mode, congestion and time of day, per-effect maps |
| #281 service vehicles | Done: "Service vehicles" above. Garbage (#283), police (#285), fire (#288), ambulances (#289), hearses (#291) and post (#296) declare `vehicles`, make calls and register handlers |
| #283 garbage | Done: "Garbage" above, and rounds in "Service vehicles" |
| #284 waste facilities | Done: "Waste facilities" above. Another sink goes in `WasteCollectionSystem.Of(world).Sinks` (after `WasteFacilities`, or before it to take loads first); a new facility kind is a `WasteFacilityKind` and its routing in `WasteFacilities.Accept` |
| #157 signal pre-emption | Done: reads `ServiceDispatcher.IsEmergency(agent)`; docs/design/TRAFFIC.md "Junctions" |
| #221 heliports and helicopters | Done: "Helicopters and heliports" above. Any service flies its vehicles with `flies = true`; the air ambulance and police air support use it |
| #357 warning systems | Done: warning facilities are service types with a `warning` table (sensors, sirens, a civil protection centre), category `civil_protection`, in `core.europe-services/services/warning.lua`; they serve no homes. See "Warning systems (issue #357)" in [DISASTERS.md](DISASTERS.md) |
| #290 disease | Done: "Disease" above. The epidemic disaster (#353, done: "Epidemics" above) seeds its own `Pathogen` through `EpidemicLog` |
| #359 disaster response | Done: "Disaster response" above. Fire, police and ambulances answer the scheduler's disasters on the dispatcher; the hurt are health emergencies; the quality goes to politics |
| #282 permissions | Done: `services.build`, `services.level`, `state.services` by owner (`ServiceOwnership`); levels per category (`ServiceLevels`). A per-category permission (`services.build.health`) would go in `ServiceOwnership.BuildPermission` |
| #295 sports venues and events | Done: "Sports venues and events" above. A venue type lists `events`; `SportsEventSystem` adds their crowds to the day's trips. Left: visitors from outside as traffic, fixtures and prices set by the player, a pool model |
| Other services (parks, education, police, courts and prisons, post, garbage, fire, deathcare, health: done, above) | Ship a `services/*.lua` in their package with categories and types; read their own effect names with `Score`; add systems for what is beyond coverage (vehicles, collections, crime, fires). Education (done, #292, above) reads the place by level and its quality (`ISchoolPlaces`); higher education (done, #293, above) the same for students |
| #298 private alternatives | Done: private schools, clinics and security firms are firms of the economy households subscribe to by income; their effects sit alongside the public services' (docs/ECONOMY.md, "Private services") |
| Staff from the job market | Turn `Staffed` into real jobs through `IJobMarket`; `StaffingBp` becomes filled jobs over staff |
| Rulesets | Change baselines and weights (`ServiceCityLife.QualityWeightPercent`) per ruleset; the services department's overrun rule |

## Not yet

- Staff hired from the job market (above).
- A building is served or refused whole: a site with more clients than a
  building's room left goes to the next building, never split.
- The quality and healthcare floors are constants, not ruleset settings.
- Catchments by travel time are free flow on foot or by car: no public
  transport mode (#117's transit graph could serve it), no congestion,
  time of day, turn bans or flooding; and the map mode shows a category's
  reach, not each effect or the capacity left.
- A building whose type is missing (package removed) keeps its key but
  loses its type id on the next save.
