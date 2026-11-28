# The plugin API

What a Lua plugin (a file listed under `plugins` in a package manifest, see
[MODDING.md](MODDING.md), "Plugins") may read and do, and the promise that
it keeps working. Tools, panels, events and C# plugins build on this:
"Plugin events" and "Plugin panels" in [MODDING.md](MODDING.md), and the
issues of milestone M10.

## Version and stability

- **Version.** A package with scripts names the API it is written for in
  its manifest: `api = "1"`. The game refuses a package whose API it does
  not have (`GameVersion.SupportedApis`). This is version 1.
- **Level.** Within a version the API only grows: new commands, queries,
  query fields, hooks and events. Each addition raises the level
  (`PluginApi.Level`); this is **level 2**. A plugin that needs a newer
  level says so in its table, `api_level = 2`, and is refused with a clear
  message by an older game; or it tests `game.api.level` and does without.
- **The promise.** Inside version 1 nothing is removed, renamed or changes
  meaning: names, arguments, units, field names and what a command does stay
  as written here. Anything that has to break goes into version 2, and the
  game can run both. New fields may appear in query results, so read the
  ones you need and ignore the rest.
- **The one exception** (#513, level 2). Three fields that carried text
  in the player's language were removed from version 1's events, because
  they broke the promise's own ground: a handler runs on every machine,
  and a plugin that branched on a field that differs by language would act
  differently on each one, so a multiplayer game would split (and a
  plugin could tell which players use which language). Determinism and
  that privacy outweigh keeping them. What replaces each:

  | Removed | Use instead |
  | --- | --- |
  | `notification.title` | `notification.message`, the title's English template (`{0}` unfilled; empty for a title posted as plain text), with its values in `arg1`, `arg2`... and their count in `args` |
  | `notification.body` | nothing in the event: read the same facts from queries (`taxes`, `buildings`...) or the event's `source`, `area` and `importance` |
  | `news.text` | `news.headline`, the English template, with its values in `arg1`, `arg2`... and `args` |

  A handler that read them now gets nil. No other field has been or will be
  removed inside version 1.
- **Units.** Money is in euros (the game currency) as a decimal number,
  rates and shares are fractions (0.05 is 5 %), counts are whole numbers.
  Numbers going into the simulation are rounded once, at the boundary
  (cents, basis points), half to even.

| Level | Added |
| --- | --- |
| 1 | `game.api`, `game.query`, `game.can`; declared permissions; the commands, queries and events below; the calendar hooks |
| 2 | queries about places and lists (`at`, `building`, `buildings`, `districts`, `district`, `households`, `lines`); commands that build (`build_road`, `zone`, `place_service_building`, `demolish_building`); panel inputs; the events' `message` and `arg1`... fields (#513, #587) |

Code: `Core/Modding/PluginApi.cs` (version, permissions, the data behind
the queries; Unity-free, tested in .NET), `Scripting/PluginApi.cs` (the
queries' registry, the checks on commands, `ScriptWorld`), and
`Scripting/ScriptCommands.cs` (the commands).

## A plugin

```lua
return {
  id = "tax-autopilot",
  name = "Tax autopilot",
  api_level = 1,                          -- optional: the level it needs (default 1)
  permissions = { "finance.taxes" },      -- what its commands may need
  on_new_month = function(date)
    if game.stat("money") < 0 then
      for _, tax in ipairs(game.query("taxes")) do
        if tax.id == "income" and tax.set_by == "municipality" and tax.rate < tax.max then
          local ok, why = game.can("set_tax_rate", { tax = tax.id, rate = tax.rate + 0.005 })
          if ok then
            game.command("set_tax_rate", { tax = tax.id, rate = tax.rate + 0.005 })
          else
            game.log("not today: " .. why)
          end
        end
      end
    end
  end,
}
```

## Commands and governance

A plugin changes the world only with `game.command(name, args)`, which
queues the same command a player's panel or tool would build. It applies at
the start of the next tick, through the normal command queue, and is
checked against governance exactly like a player's
([GOVERNANCE.md](GOVERNANCE.md)):

1. **Declared.** A plugin lists the permissions its commands may need in
   `permissions`: permission ids (`finance.taxes`) or whole areas
   (`finance.*`); `*` is refused, so the player can read what a plugin
   does. A command that needs a permission the plugin did not declare stops
   the hook with a message naming it, and nothing is queued. Commands that
   need no permission (`post_notification`) need no declaration.
2. **Issued by a player.** In calendar hooks and events a plugin acts for
   the **game's host** (`GovernanceState.Host`, the same player number on
   every machine; with no government running, the local player). A
   callback a player starts (a plugin's tool or panel button) acts for that
   player instead (`LuaSandbox.ActFor`). The command is queued as theirs.
3. **Their office decides.** When it applies, the command is refused if that
   player's offices do not allow it where it acts, as a player's would be
   ("Not your office's to do"). A territorial office only acts in its
   district.
4. **Politics decides.** A plugin's tax, fee, loan or policy change is not
   the rules' own: where the ruleset wants a vote it becomes a proposal, as
   the player's would. (From a ruleset or scenario the same commands apply
   without a vote.)

`game.can(name, args)` asks steps 1 to 3 beforehand: it returns `true`, or
`false` and a reason, without queuing anything. A command may still do
nothing when it applies (a vote, an empty treasury), as a player's may.

Rulesets and scenarios are the rules themselves: no declaration, never
refused by an office, and they alone may `unlock` features.

**Commands a plugin may issue** (arguments in
[RULESETS.md](RULESETS.md), "Commands"):

| Command | Permission it needs |
| --- | --- |
| `set_calendar_pace` | `game.pace` |
| `set_weather` | `game.weather` |
| `set_tax_rate` | `finance.taxes` (`state.taxes` for a tax the state sets) |
| `set_fee` | `finance.fees` |
| `take_loan`, `repay_loan` | `finance.loans` |
| `apply_for_grant` | `finance.grants` |
| `enact_policy`, `repeal_policy` | `politics.propose` |
| `post_notification` | none |
| `build_road` | `roads.build` (`state.roads` for a trunk road or motorway) |
| `zone` | `planning.zone` |
| `place_service_building` | the service's own (`services.build` for the municipality's, a state permission for the state's) |
| `demolish_building` | `buildings.demolish` |

**Building** (level 2, #587). These build the same command a player's tool
does, so the same checks hold: the plugin's declaration, the office of the
player it acts for, the treasury, the land-use plan, and politics (a
contested building becomes a proposal; a protected one goes to a vote).
A place is a table `{ x = ..., z = ... }` in metres, with `y` optional (the
ground's height there when left out), rounded to centimetres:

| Command | Arguments |
| --- | --- |
| `build_road` | `from`, `to` (places), `via` (a place the curve bends towards, optional); the default road; at most 2 km |
| `zone` | `at` (a place), `radius` (1 to 1000 m), `zone` (a zone id of the ruleset, or `"none"` to remove zoning) |
| `place_service_building` | `service` (a service type id or an asset's full id), `at`, `yaw` (degrees, optional) |
| `demolish_building` | `at`: the building or site standing there |

A tool (#366) says where: its `on_click(at)`, `on_line(from, to)` and
`on_area(area)` get places that go straight into these commands.

`game.query("commands")` lists them at run time.

## Queries

`game.query(name, args)` reads the world. Queries never change anything,
read only simulation state (the same tick gives the same answer on every
machine) and return plain tables: lists are sequences from 1, records have
named fields. An unknown name stops the script with the list of known ones.
The older calls stay: `game.tick()`, `game.date()`, `game.stat(name)`,
`game.has_stat(name)`, `game.is_unlocked(feature)` ([RULESETS.md](RULESETS.md)).

| Query | Arguments | Returns |
| --- | --- | --- |
| `api` | | `{ version = "1", level = 2 }`, as `game.api` |
| `commands` | | the commands this script may issue, sorted |
| `queries` | | every query's name, sorted |
| `stats` | | every statistic: `{ name, unit, meaning, provided }`; `unit` is `count`, `money`, `share` or `raw`; `provided` is false while nothing measures it yet |
| `ruleset` | | `{ id, name }` of the ruleset in force, or nil |
| `taxes` | | every tax: `{ id, name, rate, min, max, set_by }`; `set_by` is `municipality` or `state` |
| `fees` | | every municipal fee: `{ id, name, amount, min, max }` (euros) |
| `loans` | | the municipality's loans, oldest first: `{ id, principal, outstanding, monthly_payment, rate, months_left }` |
| `policies` | | the policies in force, by id then district: `{ id, district, value, since_day }` (district 0 is the whole municipality) |
| `actor` | | who the script acts for now: `{ player, host, offices, acting }` (offices it holds, and offices it runs for someone else) |
| `permissions` | | what that player's offices allow (every permission with no government running) |
| `declared` | | the plugin's own `permissions` |
| `may` | `permission` | whether the script may act on it city-wide now: declared, and allowed by the actor's offices |

Lists come in a fixed order (by id), so iterating them with `ipairs` gives
the same result everywhere.

### Queries about places

Level 2 (#587, `Scripting/PluginPlaceQueries.cs`). A place is given as
`x`, `z` (metres east and north). Searches reach at most 2 km
(`radius`, 0 to 2000) and return at most `limit` records (1 to 500,
100 when left out), **nearest first, then by id**: the same list on every
machine whatever order the simulation keeps things in. What a query looks
at is charged to the asking hook's instruction budget (20 instructions per
thing looked at, 200 per record returned,
`PluginPlaceRules`), so a plugin that asks for too much is stopped like
one that loops (MODDING.md, "Budgets"). They look only near the place:
buildings and households are kept in a grid of 64 m cells, built once a
tick when a query first asks (`PlaceGrid`), so `at` looks at the buildings
of one cell, `building` at one, `buildings` and `households` at the cells
around the circle, and `district` is charged for that district's own
buildings and households. The grid only narrows what is looked at; the
answers are a full scan's. Building it is charged to nobody, so a query's
charge does not depend on who asked first. Without a running game they
answer nil or empty lists.

| Query | Arguments | Returns |
| --- | --- | --- |
| `at` | `x`, `z` | `{ x, z, height, zone, district, district_name, building }`: the ground there; `building` is the id of the building standing on it, or nil |
| `building` | `id` | a building's details: `{ id, x, z, zone, floors, homes, jobs, width, depth, ground, under_construction, coming_down, district, housing_area, shops_area, offices_area, industry_area, farming_area, basement_levels, parking }` (areas in m²), or nil |
| `buildings` | `x`, `z`, `radius`, `limit`, `zone` (optional) | the zoned buildings around the point: `{ id, x, z, zone, floors, homes, jobs, width, depth, ground, under_construction, coming_down, district }` |
| `districts` | | every district: `{ id, name }`, by id |
| `district` | `id` (0 for land in no district) | `{ id, name, buildings, homes, jobs, households, people }`, or nil for a district the map does not have |
| `households` | `x`, `z`, `radius`, `limit` | the households living around the point: `{ id, x, z, people, building, kind }` (`building` is the home's building id, 0 for a stand-in flat) |
| `lines` | | every public transport line, by number: `{ number, mode, vehicle_type, vehicles, stops }` |

## Hooks and events

Part of level 1, under the same promise:

- **Calendar hooks** `on_new_day`, `on_new_month`, `on_new_year`, and
  `on_load` / `on_unload` ([MODDING.md](MODDING.md), "Plugins").
- **Events** (#364): handlers under `on = { <event> = function(e) end }`,
  and `on_event` for every event ([MODDING.md](MODDING.md), "Plugin
  events", which lists each event's fields). The events are
  `disaster_scheduled`, `disaster_warned`, `disaster_impact`,
  `disaster_aftermath`, `disaster_over`, `disaster_toll`,
  `building_finished`, `election_held`, `proposal_enacted`,
  `proposal_settled`, `news`, `notification` and `economy_month`
  (`PluginEvents.Names`). A new event, or a new field on one, raises the
  level; an event's name and existing fields never change inside version 1.
  Commands a handler issues follow "Commands and governance" above.

## For C# (the game, and trusted plugins)

Trusted C# plugins (#368) are loaded as described in MODDING.md ("Trusted
C# plugins"): `ITrustedPlugin.OnLoad` gets a `TrustedPluginContext` whose
`Issue(command)` queues commands for the game's host, like a Lua plugin's.

- **More commands**: `ScriptCommands.Register(name, factory, use)`. The
  factory builds an existing `ISimCommand` (which needs its permission in
  `CommandPermissions`, see [GOVERNANCE.md](GOVERNANCE.md)) and reads
  `ScriptArgs.FromRules` to tell the rules (no vote) from a plugin (through
  politics). `ScriptCommandUse.RulesOnly` keeps a command from plugins.
- **More queries**: `ScriptQueries.Register(name, read)`, returning plain
  values (`LuaData.ToLua`: dictionaries with text keys, lists, text,
  numbers, booleans) read from simulation state. A mod's names start with
  its prefix; the game's own queries and commands cannot be replaced
  (`IsBuiltIn`). What a C# plugin registers while it loads is removed when
  it unloads (`TrustedPluginContext.AddedQueries`, `AddedCommands`,
  `ScriptQueries.Unregister`, `ScriptCommands.Unregister`, #587).
- **A template**: `Tools/modding/csharp-plugin-template` is a project to
  start from: a manifest, a `.csproj` that references the game's
  assemblies, and a plugin that adds a query and a system.
- **Entering a plugin** from a system: bind the world first,
  `ScriptWorld.Bind(EntityManager)`, so commands whose permission depends on
  what they act on can be checked (`PluginHookSystem` does). Unbound, those
  are refused and every command counts as city-wide.
- **Acting for a player**: `using (plugin.Sandbox.ActFor(player)) { ... }`
  around a callback that player started; their commands then queue as
  theirs. `LuaSandbox.Actor` is who issues them now.
- Add every new command or query to this file and to `PluginApi.Levels`,
  and raise `PluginApi.Level`. `PluginCommandsTests` checks that this file
  names every query and every command plugins may issue.

## Not yet

- Showing a joiner which of the coordinator's packages they lack before
  they join: today the coordinator's refusal lists them after the attempt
  ([MULTIPLAYER.md](MULTIPLAYER.md), "Same content for everyone"); before
  that, the coordinator's digest has to reach joiners in the session's
  announcement, a protocol change.
- Queries about people one by one, and about roads and traffic.
- Building other networks (rail, utilities) and service buildings' levels
  from plugins: only `build_road`, `zone`, `place_service_building` and
  `demolish_building` so far.
