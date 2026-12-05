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
utilities = ["utilities/power.lua"]   # utility line and facility types, each with its menu family (see design/NETWORKS.md "Utility types as package data")
scenarios = ["scenarios/river-town.lua"]  # Lua scenarios it provides (a scenario may bring a map and city, see RULESETS.md)
governance = ["governance/portugal.lua"]  # government hierarchies (see GOVERNANCE.md)
policies = ["policies/transport.lua"]     # policy definitions (see POLITICS.md "Policies")
plugins = ["plugins/hello.lua"]       # general Lua plugins, run in load order (see "Plugins")
roads = ["roads/presets.toml"]       # road and railway presets (see "Road and rail presets")
transport = ["transport/depots.toml"]  # car parks, depots, stations, ferries, airports... (see "Transport types")
assemblies = ["bin/Heavy.dll"]        # trusted C# plugin code; implies kind csharp (see "Trusted C# plugins")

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
- **Translations**: every text a package shows is written in **English** in
  its content; other languages are optional gettext PO files in `languages/`
  (`languages/pt-PT.po`), and `languages/en.po` may only correct the English
  wording. A text with no translation falls back on its own: regional file,
  base language, English. They count from the moment the package is
  installed (Content page, new-game screen, pre-flight) and in the game,
  after the game's own files and before the player's community files; a
  package's own text is looked up in its own files first, and its entries
  never replace the game's or another package's translation unless flagged
  `#, override` (`PackageTranslations`, `PackageLanguages`). The manifest may
  state `language = "en"`; a package that is not in English (another
  `language`, or texts with no Latin letters) fails `ossign check`,
  verification and the asset editor's pack. Template, update and check
  tools (`osi18n package-template`, `package-update`, `package-check`) and
  the limits: "Translating a package" in [TRANSLATING.md](TRANSLATING.md).
- **Where packages are found**: the game's own in
  `StreamingAssets/Packages` (folders in the editor, packed into `.osmod`
  files by every player build), community packages in
  `<persistent data>/Mods`.
- **Players see "Content"**: the main menu entry, its page and the new-game
  side panel call packages *content* (maps, buildings, vehicles, rules and
  plugins), not mods. The on-disk folder stays `Mods` and code keeps the
  `Mod*` names, so existing installs and saves need no migration; the
  Content page's "Open the content folder" button opens it.
