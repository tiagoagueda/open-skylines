# Packages, scripts and rulesets

How content and rules reach the game. The decisions behind this are in
[ROADMAP.md](ROADMAP.md) ("Mod packages" and "Plugin scripting").

## Packages (`.osmod`)

Every mod, and the game's own content, is one package: a zip file named
`<id>-<version>.osmod` with a `manifest.toml` at its root. During
development a package can also be a plain folder with the same layout.

```toml
id = "tiago.lisbon-metro-stations"   # lower-case, reverse-name style
name = "Lisbon metro stations"
version = "1.2.0"                     # semantic versioning
game = ">=0.4, <0.6"                  # compatible game versions (default "*")
api = "1"                             # plugin API version, if it has scripts
kind = ["assets", "lua"]              # assets, lua, csharp (default assets)
rulesets = ["rulesets/portugal.lua"]  # Lua rulesets it provides

[dependencies]
"core.rail" = ">=1.0"
"someone.station-props" = "^2.1"

[conflicts]
"other.metro-overhaul" = "*"
```

- **Ranges** follow Cargo: `*`, comparators joined by commas
  (`>=0.4, <0.6`), `^2.1` (compatible: below 3.0.0; for 0.x the minor is the
  breaking part), `~1.2` (patch updates), `=1.2.3` (exact). A bare version
  means `^`. Pre-releases only match ranges that name one.
- **Achievements**: packages carry no achievements flag. Each achievement
  declares which kinds of packages it allows; a resolved set reports the
  kinds loaded beyond the game's own (`ModResolution.ModdedKinds`, `None`
  for an unmodded game).
- **Where packages are found**: the game's own in
  `StreamingAssets/Packages` (folders in the editor, packed into `.osmod`
  files by every player build), community mods in `<persistent data>/Mods`.
- **Resolving** (`ModResolver.Resolve`): picks the newest version of every
  requested package and its dependencies that satisfies every range, the
  game version and the plugin API, with no conflicts; backtracks when the
  newest choice leads nowhere; explains failures in words. Load order puts
  dependencies first, then `core.*`, then by id, so it never depends on the
  file system.
- **Saves** keep a `ModSetRecord` (one `id version` line per package, in load
  order). Opening a save resolves exactly those versions, or lists what is
  missing.

Code: `Assets/OpenSkylines/Core/Modding/`.

## Lua

Lua 5.2 through [Lua-CSharp](https://github.com/nuskey8/Lua-CSharp), wrapped
by `LuaSandbox` (`Assets/OpenSkylines/Scripting/`), the only class that
touches the interpreter.

- Available: base library without `dofile`, `loadfile`, `load`, `require`,
  `collectgarbage`; `string` (no `string.dump`), `table`, `math`, `bit32`,
  `coroutine`. Not available: `os`, `io`, `debug`, `package`.
- `math.random` uses the game's seeded random streams, reseeded on every
  entry from the world seed, the package id and the tick. `math.randomseed`
  does nothing. There is no wall clock.
- `game.tick()`, `game.date()`, `game.log(text)`, and
  `game.command(name, args)`, which queues a command for the next tick like a
  player action. Scripts change the world only this way. The commands they
  may call are registered in `ScriptCommands` (today: `set_calendar_pace`).
- `sortedpairs(t)` iterates in a fixed key order; use it whenever the result
  depends on iteration order.
- Every entry has an instruction budget (5 million by default); a script
  that runs past it is stopped, even inside `pcall`.
- Numbers crossing into the simulation are converted to fixed point
  (cents, basis points, centimetres) once, at the boundary, rounding half to
  even. Avoid `math.sin` and friends in results that matter: they may differ
  between platforms.

## Rulesets

Country and local rules are Lua rulesets. A package lists them under
`rulesets`; each file returns a table:

```lua
return {
  id = "default", name = "Default rules",
  election_term_years = 4,
  taxes = {
    { id = "property_residential", name = "Property tax, homes",
      default_rate = 0.0035, min_rate = 0.003, max_rate = 0.0045 },
  },
  land_use_classes = {
    { id = "residential_low", name = "Houses", group = "residential",
      max_height_m = 10, max_floor_area_ratio = 0.6, max_pollution_class = 0 },
  },
  tax_due = function(tax_id, base, rate) return base * rate end,  -- optional
  on_new_day = function(date) end,                                -- optional
  on_new_month = function(date) end,                              -- optional
}
```

Land-use groups: residential, commercial, industrial, mixed, agricultural,
natural, protected. A ruleset's full id is `<package id>/<ruleset id>`; the
game ships `core.rules/default`.

`Rules.Choose` picks the ruleset for a game: a scenario's choice is imposed
and locked; otherwise the player's; otherwise the default. `Rules.Activate`
puts it in force, and `RulesetHookSystem` runs its calendar hooks on the
main thread after player commands, every new day and month.
