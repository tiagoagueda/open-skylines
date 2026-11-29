<!-- Generated from ../README.md by Tools/ci/github_readme.py; do not edit by hand. -->
> **This is a read-only mirror.** OpenSkylines is developed at [source.tiagoagueda.com/tiagoagueda/open-skylines](https://source.tiagoagueda.com/tiagoagueda/open-skylines). Please open issues, suggestions and pull requests there.

# OpenSkylines

An open-source city builder made with Unity: draw roads, zone land, and watch a
city grow with traffic, an economy and public services.

> **Not affiliated.** OpenSkylines is an independent open-source project. It
> is not affiliated with, endorsed by or sponsored by Colossal Order, Paradox
> Interactive or the Cities: Skylines series, or any other city-building game.
> All trademarks belong to their owners. See [TRADEMARKS.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/TRADEMARKS.md).

> **Status** (29 November 2026): pre-alpha, and nothing has been released yet.
> Work began on 19 November 2026. The game opens on a main menu and starts a
> city on a real or a generated map. First versions of the systems of roadmap
> milestones M1 to M11 are in the code: roads and traffic, zoning and growth,
> utilities, the underground, services, public transport, the economy,
> politics, sea and air, disasters, plugins and multiplayer. Many are rough,
> and several can only be reached from the in-game console. Current work
> makes everything playable from the HUD
> ([#599](https://source.tiagoagueda.com/tiagoagueda/open-skylines/issues/599)),
> then redesigns the HUD
> ([#453](https://source.tiagoagueda.com/tiagoagueda/open-skylines/issues/453)).
> The plan is in [docs/ROADMAP.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/docs/ROADMAP.md).
>
> "OpenSkylines" is a working title and will change before any public release.
> This is an original game in the city-builder genre; it reuses no art, UI or
> content of any existing game.

## Stack

| Part | Choice |
| --- | --- |
| Engine | Unity 6 LTS (6000.3), Universal Render Pipeline |
| Simulation | DOTS: Entities, Jobs, Burst, Collections, Mathematics |
| Presentation | GameObjects for camera, input, tools and audio; the UI is UI Toolkit, built in C# |
| Input | Input System package |
| Content | Packages of assets, rules, scenarios and Lua plugins; community content loads the same way as the game's own ([docs/MODDING.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/docs/MODDING.md)) |
| Translations | gettext PO files, translated on Weblate ([docs/TRANSLATING.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/docs/TRANSLATING.md)) |
| Tests | Unity Test Framework (edit mode), and plain .NET tests of the code that uses no Unity API |
| CI | Forgejo Actions on our own runners: the .NET tests on Linux, the Unity tests and the Windows player on a Windows machine ([docs/CI.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/docs/CI.md)) |
| Platforms | Windows, Linux and macOS desktop; CI builds only the Windows player so far |

## Getting started

1. Install [Git LFS](https://git-lfs.com) and run `git lfs install` once.
2. Clone: `git clone https://source.tiagoagueda.com/tiagoagueda/open-skylines.git`
3. Open the folder with **Unity 6 LTS** from Unity Hub. The exact editor version
   is in `ProjectSettings/ProjectVersion.txt`.
4. Open `Assets/Scenes/Sandbox.unity` and press Play to go straight into a
   city, or `Assets/Scenes/Menu.unity` to start from the main menu.

Controls: WASD or arrows to move (Shift for faster), Q/E to turn, right-drag
to turn and tilt, scroll wheel or -/= to zoom, middle-drag to grab the ground
and drag it, F3 toggles the developer overlay. Moving the mouse to a screen
edge also moves the camera in builds (and in the editor if you enable it on
the camera). Every key and console command is in
[docs/COMMANDS.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/docs/COMMANDS.md).

Bringing up a fresh clone for the very first time (before the editor has
generated its settings) is described in [docs/FIRST_OPEN.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/docs/FIRST_OPEN.md).

## Layout

```
Assets/OpenSkylines/
  Core/          plain data and ECS components; part of the save format
  Simulation/    ECS systems on a fixed tick
  Commands/      player actions, applied at tick boundaries
  Scripting/     packages, Lua rulesets and plugins
  Presentation/  camera, input, tools, rendering, audio; reads simulation, never writes it
  UI/            menu, HUD and panels
  AssetEditor/   the separate asset editor
  Editor/        editor tooling and the build entry points
  Tests/         edit-mode tests
Assets/StreamingAssets/
  Packages/      the game's own content, as packages
  Languages/     the translation template and the language files
DotNet/          the Unity-free code built and tested as plain .NET; the string tools
Tools/           asset generators and CI scripts
docs/            how each system works, the roadmap and the designs
```

Each folder under `Assets/OpenSkylines` is its own assembly, and references
only point up the list. See [docs/ARCHITECTURE.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/docs/ARCHITECTURE.md).

## Contributing

Contributions are welcome. Read [CONTRIBUTING.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/CONTRIBUTING.md) first,
especially the rules on third-party code and assets.

## Support the project

If you like OpenSkylines but can't contribute code, art or testing, you can
help with a donation. The project accepts Bitcoin at:

```text
bc1qey658w906vzystkg4946dfngz9azkq4stc84fr
```

![QR code for bitcoin:bc1qey658w906vzystkg4946dfngz9azkq4stc84fr](https://source.tiagoagueda.com/tiagoagueda/open-skylines/raw/branch/main/docs/images/donate-bitcoin.svg)

Scan the code with a wallet, or copy the address. Before sending, check that
the address your wallet shows matches the one above character for character.
The same address and code are in the game, on the Credits page.

## License

Code: [MIT](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/LICENSE). Third-party code, art, audio and data keep their own
licenses, listed in [Assets/ThirdParty/CREDITS.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/Assets/ThirdParty/CREDITS.md)
and next to the files that use them. Names and trademarks:
[TRADEMARKS.md](https://source.tiagoagueda.com/tiagoagueda/open-skylines/src/branch/main/TRADEMARKS.md).