- **Categories** (`category`, `ModCategories`): the Content page's
  *Installed* tab (the one it opens on) shows one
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
- **Search and origin** (#408, `ModListFilter`): above the tabs, a search
  field filters as you type (every word must appear in a package's name,
  id, author or description, ignoring case; at most 200 characters are
  used), and an origin choice shows *All origins*, *Core* (the game's own
  packages) or *Custom* (community packages, whether put in the content
  folder, installed from a repository or from git). Both combine with the
  tabs, the tab counts follow them, an empty result says so, and the
  choices are kept while the game runs, like the last tab. Each community
  item says where it came from: "content folder", "repository" or "git".
  The status line under the list only gives the outcome ("N packages will
  load" or "This set cannot load: ..."); the load order goes to the log
  (and the troubleshooting report). The new-game side panel shows counts
  only, so it has no search.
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
    under the list. The repository browser (#362) shows the same item for
    what a repository offers. Still to do: letting players load untested
    packages anyway.
  - *Verified compatibility* (#409, `ModVerification`,
    `Core/Modding/ModVerification.cs`): the badge above only repeats what
    the manifest declares. "Check" on an item loads the package against
    this build: its manifest (game range, plugin API, dependencies against
    what is installed), every file the manifest lists being there, road
    presets parsing, every `assets/<id>/asset.toml` parsing with its model
    present, and Lua plugins calling only `game.*` functions this game has
    (`ModVerification.LuaGameFunctions`, kept in step with
    `Scripting/LuaSandbox.cs`; comments and strings are ignored). The
    result is kept in `<content folder>/verification.toml`
    (`ModVerificationStore`) for that package version, its content hash
    (`ModContentHash`) and the game version, and a second badge says where
    the claim comes from: **Verified** (with the date and what was checked
    on hover), **Failed check** (the reasons under the description) or
    **Declared** (compatible by its manifest, never checked here). A
    changed file or another game version makes the result stale, and the
    badge goes back to Declared until the check runs again. `ossign check`
    runs the same verification (without dependencies), so CI and repository
    maintainers get it headless. The Lua half (`Scripting/LuaContentVerification.cs`,
    registered with `ModVerification.Register`) reads the package's
    rulesets, scenarios, governance hierarchies and policies as a game
    start does, with the packages it depends on, each in its own sandbox
    with `game.command` refused, and keeps nothing (the hierarchies loaded
    before are put back, `GovernanceCatalog.Isolate`). C# assemblies are
    read from their metadata, never loaded or run (`AssemblyReferences`, a
    bounded reader of the TypeRef, MemberRef and AssemblyRef tables): every
    type and member they use from an `OpenSquare*` assembly must exist in
    this game (`ModVerification.GameTypes`, by reflection over the
    assemblies loaded now; an assembly the game has not loaded is not
    checked); a damaged or hostile file is refused, not trusted. The asset
    editor runs the check before it packs and does not pack a package that
    fails it. *Simulation tick* (Unity only, `Scripting/PackageSimulationCheck.cs`):
    puts the package's content in force as a game start does
    (`GameContent.StartResolved`: rulesets, assets, presets, catalogues,
    policies, Lua plugins) with the core packages and its dependencies, makes
    a throwaway entity world with every game system (simulation, commands,
    scripting) on an empty flat 1 km map, and runs N ticks (300 by default)
    with the clock set so a new year (so a month and a day too) starts half
    way, so the day, month and year hooks run (#592), collecting exceptions,
    errors the systems log and plugin hooks that fail. The same run without
    the package goes first, and what fails there too is not counted. It is
    slow next to the load checks, so it runs only from its test
    (`PackageSimulationCheckTests`), the editor menu *OpenSquare >
    Packages > Check a package…* and headless:
    `Unity -batchmode -quit -projectPath . -executeMethod OpenSquare.Editor.PackageCheckMenu.RunFromCommandLine -ospackage PATH [-osticks N]`
    (exit 0 passed, 1 failed), never on install, and refuses in play mode
    (it replaces the content in force; afterwards no game is loaded). Not
    covered: trusted C# plugins (never run by any check), presentation,
    and what only a built city reaches (an empty map
    has no roads, buildings or people for content to act on); `ossign`
    cannot run it (no Unity). *Repository results*: a repository can
    publish its own signed check per version in the index (see
    "Repositories", `verified`); a check run here wins. Members
    used on generic instantiations (`List<T>.Add`, a game's generic type)
    are read through their TypeSpec signatures (GENERICINST of a TypeRef;
    other TypeSpecs, such as arrays, are not followed). After an install or
    update from a repository or git (manual, at game start, or from the
    pre-flight), the package is checked by itself the next time the
    Content page fills (on the main thread, which the Lua check needs,
    `ModsPage.VerifyWhenShown`); a line at the top of the page says what
    was checked and what failed, and the badges show it.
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
    on this version); the pre-flight below shows it before a save loads.
  - *Pre-flight* (#410, `ModPreflight` in `Core/Modding/ModPreflight.cs`,
    the dialog `UI/Menu/PreflightDialog.cs`, wired in `UI/GameFlow.cs`):
    before a new game, a scenario (played or opened in the scenario
    editor) or a saved game loads, the exact set that would load is
    diagnosed. With no problem, the game starts as before, with no extra
    screen. Otherwise a dialog lists the problems grouped by package, the
    recommended fix first, and offers *Fix and continue*, *Continue anyway*
    (only when the set loads as it is), *Open the Content page* (from the
    menu) and *Cancel*.
    - New games and scenarios: the recommended fix is the smallest change
      to the enabled set that makes it load (`ModPreflight.SmallestFix`:
      round by round, the first error's cheapest "disable" fix, so a
      package that is fine stays on); a missing dependency that a
      repository or git source can provide (`GameFlow.CanGetPackage`) is
      offered to *Get* first, since getting it beats turning anything off.
      *Fix and continue* saves the new enabled set and starts.
    - Saves: the save's recorded packages are compared with what is
      installed. The recommended way to open it uses each package at its
      recorded version, else the best installed version that works on this
      game (said: "loads instead of ..."), else leaves it out (said:
      "buildings, vehicles and anything else this city has from it will be
      missing"). Nothing the save uses is left out without saying so.
    - After loading, when content failed to load (`ModRuntimeErrors`), the
      city's timeline says how many errors there were and points to the
      Content page, not only the log.
    - Saves made since this version record how much of the city comes
      from each package (the `content.usage` section, `ModContentUsage`):
      buildings and placed assets by their asset's package. Leaving a
      package out then says what it means for this city: "city.props 1.2.0
      is left out: 142 buildings and 3 placed assets from it will be
      missing from this city." Older saves get the general wording.
    - Getting a package and going on: `GameFlow.CanGetPackage` asks the
      repositories (an index read this run lists a version in range that
      works on this game, `RepositoryPanel.CanGet`; the indexes are read at
      start whenever repositories are set up) and git (the package was
      installed from git, so an update may bring a version that fits,
      `GitContentPanel.CanUpdate`). *Get* installs it (with what it needs)
      or updates it in the background, then runs the pre-flight again and
      starts or opens the save when nothing is wrong any more.
    - Version switches: a dependency installed at a version out of range
      is got at a version in range; a package that does not work on this
      game version is got at a version that does ("Get a version of ...
      that works on this game version, instead of turning it off"); a save
      gets the version it was made with first, else any that works.
    - Multiplayer starts, on top of the lobby's handshake (#377): the set
      every machine agreed on cannot be changed here, so the dialog only
      says what is wrong when that set does not resolve
      (`ModPreflight.ForRequests`), and the start then fails as before.
    - Unattended runs (batch mode) never show the dialog.
  - *Choosing an overlap's winner* (#410): where two enabled community
    packages provide the same content, the pre-flight asks which one wins
    ("a.roads wins"), and the Content page's *Keep* does the same, without
    turning the other off. The choice is kept in `GameSetup.LoadLast`
    (the player's settings): those packages ask to load after the others
    (`ModRequest.Order`, `ModRequest.WithLoadLast`; dependencies still load
    first), the last chosen last. The resolved order is what a save
    records, and a save asks for its recorded order again
    (`ModSetRecord.ToRequests`), so a city keeps its winner. Multiplayer
    loads the agreed set in its plain order.
  - Still to do: keeping safe mode
    and the culprit search across a crash; attributing errors of C# plugins
    and of meshes decoded after the game started.
- **Limits** (code audit #492): a package is untrusted input, so what it can
  make the game do is bounded, and a bad package is skipped and reported,
  never the whole set.
  - *TOML* (`TomlLite`): arrays nest at most 64 deep (#507).
  - *Archives* (`ModPackage`): at most 1 GB once unpacked, counting the
    bytes actually inflated, not the sizes the archive declares, and at
    most 65 536 entries (#508). A file that cannot be read (locked,
    unreadable, broken) skips only its package (`ModPackage.OpenFolder`).
  - *Folder packages* read only the files they list, the ones a signature
    covers: never a `.meta` file or anything under `.git/`, whatever the
    spelling (#517). A signed folder package is read into memory once by
    its signature check, so what was checked is what loads, even if git
    updates the folder meanwhile; and a game does not start while an
    install or update from git runs (`GitInstaller.AnyJobRunning`).
  - *Dependencies*: at most 256 packages per `[dependencies]` or
    `[conflicts]` table; the resolver keeps its own stack of choices
    instead of recursing, so a long chain cannot overflow the call stack,
    and a repository index lists at most 10 000 packages and 500 versions
    of each (#516).
  - *What loads*: a game nobody chose packages for (the one at boot) loads
    the game's own packages and those switched on, never one only
    installed (#514, `ModRequest.Enabled`).
  - *Helpers* (`ChildProcess`): git and secret-tool run with a time limit
    that holds while they wait (both outputs are read as they run), and on
    time-out the whole process tree is stopped, so no helper is left with
    a token in its environment (#518). ssh user names are plain names: no
    leading `-`, no `=`, no `%` escapes (#520).
  - *Signing keys* are written readable by their owner only: mode 0600 on
    Linux and macOS, an owner-only ACL on Windows; a key that cannot be
    made private is not written (#519, `PrivateFile`).
- **Installing from git** (#405, `GitInstaller` in `Core/Modding/GitSources.cs`,
  UI in `UI/Menu/GitContentPanel.cs`): "Add from git", on the Content page's
  *Git* tab, takes a repository address and an optional branch or tag. The repository
  must be a package (`manifest.toml` at its root).
  - *Addresses* (`GitAddress`): only `https://`, `ssh://` and
    `user@host:path`; plain http, `file://`, local paths, `transport::`
    helpers, anything starting with `-` and passwords in the address are
    refused. Branch and tag names are plain (letters, digits, `. _ / + -`).
  - *Install*: cloned into `<content folder>/.git-staging/<name>`, its
    Git LFS files filled in (below), checked (`GitPackageCheck`: a valid
    manifest, no symbolic links, no Git LFS pointer files left, at most
    1 GB of files), then moved to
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
    submodules, symbolic links checked out as plain files, git's own LFS
    downloads off (the game fetches LFS files itself, below) and no prompts; without git the page says it is needed. Tests use a
    fake runner. Without git installed, installing from git says it is
    needed: a git client shipped with the game (#586) is not done. A
    managed client means the smart HTTP protocol, pack files with their
    delta chains, an inflater of its own (.NET's DeflateStream cannot say
    where a packed object ends) and SHA-1 object checks, a project of its
    own; LibGit2Sharp means native libraries on every platform. Either
    would go behind `IGitRunner` (a follow-up issue). Clones and fetches
    run with `--progress`, and the git panel shows the phase and its
    percentage ("git: receiving 45%") as git's stderr comes in
    (`GitProgress`; stderr read line by line, each line cut to 1024
    characters and at most 64 KB kept for the error message,
    `ChildProcess.ReadLines`).
  - *Saves remember the commit* (#586, `ModGitRecord`, saved in the
    `content.git` section by `Scripting/GitContentSaveSection.cs`): each
    git-installed package of the loaded set with its address and commit.
    Before the save loads, the pre-flight says when one has moved on
    ("installed from git at commit b…; this city was made with commit
    a…") and offers *Check out*: `GitInstaller.CheckOut` puts the package
    at that commit (fetching first when the clone does not have it), runs
    the package checks (undone when they fail) and pins it, so updating at
    game start leaves it there; "Update now" moves it on again.
  - *Signing across updates* (#586): an update whose package is signed
    with another key than the installed one, or no longer signed, is
    refused and undone, even with "Update now" (a repository that commits
    a `signature.toml` is checked like any folder package, see "Signing";
    most git packages are unsigned and trusted as far as their https or
    ssh host). Starting a game while an install or update runs is held
    (`GitInstaller.AnyJobRunning`).
  - *Git LFS* (#416, `GitLfs` in `Core/Modding/GitLfs.cs`): a repository
    may keep its large files (meshes, textures, sounds, maps) in Git LFS.
    git itself still never runs LFS (its filters stay off); the game reads
    the pointer files of the checkout and downloads their files itself with
    the LFS batch API, without `git-lfs` installed:
    - the LFS server is the repository's own host
      (`https://host/path.git/info/lfs`; an ssh address uses https on the
      same host); `.lfsconfig` and `lfs.url` are never read, so a
      repository cannot send the game elsewhere;
    - only https, for the batch call, the download addresses and every
      redirect; a redirect goes only to the LFS server's host or the host
      of the address it gave (signed storage on S3 or a CDN is common: it is
      allowed, and the panel names it after the install);
    - the token for the repository (if any) is sent only to the LFS server's
      own host, never to a storage host; a download gets only the headers
      the server's answer gave it (bounded in count and length);
    - the sizes in the pointers are added to the other files and checked
      against the 1 GB limit before anything downloads; at most 20 000 LFS
      files; every file is checked against its pointer's SHA-256 and size,
      and refused on a mismatch or when it is larger;
    - files download into the clone's `.git/opensquare-lfs/` folder: an
      interrupted download resumes (an http range request), "Stop the
      download" in the panel stops it, and before an update the game puts
      the pointers back (so git sees no local change) and keeps the files
      there, so an update downloads only what changed;
    - the package checks and signing (#361) run on the files after LFS
      filled them in, never on the pointers;
    - clear errors for an object missing on the server, a host that has
      used up its LFS quota, and a login that LFS needs but git did not.
    - logging in (`Core/Modding/GitLfsLogin.cs`): for an ssh address the
      game runs `git-lfs-authenticate <path> download` over the player's
      own ssh login (BatchMode, a time limit), and uses the LFS address
      and headers it answers, only when they are https on the same host;
      an https LFS server that wants a login git did not need is asked for
      one from the player's git credential helpers (`git credential fill`,
      no terminal prompt), once; a token saved for the repository is used
      first;
    - before anything downloads, a manual install or "Update now" shows
      how many LFS files there are, their size and what is left to
      download, and waits for *Download* or *Do not download* (updates at
      game start download without asking, within the same limits).
- **Signing** (#361, `Core/Modding/ModSigning.cs`; the author tool
  `ossign` in `DotNet/OpenSquare.Sign`): a package may carry a
  `signature.toml` at its root that says who vouches for its files.
  - *What is signed*: one text with a header, the signer's name and one
    line per file (every file but `signature.toml`, sorted by path) with its
    SHA-256 (`ModSigning.SignedText`). The signature is RSA PKCS#1 v1.5 over
    SHA-256 of that text, made and checked with .NET's
    `System.Security.Cryptography` (RSA because Unity's Mono profile has
    neither Ed25519 nor working ECDSA). Changing, adding or removing any
    file, the manifest included, or the signer's name breaks it. A folder
    package is hashed as it packs (no `.meta`, no `.git/`), so signing a
    folder and packing it gives a package that still verifies.
  - *The file*:
    ```toml
    format = 1
    algorithm = "rsa-pkcs1-sha256"
    signer = "Tiago"                  # the author's name, covered by the signature
    key = "rsa:AQAB:..."              # public key: base64 exponent and modulus, 2048 to 8192 bits
    signature = "..."                 # base64
    ```
  - *Keys and trust*: a key is known by its fingerprint, the SHA-256 of
    the `key` text (64 hex digits; the screen shows the first 16 in groups
    of four). The game trusts its own keys (`ModTrust.GameKeys`, empty
    until the project makes a release key, whose private half never goes
    into this repository) and those the player trusted, kept in
    `<content folder>/trusted-keys.toml`, one table per fingerprint with the
    name the player knows it by. The signer's name alone proves nothing:
    anyone can make a key called anything, so trust is per key.
  - *In the Content page* (`PackageListItem.SignatureBadge`): **Signed:
    &lt;name&gt;** (a trusted key, under the name it was trusted as),
    **Signed, unknown key** (valid, but the key is not trusted; "Trust this
    signer" trusts it, after checking the fingerprint in the tooltip with
    the author), **Unsigned** (every community package without a signature;
    the game's own unsigned packages show no signature badge, just "game"),
    **Signature broken**. A package with a broken signature (changed after
    signing, or an unreadable `signature.toml`) does not load at all:
    `GameContent.FindInstalled` leaves it out and the Content page lists it
    among the errors (`ModSigning.DropInvalid`). "Stop trusting" on a
    trusted package removes its key (not one of the game's).
  - *C#*: C# packages keep their "not sandboxed" badge, and say "not from
    a trusted signer" unless signed by a trusted key. C# runs only from a
    package `ModSigning.MayRunCSharp` allows, signed by a trusted key, and
    then only once the player has allowed that exact code (#368, see
    "Trusted C# plugins").
  - *For authors* (`dotnet run --project DotNet/OpenSquare.Sign -- ...`):
    `keygen my.oskey --signer "Your name"` makes a key (RSA 3072, never
    overwrites a file), `fingerprint my.oskey` prints what players check,
    `sign FOLDER my.oskey` writes `FOLDER/signature.toml`, `pack FOLDER
    out.osmod my.oskey` signs and packs, `verify PACKAGE [--trusted FILE]`
    checks one. `attest FILE.osmod repo.oskey [--game VERSION]` runs the
    game's verification on a package file and prints the result signed for
    a repository index ("Repositories", *Verification results*). `check PACKAGE [--git] [--require-signature]` runs the
    game's own checks on a folder or `.osmod` (it opens as the game opens
    it; the asset editor's checks on every asset; the signature, unsigned
    being a warning unless `--require-signature`; with `--git`, what "Add
    from git" checks) and exits 1 on an error: the CI of
    `opensquare-content` and of private git package repositories runs
    it. The key file (`.oskey`) is private: keep it out of every
    package and repository (`.gitignore` ignores `*.oskey`, and signing
    refuses a package that contains a key file, or a key file kept inside
    the folder being signed). Sign last: any later change, even re-packing
    with an edited file, needs a new signature.
  - *For the repository index* (#362): `ModSigning.Verify(package, trust)`
    gives the status, the key's fingerprint and the signer; the repository
    client refuses a broken signature, a download whose key differs from
    the one its index entry names, and an update that drops or changes the
    key of what it installed before (see "Repositories").
  - Still to do: the asset editor signing as it packs; a project release
    key in `ModTrust.GameKeys` and signing the game's own packages with it;
    revoking a key (a list of revoked fingerprints shipped with the game
    and the index); a signature over a package's git commit; refusing a git
    update that changes the key.
- **Repositories** (#362, `RepositoryClient` in `Core/Modding/ModRepository.cs`,
  UI in `UI/Menu/RepositoryPanel.cs`): a repository is a plain file,
  `index.json`, listing packages and their versions, served over https
  next to (or pointing at) the `.osmod` files. The Content page's
  *Browse repositories* tab lists the repositories used (add one by the
  address of its `index.json`, or remove it), "Check repositories" reads
  them, and a search box filters what they offer, each shown as the same
  item as installed packages, with its compatibility badge, size, source
  and *Install*, or *Update* when a newer version would load.
  - *Where mods are shared*: decided (#362) as self-hosted, plain files,
    any host. The game's own index is `RepositoryRegistry.DefaultRepository`,
    the `index.json` of the repository `tiagoagueda/opensquare-content`
    on the project's Forgejo (`source.tiagoagueda.com`), served raw from
    its `main` branch; contributions arrive there as pull requests adding a
    package file and its index entry. Anyone can host another index (a
    Forgejo or GitHub repository, release attachments, any static web
    server) and players add it by address; download addresses may point to
    other https hosts. No server code is needed, and the index is easy to
    mirror. The repository keeps packages in Git LFS, so its index points
    at Forgejo's `/media/` addresses (`/raw/` serves only the LFS pointer),
    and its CI checks every pull request with `tools/check_index.py`; its
    README says how to add a package.
  - *Format* (`RepositoryIndex`, format 1). Package fields: `id`
    (community ids only, never `core.*`), `name`, `description`, `author`,
    `homepage` (https), `category`. Version fields: `version`, `url`
    (absolute https, or relative to the index), `sha256`, `size` (bytes, at
    most 1 GB), and the manifest's `game`, `api`, `kind`, `dependencies`
    and `conflicts`, so the game can resolve and badge a version before
    downloading it; optional `key`, the fingerprint of the signing key the
    file must carry. Optional `translations` (#821): the package's name and
    description in other languages, `{ "pt-PT": { "name": "…",
    "description": "…" } }`, at most 64 languages, clipped like the English
    ones, which stay required; the browser shows the player's language,
    falling back text by text to the base language and then the English.
    `build_index.py` fills it from the package's `languages/<code>.po`.
    Entries that are not valid are skipped and listed, not
    the whole index; an index of another format is refused with a hint to
    update the game. At most 16 MB.
  - *Verification results* (#409, `RepositoryVerification` in
    `Core/Modding/RepositoryVerification.cs`): a version may carry
    `verified`, the repository's run of the game's check
    (`ModVerification`, as `ossign check`) on that file:
    `{ "game": "0.5.0", "passed": true, "checked": "2026-11-28T10:30:00Z",
    "failures": [], "signer": "…", "key": "rsa:…", "signature": "…" }`.
    It is signed with a package signing key (RSA PKCS#1 v1.5 over SHA-256)
    over a text naming the package id, version and the file's `sha256` from
    the same entry, the game version, the outcome, the date and every
    failure line, so it cannot be moved to another file or edited. The
    Content page shows **Verified by &lt;name&gt; on &lt;version&gt;** (or
    **Failed check by …**, with the failures on hover) only when the
    signature checks against a key the player trusts (the same trusted keys
    as package signatures; the name is the one the player gave the key);
    a result from another game version shows with the untested colour; an
    untrusted key gives only a faint note; a broken signature nothing. A
    check the player ran here on the same version takes precedence. Read
    bounded: at most 20 failure lines of 300 characters, a key of 4096 and
    a signature of 2048 characters, a valid signer and date; a malformed
    result is dropped and listed, the version stays. The signature is
    checked when shown, once per trust change.

    ```json
    { "format": 1, "name": "OpenSquare community content",
      "packages": [ { "id": "someone.station-props", "name": "Station props",
        "author": "Someone", "category": ["props"],
        "versions": [ { "version": "1.2.0", "url": "someone.station-props-1.2.0.osmod",
          "sha256": "…", "size": 123456, "game": ">=0.1", "kind": ["assets"],
          "dependencies": { "core.rail": ">=1.0" } } ] } ] }
    ```

  - *Publishing*: `python Tools/modding/build_index.py FOLDER --name "…"
    [--pin-keys] [--base-url https://…/]` writes `FOLDER/index.json` from
    every `<id>-<version>.osmod` in it (fields copied from each manifest,
    checksums computed; `--pin-keys` records each signed package's key).
    Upload the folder as it is. Declare `category` in the manifest: a
    listing cannot look inside the package to infer one. `--attest KEYFILE`
    adds each version's signed `verified` result: it runs
    `ossign attest FILE KEYFILE` per file (the .NET check of the ossign
    build; `--ossign "…"` says how to run it, by default `dotnet run
    --project DotNet/OpenSquare.Sign --`), which prints the JSON object.
    `--verification results.json` takes results made earlier instead (a
    JSON object of file name to that object). Either way each result is
    checked for shape and the same bounds as the game reads; one that is not
    is left out with a message. The game version in a result is the one
    ossign was built as, unless `--game VERSION` (passed on to `ossign
    attest`) names another: the manifest is then checked against that
    version, but the checks are still the build's, so rebuild ossign when a
    release changes them. The Lua half and the
    simulation tick need Unity and are not part of a repository's result.
  - *Installing* (`RepositoryClient.Plan`, `Install`): the same resolver a
    game start uses, over the installed packages plus every indexed
    version, picks the newest version that loads on this game with its
    dependencies and lists what to download (an installed version that is
    the one chosen is not downloaded again; otherwise the newest
    dependencies are). Each file goes to `<content folder>/.repo-staging`,
    must have the listed size and SHA-256, be a valid package whose
    manifest has the listed id and version, and pass the signature check
    (#361, `ModSigning.Verify` against the player's trust): a broken
    signature is refused, and so is a file not signed with the index's
    `key`, or, for an update, with the key of the version installed before.
    Only then is it moved to `<content folder>/<id>-<version>.osmod`. All or
    nothing: if one file fails, the ones already moved in are removed. Nothing
    downloaded runs, and nothing is switched on; the player does that.
  - *Registry*: `<content folder>/repositories.toml` keeps the repository
    addresses (in priority order: the first to list a version wins), the
    `check_on_start` switch and, per installed file, its id, version,
    repository, SHA-256 and signature status, signer and key. Entries that
    fail the address or file-name checks are ignored. Each index's last copy
    is kept in `<content folder>/.repo-cache/` (named by a hash of its
    address), so the page can still browse offline and says so.
  - *Updates*: when the main menu first opens (`RepositoryPanel.CheckOnLoad`,
    in the background, only if something was installed from a repository
    and checking is on) the indexes are read and newer versions found
    (`RepositoryClient.Updates`: the version a fresh install would choose,
    when newer than the newest installed). Updates are never installed by
    themselves: the player presses *Update* on the item (or in the browser)
    or *Update all*; a version that adds C# says so first. After an update
    the older files the client installed are deleted, unless another
    installed package depends on an older version the new one does not
    satisfy. Installed items from a repository show a "repository" badge,
    their source, *Update to x* and *Remove* (two clicks; only files the
    registry lists).
  - *Downloads* (`IRepositoryTransport`): `HttpRepositoryTransport`
    (.NET's HttpClient, https only, never following a redirect to http,
    stopping at the listed size); tests serve files from a local folder.
  - Still to do: download progress and cancelling; preferring an installed
    dependency over a newer download; ratings, screenshots and thumbnails in
    the index (the browser shows the category icon); a revocation list for
    keys and yanked versions; offering updates for packages copied in by
    hand; holding a game start while an install runs.
- **Resolving** (`ModResolver.Resolve`): picks the newest version of every
  requested package and its dependencies that satisfies every range, the
  game version and the plugin API, with no conflicts; backtracks when the
  newest choice leads nowhere; explains failures in words. Load order puts
  dependencies first, then `core.*`, then by id, so it never depends on the
  file system.
- **Saves** keep a `ModSetRecord` (one `id version` line per package, in load
  order). Opening a save resolves exactly those versions, or lists what is
  missing.
- **Multiplayer requires the same set**: every player needs the same game
  version, packages (by version and content hash) and C# plugins as the host,
  or the join is refused with what to change (`ModSetDigest`, `ModSetMatch`;
  [MULTIPLAYER.md](MULTIPLAYER.md), "Same content for everyone").

Code: `Assets/OpenSquare/Core/Modding/`.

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
  "sidewalk both 4 calcada",        # <type> <direction> <width m> [surface] [turns=<turn>+<turn>...]
  "parking backward 4.8",
  "driving backward 3.5",
  "median both 2",
  "driving forward 3.5 turns=left+straight",
  "driving forward 3.5 turns=right",
  "parking forward 4.8",
  "sidewalk both 4 calcada",
]
supplements = ["water", "trees"]    # optional: road menu supplements switched on in order
starter = ["water", "low-voltage"]  # optional: utility lines the road tool adds when a player picks the preset; not part of it
overhead = ["trolleybus"]           # optional: trolleybus, tram, rail, third-rail
gauge = 1000                        # optional: tram track gauge, mm (default standard)
parking = "angled"                  # optional: bays of every parking strip: parallel (default), angled, perpendicular
bays = ["disabled 2", "ev-charging 1"]  # optional: reserved bays per 100 m of kerb, 1 to 20 each
charger = "dc-fast"                 # optional, with ev-charging bays: ac-slow (default), ac-fast, dc-fast, dc-high
bus_stops = false                   # optional: whether buses and trams may stop on it (left out, the ruleset's rule for its class)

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
`ballast`.

*Turn markings* (`turns=`, after the surface if there is one) are the
arrows painted on a lane before the junction it leads into, like OSM's
`turn:lanes`: `u-turn`, `left`, `slight-left`, `straight`, `slight-right`,
`right`, joined by `+`, each at most once. Traffic in that lane makes only
those movements; a lane without markings makes every movement the junction
offers. Only `driving`, `bus` and `biking` lanes running one way take them;
they are written for right-hand traffic like the lanes and mirrored with
them (left becomes right) for left-hand traffic. These are the markings the
lane editor sets (`LaneSpec.Turns`).

*Kerb parking* (`parking`, `bays`, `charger`) is the kerb layout the road
menu sets (`CrossSection.Kerb`, `KerbParking`), and applies to every parking
strip of the road. Its sides are where the `parking` strips stand in
`lanes` (or both sides, from the `parking` supplement), so a preset that
gives these keys needs a parking strip; a strip in `lanes` must be as deep as
its layout's bays (2.2 m parallel, 4.8 m angled, 5 m perpendicular), and the
supplement lays its strips out at that depth. `bays` reserves bays per 100 m
of kerb for `disabled`, `ev-charging`, `loading`, `taxi`, `police` and
`ambulance` drivers (each use once; the rest of the kerb is general bays);
`charger` is the charger at the charging bays. A bad word, a value out of
range, a key that does not fit the lane, or a shallow strip leaves the preset
out with the reason.

`RoadPresetFile.Write` writes presets (road and railway) back in this format,
leaving keys at their defaults out, and reading what it wrote gives the same
presets. Supplements take the `road` console words (`water`, `gas`, `fibre`,
`low-voltage`, `sewer`, `storm`, `parking`, `bike`, `bus`, `trees`, `tram`,
`trolleybus`...). Track roles: `main`, `fast`, `slow`, `reversible`. The
game's railway presets are not in `core.roads`: they are composed from the
ruleset's engineering rules for every kind, track count, electrification,
power system and gauge (`RailPresets`, rail rules in [RULESETS.md](RULESETS.md)), and package
railway presets follow them. A package that declares no category and lists
`roads` is sorted under Transport. Not yet: a different kerb layout on each
side of one road (the game's model has one layout per road), and exporting a
player-built road to a preset file from the game.

**Transport types.** Car parks, bus, tram and train depots, stops and
stations, coach terminals and freight yards, ferries, monorails, cable cars,
balloon fields and airship masts, street lifts, funiculars, airports and
the airliners they plan for, and the figures tunnel bores are sized with,
are package data (issue #79): TOML files listed under `transport`. The base
game's are the package `core.transport` (`transport/facilities.toml`,
`ferries.toml`, `monorails.toml`, `cable-cars.toml`, `air-tours.toml`,
`street-lifts.toml`, `funiculars.toml`, `airports.toml`, `aircraft.toml`,
`tunnel-profiles.toml`, `mobility.toml`, `tankers.toml`, `helicopters.toml`). Every new game reads the base game's first, then
each package's in load order (`TransportContent.Load`, called by
`GameContent.StartGame`): a type whose id is already there replaces it where
it stands, whole; a new id goes at the end of its catalogue. The base game's
are always read, even when a game's set leaves `core.transport` out. A
broken file or type is left out and reported, not the package. Until a game
starts (and in tests) the game uses the base game's, read from
`core.transport` in the base packages folder. Placed facilities, lines and
airports keep their type's id, so a save needs nothing more; a type that is
gone (its mod switched off) is not found, as with any unknown id.

A type may have `first_year` (a whole year, `TransportEra`): its tool is
greyed in the HUD before it, saying so; left out, it is open in any year. The
base game's types have theirs (a tram depot 1880, a rail station 1840, a bus
depot 1920, a funicular 1870, a helicopter service 1950s). Facilities, ferries,
monorails, cable cars, street lifts, funiculars and helicopter services have it.

Each file names its catalogue (`facilities`, `ferries`, `monorails`,
`cable-cars`, `air-tours`, `street-lifts`, `funiculars`, `airports`,
`aircraft`, `tunnel-profiles`, and `mobility` (`MobilityServiceType`:
ride-hailing apps, robotaxi fleets, car sharing schemes, #422 to #424),
`tankers` (`TankerType`, #428) and `helicopters` (`HelicopterServiceType`, #425))
and has one table per type, named by its id
(by its class, `turboprop` or `narrow-body`, for aircraft). The keys are the
type's fields in snake_case (`BusBays` is `bus_bays`; the field lists are
`TransportFacilityType`, `FerryType`, `MonorailType`, `RopewayType`,
`AirTourType`, `StreetLiftType`, `FunicularType`, `AirportType`,
`AircraftCategory`), in their own units: metres, m/s, money in cents, times
of day in minutes after midnight. Choices are kebab-case. A key left out
keeps the field's default; each catalogue needs a few (a facility its
`name`, `kind`, `asset_id`, `cost_key`, `width` and `depth`). An unknown
key, a negative number or an unknown choice is an error.

A facility's `needs` list says what must be there before anything runs
(`"line"`, `"stops"`, `"depot"`, `"power"`; TRANSIT.md "What a depot or stop
needs"). Utility types declare theirs in a utilities file's `needs` table
(design/NETWORKS.md "Utility types as package data"). Both feed the tool's
hint, the card's checklist and [NEEDS.md](NEEDS.md).

```toml
catalog = "facilities"

["someone.bus.depot.small"]
name = "Small bus depot, 12 buses"     # translated through the package's languages
group = "buses"                        # where the toolbar lists it; left out, its kind's group
kind = "bus-depot"                     # surface-parking, parking-garage, underground-parking, bus-depot,
                                       # bus-stop, tram-depot, rail-depot, rail-station, coach-terminal, freight-yard
asset_id = "someone.depots/small-depot"  # the model (its footprint should match width and depth)
cost_key = "bus_depot"                 # its row in the ruleset's transport_facilities table
width = 30.0
depth = 40.0
bus_bays = 12
jobs = 30
```

Every type the tools build (all catalogues here but `aircraft`, `tunnel-profiles`,
`mobility` and `tankers`) is listed on the toolbar from these files (#610),
so a package's type appears on its own: car parks in the Parking menu, the
rest in the public transport menu, ordered by `group`: `rail`,
`metro-and-light-rail`, `trams`, `buses`, `individual`, `air`, `water`,
`cable-cars` or `funiculars` (the nine of #419; also the entry's dock tab,
docs/UI.md). Left out, a type takes its kind's group (`TransportGroups.Of`).
A facility's icon and the feature a scenario locks it with follow its `kind`.

A rail depot names the kinds of line its yards serve (issue #433): `yards =
["metro"]`, or a combined site's `yards = ["metro", "light_rail"]` with
`yard_bays = [16, 8]` (the trains each yard holds; left out, they share
`train_bays`). A line runs only from a depot with a yard of its kind; a
rail depot without `yards` runs every train. `below_ground = true` with
`platform_metres` (its stabling roads) makes it an underground depot, dug
like an underground station. A cable car type's `kind` is `gondola`,
`chairlift`, `drag-lift` or `magic-carpet` (issue #426), with
`wind_hold_ms`, `snow_water_mm`, `summer_service`, `travellers` and
`max_length_metres` for when it runs and who rides it, and `lift_pass_cents`
for the day pass tourists buy (docs/TRANSIT.md, "Ski lifts and runs"). Any
facility may give `power_kw` (what it draws from the city's grid) and a
surface one `noise_db` (its sound power); a rail station `airlocks` (a vacuum
tube's pods call only where there are some).

A `tunnel-profiles` file sets any of the figures, by table (`[circular]`
`lining_share`, `min_lining`, `annulus_gap`; `[box]` `wall`, `gallery`,
`inner_wall`; `[horseshoe]` `lining`; `[wires]` `trolleybus`, `tram`,
`suspension`; see [TUNNELS.md](TUNNELS.md)); a later package's value wins.
Not yet: removing a base type, a kind of facility the code does not know,
prices in the type rather than the ruleset's `transport_facilities` table,
and a type's model checked against its footprint when a mod loads (the base
game's are checked by `TransportModelTests`).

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
by `LuaSandbox` (`Assets/OpenSquare/Scripting/`), the only class that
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
- `game.query(name, args)` reads the world (taxes, fees, loans, policies,
  who the script acts for...), `game.can(name, args)` asks whether a
  command would be accepted now, and `game.api` holds the plugin API's
  version and level: see [PLUGINS.md](PLUGINS.md).
- `sortedpairs(t)` iterates in a fixed key order: numbers ascending, then
  strings (by character code), then `false`, then `true`. A table, function
  or other key has no order that is the same on every machine, so it is an
  error. Use it whenever the result depends on iteration order.
- **Only from hooks.** `game.command` is refused while a file is read: a
  ruleset, scenario, goods, fiscal, service, utility, governance or policy
  file, or a plugin's. Every package's files are read at every start and
  load, chosen or not, so a command there would act again and again, without
  a vote. A ruleset or scenario may act only from its calendar hooks
  (`on_new_day`, `on_new_month`, `on_new_year`), and only the chosen ones'
  hooks run; its `tax_due`, seat functions and conditions may not act. A
  plugin acts from its calendar hooks, event handlers, tools and buttons
  (`LuaSandbox.CommandsOpen`, `RunWithoutCommands`).
- **Budgets** (`Scripting/LuaLimits.cs`). Every entry has an instruction
  budget (5 million by default). A script that runs past it is stopped in a
  way Lua cannot catch: its entry's cancellation token is cancelled, so
  neither `pcall`, `xpcall` nor `coroutine.resume` keeps it going, and a
  loop of them stops too. The hook runs inside coroutines as well. The
  built-ins whose work the hook cannot see are replaced by budgeted ones:
  `string.find`, `match`, `gmatch` and `gsub` run on the game's own port of
  Lua 5.2's matcher (`LuaPattern`), which counts each step against the
  entry's instructions, so a pattern that backtracks without end is stopped;
  `string.rep`, `string.format`, `table.concat` and `gsub` refuse a result
  longer than 1 Mi characters (an ordinary error), and an entry may build at
  most 16 Mi characters with them in all. Character classes (`%a`, `%d`...)
  are ASCII, as in C, so a pattern means the same on every machine. A
  wall-clock watchdog stops an entry that takes over 2 seconds whatever it
  does; it is a last resort, since real time differs between machines (and
  so a game stopped by it can desync). The state stays usable after a stop.
- **Allowances.** A plugin's calendar hooks and event handlers share 10
  million instructions per tick (`Plugin.TickBudget`), and its panel draws,
  buttons and tool callbacks 4 million per frame (`Plugin.FrameBudget`); an
  entry gets at most what is left, and none runs once it is spent. Every
  entry costs at least 1000. When its hooks and handlers are stopped for
  their budget three times in a row (`Plugin.MaxBudgetFailures`), they are
  turned off for the rest of the game, with a message on the timeline; that
  is saved (section `plugins`, `PluginSaveSection`), so a loaded game and a
  joiner call the same handlers. Panels and tools that keep running over are
  turned off until the game is loaded again (local, not saved).
- **Strings built with `..`** are bounded as well (`LuaConcatGuard`): every
  chunk is compiled, then each concatenation in it is followed by a probe
  that refuses a result over 1 Mi characters (an ordinary error) and charges
  the copy to the entry's instructions. The string metatable is hidden
  (`getmetatable('')` is `false`) so the probe cannot be undone.
- **Memory.** What a Lua state holds is estimated (`LuaMemory`: everything
  reachable from its globals and registry, through tables, upvalues and
  coroutines, each object counted once, the same on every machine) after a
  file is read, after an entry of 250 000 instructions or more, and every
  16 entries. Over 64 MB (`LuaSandbox.MemoryCap`) the entry fails
  (`LuaStop.Memory`). A plugin is then stopped at once: its hooks and
  handlers are turned off (saved, as for budgets) and its state is rebuilt
  empty (`LuaSandbox.Rebuild`), so what it grew is let go; when its panels
  or tools grew it, those are turned off and their state rebuilt. A
  ruleset's failing hook is reported like any other failure. Within one
  entry the instruction budget bounds how much a script can grow.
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
and `game.*` calls above); it can also add UI panels (see "Plugin panels"
below), add toolbar tools (see "Plugin tools" below) and react to events (see "Plugin events" below). The plugin API
proper, versioned and kept stable (what a plugin may read with
`game.query`, which commands it may issue, the permissions it declares and
whose office its commands need), is in [PLUGINS.md](PLUGINS.md). A tiny
plugin, `plugins/hello.lua`:

```lua
return {
  id = "hello",          -- optional: defaults to the file name ("hello")
  name = "Hello",        -- optional: shown when it fails
  permissions = { "game.pace" },  -- what its commands may need (PLUGINS.md)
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
  from a save. The one exception is a plugin stopped for its budget three
  times in a row, whose hooks and handlers are turned off, and that is saved.
- **No state of its own.** A plugin must keep nothing between calls in Lua
  globals, upvalues or tables: they are not saved, so a loaded game would
  behave differently from one played on. Decide every hook from what the
  world says now (`game.date()`, `game.stat(...)`, `game.is_unlocked(...)`)
  and keep anything to remember in the world, changed through
  `game.command`. Constants and lookup tables set up while loading are fine.
  The same holds for rulesets and scenarios (see [SAVES.md](SAVES.md)).
- **Panels and tools run in a Lua state of their own** (issue #513): when
  a plugin has `panels` or `tools`, its file is read twice, once for its
  hooks and handlers and once for its panels and tools (`on_load` and
  `on_unload` run in both). Panel draws, buttons and tool callbacks run
  only on the machine of the player who uses them, so whatever they leave
  in a global never reaches the hooks and handlers, which run on every
  machine and must agree. Share nothing between the two except through the
  world.

Code: `Assets/OpenSquare/Scripting/Plugin.cs`.

## Trusted C# plugins

For heavy new systems (a new DOTS system, a traffic model) a package can
carry C# assemblies (issue #368). They are **not sandboxed**: the code can
do anything the player's account can. So the game loads them only with
both of these, and never quietly:

1. **A signature by a key the player trusts** (see "Signing"). Unsigned
   packages, packages signed by a key nobody here has trusted and packages
   whose signature is broken never run C#, whatever else.
2. **The player's explicit permission for exactly that code.** On the
   Content page a C# package's item says **C# allowed**, **C# needs your
   permission** or **C# blocked**, with the reasons, the code's hash and its
   assemblies. "Allow its C# code..." first shows what not sandboxed means
   and who signed it; only "Allow and load it" grants it. The permission is
   bound to the package id, the SHA-256 of its assemblies (each one's path,
   length and bytes, in manifest order: `TrustedCode.Hash`) and the signing
   key's fingerprint, so an update or the same code signed by another key
   asks again. "Revoke C# permission" takes it back. Permissions live in
   `<persistent data>/trusted-plugins.toml` (`TrustedCodeConsents`), outside
   the content folder, so no package can bring one; entries that do not
   parse are dropped. A change takes effect when the next game starts.

The package lists its assemblies; listing any makes it a C# package
whatever `kind` says, so the mod manager always marks it:

```toml
id = "someone.heavy-traffic"
version = "1.0.0"
api = "1"
assemblies = ["bin/HeavyTraffic.dll"]   # .dll paths inside the package, loaded in this order
```

The assembly references the game's (`OpenSquare.Scripting.dll` and
whatever else it uses, from the game's `Managed` folder) and has public
classes implementing `ITrustedPlugin` with a public parameterless
constructor:

```csharp
public sealed class HeavyTraffic : ITrustedPlugin
{
    public void OnLoad(TrustedPluginContext context)
    {
        context.AddSystem<HeavyTrafficSystem>();   // runs in the simulation tick until unloaded
        context.Log("ready");
    }

    public void OnUnload() { }
}
```

- **Lifecycle.** After the Lua plugins, `GameContent.StartGame` calls
  `TrustedPlugins.Load`: for each package in load order it checks the code
  (`TrustedCode.Check`), loads exactly the bytes it hashed
  (`Assembly.Load(byte[])`, never a second read of the file), creates every
  plugin class in order of full type name and calls `OnLoad`. When the
  game's packages are replaced, `OnUnload` runs, last loaded first, and the
  systems added with `context.AddSystem` are removed and destroyed. .NET
  cannot unload an assembly from the running game: the same bytes are
  loaded once per run, and a changed plugin needs the game restarted.
- **The context** (`TrustedPluginContext`): the package (to read its own
  files), the simulation `World`, `Log`, `Issue(command)` (queued for the
  next tick for the game's host, like a Lua plugin's commands, so the host's
  offices decide whether it applies) and `AddSystem`. Unity does not scan
  late-loaded assemblies for systems, so add them this way. Events: see
  "Plugin events"; Lua queries can be added with `ScriptQueries.Register`
  (and commands with `ScriptCommands.Register`) under the package's id as
  prefix; the game's own cannot be replaced, and what a plugin added while
  it loaded is removed when it unloads (#587). A project to start from:
  `Tools/modding/csharp-plugin-template`.
- **Same rules as the game's own code.** Deterministic (no wall clock, no
  unseeded randomness, no iteration order of hash sets deciding results),
  state that matters kept in the world and saved, the world changed through
  commands. `OnLoad` and `OnUnload` also run when a save is opened or left,
  so they must not issue commands. A save records its packages
  (`ModSetRecord`), not whether their code ran: opening a save whose C#
  package is not allowed runs it without that code, and the Content page
  says why.
- **Errors never stop the game.** A package whose code may not load, an
  assembly that fails to load, a plugin whose `OnLoad` throws: each is left
  out, logged, kept in `TrustedPlugins.Errors` and shown on the Content page
  under "Errors of the last game".
- **Builds.** Loading assemblies needs the Mono scripting backend, which
  player builds use; an IL2CPP build refuses C# plugins and says so.
- **For authors**: sign the package with your own key (`ossign`, see
  "Signing"), trust that key on the Content page, allow the code. Every
  rebuild changes the hash, so re-sign and allow it again.
- In multiplayer every player must run the same C# plugins as the host
  (same code hash, run on both sides or neither; [MULTIPLAYER.md](MULTIPLAYER.md)).
- Still to do: removing the Lua queries a plugin registered when it
  unloads, and an author template project.

Code: `Assets/OpenSquare/Core/Modding/TrustedCode.cs` (the gate and the
permissions, plain .NET), `Assets/OpenSquare/Scripting/TrustedPlugins.cs`
(loading), `Assets/OpenSquare/UI/Menu/TrustedPluginPanel.cs` (the
Content page).

## Plugin events

Beyond the calendar hooks, a plugin can react to what happens in the city
(issue #364): a building finished, an election, a disaster. Handlers go in
the plugin's table, under `on` by event name, and `on_event` hears every
event:

```lua
return {
  permissions = { "game.pace" },   -- the command below needs it (PLUGINS.md)
  on = {
    building_finished = function(e)
      if e.homes >= 50 then game.log("a big block at " .. e.x .. ", " .. e.z) end
    end,
    disaster_impact = function(e)
      if e.kind == "earthquake" and e.severity > 0.7 then
        game.command("set_calendar_pace", { pace = "day" })
      end
    end,
  },
  on_event = function(e) game.log(e.name) end,   -- every event
}
```

A handler gets one table: `name`, `date` (`{ year, month, day, hour,
minute }`) and the event's fields. An unknown name under `on` is a load
error, so a typo is caught. The events, and their fields:

| Event | Fields |
| --- | --- |
| `disaster_scheduled`, `disaster_warned`, `disaster_impact`, `disaster_aftermath` | `id`, `kind` (`earthquake`, `tornado`...), `severity` (0 to 1), `origin` (`natural`, `by_hand`, `chained`, `scripted`), `cause` (the disaster that brought it on, or 0), `x`, `z`, `radius` (metres) |
| `disaster_toll` | as above, plus what was just added: `damaged`, `destroyed`, `deaths`, `injured`, `evacuated`, `cost` (cents) |
| `disaster_over` | as above, with the whole toll |
| `building_finished` | `id` (the building's persistent id), `zone` (zone id, empty for none), `floors`, `homes`, `jobs`, `x`, `z` |
| `election_held` | `day`, `electors`, `turnout`, `mayor_party` (id), `mayor_party_name`, `player_won` |
| `proposal_enacted`, `proposal_settled` | `id`, `kind`, `cost` (cents), `stage` (`rejected`, `withdrawn`...), `sponsor_party`; `x`, `z` when it has a place |
| `news` | `id`, `kind` (`election`, `scandal`, `protest`...), `headline` (the English template, `{0}` unfilled), `args` and `arg1`, `arg2`... (its values: strings, numbers, booleans), `party`, `sentiment` (-10 000 to 10 000), `importance` (0 to 3); `x`, `z`, `radius` when local |
| `notification` | `area`, `importance` (`info`, `notable`, `warning`, `critical`), `source`, `message` (the title's English template, `{0}` unfilled; empty when it was posted as plain text), `args` and `arg1`, `arg2`... (its values); `x`, `z` when it has a place. No title or body: they are in the player's language (#513) |
| `economy_month` | `year`, `month` (the month just closed), `firms`, `employed`, `in_commuters`, `vacancies`, `seekers`, `imports` and `balance` (cents) |

- **When.** Systems publish to the bus (`PluginEvents`, in
  `Core/Modding/PluginEvents.cs`) while a simulation tick runs; at the end
  of that tick, before the clock moves on, every event is handed out in the
  order it happened, each to every listening plugin in load order (named
  handler first, then `on_event`) by `PluginEventSystem`. A handler may call
  `game.command`; the command applies at the start of the next tick, like a
  calendar hook's.
- **Deterministic.** The bus only takes events while a tick runs
  (`PluginEventBeginSystem` opens it first thing in the tick), so nothing
  done in a menu, while loading or between ticks reaches a plugin, and no
  event outlives its tick, so there is nothing to save. Every field except
  the display texts is counted from saved simulation state, and events come
  in a fixed order (finished buildings by persistent id), so a city played
  on and the same city loaded from a save, or replayed from its command log,
  hear the same events. **No display text**: a story's text and a
  notification's title and body are in the player's language, so a plugin
  that branched on them would act differently for players in other
  languages; events carry instead the English template (`news.headline`,
  `notification.message`) and its values (`arg1`...), the same everywhere
  (#513). The timeline keeps each entry's message id and values, saved with
  it (`Notification.MessageId`); code that posts from the simulation should
  post its title as a `LocalText` (`NotificationFeed.Post(..., new
  LocalText("Template {0}", value), ...)`), which is shown translated as
  `Translations.T` would show it. Titles still posted as plain text have an
  empty `message`. The rule about keeping
  no state of your own (above) holds for handlers too; `math.random` gives
  the same numbers to every call within one tick.
- **Bounded.** A tick hands out at most 512 events (`PluginEvents.MaxPerTick`);
  the rest are dropped. Each handler call has the usual instruction budget,
  and all of a plugin's handlers and hooks share its allowance per tick;
  handlers stopped three times in a row are turned off (see "Budgets" and
  "Allowances" above).
  The bus stays closed, costing nothing, while no plugin has a handler.
- **Errors** are treated as a calendar hook's: logged, posted to the
  timeline once per message, and the plugin keeps its handlers. The
  plugins' own failure notices are not published as events.
- **C# plugins** (trusted ones, issue #368) hear the same events by
  subscribing to `PluginEventDelivery.Heard` in `OnLoad` (and unsubscribing
  in `OnUnload`); they too change the world only through commands.
- **Adding an event**: add its name to `PluginEvents.Names`, publish it with
  `PluginEvents.Publish(name)?.Set(...)` from simulation code that runs in
  the tick, in a fixed order, from saved state only, and list it here.

Code: `Assets/OpenSquare/Core/Modding/PluginEvents.cs`,
`PluginEventSources.cs`, `Assets/OpenSquare/Scripting/PluginEventHooks.cs`.

## Plugin panels

A plugin can add panels to the city's HUD (issue #367) by listing them under
`panels` in its table. Each panel gets a button in the toolbar's **Plugins**
group (one button with a submenu, the package pictogram, the title as its
tooltip) and opens over the city at the top right, beside the tools; one
plugin panel is open at a time. A panel is described, not built: its `draw`
function returns the panel's lines as data, and the game draws them with its
own look (`Common.uss`), so every plugin panel looks like the game's.

```lua
return {
  id = "pace",
  permissions = { "game.pace" },   -- the button's command needs it (PLUGINS.md)
  panels = {
    {
      id = "pace",                 -- lower-case letters, digits, - and _; unique in the plugin
      title = "Calendar pace",     -- English, translated when shown; also the button's tooltip
      icon = "gauge",              -- optional: a Lucide icon the game ships, for the header
      refresh = 1,                 -- optional: seconds between draws while open (0.25 to 60, default 1)
      draw = function()
        local d = game.date()
        return {
          { type = "heading", text = "Today" },
          { type = "text", text = "Day {0} of month {1}", args = { d.day, d.month } },
          { type = "value", label = "Population", value = game.stat("population"), format = "integer" },
          { type = "bar", label = "Of the goal", value = game.stat("population") / 10000, tone = "good" },
          { type = "separator" },
          { type = "button", text = "Play in weeks", icon = "calendar",
            on_click = function() game.command("set_calendar_pace", { pace = "week" }) end },
          "A plain text is a paragraph.",
        }
      end,
    },
  },
}
```

The lines `draw` may return, at most 200 (texts are cut at 1000 characters):

| Line | Fields |
| --- | --- |
| a string | A paragraph |
| `heading` | `text`, `args`, `icon` |
| `text` | `text`, `args`, `icon`, `dim = true` for a note in grey |
| `value` | `label`, `args`, `value`, `format`, `tone`, `icon`: a label with a number on the right |
| `bar` | `label`, `args`, `value` (0 to 1, clamped), `tone`, `icon`: a label, the share and a bar |
| `button` | `text`, `args`, `icon`, `enabled` (default true), `on_click` (a function, required) |
| `separator` | A thin line |

- **Formats** of a value: `number` (default, up to two decimals), `integer`,
  `money` (in the currency's units), `percent` (0.25 is 25%), `length`
  (metres), `area` (square metres), `speed` (km/h), `temperature` (°C), each
  written in the player's units and the language's number style, and `text`
  (`value` is then a string shown as given). **Tones** colour a value or
  a bar: `good`, `warning`, `bad`.
- **Text is English and goes through the translations.** `text`, `label` and
  `title` are looked up as written in the game's language files and the
  package's own `languages/*.po` (see "Translations" above and
  [TRANSLATING.md](TRANSLATING.md)), so write a fixed format string and put
  what changes in `args` (`"Day {0}"` with `args = { d.day }`), never glue
  numbers into the text: `"Day " .. d.day` is a new key every day and can
  never be translated. Numbers in `args` are written in the language's style.
- **Drawing reads, never changes.** `draw` runs on the main thread in the
  plugin's sandbox, with everything rulesets have (`game.stat`, `game.date`,
  the plugin API's queries), every `refresh` seconds while the panel is open,
  and the panel is rebuilt only when what it shows changed. A panel may be
  drawn any number of times or never (closed, another player's machine, a
  replay), so `draw` may not call `game.command` (the draw fails and says
  so), and it must keep nothing between calls, like every hook.
- **A button is the player's action.** `on_click` runs in the plugin's
  sandbox when the button is pressed; the commands it issues with
  `game.command` are queued with the player's own commands
  (`CommandQueue.Enqueue`), so they are checked against the player's office
  and the plugin's declared permissions, recorded, replayed and saved like a
  click on any other button. An `on_click` that fails issues none of its
  commands. The panel is drawn again right after a click.
- **Errors never stop the game.** A malformed `panels` entry leaves the
  plugin out at load, with the reason in `Plugins.Errors`. A `draw` or
  `on_click` that fails, or lines that are malformed, show the message in the
  panel, are logged once and are listed next to the package on the Content
  page; the panel tries again at its next refresh.

**Inputs** (plugin API level 2, #587): three more kinds of line keep a value
the player sets. The game keeps it, in the plugin's UI state on this
machine only (never saved, never seen by its hooks), by the line's `id`:

```lua
{ type = "toggle", id = "only_mine", label = "Only my districts", value = false },
{ type = "slider", id = "radius", label = "Radius", min = 50, max = 2000, step = 50, value = 500 },
{ type = "input", id = "name", label = "Name", value = "", max_length = 40,
  on_change = function(value, inputs) end },   -- optional; may not issue commands
```

`value` is where it starts; a slider's value is kept inside `min`..`max`
and on its `step`, an input's text is cut to `max_length` (at most 200) and
loses control characters. `draw(inputs)` and a button's
`on_click(inputs)` get the panel's inputs as a table, id to value, so a
button acts on what the player chose: commands still come only from a
button, as the player's own action. Input ids are unique within a panel.

Not done yet: charts, panels outside the city (main menu), placing a panel
elsewhere than the top right, and a keyboard key per panel.

Code: `Scripting/PluginPanelContent.cs` (reading panels and lines,
Unity-free, tested in .NET by `PluginPanelContentTests`),
`Scripting/PluginPanels.cs` (`Plugin.Panels`, `DrawPanel`,
`ClickPanelItem`; `PluginPanelTests`), `UI/Hud/PluginPanelsHud.cs` (the
toolbar buttons and the panels).

## Plugin tools

A plugin can add tools to the toolbar (issue #366) by listing them under
`tools` in its table. The game handles the pointer, the preview and
cancelling; the plugin only hears what the player did on the map: a click,
a dragged line or a dragged rectangle.

```lua
return {
  id = "survey",
  tools = {
    {
      id = "spot",                  -- a-z, 0-9, _ and -, starting with a letter; unique in the plugin
      name = "Survey a spot",       -- toolbar tooltip, English, translated (default: the id)
      hint = "Click a spot to survey it. Right click to stop.",  -- shown while on (optional)
      icon = "map-pin",             -- a Lucide icon the game ships (optional; unknown names show a package)
      shape = "point",              -- point (default), line or area
      radius = 50,                  -- ring drawn around the pointer, metres (optional, 0 to 5000)
      group = "Plugins",            -- toolbar group (optional; "Roads", "Planning"... put it beside the game's)
      permission = "planning.zone", -- greyed for players whose office lacks it (optional)
      feature = "tool.survey",      -- a feature a scenario can lock it with (optional)
      on_click = function(at, keys)
        game.command("post_notification", { title = "Surveyed", body = "Ground at " .. at.y .. " m" })
      end,
      on_hover = function(at)       -- optional: the hint line while the pointer is over the map
        return "Ground at " .. math.floor(at.y) .. " m"
      end,
    },
    {
      id = "measure", shape = "line",
      on_line = function(from, to, keys) game.log(math.sqrt((to.x - from.x)^2 + (to.z - from.z)^2)) end,
    },
    {
      id = "mark", shape = "area",
      on_area = function(area, keys) game.log(area.min_x .. ".." .. area.max_x) end,
    },
  },
}
```

- **Shapes and callbacks.** A `point` tool calls `on_click(at, keys)` on
  every left click on the map. A `line` tool calls `on_line(from, to, keys)`
  when the button is released after a drag; an `area` tool calls
  `on_area(area, keys)`, where `area` is the rectangle dragged out, square
  to the map: `min_x`, `min_z`, `max_x`, `max_z`, and the two corners as
  `from` and `to`. Points are `{ x, y, z }` in metres (`y` is the ground's
  height), `keys` is `{ shift, ctrl, alt }`. A tool must have the callback of
  its shape and no other's. While a line or area is dragged the game draws
  it; right click or Escape drops the drag, and again turns the tool off. A
  drag released over a panel or off the map is dropped.
- **A tool is the player's action.** Its callbacks run on the main thread
  in the plugin's sandbox, with everything plugins have (`game.query`,
  `game.can`, `game.stat`...), acting for the player at the keyboard
  (`LuaSandbox.ActFor`): the commands it issues are queued as that player's
  (`CommandQueue.Enqueue`), so they need the plugin's declared permissions
  and the player's office, and are recorded, replayed and saved like a
  click with any game tool. A callback that fails issues none of its
  commands. `math.random` is seeded by the tick, as everywhere.
- **`on_hover` reads, never changes.** It is asked again only when the
  pointer has moved a metre, at most ten times a second, and may run any
  number of times or never, so it may not call `game.command` (it fails and
  says so). What it returns (a string, or nil for the tool's own hint) is
  the hint line.
- **On the toolbar.** Every tool gets a button in its `group`; the plugins'
  group is the **Plugins** menu, shared with plugin panels. The button's id
  is `plugin.<package>/<plugin>/<tool>`, which is also what a tutorial lights
  up (`HudRegistry.Highlight`). `permission` only greys the button (through
  `ToolPermissions.Register`); the commands are checked anyway when they
  apply. `feature` locks it like a game tool while a scenario keeps the
  feature locked.
- **No state of its own.** Like every hook, a tool keeps nothing between
  calls: a line or area tool gets both ends at once for that reason.
- **Errors never stop the game.** A malformed `tools` entry (a bad id, a
  repeated id, an unknown shape, a missing or wrong callback, more than 16
  tools) leaves the plugin out at load, with the reason in `Plugins.Errors`.
  A callback that fails shows the message as the tool's hint, is logged and
  posted to the timeline once per message and listed next to its package on
  the Content page; the tool stays, and a failing `on_hover` is not asked
  again until the tool is turned on again.

Not done yet: keyboard shortcuts for plugin tools, previews the plugin
draws itself (a footprint, a route), snapping to roads or the grid, tools
that pick an object (a building, a road) rather than a point, and options
in the tool's submenu (brush sizes, choices; a panel can stand in for now).

Code: `Core/Modding/PluginToolRules.cs` (ids, shapes, limits; tested in .NET
by `PluginToolRulesTests`), `Scripting/PluginTool.cs` (`Plugin.Tools`,
reading and calling a tool; `PluginToolTests`),
`Presentation/Tools/ScriptedTool.cs` (the pointer and the preview),
`UI/Hud/PluginToolsHud.cs` (the toolbar buttons and the hints).

## Goods, industries and fiscal profiles

A package lists economy content under `economy`; each file returns
`{ goods = {...}, industries = {...} }` and adds to what earlier packages
defined. Fiscal profiles (fees, transfers, grants, bank terms, minimum wage
and starting money for a ruleset) go under `fiscal`. The base game's
`core.economy/economy/goods.lua` and `fiscal.lua` document every field; see
[ECONOMY.md](ECONOMY.md).
