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
   player command, in order, and records it in `CommandQueue.History`. The
   history keeps only the latest `CommandQueue.HistoryCapacity` (8192)
   commands (issue #560). Its indices count from the start of the run:
   `Count` is every command applied, and the ones kept start at
   `CommandQueue.HistoryStart`. Readers (sounds, tutorials, the before and
   after replay, the desync report, the AI mayor) follow it with a cursor
   and start no earlier than `HistoryStart`.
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
  (800 ms per tick), 1 week (5 600 ms) or 1 month of 30 days (24 000 ms, a
  new game's default). The pace changes only through `SetCalendarPaceCommand`,
  so it replays the same. Integer arithmetic throughout.

Game speed (`GameSpeed`: pause, 1x, 2x, 4x, 8x, 16x) only changes how many
ticks run per real second, never what a tick does. `SimTickRateManager` runs
the ticks, drops the backlog after a long stall instead of catching up for
seconds, and ends a frame once its ticks have used `FrameTickBudget`. Space
pauses, `.` and `,` change speed, `/` runs until something needs the player
(`RunUntil`), F6 cycles the pace.

## Determinism

Kept where it is cheap:

- Fixed tick, no `Time.deltaTime` in simulation code.
- Random numbers from `SimRandom.ForTick(worldSeed, streamId, tick)` or
  `SimRandom.ForEntity(...)` inside parallel jobs.
- Player actions only through commands, applied at tick boundaries.

That makes bugs reproducible from a seed and a command log, and leaves
lockstep multiplayer possible later, without promising it.

## Commands on the wire

Lockstep sends player commands between machines as bytes
(`Commands/Net/CommandCodec.cs`, issue #371): `CommandCodec.Encode(command)`
and `CommandCodec.Decode(bytes)`. The network layer carries those bytes as
they are. Decoding throws a `CommandCodecException` with a reason for
anything malformed, unknown or too big. No command needs any code of its own
to travel.

**What travels.** A command's instance fields, public and private, readonly
included, its base classes' first, each class's sorted by name. These are
**not** sent:

- `Entity` values, and arrays, lists or dictionaries of them. An entity is an
  index into one machine's world.
- Fields marked `[NonSerialized]` or `[NotSent]` (`Commands/Net/WireSchema.cs`;
  on an auto-property it marks the backing field).
- Backing fields of auto-properties whose setter is not public:
  `{ get; private set; }` results such as `Reason`, `CostCents` and `Placed`.
  Get-only auto-properties (`{ get; }`) are inputs and
  travel, and so do public setters such as `AsState`. An `IIssuedCommand`'s
  `Issuer` is marked `[NotSent]`. `ApplyCommandsSystem` sets it from the
  frame's issuer for every issuer but the rules, so a sent command and its
  applied copy encode alike (`SentCommands`).
- Fields marked `[RulesOnly]` (issue #499): what only the rules, a script or
  the scenario editor may set. That is `Approved` (politics' approved copy),
  `Editor` and `InScenarioEditor`, `Context` (a `TerraformContext`),
  `Authority` (a `PlanAuthority`), `Scripted` (a script's disaster),
  `CapacityOverride`, `Instant`, `ByPolitics` and `TestCity` (the console's free
  street grid). A decoded command has the
  attribute's peer value (`TerraformContext.Game`, `PlanAuthority.Player`) or
  the type's default, whatever the sender put there. The constructor's value
  is never used, since a constructor reads this machine's editor flag. So a
  peer cannot claim a vote was won, build for free as the editor, or skip the
  god-mode check. A multiplayer game is never the scenario editor, so the
  receiver's value is the right one. On one machine a command keeps what the
  code that made it set. A tax rate's bounds come from the economy's rules
  (`SetTaxRateCommand.Bounds`), not from the command.
- Fields of a type the codec cannot send: delegates, `object`, classes from
  outside the game, a struct from outside the game other than the plain math
  ones. Such a field must hold its default value when the command is
  encoded, or encoding fails and names the field.

A decoded command is made without running its constructor
(`RuntimeHelpers.GetUninitializedObject`), then every sent field is set. A
field that is not sent gets what its initializer would give (a result's
`-1`, a `Refusal` of "Not applied yet."). The codec reads this once per type
from an object built by the constructor with default arguments. Only
numbers, enums and strings are copied that way. A `List`, `Dictionary` or
`HashSet` field is a new empty one. **Every machine, the sender included,
must apply the decoded command, not its own object.** A dictionary or set is
rebuilt with the default comparer, and a field declared `IReadOnlyList<T>`
comes back as a `List<T>`.

**Types.** Numbers, `bool`, `char`, `decimal`, strings, enums, nullables,
one-dimensional arrays, `List<T>`, `HashSet<T>`, `Dictionary<K,V>`, fields
declared as `IEnumerable<T>`, `IReadOnlyList<T>`, `IList<T>`, `ICollection<T>`
or `IReadOnlyCollection<T>` (decoded as `List<T>`), `IDictionary` and
`IReadOnlyDictionary` (decoded as `Dictionary`), and structs and classes
of the game, whose fields follow the same rules at any depth. Structs from
outside the game are limited to Unity.Mathematics, `System.Numerics` and
UnityEngine vectors and matrices, `DateTime`, `TimeSpan`, `Guid`,
`KeyValuePair` and value tuples. A field declared as an interface, an
abstract class or a class with subclasses (`ISimCommand Payload`) carries
its concrete type's name first.

**Format 1.** One byte for the format (`CommandCodec.Format`, bumped when
these rules change), the command's wire name (its full type name, with
generic arguments spelled out and no assembly versions), then the fields:

- Integers are LEB128 varints, zigzag for signed ones (`ushort` and `char`
  are 2 bytes).
- `float` and `double` are their raw IEEE bits, little-endian, so NaN
  payloads and negative zero survive.
- `bool` and null flags are 0 or 1.
- Strings, arrays and collections start with their length plus one (0 for
  null). Strings are UTF-8.
- Structs are their fields one after another. A class has a null flag, then
  its fields. A polymorphic field has its type name, or a 0 byte for null.

The same command always gives the same bytes. Decoding accepts only
canonical bytes: no overlong varints, no flags other than 0 and 1, no
invalid UTF-8, no duplicate keys, nothing left over at the end. So
`Encode(Decode(b))` gives back `b`. `CommandCodec.Schema.Fingerprint()`
hashes every command's layout, so a lobby can check that two machines
encode alike.

**Safety.** Decoding creates only types on a whitelist. The whitelist holds:

- the concrete `ISimCommand` classes of the game's assemblies (OpenSkylines.*,
  without `OpenSkylines.Editor` and the tests) and the registered ones;
- the types their fields reach;
- for each polymorphic field, the concrete classes in those assemblies that
  it can hold.

A peer's type name is looked up only in that list, never with
`Type.GetType`. Classes with a finalizer are refused, since a finalizer would
run on an object no constructor made. Every length and count is bounded
(`WireLimits`): 16 MiB per command, 1 MiB per string, 4 M elements per
collection and 8 M per command, 32 levels of nesting (an object graph with a
cycle is refused, not looped), and 512 bytes per type name. A count larger
than the bytes left could hold is refused before anything is allocated.

**A peer's values** (issue #500). No constructor runs on a decoded command,
so the limits constructors keep (a brush radius, a count of trips, arrays
that go together) are checked again. The game's codec sets
`WireLimits.FiniteNumbersOnly`, which refuses NaN and infinities in a
command's own number fields: floats, doubles, vectors and arrays of them.
Bounds checks written as `x < min` are false for NaN. A field that means
something by NaN or an infinity is marked `[AllowNonFinite]`:
`TriggerDisasterCommand.Severity` ("drawn"), `SetIntakeLevelCommand.Level`,
`BuildWallCommand.Top`, `Foot` and `BandM`, and `TerraformCommand.Budget`.
Numbers inside the game's own classes and mixed structs are left to their
command. A command with limits of its own implements `IValidatedCommand`:
`Validate()` reads only its fields and returns why it is out of bounds, or
null. `CommandCodec.Decode` refuses such a command, `Encode` refuses to send
one, and `ApplyCommandsSystem` refuses one from any issuer before it applies.
`ApplyCommandsSystem` also catches what an `Apply` throws. It logs it and goes
on with the tick's other commands. Every machine applies the same command to
the same state, so all of them stop at the same point.

**Mods.** Lua plugins issue the game's own commands, so they need nothing.
A trusted C# plugin that defines its own `ISimCommand` calls
`CommandCodec.Register(typeof(MyCommand))` on every machine when it loads.
The classes that command's fields reach in the plugin's assembly can then
travel inside it. An assembly named `OpenSkylines.*` is picked up without
registering. A command class added to the game (such as
`Commands/MultiplayerCommands.cs`) is picked up automatically.

**Player builds.** The codec reads fields by reflection, so managed code
stripping must leave every command type and field in place. The project
builds players with Mono and no stripping level set, which means Disabled.
Its assemblies came out of the last Windows build byte for byte. In case
the backend or the level ever changes, `Commands/Net/link.xml` keeps every
type of the game's assemblies and of Unity.Mathematics.

To fail loudly rather than desync, every player build gets
`StreamingAssets/command-schema.txt` (`CommandSchemaBuildStep`, an editor-only
build step). The file holds the editor's `CommandCodec.GameManifest()`: the
fingerprint, then each command with its count of fields sent and fields in
all. At its first use, the player compares that file with its own manifest,
before plugins register their commands. If a command or a field is missing,
or the layouts differ, it logs an error naming them. `CommandCodec.BuildProblem`
then says why, and every `Encode` and `Decode` throws a
`CommandCodecException`, so the game cannot join or host. A player without
the file logs an error but carries on.

**Tests.** `CommandWireTests` (.NET suite) covers the format on stand-in
types: every kind of field, results and entities not sent, initializers,
limits, truncation at every length, random byte flips (whatever decodes
re-encodes to the same bytes), unknown types and polymorphic whitelists.
`CommandCodecTests` (Unity) finds every game command by reflection and
checks that the codec knows it. It lists the fields the codec cannot send,
failing if one is a readonly input. It fills every command with sample
values (`WireSamples`), encodes, decodes and re-encodes, and checks that the
bytes are identical. It also round-trips a real `BuildRoadCommand` and a
`PlayerDroppedCommand`.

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
