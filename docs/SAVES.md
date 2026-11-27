# Saved games

How a city is written to disk and read back. Code: `Core/Saving` (format,
sections, migrations), `Simulation/Roads/RoadSaveSection.cs`, `UI/Saves`
(files, autosave, console commands) and `UI/GameFlow.cs` (`LoadGame`).

## What a save holds

| Part | Where | How |
| --- | --- | --- |
| Both clocks | `core.clock` | Tick, calendar time, previous calendar time, pace |
| Random state | `core.clock` | Nothing extra: every stream is derived from the world seed, a stream id and the tick (`SimRandom`, Lua's `math.random`), so seed and tick are the whole state |
| Game setup | `core.game` | Mode, scenario, cheats, pace, traffic sides, disasters, seed, start date, ruleset, mods switched on; editor or game, terraforming spent; (version 2) the achievements whose unlocks the game has (`GameSetup.Achievements`, see [ACHIEVEMENTS.md](ACHIEVEMENTS.md) "Unlocks"; a version 1 save takes the local player's profile) |
| Layer 0 | `core.map` | **Referenced, never copied**: the map's folder and its `map.json` text (an invented map's `map.json` is just its generator settings, so it is rebuilt exactly). A scenario's starting city exported by the scenario editor refers to the map exported with it, with no folder and layer 1 empty (`MapChunk.Rebase`; see "Exporting from the scenario editor" in [RULESETS.md](RULESETS.md)); games started from it refer to the scenario package's map folder |
| Layer 1 | `core.map` | **Delta**: only the terraformed 256x256 tiles (`MapStorage.WriteLayer1`) |
| Terrain detail | `core.map` | From version 2, after the category layers: the detail layer's 64 m tiles at 4, 2 or 1 m, each with its spacing and residual heights, by Z then X (`MapStorage.WriteDetail`, issue #127; see "The detail layer" in [MAPS.md](MAPS.md)). A version 1 save has no detail |
| Category layers | `core.map` | Only the changed tiles of each layer, such as the land-use plan, the district layer, a scenario's redrawn municipal boundary (the territory layer) and the scenario editor's geology: units, strata depths and water table (`geology`, `geology-strata`, `geology-water`; see [GEOLOGY.md](GEOLOGY.md)) (`MapStorage.WriteLayerChanges`). Which municipality is governed comes with the map: an invented map's description says `"Territory": "default"`, a real map has `territory.json` |
| Districts | `core.districts` | Each district's number, name and colour, in number order (`Core/Saving/DistrictSaveSection.cs`, Order 5, right after the map); where they are is the district layer in `core.map`. A save without it opens with no districts |
| Mods and ruleset | header | The exact packages and versions in load order (`ModSetRecord`) and the ruleset's full id, and whether a scenario imposed it |
| Weather and climate change | `sky.weather` | This hour's weather, the day's plan, snow on the ground, forced weather, and the climate-change setting (see [SKY.md](SKY.md)) |
| Road tunnels | `core.tunnels` | Each tunnelled segment, by entity: dig method and bore layout, (version 2) its share of the tunnel's upkeep and electric load, (version 3) whether it is a stretch split from its approaches, and (version 4, issue #225) its construction: the calendar time the works started and their days, 0 once open (`Simulation/Underground/TunnelSaveSection.cs`, Order 105, after the roads). Older saves read their tunnels as open. What the works close (the tunnel, the roads over a cut and cover trench) is derived again. See [TUNNELS.md](TUNNELS.md) |
| Utility galleries | `utilities.galleries` | Each gallery's type, ends on the ground, length and what it cost (its upkeep follows), and which drawn lines are laid in which gallery, by persistent id (`Simulation/Underground/GallerySaveSection.cs`, Order 160, after `utilities.networks`). A save without it opens with no galleries |
| Underground malls | `underground.malls` | Each mall's type, centre on the ground, heading, levels and price, and each shop unit's firm site id and the firm renting it (`Simulation/Underground/UndergroundMallSaveSection.cs`, Order 165, after the stations). The link to a station is derived again. A save without it opens with no malls |
| Snow on the roads | `traffic.road-snow` | The winter service level, the weather hour last stepped, and each road with snow, salt or ice: loose and packed snow, salt hours and the speed it takes, by persistent id (`Simulation/Traffic/RoadSnowSaveSection.cs`, Order 158). A save without it opens with clear roads and the basic service |
| Politics | `politics` | Parties, seats, coalition, proposals, promises, elections, news, households' opinions (outside ECS, see [POLITICS.md](POLITICS.md)); open proposals' payloads, the commands they carry out once approved (`IProposalPayload`: tax, loan, fee, transit line, appointments), from version 2. A payload nothing loaded can read (a mod removed) loads as null with a warning and the proposal falls back to its effect |
| Asset date overrides | `assets.dates` | The scenario's and policies' overrides of asset dates, in deciding order: source, source id, assets, value (`Core/Saving/AssetDateSaveSection.cs`, Order 25, after `core.game`). The packages', the cheat's and the achievements' are not written: they follow the loaded packages and the setup. A save without it has none (see [ASSETS.md](ASSETS.md) "Overriding dates") |
| Rule state | `rules.state` | The `RulesState` singleton (`Core/Rules/RulesSaveSection.cs`, Order 550): sandbox or scenario unlocks, the scenario's outcome and whether the player chose to keep playing after it (version 2; a version 1 save that was won or lost asks again), the features it locked and those unlocked since (with when), objectives met or failed (with when) and the tax rates the municipality set. A save without it opens with no rule state: everything unlocked, default tax rates |
| Scenario being made | `rules.scenario-draft` | In the scenario editor, the scenario's start, objectives and unlocks as the Scenario panel edits them (`ScenarioDraft`, written by `Core/Rules/ScenarioDraftSaveSection.cs`, Order 555; layout `ScenarioDraft.SaveVersion`). Not read while playing. A save without it opens with no draft; the panel then starts one from the game's setup |
| Notification timeline | `core.notifications` | The newest 200 entries (`NotificationSaveSection.Kept`), each with its id, calendar time, area, importance, title, body, place and advisor, and the id counter. Texts are translated when posted, so they are saved as they read. A save without it opens with an empty timeline |
| Camera bookmarks | `camera.bookmarks` | The nine slots: empty, or name and view (`Presentation/Cameras/CameraBookmarksSaveSection.cs`). A save without it opens with the map's bookmarks from this computer (see [CAMERA.md](CAMERA.md)) |
| Zoned buildings and their sites | `zoning.buildings` | Every building with its plot (and plot key), footprint, ground level, zone, storeys and basements, floor area by use, homes, jobs, parking, roof, style seed, package model (`AssetKey`) and (version 3) the year it went up, for its regional style's era (older saves read it as 0: the game's start year); (version 5) its real outline when it is not a rectangle (`FootprintPoint`: the rings' points in order, holes marked; issue #263; older saves have none, every building is its footprint rectangle); the building site (start and end) or demolition (start, end, height standing, and (version 4) for a redevelopment the zone the bigger building goes up under and the floor area it replaces; older saves read plain demolitions) on it, so work in progress carries on where it was; its firm premises (site id, which the economy's firms refer to, and the firm in it) and when its power, water and sewage outages began; the registry's version and next site id (`Simulation/Zoning/BuildingSaveSection.cs`). Buildings get their persistent id when placed. Plots and the utility consumer are derived and rebuilt. A save without it opens with no buildings |
| Households and people | `people.households` | Every household (id, home and its building, months of eviction notice left (version 5), money, rent, satisfaction, commute, cars owned and how many electric, shops and leisure) with its people (id, birth day, education, skill, activity, health, job, wage, workplace, school); what waits for them: today's planned trips and how far through them, trips handed to traffic, outcomes not yet read, job leavers the economy has not heard about yet; which stand-in homes and jobs are taken; the people settings, the household id counter and the population statistics and history (`Simulation/People/HouseholdSaveSection.cs`, Order 450, after the buildings). Household and person ids are kept, so the economy and politics still point at the right households; households get their persistent id when they settle. A save without it opens with nobody |
| Traffic | `traffic.agents` | Every vehicle and pedestrian on the road or about to leave: its route, step, place and speed, its junction request, the queues on lanes and turns, room promised on lanes, who waits at which junction, level-crossing barriers, events still to come, totals and the weather factors in force, the detail mode and area with the players' camera views (`DetailViews`, written after the area only when there are any and flagged in the mode byte's top bit, so older saves read unchanged), (version 2) each trip's gridlock retries and the recent gridlock spots, (version 3) the measured lane speeds the route costs use, by lane and road key, (version 4) the lane-change totals and each agent's last lane change, and (version 5, issue #143) the count of agent ids handed out, then only the agents still kept, each with its id: those on their way and those whose trip ended within the last hour of the movement clock, with the tick it ended (`TrafficSim.WriteState`; versions 1 and 2 still read, with free-flow costs, 1 to 3 with nobody having changed lanes lately, and 1 to 4 with their finished agents forgotten on loading); the vans and lorries carrying the economy's goods with their bay bookings; parked cars by place (kerbs, car parks and, from issue #172, buildings' yards and basements, keyed by the building's persistent id), car trips heading for a bay, stays, the electric fleet with every battery's charge, cars on charge and cars waiting for recovery (`Simulation/Traffic/TrafficSaveSection.cs`, Order 520). Read at once: the lanes are built from the loaded roads and the traffic put back on them, then the parking and lines. Lanes are numbered and keyed by the roads' persistent ids, so a loaded game's lanes match the saved ones; if they do not, agents are put back by road key and those whose lane has gone are dropped. A demo grid is not saved. A save without it opens with empty roads |
| Public transport in motion | `transport.runs` | Each line's vehicles (on their way, as a trip of the saved traffic, or standing at a stop or depot), learnt leg times, departures, riders aboard and the track blocks they hold; the people waiting at each stop; riders whose journey just ended; fares and costs not yet booked; the trip each rider stands for; cut lines and the wires' load (`Simulation/Transport/TransitRunsSaveSection.cs`, Order 530). A line that came back different starts afresh and its riders are set down. A save without it opens with every vehicle at its depot |
| Household trips in traffic | `people.trips-in-traffic` | Each household trip on the road (walking, cycling, driving) with the traffic agent that carries it, the tick it left and its walk between door and lane; outcomes traffic reported that the people systems have not read yet; the totals; and which traffic it follows (the saved one, or one road edit behind); (version 2) the bay each car trip holds, and where every household car stands, at home or where its driver went (bay key, place, home, driver, since when), with the day of the last daily round; (version 3) cruising for a space: the totals (trips that cruised, found a bay, were left at the roadside unlawfully; time and distance cruising), each car trip's cruise so far (destination building, still looking, loops, since when, metres) and the cars stopped between two loops with the lane and place they stopped at (`Simulation/People/HouseholdTrafficSaveSection.cs`, Order 540, after the traffic). Held bays are taken again on the loaded supply; trips whose agent the loaded traffic does not have are settled with an estimate. A version 1 save had no parked household cars: they appear at home on the first day. In a version 2 save nobody cruised: car trips with no bay stand at the roadside by the door. Cars stopped between two loops on traffic the game no longer follows give up and stand where they are. A save without it had no household trips in traffic |
| Floods and sanitation | `utilities.groundwater-works` | its system does not run there | `GroundwaterWorksTests` (the model's write and read) |
| `utilities.sanitation` | The water standing on each street (by the road's persistent id, micrometres), the sanitation field's cells and levels, and (version 2, issue #240) the water standing in each junction (by the road node's persistent id); a version 1 save has dry junctions until the next utility solve (`Simulation/Utilities/SanitationSaveSection.cs`, Order 156). A save without it opens with dry streets and a clean field |
| Flood damage | `utilities.flooddamage` | Each building and street a flood damaged while the water stands or the repair goes on (by its persistent id: the deepest water charged for, the damage, what it cost, when the repair ends, whether it is under water, whether its basement cars were charged), the flood under way and every flood since the game began (buildings, streets and cars damaged; what the city, households, firms and owners not in the game paid), and whether a flood is being charged (issue #241; `Simulation/Utilities/FloodDamageSession.cs`, Order 415, after the buildings). A save without it opens with nothing damaged |
| ECS entities | one section per system | Roads (`core.roads`, with the cables and mains under them), utilities (`utilities.networks`: points, lines, facilities, reservoir levels, operators); every new system adds its own |

Not saved: commands queued but not yet applied (a save is taken between
ticks, after the last one), the command history, timeline entries older
than the newest 200, and derived data (meshes, lanes), which is rebuilt. Lua rulesets, scenarios
and plugins must keep no state of their own: state belongs in the world, changed through commands.
Nothing in a Lua state is saved, so a plugin that counts days in a global or an upvalue behaves
differently after a save is opened; it must decide every hook from the world as it is (see
MODDING.md, "Plugins"). Plugins are loaded again, `on_load` included, when a save is opened, which
is why `on_load` and `on_unload` may not issue commands.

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

The round trip runs the commands, lanes, traffic, transport, weather and
clock systems, with politics started from a test ruleset. Before the save
the scripted actions build and bulldoze roads, set a junction's lights and a
crossing, zone and start buildings, settle households, send traffic, open a
bus line whose first bus is on its way, place a utility connection and line,
place benches, lock and unlock scenario features, record an objective, set a
tax, force rain, and leave a transit line and a tax change open as proposals
(with their payloads); after it they add a bus, remove a bench, unlock
another feature and build on. Some sections are saved as they start, because
no command reaches them in that test; each has its own round-trip test:

| Section | Why not reached | Covered by |
| --- | --- | --- |
| `core.tunnels` | needs a hill the test map cannot promise | `UndergroundTests` |
| `utilities.galleries` | no gallery is built there | `UtilityGalleryTests` |
| `underground.malls` | no command places a mall there | `UndergroundMallTests` (the arithmetic only; the section by reading) |
| `governance` | needs a government hierarchy | `PendingDecisionsSaveTests` |
| `economy.world` | no economy runs in the test | `EconomyModelTests` (the model's write and read) |
| `utilities.groundwater` | its system does not run there | `TheGroundwaterSurvivesSaveAndLoad` (the section), `GroundwaterTests` (the field's write and read, and version 1's 500 m grid) |
| `utilities.sanitation` | its system does not run there | none yet: saved untouched, compared in the hash |
| `utilities.flooddamage` | its system does not run there | `StreetWaterAndTheSanitationFieldSurviveSaveAndLoad` writes and reads it with every section; saved untouched otherwise, compared in the hash |
| `camera.bookmarks` | not a command | `TheTimelineAndCameraBookmarksComeBack` |

Bus riders in `transport.runs` need `TransitDemandSystem`, so the test's bus
runs empty; `TransitSaveTests` covers riders and people waiting.
