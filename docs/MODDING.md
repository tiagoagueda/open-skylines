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
category = "transport"                # Content page tab(s); see "Categories" below
thumbnail = "thumbnail.png"           # Content page picture; see "Listings" below
rulesets = ["rulesets/portugal.lua"]  # Lua rulesets it provides
economy = ["economy/goods.lua"]       # goods and industries it adds
fiscal = ["economy/fiscal.lua"]       # fiscal profiles: fees, transfers, grants, bank terms per ruleset
services = ["services/health.lua"]    # public service categories and types (see design/SERVICES.md)
scenarios = ["scenarios/river-town.lua"]  # Lua scenarios it provides (a scenario may bring a map and city, see RULESETS.md)
governance = ["governance/portugal.lua"]  # government hierarchies (see GOVERNANCE.md)
policies = ["policies/transport.lua"]     # policy definitions (see POLITICS.md "Policies")
plugins = ["plugins/hello.lua"]       # general Lua plugins, run in load order (see "Plugins")
roads = ["roads/presets.toml"]       # road and railway presets (see "Road and rail presets")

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
  for an unmodded game). A package defines achievements in TOML files listed
  under `achievements = ["achievements/city.toml"]`; the format, the
  conditions and how they are tracked are in [ACHIEVEMENTS.md](ACHIEVEMENTS.md).
- **Tutorials**: one TOML file per tutorial, listed under
  `tutorials = ["tutorials/first-town.toml"]`: its steps, what each lights
  up on the HUD and when it is done. See [TUTORIALS.md](TUTORIALS.md).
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
- **Categories** (`category`, `ModCategories`): the Content page shows one
  tab per category with its package count, "All" first, and the new-game
  side panel counts what will load the same way. The values are `maps`,
  `buildings`, `vehicles`, `transport` (roads, rail, ports, airports:
  stations, depots, track and quay pieces, overhead lines), `props` (street
  furniture, trees, signs, people), `sounds`, `rules` (rulesets, government,
  goods, fiscal profiles), `scenarios`, `plugins` and `other`; anything else
  is an error. Give one string, or a list with the main category first for
  a mixed package (`category = ["buildings", "props"]`); it then shows under
  each. A package that declares none is sorted by what it contains: a
  `map.json` makes it a map; `scenarios`, then `rulesets`, `governance`,
  `economy` or `fiscal` make it Scenarios and Rules; `plugins`, C#, or Lua
  with nothing else make it a plugin; its assets count by `type` (`vehicle`,
  `prop`, `transport`, every other type a building), the largest share first
  plus any other with at least a quarter of them; an `audio.toml` adds
  Sounds; nothing recognised is Other. The game's own packages declare
  theirs, set by their generator scripts in `Tools/assets/`.
