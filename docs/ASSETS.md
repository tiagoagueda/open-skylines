# Asset editor and community assets

The asset editor is the separate, lightweight tool for making community
assets (roadmap decision: "The asset editor is a separate, lightweight tool,
not part of the game"). It imports a glTF model, checks it is true to scale,
describes it for the game, previews it, and packs it as a `.osmod` package
(see [MODDING.md](MODDING.md)).

## Where it lives, and why

**Same Unity project, own scene, own player build.**

| Piece | Where |
| --- | --- |
| Rules shared with the game | `Assets/OpenSkylines/Core/Assets` (asset schema, glTF measuring, checks, package folders) and `Core/Modding` (`ModManifestDraft`, `TomlWriter`) |
| The editor program | `Assets/OpenSkylines/AssetEditor` (own assembly, `OpenSkylines.AssetEditor`) |
| Its scene | `Assets/Scenes/AssetEditor.unity`, not in the game's build list |
| Its build | `OpenSkylines.Editor.AssetEditorBuild.BuildWindows64` → `Build/AssetEditorWindows64/OpenSkylinesAssetEditor.exe` |

Why not a second Unity project: the editor must read and write exactly what
the game reads. In the same project it compiles against the game's own
`Core` code (manifest, version ranges, asset schema, checks), so the two can
never disagree, and one test run covers both. A second project would need
that code moved into a package first, and a second Unity import on every
machine.

What makes it light: its build contains only its own scene, starts no ECS
world (`UNITY_DISABLE_AUTOMATIC_SYSTEM_BOOTSTRAP` for that build only), and
none of the city's bootstraps install themselves in its scene. It reuses the
game's UI pieces (Lucide pictograms, `Common.uss`, tooltips, translations)
and adds `AssetEditor/Resources/OpenSkylinesAssetEditor/AssetEditor.uss` for
its layout. The build runs under the product name "OpenSkylines Asset
Editor", so its settings stay apart from the game's.

Build it from the menu **OpenSkylines > Asset Editor > Build Windows
Player**, or:

```
Unity.exe -batchmode -quit -projectPath . -buildTarget Win64 -executeMethod OpenSkylines.Editor.AssetEditorBuild.BuildWindows64
```

To try it in the Unity editor, use **OpenSkylines > Asset Editor > Open
Scene** and press Play.

## Using it

1. **New package** (package-plus icon): an id such as `yourname.lisbon-houses`
   and a name. It becomes a folder in `Documents/OpenSkylines Assets`.
   **Open** (folder icon) takes any package folder.
2. **Import** (file-up icon) a `.glb` or `.gltf`. A `.gltf` brings its
   `.bin` and textures along; they must sit next to it. Each model becomes one
   asset of the package.
3. **Check the size.** The editor measures the model and shows width, depth
   and height in metres on the model, next to a 1.75 m person and a metre
   grid. If the model was made in the wrong units (centimetres, millimetres,
   inches, feet), pick the units: the size is converted, never scaled. The game
   is 1:1.
4. **Describe it** with the pictograms on the right: building type, the zones
   it may grow in, storeys, capacity (households, jobs, visitors or places),
   basement levels, depth below ground, and the underground footprint.
5. **Look underground** (layers icon): the footprint is drawn at ground level,
   at every basement floor and at the bottom.
6. **Pack** (package icon): saves, checks, and writes
   `<id>-<version>.osmod` to `Documents/OpenSkylines Assets/Packed`. The
   play icon then copies it into the game's Mods folder.

The checks list at the bottom updates as you type. Errors (red) block
packing; warnings (amber) are worth a look; notes (blue) are information.

## Package layout

A package folder is a package as the game reads it during development, and
the `.osmod` is that folder zipped:

```
manifest.toml
assets/<asset id>/asset.toml
assets/<asset id>/model.glb          (or name.gltf, its .bin and textures)
```

The game reads every `assets/*/asset.toml` with
`AssetDefinition.ReadAll(package)`. An asset's full id is
`<package id>/<asset id>`.

## asset.toml

Lengths are metres, in the model's own axes: glTF has +Y up and the front
facing +Z; width runs along X and depth along Z. Values are rounded to the
centimetre.

```toml
id = "pombaline-corner"
name = "Pombaline corner building"
type = "residential"
zones = ["residential", "mixed"]
model = "model.glb"
model_units = "m"
width_m = 12.0
depth_m = 18.0
height_m = 21.5
storeys = 5

[capacity]
households = 10
jobs = 4
visitors = 0

[underground]
basement_levels = 1
depth_m = 5.0
footprint = [[-6.0, -9.0], [6.0, -9.0], [6.0, 9.0], [-6.0, 9.0]]
```

| Key | Meaning |
| --- | --- |
| `type` | `residential`, `commercial`, `office`, `industrial`, `agricultural`, `service`, `transport`, `utility`, `landmark`, `prop` (street furniture and trees) or `vehicle`. The first five grow on zoned land and need `zones` |
| `zones` | Land-use groups it fits: `residential`, `commercial`, `industrial`, `mixed`, `agricultural`, `natural`, `protected` (the ruleset groups; a test keeps them in step) |
| `model_units` | `m`, `cm`, `mm`, `in` or `ft`: what the file was made in. Converted to metres once, at load |
| `width_m`, `depth_m`, `height_m` | Measured from the model; height is above ground |
| `capacity` | Households, jobs, and visitors or places at once (shoppers, pupils, beds) |
| `basement_levels` | Levels below ground (default 1). Every building takes at least its foundations |
| `depth_m` | How deep it goes, foundations included (default: 3.5 m a level plus 1.5 m) |
| `footprint` | Outline of what is underground, `[x, z]` corners, for clash checks with tunnels, pipes and cables ([UNDERGROUND.md](design/UNDERGROUND.md)). Defaults to the building's rectangle |

### Vehicles

A `vehicle` has a `[vehicle]` table instead of `[capacity]` and
`[underground]`. Its length runs along Z with the front facing +Z; it stands
with its wheels on y = 0 (rail vehicles on the rail head, ships at the
waterline with the hull below it, aircraft on their landing gear).

```toml
type = "vehicle"
# ...size keys as above...

[vehicle]
mode = "road"          # road, rail, water or air
max_speed_kmh = 80.0   # top speed in service
passengers = 90        # seated and standing, not counting the driver or crew
cargo_t = 0.0          # payload in tonnes
```

Vehicles skip the storey and underground checks; the `vehicle` check needs a
top speed between 1 and 1 200 km/h and no negative passengers or cargo. The
asset editor does not edit these fields yet: write them in `asset.toml`.

### Car parks, depots and stops

Car parks, bus depots and bus stops add a `[transport]` table with what they
hold; any type may carry it (a stop is usually a `prop`, a car park or depot a
`transport` building). Keys left out are 0.

```toml
[transport]
parking_spaces = 152   # bays for cars, all levels together
parking_levels = 2     # levels the bays are on: decks above ground and basements (default 1 with spaces)
bus_bays = 0           # buses a depot holds overnight
stop_bays = 0          # buses that can stop at a stop at once
```

The `transport` check warns when a car park gives a car less than 20 m² of
floor (a 2.5 x 5 m bay and its share of the aisle) or a depot gives a bus less
than 45 m². What the game does with them is in
[design/TRAFFIC.md](design/TRAFFIC.md) ("Parking" and "Buses").

## Checks

`AssetChecks.Run` is the one list of rules; the editor shows it and refuses
to pack with errors, and the game can run it when loading packages.

| Code | Error when | Warning when |
| --- | --- | --- |
| `units` | The model is over 1 200 m or under 2 m (0.3 m for a prop): the editor names the units that would make it real | |
| `size` | The declared size differs from the measured one by more than 5 cm (or 1 %) | |
| `ground` | The whole model is below ground | It floats more than 25 cm above ground (a note when it reaches below ground, like a modelled basement) |
| `origin` | | The origin is not in the middle of the footprint |
| `storeys` | Fewer than 1 | Under 2.4 m a storey, or over 9 m for ordinary buildings (props are not judged) |
| `capacity` | Negative | Homes under 20 m², jobs under 5 m², or a growable building with nobody in it |
| `zones` | A growable type with no zone, or an unknown zone | |
| `underground` | Under 1 m deep (0.3 m for a prop's footing or roots), too shallow for its basement levels, or shallower than the model reaches below ground | |
| `footprint` | Fewer than 3 corners, or no area (under 1 m², or 0.05 m² for props and utilities such as poles) | Covers under half the building (not judged for props and utilities, which spread wider than their footing), or reaches over 20 m beyond it |
| `extension` | The model needs a glTF extension the game cannot load (Draco, Basis, meshopt compression) | |
| `files` | A `.gltf` refers to a file that is not next to it | |
| `triangles` | | Over 500 000 triangles |
| `transport` | Negative spaces, levels or bays, or parking spaces on no level | Under 20 m² of floor a parking space, or under 45 m² a bus bay |
| `vehicle` | A vehicle with no mode (an unreadable file), a top speed outside 1 to 1 200 km/h, or negative passengers or cargo | |
| `manifest` | The manifest would not load (id, version, ranges), uses the `core.` prefix, conflicts with itself or lists a package twice | |

## The base game's starter assets

`core.europe-starter` (in `Assets/StreamingAssets/Packages`) is the base
game's first set of models: 40 assets in styles from across Europe, not one
city. Homes (Mediterranean townhouse and apartment block, Central European
detached house and perimeter block, Nordic wooden house and apartments,
British terraced houses, Dutch canal house, post-war slab block), shops and
work (high-street shops, supermarket, office block, light industrial unit),
street furniture (heritage and modern street lights, bench, litter bin,
bollard, bus shelter, bus stop without a shelter, advertising column, pillar
post box, cycle stands, recycling bins), trees (plane, Italian cypress, stone
pine, silver birch, Norway spruce), parking and buses (surface car park of 24
bays, multi-storey car park of 280 on five levels, underground car park of 152
on two basement levels, bus depot for 40 buses) and utilities (400 kV and 132 kV pylons, distribution pole,
compact and fenced substations, water tower, pumping station).

They are made by a script, not by hand, so anyone can change and re-run it:

```
python3 Tools/assets/europe_starter.py          # writes the package folder, .meta files included
python3 Tools/assets/europe_starter.py --list   # also prints each size and triangle count
```

`Tools/assets/lowpoly.py` holds the building blocks (boxes, roofs, cylinders,
beams, rows of windows) and a dependency-free `.glb` writer; Python 3.8 or
later is all it needs. Sizes in each `asset.toml` are measured from the
generated model, and the output is the same byte for byte on every run.
`EuropeStarterPackTests` (plain .NET and Unity) reads the package with
`AssetDefinition.ReadAll`, runs `AssetChecks` on every asset and fails on any
error or warning, checks sizes against real ones, and packs it into an
`.osmod` that must read back. Every building has at least one basement level
(a surface car park is paved ground, not a building); street furniture and
trees declare a footing.

Asset names and descriptions are en-GB. `osi18n extract` adds the name and
description of every asset in the game's own packages to the translation
template, so they are translated like the rest of the game.

## The base game's vehicles

`core.europe-vehicles` holds 33 generic European vehicles, none copying a
real make: hatchback, saloon, estate, taxi, police car, panel van, rigid and
articulated lorries, city, articulated and trolley buses, coach, fire engine,
ambulance, refuse lorry, bicycle and motorcycle; tram, metro car, commuter
train car, high-speed power car and coach, electric locomotive, container,
tank and hopper wagons; ro-pax ferry, container feeder ship and fishing
trawler; narrow-body airliner, regional turboprop, helicopter and hot-air
balloon. Sizes follow typical European dimensions and EU road limits (2.55 m
wide, 4 m high, 16.5 m articulated lorry, 18.75 m bus).

```
python3 Tools/assets/europe_vehicles.py [--list]
```

`EuropeVehiclesPackTests` checks them the same way as the starter assets and
spot-checks real dimensions.

## The manifest and achievements

The editor writes `manifest.toml` through `ModManifestDraft`, and validates
it by reading it back with the game's `ModManifest.Parse`. It sets
`kind = ["assets"]`.

There is no achievements flag in a manifest, by design ([MODDING.md](MODDING.md)):
each achievement declares which kinds of packages it allows. The editor
says so next to the trophy icon: an asset package counts for every
achievement that allows asset mods.

## Code

| File | What |
| --- | --- |
| `Core/Assets/AssetDefinition.cs` | The schema, `Parse`, `ToToml`, `ReadAll(package)` |
| `Core/Assets/GltfInfo.cs` | Size, triangles, files and extensions of a `.glb`/`.gltf` without loading it |
| `Core/Assets/JsonLite.cs` | The JSON reader `GltfInfo` uses |
| `Core/Assets/AssetChecks.cs` | The checks above |
| `Core/Assets/AssetPackageFolder.cs` | Import a model, read and write a package folder, check, pack |
| `Core/Modding/ModManifestDraft.cs`, `TomlWriter.cs` | Writing manifests and TOML the game reads |
| `AssetEditor/AssetEditorApp.cs` | The editor's screens |
| `AssetEditor/AssetPreview.cs` | The 3D view (glTFast) |
| `AssetEditor/FileBrowser.cs` | File and folder picker |
| `Editor/AssetEditorBuild.cs` | Scene and player build |
| `Tests/EditMode/AssetEditorTests.cs` | Schema, measuring, checks and packing |
| `Tests/EditMode/EuropeStarterPackTests.cs` | The base game's starter assets pass every check |
| `Tests/EditMode/EuropeVehiclesPackTests.cs` | The base game's vehicles pass every check |
| `Tools/assets/` | The generators of `core.europe-starter` and `core.europe-vehicles` |

glTF models load through Unity's glTFast package (Apache-2.0). Its URP
shader graphs are added to the always-included shaders for the asset
editor's build only.
