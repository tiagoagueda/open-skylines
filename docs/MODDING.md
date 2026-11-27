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
economy = ["economy/goods.lua"]       # goods and industries it adds
fiscal = ["economy/fiscal.lua"]       # fiscal profiles: fees, transfers, grants, bank terms per ruleset
scenarios = ["scenarios/river-town.lua"]  # Lua scenarios it provides
governance = ["governance/portugal.lua"]  # government hierarchies (see GOVERNANCE.md)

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
- **Translations**: a package may carry gettext PO files in `languages/`
  (`languages/pt-PT.po`). Once the package is part of a game they translate
  its own text and may add to the game's, after the game's own files and
  before the player's community files (`PackageLanguages`). How to write one:
  [TRANSLATING.md](TRANSLATING.md).
- **Where packages are found**: the game's own in
  `StreamingAssets/Packages` (folders in the editor, packed into `.osmod`
  files by every player build), community packages in
  `<persistent data>/Mods`.
- **Players see "Content"**: the main menu entry, its page and the new-game
  side panel call packages *content* (maps, buildings, vehicles, rules and
  plugins), not mods. The on-disk folder stays `Mods` and code keeps the
  `Mod*` names, so existing installs and saves need no migration; the
  Content page's "Open the content folder" button opens it.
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

**Sounds and music.** A package adds or replaces sounds and music tracks with
an `audio.toml` at its root; the base game's are the package `core.audio`.
See [AUDIO.md](AUDIO.md).
Asset packages (buildings, props, trees and vehicles from glTF models) are
made with the separate asset editor; their `assets/<id>/asset.toml` format is
in [ASSETS.md](ASSETS.md). Every game loads the assets of all its packages,
the base game's (`core.europe-starter`, `core.europe-vehicles`) exactly like
a mod's: zoning grows the buildings that fit a plot, the props tool places
props and trees, and traffic draws the vehicles ([ASSETS.md](ASSETS.md), "In
the game"). To try a package, put its `.osmod` (or its folder) in
`<persistent data>/Mods`, switch it on in the main menu's Content page and
start a new game.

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
- `game.tick()`, `game.date()`, `game.log(text)`, `game.stat(name)`,
  `game.is_unlocked(feature)`, and `game.command(name, args)`, which queues a
  command for the next tick like a player action. Scripts change the world
  only this way. The commands they may call are registered in
  `ScriptCommands` and listed in [RULESETS.md](RULESETS.md).
- `sortedpairs(t)` iterates in a fixed key order; use it whenever the result
  depends on iteration order.
- Every entry has an instruction budget (5 million by default); a script
  that runs past it is stopped, even inside `pcall`.
- Numbers crossing into the simulation are converted to fixed point
  (cents, basis points, centimetres) once, at the boundary, rounding half to
  even. Avoid `math.sin` and friends in results that matter: they may differ
  between platforms.

## Rulesets and scenarios

Country and local rules are Lua rulesets; scenarios add a starting point,
unlock rules and objectives. A package lists them under `rulesets` and
`scenarios` in its manifest. The game ships `core.rules/default` (the
municipality runs every service and sets every tax),
`core.rules-portugal/portugal`, `core.rules-france/france` and the
example scenario `core.scenarios/river-town`. Government hierarchies
(offices, who appoints whom, what each office may do) are listed under
`governance` and described in [GOVERNANCE.md](GOVERNANCE.md).

Everything a ruleset or scenario can contain, every hook, command and
statistic, and the C# calls other systems use, is in
[RULESETS.md](RULESETS.md).

`Rules.Choose` picks the ruleset for a game: a scenario's choice is imposed
and locked; otherwise the player's; otherwise the default. `Rules.Activate`
puts it in force, and `RulesetHookSystem` runs its calendar hooks on the
main thread after player commands, every new day, month and year.

## Goods, industries and fiscal profiles

A package lists economy content under `economy`; each file returns
`{ goods = {...}, industries = {...} }` and adds to what earlier packages
defined. Fiscal profiles (fees, transfers, grants, bank terms, minimum wage
and starting money for a ruleset) go under `fiscal`. The base game's
`core.economy/economy/goods.lua` and `fiscal.lua` document every field; see
[ECONOMY.md](ECONOMY.md).
