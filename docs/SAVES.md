# Saved games

How a city is written to disk and read back. Code: `Core/Saving` (format,
sections, migrations), `Simulation/Roads/RoadSaveSection.cs`, `UI/Saves`
(files, autosave, console commands) and `UI/GameFlow.cs` (`LoadGame`).

## What a save holds

| Part | Where | How |
| --- | --- | --- |
| Both clocks | `core.clock` | Tick, calendar time, previous calendar time, pace |
| Random state | `core.clock` | Nothing extra: every stream is derived from the world seed, a stream id and the tick (`SimRandom`, Lua's `math.random`), so seed and tick are the whole state |
| Game setup | `core.game` | Mode, scenario, cheats, pace, traffic sides, disasters, seed, start date, ruleset, mods switched on; editor or game, terraforming spent |
| Layer 0 | `core.map` | **Referenced, never copied**: the map's folder and its `map.json` text (an invented map's `map.json` is just its generator settings, so it is rebuilt exactly) |
| Layer 1 | `core.map` | **Delta**: only the terraformed 256x256 tiles (`MapStorage.WriteLayer1`) |
| Category layers | `core.map` | Only the changed tiles of each layer, such as the land-use plan (`MapStorage.WriteLayerChanges`) |
| Mods and ruleset | header | The exact packages and versions in load order (`ModSetRecord`) and the ruleset's full id, and whether a scenario imposed it |
| Weather and climate change | `sky.weather` | This hour's weather, the day's plan, snow on the ground, forced weather, and the climate-change setting (see [SKY.md](SKY.md)) |
| Politics | `politics` | Parties, seats, coalition, proposals, promises, elections, news, households' opinions (outside ECS, see [POLITICS.md](POLITICS.md)) |
| ECS entities | one section per system | Roads (`core.roads`, with the cables and mains under them), utilities (`utilities.networks`: points, lines, facilities, reservoir levels, operators); every new system adds its own |

Not saved: commands queued but not yet applied (a save is taken between
ticks, after the last one), the command history, the notification timeline,
and derived data (meshes, lanes), which is rebuilt. Lua rulesets must keep no
state of their own: state belongs in the world, changed through commands.

## The file

`<persistent data>/Saves/<name>.ossave`:

```
uint32  "OSSV"
int32   format version (SaveFile.CurrentFormatVersion, 1)
int32   header length, header      uncompressed, so the load page reads it fast
deflate:
  int32   chunk count
  chunk   string id, int32 version, int32 length, bytes     (one per section)
  uint64  FNV-1a hash of the chunks                           (catches damaged files)
```

The first chunk, `core.entities`, lists the persistent id of every entity a
section owns, and the id counter. Files are written to `name.ossave.tmp`
first and then renamed, so a crash never leaves half a save.

## Adding your system to saves

Every thread that adds state (traffic, zoning, utilities, people, the
economy...) writes one section. Nothing else needs editing: sections are found
by their attribute, also in C# mods.

```csharp
[SaveSection]
public sealed class HouseholdSaveSection : SaveSection
{
    public override string Id => "people.households";   // unique, never changes
    public override int Version => 1;                    // bump when the layout changes
    public override int Order => 300;                    // after the map (0), clock (10), game (20), roads (100)

    // Entities with any of these are this section's: they get persistent ids,
    // are destroyed before a load and exist (empty) before any section reads.
    public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<Household>() };

    public override void Write(SaveWriter w)
    {
        List<Entity> households = w.Owned(ComponentType.ReadOnly<Household>()); // persistent-id order
        w.Out.Write(households.Count);
        foreach (Entity h in households)
        {
            Household data = w.EntityManager.GetComponentData<Household>(h);
            w.WriteOwned(h);              // the record's key
            w.Out.Write(data.People);
            w.WriteEntity(data.Home);     // a reference: a building owned by the zoning section
        }
    }

    public override void Read(SaveReader r)
    {
        int count = r.In.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            Entity h = r.ReadEntity();    // already created, with its PersistentId
            r.EntityManager.AddComponentData(h, new Household { People = r.In.ReadInt32(), Home = r.ReadEntity() });
        }
    }

    // Optional: a save made before this system existed.
    public override void ReadMissing(SaveReader r) { }
}
```

