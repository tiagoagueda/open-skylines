# Advisors

Advisors watch the city and post warnings with a suggested fix to the
notification timeline, one advisor per area (finance, planning, transport,
utilities, ...). The player can switch each one off. Design:
[design/PLAYER.md](design/PLAYER.md#advisors-decided-19-november-2026).
This is the framework and the first checks (issue #95); the full set by area
is #96.

## Where things are

| Piece | File |
| --- | --- |
| The board (cadence, memory, cool-downs, mutes), readings, check base class | `Core/Advisors/AdvisorBoard.cs` |
| The first checks | `Core/Advisors/FirstChecks.cs` |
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
   its limit, last closed month's net), the people recount (workers, job
   seekers), the trips that ended since the previous day and how many of
   them were removed as gridlocked or stuck, and the last utility solve
   (power and water demand, served, capacity, unconnected consumers).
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
reads, so mutes (a per-player setting) cannot change the simulation. The
board's memory is not saved: after a load or a new game
(`NotificationFeed.Cleared`) standing advice is given once more.

## Muting

`UserSettings.MutedAdvisors` holds the areas switched off, from the settings
page or from the eye button on an advisor's entry in the timeline (shown on
entries whose source is `advisor.<area>`). The UI installs
`AdvisorSystem.IsMuted` at start-up so the simulation can ask without
depending on the UI. Muting stops new advice from that area; entries already
in the timeline stay.

## The first checks

| Id | Area | Cadence | Says something when | Severity |
| --- | --- | --- | --- | --- |
| `finance.deficit` | Finance | monthly | the last closed month spent more than it took in (not with unlimited money) | 1; 2 under 12 months of cash left; 3 under 3 months or overdrawn |
| `finance.debt` | Finance | monthly | debt is 80 % of the legal limit or more, but not over it (over it is the budget's own critical alert) | 2 from 95 % |
| `planning.jobs` | Planning | daily | unemployment is 10 % or more of a labour force of at least 100 | 2 from 20 % |
| `transport.jams` | Transport | daily | at least 10 trips, and 5 % of the day's ended trips, were removed as gridlocked or stuck | 2 from 15 % |
| `utilities.power`, `utilities.water` | Utilities | daily | under 95 % of demand is served, and some supply exists; the fix tells too little supply (capacity under demand) from a network that cannot carry it | 2 under 75 % |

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
