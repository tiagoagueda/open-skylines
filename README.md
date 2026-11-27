# OpenSkylines

An open-source city builder made with Unity: draw roads, zone land, and watch a
city grow with traffic, an economy and public services.

> **Status:** pre-alpha, week 1. There is a camera over an empty 4 km map and a
> running simulation clock. Roads come next.
>
> "OpenSkylines" is a working title and will change before any public release.
> This is an original game in the city-builder genre; it does not reuse the
> name, art, UI or content of any existing game.

## Stack

| Part | Choice |
| --- | --- |
| Engine | Unity 6 LTS, Universal Render Pipeline |
| Simulation | DOTS: Entities, Jobs, Burst, Collections, Mathematics |
| Presentation | GameObjects for camera, input, tools, UI (UI Toolkit), audio |
| Input | Input System package |
| Tests | Unity Test Framework (edit mode and play mode) |
| CI | Forgejo Actions on our own server, using GameCI's Unity images |
| Platforms | Windows, Linux and macOS desktop |

## Getting started

1. Install [Git LFS](https://git-lfs.com) and run `git lfs install` once.
2. Clone: `git clone https://source.tiagoagueda.com/tiagoagueda/open-skylines.git`
3. Open the folder with **Unity 6 LTS** from Unity Hub. The exact editor version
   is in `ProjectSettings/ProjectVersion.txt`.
4. Open `Assets/Scenes/Sandbox.unity` and press Play.

Controls: WASD or arrows to pan (Shift for faster), Q/E or right-drag to rotate,
scroll wheel or +/- to zoom, middle-drag to grab and pan, F3 toggles the debug
overlay. Edge scrolling works in builds (and in the editor if you enable it on
the camera).

Bringing up a fresh clone for the very first time (before the editor has
generated its settings) is described in [docs/FIRST_OPEN.md](docs/FIRST_OPEN.md).

## Layout

```
Assets/OpenSkylines/
  Core/          plain data and ECS components; part of the save format
  Simulation/    ECS systems on a fixed tick
  Commands/      player actions, applied at tick boundaries
  Presentation/  camera, input, UI, overlays; reads simulation, never writes it
  Editor/        editor tooling
  Tests/         edit-mode tests
```

Each folder is its own assembly, and references only point down the list. See
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Contributing

Contributions are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first,
especially the rules on third-party code and assets.

## Support the project

If you like OpenSkylines but can't contribute code, art or testing, you can
help with a donation. The project accepts Bitcoin at:

```text
bc1qey658w906vzystkg4946dfngz9azkq4stc84fr
```

![QR code for bitcoin:bc1qey658w906vzystkg4946dfngz9azkq4stc84fr](docs/images/donate-bitcoin.svg)

Scan the code with a wallet, or copy the address. Before sending, check that
the address your wallet shows matches the one above character for character.
The same address and code are in the game, on the Credits page.

## License

Code: [MIT](LICENSE). Art and audio may carry their own licenses, listed next to
the files that use them.