Rules:

- **Give your entities persistent ids when you create them**:
  `PersistentIds.Assign(em, entity)`, or add `PersistentId` and set it from
  `PersistentIds.Take(em)` (see `RoadNetworkEditor.CreateNode`). Ids come
  from a counter that is saved, so they are the same on every replay, and
  sections write entities in id order: the same city always saves to the same
  bytes, which is what the determinism check compares. An owned entity
  without an id gets one at save time, in entity order, which is not stable
  across loads.
- **References are persistent ids.** `WriteEntity` / `ReadEntity` for any
  entity, yours or another section's. An entity nobody owns is written as
  `Entity.Null` with a warning.
- **Write every field explicitly** with `w.Out` (a `BinaryWriter`).
  `WriteRaw<T>` dumps an unmanaged struct as bytes; quick, but then any change
  to the struct needs a version bump.
- **Singletons that nothing refers to** (like `RoadNetwork`) need not be
  owned: write their values and set them on read.
- **Static state** (outside ECS) can be saved the same way, as
  `GameSaveSection` does for `GameSetup` and `GameSession`.
- Sections are read in `Order`, map first. Reading leaves unknown chunks out
  with a warning (a mod that was removed) and refuses chunks newer than the
  game.

## Versions and migrations

Two levels, both in `SaveMigrations`:

- **A section's layout.** Bump `Version`. Then either read the old layout in
  `Read` (`r.Version` says which) or register a byte upgrade, so `Read` only
  knows the current layout:
  `SaveMigrations.RegisterSection("people.households", 1, bytes => ...)`
  turns version 1 bytes into version 2.
- **The container**, or data moving between sections (a rename, a split).
  Bump `SaveFile.CurrentFormatVersion` and register the step from the old
  version in the `SaveMigrations` static constructor:
  `RegisterFile(1, file => file.Find("core.roads").Id = "roads.graph")`.

Steps chain (1 to 2 to 3...) and are kept forever, so a save from any earlier
version opens. A save from a newer version is refused with a message.

## Loading

`GameFlow.LoadGame(path, errors)` checks everything that can fail before it
changes anything:

1. Read the file and its check sum; upgrade it to this version's format.
2. Find the map: the folder it was played on; else any folder under
   `<persistent data>/Maps` with the same `map.json` (the map was moved);
   else, for an invented map, its description alone. A missing real map is
   an error that names it.
3. Resolve exactly the saved package versions and the saved ruleset; missing
   packages are listed.
4. Leave the running city if there is one, make a fresh ECS world, open the
   map, restore every section, and open the city, paused.

## Autosave and quick saves

- **Autosave** every 10 minutes of play (time while not paused) into
  `Autosave 1` to `Autosave 3`, overwriting the oldest. Settings > General >
  Autosave sets the interval or switches it off; the `autosave` console
  command too.
- **F5** saves to `Quicksave`, **F8** opens it.
- The pause menu (Esc) has **Save** (a name, the map and date by default;
  pressing again replaces an existing save) and **Load** (the same list as the
  start menu's Load page, with Delete).
- **Leaving asks to save.** Quitting to the main menu or the desktop (pause
  menu, the window's close button, Alt+F4) and opening another save from a
  city (Load, F8, the `load` command) first ask: save (the Save page, then
  leave; a failed save stays), don't save, or cancel. Nothing is asked when
  the city has not changed since it was last saved, autosaved or opened:
  `SaveGames.HasUnsavedChanges` compares the tick and the command count with
  those at that moment. The HUD shows the question
  (`GameFlow.AskBeforeLeaving`); unattended runs (`-batchmode`,
  `-osscreenshot`) quit without asking.

## Determinism checks

`WorldSaver.StateHash(em)` is a hash of everything the sections save. Two
worlds with the same hash save to the same bytes. The `statehash` console
command prints it; `SaveLoadTests` saves a city mid-game, loads it into a
fresh world, plays the same commands on both and checks the hashes match,
and that saving a loaded game gives the same bytes again. Every system that
adds a section is covered by those tests as soon as the scripted actions
reach it, so extend `SaveLoadTests.PlayerActions` when you add one.
