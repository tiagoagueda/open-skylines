# Architecture

OpenSkylines splits the game into four layers. Dependencies point down only.

```
Presentation   camera, input, tools UI, overlays, audio      (GameObjects)
     |  reads state, enqueues commands
Commands       ISimCommand, CommandQueue, ApplyCommandsSystem
     |  applied at the start of a tick
Simulation     ECS systems on a fixed tick                     (DOTS)
     |
Core           components and plain data; the save format
```

## The tick

`SimulationTickGroup` runs inside Unity's `SimulationSystemGroup` with a fixed
rate of `SimConstants.TicksPerSecond` (30) ticks per real second at 1x speed.
If a frame is slow, the group runs several ticks to catch up, so simulation
results never depend on frame rate.

Inside a tick:

1. `SimTickBeginGroup` (first): `ApplyCommandsSystem` applies every queued
   player command, in order, and records it in `CommandQueue.History`.
2. Simulation systems. Fast systems (traffic) run every tick. Slow systems
   (economy, demand, land value) belong in sub-groups that run every N ticks,
   decided from `SimClock.Tick`. Calendar systems (daily, monthly, yearly)
   check `SimClock.StartedNewDay`, `StartedNewMonth` and `StartedNewYear`.
3. `SimClockSystem` (last): advances both clocks.

## Two clocks

`SimClock` holds two clocks that advance together, once per tick:

- **Movement clock** (`SimClock.Tick`). Each tick is `SimConstants.TickSeconds`
  (1/30 s) of real time for everything that moves, so vehicles and people
  move at their real speeds whatever the pace.
- **Calendar clock** (`SimClock.CalendarMs`, milliseconds since 1 January 1970,
  decoded by `Core/Calendar/GameCalendar.cs`). It advances by a fixed number
  of milliseconds per tick set by the `CalendarPace`: 1 hour of play = 1 day
  (800 ms per tick, the default), 1 week (5 600 ms) or 1 month of 30 days
  (24 000 ms). The pace changes only through `SetCalendarPaceCommand`, so it
  replays the same. Integer arithmetic throughout.

Game speed (`GameSpeed`: pause, 1x, 2x, 4x) only changes how many ticks run
per real second, never what a tick does. `SimTickRateManager` runs the ticks
and drops the backlog after a long stall instead of catching up for seconds.
Until the game UI exists: Space pauses, `.` and `,` change speed, F6 cycles
the pace.

## Determinism

Kept where it is cheap:

- Fixed tick, no `Time.deltaTime` in simulation code.
- Random numbers from `SimRandom.ForTick(worldSeed, streamId, tick)` or
  `SimRandom.ForEntity(...)` inside parallel jobs.
- Player actions only through commands, applied at tick boundaries.

That makes bugs reproducible from a seed and a command log, and leaves
lockstep multiplayer possible later, without promising it.

## Saves

Each system saves its own state through a `SaveSection` (see
[SAVES.md](SAVES.md)). Entities that a save must refer to carry a
`PersistentId` from a saved counter, so a city saves to the same bytes
however its entity indices were shuffled, and `WorldSaver.StateHash` can
compare two runs.

## Presentation

GameObjects and MonoBehaviours, because the hot path is not here and the tooling
is better. Presentation reads ECS data through `World.DefaultGameObjectInjectionWorld`
queries and never writes components; it changes the city only by enqueuing
commands. Rendering of many agents and buildings uses Entities Graphics; road and
terrain meshes are generated from simulation data.

## What exists in week 1

| Piece | File |
| --- | --- |
| Constants (tick rate, map size) | `Core/SimConstants.cs` |
| Clock singleton | `Core/SimClock.cs`, `Simulation/SimClockSystem.cs` |
| Deterministic random | `Core/SimRandom.cs` |
| Tick group | `Simulation/SimulationTickGroup.cs` |
| Commands | `Commands/ISimCommand.cs`, `CommandQueue.cs`, `ApplyCommandsSystem.cs` |
| RTS camera | `Presentation/Cameras/RtsCameraController.cs`, `RtsCameraMath.cs` |
| Debug overlay | `Presentation/Debugging/SimDebugOverlay.cs` |
| Project setup (URP, scene) | `Editor/ProjectSetup.cs` |
