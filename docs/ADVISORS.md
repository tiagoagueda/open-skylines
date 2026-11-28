# Advisors

Advisors watch the city and post warnings with a suggested fix to the
notification timeline, one advisor per area (finance, planning, transport,
utilities, ...). The player can switch each one off. Design:
[design/PLAYER.md](design/PLAYER.md#advisors-decided-19-november-2026).
The framework and the first checks are issue #95; the checks by area
(finance, planning, transport, utilities, services, politics) are #96.

## Where things are

| Piece | File |
| --- | --- |
| The board (cadence, memory, cool-downs, mutes), readings, check base class | `Core/Advisors/AdvisorBoard.cs` |
| The first checks | `Core/Advisors/FirstChecks.cs` |
| Checks by area | `Core/Advisors/AreaChecks.cs` |
| Gathering from the Unity-free models (budget, labour, transit, gridlock log, politics) | `Core/Advisors/AdvisorGather.cs` |
| The system that gathers readings once a day and posts the advice | `Simulation/Advisors/AdvisorSystem.cs` |
| Mute settings (per area) | `UI/Common/UserSettings.cs` (`MutedAdvisors`), settings page "Advisors" |
| "Mute this advisor" on an advisor's entry in the timeline | `UI/Hud/Timeline.cs` |
| Tests | `Tests/EditMode/AdvisorTests.cs` (run in .NET too) |

`Core/Advisors` is Unity-free and linked into `DotNet/OpenSkylines.Pure`, so
checks are tested with plain `dotnet test`. `Importance` and
`NotificationArea` live in `Core/Notifications/NotificationKinds.cs` for the
same reason.

## How it runs

1. `AdvisorSystem` (in `SimulationTickGroup`, after the economy and the
   unconnected-buildings check) does nothing until the calendar day changes
   (`AdvisorBoard.IsDue`). It costs one comparison per tick.
2. On a new day it fills one `AdvisorReadings`: the budget (cash, debt and
   its limit; the last closed month's net, revenue, uncollected taxes, fees
   and bills, transit fares and transit running costs; each department's
   need, share, backlog and service level, and whether it was over its share
   the month before as well), the labour market's open jobs, the people
   recount (workers, job seekers, households, homeless households) and the
   housing market's empty homes, the trips that ended since the previous day
   and how many were removed as gridlocked or stuck, the worst junction in
   the gridlock log, the roads the snow slows now and the winter service
   level, yesterday's public transport (riders, riders left behind, lines
   that ran nearly empty), the last utility solve (power, water, gas and
   district heat; buildings with slower internet than expected) and politics
   (approval, the topic electors mind most, decisions waiting for the mayor,
   promises falling due). Most of it is copied from figures other systems
   keep; the loops are over short lists (departments, budget lines, transit
   lines, proposals, promises, remembered gridlock spots) and, once a day,
   the roads the snow slows. Pure parts live in `AdvisorGather` and are
   tested in .NET.
3. `AdvisorBoard.Run` runs the checks in list order: `Daily` checks every
   new day, `Monthly` checks on the first run of a new month. A check whose
   area is muted is not evaluated at all.
4. A check returns `Advice`: a severity (1 and up), an importance, a title,
   a body, a fix and optionally a place (`AdvicePlace`, world metres). The
   board posts it when it is new, when the severity rose since it was last
   seen, or when the check's cool-down (30 days by default) has passed since
   it was last posted. A check that finds nothing is forgotten, so the
   advice comes back at once if the problem returns.
5. The system posts each piece with `NotificationFeed.Post`: the check's
   area, `body + " What to do: " + fix`, the place (clicking the entry moves
   the camera there) and the source `advisor.<area>` (`AdvisorBoard.SourceOf`).

