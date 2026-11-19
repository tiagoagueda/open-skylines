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
   decided from `SimClock.Tick`.
3. `SimClockSystem` (last): advances `SimClock.Tick`.

One in-game minute is `SimConstants.TicksPerGameMinute` (30) ticks, so at 1x
speed a game minute takes one real second and a game day 24 real minutes.
Speed controls and pause come with the first UI.

## Determinism

Kept where it is cheap:

- Fixed tick, no `Time.deltaTime` in simulation code.
- Random numbers from `SimRandom.ForTick(worldSeed, streamId, tick)` or
  `SimRandom.ForEntity(...)` inside parallel jobs.
- Player actions only through commands, applied at tick boundaries.

That makes bugs reproducible from a seed and a command log, and leaves
lockstep multiplayer possible later, without promising it.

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
