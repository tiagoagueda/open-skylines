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
  (`PluginApi.Level`); this is **level 1**. A plugin that needs a newer
  level says so in its table, `api_level = 2`, and is refused with a clear
  message by an older game; or it tests `game.api.level` and does without.
- **The promise.** Inside version 1 nothing is removed, renamed or changes
  meaning: names, arguments, units, field names and what a command does stay
  as written here. Anything that has to break goes into version 2, and the
  game can run both. New fields may appear in query results, so read the
  ones you need and ignore the rest.
- **Units.** Money is in euros (the game currency) as a decimal number,
  rates and shares are fractions (0.05 is 5 %), counts are whole numbers.
  Numbers going into the simulation are rounded once, at the boundary
  (cents, basis points), half to even.

| Level | Added |
| --- | --- |
| 1 | `game.api`, `game.query`, `game.can`; declared permissions; the commands, queries and events below; the calendar hooks |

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
| `api` | | `{ version = "1", level = 1 }`, as `game.api` |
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
  its prefix.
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

- Queries about places (what is at a point, a district's figures, a
  building's details) and lists of buildings, lines or people: they need
  a decision on how much a plugin may read per tick (the M10 budget is 1 ms
  for all plugins together, [PERFORMANCE.md](PERFORMANCE.md)).
- Commands that build (roads, zones, buildings): they need tools (#366) to
  say where.
- Showing a plugin's declared permissions on the Content page before it is
  switched on.