Determinism: readings come from simulation state only and checks use no
clock or randomness, so every machine gives the same advice on the same
day. The output goes only to the timeline, which nothing in the simulation
reads, so mutes (a per-player setting) cannot change the simulation. A new
game (`NotificationFeed.Cleared`) starts the board afresh. Its memory is
saved with the game (#447, section `advisors.board`, read after the
timeline): what each check last posted and when, the day and month the
board last ran, and the daily run's traffic and department baselines, so a
loaded game posts nothing it already said until it gets worse or its
cool-down passes. The memory is one machine's own (co-op routes advice by
role), so the multiplayer hash leaves it out (`DesyncHashPlan.LocalOnly`);
each player's is their own. The save records whose memory it is (the
player who saved it); on the first run after a load a board whose memory
is another player's, a joiner's of the coordinator's snapshot, starts
afresh, from what this player has heard: nothing, so they hear the
standing advice once (`AdvisorSystem.CheckMemoryOwner`; checked then
because a joiner learns its player number only after the snapshot is
read). A save from before it starts the advisors afresh.

## Muting

`UserSettings.MutedAdvisors` holds the areas switched off, from the settings
page or from the eye button on an advisor's entry in the timeline (shown on
entries whose source is `advisor.<area>`). The UI installs
`AdvisorSystem.IsMuted` at start-up so the simulation can ask without
depending on the UI. Muting stops new advice from that area; entries already
in the timeline stay.

## Co-op: who hears which advisor

