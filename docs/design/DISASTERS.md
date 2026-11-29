# Disasters design

How disasters work (milestone M9): the scheduler that sets them off at the
frequency chosen when the game started (issue #342), god mode's trigger
(issue #343), and the API every disaster kind, warning, evacuation,
response and damage system builds on. The list of disasters and what each
ties into is in [ENVIRONMENT.md](ENVIRONMENT.md) "Disaster list".

**The API below is stable** (decided 28 November 2026): kinds and the
systems around them were built against it at the same time. Add to it;
do not rename or change what is here without changing every user.

Code: `Assets/OpenSkylines/Core/Disasters/` (plain C#, namespace
`OpenSkylines.Core.Disasters`, linked into the .NET tests) and
`Assets/OpenSkylines/Simulation/Disasters/` (the session, the system, the
save section, the built-in map features). Command:
`Commands/DisasterCommands.cs`. Console: `UI/Console/DisasterConsole.cs`.
Tests: `Tests/EditMode/DisasterSchedulerTests.cs`.

## The pieces

| Type | What it is |
| --- | --- |
| `DisasterKind` | One kind (an earthquake). Abstract class, stateless: id, name, rate, where, timings, footprint, callbacks. |
| `DisasterRegistry` | The kinds by id. `DisasterRegistry.Default` finds every concrete `DisasterKind` with a parameterless constructor in the game's assemblies by itself. |
| `Disaster` | One disaster: kind, severity, place, origin, phase and its times, warned, toll, the kind's `Data`. |
| `DisasterScheduler` | The game's disasters: the seeded hourly draws, `Start`, the phases, `Warn`, `Report`, the history, events, saving. Pure. |
| `DisasterSite` | What the map offers: bounds and spots of each feature (coast, river, dam, fault...). Rebuilt once a game day by registered builders, at the day's first step; saved with the disasters, so a game loaded mid-day keeps the day's site (issue #537). |
| `DisasterEvents` | Static event every scheduler raises: subscribe from any system. |
| `DisasterSession` (Simulation) | The open game's scheduler (`DisasterSession.Scheduler`), its site, its settings from the setup and ruleset, generic notices. |
| `DisasterSystem` (Simulation) | Steps the session each simulation step on the calendar clock. |
| `TriggerDisasterCommand` (Commands) | God mode's trigger: any kind, any severity, at a place or where the kind picks. |

## Kinds

A disaster is a subclass of `DisasterKind`. Put the pure model in
`Core/Disasters/<Kind>.cs` (or next to the system it ties into) and the
Unity side (water bodies, fires, buildings) in `Simulation/Disasters/`.
It only has to exist: the registry finds it. Override what you need:

```csharp
public sealed class EarthquakeKind : DisasterKind
{
    public override string Id => DisasterIds.Earthquake;            // "earthquake"
    public override string Name => Translations.Mark("Earthquake");
    public override DisasterHazard Hazards => DisasterHazard.Shaking;
    public override double YearlyRate => 1d / 50;                    // damaging quakes a year, realistic
    public override IReadOnlyList<string> Needs => new[] { DisasterFeatures.Fault };
    public override long ImpactMs(double severity) => DisasterTime.Minute;
    public override void OnImpact(Disaster d, DisasterContext ctx) { /* shake: damage, fires, chained tsunami */ }
}
```

| Member | Default | Meaning |
| --- | --- | --- |
| `Id` | (required) | Stable, saved. Use the ids in the table below. |
| `Name` | (required) | English, `Translations.Mark(...)`; `Disaster.Name` translates it. |
| `Hazards` | `None` | Flags: `Water`, `Shaking`, `Fire`, `Wind`, `Ground`, `Impact`, `Ash`, `Disease`, `Dryness`. Damage picks its curves by them. |
| `YearlyRate` | 0 | The frequency weight: disasters a year at the realistic frequency (1), where allowed. 0 never happens by itself. |
| `GodModeOnly` | false | Only by hand (the giant monster). |
| `Needs` | none | Map features, any one of which the map needs for it to happen by itself. |
| `MaxActive` | 1 | Natural ones of the kind at once. |
| `AllowedAt(site)` | any of `Needs` | Override for finer rules. |
| `RateAt(site)` | `YearlyRate` if allowed | Override to scale with the place (more coast, more risk). |
| `DrawSeverity(ref random)` | u^2.5 | Severity 0 to 1; small common, big rare. Map it to your own scale (magnitude, depth). |
| `TryPlace(site, severity, ref random, out place)` | a weighted spot of the first needed feature, else anywhere | Where it happens. |
| `LeadTimeMs(severity)` | 0 | The warning phase: how long before it strikes it can be foreseen at best. |
| `ImpactMs(severity)` | 1 hour | How long it strikes. |
| `AftermathMs(severity)` | 7 days | How long its aftermath lasts. |
| `RadiusM(severity)` | 300 to 3 000 m | How far it reaches when the place does not say. |
| `IntensityAt(d, x, z, nowMs)` | severity, smooth fall-off to the radius, while striking | 0 to 1 at a point now: what damage, evacuation and response read. Override with the real footprint. |
| `PostsOwnNotices` | false | Else the session posts a plain notice per phase. |
| `OnScheduled / OnImpact / OnStep / OnAftermath / OnOver(d, ctx)` | nothing | The disaster's life, main thread. `OnStep` runs each step while it strikes or in its aftermath. |
| `WriteData / ReadData(d, ...)` | nothing | Saves `d.Data` in a block of its own (a removed kind's block is skipped). |

`DisasterContext` gives the callbacks `Scheduler`, `NowMs`, `ElapsedMs`,
`Site` and `Random(d, salt)`, a deterministic stream for that disaster at
that minute.

Kinds are stateless: keep per-disaster state in `d.Data` (saved by
`WriteData`), and state of the kind across disasters in your own save
section.

### Ids

Reserved ids (`DisasterIds` has them as constants):

| Id | Disaster | Issue |
| --- | --- | --- |
| `flood.river` | River flood | #344 |
| `flood.coastal` | Coastal flood, storm surge | #345 |
| `earthquake` | Earthquake | #346 |
| `wildfire` | Wildfire | #347 |
| `storm` | Storm, thunderstorm | #348 |
| `tornado` | Tornado | #349 |
| `landslide` | Landslide | #350 |
| `drought` | Drought | #351 |
| `tsunami` | Tsunami | #352 |
| `epidemic` | Epidemic | #353 |
| `volcano` | Volcanic eruption | #354 |
| `meteor` | Meteor | #355 |
| `monster` | Giant monster (god mode only) | #356 |
| `dam.break` | Dam break (built in here, on `DamSafetySession.Break`, #401) | #342 |

Ids are saved: never change one once a kind has shipped.

## Map features

`DisasterSite` holds the map's bounds and, per feature, spots with a
weight (and a target id). Built in (Simulation/Disasters/DisasterSiteBuilders.cs):

| Feature | Spots |
| --- | --- |
| `coast` | Land next to the sea, on a coarse grid of the terrain against the sea level. |
| `river` | The river reaches' midpoints, weighted by mean flow. |
| `dam` | Finished dams, at the wall, target id the dam's id, weighted by the volume held. |
| `slope` | Steep cells of a coarse grid (above 25 %). |
| `people` | The map's centre while the city has buildings. |

A disaster that needs another feature registers a builder once (a static
constructor or its system's `OnCreate`):

```csharp
DisasterSite.RegisterBuilder("earthquake.faults", site => { foreach (...) site.Add(DisasterFeatures.Fault, x, z, weight); });
```

Builders run in name order, read saved state only (never the camera or
the frame), and add spots in a fixed order: the picks depend on it.

## The scheduler (issue #342)

- **Frequency.** `Settings.Natural` is `GameSetup.Disasters == On`;
  `Settings.Frequency` is `GameSetup.DisasterFrequency` (0.1 to 5, 1 =
  realistic) times the ruleset's `disasters.frequency`; `KindFactor` is
  the ruleset's `disasters.kinds[id]`. A kind's rate here is
  `RateAt(site) * Frequency * KindFactor(id)` a year
  (`DisasterScheduler.YearlyRate(kind)`); 0 when disasters are off and for
  god-mode-only kinds.
- **Draws.** Once per game hour per kind: the chance is
  `1 - exp(-rate / 8766)`, drawn from a stream keyed by (world seed,
  `StreamId`, the hour, a hash of the kind's id). So the draws do not
  depend on update order, frame rate, pace or which other kinds exist; a
  saved and loaded game draws the same disasters. A long calendar jump draws
  at most a year of hours.
- **Limits.** At most `MaxActive` natural ones of a kind and
  `MaxNaturalAtOnce` (3) natural ones in all. By-hand and chained ones are
  not limited.
- **Switches per kind** (issue #765). `GameSetup.DisasterKinds` holds a
  percent per kind (`DisasterChoices`; "id=percent" lines, only those not
  100; saved in `core.game`, older saves have every kind as usual). The
  percent multiplies the kind's rate (and the hourly chance of a
  rain-triggered landslide). 0 is never: not drawn, not chained
  (`Start` refuses a chained one, so a quake brings no tsunami or slide and a
  storm no tornado or surge), no landslide from rain; wildfires off also
  means a building fire's sparks light none, with no fire danger notices,
  and dam breaks off means no dam fails by itself
  (`DamSafetyWorks.NoFailures`). A kind set off by hand (god mode, the
  Break dam command) or by a script still happens, and so do the hazards
  that are not disasters of this scheduler (ordinary illness, weather).
  Chosen on the new-game screen ("Which kinds", the choices never, rarely
  25 %, less often 50 %, as usual, more often 200 %, very often 400 %; dam
  breaks only never or as usual; god-mode-only kinds are not offered) and in
  a game in the toolbar's City group, **Disasters and ruins**
  (`UI/Hud/DisasterHud.cs`, `CityOptionsHud`), which also turns natural
  disasters on or off and sets how often. Changes are `SetDisastersCommand`
  and `SetDisasterKindCommand` (`game.pace`); those already coming run
  their course.
- **Severity and place** are drawn from a stream keyed by the new
  disaster's id (`DrawSeverity`, `TryPlace`).
- **Start** is the one entry point:
  `Scheduler.Start(kindId, severity, place, origin, nowMs, out reason, causeId)`;
  severity `double.NaN` draws one, a null place lets the kind pick. A kind
  sets off a chained disaster with `ctx.Scheduler.StartChained(d, "tsunami", s, place, ctx.NowMs)`.

## Phases

`Warning` (the lead time) → `Impact` → `Aftermath` → `Over`, at the times
on the disaster (`ImpactMs`, `AftermathMs`, `OverMs`). A phase of length 0
is passed straight through, callbacks and events included, in order. Over
disasters leave `Active` for `History` (the last 32). `Scheduler.End(id, now)`
ends one early.

## Events and hooks

Every change raises a `DisasterEvent` (`What`, `Disaster`, `NowMs`, `Toll`)
to the scheduler's `Raised` and the static `DisasterEvents.Raised`, after
the change, in order, on the main thread. A subscriber that starts a
disaster or reports a toll gets those events after the current ones.

| `What` | When | Who listens |
| --- | --- | --- |
| `Scheduled` | Made, in its warning phase | warnings (#357): start the lead time |
| `Warned` | `Scheduler.Warn(d, now)` was called | evacuation (#358), notices |
| `Impact` | It strikes | damage (#360), response (#359), notices |
| `Aftermath` | It stopped striking | response, rebuilding |
| `Over` | It is over | rebuilding, recovery funds, news |
| `Toll` | `Scheduler.Report(d, toll, now)` added to its toll | news, politics (`ReportFailure`, `FailureKind.DisasterResponse`) |

What the other M9 systems use:

- **Warnings (#357).** During `Warning` the time left is
  `d.ImpactMs - now`; a warning facility that sees it calls
  `Scheduler.Warn(d, now)` (sets `d.WarnedMs`). No lead time (a quake)
  means no warning unless the system has its own early detection.
  Dams' warning plans (`DamSafety.WarningPlan`) are the dam break's own.
  Done: "Warning systems (issue #357)" below. `WarningSystem` follows
  every disaster, puts its warning out the lead its kind gets before the
  impact and calls `Warn` then; ask `WarningSession.ReachAt(x, z)` who was
  warned where, and how long before.
- **Evacuation (#358).** The zone is where `d.IntensityAt(x, z, now)` (or,
  before impact, the radius `d.RadiusM` around `d.Place`) is above the
  shelter threshold; report people moved with `Toll.Evacuated`. Done as
  shelters and evacuation (docs/design/SERVICES.md "Emergency shelters and
  evacuation"): `EvacuationSystem` follows the warnings out
  (`WarningSession.Centre.Active`), evacuates their area and path, and
  reports the people moved to the warning's disaster (`Toll.Evacuated`), for floods, dam breaks, tsunamis,
  wildfires, volcanoes, landslides, meteors and the monster; a kind may
  order its own zone with `EvacuationSystem.Of(world).Order(zone, now)`
  (`EvacuationSource.Disaster`, its id) and lift it with `LiftFrom`. A
  kind counting casualties asks `EvacuationSystem.IsAway(world, household, now)`.
- **Response (#359).** Dispatch to `d.Place` and to buildings that
  `IntensityAt` hits; report injured and deaths in `Toll`. Done in
  `DisasterResponseSystem` (docs/design/SERVICES.md "Disaster response"):
  it reads `Active` once a second, sends fire, police and ambulances on the
  service dispatcher, makes the people `IntensityAt` hurts health
  emergencies, adds the hurt beyond a kind's own count to `Toll.Injured`,
  and reads `Toll.Destroyed` and `Damaged` for the search and rescue. A
  kind may report its own `Toll.Injured`; the response then counts the
  larger.
- **Damage (#360).** At `Impact` and each step, sample buildings and
  networks against `IntensityAt` with the curves for `Kind.Hazards`; a
  kind with its own damage (flood depth curves, #241) reports it itself.
  Report `Damaged`, `Destroyed`, `CostCents`.
- **The look (#391).** A building with a `CityDamage` record shows it
  until repaired: fire among the causes scorches it (a charred shell once
  destroyed), water leaves mud and a tide line
  (`DamageMarks.WithDisaster`, docs/ASSETS.md "Degradation"). The view
  reads the records through `Presentation.Buildings.DamageView.Disasters`
  (a `Func<World, CityDamage>`, by default `DisasterDamage.City`).

## Damage, rebuilding and recovery funds (issue #360)

One damage model for every disaster: a kind damages a building, a road
or a network line by a **severity** (thousandths of it ruined) and a
**cause** (`DisasterHazard` flags); the city keeps one record per damaged
thing until it is rebuilt, pays for it a day at a time, and the state's
recovery fund refunds part of the city's bill after a calamity. **This
API is stable too**: add to it, do not change it.

Code: `Core/Disasters/Damage.cs` (pure: `CityDamage`, `DamageRules`,
`RecoveryRule`), `Simulation/Disasters/DisasterDamage.cs` (the entry
points on entities, the daily system, the save section). Tests:
`Tests/EditMode/DamageTests.cs`.

### Damaging things (call these from a kind)

All on the main thread (a kind's `OnImpact` / `OnStep`, a system), with
the world's `EntityManager`; each returns a `DamageOutcome` (or, for an
area, a `DamageSummary`) whose `Toll` is what to `Report` to the
scheduler. Pass the disaster's id (`d.Id`) so the losses add up to it;
0 makes hits of the same cause within 7 days one event.

```csharp
using OpenSkylines.Simulation.Disasters;

// One thing, by its entity: a building, a service building, a road segment (roads and tracks) or a utility line.
DamageOutcome o = DisasterDamage.Hit(em, entity, 600, DisasterHazard.Shaking, d.Id);

// A disaster that tracks the share of a thing it has ruined so far (a tornado): raise, never add.
DisasterDamage.Hit(em, entity, 800, DisasterHazard.Wind, d.Id, raise: true);

// An area: intensity 0..1000 at the centre, smooth fall-off to the radius, scaled per thing by its vulnerability to the cause.
DamageSummary s = DisasterDamage.At(em, x, z, radiusM, 1000, DisasterHazard.Impact, d.Id, DamageTargets.All);

// Any footprint: the intensity (0..1000) at each thing's point, e.g. from the kind's IntensityAt.
DamageSummary s2 = DisasterDamage.Where(em, (px, pz) => (int)(d.Kind.IntensityAt(d, px, pz, now) * 1000), d.Kind.Hazards, d.Id);
ctx.Scheduler.Report(d, s2.Toll, ctx.NowMs);
```

- Severities **combine** as independent shares (`DamageRules.Combine`:
  500 then 500 is 750) with damage not yet repaired; `raise: true` takes
  the larger instead. Below 50 on a whole thing nothing is recorded.
- `DamageRules.VulnerabilityPermille(target, hazards)` is how much of an
  area blow's intensity reaches each kind of thing (wind 1200 on lines,
  100 on roads; shaking 1000 on buildings, 900 on lines; water 700 on
  buildings, 800 on roads; ash 400 on roofs; disease and dryness 0).
  `Hit` takes the severity as given: a kind with its own curves (quake
  fragility, EF gusts) uses that.
- Reading damage: `DisasterDamage.StateOf(em, entity)`,
  `DisasterDamage.RecordOf(em, entity)`, and the pure
  `DisasterDamage.City` (`CityDamage`: `Record(target, id)`, `Records`,
  `Events`, `EventOfDisaster(id)`, totals, `Revision`). Every damaged
  entity also carries a **`DamageMark`** component (`State`, `Cause`,
  `SeverityPercent`, `RepairedPercent`), kept in step each day and at
  each blow, for the views (#391) and inspectors. Presentation sets
  `DamageView.Disasters = w => DisasterDamage.City`.

### Damage states

| State | Severity | Building | Service building | Road segment | Utility line |
| --- | --- | --- | --- | --- | --- |
| `Intact` | below 50 | | | | |
| `Damaged` | 50 to 399 | condition falls; still lived and worked in | open | repair works, half the road at a time | carries |
| `Unusable` | 400 to 899 | emptied: households evicted, firm premises gone (as abandoned) | closed | closed for the works | cut: the network solve skips it |
| `Destroyed` | 900 and up | the same, rebuilt from the ground up | closed | closed | cut |

A building's condition (`BuildingCondition`, #269) falls to what the
damage leaves of its condition before the first blow
(`DamageRules.ConditionAfter`), so it also lets worse and burns more
readily (#288).

### Rebuilding over time

- **Assessment** first (`DamageRules.AssessDays`): a line 1 day, a road 2,
  a service building 7, a building 14 (60 when destroyed: permits, insurers).
- **Work days** (`DamageRules.RepairDays`): a line 1 to 14; a road 3 plus
  up to some 57 per 100 m; a building 20 plus up to 340 (about a year
  destroyed), a little more for a big one. The damage left falls in step
  with the work done (`SeverityLeft`).
- **Cost** (`DamageRules.RepairCostCents`): the damage's share of the
  thing's value, plus 10 % to clear the ruins of a destroyed one. Value:
  a service building's build cost, else 1 200 a m² of floor, 1 500 a
  metre of road (five times on a viaduct), 200 a metre of line.
- **A building that goes** (demolished by the player, an area bulldoze, an
  expropriation or a dam's clearing, redeveloped, cleared as a ruin, dug
  out by a meteor) has its record dropped at once
  (`DisasterDamage.BuildingGoing`, issue #819): the repair stops, what was
  paid stays paid (and counts for the state's refunds), the rest is not
  owed; the event keeps the loss it recorded. A repair never changes a
  building coming down, and a save from before drops such a record on
  loading.
- **Who pays**, a day at a time (`Instalment`): the city for roads,
  lines, service buildings and municipal housing, on the budget lines
  `damage:buildings`, `damage:roads` and `damage:networks`; a day it
  cannot afford (`MunicipalBudget.CanAfford`) the work waits. Private
  owners pay theirs from their account (`BuildingOwner`) and the work
  goes on.
- **Done**: the building is as before the disaster (as new, renovated
  that year, when it was destroyed) and brought back if it was emptied
  (new premises for firms); a service building reopens; road works end;
  a line carries again. A building renovated, rebuilt or replaced by its
  owner meanwhile (#269, #270), or demolished, leaves the records. Days
  missed at high speed are caught up (up to 60 at once).
- Re-damage while it is repaired: the blow combines with the damage
  left, and the repair is planned again from there.

### Repair priority (issue #767)

The player chooses what the city repairs first: nothing (the default, every
repair at once), roads, utility lines, public buildings or city housing
(`CityDamage.Priority`, `SetRepairPriorityCommand`, `services.level`; the
**Repairs** panel in the toolbar's City group, which also lists what each
kind still needs). While any of the city's repairs of that kind are under
way (assessed and not done):

- they work **two days a day**, each day paid, so the same cost in about
  half the time;
- they are **paid first**, so when money is short they go on and the rest wait;
- the city's **other repairs go on every other day** (the crews moved).

With nothing of that kind under way, everything else goes at its usual
pace. Assessment times do not change, and owners repair their own buildings
in their own time.

### Recovery funds (by ruleset)

A damage **event** (`DamageEvent`, one per disaster) adds up its losses:
the city's repairs and the owners'. When they reach the ruleset's
`MinLossCents` the state declares a **calamity**; from then, once
`DelayDays` have passed and every 30 days after, it refunds the city
`PublicShareBp` of what it has spent on the event's repairs (budget
income `recovery:<id>`), and pays owners `PrivateAidBp` of theirs
(counted on the event; owners are outside the city's budget). The last
settlement comes once the last repair is done. The rule is the fiscal
profile's `recovery` table (`core.economy/economy/fiscal.lua`):

```lua
recovery = { id = "fem", name = "Municipal emergency fund", min_loss = 500000,
             public_share = 0.6, private_aid = 0.2, delay_days = 90 },
```

| Ruleset | Fund | Least loss | City's repairs refunded | Owners' aid | Delay |
| --- | --- | --- | --- | --- | --- |
| any (`*`) | Disaster recovery fund | 1 000 000 | 50 % | none | 60 days |
| Portugal | Municipal emergency fund (FEM) | 500 000 | 60 % | 20 % | 90 days |
| France | Solidarity grant for local authorities (DSEC) | 250 000 | 40 % | none (insurers, CatNat) | 120 days |

Rounded game values in the spirit of each country's scheme, not its
exact terms. A profile without a `recovery` table gets the default; one
whose shares are both 0 gets no help.

### Saving the damage

`disasters.damage` save section (`DamageSaveSection`, order 610, version
3, `CityDamage.Write`): the next event id, the last day stepped, the
totals, every event, every record by (kind, persistent id), whether
"Repairs on hold" was said (2) and the repair priority (3). The marks,
the cut lines and closed services are worked out again on reading. A
save without it has no damage.

### Not yet

- Building fires (#288) and flood water in buildings (#241) keep their
  own charging and repair paths; a disaster that floods uses the flood
  curves for the water inside and this model for what the water breaks
  (roads washed away, buildings destroyed).
- Pipes and cables in road modules (only drawn lines are cut), and
  bridges' own condition (#153), are not hurt through it.
- The player cannot order single things or places first (only a kind,
  "Repair priority" above), nor pay to speed repairs up, nor see the damage
  events in a panel: notices, the Repairs panel's backlog and the budget
  lines tell them.

## Casualties (issue #580)

The dead and hurt of a disaster are people taken from the households, not
expected numbers. Code: `Core/Disasters/Casualties.cs` (pure:
`CasualtyChance`, `Casualties`, `BuildingCasualties`),
`Simulation/Disasters/DisasterCasualties.cs` (`DisasterCasualties.Take`,
`TakePeople`, `InBuildings`, `BuildingHits`, `SpotOf`). Tests:
`Tests/EditMode/DisasterEffectsTests.cs`.

- **Where people are** (`PeopleWhereabouts`, `DisasterCasualties.SpotOf`).
  Each person is first placed by the time of day, by their own draw for
  each ten minutes (world seed, `WhereaboutsStream`, the ten minutes, the
  person: the same for every disaster then). On working days (Monday to
  Friday) a worker is at their job's place (`Person.Work`) through the eight
  hours from their shift's start (85 %; 10 % out, 5 % at home), half of
  them on the way in the hour either side; a pupil or student at school
  (`Person.School`) from 8:30 to 16:00 (90 %); otherwise people are at home,
  97 % at night (22:00 to 7:00) and 70 % by day, the rest out. Of those
  out, a share by the time of day is **out of doors** (`Whereabouts.Outdoors`,
  `PeopleWhereabouts.OutdoorsShare`, by the same person's next draw): 60 %
  at the rush hours (7:00 to 9:30, 16:30 to 19:00), half at night, 40 % by
  day and 30 % in the evening, each placed evenly within 400 m of home
  (`OutdoorsOffset`, the next two draws). The rest out are inside somewhere
  else and not found by a blow on a building or a point. People out of
  doors are found where they stand: by the flood water, the tsunami, the
  meteor's blast and the monster's feet as anyone there; beside a building
  a blow damages they take a quarter of the chances inside it
  (`BuildingCasualties.InTheStreetShare`: glass, tiles and facades in the
  street; the earthquake), all of them by a building a tornado wrecks
  (flying debris, `BuildingHits.OutdoorsShare`). Rounded shares, not
  the trips the traffic runs: the agents' positions are not read.
- **The chances.** A kind gives each spot its chances (`CasualtyChance`:
  the share who die, and of those who live the share hurt), from its own
  physics. Buildings a blow damages use `BuildingCasualties.At(severity)`,
  HAZUS's indoor rates by damage state simplified: a few in a thousand hurt
  in a damaged building, about one in a hundred in one out of use, and in a
  collapse 1.5 % killed and 15 % hurt. A blow on what is already damaged
  draws only for what it adds (`CasualtyChance.Beyond`, `Between`), so
  aftershocks and a tornado's stronger gusts come to the whole. The
  buildings a blow damaged (`BuildingHits`) are found by the building for
  people at home and by the footprint for people at work or school there.
- **The draws.** Each person not evacuated
  (`EvacuationLedger.IsAway`), where they are, by their own draw, keyed by (world seed, the
  kind's stream, the disaster, the person and a salt telling one disaster's
  blows apart), households in id order: the same game takes the same people
  on every machine and after a load. A share who got out of the way first
  (a tsunami's warning) is drawn the same way.
- **The dead** leave their households and jobs, count in the population's
  deaths and wait for the hearses (`DeathcareLedger.Died`); households left
  empty go. **The hurt** are emergencies of the health service
  (`EmergencyCause.Disaster`, the first 200 of a blow with an ambulance of
  their own) and are marked hurt at the response's scene when it has one.
- **Who uses it** (`DisasterKind.CountsOwnCasualties`; the disaster response
  then draws no hurt of its own for them): the earthquake (each building it
  damages, by the severity it added; an early warning spares a quarter of
  the injuries), the tornado (by the share of each building it destroyed
  and the share warned, `TornadoDamage.ChanceBetween`), the tsunami (where
  each station's largest wave stands, by the depth at home,
  `ITsunamiCasualties`), the meteor (its own tables) and the monster (what
  each pass treads on), and the river floods, coastal floods and dam breaks
  ("Flood water and people" below). Landslides, storms and the rest still
  have the response's hurt (#359), and no dead.
- **Not yet:** people out inside somewhere else (a shop, a friend's) are
  not counted, and those out of doors stand round their home, not on the
  traffic's trips; patients in hospital and visitors from outside the city are not counted;
  people at work in a building are found by its footprint, so a job's place
  just outside the footprint misses it.

## Flood water and people (issue #580)

Code: `Core/Disasters/FloodHazard.cs` (pure: `FloodHazard`, `FloodPlain`,
`FloodExposure`), `Simulation/Disasters/FloodPeopleSystem.cs`
(`FloodPeopleSystem`, `FloodPeopleSession`, `FloodPeopleSaveSection`).
Tests: `Tests/EditMode/DisasterEffectsTests.cs`. Once a calendar hour:

- **The water's speed and danger.** At a point, the flood depth raster's
  water (`FloodDepthSession`: river floods, high waters and storm surges,
  dam breaks; a street's rain is too shallow to count) runs at Manning's
  velocity over a built-up plain, v = d^⅔ √S / 0.06 (the slope taken
  between 0.0002 and 0.05, at most 5 m/s). **Where the river flood model
  knows the water's own flow** (`FloodFlowField`, worked out each hour
  stepped: the square of each flood place, `RiverFloodStation`, of a
  stretch over its banks), S is the water surface's fall along the river
  (between the stretch's neighbouring places) and the speed is no more than
  the flow over the banks spread across the wet width at the flood's level
  could carry (continuity, v ≤ (Q − Q_bankfull) / (W × d),
  `FloodHazard.VelocityFromFlowMs`). **Beside each station of a dam
  break's wave** (`DamBreakWave`) the water runs at the wave's own speed
  (`DamBreakPlanner.WaveSpeedMs`, 4 m/s) times the share of the station's
  depth standing there (`FloodHazard.DamBreakVelocityMs`): fastest at its
  height, slowing as it goes down. **Over a storm surge's coast** (a coastal
  flood striking: its place, out to its radius plus the stations' 1.5 km)
  the water spreads at the front's speed, the surge's own rise (its height
  over its rise time; nothing while it stands; its height over its fall
  time as it goes, `FloodHazard.SurgeLevelRateMs`) over the ground's slope
  there (`FrontVelocityMs`, at most 5 m/s). Where squares overlap the
  nearest centre wins. Elsewhere (other high waters) the ground's slope,
  read 8 m either side, stands in. The hazard rating is FD2320's (Defra and the Environment Agency):
  HR = d × (v + 0.5) + DF, the debris factor 0.5 from 0.25 m and 1 from
  0.75 m; classes low (below 0.75), danger for some, for most (from 1.25),
  for all (from 2).
- **People.** From "danger for some" up, each person where they are
  ("Casualties" above) is drawn (FD2321's Risk to People, simplified):
  2 × HR in a hundred hurt, times the vulnerability (half for the warned:
  a river flood warning out, or the city's warnings reaching the place), and
  of those 2 × HR in a hundred drowned. A person is drawn again in the same
  flood only for what deeper or faster water adds (`FloodExposure`: the
  worst rating each was drawn for, the event open while dangerous water
  stands and three days after). The toll goes to the oldest river flood,
  coastal flood or dam break disaster striking or in its aftermath (they
  count their own casualties, `CountsOwnCasualties`); a notice "Caught in
  the flood" six hours apart at most. While a tsunami's water stands, the
  tsunami counts its own and this does nothing.
- **The plain cleared on a river-flood warning.** Each stretch the river
  flood model warns of or floods gets its own evacuation zone (#358,
  `EvacuationSource.Warning`, id −(1000 + the stretch)): circles every
  400 m along it, each as wide as the ground on the wider side stays below
  the river's surface plus the rise twice the bankfull flow would bring plus
  half a metre (`FloodPlain`, at least 50 m, at most the stretch's flood
  radius). Door to door (everyone hears it) with two hours of warning or
  more, else by the alerts' 40 %. Once per flood: a zone the player lifts
  is not ordered again. Lifted when the flood is over.
- **Saving**: `disasters.flood-people` (see SAVES.md); the zones are the
  evacuation's.
- **People in cars on flooded roads**: a car or bus on a lane under water
  too deep for it stalls there and its occupants are drawn by the depth
  ("Road incidents" below); they count with the flood and its notice.
- **Not yet:** the water's own flow for high waters that are not a coastal
  flood disaster (the ground's slope stands in); a real fluid model (the
  speeds are each model's own rounded ones); the coastal flood's own
  evacuation is its kind's (#345).

## Road incidents (issue #580)

Traffic has crashes, and vehicles stall in flood water. Code:
`Core/Traffic/RoadIncidents.cs` (pure: `RoadIncidentRules`,
`RoadIncidentLog`), `Simulation/Traffic/TrafficSim.Incidents.cs` (the
traffic's side, with small hooks in the step, the movement, lane changes,
queue jumps and road edits), `Simulation/Traffic/TrafficSystem.Incidents.cs`
(the people), `Simulation/Traffic/RoadIncidentsSaveSection.cs`. Tests:
`Tests/EditMode/DisasterEffectsTests.cs`. On the player's roads only (not on
a demo grid; off in a bare `TrafficSim`), once a second of the movement clock:

- **Crashes.** Each lane with cars, vans or lorries on it is drawn once,
  keyed by (world seed, `RoadIncidentRules.Stream`, the tick, the lane),
  never by entity order: the expected incidents of its moving vehicles in
  the second, 2 per million vehicle-kilometres on a dry road at 50 km/h,
  with the square of the speed (nothing under 2 m/s, at most 6 times),
  times 1 + 10 × the share of speed the lane's snow, ice or ash takes
  (the lane's snow loss, which counts the ash: 6 times at half the speed
  lost) and times 1 + 3 × what the weather takes (rain, fog). The vehicle
  hit is drawn by its share, in the lane's order. How bad, by its speed
  (Nilsson's power model, rounded): a quarter of crashes at 50 km/h hurt
  someone (with the square of the speed, 5 % to 60 %), a tenth of those
  badly (with the cube), a tenth of those kill.
- **Stalls in flood water.** A car or bus on a lane under water it could
  not drive through (`TrafficNetwork.IsFloodedFor`: the street flood
  water, rain or the flood depth raster) stops there.
- **The lane blocked.** A stopped vehicle stands where it stopped, moved
  every tick at nought (a vehicle on its free run is caught where it has
  got to): those behind queue at it or change lanes round it (it changes
  none, asks for no turn, and no bus jumps the queue past it), and route
  costs follow the lane's measured speed. A crash with nobody hurt drives
  on after 15 minutes; a hurt one is towed away (its trip given up) after
  35, a bad one after 60, a deadly one after 120; a stall 30 minutes after
  the water falls below what it could drive through. Vehicles taken off
  some other way (a gridlock, a bulldozed road) end their incident.
- **The people.** A household's car trip (`HouseholdTraffic.TryTravellerOf`)
  carries its own traveller in the first seat and members of the same
  household in the others (each seat by its own draw among those not yet
  drawn). Any other vehicle (a van, a lorry, a bus, a trip the households
  did not send), or a seat the household cannot fill, carries residents out
  now ("Casualties": out, or out of doors), each seat by its own draw keyed
  by (world seed, the stream, the incident, the seat), households in id
  order, never one evacuated or already drawn in that step; a seat whose
  sixteen tries find nobody is a visitor and not counted. A crash's victims once: one hurt; two hurt, one
  critically, in a bad one; one killed and one hurt critically in a deadly
  one. The hurt are health emergencies where the vehicle stands
  (`EmergencyCause.Accident`), the dead leave their households and wait for
  the hearses. A stall's occupants (a car's driver and, one time in three,
  a passenger; ten on a bus) are drawn each time the water over it deepens,
  for what the deeper water adds (`FloodHazard.InVehicle`: nothing under
  0.3 m, where a car starts to float, a bus 0.2 m later; 2 % drowned and a
  tenth hurt at 0.6 m, a tenth drowned and a fifth hurt at 1.2 m, a quarter
  drowned from 2 m); they count with the flood (`FloodPeopleSystem.CaughtInVehicles`:
  the flood's toll and the "Caught in the flood" notice) and the hurt are
  the flood's emergencies (`EmergencyCause.Disaster`).
- **Police and a notice.** A crash with someone hurt calls the police
  through the services' dispatch (`PoliceDepartment.Report`: a minor
  incident, a serious one for a bad or deadly crash); the ambulances come
  for the hurt. A bad or deadly crash puts out a notice ("Serious road
  crash", "Fatal road crash", the camera to it), at most one an hour in
  each square kilometre (`RoadIncidentLog.NoticeDue`, saved).
- **The health service's accidents split.** `HealthRules.TotalAccidentPpm`
  (90 a million people a day) is the road's (`RoadAccidentPpm`, 11: some
  4 000 hurt a million a year, rounded, which the traffic's crashes now
  draw: about 2 per million vehicle-km, a quarter hurting someone, at
  some 30 km a person a day) and the rest (`AccidentPpm`, 79: falls, at
  work, at home, sport), which the health service still draws itself, so
  road crashes are not counted twice.
- **Drawn** (`Presentation/Traffic/TrafficPresenter.Wrecks.cs`): a crashed
  vehicle stands skewed across its lane (12 to 28 degrees, its side by its
  id), and every stopped one flashes amber hazard lights at its corners
  twice a second.
- **Saving**: `traffic.incidents` (see SAVES.md), after the traffic; on a
  road edit the incidents of the vehicles put back on the new lanes go on.
- **Not yet:** a bus's own riders (ten residents stand in); crashes in the
  summed flows beyond the municipality; a crashed car's model damaged.

## Accident blackspots (issue #683)

The **Accident blackspots** map mode (`UI/Hud/AccidentOverlay.cs`, drawn by
`AccidentSpotsView`) shows where the road incidents above happen. The
incident log keeps the last 2,000 crashes and flood stalls after their
vehicles are gone (`Core/Traffic/AccidentHistory.cs`, `AccidentBlackspotTests`;
saved with the incidents), so the oldest make way and a street made safer
fades from the map in time. Incidents within 40 m of a spot's first one
belong to it, a junction and its approaches. Each spot is a disc, wider and
redder the more it has seen: one incident (yellow), two or three (orange),
four or more, a **blackspot** (red); a dark centre marks a death. The legend
counts the incidents, the deadly crashes and the blackspots, and ends with what
helps (`LensHelp`): crashes grow with speed, snow, ice and bad weather.

A save made before the history reads with none: the map fills in from then.
**Not yet:** rates against each road's traffic (a busy road gathers more
incidents than a quiet one just as safe), a list with Go to, the spots of a
road since removed being dropped, and incidents on the summed flows beyond
the municipality.

## Drought (issue #351)

Water sources dry up and fires become more likely. Code:
`Core/Disasters/Drought.cs` (the model, `Drought`), `Core/Disasters/DroughtDisaster.cs`
(the kind `DroughtDisaster`, id `drought`, and `DroughtSession`, the game's
one drought), `Simulation/Disasters/DroughtSystem.cs` (the monitor's
system, its notices and the `disasters.drought` save section). Tests:
`Tests/EditMode/DroughtTests.cs`.

**The event: a dry spell.** When the kind strikes, a blocking high sets
in over the whole map for its impact: 150 days at severity 0 to 540 at 1,
dryness 0.6 to 0.95 (`Drought.SpellDaysFor`, `SpellStrengthFor`). The
weather reads it through `SkySession.Settings` (`ClimateSettings.DrynessOn`,
see [SKY.md](../SKY.md)): far fewer and lighter wet days, clearer and warmer
dry ones. Natural ones come about once in twelve years at the realistic
frequency in a climate with 800 mm of rain a year, more often in drier
ones (`Drought.SpellsPerYearFor`, 0.6 to 1.6 times). No warning phase
(nobody sees a drought coming: the warning systems leave it out); the
aftermath lasts 90 days. Ended early, the spell breaks up over 20 days.

**The warning: the monitor.** Every hour's rain goes into `Drought`; each
day is weighed against the climate's normal for it, in two exponential
windows, about three months (an e-folding time of 60 days) and about a
year (180 days). Each ratio adds a share of
the window's normal yearly rain to both sides (half for the short window,
a tenth for the long), so a dry season with little rain due is no drought
(a rainless Lisbon summer stays at none, a rainless winter is a warning).
The level is declared as a water authority would:

| Level | Three months | And the year |
| --- | --- | --- |
| Watch (dry spell) | under 75 % | |
| Warning | under 62 % | |
| Severe | under 50 % | under 80 % |
| Extreme | under 38 % | under 65 % |

A level is lifted only once the ratios are 10 points above its thresholds,
and the year alone keeps a drought in force (severe while it is under
75 %, a warning under 90 %, `Drought.KeptLevel`): the dry summer after a
dry winter does not end a drought, the rain coming back does.
Ordinary weather that runs dry is declared the same way, spell or not:
twenty simulated years of Lisbon give a few warnings and a severe drought
or so, as Iberia had in 2005 and 2012 (`DroughtTests`).
Notices: a dry spell (notable), a drought warning (warning), severe and
extreme droughts (critical) as each is first reached; easing; and the end
of a drought that reached a warning, with its length, worst level and the
rain over it.

**The damage** goes through the systems that already follow the rain:
the soil dries and the rivers fall (`RiverFlow`), the reservoirs with
them (`Dams`, whose own drought warning and days of supply then show),
river and reservoir intakes and hydropower give less, crops wilt (their
dry days, `FarmFields`) and irrigation asks more of the reservoirs. On top,
by the level:

- Rivers from beyond the map bring less: their season times
  `Drought.EdgePermille` (from a watch, the mean of the two ratios, never
  under 25 %), in `RiverFlowSession.EdgePermille`, which the rivers, the
  stand-in river producers and dams without river lines read.
- The aquifer misses its recharge: from a warning, the normal rain times
  the three months' shortfall (`MissedRechargeDeciMmPerHour`) lowers the
  map-wide rise from rain (`GroundwaterField.MissRecharge`); the water table
  falls under its natural level and wells give less, coming back over
  months once it rains.
- Fires: `Drought.Strength` (0, 0.25, 0.5, 0.75, 1 by level) is the drought
  the wildfire danger reads (`FireRisk.Danger`, #347).

**The response.** The drinking water policy (#397, `rationing`): under
the automatic policy a severe drought brings restrictions and an extreme
one severe restrictions, wherever the city's water comes from
(`Drought.CallsFor`, taken with what the reservoirs call for); the player
may still set the policy off or restrict earlier. Keeping reservoirs
fuller (`dam <id> target`), drinking water first in a dam's order, deeper
intakes and wells, and irrigation from reservoirs are the city's other
answers. The `drought` console command shows the monitor.

**Still to do:** a toll for the drought (crop losses and water not
supplied counted as `CostCents`); a drought map mode and a panel; dying
street trees and parks; water bought from neighbours.

## Epidemic (issue #353)

`EpidemicDisaster` (`Core/Disasters/EpidemicDisaster.cs`, id `epidemic`,
hazard `Disease`, needs `people`, about one every 30 years at the
realistic frequency) is a new disease run by the disease model (#290):
the model, its response and its numbers are in
[SERVICES.md](SERVICES.md) "Epidemics". As a disaster:

- **Scheduled**: influenza (70 %) or cholera, severity 1 to 3 from the
  drawn 0 to 1 (`EpidemicRules.SeverityOf`); the epidemic is started in
  the world's `Epidemics.Outbreaks` (`EpidemicDisaster.Diseases`, set by
  the disease system) and saved there; the disaster's `Data` is its
  number. The national health authority's report warns at once
  (`Scheduler.Warn`); #357's warning facilities do not apply
  (`WarningRules.Applies`).
- **Warning**: 14 days, while it spreads abroad; the city can prepare
  its response.
- **Impact**: from the first cases until it has died out (at most two
  years); `OnStep` reports its dead as `Toll.Deaths` and ends the
  disaster when the epidemic is over. Ending it by hand
  (`disaster end <id>`) stops the epidemic: nobody is infected any more.
- No footprint (`IntensityAt` is 0): nothing for damage, evacuation or
  the scene response; the health service (ambulances, beds) answers its
  cases. Its own notices come from the disease system.

## Coastal flood and storm surge (issue #345)

A storm's wind and low pressure raise the sea (the surge) on top of the
tide, and the low coast floods. Code: `Core/Disasters/CoastalSurge.cs`
(the climate `SurgeClimate`, `SurgeForecast`, the disaster's state
`CoastalSurge`, `CoastStations`), `Core/Disasters/CoastalFlood.cs` (the
kind `CoastalFloodKind`, id `flood.coastal`, hazard `Water`, needs
`coast`, and the `ICoastalFloodWorld` it acts on),
`Simulation/Disasters/CoastalFloodSession.cs` (the game's world, its
notices and the `disasters.coastal-flood` save section),
`Commands/CoastalFloodCommands.cs`, `UI/Console/CoastalFloodConsole.cs`.
Tests: `Tests/EditMode/CoastalFloodTests.cs`.

**How often and how big.** The annual largest surge is Gumbel
(location, scale); storms from a threshold come as a Poisson process with
exponential excesses of the same scale (peaks over threshold), so
`StormsPerYear = exp((location - threshold) / scale)` and the largest of a
year's storms is the Gumbel again. Rough fits to gauge statistics:

| Climate | Usual year | Once a century | Storms worth watching a year |
| --- | --- | --- | --- |
| `Atlantic` (the default; Iberia, France) | 0.45 m | about 1 m | 1 |
| `NorthSea` (the German Bight) | 1.9 m | about 3.5 m | 1 |
| `Enclosed` (the Mediterranean; maps with under 0.3 m of tide) | 0.3 m | about 0.65 m | 1 |
| `None` | | | 0 |

The kind draws the surge from the climate (`DrawSeverity`); severity 0 is
the threshold and 1 the ten-thousand-year surge (`SurgeOf`, `SeverityOf`).
It lasts 12 to 36 hours (a third rising, a fifth at its height, the rest
falling), so its peak may meet high or low water. The `surge climate`
console command (`SetSurgeClimateCommand`, ungoverned like
`StartHighWaterCommand`) sets another climate, saved.

**The warning.** Surge models see a storm three days out (the lead time,
72 hours). Forecasts come at 72, 48, 24, 12, 6 and 3 hours before the
water, each the true surge plus an error of 0.05 m + 0.004 m per hour of
lead (one standard deviation, a draw of its own keyed by the disaster and
the forecast). The forecast peak is the highest predicted tide while the
surge is at its height plus the forecast surge, compared with where the
coast floods (the lowest doorstep within reach of the place) and the
lowest flood wall or levee crest there:

| Warning | When |
| --- | --- |
| Watch | the peak within 0.5 m of flooding |
| Warning | the land floods (over the doorsteps, and over the defences where there are any) |
| Severe | over a defence's crest, or a metre over the land |

A warning calls `Scheduler.Warn` and closes every open gate of the flood
walls and levees in reach (once; opened again in the aftermath). Notices:
watch, warning, severe (with advice to evacuate), lifted. Nobody living
near, or defences high enough, means no notices at all.

**The event and its damage.** At impact Waterworks' storm surge high
water (issue #38) raises the sea at up to twelve stations along the coast
near the place (coast spots 1 km apart within its reach, each seeded at
the open sea within 300 m and spreading at most 1.5 km), on top of the
tide as it moves. Flood walls and levees hold, are overtopped or breach
by Waterworks' rules; the `Flood` bodies are what flood damage (#241)
charges buildings and streets for and what the flood depth layer (#123)
shows. `IntensityAt` is the flood depth at a point (2 m is 1). In the
aftermath the toll is reported: the buildings flooded and the damage of
the flood under way (`FloodDamageSession.Event`), the shelter paid, the
people evacuated.

**The response.** Warned people move what they can: the share of a
building's damage saved by the warning's lead (the "Day curve" of the
Multi-Coloured Manual, Penning-Rowsell and others): 2 % with an hour, 4 %
with two, 7 % with four, 10 % with eight, 12 % with half a day or more,
3 points more when evacuated; streets save nothing (`FloodDamage.Step`'s
`savedPermille`, while the flood strikes). `EvacuateCoastCommand`
(`services.level`; console `surge evacuate [id]`) sends the households
living below the forecast peak plus half a metre within reach to shelters
until the water has gone, at 30 a person a day
(`disasters:evacuation` budget line). `surge` shows the climate and the
floods coming.

**Storms and sirens.** A windstorm on a coast (#348, `StormSystem`) sets
one off as a chained disaster at the storm's severity: it then comes
`ChainedLeadMs` (6 hours) after, not three days, and the forecasts due by
then are issued at once. The warning system (#357, `WarningSystem`)
announces it like any disaster; once the forecast warns
(`Scheduler.Warn`) the sirens in reach sound at once.

People left in deep water: "Flood water and people" (issue #580).

**Still to do:** temporary barriers (sandbags, demountable walls); sea level rise under
climate change raising the climate's location; a panel for the forecast
(the `surge` console command and the notices show it).

## River flood (issue #344)

Code: `Core/Terrain/RiverFloods.cs` (pure: `RiverFloodDesign`,
`RiverFloodReach`, `RiverFloodStation`, `RiverFloodSurge`, `RiverFloods`),
`Simulation/Utilities/RiverFloodSession.cs` (`RiverFloodSession`,
`RiverFloodSaveSection`, the kind `RiverFloodDisaster`), the depth raster
`Core/Terrain/Layers/FloodDepth.cs` (#123, design/LAYERS.md "Flood depth").
Tests: `Tests/EditMode/RiverFloodTests.cs`.

Rivers flood by themselves, from the weather, whatever the scheduler does:
the river flow model (#393, MAPS.md "River flow") turns heavy rain on the
map into high flows, and each time it moves on (every 3 game hours) every
stretch's flow is set against its **bankfull flow**, the 2-year flood
(Leopold, Wolman and Miller), worked out as a spillway's design flood is
(`DamFloodDesign`): the mean flow times the index flood ratio of the land
upstream (the part beyond the map's edge counted from what its river
brings) times 0.9. The mean is the one the channel is shaped by: it starts
at the stand-in climate's (200 mm of runoff a year) and follows the flows
over about five years, so a wetter map gets bigger channels. Over bankfull
the water rises as a wide channel's does by Manning (depth as flow^0.6)
from the channel's depth at bankfull (0.27 Q^0.3 m, Leopold and Maddock),
at most four times that depth or 8 m.

**The event.** The first time a stretch goes over its banks stations are
laid out along it every 400 m; each becomes a `Flood` body in the play-time
water at the river's own surface plus the rise, held between two lines
across the valley halfway to its neighbours (so the surface steps down the
river like a model's cross-sections) and reaching 30 times the river's
width to either side (400 m to 1.5 km). Flood walls and levees hold it
below their crests and are overtopped and breached by Waterworks' rules
(#38); the depth raster has it. Back within its banks a stretch's bodies
go at once (`PlayWater.RemoveMany`). The flood is over when every stretch is
back within its banks and no warning stands.

**Its damage.** Flood damage (#241) charges buildings whose ground floor
and doorstep the water's surface stands over and streets under 10 cm or
more, from the raster; traffic closes and slows the lanes and junctions
under it (`StreetWater.SetFlood`).

**The warning.** A stretch is warned of when its flow passes 80 % of
bankfull and is rising, when what comes in from above will pass bankfull,
or when the stretch above it floods; the warning stands while the flow
stays over 70 %. Its lead is the hours until the rise passes bankfull at
the rate it rises, or the travel time down the stretch (1 m/s). Notices:
the first warning of a flood (with the hours), the first stretch over its
banks (with the rise), the end (stretches flooded, the highest rise); a
flood from upstream on its way. The river gauges' warning warns the
disaster (`Scheduler.Warn`).

**The response.** On the first warning of a flood every open gate of the
flood walls and levees is closed and opened again when it is over
(`RiverFloods.CloseGates`, `SetFloodResponseCommand`, console `riverflood
gates on|off`); traffic stays off the flooded roads by itself.

**The disaster** (`flood.river`, `RiverFloodDisaster`): a flood coming down
from beyond the map after heavy rain upstream, about once in ten years
where there is a river (`YearlyRate` 0.1, needs `river`). Severity 0 is the
10-year flood, 0.5 the 100-year, 1 the 1 000-year at the stretch nearest
its place (`ReturnYears`); it comes in as extra water into that stretch
(`RiverFloodSurge`, a triangle over one to three days, peaking at 40 %),
which the rivers carry down. Warning phase: the water rising to its peak;
impact: the peak passing and the plain draining (two days more);
aftermath a week. `IntensityAt` is the flood depth (2 m is 1); its toll
the flood damage charged meanwhile. It posts its own notices. God mode:
`disaster flood.river [severity] [x z]`.

**Saving:** `utilities.river-floods` (SAVES.md); the disaster's data block
holds the stretch and the flood damage counted so far.

The water's speed and hazard rating, the people caught in it, and the
evacuation of the plain on the warning: "Flood water and people" (issue #580).

**Still to do:** temporary defences (sandbags, demountable
walls); the river lines drawn wider in flood; rain on land with no river
line ponding; the rivers' own channels and banks from the terrain rather
than the drawn surface.

## Volcanic eruption (issue #354)

Code: `Core/Disasters/Volcano.cs` (pure: `VolcanoScale`, `LavaField`,
`VolcanicAsh`, `VolcanoEruption`, `VolcanoVents`, `VolcanoKind`),
`Simulation/Disasters/VolcanoSession.cs` (`VolcanoSession`,
`VolcanoSystem`, `VolcanoSaveSection`). Console: `volcano`
(`UI/Console/VolcanoConsole.cs`). Tests: `Tests/EditMode/VolcanoTests.cs`.

**Where.** Only where the map has a volcano: the `volcano` feature
(builder `volcano.vents`) is every summit of volcanic ground
(`GeologyUnit.Volcanic`, from the geology layer, so a real map's basalt and
tuff count) on a 250 m grid that stands above the volcanic points of the
5 × 5 around it by 20 m or more, weighted by that relief. About one
eruption in 25 years at the realistic frequency (`YearlyRate` 0.04). God
mode sets one off anywhere (`disaster volcano [severity] [x z]`).

**Size.** The severity (drawn uniformly) is read as a place in the shares
of eruptions by Volcanic Explosivity Index (Smithsonian GVP: VEI 0 12 %,
1 30 %, 2 43 %, 3 11 %, 4 4 %); `VolcanoScale.SeverityOf(vei)` gives the
severity of a size for god mode. By VEI 0 to 4:

| | VEI 0 | 1 | 2 | 3 | 4 |
| --- | --- | --- | --- | --- | --- |
| Unrest (the warning phase), days | 2 | 4 | 7 | 12 | 20 |
| Eruption (the impact phase), days | 4 | 6 | 9 | 14 | 10 |
| Lava, m³/s | 4 | 6 | 9 | 12 | 5 |
| Ash column, km | 0.3 | 1 | 3 | 8 | 15 |
| Ash by the vent, mm/h | 0.02 | 0.3 | 1.5 | 5 | 12 |
| Ash reach downwind, km | 1 | 4 | 10 | 25 | 50 |
| Evacuation zone (`RadiusM`), km | 1.5 | 2 | 3.5 | 6 | 10 |

The last 30 % of the eruption wanes (lava and ash falling straight to
nothing); the aftermath is two weeks of cooling and clearing.

**Warning.** The unrest raises the alert levels (the USGS colours): yellow
at once, orange halfway through, red a day before it erupts, each a
notice from the volcano observatory. At orange the city is warned
(`Scheduler.Warn`), which the evacuation (#358) and the warning centre
hear; the evacuation zone is the radius around the vent before it erupts,
then `IntensityAt`: 1 on lava, the ash falling there against what brings a
roof down in a day, and a quarter of the eruption's strength inside the
zone. A VEI 3 or bigger sets off a volcanic earthquake as it erupts
(chained `earthquake`, magnitude 4.6 and up, at the vent).

**Lava** (`LavaField`): a 192 × 192 grid of 25 m cells (4.8 km) around the
vent, a cellular automaton like the hazard models (MAGFLOW, SCIARA): the
vent's rate poured into its cell, molten lava above a 1 m yield passing to
the four neighbours in proportion to how much lower their surface is (at
most half the steepest drop, a cell's spare in about 5 minutes), setting
over four days (a thin skin in six hours). In sub-steps of 2 minutes,
cells in index order, so it is the same everywhere. The lava is written
into the terrain as it spreads (`Terraformer.Deposit`, free, in steps of
25 cm); what it buries (75 cm or more) is destroyed through the damage
model (`DisasterDamage.Where`, ground and fire: buildings, services,
roads, lines). Once the disaster is over the set lava 1 m or thicker
becomes volcanic geology (the geology layer's overrides) and the grid is
dropped.

**Ash** (`VolcanicAsh`): each hour a footprint of a near-vent fall all
round and a plume downwind that widens and thins with distance (longer
in stronger wind; after Suzuki and Tephra2, much reduced) adds to the
saved number layer `volcanic-ash` (mm on the ground, 64 m cells) and
raises the air pollution field to 400 µg/m³ per mm an hour (health and
land value read it). The deposit is washed, blown and swept away by half
in about two weeks (two days in rain). Roofs under 100 mm are hit at 250,
under 300 mm at 1000 (they come down), each level once, through the
damage model's vulnerability to ash.

**Airports** (with #220): an airport is shut while ash falls on it
(0.005 mm/h), while 1 mm lies on its runways, or, while a VEI 3 or bigger
erupts, along with the whole airspace (`AirTraffic.Shut`): no arrivals,
parked planes stay, waiting ones hold; planes on the approach land.
Notices when they shut and open again.

**Ash on the ground** (issue #580), worked out from the `volcanic-ash`
layer each hour stepped (and after a load at the first step):

- **Roads**: traffic slows as on snow (`VolcanicAsh.RoadSpeedLossPermille`,
  the larger of snow's and ash's counting, `VolcanoSession.AshSpeedLossPermilleOf`):
  a tenth from 0.5 mm, half at 10 mm (skidding, the markings hidden), seven
  tenths from 50 mm; and the speed it takes makes crashes likelier ("Road
  incidents": six times at half the speed lost).
- **Fields**: a crop in the ground loses condition for each hour ash lies
  on it (`VolcanicAsh.CropLossPermillePerHour`, `FarmFields.Spoil`): nothing
  under 1 mm, 1.5 ‰ an hour a millimetre more, lost at once under 100 mm.
- **Water supply**: a surface intake (river, lake, reservoir; not a well)
  treats less with ash lying round it (`VolcanicAsh.IntakeOutputPermille`:
  all under 0.5 mm, none from 20 mm, shut to be cleaned), counted with the
  polluted intakes.

**Fertile soil later** (issue #580): the ash washed and ploughed in each
hour (what the ash layer loses) weathers into the soil:
`SoilFertility.WeatherAsh` adds 0.002 of fertility a millimetre to the
saved `soil-volcanic-ash` layer (at most 0.25), which the fertility now adds
(`SoilFertility.Combine`), so the crops of the following seasons grow
better; it falls by half in 30 years, a day at a time.

**Lava on roads** (issue #580): a road the lava buries is destroyed through
the damage model and closed as road works of kind `DebrisClearance`
(`RoadBlocks`) for `LavaRoadClosedDays` (60) from the burial, until the
flow has set and cooled enough to be built over, whatever its repair says.

**Drawn** (#580, `DisasterMarksPresenter`): every lava cell still holding
molten lava glows, bright orange over a metre thick, deep red as it thins;
every cell a wildfire burns has flickering tongues of flame, tallest on a
fresh fire; a road blocked as `DebrisClearance` has trees lying across it
every 35 m (none where lava set on it); a line a storm brought down
(`StormSession.IsLineDown`) is drawn by the utility view with its conductor
on the ground and its poles fallen across the line, until it is mended.

**Still to do:** pyroclastic flows and lahars (the deadly part of big
eruptions); lava
visibly molten (the presentation shows only the risen ground); the road
rebuilt at the level of the new ground (it keeps its own);
a volcano monitoring station as a warning facility of its own (the
`volcano` hazard's sensed lead in `WarningRules` is days already); a
disaster over before the next hour stepped and saved meanwhile keeps no
lava grid in the history, so its last few centimetres and its geology are
not written.

## Meteor (issue #355)

Code: `Core/Disasters/Meteors.cs` (pure: `Meteoroid`, `MeteorPhysics`,
`MeteorOdds`, `MeteorStrike`, `MeteorKind`),
`Simulation/Disasters/MeteorSystem.cs` (what it does to the city). Tests:
`Tests/EditMode/MeteorTests.cs`. The physics is Collins, Melosh and Marcus
(2005), "Earth Impact Effects Program", with Glasstone and Dolan's blast
damage; checked against Chelyabinsk (2013), Tunguska (1908) and Barringer
(Meteor Crater).

**How often.** Realistic and extremely rare, anywhere: bodies bursting with
at least E kilotonnes come 3.7 × E^-0.9 times a year over the whole Earth
(Brown et al., 2002), and a map gets its share by area (`RateAt`: about
once in 350 000 years over a 20 km square, for the smallest counted, 1
kt). God mode sets one off anywhere (`disaster meteor [severity] [x z]`).

**Size.** The severity is the energy on a log scale, 1 kt (0) to 10⁹ kt
(1): `MeteorKind.KilotonsOf` / `SeverityOf`; 0.3 is about Chelyabinsk's
half megatonne, 0.5 a 30 Mt body some 80 m across, 0.7 one of about 300 m.
Drawn severities follow the power law (nine in ten under 10 kt). When
scheduled its body is drawn from the disaster's stream: ninety in a
hundred stony (3 000 kg/m³), five iron (7 800), five icy (1 000, faster);
12 to 40 km/s; the angle as sin 2θ (45° most likely); its diameter is what
carries the energy at that speed.

**Entry.** A body stronger than the air's ram pressure reaches the ground
whole (small irons, all large bodies). The rest break up, spread out and
burst when seven times as wide: in the air (an airburst: a shock wave, no
crater) or, if the ground comes first, they strike it slower. A 1 kt body
bursts 40 km up and does nothing; Chelyabinsk's bursts about 30 km up,
breaking windows over 30 km; Tunguska's 8 km up, heavy damage over 10 km.

**Crater.** A ground impact digs a transient crater (Collins equation 21);
up to 3.2 km the final one is a bowl 1.25 times wider, its floor 0.11 of
its width below the old ground and its rim 0.07 D_tc⁴/D³ above (Barringer:
1.2 km, 130 m deep, a 35 to 45 m rim); larger ones are complex (a flat
floor). It is written into layer 1 (`Terraformer.Deposit`, free): the bowl,
the rim and the ejecta falling away as the cube of the distance, to three
radii. Zoned buildings it digs out are removed.

**Damage** (`MeteorStrike.HitAt`, at a building's distance from ground
zero). The shock wave's overpressure (Collins equation 54, from the slant
distance for an airburst): broken windows from 1 kPa (60 ‰ through the
damage model, #360), moderate from 7 kPa (200 ‰), heavy from 20 kPa (550
‰, out of use), destroyed from 50 kPa (1000 ‰); destroyed too inside the
crater and under a metre of ejecta, heavily damaged under 10 cm. Buildings,
services and lines take the blast; roads only the crater and ejecta
(`GroundHitPermille`: destroyed, or 450 ‰ under 10 cm). The fireball's
heat (3 × 10⁻³ of the energy) sets on fire the buildings left standing
where it passes 400 kJ/m² × E_Mt^⅙ (`FireSystem.Ignite`; the fire service
answers as for any fire): none from airbursts the size of Chelyabinsk's or
Tunguska's, kilometres of fires from a Barringer. Of the people at home
and not evacuated, these many in ten thousand die / are hurt: windows 0 /
15, moderate 20 / 300, heavy 1 000 / 2 000, destroyed 5 000 / 3 000, drawn
per person (stream `MeteorSystem.CasualtyStream`, the disaster and the
person). All reported to the scheduler's toll.

**Warning and response.** The chance that the sky surveys see it coming
grows with the logarithm of its size: none at 5 m or less, nearly all from
140 m; its warning is 12 hours (a small one; 2008 TC3 was seen 19 hours
out) to 30 days (the largest), the kind's `LeadTimeMs` for a typical body
of the severity. One that is seen warns the city as it is scheduled
(`Scheduler.Warn`; no city sensor sees a meteor, `WarningRules` give it no
lead) and the simulation posts "Meteor coming" with the predicted point
(off by half the prediction's error, 30 km a week out to 300 m in the last
hour, `MeteorOdds.ErrorM`), the time left, and orders the evacuation
(#358, `EvacuationSource.Disaster`) of the danger zone (heavy damage or
fire, plus the error) until a day after the impact. One that is not seen
(all small ones) strikes unannounced at the end of the same time. The
impact notice says what it did; the toll's comes when it is over (two
weeks later). The disaster's place reaches as far as the danger zone
(`Place.RadiusM`); `IntensityAt` is the damage level while it strikes (1
destroyed, ¾ heavy, ½ moderate, ¼ windows), for the response (#359).

**Saving.** Its `MeteorStrike` (the body, seen, the aim of the
predictions, the evacuation zone, whether its warning was posted and its
impact applied, how it ended, the fires) is the disaster's data block
(its own format byte, version 1); the crater is in the terrain's deltas.
The simulation acts on those flags, so a save between the impact and the
next step, or a replay, does the same.

**Still to do:** the bright fireball, the trail and the dust (presentation);
the shaking of a large impact as a chained earthquake (#346) and an
impact at sea as a tsunami (#352); craters filling with ground water into
a lake; roads and services dug out by the crater are left as destroyed
records (rebuilt where they were) rather than removed; people at work or
on the move are counted at home.

## Tornado (issue #349)

Code: `Core/Disasters/Tornado.cs` (pure: `TornadoScale`,
`TornadoClimatology`, `TornadoDamage`, `Tornado`, `TornadoPlanner`,
`TornadoFunnel`, `TornadoKind`), `Simulation/Disasters/TornadoSystem.cs`
(what it does to the city), `Presentation/Disasters/TornadoPresenter.cs`
(the funnel). Tests: `Tests/EditMode/TornadoTests.cs`.

**How often.** Europe sees some 300 tornadoes a year over about ten
million km² (ESSL), 3 × 10⁻⁵ a km² a year: `RateAt` is the map's area
times that (a 20 km square: one in about 80 years at frequency 1). Severe
thunderstorms (#348) also set one off now and then
(`StartChained(d, DisasterIds.Tornado, NaN, null, ...)` from
`StormSystem`), anywhere on the map. `TornadoClimatology.ChancePerStormDay`
spreads the yearly rate over the climate's thunder days, for a storm model
that wants it. God mode: `disaster tornado [severity] [x z]`.

**Strength.** The severity is the Enhanced Fujita rating in sixths: EF0
below 1/6, EF5 from 5/6 (`TornadoKind.RatingOf` / `SeverityOf`). Drawn
severities follow the climatology: 53 % EF0, 32 % EF1, 11 % EF2, 3 % EF3,
0.8 % EF4, 0.2 % EF5. The peak gust is drawn within the rating's EF band
(29 to 105 m/s); the mean width (40 m to 800 m) and length (1.5 km to
50 km) by rating, drawn about the mean; it moves at 14 m/s ± 30 %.

**Track.** Planned when scheduled (`TornadoPlanner.Plan`, the disaster's
stream): the storm moves downwind of the weather's wind (from the
south-west without weather), veered 10 to 40° to the right as supercells
turn, and its track crosses the disaster's place somewhere in its first
two thirds, wandering sideways a little. It spins up over the first 15 %
of the track, holds, and weakens over the last 20 % (never under 35 %).

**Wind.** A Rankine vortex: the wind grows with the distance up to the
core's edge and falls as one over the distance beyond it; the tornado's
motion adds to it on its right and takes from it on its left, so the
damage path (above 29 m/s) is wider on the right. The core is sized so
the whole path is the tornado's width (`Tornado.CoreM`, `ReachM`). A
building feels the strongest gust over its footprint while the centre
passes (sampled every 10 m of the track).

**Damage** (`TornadoDamage.DamagePermille`). The share of a building
destroyed grows as the 1.5th power of the gust between its
construction's onset and total loss: light sheds and barns 29 → 65 m/s,
houses and low blocks 33 → 82 m/s (an EF4 levels a house), engineered
frames of four floors and more 45 → 115 m/s
(`TornadoDamage.ConstructionOf`, shared with the storms). The tornado keeps
the share it has destroyed of each building and service building and hands
the damage model (#360) the new total (`DisasterDamage.Hit`, `raise:
true`, hazard `Wind`): it never counts a building twice. The damage model
reports the buildings damaged and destroyed and the repairs to the toll.
Overhead power lines whose span passes through a gust of 38 m/s (poles) or
55 m/s (pylons, 60 kV and up) come down for the storm crews to mend
(`StormSession.Lines`, #348).

**Casualties** (issue #580, "Casualties" above). Each person at home in a
building it damages further is drawn (`TornadoDamage.ChanceBetween`): 2 %
of those in what is lost die, as the cube of the share lost; ten are hurt
for each death; sheltering after a warning leaves 40 % of that. The dead
leave their households, the hurt are health emergencies; counted on the
tornado (`CountCasualties`) and reported to the toll when it lifts.

**Warning and response.** The tornado runs on the movement clock, as
fires do, so it is watched crossing the town whatever the calendar's pace.
The disaster strikes at once on the calendar (no lead time there) and its
impact lasts until the tornado lifts (`TornadoKind.Lifted`, then three days
of aftermath). The first tick after it is made, `TornadoSystem` asks the
city's warning facilities for the lead (`WarningSession.LeadFor`): a
working weather radar (`civil_protection.weather_radar`, 150 km) gives
nine minutes (the US mean), else the national notice gives one. It touches
down that long later, and the warning is announced on the movement clock
along the whole track (`WarningCentre.Announce`, `WarningClock.Movement`,
`Tornado.WarningPath`: a point every 500 m with the time the tornado gets
there): sirens heard there warn everyone, the broadcasts 40 % (80 % with a
civil protection centre) beyond them. A place warned no more than a minute
before it is hit counts as not warned (`TornadoDamage.WarnedBp`); further
down the track the same notice gives people longer. The notices: "Tornado
warning" with the lead (only with a useful one), the touchdown (rating,
gusts, heading, speed, how long the warning was), and "Tornado over" with
the toll. Evacuation (#358) and the response (#359) read `IntensityAt`:
the gust at the point now over an EF5's (0 off the path).

**What it looks like.** A funnel of soft dark puffs (the chimney smoke's
shader) from the cloud base, 700 m up, to the ground, narrow below and
widening into the cloud, leaning with the storm and turning with its wind,
and a cloud of debris round its foot; in the last minute before the
touchdown the funnel comes down from the cloud (`TornadoFunnel`).

**Saving.** The `Tornado` (its plan, stage, touchdown and lift times,
lead, distance travelled, the share destroyed of each building, the
casualties, whether the toll was reported) is the disaster's data block,
its own format byte (version 1). The movement clock is saved with the
calendar (`core.clock`), so a loaded tornado goes on where it was.

**Still to do:** trees thrown down in the forest stands, debris closing
roads, and fires from broken gas lines; people at work or on the move are
not counted (only those at home); a tornado's own sound and the darkened sky (presentation);
waterspouts over the sea.

## Giant-monster attack (issue #356)

The one unrealistic disaster, **god mode only** (decided in the roadmap:
"unrealistic disasters exist in god mode only"): `MonsterKind`
(`monster`, `GodModeOnly`, so its rate is always 0 and the scheduler
never draws it), set off with the trigger (`disaster monster [severity]
[x z]`, or the disaster tool). Code: `Core/Disasters/Monster.cs` (pure:
`MonsterSpecies`, `MonsterWalk`, `MonsterKind`),
`Simulation/Disasters/MonsterAttackSystem.cs` (its damage),
`Presentation/Disasters/MonsterPresenter.cs` (drawing it). Tests:
`Tests/EditMode/MonsterAttackTests.cs`.

**The creature** is the game's own, an original design not taken from
any film, book or game: the **Lodomar** (from the Portuguese *lodo*, mud,
and *mar*, the sea), a beast of estuary mud 41 m tall and 127 m nose to
tail, on four pillar legs, with a ridge of grey basalt columns down its
back, moss and barnacles on its flanks, a broad flat head with four
drooping barbels and three pale eyes across the brow that glow at night.
Its model is generated (`Tools/assets/creatures.py`, package
`core.creatures`, asset `creature-lodomar`): a `prop` whose id starts with
`creature-`, which keeps it out of the props menu (`AssetCatalog.Props`).
Its legs are `arm-l`, `arm-r` (front) and `leg-l`, `leg-r` (hind), so they
swing like a walker's limbs, in a trot, at its own 30 m stride. A mod adds
a creature with `MonsterSpecies.Register` and a model named the same way.

**How it unfolds.** No warning (`LeadTimeMs` 0): it strikes when set off.
The place is where it comes for: the point given, else the middle of
where people live (`people`), else the middle of the map; the radius is
where it roams plus half its length (what evacuation clears).

1. **Arriving.** It rises 500 m offshore of the `coast` spot nearest the
   place (walking on the sea bed, so it comes up out of the water as it
   comes ashore), or, on a map without a coast, at the nearest edge.
2. **Rampaging.** It roams round the place, from one spot to the next
   (each at least a body length away, within the roaming radius), for its
   roaming time.
3. **Leaving.** It walks back where it rose, and is **gone**: the impact
   ends there and the aftermath (3 days) starts at the next step.

Severity 0 to 1 scales the roaming time (240 s at 0.5) and radius
(450 m at 0.5) from half to one and a half times. It walks at 6 m/s on
the **movement clock**, like vehicles, whatever the calendar's pace: the
kind turns the step's calendar ms into movement seconds
(`MonsterKind.MovementSeconds`), so at a day an hour an attack is some
ten minutes of play and a few game days. It turns at 12° a second and
slows while turning round; every choice comes from the disaster's stream
(`ctx.Random`), in half-second sub-steps, so it replays alike at any
frame rate or pace. `ImpactMs` is only a bound (an hour of walking at the
slowest pace); `MonsterWalk.MaxAgeS` (an hour of walking) sends it away
whatever happens. Ending it early (`disaster end`) makes it vanish.

**What it treads on.** `IntensityAt` is 1 under its body (a capsule as
long and wide as it is, swept over its last step) falling to 0 half a
width beyond, while it strikes. `MonsterAttackSystem` (after
`DisasterSystem`) damages, each time it has walked half its width and
once more when it goes, everything under the ground covered since the
last pass (`SweptIntensityAt`, inside `SweptBounds`) through
`DisasterDamage.Where` as an `Impact`, and reports the toll. Feet come
down four times a stride (`MonsterFootfall`, for effects).

**Saving.** The walk is the disaster's data block (`MonsterWalk.Write`,
layout version 1): species, stage, position, heading, target, entry and
goal, distance walked, roaming left and radius, footfalls, age, and where
the last damage pass left it. A block it cannot read starts the walk
afresh from the place.

**Casualties** (issue #580, "Casualties" above): before each pass, each
person at home where it treads is drawn by how much more of their building
the pass ruins (`BuildingCasualties.Between`); the toll counts them.

**Still to do:** people fleeing it, dust and tremors at its footfalls, its roar, and
panic in the citizens' feed; it does not swim deep water or climb, and
walks straight through bridges and over hills.

## Storms and thunderstorms (issue #348)

Code: `Core/Disasters/Storms.cs` (pure: `StormRules`, `StormRecord`,
`StormLines`, `StormReadiness`, the kind `StormKind`, id `storm`, hazards
`Wind`, `Water`, `Fire`), `Simulation/Disasters/StormSystem.cs`
(`StormSession`, `StormSystem`, the `disasters.storms` save section),
`Commands/StormCommands.cs` (`SetStormReadinessCommand`),
`UI/Console/StormConsole.cs`; the hook in `UtilitySystem`'s drawn lines
and `ForestStands.Windthrow`. Tests: `Tests/EditMode/StormTests.cs`.

**Two storms.** One kind, two types, drawn when it is scheduled from the
month: a **severe thunderstorm** (downbursts, a downpour, lightning;
summer) or a **windstorm** (a deep Atlantic low, a day of gales; winter).
The share of thunderstorms is the month's thunder days against its
windstorm rate. Severity 0 to 1 sets the peak gust (thunderstorm 22 to
38 m/s, windstorm 24 to 48 m/s) and the hours it blows (2 to 5, 8 to 24);
the gust rises to its peak a third of the way in and eases off, never
below 60 % of it. A storm covers the whole map (`IntensityAt` is the
gust between 20 and 50 m/s, the same everywhere).

**How often.** Severe thunderstorms are about 5 % of the climate's days
with thunder; windstorms (orange warning or worse) `(mean wind / 5 m/s)^3`
a year, at most 4: about one a year on a windy Atlantic coast, one in a
few years inland. The climate is the weather's (`WeatherReport.Climate`).

**The warning.** The weather service forecasts a windstorm three days
ahead and a thunderstorm half a day ahead (the warning phase; one hour
when set off by hand). The warning's colour is the peak gust against
IPMA's thresholds: yellow from 70 km/h, orange from 90, red from 130.
`StormSystem` posts it when the storm is scheduled. The public alert
(sirens, radio, phones) is the warning systems' (#357), which call
`Scheduler.Warn` with the national notice (`WarningRules`: 6 hours, 12
with a weather radar); the storm records whether it was warned in time.

**The event.** Once a calendar hour while it strikes, in persistent-id
order with draws keyed by (world seed, stream, hour, id):

- **The sky** is forced to match while it blows (`WeatherOverride.Storm`
  for a thunderstorm, `Wind` for a windstorm): the storm's rain feeds the
  drains, streets and rivers as any heavy rain does.
- **Overhead power lines** come down: nothing below 20 m/s on poles and
  33 m/s on pylons (60 kV and up), then 0.01 faults a km an hour (0.001 on
  pylons) times the cube of the gust over the onset in tens of m/s, up to
  four times as many through woods at full canopy (the forest stands'
  canopy at the line's middle). A line down (`StormLines`) is left out of
  the power network until mended; the network is solved again at once.
- **Buildings** lose tiles, sheeting and facades: the gust at the roof
  (log law: taller ones feel more) from an onset of 22 m/s for light
  sheds, 25 for houses, 30 for engineered frames, more often for the worn;
  20 to 300 thousandths of damage, through the shared damage model
  (`DisasterDamage.Hit`, hazard `Wind`), which lowers the condition, keeps
  the record and charges the repair.
- **Lightning** sets unprotected buildings alight (IEC 62305 collection
  area: the footprint widened by three times the height; 30 % of hits
  start a fire; ten floors and up have lightning protection). The fire
  service answers (`FireSystem.Ignite`).
- **Trees** blow down in the forest stands (`ForestStands.Windthrow`):
  conifers from 24 m/s, broadleaves from 27, a few per cent of the timber
  an hour at 35 m/s, lost, not felled; the canopy thins.
- **Chained**: a windstorm gusting to 30 m/s or more on a map with a coast
  starts a storm surge (`flood.coastal`, #345) when it is forecast, at 60 %
  of its severity, so it comes with the storm; a severe thunderstorm
  spawns a tornado (#349) with a chance of 25 % times its severity squared,
  one roll at its first hour.

The toll goes to the scheduler (`Report`: buildings damaged, the repairs
and the lines' cost). Notices: the warning, the storm striking, and its
toll when it passes.

**The response.** Line crews mend the downed lines, the highest voltage
first, then in the order they came down, once the gust is below 20 m/s:
a pole line takes 6 to 12 crew-hours, a pylon line 72 (up to four crews
on one). The operator has two crews; `SetStormReadinessCommand`
(`utilities.operator`; console `storms crews on|off`) keeps six more on
standby, called in while an orange or red warning is out or the backlog
is larger than the crews, at 120 € a crew-hour; `storms trim on|off` keeps
the trees trimmed back from the overhead pole lines (60 % fewer tree
faults) at 400 € a km a year. Both are paid on `repairs:storm-lines`. An
outage that drags on is the mayor's scandal as any other
(`PoliticsWorld.ReportOutage`); lightning fires are fought by the fire
service; the damaged buildings are repaired by the damage model.

**Saving.** Each storm's `StormRecord` (type, peak gust, hours, wind
direction, warning, the last hour done, what it did, whether it set off a
surge or a tornado, whether the sky was forced) is its disaster's data
block. `disasters.storms` (order 167, version 1): the readiness, lines
mended and extra crew-hours, each downed line (persistent id, voltage,
the hour it came down, crew-hours left), and the last hour done. A save
without it has no lines down.

**Fallen trees on the roads** (issue #580): each hour, before the stands
thin, each road segment on the ground through woods (the forest stands'
canopy at its middle) by a draw of (world seed, stream, hour, its id)
against `StormRules.TreeOnRoadPerMillion` (0.05 trees a km an hour through
full canopy at 10 m/s over the conifers' onset, as the cube of the gust
over it): one a tree falls across is closed for a day
(`StormRules.TreeClearanceDays`) as road works of kind `DebrisClearance`
(`RoadBlocks`); counted on the storm's record (`RoadsBlocked`, format 2) and
in its toll's notice.

**Still to do:** street trees (roads have none of their own yet: only
woods count); the fallen trees and downed lines drawn on the map; telephone and cable lines on poles; hail; a toolbar for the
readiness (the console has it).

## Wildfire (issue #347)

`WildfireKind` (`Core/Disasters/Wildfire.cs`, id `wildfire`, hazard
`Fire`); the fire itself is `Core/Services/Wildfires.cs`, run by
`Simulation/Services/WildfireSystem.cs` on the movement clock through the
fire fuel layer (#125). The whole model, the response and the warning are
in [SERVICES.md](SERVICES.md) "Wildfire"; in short, for the scheduler:

- **Rate**: 0.3 a year at frequency 1 on a map with 2 000 ha of full fuel
  (up to three times that), times the fire weather now
  (`WildfireKind.DangerWeight`: 0 below a danger of 0.15, then
  (danger / 0.4)², at most 4). Needs `vegetation` (`DisasterFeatures.Vegetation`),
  which `WildfireSystem` adds (builder `wildfire.vegetation`: a spot per
  128 m square of the fuel layer, weighted by hectares of full fuel).
- **Phases**: no warning phase. `OnImpact` lights it through the host
  (`WildfireSession.Host`, an `IWildfireHost`: the system) at the cell of
  most fuel within the place's radius (severity: up to three cells across);
  `d.Data` is the fire's id (saved, 4 bytes). It strikes until the fire is
  out (`OnStep` then moves the aftermath up to now; five game days at
  most), `d.Place` following the fire's start and reach; two days of
  aftermath. Where nothing can burn it fizzles straight into its aftermath.
- **Intensity**: the fuel of its burning cell at a point (at least 0.3), 0
  elsewhere: what evacuation and response read.
- **Toll**: reported when it is over: the buildings it set alight that
  were lost (`Destroyed`) or scorched (`Damaged`); the damage itself is the
  building fires' (#288), not `DisasterDamage`'s.
- **Notices**: its own (`PostsOwnNotices`): broken out, threatens the city
  (within 300 m; it also calls `Warn`), in the city, out.
- **Smoke** (issue #580): every burning cell is a source of the air
  pollution field (`WildfireSmoke`, `AirSourceKind.Fire`), carried
  downwind; see "Air pollution" in [ENVIRONMENT.md](ENVIRONMENT.md). Flames
  drawn on the ground are still to do.

## Tsunami (issue #352)

`TsunamiKind` (`Core/Disasters/TsunamiKind.cs`, id `tsunami`, hazard
`Water`), the waves `Tsunami` and their planning `TsunamiPlanner`
(`Core/Disasters/Tsunami.cs`), the people `TsunamiResponse`; the world it
acts on is `ITsunamiWorld`, the game's `TsunamiSession`
(`Simulation/Disasters/TsunamiSession.cs`, with `TsunamiSystem`, which
links it each step before the disasters and listens to the earthquakes).
Tests: `Tests/EditMode/TsunamiTests.cs`. Not a fluid simulation: the
run-up and reach at each stretch of coast come from published rules.

- **Where.** Coastal maps only: it needs `coast`, and the waves come
  through the **open sea** (sea samples joined to the map's edge; a lake
  at sea level is not it). `TsunamiPlanner.FindCoast` walks a coarse grid
  (at most 768 cells a side): land beside the open sea, with the way out
  to sea.
- **Source and rate.** By itself (0.01 a year at frequency 1: about one a
  century reaching an exposed coast, most small) it is a great earthquake
  far offshore, 120 to 400 km out to sea from its place, as Lisbon's in
  1755; magnitude 6.8 + 2.4 × severity. A place at sea or beyond the map
  (god mode, a scenario) is the source itself. **An earthquake** (#346,
  `Earthquakes.Happened`) under the sea (the epicentre's sample, or the
  nearest edge's beyond the map), of Mw 6.8 or more and no deeper than
  70 km, sets one off as a chained disaster from its epicentre
  (`TsunamiKind.FromEarthquake`).
- **Height.** Each stretch of coast's run-up by Abe (1981): log H = Mw −
  log Δ − 5.55 (Δ in km, at least 50; at most 30 m), times 0.35 + 0.65 ×
  how squarely the coast faces the source (the waves bend round to the
  lee, lower). Waves under 0.5 m flood nothing. **Reach** inland over flat
  land by Hills and Mader (1997): X = 0.06 H^(4/3) / n², n = 0.025 (10 m
  of wave reach some 2 km; at most 5 km). **Travel**: 200 m/s across the
  deep ocean (√(g·4 000 m)), 25 m/s over the last 20 km of shelf (Lisbon's
  waves took some 40 minutes).
- **The waves.** Three (two from a landslide), the second the largest
  (0.7, 1, 0.6 of the height), a period of 10 minutes at Mw 7 to 40 at 9.
  Each rises over a fifth of the period, stays at its top at least 11
  minutes (so every 10-minute utility solve sees it), goes down over half.
  At stations along the coast (sea samples, at least the highest wave's
  reach apart and never inside another's extent; at most 48) a
  `WaterBodyKind.Flood` body rises with each wave to the sea level plus
  the tide now plus the station's height, over the land within its reach,
  and stands at the mean sea level (dry land) between waves; the bodies
  go, newest first, when the last wave has gone. So **flood walls,
  levees and quays** hold the waves below their crests (and overtop or
  breach by the waterworks' rules), the play-time water draws them, and
  flood damage (#241) charges what the water does inside
  (`DamSafetySession.WaveSurfaceAt` reads the water while
  `TsunamiSession.HasWater`). The tide comes on top: worst at high tide.
- **Phases.** The warning phase is the waves' travel: `OnScheduled` plans
  the tsunami and sets its times (it strikes when the first wave reaches
  the coast and its aftermath starts when the last has gone; three days
  of aftermath). `d.Place` is the coast the first wave reaches.
- **Warning.** The city's warnings (#357): the tsunami announces itself
  to `WarningSession` with every station as a point of its path, with the
  time the waves get there, so a working tide gauge in range gives its
  20 minutes, sirens reach everyone who hears them and alerts a share of
  the rest. A strong earthquake felt on the coast (within 250 km at Mw 8,
  twice as far a magnitude more) is a warning of its own for those who
  know it: 30 % leave, 60 % under the sirens (drills).
- **People and damage.** When the largest wave stands at its top at a
  station, once: the people at home where the water comes are taken from
  the households (issue #580, `ITsunamiCasualties`; a test world without it
  counts expected numbers).
  The share out of the way grows with the lead (half an hour gets everyone
  who heeds out): `TsunamiResponse.EvacuatedShare` (90 % heed sirens, 70 %
  alerts). Of those left, dead and hurt by the depth at their homes
  (`FatalShare`, `InjuredShare`, after Koshimura et al. 2009, simplified).
  What the moving water breaks goes through the damage model:
  `DisasterDamage.Where` with `Water | Impact` and `ForcePermille` of the
  depth (damaged from about 1 m, unusable from 3.5 m, destroyed from 6 m,
  after Suppasri et al. 2013). All reported to the scheduler's toll.
- **Intensity**: the flood water's depth near its stations while it
  strikes, 1 at 3 m.
- **Notices**: its own: coming (cause, height, time to the first wave,
  close the gates), the first wave, over (dead, hurt, got away; a hint
  when no warning came).
- **Saving**: its data block in `disasters` (`Tsunami.Write`, format 1):
  cause, start, source, magnitude, sea level and tide range, waves and
  period, when warned, felt, arrived, then each station (coast point, sea
  sample, height, reach, arrival, extent, the share that got away, its
  `Flood` body's id in `core.play-water` or 0 before and −1 after, counted).

**Still to do:** a real wave over the terrain (the stations stand in for
it, as the dam break's do); the sea drawing back before the first wave;
boats and ships in harbour; debris.

## Earthquake (issue #346)

`EarthquakeKind` (`Core/Disasters/EarthquakeKind.cs`, id `earthquake`,
hazard `Shaking`); the physics is `Core/Disasters/Earthquakes.cs` (pure,
tested by `EarthquakeTests`); the damage is
`Simulation/Disasters/EarthquakeSystem.cs`. The region's hazard and the
building codes come from the ruleset's `earthquakes` table (see
"Earthquakes" in [RULESETS.md](../RULESETS.md); `EarthquakeRules.InForce`).

- **Rate**: quakes of magnitude 5 or more within `region_km` of the map,
  `2 × reference_pga^1.5` a year (0.02 at 0.05 g, 0.06 at the default
  0.10 g, 0.12 at Lisbon's 0.15 g, 0.33 at 0.3 g); most are far away and
  do little. Anywhere (no `Needs`); one natural main shock at a time.
- **Severity**: magnitude 4 (0) to the region's largest, at least 7 (1),
  so god mode can always set off a strong one. Natural ones draw their
  magnitude from a truncated Gutenberg-Richter law from 5 (`b_value`).
- **Place**: the epicentre, uniform over the region's disc around the map
  (it may be off the map, or out at sea); radius where rock still shakes
  with 0.05 g. Depth: `depth_km` times 0.5 to 1.5; a fault strike drawn
  from 0 to 180°.
- **Phases**: no warning phase; strikes for a minute; the aftermath is
  the 30 days of aftershocks.
- **Ground motion** (`GroundMotion`): median peak acceleration on rock
  from the distance to the rupture's surface trace (a line of Wells and
  Coppersmith's length along the strike through the epicentre) and the
  depth; about 0.2 g 10 km from a magnitude 6.5, saturating above 7 (a
  great offshore quake still shakes a coast 200 km away hard).
- **The ground** (`SeismicSite`, from `GroundColumn`'s strata): each
  material's shear-wave speed, averaged over the top 30 m as travel time
  (Vs30), the Eurocode 8 ground type (A to E), and amplification up to
  three times on soft ground in weak shaking, less in strong (soil
  nonlinearity). **Liquefaction**: young loose sand, silt and fill (sands
  of alluvium, marsh, dunes; any made ground) saturated in the top 15 m,
  harder the deeper the water table, scaled by magnitude; magnitude 5 or
  more only. Read once per 64 m cell per quake.
- **Intensity** (`IntensityAt`): Mercalli intensity (Wald et al. 1999)
  V is 0, X and over is 1, while it strikes.
- **Damage** (`EarthquakeSystem`, through `DisasterDamage.Hit` with cause
  `Shaking`): HAZUS-style lognormal fragility curves
  (`SeismicFragility`, β = 0.6) give each thing a damage state from a
  draw keyed by (world seed, quake, persistent id): slight (60 ‰ of it
  ruined), moderate (200 ‰: in use), extensive (500 ‰: out of use, the
  building emptied) or complete (1000 ‰: destroyed, rebuilt). Buildings:
  by the code of their year (`Building.BuiltYear`, or a later
  renovation), low-, mid- or high-rise, and condition (a run-down one
  gives way at 0.6 of the shaking); liquefaction makes it one state worse
  and at least moderate (tall buildings on piles only slight). Service
  buildings: by the code of their day. Bridged segments: their own curves
  by the year (`BridgeCell.BuiltDay`) and decay; liquefaction moves their
  piers. Roads on the ground: cracks above 0.3 g, heave where it
  liquefies; tunnels only where the ground liquefies. Utility lines
  (pipes and cables): their own curves, broken where it liquefies. The
  dams: `DamSafetySession.Shake` with each wall's peak acceleration (the
  dams' own `EarthquakeChance`, #401). Repairs, their cost and the state's
  recovery funds are the damage model's.
- **Fires after the quake**: a moderately damaged building catches fire
  with 0.3 %, extensive 2 %, collapsed 5 % (`FireSystem.Ignite`).
- **Warning**: none ahead. With one of the city's warning facilities that
  senses earthquakes in range of the epicentre (#357,
  `WarningSession.Network`) the alert goes out `hypocentral km / 3.5 − 8`
  seconds before the strong shaking reaches the city's centre (none in
  the blind zone): people take cover and the gas is shut off, halving the
  fires. A notice says how many seconds.
- **Aftershocks**: Reasenberg and Jones's generic model (Omori's law;
  the largest about 1.2 below the main shock): those from the larger of
  4 and two below the main shock, at most 12, in the 30 days, along the
  rupture; drawn when it is scheduled (`d.Data`, saved). Each is shaken
  and damaged like the main shock (damage left unrepaired adds up), its
  toll reported on the main shock. After a main shock of 5.5 or more an
  **aftershock forecast** notice gives the chance of one a magnitude
  below it, and of a larger one, within the week.
- **Response**: the toll goes to the scheduler (`Report`: the damage
  model's counts and repairs), which the response (#359) reads;
  firefighters answer the fires; the damaged roads and bridges close for
  the damage model's road works.
- **Notices**: its own (`PostsOwnNotices`): the early warning, the quake
  (magnitude, distance, depth, the strongest intensity in the city and
  what it did) and the aftershock forecast; aftershocks only when felt
  (intensity V) or damaging.
- **Hooks for other disasters**: `Earthquakes.Happened` (static event,
  `Action<Earthquake>`) is raised the moment each main shock and
  aftershock strikes, before its damage: `Earthquake` has the epicentre
  (`X`, `Z`, map metres), `DepthKm`, `Magnitude`, `StrikeDeg`, `TimeMs`,
  `MainShockId` (0 for a main shock) and `At(x, z)`, the shaking at any
  place (`EarthquakeShaking`: `PgaG`, `Mmi`, `Liquefies`, `Ground`) on
  that place's ground. Landslides (#350) and tsunamis (#352) start from
  it; to chain a disaster find the main shock with
  `Scheduler.Get((int)(q.IsAftershock ? q.MainShockId : q.Id))` and call
  `StartChained`. `Earthquakes.Damaged` follows with the
  `EarthquakeLosses`. Handlers run on the main thread inside the
  scheduler's step; subscribe once.
- **Saving**: all in the disaster's data block (`EarthquakeData.Version`
  1): the main shock, the warning, the aftershocks to come and done, and
  the losses. No save section of its own.
- **Casualties** (issue #580, "Casualties" above): the people at home in
  each building it damages, by the severity the strike added; the notice
  says how many were killed and hurt.
- **Still to do**: real active faults from the
  geological survey for the `fault` feature (quakes now come anywhere in
  the region); seismic retrofitting as a policy or a building upgrade;
  the shaking as a map layer; foreshocks; damage to contents; the long
  shaking of tall buildings far from a great quake.

## Landslide (issue #350)

Slopes give way when rain soaks them or an earthquake shakes them.
`LandslideKind` (`Core/Disasters/Landslide.cs`, id `landslide`, hazard
`Ground`, pure, tested in .NET by `LandslideTests`); the world it acts on
is `LandslideSession` (`Simulation/Disasters/LandslideSystem.cs`, an
`ILandslideWorld`), stepped hourly by `LandslideSystem` (after the weather,
before `DisasterSystem`). The slopes are the landslide risk layer's (#124,
[LAYERS.md](LAYERS.md) "Landslide risk"): each cell that can slide, with
its slip plane, is a `LandslideHazard` cell, and its factor of safety under
any rain and shaking is `LandslideRisk.FactorOfSafety`.

- **Never drawn at random** (`YearlyRate` 0): the weather and the quakes
  decide. Needs `slope` (for god mode's "where the kind picks").
- **Rain** (`LandslideSession.StepHour`): once a game hour the rain soaks
  in (`SoilWaterMm`, the water table's rise `WaterRise`). Under a factor of
  safety of 1.04 somewhere (`LandslideTriggers.WatchFs`) the civil
  protection's **landslide watch** goes out (a notice, once, lifted when the
  ground drains). With disasters on (`Settings.Natural`), the slopes under 1
  (`Seeds`: weakest first, at least five cells apart, at most three an
  hour, not resting) each go with a chance an hour of 0.2 just under 1,
  certain at 0.8 (`ChancePerHour`; drawn from (world seed, `RainStream`,
  hour, cell)). Such a slide **creeps for an hour** (its warning phase,
  `CreepMs`): the session posts "Landslide threat", the warnings (#357)
  announce it and a landslide sensor in range (one hour of lead) puts it
  out, so evacuation (#358) moves people off the slope and the ground below.
- **Earthquakes** (`Earthquakes.Happened`, #346): the shaking at each slope
  (`Earthquake.At(x, z).PgaG`, as a push of half of it,
  `LandslideRisk.SeismicCoefficient`) on top of the rain of the last days;
  the slopes it brings under 1 go at once, chained to the quake, at most
  eight (`MaxQuakeSlides`). Soaked slopes go in smaller quakes.
- **By hand** (god mode, scripts): at the riskiest slope within the place's
  reach, as if soaked, at once. Where nothing can slide, nothing happens.
- **The slide** (`LandslidePlanner.Plan`, at impact): the seed and its
  neighbours under a factor of 1.1, up to 4 + 20 x severity cells (the
  severity is the cells that would go when it was set off,
  `LandslideTriggers.SeverityOf`), each losing the ground over its slip
  plane (up to 8 m). The debris runs from the lowest of them down the
  steepest way, carrying on over level ground, until the line from the crown
  is flatter than the reach angle of a slide that size (drop over run 0.5
  for a small slip to 0.25 from 100 000 m³, after Corominas) or it runs into
  water, and spreads over the cells it passed, as wide as the source,
  loosened by a quarter, at most 5 m deep. Saved as the disaster's
  `LandslideRecord`.
- **What it does** (`LandslideSession.Apply`): the shared damage model
  (`DisasterDamage.Where`, hazard `Ground`) hits every building, service
  building, road and line in it, 400 thousandths plus 150 a metre on ground
  that slid, 400 a metre under the debris (2.5 m buries a house): repairs,
  roads closed until repaired, refunds as for any disaster. The ground is
  moved (`Terraformer.Deposit`, free: the scar lowered, the debris laid,
  blended between cells), which works the risk out again round it. Rain
  leaves what slid alone for ten years (`RestDays`, saved). People hurt are
  the response's (#359), from the slide's footprint (`IntensityAt`: 1 from
  2 m of ground change; in the warning phase, the slope round the seed).
- **Phases**: warning one hour (rain only), impact ten minutes, aftermath
  fourteen days.
- **Notices**: its own (`PostsOwnNotices`): the watch and its lifting, the
  threat while the slope creeps, and the slide (how much slid and how far,
  buildings and roads, whether people had been warned).
- **Saving**: `disasters.landslides` (see SAVES.md); each slide's record
  with its disaster.

**Still to do:** a slide into a dam's reservoir raising a wave or breaking
the dam (`DamFailureCause.Landslide` is waiting for it); slope drains,
retaining walls and rock nets to make a slope safer (the risk map shows
where they would go); debris drawn on the roads it closed; landslides
damming rivers.

## Warning systems (issue #357)

Sensors and sirens that warn before a disaster. Code:
`Core/Disasters/Warnings.cs` (`HazardKinds`, `WarningRules`,
`WarningCentre`, `DisasterWarning`; pure), `Core/Services/WarningFacilities.cs`
(`WarningSpec`, `WarningNetwork`), `Core/Disasters/WarningReadout.cs`
(texts), `Simulation/Disasters/WarningSystem.cs` (`WarningSession`,
`WarningSystem`, `WarningSaveSection`), `UI/Console/WarningConsole.cs`,
`core.europe-services/services/warning.lua`. Tests:
`Tests/EditMode/WarningSystemTests.cs` (.NET),
`WarningServiceContentTests.cs` (Unity, the Lua file).

**Warning facilities** are public services (docs/design/SERVICES.md),
category `civil_protection` (the rulesets' `services.civil_protection`
owner: the municipality's in Portugal, France and by default), placed from
the services menu. A type's `warning` table says what it does:

```lua
warning = { senses = { "flood.river", "dam.break" }, sense_range = 30000,   -- disaster kinds (or a family, "flood"); metres from the hazard's origin
            sirens = 1500,                                                  -- metres its sirens are heard (0: none)
            centre = false }                                                -- a civil protection centre
```

| Type | Detects (range) | Sirens | Upkeep / build |
| --- | --- | --- | --- |
| `civil_protection.siren` Warning siren | | 1 500 m | 250 / 30 000 |
| `civil_protection.river_gauge` River gauge station | river floods, dam breaks (30 km) | | 600 / 80 000 |
| `civil_protection.fire_watch` Wildfire watch camera | wildfires (15 km) | | 900 / 120 000 |
| `civil_protection.seismic` Seismic monitoring station | earthquakes, volcanoes, landslides (80 km) | | 3 000 / 350 000 |
| `civil_protection.tide_gauge` Tsunami and tide gauge | tsunamis, coastal floods, the monster (200 km) | | 1 500 / 250 000 |
| `civil_protection.weather_radar` Weather radar | storms, tornadoes (150 km) | | 20 000 / 3 000 000 |
| `civil_protection.centre` Civil protection centre | (alerts: 80 % beyond the sirens) | 1 000 m | 45 000 / 2 500 000 |

They serve no homes (capacity 0). A facility closed or staffed below half
(`WarningNetwork.WorkingStaffingBp`) is out of order. `WarningNetwork` is
the working and broken ones, from the service buildings, read again when
the buildings or the services change and once a game day.

**Lead time by kind** (`WarningRules`, seconds): without the city's own
sensors only the national services' notice comes; a working sensor of the
kind whose range reaches the hazard's origin gives the sensed lead.

| Kind | Notice | Sensed |
| --- | --- | --- |
| `flood.river` | 30 min | 6 h |
| `flood.coastal` | 6 h | 12 h |
| `dam.break` | none | 15 min |
| `storm` | 6 h | 12 h |
| `tornado` | 1 min | 9 min |
| `earthquake` | none | 10 s (early detection) |
| `tsunami` | none | 20 min |
| `landslide` | none | 1 h |
| `volcano` | 1 h | 3 days |
| `wildfire` | 15 min | 1 h |
| `monster` | 5 min | 30 min |
| `meteor`, a mod's kind | none | none |
| `epidemic`, `drought` | not warned (no moment of impact) | |

A warning never comes earlier than the disaster can be foreseen: its
warning phase (`LeadTimeMs`). The warning goes out at the impact less the
lead, or as soon as the disaster is scheduled when that is later. A
disaster with no warning phase (it strikes as it is scheduled) is warned
only by a sensor's early detection, which goes out the moment it strikes
with the sensed lead counted beyond the disaster's own timeline
(`DisasterWarning.EarlyMs`: an earthquake's 10 s).

**Who is warned.** When a warning goes out, the working sirens heard
anywhere over its area (and its path's places) sound: everyone where one
is heard is warned. Beyond them, radio, television and phone alerts reach
40 % (`WarningRules.BroadcastBp`), 80 % with a working civil protection
centre. `WarningCentre.ReachAt(x, z)` (or `WarningSession.ReachAt`) gives
the warning out at a place that reached most people there: its share,
whether a siren is heard, when the hazard gets there and the lead
(`WarningReach`). A warning with no lead (an unwarned quake) still covers
its area with a share of 0.

**The life of a warning** (`DisasterWarning.Stage`): `Pending` (announced;
`Planned` says whether it will go out), `Issued` (out), `Struck`, `Over`.
Each warning is on a clock (`WarningClock`): the calendar, or the movement
clock for a disaster that runs on it (the tornado). A travelling hazard
gives a path (`WarningPoint`: a place, its reach and the time after the
impact it gets there): a dam break's wave down the valley (from
`DamSafetyWorks.Waves`), a tsunami's coast, a tornado's track.

**Following the scheduler** (`WarningSession`, each simulation step after
`DisasterSystem`):

- a disaster in its warning or impact phase with no warning is announced
  (`WarningCentre.Announce`) as of when it was scheduled, so a game stepped
  or loaded late gets the same times; a kind may announce its own first,
  with a path or on its clock (tsunami, tornado): announced again while
  pending, a warning is worked out again;
- when its warning goes out, `Scheduler.Warn(d, issued)`: the scheduler's
  `Warned` event, the notice ("Flood warning", posted by the session or the
  kind) and the evacuation (#358) follow;
- a disaster warned by its own source first (a dam's warning plan,
  `DamBreakKind.Record`) puts its pending warning out at once
  (`IssueNow`, sensor -1: "raised at the source");
- its aftermath (or its end) is the all clear; a warning with no
  disaster behind it (`DisasterId` 0) clears itself an hour after the
  hazard's last arrival;
- a disaster that struck with no warning although a facility could have
  given one gets a notice saying what would have ("No warning").

A kind that keeps its own timeline asks the lead first
(`WarningSession.LeadFor(kind, x, z)`, `WarningSession.Network.SensorFor`).

**The inspector** of a warning facility lists what it detects and the
lead it gives against the national notice, its sirens' reach, a centre's
alerts, and says when it is out of order. The console's `warnings`
lists the facilities, the lead each kind would get at the map's centre and
the warnings out; `warnings x z` says who the warning there reached.

**Saved** in `disasters.warnings` (docs/SAVES.md). Deterministic: no
random draws; facilities in building id order.

Each type has its model in `core.europe-services` (`warning-siren`,
`river-gauge`, `fire-watch-camera`, `seismic-station`, `tide-gauge`,
`weather-radar`, `civil-protection-centre`; docs/ASSETS.md).

**On the map** (issue #766): while a warning is out and the hazard has not
got there, its area is outlined in orange over the ground or water
(`DisasterMarksPresenter`; the part beyond the map is left out; at least
100 m across the radius) and a label over it says the hazard and the time
left, on the warning's own clock ("Storm: 5 hours left",
`WarningLabelsHud`). A travelling hazard (a
dam's wave) also outlines each place still to be reached, with one label
on the next (`WarningCountdowns`, Unity-free). Nothing before the warning
goes out, or once it has struck everywhere it threatens.

**Not yet:** the range circles the placement tool draws are the
type's `range`, not the sensing range; no false alarms or sensor
failures; sirens need no power; the weather radar and seismic network are
the municipality's to build, where in reality they are national; no
warnings map mode or HUD panel listing them (the map, the notices and the
console say it).

## God mode (issue #343)

With `Cheats.GodModeDisasters` (chosen at the start; it turns off the
achievements that do not allow it) any kind, realistic or not, can be set
off by hand with `TriggerDisasterCommand(kindId, severity, at)`: at a
point (the place's radius from the kind) or, with no point, where the kind
would pick (`TryPlace`), at a severity 0 to 1 or drawn. It is ungoverned:
the cheat is the permission. Disasters set off by hand happen whether
disasters are on or off. Without the cheat the command refuses (scenario
scripts pass `Scripted = true`). `EndDisasterCommand(id)` ends one.

The trigger tool: with the cheat, the toolbar's City group has
**Disasters (god mode)** (`UI/Hud/DisasterHud.cs`, tool id
`god.disasters`): its panel lists every kind (god-mode-only ones marked),
a severity slider, **Where it would happen** (no point: the kind picks),
and the disasters going on, each with a button to end it. With a kind
picked, a click on the map sets it off there
(`Presentation/Tools/DisasterTool.cs`, which draws the kind's reach under
the pointer as a warned area is outlined, `AreaOutline`: over the ground
or the water, issue #820); right click or Escape stops. The console has the same:

```text
disaster                          the kinds, how often each happens here, the disasters going on
disaster <kind> [severity] [x z]  sets one off (god mode)
disaster end <id>                 ends one now (god mode)
```

## Dam break (`dam.break`)

The one kind built here, on the dams' safety model (#401,
`Simulation/Disasters/DamBreakKind.cs`). It is never drawn by the
scheduler (rate 0): the dams' own model decides when a dam fails. Every
break that model makes (overtopping, age, an earthquake through
`DamSafetyWorks`, `BreakDamCommand`) is recorded as a `dam.break`
disaster striking at once (`DamBreakKind.Record`, called from
`DamSafetySession`'s break notice), warned when the dam keeps its warning
plan, severity the wave's depth at the wall over 15 m, reach the wave's
length. Set off by hand, it breaks the dam its place names, or the
nearest finished dam within its reach. It posts no notices of its own
(the dams' are enough).

## Saving

`disasters` save section (`DisasterSaveSection`, order 600, after the
systems disasters act on, version 1): the scheduler's next id, last drawn
hour and step, the active disasters with each kind's data block, and the
history. A save without it starts with none. A kind's state across
disasters (a drought's dry spell) is in that kind's own section.

## Rulesets

```lua
disasters = {
  frequency = 1.0,                 -- times the new-game frequency, 0 to 100
  kinds = { earthquake = 2.0, ["flood.river"] = 0.5 },  -- per-kind factors, 0 to 100
},
```

Read by `Ruleset.DisasterFrequency` and `Ruleset.DisasterKindFactor(id)`;
`Rules.Use` puts them in `Core.Disasters.DisasterRules.Current`, whose
`SettingsFor(GameSetup)` the session uses (see [RULESETS.md](../RULESETS.md) "Disasters").

## Notes

- Kinds are found by reflection (`DisasterRegistry.Discover`). The game
  runs on Mono with no code stripping; an IL2CPP build would need the
  kinds kept (a `link.xml` for the OpenSkylines assemblies).
- The session rebuilds the site once a game day; a kind whose feature
  changes faster (a fire's dry vegetation) reads its own state in
  `TryPlace` or `RateAt` instead.

## Still to do

- The disasters themselves (one issue each), evacuation, response,
  damage and recovery (#358 to #360). Warnings (#357): done, above.