- **Listings** (#404, `PackageListItem`): each package on the Content page
  shows a thumbnail and a compatibility badge against the running game.
  - *Thumbnail* (`thumbnail`, `ModThumbnail`): a path inside the package to
    a PNG or JPEG, 16:9 (within 2%), at most 640×360 and 512 KB, at least
    160×90. A package without one, or with one that breaks these rules or
    is missing, shows a placeholder icon for its main category; a path
    that is not a `.png`/`.jpg`/`.jpeg` or leaves the package is a manifest
    error. The asset editor renders `thumbnail.png` when it packs, unless
    the manifest names a picture of another name (see ASSETS.md).
  - *Badge* (`ModCompatibility`), worst first: **Incompatible** (the `game`
    range excludes this version across a breaking release, i.e. a new
    major, or a new minor while the major is 0, or the package needs a
    newer game; or its `api` is not one this build has), **Missing
    dependencies** (a dependency is not installed, not at a version in
    range, or cannot load itself, checked with the resolver on the
    dependencies alone), **Untested on this version** (the range ends
    before this version but on the same compatibility line, such as
    `<=0.2.1` on game 0.2.3: `VersionRange.IsOutgrownBy`), **Compatible**.
    A package installed at several versions shows its best version's badge.
    The reasons are the badge's tooltip and, unless compatible, are listed
    under the description. The badge does not change what loads: the
    resolver still keeps to declared ranges, so an untested package does
    not load until its author widens the range. Each package is checked on
    its own; whether the enabled set loads together is the status line
    under the list. Still to do: letting players load untested packages
    anyway, and the same item in the repository browser (#362).
- **Troubleshooting** (#406, `ModDiagnostics` in `Core/Modding/ModDiagnostics.cs`,
  drawn by `UI/Menu/ContentHealthView.cs`): the Content page opens with a
  *Content health* panel for the enabled set (the game's own packages plus
  the enabled ones, as a game start would resolve them).
  - *Problems* are structured (`ModProblem`): a kind (incompatible or
    untested game version, unsupported API, missing dependency, dependency
    version, dependency that cannot load, declared conflict, overlapping
    content, broken file, plugin error, content error, set cannot load), a
    severity (error: it or the set does not load; warning: it loads, but
    something of it is left out or replaced), the packages involved and
    one-click fixes (`ModFix`): *Disable* (it, plus the enabled packages that
    need it, since a disabled package still loads while an enabled one
    depends on it; never a core package), *Get* a dependency (opens the
    content folder, or what `ContentHealthView.GetDependency` installs
    from), *Keep* one of overlapping packages (turns the others off). Each
    listed package also gets a health badge (problems as its tooltip) and a
    *Dependencies* fold-out: what it needs and which version is used, what
    needs it, and what stops working without it.
  - *Overlaps* (`ModOverlaps`): content ids provided by several packages,
    with the winner (the last in load order). Assets, achievements and
    plugins are named `package/id` and cannot overlap; road and rail presets
    can (their top-level tables). An overlap is a problem only between two
    community packages: replacing the game's own preset is what such a
    package is for. Other content can add a source with
    `ModOverlaps.Register`. Lua-registered ids (goods, services, rulesets)
    are not read statically; their loaders' errors come in as content errors.
  - *Errors of the last game* (`ModRuntimeErrors`): `GameContent.StartGame`
    attributes the load errors of rulesets, goods, assets, presets,
    achievements, services and plugins to the package whose id starts the
    message, and a plugin's calendar hook that fails is recorded under its
    package. Not saved; cleared when the next game starts.
  - *Safe mode* turns off every community package (kept to restore), and
    *Find the culprit* (`ModBisect`) turns half of the suspects on at a time;
    after each try the player says whether the problem is still there, and
    the suspects halve until one is left. It assumes one culprit, and the
    state lives only while the game runs.
  - *Copy a troubleshooting report* copies (and saves as
    `content-report.txt` in the persistent data folder) the game version,
    every package with version, state and source file name (no folders), the
    load order, the problems, overlaps and the end of the player log.
  - Saves: `ModDiagnostics.CompareWithSave` lists how a save's packages
    differ from what is installed (missing, other versions only, cannot load
    on this version), for the load dialog (#377).
  - Still to do: showing `CompareWithSave` before a save loads (#377);
    choosing an overlap's winner without turning the others off (a load
    order preference, which saves would have to record); keeping safe mode
    and the culprit search across a crash; attributing errors of C# plugins
    and of meshes decoded after the game started.
- **Installing from git** (#405, `GitInstaller` in `Core/Modding/GitSources.cs`,
  UI in `UI/Menu/GitContentPanel.cs`): "Add from git" on the Content page
  takes a repository address and an optional branch or tag. The repository
  must be a package (`manifest.toml` at its root).
  - *Addresses* (`GitAddress`): only `https://`, `ssh://` and
    `user@host:path`; plain http, `file://`, local paths, `transport::`
    helpers, anything starting with `-` and passwords in the address are
    refused. Branch and tag names are plain (letters, digits, `. _ / + -`).
  - *Install*: cloned into `<content folder>/.git-staging/<name>`, checked
    (`GitPackageCheck`: a valid manifest, no symbolic links, no Git LFS
    pointer files, at most 1 GB of files), then moved to
    `<content folder>/<name>`, where `<name>` comes from the address
    (`station-props`, `station-props-2`...). Nothing is written outside the
    content folder, nothing in the repository runs, and the package is not
    switched on: the player does that, as for any package.
  - *Registry*: `<content folder>/git-sources.toml` keeps each folder's
    address, branch or tag, pin and installed commit, and the global
    `auto_update` switch. Entries that fail the address or folder checks
    are ignored, so a hand-edited file cannot point outside the folder.
  - *Updates*: when the main menu first opens (`GitContentPanel.UpdateOnLoad`,
    in the background) every package not pinned is fetched and
    fast-forwarded (never merged or rewritten; a force-pushed branch is
    reported, not followed). An update that fails the checks is undone
    (`reset --hard` to the previous commit), and so is one that adds C# to
    a package that had none; "Update now" on the item updates a pinned
    package and accepts new C#. Offline or with the server down, the
    installed version stays and the Content page says so. A git package's
    item shows a "git" badge, its address, branch, commit and last update.
  - *Private repositories* (`Core/Modding/GitCredentials.cs`): ssh
    addresses use the player's keys or ssh agent as git normally does, in
    BatchMode, so a key that needs a passphrase and is not in an agent fails
    with a hint to `ssh-add` it rather than waiting for input. https
    addresses use the player's own credential helpers (Git Credential
    Manager and the like); a manual install or "Update now" lets the
    manager show its sign-in window, updates at game start do not
    (`GCM_INTERACTIVE=never`). Or the player types a user name (default
    `git`; Forgejo, GitHub and GitLab accept any with a token) and an
    access token in the panel:
    - the token field is a password field, emptied once Install is pressed;
      the token never goes into `git-sources.toml`, the address, a log or
      the screen again;
    - git gets it only through its environment (`OS_GIT_USERNAME`,
      `OS_GIT_PASSWORD`), read by a credential helper given on the command
      line by variable name only, scoped to that one host
      (`credential.https://host.helper`, with the other helpers cleared for
      that host) and that one command, so it never shows in process lists;
    - it is kept (only once the install worked) in the system's store
      behind `ICredentialStore`: Windows Credential Manager
      (`WindowsCredentialStore`), libsecret through `secret-tool` over stdin
      on Linux (`SecretToolCredentialStore`); elsewhere (macOS for now) only
      until the game closes, which the panel says. Keyed by repository
      address (`GitAuth.StoreKey`);
    - git's errors and every update message go through `GitRedact`, which
      removes the token and any `user:password@` from addresses; passwords
      typed into the address itself are still refused;
    - "Forget token" on the item, or removing the package (once no other
      branch of that repository is installed), deletes the stored token.
  - *Git itself* (`IGitRunner`): for now the system's git
    (`ProcessGitRunner`), run with only https and ssh allowed, no
    submodules, symbolic links checked out as plain files, LFS downloads
    off and no prompts; without git the page says it is needed. Tests use a
    fake runner. Still to do: a git shipped with the game (LibGit2Sharp or
    a managed client behind the same interface), clone progress
    percentages, holding a game start until a running update ends, saves
    recording the commit of each git package and warning when it has
    changed (#377), signatures (#361; git packages are unsigned and trusted
    as far as their https or ssh host), and Git LFS (refused for now).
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

**Road and rail presets.** A package adds or replaces road and railway
presets with TOML files listed under `roads`; the base game's road presets are
the package `core.roads` (`roads/presets.toml`). Every new game forgets the
previous game's presets and registers each package's in load order, so a later
package replaces a preset with the same id (`RoadPresetLoader`, called by
`GameContent.StartGame`). A broken preset is left out and reported, not the
package. One table per preset, named by its id:

```toml
["someone.boulevard"]
name = "Boulevard"                  # translated through the package's languages
class = "arterial"                  # local, collector, arterial, rural, motorway, footway, trunk
speed = 50                          # signed limit, km/h (a class's usual limit takes the ruleset's)
lanes = [                           # left to right looking forward, right-hand traffic
  "sidewalk both 4 calcada",        # <type> <direction> <width m> [surface]
  "driving backward 3.5",
  "median both 2",
  "driving forward 3.5",
  "sidewalk both 4 calcada",
]
supplements = ["water", "trees"]    # optional: road menu supplements switched on in order
overhead = ["trolleybus"]           # optional: trolleybus, tram, rail, third-rail
gauge = 1000                        # optional: tram track gauge, mm (default standard)

["someone.rail.heritage"]
network = "rail"                    # a railway preset (default "road")
name = "Heritage line"
kind = "heavy"                      # light-rail, metro, commuter, heavy, high-speed
electrification = "none"            # none, overhead, third-rail
power = "25kV 50Hz"                 # when electrified (default: the ruleset's for the kind)
speed = 60                          # line speed, km/h
clearance = 4.8                     # metres above the rails
strips = ["cess 3", "track both main 4 1000", "cess 3"]  # track <direction> <role> <width> <gauge>[+<second gauge>]
```

Lane types: `driving`, `parking`, `sidewalk`, `shoulder`, `biking`, `bus`,
`shared-left-turn`, `construction`, `buffer`, `median`, `light-rail`,
`planting`; directions `forward`, `backward`, `both`; surfaces `asphalt`,
`concrete`, `setts`, `calcada`, `gravel`, `dirt`, `pavers`, `grass`,
`ballast`. Supplements take the `road` console words (`water`, `gas`, `fibre`,
`low-voltage`, `sewer`, `storm`, `parking`, `bike`, `bus`, `trees`, `tram`,
`trolleybus`...). Track roles: `main`, `fast`, `slow`, `reversible`. The
game's railway presets are not in `core.roads`: they are composed from the
ruleset's engineering rules for every kind, track count, electrification,
power system and gauge (`RailPresets`, rail rules in [RULESETS.md](RULESETS.md)), and package
railway presets follow them. A package that declares no category and lists
`roads` is sorted under Transport. Not yet: turn markings and kerb parking
layouts per lane in the file.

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

## Plugins

A general Lua plugin is a file listed under `plugins` in the manifest. It
runs in its own `LuaSandbox` with exactly what rulesets have (the libraries
and `game.*` calls above); a broader plugin API, events, tools and UI panels
come later. A tiny plugin, `plugins/hello.lua`:

```lua
return {
  id = "hello",          -- optional: defaults to the file name ("hello")
  name = "Hello",        -- optional: shown when it fails
  on_load = function()
    game.log("hello loaded")
  end,
  on_new_month = function(date)
    if game.stat("population") > 1000 then
      game.command("set_calendar_pace", { pace = "week" })
    end
  end,
  on_unload = function()
    game.log("hello unloaded")
  end,
}
```

- **Lifecycle.** When a game starts or a save is opened, every plugin of the
  game's packages is read and its `on_load` called, in package load order
  and then in the order the manifest lists them (`Plugins.Load`, from
  `GameContent.StartGame`). `on_new_day`, `on_new_month` and `on_new_year`
  receive `{ year, month, day }` and run on the main thread every new day,
  month and year, after the ruleset, the scenario, politics and governance
  (`PluginHookSystem`). `on_unload` runs when the game's packages are
  replaced, last loaded first. Every hook is optional.
- **`on_load` and `on_unload` may not call `game.command`**: they also run
  when a save is opened or left, so a command there would change the world
  twice. Such a plugin is reported and left out. Change the world from a
  calendar hook. The clock `on_load` sees is not the city's.
- **Errors never stop the game.** A plugin that cannot be read or whose
  `on_load` fails is left out; the reasons are logged and kept in
  `Plugins.Errors`. A calendar hook that fails is logged and posted to the
  timeline once per message, and the plugin keeps running on later days:
  dropping it would make a city played on differ from the same city loaded
  from a save.
- **No state of its own.** A plugin must keep nothing between calls in Lua
  globals, upvalues or tables: they are not saved, so a loaded game would
  behave differently from one played on. Decide every hook from what the
  world says now (`game.date()`, `game.stat(...)`, `game.is_unlocked(...)`)
  and keep anything to remember in the world, changed through
  `game.command`. Constants and lookup tables set up while loading are fine.
  The same holds for rulesets and scenarios (see [SAVES.md](SAVES.md)).

Code: `Assets/OpenSkylines/Scripting/Plugin.cs`.

## Goods, industries and fiscal profiles

A package lists economy content under `economy`; each file returns
`{ goods = {...}, industries = {...} }` and adds to what earlier packages
defined. Fiscal profiles (fees, transfers, grants, bank terms, minimum wage
and starting money for a ruleset) go under `fiscal`. The base game's
`core.economy/economy/goods.lua` and `fiscal.lua` document every field; see
[ECONOMY.md](ECONOMY.md).