In co-op (several players sharing one government, issue #375) each advisor
speaks to the role that can fix what it found: `AdvisorBoard.Run` takes a
route (`AdvisorRoute`), and `AdvisorSystem` passes `CoopRoles.Hears` for the
local player. Advice is `Heard` by a player whose offices hold one of the
check's fixing permissions (`CoopRoles.FixersOf`); the mayor also hears what
no person can fix, and a teammate's advice from severity 2 as a `Summary`
(posted with a line naming who is responsible); anyone else does not hear it
(`NotHeard`: not posted, and forgotten, so it is news when it does reach
them). Outside co-op everything is heard, as before; mutes are checked first
and still win. A new check should get an entry in `CoopRoles.FixersOf` when
its area's permissions are too broad (otherwise it goes by its area). The
rules in full: "Co-op roles" in [MULTIPLAYER.md](MULTIPLAYER.md#co-op-roles).

## The checks

| Id | Area | Cadence | Says something when | Severity |
| --- | --- | --- | --- | --- |
| `finance.deficit` | Finance | monthly | the last closed month spent more than it took in (not with unlimited money) | 1; 2 under 12 months of cash left; 3 under 3 months or overdrawn |
| `finance.debt` | Finance | monthly | debt is 80 % of the legal limit or more, but not over it (over it is the budget's own critical alert) | 2 from 95 % |
| `planning.jobs` | Planning | daily | unemployment is 10 % or more of a labour force of at least 100 | 2 from 20 % |
| `transport.jams` | Transport | daily | at least 10 trips, and 5 % of the day's ended trips, were removed as gridlocked or stuck | 2 from 15 % |
| `utilities.power`, `utilities.water`, `utilities.gas`, `utilities.heat` | Utilities | daily | under 95 % of demand is served, and some supply exists; the fix tells too little supply (capacity under demand) from a network that cannot carry it | 2 under 75 % |
| `finance.uncollected` | Finance | monthly | 5 % or more of last month's taxes, fees and utility bills could not be collected | 2 from 15 % |
| `transport.budget.roads` | Transport | monthly, 60-day cool-down | the roads were over their budget share two months running and a month of upkeep or more is behind | 2 from 3 months behind |
| `transport.budget.transport` | Transport | monthly, 60-day cool-down | transport was over its share two months running and runs a reduced service | 2 under 75 % of service |
| `utilities.budget.utilities`, `services.budget.services` | Utilities, Services | monthly, 60-day cool-down | the department overspent its share two months running (the budget's own alert told the first month) | 1 |
| `planning.housing` | Planning | daily | 10 or more households have no home and fewer homes stand empty than that | 2 from 5 % of households |
| `planning.empty_homes` | Planning | monthly | 15 % or more of homes stand empty (at least 50) | 2 from 30 % |
| `planning.workers` | Planning | daily | 10 % or more of jobs stand open (at least 50), with fewer than half as many residents looking for work | 2 from 25 % |
| `transport.jams` | Transport | | (as above) the advice now points at the junction with the most removals in the gridlock log | |
| `transport.snow` | Transport | daily, 7-day cool-down | snow or ice slows 20 or more roads and the winter service is not at its top level; the fix tells "no service" from "raise it" | 2 when 20 or more are slowed badly (30 % of speed lost) |
| `transport.crowding` | Transport | daily | yesterday 5 % or more of riders (at least 50) were left behind by full vehicles | 2 from 15 % |
| `transport.quiet_lines` | Transport | monthly, 90-day cool-down | a line ran yesterday with under 5 % of its places used; names the emptiest | 1 |
| `transport.fares` | Transport | monthly, 90-day cool-down | last month fares paid under 20 % of transit running costs (at least 1 000 a month of costs) | 2 under 10 % |
| `utilities.broadband` | Utilities | monthly, 90-day cool-down | 25 % or more of 20 or more buildings get slower internet than expected this year | 2 from 50 % |
| `politics.approval` | Politics | daily | the player is mayor and approval is under 40 %; the fix follows the topic electors are least happy with | 2 under 30 %, one more in a campaign |
| `politics.decisions` | Politics | daily, 7-day cool-down | proposals wait for the player's decision as mayor (an undecided one is rejected at its deadline) | 2 within 3 days of the first deadline |
| `politics.promises` | Politics | daily | one of the player's open promises falls due within 60 days | 2 within 14 days |

Department checks speak for the department's own area: the roads and
transport departments to the transport advisor, utilities to utilities,
services and administration to services. They stay quiet in the month a
department first goes over its share, which the budget's own alert covers;
`AdvisorSystem` remembers which departments were over at the month before's
close (saved with the board's memory; a save from before it is quiet for
its first month).

Not covered yet, for later: services beyond their budget (health,
education, safety have no buildings to advise on yet), tariff levels (they
are the ruleset's, not the player's), firms hindered by outages (the economy
alerts once when outages shut firms), and zoning demand as such (there is
no demand indicator yet; empty homes, homelessness and open jobs stand in
for it).

Buildings never connected to the networks have no check: the existing
warning from `UnconnectedBuildingSystem` covers them, and the utility checks
stay quiet when the shortfall could come from such buildings (enough
capacity, some consumers not connected). Blackouts and dry taps also keep
their own alerts in `UtilitySystem`; the advisor adds the standing advice.

## Adding a check

1. Subclass `AdvisorCheck` in `Core/Advisors` (Unity-free code only):

   ```csharp
   public sealed class HomelessCheck : AdvisorCheck
   {
       public override string Id => "planning.homeless";        // stable, "area.topic"
       public override NotificationArea Area => NotificationArea.Planning;
       public override AdvisorCadence Cadence => AdvisorCadence.Daily;  // default
       public override long CooldownMs => 30L * GameCalendar.MsPerDay;  // default

       public override bool Evaluate(AdvisorReadings r, out Advice advice)
       {
           advice = default;
           if (r.Homeless < 50) return false;   // a reading added as in step 2
           advice = new Advice(r.Homeless >= 500 ? 2 : 1, Importance.Warning,
               Translations.T("People without a home"),
               Translations.T("{0} residents have nowhere to live.", DisplayUnits.Count(r.Homeless)),
               Translations.T("Zone more residential land, or denser housing."));
           return true;
       }
   }
   ```

2. If it needs a figure the readings do not have, add a plain field to
   `AdvisorReadings` and fill it in `AdvisorSystem.Gather`. Read simulation
   state only (no frame time, no camera), and leave the default when the
   figure does not exist yet so the check stays quiet.
3. Add it to `AdvisorBoard.FirstChecks` (the order there is the posting
   order).
4. Texts: titles, bodies and fixes go through `Translations.T` with literal
   English, so the extractor finds them (see [TRANSLATING.md](TRANSLATING.md)).
   Write the fix as an action the player can take with the tools that exist.
5. Severity: raise it as things get worse; a rise is posted at once, a fall
   is not. Use `Importance.Warning` for problems building up, `Notable` for
   ones that can wait; `Critical` belongs to alerts, not advice.
6. Do not duplicate an alert another system already posts; leave the
   threshold to that system or say what the alert does not (the fix).
7. Test it in `Tests/EditMode/AdvisorTests.cs`: quiet below the threshold,
   advice above it, the severity steps.
8. Co-op: if the fix needs a narrower permission than the area's, add the
   check's id to `CoopRoles.FixersOf` (`Core/Politics/CoopRoles.cs`), so it
   reaches the role that can act on it.
