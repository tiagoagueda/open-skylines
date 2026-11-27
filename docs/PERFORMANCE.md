# Performance

What the game must run at, milestone by milestone, and the benchmark tests
that time its hot paths. The roadmap owns performance per milestone rather
than leaving it to the end (see [ROADMAP.md](ROADMAP.md), "Performance and
scale"); this page holds the figures. Issue #378.

The targets are design targets: each milestone may revise its own row before
it starts, never silently after. A milestone is not done while its row is
missed on the reference machine.

## The reference machine

A mid-range desktop of 2022: 6 cores and 12 threads at about 4.5 GHz (Ryzen 5
7600 or Core i5-12600 class), 16 GB of memory, a GTX 1660 Super or RX 6600
class graphics card, an SSD, 1920 × 1080. The minimum machine (4 cores, 8 GB,
integrated graphics of 2020) must stay playable at 30 frames a second with
lower graphics settings.

## Frame and tick budgets

The simulation ticks 30 times a second at 1x (`SimConstants.TicksPerSecond`),
so at 4x it runs 120 ticks a second, two per frame at 60 frames a second.
From that:

- **Frame**: 60 frames a second (16.7 ms) at 1x on the reference machine;
  never under 30 (33 ms) at 4x or in the busiest moment of a milestone's
  largest city.
- **Average tick**: the simulation's share of the main thread, every system
  in `SimulationTickGroup` together. At most 4 ms from M2 on (2 ms in M1), so
  two ticks at 4x take at most half a frame.
- **Worst tick**: at most 16 ms, one frame, including the periodic work: an
  economy hour, a utility solve (every 10 calendar minutes, so every 25 ticks
  at the fastest pace), the morning's day plan, the month's close. Work that
  cannot fit is spread over ticks or moved into jobs, never left as a stall.
- **Saving** must not freeze the game for more than a second (writing to disk
  can go on in the background); **loading** a milestone's largest city takes
  at most the time in the table below.
- **Memory**: the milestone's largest city under 6 GB on the reference
  machine.

## Targets per milestone

Map is the whole loaded map (terrain, imported roads); the buildable area is
the governed municipality's. Agents are vehicles and pedestrians moving at
full detail at once; everyone else is summed (see the roadmap decisions on
1:1 population and sampled trips).

| Milestone | Map | Population | Agents at full detail | Also | Average tick | Worst tick | Load |
| --- | --- | --- | --- | --- | --- | --- | --- |
| M1. Roads that carry traffic | 4 km buildable (`SimConstants.MapSizeMetres`), terrain up to 24 × 16 km | None | 2 000 cars on 150 signalled junctions | Routes for 2 000 trips | 2 ms | 8 ms | 2 s |
| M2. A town grows | Real places up to 50 km a side | 20 000 residents, 8 000 households | 5 000 | 250 firms; power and water networks of 2 500 junctions | 4 ms | 16 ms | 5 s |
| M3. Below the surface | Up to 50 km, with geology | 40 000 | 6 000 | Sewage, storm drains and groundwater on the same networks | 4 ms | 16 ms | 6 s |
| M4. Services and a living population | Up to 100 km; neighbours coarse | 100 000 (40 000 households) | 10 000 | Service coverage by travel time, environment fields, weather | 4 ms | 16 ms | 10 s |
| M5. Getting around | Up to 100 km | 150 000 | 15 000, with buses, trams, metro and bikes | Mode choice per trip | 4 ms | 16 ms | 12 s |
| M6. The local economy and trade | Up to 200 km | 200 000 | 15 000 | 2 000 firms, cargo | 4 ms | 16 ms | 15 s |
| M7. Politics | Up to 200 km | 200 000 | 15 000 | Opinions of every household | 4 ms | 16 ms | 15 s |
| M8. Sea, air and the rest | Up to 200 km | 250 000 | 20 000, with ships and planes | | 4 ms | 16 ms | 20 s |
| M9. Natural disasters | Up to 200 km | 250 000 | 20 000 | A disaster's worst tick may reach 33 ms while it lasts | 4 ms | 16 ms (33 ms in a disaster) | 20 s |
| M10. Plugins | Up to 200 km | 250 000 | 20 000 | All plugins' Lua together at most 1 ms a tick | 4 ms | 16 ms | 20 s |
| M11. Multiplayer | Up to 200 km | 250 000 over up to 4 municipalities | 20 000 | State hash for desync checks at most 5 ms | 4 ms | 16 ms | 25 s |

## Hot-path budgets and benchmarks

Each hot path has a budget on the reference machine at the current
milestone's scale, and a benchmark test that times it on a fixed seeded
scenario. The budgets follow from the tick budgets above: anything that runs
inside one tick fits the worst tick with room for the rest.

| Hot path | Scenario | Budget (median) | Test |
| --- | --- | --- | --- |
| Traffic step | 12 × 12 signalled grid (1.1 km), 2 000 car trips leaving over a minute, timed for 30 s after a minute | 2 ms a tick | `SimulationBenchmarks.TrafficTickOfABusyGrid` |
| Pathfinding | One car route between seeded lanes of a 20 × 20 grid | 0.5 ms a route | `SimulationBenchmarks.PathfindingAcrossATown` |
| Pathfinding, hierarchical | One car route over 3 km across a 60 × 60 signalled grid (28 000 lanes), cells worked out in the warm-up | 12 ms a route (plain search: 40 ms) | `PathfinderHierarchyBenchmarks.PathfindingAcrossACity` |
| Route overlay | One route over 40 km across a 200 km region of country roads and towns (100 000 nodes); every cell worked out again | 5 ms a route (plain A*: 60 ms); 5 s for every cell | `RouteOverlayBenchmarks.RoutesAcrossARegion` |
| Utility solve, power | 50 × 50 corners 100 m apart, a consumer at each, 100 transformer kiosks | 8 ms a solve | `CoreBenchmarks.PowerSolveOfATown` |
| Utility solve, water | The same streets as mains on rolling ground, two works on a hill | 16 ms a solve | `CoreBenchmarks.WaterSolveOfATown` |
| Economy day | 8 000 stand-in households, 244 firms, one road link, after a month | 48 ms a day (24 hours, 2 ms an hour) | `CoreBenchmarks.EconomyDayOfATown` |
| People day plan | 8 000 generated households with jobs and schools, a Monday, one thread, then the departure sort | 20 ms | `SimulationBenchmarks.DayPlanOfATown` |
| Save, economy | The economy above written into a save file (deflate included) | 150 ms | `CoreBenchmarks.EconomySavesAndLoadsThroughTheSaveFile` |
| Load, economy | Read back from that file | 150 ms | the same |
| Save, traffic | The busy grid's traffic written into a save file | 30 ms | `SimulationBenchmarks.TrafficSavesAndLoadsThroughTheSaveFile` |
| Load, traffic | Read back onto the network | 30 ms | the same |

In the game the day plan is a parallel Burst job, so the single-thread
figure is the upper bound.

### Last measured

On the development machine (Windows, .NET 8, under load from other work, so
noisy). 27 November 2026, before the traffic performance pass:

| Hot path | Release | Debug | Against budget |
| --- | --- | --- | --- |
| Utility solve, power | 6.2 ms | 9.2 ms | Within |
| Utility solve, water | 53 ms | 55 ms | **Over** (about 3 times) |
| Economy day | 49 ms | 119 ms | About at budget |
| Save, economy | 117 ms | 89 ms | Within |
| Load, economy | 29 ms | 25 ms | Within |

28 November 2026, after it (issue #143; Release, `dotnet test -c Release
--filter TestCategory=Benchmark`, the machine as busy):

| Hot path | Median | Against budget |
| --- | --- | --- |
| Utility solve, power | 1.7 ms | Within (21 %) |
| Utility solve, water | 5.8 ms | Within (37 %) |
| Economy day | 15 ms | Within (32 %) |
| Save, economy | 45 ms | Within |
| Load, economy | 14 ms | Within |

The same solves timed side by side in one process, old code against new,
steady state after warm-up: water 7.0 ms before, 2.1 ms after (3.3 times
faster); power 1.1 ms before, 0.7 ms after; both give exactly the same flows,
heads and service as before. The day-to-day spread on this machine is large
(the 53 ms above was the same old code under heavier load), so compare
figures from one run only.

28 November 2026, after the water pressure became a network solve (issue
238: four Newton steps, each a sparse Cholesky factor of 2 500 free heads,
in `Core/Utilities/WaterPressure.cs`): the water solve's median was 10.3 ms
(65 % of its budget) in a Release run where power took 2.7 ms (so the
machine was about 1.6 times busier than for the table above). Side by side
in one process, fastest of 20: 7.4 to 10 ms against 2.8 to 3.6 ms for the
highest-head estimate it replaces, about 2.5 times the old cost. Most of it
is the factorisations (about 1.2 million multiply-adds each); the order and
the factor's shape are worked out once and kept with the network, since it
is solved again every 10 minutes with the same pipes. If it ever needs to
be faster: a supernodal factor, or fewer factorisations by reusing one as a
preconditioner (tried: about even on this grid).

The Unity-side benchmarks (traffic step, pathfinding, day plan, traffic save
and load) have still not been run in the Test Runner. The traffic step was
timed in plain .NET instead, on the same scenario as
`SimulationBenchmarks.TrafficTickOfABusyGrid` built from the game's own
traffic sources: 0.41 to 0.43 ms a tick with 1 930 cars moving, a fifth of
the 2 ms budget, the same before and after the pass. Mono in the editor is
slower than .NET 8, so fill in the table from the Test Runner before calling
M1 met.

### Findings of the traffic performance pass (issue #143)

- **Water solve, over budget: fixed.** Most of the time went to the maximum
  flow search (Dinic's algorithm, `Core/Utilities/FlowNetwork.cs`) searching
  the whole network breadth first in every phase, although every consumer has
  an arc to the sink, so the sink is near; and the heads' Dijkstra keeping a
  sorted set with removals. The breadth-first search now stops at the sink's
  level (nodes further out are dead ends for the paths it looks for, so the
  same paths and the same flows come out), the arcs live in arrays instead of
  lists, and the heads use a binary heap that skips stale entries (a node's
  final head does not depend on the order nodes settle in). Power and
  drainage, which use the same flow search, gain too.
- **Finished traffic agents: no longer kept for ever.** Every trip ever made
  stayed in memory and in saves, with its route; household trips add many a
  day. Finished agents are now kept for an hour of the movement clock after
  their trip ended (`TrafficSim.FinishedKeptTicks`), then forgotten
  (`Simulation/Traffic/TrafficSim.Agents.cs`). Ids are still handed out in
  order and never reused, so every id held elsewhere (household trips, parked
  cars, freight, bus runs, the inspector) keeps meaning the same trip; a
  forgotten id reads as a bare finished agent. What is forgotten depends only
  on the ticks trips ended, so the same city keeps the same agents and saves
  the same bytes, and a loaded game forgets the same agents at the same ticks
  (traffic save section version 5). In a 90-minute run with 150 new trips a
  minute on the 12 × 12 grid, the traffic save stops growing after the first
  hour (about 480 kB) instead of growing by about 60 kB every 15 minutes for
  ever, and the agents kept stay at about an hour's trips. The per-tick
  accelerations are also indexed by place in the active list rather than by
  id, so that array no longer grows with every trip made.
- **Traffic step: within budget; not moved to Burst yet.** The profile of the
  busy grid is flat: moving vehicles (car following, keeping clear, letting
  others in) is about 60 % of a step, junction requests 20 %, admitting at
  junctions 15 %, and no single loop stands out; the cost is walking
  agents, routes and queues that are C# objects. Burst cannot touch those, so
  moving the movement and junction loops to jobs means first moving the
  ticked agents' state (place, speed, step, leader) into native arrays kept
  in step with the objects, and then making sure a Burst-compiled
  car-following step gives bit-for-bit the floats the managed one gives on
  every machine (Burst's deterministic float mode, no fused multiply-add),
  or saves and replays would differ between the editor and a player. That is
  worth doing when the step leaves its budget (M4 and later, 10 000 agents
  at full detail), not before; the step is about a fifth of its M1 budget.
- **OSM street import: spatial index left for later.** Each imported piece
  goes through `RoadNetworkEditor`, whose `FindNode`, `FindSegment` and the
  crossing search scan every road node and segment, so an import of n pieces
  costs about n² checks. An index is not contained: the editor is shared by
  every road tool, the network changes in several places (new nodes and
  segments, splits at crossings, removals), each of which would have to keep
  the index right, and among equally near nodes the scan picks the last in
  the ECS query's order, which a grid would have to reproduce exactly or
  imported cities would come out differently. Planned: a grid of node and
  segment bounds owned by the editor, updated in `CreateNode`,
  `CreateSegment`, `SplitSegment` and `RemoveSegment`, with ties broken by
  entity index in both the scan and the index.

## Running the benchmarks

All benchmark tests carry the NUnit category `Benchmark`. They live in
`Tests/EditMode/`: `CoreBenchmarks.cs` (Unity-free, also in the .NET
solution), `SimulationBenchmarks.cs` (Unity only) and the helper
`Benchmark.cs`.

```
dotnet test DotNet/OpenSkylines.Pure.sln -c Release --filter TestCategory=Benchmark --logger "console;verbosity=normal"
dotnet test DotNet/OpenSkylines.Pure.sln --filter TestCategory!=Benchmark      # everything else
Unity -batchmode -nographics -projectPath . -runTests -testPlatform EditMode -testCategory Benchmark -testResults bench.xml
```

Each benchmark warms up, runs its hot path a fixed number of times and
prints one line per result (`[benchmark] name: median, mean, min, max over
n runs; budget, share of it`) to the test output.

**They do not fail on slow machines by default.** A benchmark fails only
when its median is 25 times over budget (`Benchmark.Slack`), which a working
build on any machine, Debug or Release, CI runner or laptop, does not reach
unless something became far slower (an accidental quadratic loop, say). So
they run with the other tests and still catch the worst regressions. On the
reference machine, with a Release build and nothing else running, set:

| Variable | Effect |
| --- | --- |
| `OPENSKYLINES_BENCH_STRICT=1` | The budget itself is the limit: a benchmark over budget fails. |
| `OPENSKYLINES_BENCH_REPORT=<path>` | Appends every result to a CSV file (`utc,name,runs,median_ms,mean_ms,min_ms,max_ms,budget_ms`), to keep a history. |

The scenarios are seeded (`Benchmark.Seeded`, SplitMix64, so the same on
every runtime) and never touch the game's own state; they don't change how
the simulation behaves. Each also checks its scenario is meaningful (most of
the town is powered, nearly every trip has a route, the streets are busy) so
a benchmark cannot pass by timing nothing.

## Adding a benchmark

When a milestone adds a hot path, add its row to the budget table and a test
with `[Category(Benchmark.Category)]` that builds a seeded scenario at the
milestone's scale and calls `Benchmark.Measure(name, budgetMs, warmup, runs,
action)`. Put Unity-free ones in `CoreBenchmarks.cs` so the .NET run covers
them.

## Not yet covered

- Frame time: rendering, presentation and UI are not benchmarked. That needs
  play-mode tests in a player build (Unity's Performance Testing package or a
  scripted camera flight through a saved city) on the reference machine.
- A whole ECS world's save and load (`WorldSaver` with every section) on a
  saved M2 city; the benchmarks time the economy's and traffic's chunks and
  the save file, which are most of it.
- Average and worst tick of the whole `SimulationTickGroup` in a running
  city, which needs the same play-mode setup.
- A CI job on the reference machine with strict mode and the CSV history;
  see [CI.md](CI.md).
