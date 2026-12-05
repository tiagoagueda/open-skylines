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
| Rules shared with the game | `Assets/OpenSquare/Core/Assets` (asset schema, glTF measuring, checks, package folders) and `Core/Modding` (`ModManifestDraft`, `TomlWriter`) |
| The editor program | `Assets/OpenSquare/AssetEditor` (own assembly, `OpenSquare.AssetEditor`) |
| Its scene | `Assets/Scenes/AssetEditor.unity`, not in the game's build list |
| Its builds | `OpenSquare.Editor.AssetEditorBuild.BuildWindows64`, `BuildLinux64`, `BuildMacOS` → `Build/AssetEditorWindows64/`, `Build/AssetEditorLinux64/`, `Build/AssetEditorOSX/` (see [Builds](#builds)) |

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
and adds `AssetEditor/Resources/OpenSquareAssetEditor/AssetEditor.uss` for
its layout. The build runs under the product name "OpenSquare Asset
Editor", so its settings stay apart from the game's. It puts the game's
name back and takes its glTF shaders out of Always Included Shaders when it
ends; a build killed before then leaves a note in
`Library/OpenSquare/AssetEditorBuildRestore.json`, and the next build
undoes it first (`AssetEditorBuild.RestoreProjectSettings`, issue #524).

To try it in the Unity editor, use **OpenSquare > Asset Editor > Open
Scene** and press Play.

### Builds

The asset editor builds for Windows, Linux and macOS (issue #369), from the
menu **OpenSquare > Asset Editor > Build Windows / Linux / macOS
Player**, or from the command line:

```
Tools/ci/unity.sh asset-editor linux|windows|macos [output path]     # Linux, macOS
.\Tools\ci\unity.ps1 asset-editor linux|windows|macos [output path]  # Windows

Unity -batchmode -quit -projectPath . -buildTarget Win64 -executeMethod OpenSquare.Editor.AssetEditorBuild.BuildWindows64
Unity -batchmode -quit -projectPath . -buildTarget Linux64 -executeMethod OpenSquare.Editor.AssetEditorBuild.BuildLinux64
Unity -batchmode -quit -projectPath . -buildTarget OSXUniversal -executeMethod OpenSquare.Editor.AssetEditorBuild.BuildMacOS
Unity -batchmode -quit -projectPath . -buildTarget <target> -executeMethod OpenSquare.Editor.AssetEditorBuild.BuildFromCommandLine [-buildOutput <path>]
```

| System | Player | Needs in Unity Hub |
| --- | --- | --- |
| Windows | `Build/AssetEditorWindows64/OpenSquareAssetEditor.exe` | Windows Build Support |
| Linux | `Build/AssetEditorLinux64/OpenSquareAssetEditor.x86_64` | Linux Build Support (Mono) |
| macOS | `Build/AssetEditorOSX/OpenSquareAssetEditor.app` (universal) | Mac Build Support (Mono) |

Every build gets the `Licences` folder next to the executable (next to the
`.app` on macOS), like the game's ([CI.md](CI.md), "What a player build
carries"); in batch mode a build without it exits with code 1. The
Windows-only shortcut-launch fix (issue #1) is applied to the Windows build
only. On macOS the bundle identifier follows the product name, so the
editor's `.app` is not taken for the game's. The rules for cross builds
(Mono from any OS; Burst; unsigned macOS bundles) are in CI.md,
"Cross-platform builds".

What differs at run time is in `Core/Assets/AssetEditorPlatform.cs`, tested
in plain .NET by `AssetEditorPlatformTests`:

- **Documents**: Windows uses the shell's Documents folder (also when it is
  redirected, e.g. to OneDrive), macOS `~/Documents`, Linux
  `XDG_DOCUMENTS_DIR` (from the environment or `~/.config/user-dirs.dirs`,
  so a German desktop gets `~/Dokumente`), else `~/Documents`. .NET's own
  "My Documents" is the home folder itself on Linux, which would have put
  `OpenSquare Assets` straight into `~`.
- **The file browser** climbs to `C:\` on Windows and to `/` on Linux and
  macOS (where a backslash is part of a name, not a separator). Above that
  it lists the drives on Windows; on Linux and macOS `/`, the home folder and
  the mounted disks one would look in (`/media`, `/run/media`, `/mnt`;
  `/Volumes`), not every mount point (`/proc`, `/sys`, snaps). Its home
  button opens Documents, or the home folder when there is none.
- **The game's Mods folder**, for the install button, is found next to the
  editor's own data folder on all three (`%USERPROFILE%\AppData\LocalLow`,
  `~/.config/unity3d`, `~/Library/Application Support`, then
  `OpenSquare/OpenSquare`).

CI: the active workflows build only the Windows game. The asset editor's
players are in two inert templates, to copy into `.forgejo/workflows/` once
a runner exists: `.forgejo/workflow-templates/asset-editor-native.yml`
(each player built on its own system, on host-mode runners labelled
`unity-linux` and `unity-macos`, with a 40-second start-up smoke test) and the
`asset-editor` job of `unity-gameci.yml` (all three in GameCI's Docker
images). See CI.md, "Asset editor players".

Not verified yet, for want of a Linux and a Mac with Unity: that the Linux
and macOS players build and start (the Burst cross-compilation note in CI.md
applies), and the asset editor on a real Linux and macOS desktop (text input,
the glTF preview, packing). Check those on the first runner or machine.

## Using it

1. **New package** (package-plus icon): an id such as `yourname.lisbon-houses`
   and a name. It becomes a folder in `Documents/OpenSquare Assets`.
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
   - **Landmarks** (any asset that is not a vehicle): unique (not for
     buildings that grow on zoned land), its own real name, and where it
     stands in the real world. Type or paste the latitude and longitude as
     maps copy them (`38.7272065, -9.1890835`, `38.7272065 -9.1890835` or
     `38.7272065° N, 9.1890835° W`, rounded to 7 decimals); empty removes
     the `[location]`. Heading, elevation and the OpenStreetMap reference
     (`node/…`, `way/…`, `relation/…`, or a pasted openstreetmap.org link)
     open once there is a location; moving the point keeps them. Text that
     is not read puts the field back and says so.
   - **Vehicles** show the `[vehicle]` tables instead of storeys, capacity
     and underground: mode, role (or "guessed"), top speed, seats and
     standing (the passengers are their sum), wheelchair spaces, crew,
     doors, boarding time, step-free, payload, cargo volume and kind,
     loading time, units that run together; for rail, the gauges, cabs,
     electrification systems (`25kV 50Hz, 1.5kV DC`), line kind and train
     make-up; then performance, energy (a second source and powertrain for
     hybrids), emissions and costs. Making an asset a vehicle fills these
     with the typicals for its role (`VehicleSpec.Defaults`) and drops its
     zones, location and landmark table, which vehicles cannot have. While
     every figure is still the typical one, changing the mode, role, top
     speed, payload or length moves them to the new typicals; once you type
     one, they stay (the restore button takes the typicals again).
   - **Dependencies and conflicts** of the package, on the left: one row each,
     package id and version range (`^2.1`, `>=1.0, <2.0`, `*`), with a note
     under a row the game would refuse (not an id, the package itself, not
     a range). An empty row is not written.

   The rules for these edits live in `Core/Assets/AssetEditing.cs`, tested
   in `AssetEditorTests`.
5. **Look underground** (layers icon): the footprint is drawn at ground level,
   at every basement floor and at the bottom.
6. **Pack** (package icon): saves, checks, and writes
   `<id>-<version>.osmod` to `Documents/OpenSquare Assets/Packed`. The
   play icon then copies it into the game's content folder (`Mods` on
   disk); switch it on in the main menu's Content page. Packing also
   renders the asset in the preview, alone and from its front corner, to
   `thumbnail.png` (640×360) and names it as the package's `thumbnail`,
   the picture the Content page shows. To use your own picture instead,
   put a 16:9 PNG or JPEG of at most 640×360 in the package under any
   other name and enter it in the package's Thumbnail field; it is then
   checked and kept. Packing from the command line (`-osassetpack`) waits
   for the model to load first; without a GPU (`-nographics`) no thumbnail
   is rendered and the listing shows the category placeholder.

The checks list at the bottom updates as you type. Errors (red) block
packing; warnings (amber) are worth a look; notes (blue) are information.

## Package layout

A package folder is a package as the game reads it during development, and
the `.osmod` is that folder zipped:

```
manifest.toml
thumbnail.png                        (optional: the Content page picture)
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
| `icon` | Optional: the pictogram the game's menus show for it, a [Lucide](https://lucide.dev) icon name such as `trees` or `lamp`. The game draws only the icons it carries (`UI/Common/LucideIcons.cs`); any other name falls back to a generic one |
| `props_menu` | Optional, `true`: the props menu offers it whatever its type, for a building no service type, network or other menu puts up (the base game's railway signal box and high-street pharmacy). Placed so, it is scenery: it gives no service |
| `type` | `residential`, `commercial`, `office`, `industrial`, `agricultural`, `service`, `transport`, `utility`, `landmark`, `prop` (street furniture and trees) or `vehicle`. The first five grow on zoned land and need `zones` |
| `zones` | Land-use groups it fits: `residential`, `commercial`, `industrial`, `mixed`, `agricultural`, `natural`, `protected` (the ruleset groups; a test keeps them in step) |
| `placement` | Optional, for growables in zones of attached buildings (no side gap): where in a row it goes, left and right as seen from the street. `middle` (party walls both sides), `end-left`, `end-right` (the last of a row, its gable windowed on that side), `corner-left`, `corner-right` (a corner building, its second street front on that side). Empty: anywhere, detached or attached. Detached zones grow only models without one |
| `traffic_side` | Optional: `right` or `left` for an asset made for one road traffic side (a bus with its doors on the kerb side); its counterpart is the same id with or without `-lh` |
| `available`, `discontinued` | Optional: when the real thing first existed (a model's launch, a building type's first one) and when it stopped being made or built. A year, a year and month, or an ISO date, as a string: `"1966"`, `"1966-08"` or `"1966-08-06"` (a bare year `1966` is read too; the editor writes strings). Years have four digits. Only as precise as you know it: dates are compared at the precision both share, so `"1966"` and `"1966-08"` count as the same. Leave `discontinued` out while it is still made. The game calendar gates growth, the pickers and orders by them (see "Dates" under "In the game") |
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
role = "bus"           # what it is for (optional, guessed when left out)
seats = 30             # passengers = seats + standing; give either, the other is the rest
standing = 60          # at about 4 people per m²
wheelchair_spaces = 1
crew = 1               # driver and staff on board: jobs for the operator
cargo_m3 = 0.0         # cargo volume
cargo_kind = "general" # only with cargo, see below
doors = 3              # doors on the kerb or platform side, one boarding stream each
boarding_s = 2.0       # seconds per passenger per door, boarding or alighting
step_free = true       # low floor or level boarding
loading_min = 0.0      # minutes to load or unload a full cargo
max_units = 1          # rail: most cars of this kind in one train
gauge_mm = 1435        # rail only: track gauge it runs on (1435 standard, 1000 metre); default 1435
cabs = 2               # rail only: driving cabs, 1 single-ended (a tram turns on a loop) or 2 double-ended; default 2
# second_gauge_mm = 1668          # rail only: a variable-gauge train's other gauge
# power_systems = ["25kV 50Hz", "3kV DC"]  # rail only: the electrification systems it takes
# line_kind = "high_speed"        # rail only: tram, light_rail, metro, commuter, intercity, high_speed, rack, maglev or vacuum_tube
# train_cars = 8                  # rail only: cars in its usual train (a whole unit or trainset)
# end_cars = 2                    # rail only: cars of this model at the ends, 2 (a cab each end) or 1 (a locomotive)
# middle_car = "my-trainset-car"  # rail only: the asset (same package) of the cars between, when they differ
# rack_only = true               # rail only: a rack-only locomotive, no adhesion drive: its train keeps to rack track (#427)
# pushes_uphill = true           # rail only: the locomotive stays at the downhill end, pushing its coaches up (#427)

[vehicle_performance]
acceleration_ms2 = 1.3       # from standstill at full load; 0 when hauled
braking_ms2 = 1.3            # normal service braking, comfortable for passengers
emergency_braking_ms2 = 5.0  # at least the service braking
power_kw = 220.0             # 0 when hauled
empty_mass_t = 11.5
gross_mass_t = 19.0
axles = 2                    # on the ground; 0 for ships and aircraft
turning_radius_m = 11.0      # see below
max_gradient_pct = 15.0      # steepest start at full load; 0 if not applicable

[vehicle_energy]
primary = "diesel"           # see the sources below
primary_per_km = 0.42        # in the source's unit
primary_range_km = 500.0     # on a full tank or battery; 0 when not stored
# secondary = "battery"      # hybrids and dual-mode vehicles only
# secondary_per_km = 0.0
# secondary_range_km = 0.0
powertrain = "single"        # single, series, parallel or dual_mode

[vehicle_emissions]          # tailpipe; power stations count their own
co2_g_per_km = 1110.0
nox_g_per_km = 0.6
pm_mg_per_km = 15.0
noise_db = 77.0              # dB(A) at 7.5 m in normal running

[vehicle_costs]              # euros at 2025 prices
price_eur = 280000.0
life_years = 15.0            # service life: years or km, whichever comes first
life_km = 900000.0
depreciation = "straight_line"   # or "declining_balance" with depreciation_pct_per_year
residual_pct = 3.0           # resale or scrap value at the end of its life
maintenance_eur_per_km = 0.35
maintenance_eur_per_year = 3000.0
maintenance_growth_pct_per_year = 4.0  # of the new cost, for each year of age
mdbf_km = 15000.0            # reliability: mean km between failures when new
wear_pct_per_year = 2.4      # condition lost with age...
wear_pct_per_100k_km = 6.0   # ...and with distance, when maintained
```

`role` is one of `car`, `taxi`, `police`, `van`, `lorry`, `bus`,
`trolleybus`, `coach`, `fire`, `ambulance`, `refuse`, `bicycle`,
`motorcycle`, `tram`, `metro`, `train`, `locomotive`, `wagon`, `ship`,
`aircraft` or `other`. Traffic draws a `car` for a car trip, a `van` or
`lorry` for freight, a `bus` for a bus and a `bicycle` for a bike; taxis and
trolleybuses wait for their own services. A vehicle without a role is guessed from its mode, size
and load (`AssetDefinition.GuessRole`): rail is `train` or `wagon`, water
`ship`, air `aircraft`; on the road, narrow and short is a `bicycle` (or a
`motorcycle` above 45 km/h), over 20 passengers a `bus` (`coach` when long and
fast), 3 t of cargo a `lorry`, some cargo a `van`, else up to 5.5 m a `car`.

**Every key after `role` is optional.** One left out takes the default for
the vehicle's role (`VehicleSpec.Defaults`: rough European typicals, mass
from length), so a community vehicle with only mode, speed and capacity
still runs, costs money and wears out. The game reads them into
`AssetDefinition.Spec` (`Core/Assets/VehicleSpec.cs`).

The same keys serve every mode:

- **Rail.** A powered car's acceleration, power and energy are for its usual
  train (a locomotive with its train, a power car with its trainset); hauled
  coaches and wagons have `power_kw = 0`, no acceleration and
  `primary = "none"`, but brakes of their own. `turning_radius_m` is the
  tightest curve it can take; `max_units` how many run coupled;
  `gauge_mm` the track gauge (a metre-gauge tram only runs on metre-gauge
  track, see the rail presets; a train with none runs on the rules' gauge
  for its kind and is built to the other gauges that kind's track is laid
  to, as `<id>@<gauge>`, so an Iberian-gauge commuter line gets
  Iberian-gauge trains, issue #619); `cabs` whether it can change ends (a
  single-ended tram, `cabs = 1`, always turns on a loop; docs/TRANSIT.md,
  "Termini"). A train for lines says what the route rules check
  (`TrainRoutes`): `second_gauge_mm` for a variable-gauge train (it
  passes gauge changers), `power_systems` the electrification it takes
  (read with `PowerSystem.TryParse`: "25kV 50Hz", "15kV 16.7Hz", "3kV DC",
  "750V DC"...; a bi-mode or dual-voltage train also has a `dual_mode`
  secondary source, diesel or `third_rail`), `line_kind` the kind of line it
  is built for (it then joins lines of that kind), and its usual formation:
  `train_cars`, `end_cars` and the `middle_car` model, so a line runs it as
  a whole train (docs/TRANSIT.md, "Choosing a line's vehicle"); a rack
  locomotive may be `rack_only` and push its coaches (`pushes_uphill`,
  docs/TRANSIT.md, "Rack railways"). Only rail vehicles take these keys; a second gauge must differ from the first.
- **Water.** Acceleration and braking are tiny (a ferry's crash stop is
  about 0.1 m/s²); `turning_radius_m` is the turning circle; no axles.
- **Air.** Acceleration is on the take-off run and braking on the landing
  roll (emergency: a rejected take-off); a jet's `power_kw` is its take-off
  thrust times speed. Noise is at take-off power.

**Energy sources** and their units per km: `petrol`, `diesel`, `kerosene`
(jet fuel), `avgas` and `fuel_oil` (marine) in litres; `lpg`, `cng`, `lng`
and `hydrogen` in kilograms; `battery`, `overhead_wire` and `third_rail` in
kWh; `muscle`, `wind` and `none` use nothing. Wires and conductor rails are
drawn only where the network has them and have no range. Road vehicles
cannot use conductor rails, ships and aircraft no wires, only aircraft
kerosene or avgas, only ships fuel oil.

**Powertrains** say how a secondary source works with the primary:

| `powertrain` | Meaning | Energy drawn |
|---|---|---|
| `single` | One source, no secondary | primary per km |
| `parallel` | Both drive the wheels together (a hybrid car or bus) | both per km, all the way |
| `series` | The secondary only makes electricity for the primary's electric drive (a range extender, a fuel cell); it can run on the primary alone for its range | both per km, all the way |
| `dual_mode` | One or the other: a trolleybus on its wires or its battery, a bi-mode train on wires or diesel | each per km only while in use |

A self-charging hybrid's battery (secondary `battery`, series or parallel)
may draw 0 per km: the engine charges it, and its range is how far it can go
on electricity alone.

**Cargo kinds** decide where a vehicle can load: `general`, `parcels`,
`container`, `liquid`, `gas`, `bulk`, `chilled`, `livestock`, `vehicles`
(ro-ro), `refuse`, `water` or `mail`.

**Turning radius**: road kerb-to-kerb turning radius, rail minimum curve
radius, a ship's turning circle radius, an aircraft's ground turn; 0 if not
applicable.

**Ageing.** The simulation keeps money, distance and condition as integers
(`VehicleEconomics`, deterministic on every machine): value follows the
depreciation curve and never drops below the residual; maintenance is the
yearly plus per-km cost, growing with age; condition starts at 100 % and
loses the wear rates (three times as fast when maintenance is not paid);
failures come every `mdbf_km` when new and four times as often when worn
out, as odds the simulation rolls with its seeded RNG; a stop's dwell is
the boarding time of the busiest door. A vehicle reaches the end of its
service life at `life_years` or `life_km`, whichever comes first.

Vehicles skip the storey and underground checks. The `vehicle` check needs a
top speed between 1 and 1 200 km/h and no negative figures; the
`vehicle-capacity`, `vehicle-performance`, `vehicle-energy` and
`vehicle-costs` checks flag seats and standing that do not add up to the
passengers, missing doors or cargo kind, impossible acceleration or braking
(over 15 and 12 m/s²), emergency braking weaker than service braking, gross
mass under empty mass, more than 11.5 t on a road axle, 25 t on a rail axle or
44 t on the road, a source the mode cannot use, a hybrid without a second
source, missing consumption or range, and a missing price, life or
reliability. The asset editor edits every one of these fields (see "Using
it") and shows the checks as you type.

### Car parks, depots and stops

Car parks, bus and tram depots and stops add a `[transport]` table with what they
hold; any type may carry it (a stop is usually a `prop`, a car park or depot a
`transport` building). Keys left out are 0.

```toml
[transport]
parking_spaces = 152   # bays for cars, all levels together
parking_levels = 2     # levels the bays are on: decks above ground and basements (default 1 with spaces)
bus_bays = 0           # buses a depot holds overnight
tram_bays = 0          # trams a tram depot holds overnight
stop_bays = 0          # buses that can stop at a stop at once
```

The `transport` check warns when a car park gives a car less than 20 m² of
floor (a 2.5 x 5 m bay and its share of the aisle) or a depot gives a bus less
than 45 m² (a tram less than 135 m²). What the game does with them is in
[design/TRAFFIC.md](design/TRAFFIC.md) ("Parking" and "Buses").

### Ports and piers

A port facility (issue #213) adds a `[port]` table; any type placed by hand
may carry it. Its berths are along the model's front (+Z) edge, the water
side; its back (-Z) stands on the shore. Keys left out take the kind's
defaults (`PortSpec.Defaults`).

```toml
[port]
kind = "quay"                       # quay, ferry-terminal, linkspan, marina, crane, jetty, tank-farm
handles = ["general", "bulk"]       # containers, general, bulk, passengers, vehicles, fish, leisure, cruise, liquid, gas
berths = 1                          # berths along the front edge, 1 to 64 (a crane or tank farm has none)
berth_length_m = 50.0               # a berth's length; alone (or stern-to), the longest ship it takes
min_depth_m = 4.0                   # the shallowest water at low tide it works in: less refuses the placing
max_draught_m = 11.0                # the deepest draught it is built for
keel_clearance_m = 1.0              # water kept under the keel
berth_offset_m = 3.0                # where the water is sounded: metres out from the front edge (negative: inside, a pontoon's walkway)
tonnes_per_hour = 100.0             # also teu_per_hour, passengers_per_hour, vehicles_per_hour
storage_tonnes = 0.0                # jetties and tank farms (#428): what the tanks hold
exclusion_m = 0.0                   # jetties and tank farms: the safety distance kept clear of homes
upkeep_cents_per_year = 4000000     # the city's yearly upkeep besides the staff (issue #570; each kind has a default)
```

Quays join end to end into one quay; a linkspan's and a marina's ships lie
stern-to, the rest alongside; a crane stands on a quay and adds what it
handles. A jetty (#428) is a tanker berth in deep water; a tank farm stands
wholly on dry land and adds its storage to the nearest jetty within 2 km
handling what it holds (`PortSiting.JettyFor`).

### Helipads

Any building may carry a helipad (issue #425), an office tower's roof for
passenger helicopter shuttles:

```toml
[helipad]
height_m = 120.0        # the pad above the ground (the roof); 0 at ground level
size_m = 20.0           # across, 10 to 60
approach_heading = 0.0  # the way helicopters come in and leave, degrees from the model's +Z
passengers = true       # false: emergency services only
```

Its approach and departure surface rises one in eight from the pad's edge
for 1 km, widening to 100 m either side; buildings that pierce it are
obstructions (`HelipadSpec.Obstructions`). core.europe-airports has a ground-level
`heliport` (a prop) for passenger shuttles; its pads, and any building's
passenger helipad, are where `heli line` may fly (see TRANSIT.md "Passenger helicopters").

A structure placed by hand (a landmark bridge, a viaduct, an aqueduct) may
say what of it is solid and where its deck is (issue #571,
`ClearanceSpec`), so things are built under it and new bridges pass over
it. Without the table its whole footprint is in the way, as before.
Coordinates are the model's axes (as `[lights]`: glTF's, the game mirrors
x), heights above the asset's base (the ground, or the sea with
`[structure] datum = "sea"`):

```toml
[clearance]
# boxes [x, z, half_x, half_z, top_m]: towers, piers, anchorages; nothing stands in them
solids = [[0.0, -39.65, 21.0, 10.15, 68.3], [0.0, 39.65, 21.0, 10.15, 68.3]]
# the deck's underside along the model's z axis, [z, underside_m], z in order
deck = [[-122.0, 11.9], [122.0, 11.9]]
deck_half_width_m = 9.0   # each side of deck_x
deck_x = 0.0
deck_depth_m = 37.9       # underside to the top of what stands on the deck
```

The overhead check (`OverheadStructures`, docs/ROADS.md "Under bridges")
reads the solids as supports and the deck, cut into 8 m pieces, as decks:
services, utility works, transport facilities, placed assets and growing
buildings fit under it with `building_clearance`. A new elevated road keeps
clear of the solids and, where it passes over the deck, over its top plus
`building_clearance`. At most 256 solids and 512 deck points, numbers within
100 km; a wrong key or value refuses the asset. A deck that curves (a
viaduct) gives its points as `[x, z, underside_m]`, in the deck's order
(issue #591; the Ponte 25 de Abril's north viaduct), and `deck_x` is then
unused.

### Decks a structure carries

A bridge, viaduct or tunnel placed by hand may carry its own networks
(issue #591, `StructureDeck`): one `[deck-<name>]` table per deck. Placing
the asset puts each deck into its network at its own level, joined to the
roads, railways or paths built up to its ends, as segments the game does not
draw (the model is the bridge); removing the asset removes them (docs/ROADS.md,
"Landmark structures carry their own networks"). The line is the centre of
the running surface (the road, the top of the rails) in the model's axes,
as `[lights]` and `[clearance]` (glTF's: the game mirrors x, so a generator
that draws in real-world axes mirrors its line with its model), heights
above the asset's base, from the deck's start to its end; forward lanes and
tracks run that way. Curves through its points follow a vertical curve (a
parabola) exactly with three points, and a curving line smoothly; each point
is a node.

```toml
[deck-motorway]
network = "road"                  # road, rail, path or utility
preset = "core.motorway"          # road and path: the road preset (its lanes, class, pavements)
lanes = [3, 3]                    # optional, road: driving lanes forward and backward, replacing the preset's
stopping = false                  # optional, road: allow or forbid stops; omit to inherit the road preset
lane_width_m = 3.4                # optional, road: their width, 2.5 to 5
speed_kmh = 70                    # optional: the limit; [structure]'s road or rail speed otherwise
advisory_speed_kmh = 40           # optional, road: drivers' target; [structure]'s otherwise
utilities = ["water:600", "power:150"]   # optional, up to 8: kind:rating along it, as under a road
line = [[0.0, 71.01, -1198.0], [0.0, 81.27, 0.0], [0.0, 72.0, 1138.82]]
join = "both"                     # both (the default), start, end or none: which ends join

[deck-railway]
network = "rail"
rail = "heavy"                    # light_rail, metro, commuter, heavy, high_speed, rack...
tracks = 2                        # 1 to 4
electrification = "overhead"      # none, overhead or third-rail
power = "25kV 50Hz"               # optional: the rules' system for the kind otherwise
gauge_mm = 1668                   # optional: the kind's gauge otherwise
line = [[0.0, 61.14, -1198.0], [0.0, 71.4, 0.0], [0.0, 62.67, 1105.0]]
```

A railway is the rules' preset for its kind, tracks, electrification, power
and gauge (or `preset`, a railway preset's id); a path's preset is a footway
or cycle track (no driving or bus lanes). Utility kinds are water, power,
sewage, heating, fibre, gas, storm, copper and coax; the rating is the
line's (`UndergroundModule.Rating`: pipes in millimetres, power in units of
100 V, so 150 is 15 kV). At most 16 decks, 256 points a line, points at
least 1 m apart across the ground; a wrong key or value refuses the asset,
and a deck whose preset the game does not have is left out when placed.
A road deck's preset may be tram track of its own (`core.tram-track`) or a
road with trolleybus wires or tram track (`core.trolleybus-avenue`); a deck
with `network = "utility"` is a pipe or cable bridge of its own, one line
(its one `utilities` entry, no preset), joined at its ends to the utility
network. A joining end under the map's terrain is cut back to where the line
comes out of it. The Ponte 25 de Abril and its north viaduct carry the A2 motorway (three
lanes each way) and the Linha do Sul (double track, Iberian gauge, 25 kV
50 Hz); Tower Bridge its road and footways.

### Self-driving vehicles

A road vehicle whose `[vehicle]` has `crew = 0` drives itself (issue #423):
as a line vehicle it costs a share of a remote supervisor an hour, not a
driver, and is offered only where the `autonomous_vehicles` policy (or the
ruleset) does not ban self-driving vehicles. core.europe-vehicles has the
`autonomous-shuttle` and the `robotaxi`. How the game places and uses them is in [TRANSIT.md](TRANSIT.md)
"Ports and piers". A wrong key or value refuses the asset with the reason.

### Landmarks, real-world location and broadcasting

Three optional tables, for any asset placed by hand (not vehicles, not
buildings that grow on zoned land):

```toml
[landmark]
unique = true            # at most one on a map
real_name = "Torre de Telecomunicações de Monsanto"   # its own name, untranslated

[location]
latitude = 38.7272065    # WGS 84 degrees, north positive
longitude = -9.1890835   # WGS 84 degrees, east positive
heading_deg = 0.0        # optional: where the model's front (+Z) faces, clockwise from north (default north)
elevation_m = 187.0      # optional: ground above sea level there, for reference only
osm = "node/1165292664"  # optional: the OpenStreetMap object it stands for

[broadcast]
antenna_height_m = 116.0 # highest transmitting antenna above the ground (default: the model's height)
tv_range_km = 60.0       # each service: a range, and optionally its power and how much it carries
tv_erp_kw = 0.0          # effective radiated power per channel, kW (0: not given)
tv_channels = 1          # TV multiplexes
radio_range_km = 70.0
radio_erp_kw = 0.0
radio_stations = 10      # FM and DAB stations
mobile_range_km = 6.0
mobile_erp_kw = 0.0
mobile_operators = 3     # operators sharing the site
```

**Lights and structures.** Two more optional tables:

```toml
[lights]                 # points in the model's axes that glow at night
warm = [[11.1, 93.9, -1126.3], [-11.1, 93.9, -1101.3]]   # street lamps, floodlights: a warm halo
beacon = [[12.2, 191.1, -506.4]]                         # aviation obstruction lights: a red flash, 40 a minute

[structure]              # a structure that carries traffic: its real limits, km/h
road_speed_kmh = 70      # the speed limit across it (god mode may change it)
road_advisory_speed_kmh = 40   # the speed drivers are asked to keep, below the limit
rail_speed_kmh = 90      # trains across it
datum = "sea"            # optional: the model's heights are above sea level ("ground", the default: above the ground at its origin)
```

At dusk each light gets a halo, the street lamps' glow, so it shows from
far off, and beacons flash. Materials named `light_*` or `beacon_*` in the
model (the generators' `light_warm` and `beacon_red`) glow the same way
close to, so a lamp's head lights up as well as its halo. The structure's
speeds are the limits of the decks it carries (`[deck-*]`, issue #591,
"Decks a structure carries"): roads take the road speed, with the advisory
speed as drivers' target, railways the rail speed. A structure with `datum = "sea"`
stands on the map's sea level instead of on the ground under its origin
(`StructureSpec.BaseHeight`): a bridge's origin is over a river bed and a
viaduct's over a slope, and two assets that meet, such as the 25 de Abril
bridge and its north viaduct, must stand at one level.

**Roles** (#418). A landmark often does several jobs at once, and each is
its own section, any combination of them, on any asset type: `[structure]`
for the networks it carries (a bridge's road and railway), `[broadcast]`
for the telecom network (a transmitter), and `[attraction]` for tourism
(`AssetAttraction` in `Core/Assets/AssetRoles.cs`):

```toml
[attraction]
kind = "landmark"        # landmark, museum, park, beach, venue, other
points = "auto"          # how much it draws, 1 to 1000; "auto": a landmark's size-based points
capacity = 3000          # visitors a day
open = 9.5               # hours of the day, decimals for minutes; optional with close and days
close = 18
days = "daily"           # "weekdays", "mon-sat", "tue-sun", "fri,sat"...
ticket = 16              # euros; left out: free
stay = 90                # minutes
outdoor = false          # bad weather keeps some visitors away

[attraction]             # or: not open to visitors (a tower closed to the public)
none = true
```

Without the section a landmark keeps the guess from its size (docs/ECONOMY.md,
"Tourists and attractions") and any other asset is no attraction, so
existing packages do not change. More keys: `owner = "municipal"`
(the default; its tickets come in on the city's budget), `"state"` or
`"private"` (their tickets are not the city's), and `storm_closes = true`
(closed on a day of storms, #348, as an observation deck is; the asset's
other roles go on).

A fourth role, `[commerce]`, puts business units inside an asset:

```toml
[commerce]
kinds = ["restaurant", "shop"]   # restaurant, cafe, bar, shop: one unit each (at most 32)
floor_area_m2 = [400, 150]       # each unit's floor, whole square metres
owner = "private"                # who lets them: "municipal" (the rents are the city's), "state" or "private" (the default)
```

A placed asset gets its units the first tick it stands
(`AssetCommerceSystem`; site ids from the buildings' registry, given in
placed-asset id order so every machine agrees), saved in the
`assets.commerce` section. The economy lets them to firms like a mall's
shop units (`FirmSites` offers them with the buildings' premises:
commercial, no pollution), so their customers are the tourists and
residents nearby; a municipal asset's rents come in on the budget line
`assets:rents`. The kind is what the unit is built for; which commercial
firm takes it is the economy's choice, as for any shop premises.

The roles are simulated each on its own and meet where they should: the
transmitter covers its area whether visitors come or not; works that
close a road across a structure asset close its visits too (whole-closure
road works on its footprint; phased works leave it open); a storm closes
an attraction with `storm_closes`. A click on a placed asset with roles
opens its inspector (`UI/Inspect/PlacedAssetInspector.cs`) with a section
per role: the networks it carries and their speeds, the transmitter's
services and ranges, the visitors' terms, who runs it, its visitors and
tickets so far, and each business unit with the firm in it. The asset
editor's *Roles* fields set the attraction (unsaid, open on these terms,
or not open) and the business units ("restaurant 400, shop 150").

Tower Bridge (`core.landmarks-uk`) declares the Tower Bridge Exhibition (a
16 euro ticket, 09:30 to 18:00 every day) and its shop (municipal: the City
of London's Bridge House Estates). The Portuguese landmarks (the Monsanto
and Monte da Virgem towers, Ponte 25 de Abril) are not given roles yet:
their package has its own owner.

**Unique.** A real building exists once. `PlaceAssetsCommand` refuses a
unique asset that already stands on the map (`Placed = -3`) and places only
the first copy of a row. Removing it with the props tool frees it to be
placed again, anywhere. The props menu lists landmarks after the street
furniture.

**Real-world location.** When a new game starts on a map made from a real
place (`MapDefinition.IsGeographic`), every asset whose location lies on the
map, at least 50 m from its edge, is placed there by itself, turned to its
heading (`GameFlow.PlaceRealWorldAssets`, `AssetCatalog.LocatedOn`). The
position uses the map importer's own projection (local equirectangular:
north from latitude at 111 320 m a degree, east from longitude scaled by
the cosine of the point's latitude, `AssetLocation.ToMap`), so a landmark
lands among the terrain, water and land use that surround it in reality; a
test keeps the two in step. It stands on the map's terrain, not on
`elevation_m`. Generated maps and loaded saves place nothing: a save keeps
what the player left standing. Any community asset can carry a location (a
real bridge, a real church); one with a location should be unique (the
`location` check warns otherwise).

**Broadcasting.** Transmitters (TV and radio towers, mobile masts) describe
the services they give. The simulation does not draw coverage yet (mobile
coverage is on the adopted genre list, see [ROADMAP.md](ROADMAP.md)); the
figures are there for when it does. `BroadcastSpec.EffectiveRangeKm` is the
designed range cut to the radio horizon, 4.12 (√h1 + √h2) km with the
antenna height plus how far the site stands above the land around it as h1
and the receiver as h2 (a 10 m rooftop aerial for TV and radio, a 1.5 m
handset for mobile); `Covers(kind, distance)` answers for one point. Ranges
are design values for open ground: terrain shadows, buildings and power
come later.

The `landmark`, `location` and `broadcast` checks: a growable building or
vehicle cannot be unique; latitude and longitude must be on Earth and the
heading from 0 to 360; vehicles have no location; a transmitter needs an
antenna height and at least one service with a range, none negative; a
warning when the antennas sit above the top of the model or a range is
beyond the radio horizon even from a 500 m hill.

## In the game

Every game loads the assets of its packages, the base game's and the mods
alike (see [MODDING.md](MODDING.md) for where packages are found and how a
set is resolved). `GameContent.StartGame` builds an `AssetCatalog` from the
packages in load order; an asset that does not read, or whose model is
missing from its package, is left out and reported (console: `assets
errors`), never the whole package. Each asset is known by its full id
(`core.europe-starter/tree-plane`) and a key, FNV-1a of the full id, which
buildings, placed props and saves keep.

Models load in the background with glTFast the first time something shows
them, using the game's own materials (base colour, its texture, alpha
cut-out), so a player build needs none of glTFast's shaders. They are drawn
at their real size, never scaled, and GPU-instanced. Until a model has
loaded, the game shows its stand-in (a generated building, a box).

**Zoning grows package buildings** (`PackBuildings`). When the zoning grows
a building on a plot, it first looks for a model that fits:

- the zone's group is one of the model's `zones`, and the zone allows the
  model's use (`residential` is housing, `commercial` shops, `office`
  offices, `industrial` industry, `agricultural` farming);
- it stands inside the setbacks (width across the frontage, depth from the
  front setback), under the height limit, the site coverage and the floor
  area ratio, and uses at least a quarter of the floor area the zone allows
  there (a lone house does not take a plot zoned for a block);
- its mix of uses is within the zone's shares: homes take 85 m² of floor
  each, the rest is the model's use (in a housing model, its jobs are shops
  on the ground floor where the zone allows shops, else offices);
- the parking the zone asks for fits on the plot or in its basements.

Among the models that fit, one is picked from the plot's random stream, so
the same plot, world seed and packages give the same building on every
machine. The building gets the model's homes, jobs and basement levels,
faces the street (the model's +Z towards the road) and stands at the
street's level, with a plinth or stepped base down a slope (see "Slopes" in
[design/LAND.md](design/LAND.md)). When no model
fits, a building is generated as before.

**Props and trees are placed by hand** with the props tool (toolbar button
with the trees pictogram, or T): one at a time, or a row at an exact
spacing; turned in 15° or 1° steps; snapped to a 0.5 to 5 m grid if wanted;
the hint reads out position, heading, spacing and count. Any asset that is
not a vehicle or a growable building can be placed this way
(`PlaceAssetsCommand`); the menu lists the `prop` type, landmarks, port
facilities and assets that say `props_menu = true`. The menu's move tool
picks up any hand-placed asset (click it: of several under the pointer, the
smallest footprint), keeps its heading (R and G work as in placing) and puts
it down at the next click (`MovePlacedAssetCommand`; a structure's decks go
with it, docs/ROADS.md); right-click or Escape lets go. A move off the map,
under a bridge where it does not fit, or of a port facility to where it
could not be placed, is refused and the tool says why. Placed assets are
saved (section `assets.placed`) with their full id; a save opened without
the package keeps them, hidden, until it is back.

**Traffic draws package vehicles** of the agent's role (above) that fit the
lane space the agent takes (its length, plus 10 % and 0.5 m), picked from the
agent's id, so a car looks the same for its whole trip; the front of the
model is at the front of the agent.

**Dates: the calendar gates what can be built and ordered**
(`AssetAvailability`). On a game date an asset is offered only when its
`available` date has come and its `discontinued` date has not. Dates
compare at the precision both share: `available = "1966"` is offered from
1 January 1966, `"1966-08"` from 1 August; `discontinued = "1990"` is no
longer offered from 1 January 1990. An asset without dates is always
offered. The calendar gates:

- zoned growth: only offered models grow on new plots (filtered once a day);
  plot widths are still laid out from every model, so the plots of a street
  do not move when a model comes or goes;
- the props menu (and its first prop), the prop presets of parallel strands,
  the `prop` console command and `PlaceAssetsCommand` itself, which refuses
  an asset not offered today (`Placed = -4`); so a new game on a real map
  started before a landmark existed does not place it;
- vehicle orders: a line's vehicle cards list only types whose model (and
  middle cars' model) is offered, besides the one it runs; choosing another
  type, a new line's first vehicle and ordering more vehicles of a model no
  longer made are refused (`TransitVehicleCatalog.Offered`, `TransportEditor`).

What already stands or runs stays: buildings, placed props and vehicles are
never removed or changed by their dates, and a line keeps its discontinued
vehicles until the player picks another. Traffic still draws every vehicle
model of its role (households' cars are not ordered by the player).
Rules plug in as `IAssetDateRule`s with `AssetAvailability.AddRule`: the
first rule with a say (`Allow` or `Deny`) decides, else the dates do. Rules
judge from the asset, the date and saved game state only, so every machine
agrees. The game's own rule is `AssetDateOverrides.Game` (below); an
achievement's lock on what it unlocks (`AchievementAssetRule`,
[ACHIEVEMENTS.md](ACHIEVEMENTS.md)) comes after it.

### Overriding dates

An override offers or withholds assets whatever their dates
(`Core/Assets/AssetDateOverrides.cs`, issue #83). Each names its assets and
says what applies to them:

| Assets | Meaning |
| --- | --- |
| `"package/asset"` | one asset, by full id |
| `"package/*"` | every asset of a package |
| `"*"` | every asset (the cheat only) |

| Value | Meaning |
| --- | --- |
| `"always"` | offered whatever its dates |
| `"never"` | not offered |
| `"1950..1990"`, `"1950-03.."`, `"..2030"` | offered between these dates; a side left out keeps the asset's own date. Dates are written as in asset.toml and compare the same way |

**Who may say what, and who decides.** Five sources, in the order they
decide (the first that covers an asset and has a say wins; within a source,
one asset before its package, then by source id):

| Order | Source | Says | Set by | Lifetime |
| --- | --- | --- | --- | --- |
| 1 | **Policy** | `always` or `never` for assets or packages: a ban on diesel buses, keeping a model in production | `SetAssetDateOverridesCommand` / `RemoveAssetDateOverridesCommand` (source `Policy`, the policy's id) when a policy is enacted or repealed | game state, saved |
| 2 | **Cheat** | `"*" = "always"`: every asset at any date | the `AnyEraAssets` cheat (`any_era_assets` in `allows_cheats`), chosen when the game starts | follows the setup (`core.game`) |
| 3 | **Scenario** | anything for assets or packages | the scenario's `asset_dates` table (docs/RULESETS.md), in force from its first day | game state, saved |
| 4 | **Mod** | anything for assets or packages, its own or another package's | the package's `[asset_dates]` table in mod.toml | follows the loaded packages (pinned by the save) |
| 5 | **Achievement** | grants only: `always` or dates; where its dates would withhold, it has no say | the achievement's `asset_dates` list, once the game has the achievement (`GameSetup.Achievements`: the profile's when the game started, plus those earned in it) | follows the setup (`core.game`) |

So a ban the city enacted holds even with the cheat; the cheat beats the
scenario's settings (that is what cheats are for, and they turn achievements
off); a scenario's settings beat installed mods; an achievement only ever
brings an asset in earlier or keeps it longer. Anything another source
offers (the cheat included) also lifts an achievement's lock on that asset,
since the overrides come first.

```toml
# mod.toml of a package that keeps the Routemaster in production and brings in trams early
[asset_dates]
"core.europe-vehicles/routemaster" = "..2030"
"tiago.trams/*" = "1890.."
```

```lua
-- a scenario
asset_dates = {
  ["core.europe-vehicles/diesel-bus"] = "never",
  ["core.landmarks/expo-tower"] = "always",
}
```

```toml
# an achievement
[tram-fan]
name = "Tram fan"
condition = "population >= 10_000"
asset_dates = ["tiago.trams/heritage-car = 1880.."]
```

Broken entries are left out and reported (a package's with the asset
errors; a scenario's stops the scenario loading).

**Lifecycle.** `GameContent.StartGame` (a new or loaded game) calls
`AssetDateOverrides.BeginGame`: every rule of the last game goes, the
game's override rule is put in force and the packages' tables are read.
The cheat's and achievements' overrides follow `GameSetup.Current` and
`AchievementCatalog.Current` by themselves (`SyncDerived`, checked before
each judgement). A scenario's are set when it starts; policies' by command.
Leaving for the menu calls `EndGame`, which drops every rule and override.
Section `assets.dates` (`Core/Saving/AssetDateSaveSection.cs`) saves the
policy and scenario overrides; the others are derived again on loading.
Every change bumps `AssetAvailability.Version`, so cached lists (zoned
growth, the props menu) refilter. `AssetAvailability.WhyNot` gives the moved
date when an override's dates withhold an asset.

**Policies** (issue #318): a city-wide policy with `asset_dates` lines
issues `SetAssetDateOverridesCommand(Policy, id, lines)` when enacted and
`RemoveAssetDateOverridesCommand` when repealed (docs/POLITICS.md "Policies"). The console
and the UI do not list overrides yet.

**For other systems** (car parks, depots, stations): `AssetModels.Draw(fullId
or key, position, yaw)` draws any asset's model for the frame and returns
false until it has loaded; `AssetModels.YawOf(forward)` turns a ground
direction into the yaw that faces the model's front along it;
`AssetCatalog.Current.Find(fullId)` gives its definition. A view with many
instances that stand still (grown buildings, masts, signals) keeps them in a
`ModelSet` instead (#555): `Add` them when they change, `Draw(pose)` each
frame; the set works out its still parts' matrices once, in batches of one
map chunk (`AssetModels.ChunkSize`, 256 m), rebuilt by itself when a model
loads, and poses only moving parts and living effects each frame (an
instance's tag picks its own pose, a building's shutters by its firm's
hours). Assets with seasonal looks are drawn whole each frame. Everything
drawn, queued or cached, is batched by chunk and a batch out of every
camera's view, widened by three times its height (at most 600 m) for the
shadows it casts, is skipped; Unity culls the rest by their tight bounds.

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
| `name_units` | | The name writes a figure with a unit the game cannot read (knots, tonnes, areas, acres...). Lengths (m, km, cm, mm, in, ft, yd, mi) are written in the player's units, and speeds stay as written (a sign's face); see "Units in names" below |
| `extension` | The model needs a glTF extension the game cannot load (Draco, Basis, meshopt compression) | |
| `files` | A `.gltf` refers to a file that is not next to it | |
| `triangles` | | Over 500 000 triangles |
| `transport` | Negative spaces, levels or bays, or parking spaces on no level | Under 20 m² of floor a parking space, under 45 m² a bus bay, or under 135 m² a tram bay |
| `landmark` | A unique growable building or vehicle | |
| `dates` | (an unreadable `available` or `discontinued` stops the file loading) | `discontinued` is before `available` |
| `location` | Latitude or longitude off the Earth, a heading outside 0 to 360, or a vehicle with a location | A location on an asset that is not unique |
| `broadcast` | Negative figures, no antenna height, no service, or a service with no range | Antennas above the model's top, or a range beyond the radio horizon from a 500 m hill |
| `vehicle` | A vehicle with no mode (an unreadable file), a top speed outside 1 to 1 200 km/h, or negative passengers, cargo or other figures | |
| `vehicle-capacity`, `vehicle-performance`, `vehicle-energy`, `vehicle-costs` | Implausible or inconsistent vehicle figures (see "Vehicles" above); a source the mode cannot use or a hybrid without a second source is an error | |
| `manifest` | The manifest would not load (id, version, ranges), uses the `core.` prefix, conflicts with itself or lists a package twice | |

**Units in names** (issue #776). A name is the package's own text, so a
figure in it is in the author's units ("Rail station, 160 m platform"). The
game writes the lengths in a name in the player's units
(`NameUnits.Convert`: m, km, cm, mm, in, ft, yd and mi; a figure already in
the player's units is left as written, so nothing is rounded for a metric
author's metric player). Speeds (km/h, mph) stay as written: a sign's name
says what its face reads. A unit the game cannot read (knots, tonnes, areas)
stays as written and is warned about: by the `name_units` check above, and as
a `warning:` line in the package check's log (`ModVerification`, which does
not fail for it). The tool hints for props, services and transport
facilities and the opening ceremonies show names so
(`NameUnits.Shown`). Not yet: other places that show a package's names (the
lists, lines panels and the console) write them as they are, and the
transport facilities file (`facilities.toml`) is not read by the package
check.

## The base packs' dates

Every building and vehicle in the `core.europe-*` packs has an `available`
date, and the styles and vehicles no longer made a `discontinued` one. The
generators share one table, `Tools/assets/asset_dates.py`, so regenerating a
pack keeps them; change the dates there, not in asset.toml. Nothing in the
packs copies a real make or model, so each date is that of the kind of
thing: the first 100 % low-floor tram (1990), battery midibuses (2013),
cross-laminated timber flats (2009), Haussmann blocks (1853 to 1914),
Georgian townhouses (1714 to 1837), two-axle trolley-pole trams (1895 to
1930). Years only. Trees, people, ponds, plain paving, benches and
fountains have none.

The default start, 1 January 2026, must leave a sensible set:
`BasePackDatesTests` checks that every building and vehicle has a date, that
nothing is still to come on that day, that every zone still grows at least
four models, that every place in a row (`placement`) is still filled, that
each zone of attached buildings in the default ruleset (residential terraces,
town centre, shops and offices) has a current model for every place in a row
that passes the game's own fit test there (a model for anywhere fills the
middle; a corner or end needs one made for it), and that
every vehicle role can be bought for either traffic side. So only styles that
are truly gone are discontinued, and only where a current one takes their
place: brick terraces stay current because they are the rows' only ends left
once Flemish gables go. Landmarks and services are never discontinued (a city
has them as it finds them), and the metre-gauge hill tram has no end date, as
it is the only vehicle for those lines. Discontinued on the default start:
canal houses, Georgian townhouses, Haussmann and Gründerzeit perimeter
blocks, Flemish gabled terraces, Victorian terraced houses, corner pubs,
1930s semis, prefabricated slab blocks, iron market halls, sawtooth and
chimneyed factories, harbour warehouses, and the heritage tram and
streetcar.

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
generated model, and the output is the same byte for byte on every run and
on every machine: the writer rounds every stored position (4 decimals) and
normal (6), and never writes -0.0, so the last-bit differences of `math.cos`
between C runtimes don't reach the file; `.meta` files keep the GUID they
already have; text is written with LF, which `.gitattributes` pins
(issue #440). `python3 Tools/assets/check_generated.py` runs every generator in a
temporary copy and lists any package file that comes out different, without
touching the repository; CI runs it on Linux. `EuropeStarterPackTests` (plain .NET and Unity) reads the package with
`AssetDefinition.ReadAll`, runs `AssetChecks` on every asset and fails on any
error or warning, checks sizes against real ones, and packs it into an
`.osmod` that must read back. Every building has at least one basement level
(a surface car park is paved ground, not a building); street furniture and
trees declare a footing.

Asset names and descriptions are en-GB. `osi18n extract` adds the name and
description of every asset in the game's own packages to the translation
template, so they are translated like the rest of the game.

## The base game's vehicles

`core.europe-vehicles` holds 52 generic European vehicles, none copying a
real make: hatchback, saloon, estate, taxi, police car, panel van, rigid and
articulated lorries, city, articulated and trolley buses, an 18 m
articulated trolleybus (#429), a battery-electric
midibus (8.5 m) and minibus (7 m) for low-demand lines and outlying
neighbourhoods, coach and a 14 m double-deck coach (80 seats, #431), fire engine, ambulance, refuse lorry, a long estate
hearse with a raised rear compartment, a three-axle tank lorry for liquids
(`cargo_kind = "liquid"`), bicycle and motorcycle; the long modern tram and three single-car heritage-style trams
(a two-axle heritage tram, a compact metre-gauge hill tram for steep, tight
old-town streets, and a 14 m double-ended streetcar on two bogies), metro car, commuter
train car, high-speed power car and coach, electric locomotive, container,
tank and hopper wagons; ro-pax ferry, container feeder ship, fishing
trawler, a 40 m high-speed passenger catamaran (the `ferry.passenger`
vessel), the boats of `BoatTypes` (motor launch, sailing yacht, river
barge, harbour tug) and a cruise ship for each class of `CruiseCalls.Fleet`
(expedition 110 m, small 180 m, mid-sized 240 m, `cruise-ship` 290 m and
giant 360 m: hull and portholes, lifeboats hung along a recess above it,
decks of balcony cabins, bridge wings, a sun deck with pools, funnel and
mast, each the length, beam and air draught of its class); narrow-body
airliner, regional turboprop, helicopter, police helicopter, hot-air balloon
and a 75 m semi-rigid tourist airship (the `air.airship-mast` craft). Ships
stand at the waterline, their hulls below it; every boat type and cruise
class is drawn with the model of its id (`BoatType.Model`). Sizes follow typical European dimensions and EU road limits (2.55 m
wide, 4 m high, 16.5 m articulated lorry, 18.75 m bus).

Each also has generic European performance, energy, emissions and costs at
2025 prices (the `CAPACITY`, `PERFORMANCE`, `ENERGY` and `COSTS` tables of
the script): most road vehicles run on diesel or petrol, the estate car on a
battery, the refuse lorry on CNG, the taxi and articulated bus are parallel
hybrids with a self-charging battery, the trolleybus is dual-mode (wires,
or 20 km on its battery), trams and trains draw from overhead wires, the
metro from a third rail, wagons and high-speed coaches are hauled. Wear is
set so that each is about 90 % worn at the end of its service life.

```
python3 Tools/assets/europe_vehicles.py [--list]
```

`EuropeVehiclesPackTests` checks them the same way as the starter assets and
spot-checks real dimensions.

## The rolling stock packs by country

Ten packs, `core.vehicles-<country>`, hold each country's typical trains,
metro and trams (and buses for France and the UK), as stylised low-poly
models at true scale with general livery colours: original designs in the
manner of the country's stock, with no operator's logos, names or exact
liveries. Ids start with the country's code (`pt-`, `es-`, `fr-`, `it-`,
`ch-`, `de-`, `uk-`, `us-`, `cn-`, `jp-`).

| Pack | Trains | Metro, trams, buses |
| --- | --- | --- |
| `core.vehicles-portugal` | Iberian-gauge 25 kV suburban unit, a 1.5 kV DC riverside unit, diesel railcar, tilting intercity unit, locomotive and coaches; a standard-gauge high-speed train available from 2031 | Lisbon-style metro (third rail), Porto-style light metro, articulated tram; Lisbon's 900 mm two-axle and articulated trams (#568) |
| `core.vehicles-spain` | Iberian-gauge 3 kV commuter unit and diesel unit, metre-gauge units of the north (1977-2008 and current), standard-gauge high-speed train, a variable-gauge high-speed train (1435 and 1668 mm, 25 kV and 3 kV) | Metro (overhead), tram |
| `core.vehicles-france` | Double-deck suburban unit and regional bi-mode unit (25 kV and 1.5 kV DC), double-deck high-speed trainset with power cars, dual-voltage locomotive and coaches | Rubber-tyred and steel-wheeled metros, 43 m tram, city bus and battery articulated bus |
| `core.vehicles-italy` | 3 kV double-deck and single-deck regional units, high-speed train (25 kV and 3 kV), locomotive and coaches | Metro (overhead), 600 V tram |
| `core.vehicles-switzerland` | 15 kV 16.7 Hz double-deck commuter unit, locomotive and double-deck coaches, metre-gauge mountain unit (7 %), metre-gauge rack railcar (25 %), rack-only locomotive pushing two coaches (25 %) | Automated rubber-tyred metro, metre-gauge tram |
| `core.vehicles-germany` | S-Bahn units for 15 kV wire and for 750 V third rail, double-deck regional unit, high-speed train, locomotive and coaches | U-Bahn (third rail), tram |
| `core.vehicles-united-kingdom` | Third-rail and dual-voltage commuter units, regional diesel unit, slam-door unit (1951-1974), bi-mode intercity train, domestic high-speed unit, all to the smaller loading gauge | Deep-level tube, tram, double-deck and single-deck buses with `-lh` versions |
| `core.vehicles-united-states` | Diesel push-pull bilevel commuter train, overhead and third-rail commuter unit, diesel intercity train with bilevel coaches, high-speed trainset, to the large loading gauge | Subway, light rail, streetcar |
| `core.vehicles-china` | 350 km/h high-speed trainset (3.36 m wide), suburban unit, six-axle locomotive and long-distance coaches | Wide-bodied metro, tram |
| `core.vehicles-japan` | 1067 mm commuter units (current and 1963-1984), limited express unit, diesel car; 16-car standard-gauge Shinkansen | Subway, tram |

Every rail vehicle has a `line_kind`, its gauge (and `second_gauge_mm`
for variable-gauge trains), its `power_systems` and, for trains, its
formation (`train_cars`, `end_cars`, `middle_car`): multiple units are one
model coupled `train_cars` times; high-speed trains an `-end` car at each
end and `-car` middle cars; locomotive trains the locomotive and its
coaches. Figures are per car, except a powered car's acceleration, power
and energy, which are for its usual train. Lines of each kind offer these
trains whole (docs/TRANSIT.md). Trains have doors on both sides, so
left-running countries need no mirrored trains (the platform side opens);
the UK buses come twice, doors right and doors left (`-lh`), and the French
buses are for right-hand traffic only. Dates (#31) are those of each kind of
train, kept in the script with each vehicle.

```
python3 Tools/assets/country_vehicles.py [--country portugal] [--list]
```

`CountryVehiclesPackTests` reads every pack, runs the asset checks (no
warnings), checks each country's kinds, gauges, power systems and loading
gauges, and builds the line types from all ten packs to check that lines
run them as whole trains and that the route rules let them through where
they should. Narrow gauges (#568): the rail rules offer cape-gauge
(1067 mm, `RailRules.CapeGaugeMm`, "cape" in a ruleset's `gauges`) track for
light rail, commuter and main lines, which Japan's narrow-gauge units run
on, and 900 mm (`LisbonGaugeMm`) for light rail only, which Lisbon's trams
run on; a street's tram track takes 900 mm with `road gauge 900`. Not yet:
there are no wagons or freight locomotives by country, and the route rules
check only whether a line is wired, not its voltage.

## The base game's city assets

`core.europe-city` widens the choice for every zone, so streets do not
repeat, and adds the first public service buildings. 47 assets, again from
across Europe and none a copy of a real building:

- **Homes:** semi-detached houses, Alpine chalet, Dutch and Belgian brick
  row houses, Georgian townhouse, Mediterranean balcony block
  (polykatoikia), post-war residential tower (10 storeys), modern timber
  apartments, grand boulevard block with a mansard, and a courtyard block
  of 60 flats.
- **Shops:** corner café (town centres), petrol station (tanks below the
  forecourt), market hall, department store, city hotel.
- **Offices:** small office building, business park offices, a 23-storey
  office tower.
- **Industry and farming:** workshop, logistics warehouse, sawtooth-roofed
  factory with a chimney, grain silos, farmhouse, timber barn, glasshouse.
- **Services** (type `service`, placed by the services that will use them):
  primary school, kindergarten, health centre, district hospital, fire
  station, police station, town hall, public library, sports hall; and a
  parish church (`landmark`).
- **Street and park:** fountain, playground, picnic table, planter, traffic
  signal, statue, newspaper kiosk, hedge; trees: English oak, lime, olive,
  Canary Island date palm, Lombardy poplar.

Each built-up zone has small and large models (from a small office or a
workshop to a courtyard block or a warehouse), so a plot of any size finds
one. Every model grows on some plot of each zone group it lists under the
default ruleset: the script runs the game's fit test (`PackBuildings.TryFit`
with parking, as `europe_workplaces.py` does) over every plot size, plus
attached plots cut to the model's width, refuses to write a model that fits
none, and `--list` prints the share of plot sizes each one grows on.
`EuropeCityPackTests` checks the size limits again. That is why the models
were cut down to what the zones allow (issue #30): wider than 20 m never
grows in a town centre (`mixed` plots are 8 to 20 m), wider than 40 m or
taller than 25 m never in `commercial`, a model using less than a quarter
of the floor area a plot allows never grows on it (so the kiosk is street
furniture and the workshop has an upper floor), and farmland lets a
building cover only 5 % of its plot. One exception remains: the 23-storey
office tower fits no zone of the default rules (none allows a mainly office
building over 25 m), so it does not grow until a high-rise business zone
exists.

`core.europe-construction` is the **site kit**: site cabin, portable
toilet, skip, tracked excavator, long-reach demolition excavator, concrete
mixer lorry, pallets of bricks, rebar and formwork, mobile crane, and the
slewing top of a tower crane (`tower-crane`: cab, 50 m lattice jib,
counter-jib with its counterweights, tower head, trolley and hook). They are
ordinary `prop` assets (they can be placed by hand too); the game draws them
on building and demolition sites, below. `SiteStages.KitAssets` names the
ones it uses and a test keeps the package in step.

Both packs come from one script:

```
python3 Tools/assets/europe_city.py [--list]
```

`EuropeCityPackTests` checks them like the starter assets: every asset
passes every check with no warning, buildings from 20 m² have a basement,
real sizes are spot-checked, and each package packs and reads back.

## The base game's road signs

`core.europe-signs` holds 43 vertical traffic signs after the 1968 Vienna
Convention, as most of Europe uses them, each on its own galvanised post:
warnings (red-bordered triangles: other danger, traffic signals, pedestrian
crossing, roundabout, bend), priority (give way, stop, priority road and its
end), prohibitions (red rings: speed limits from 20 to 120 km/h, no entry,
closed to all vehicles, no parking, no stopping, no left or right turn),
mandatory (blue discs: ahead only, turn left or right, keep right,
roundabout, footpath, cycle path) and information (blue squares: pedestrian
crossing, one-way street, parking, no through road). Sizes are the usual
ones for town streets: 600 mm discs, octagons, squares and diamonds, 900 mm
triangles, the bottom edge 2.2 m above the pavement. Each faces +Z, towards
the traffic it speaks to.

Four more stand where the player's junction settings put them
(`JunctionFurniturePresenter`, #563, #564): turning on red allowed (a green
arrow on a small black plate, `turn-on-red`, and `turn-on-red-lh` pointing
left where traffic keeps left), no turn on red (`no-turn-on-red`, a red light
over a turning arrow struck through in a red ring) and the bus gate of a
modal filter (`bus-gate`, a white bus on a blue disc).

The faces are flat coloured plates stacked a few millimetres apart (border,
fill, symbol), so they need no textures; digits and letters are drawn from
straight strokes, like a segment display. They are ordinary `prop` assets
(the props menu places them). Generated by `Tools/assets/europe_signs.py`
(sign colours are the `sign_*` materials in `lowpoly.py`); the sign designs
are public regulatory symbols, the models original work. Tests:
`EuropeSignsPackTests` (the checks pass, every family is there, heights and
sizes, the `.osmod` reads back).

## The base game's utility works, street blocks, transit stops, catenary and underground

- **`core.europe-utilities`** (`Tools/assets/europe_utilities.py`): a model
  for every utility facility the game builds (`UtilityCatalog`), each
  filling its facility's square site, the asset id being the facility id
  with dashes (`power.grid_hv` is `power-grid-hv`); three smaller facilities
  are drawn as `core.europe-starter`'s models instead, named by their
  `model` (#436): `power.substation_compact` (60/15 kV, 1 × 20 MVA) as
  `substation`, `power.transformer_compact` (250 kVA) as
  `compact-substation`, `water.pump_small` (50 L/s) as `pumping-station`. `UtilityView` draws them
  in place of the facility boxes; the utility map modes keep the coloured
  boxes, and a facility without a model stays a box. A drawn solar plant's
  service building is `power-solar-plant` (its panels and fence are drawn by
  `SolarPlantView`). The pack also has the 150 kV and 220 kV lattice pylons
  (`pylon-150kv`, 32 m; `pylon-220kv`, 40 m), in the style of
  `core.europe-starter`'s 132 kV and 400 kV ones. `UtilityView` stands every
  overhead line on models by voltage (`UtilityView.SupportOf`): the
  distribution pole below 60 kV, the 132 kV pylon for 60 kV, and the 150,
  220 and 400 kV pylons, turned along the line (to the bisector where two
  lines meet), the wires hanging from the conductor points of each model
  (the generator's `PYLON_CONDUCTORS`, printed by `--list`; keep the view's
  table in step); a box only while a model loads or where no pack has it.
  `EuropeUtilitiesPackTests` fails when a facility type has no model, or one
  that does not fit its site.
- **`core.europe-blocks`** (`Tools/assets/europe_blocks.py`): buildings that
  make a street: corner blocks, corner shops and a corner pub (left and right
  hands, a second street front on +X or -X), brick, Flemish and Lisbon
  terraces with end units in both hands, two semi-detached pairs (a whole
  pair per model, since one model stands on one plot), and mid-rise blocks
  with shops below. For shopping streets (the commercial zone, attached):
  corner shops (four storeys, shops all round the ground floor and the cut
  corner, offices and stockrooms above) and the shop at the end of a row (a
  shopfront, offices above, a windowed gable), both hands. These are type
  `commercial` with no flats, so they grow only in `commercial`: a town
  centre lets shops take at most 60 % of a building and the commercial zone
  lets homes take at most 20 %, so no one model suits both. The corner, end
  and middle units carry `placement`, so they grow on corner plots, at the
  ends of rows and between neighbours. The terrace end with a shop (four
  storeys, a shop below three floors of flats, both hands) is the row end
  of the town centre as well as of terraces: homes take three quarters of
  it, within the town centre's 90 % and the terraces' 70 %, where the
  brick terraces' ends, all homes, do not fit a town centre.
- **`core.europe-transit`** (`Tools/assets/europe_transit.py`): tram stop,
  metro entrance, small rail station, rail platform and canopy (20 m
  sections to repeat), bus interchange, taxi rank, bike-share dock and an
  underground mall's glazed stair pavilion (`mall-entrance`, 5 x 8 m, open at
  both ends, drawn by `MallPresenter` at each mall entrance, #572). +Z
  faces where the vehicles stop. The transit tools place stops from
  `TransportCatalog`, which does not list these yet; the props menu shows
  the `prop` ones. `Tools/assets/transit_lifts.py` adds the street lifts
  and funiculars, drawn by their views from the types' asset keys
  (`core.transport/transport/street-lifts.toml`, `funiculars.toml`): an
  iron lift tower in the style of around 1900 and a glass panoramic one,
  each built for one climb (`model_rise`, its upper landing above its foot,
  shaft on the origin, the footbridge leaving at +Z), the cabin (origin on
  its floor), a street and a hill funicular car and a station for each,
  used at either end (origin at rail level in the middle of the car or
  berth, +Z uphill, floors and treads level on the line's design gradient
  when tilted to the track: 18 % street, 40 % hill), all type `transport`.
  `Tools/assets/transit_lines.py` adds the cable cars and monorails, drawn
  by `RopewayView` and `MonorailView` from the types' asset ids
  (`cable-cars.toml`, `monorails.toml`): a 10-seat gondola and a 30-seat
  tricable cabin (type `prop`, drawn by the line, not bought; origin at the
  rope grip, the cabin hanging 4.4 m to its floor, +Z the way it travels,
  hanger and doors on its right, glTF -X); a gondola and a tricable station
  and tower, each built for its type's figures (station 36 x 14 m with the
  rope 6 m above its floor, 50 x 20 m with it at 8 m; the rope on the
  tower's sheaves or saddles 20 m and 40 m up at 5.5 m and 7 m gauge); a
  straddle and a suspended monorail car (type `prop`, one model a car;
  origin at the middle of the car on the beam's top or at the rail), a
  station for each (platforms 7.5 m up, 3.85 m either side of the line;
  70 m and 40 m long) and a pier for each, built with the running surface
  at the type's beam height (a straddle column with beam seats 8.5 m up, a
  suspended portal whose girder clears the bogies 2 m over the rail). The
  structures stand at a typical height and the views stand them where the
  rope or beam needs them, carrying masts, columns, lifts and stairs on
  down to the ground as boxes of the same section. Cabins and cars have a
  `line_livery` material (neutral grey in the file) that the views draw in
  the line's colour.
- **`core.europe-catenary`** (`Tools/assets/europe_catenary.py`): supports
  for traction wires, type `utility` like the power poles. Railway: single
  and twin cantilever masts, 2- and 4-track portals, and a tension mast that
  ends a wire section. Tram: centre and side poles. Trolleybus: a span-wire
  pole and a bracket pole. The wires run along X and each support's +Z
  faces the track it reaches over (turn the far-side copy 180°); the
  generator's `ATTACH` table, printed by `--list`, gives where each mast
  stands and where each wire hangs (rail contact wire 5.5 m, messenger
  6.7 m; tram 6 m; trolleybus 5.8 m, span-wire eye 7 m). The road wire
  presenter stands the span-wire pole along streets with trolleybus wires.
  On streets with tram wires only it stands a centre pole between two
  tracks on a reservation (a median, planting or buffer between them, or
  tram track of its own), otherwise a side pole at the kerb for each track;
  the arms are stretched or shortened along their length to reach the
  track (centre 0.75 to 1.5 times, side 0.6 to 1.6 times), and where they
  cannot reach, the span-wire poles and a span wire hold the tram wire.
  A street with trolleybus wires one way only (one wire pair) hangs them
  from bracket poles at the nearer kerb, the arm stretched 0.6 to 1.6
  times to reach the pair (#436). Railways (#436): a single track has the
  cantilever mast beside it; on the ground two tracks share a twin
  cantilever mast between them (stretched 0.8 to 1.5 times its 4.5 m, else
  the 2-track portal), three tracks the 2-track portal stretched over the
  outer two and four or more the 4-track portal (0.6 to 2.2 times); on a
  bridge each track keeps its mast on the parapet. Tension masts stand
  beside each track where a wire section ends: at the line's ends and
  junctions (nodes where other than two wired railway segments meet) and
  every 1 400 m along the line (`OverheadWirePresenter.TensionLength`,
  measured along the chain of segments).
- **`core.europe-underground`** (`Tools/assets/europe_underground.py`):
  chambers and fittings (sewer manhole, storm inspection chamber, road
  gully, water valve chamber and cover, gas valve pit, fire hydrant pillar
  and underground hydrant, cable joint bay, telecom chamber), y = 0 at the
  street surface with their pipe stubs along local Z, and 1 m pipe
  sections (water DN150, gas DN125, sewer DN300 and DN600, storm DN400, a
  power duct bank, a fibre duct) that are the same all along, so a run is
  one section stretched along the line (scale Z = length in metres, origin
  on the pipe's underside). Typical depths to the axis: sewer 2.75 m, storm
  1.5 m, water 1.2 m, gas 0.8 m, fibre 0.6 m. All are `prop` for now, so
  they show in the props menu until it can hide them; the underground view
  still draws its own pipes.

Each has a review page made from the generated models and tests like the
other packs (checks without warnings, sizes, the `.osmod` reads back).

## The base game's people, services, parks, waste, workplaces, ports, airports, railways and landmarks

- **`core.europe-people`** (`Tools/assets/europe_people.py`): 22 people at
  true size, all `prop`: 14 walkers (`walker-*`: adults of 1.55 to 1.90 m,
  a teenager, a child, an older man with a stick, people with a bag, a
  briefcase or a backpack, a parent with a pushchair, a wheelchair user),
  three cyclists (`rider-*`, modelled in the coordinates of
  `core.europe-vehicles/bicycle` and drawn at its origin), and people
  standing (`waiting-*`) or sitting on a 0.49 m bench seat (`seated-*`).
  Traffic draws pedestrians as any `walker-*` prop and cyclists as a
  `rider-*` on their bicycle, so a mod adds people by naming them that way;
  wheelchair users and pushchairs are each a quarter as likely. Their limbs
  walk and pedal (Moving parts, below). Props need a 0.3 m footing to pass
  the checks, so each person declares a token one. Waiting passengers and
  people on benches are not drawn yet.
- **`core.europe-services`** (`europe_services.py`): public services beside
  those of `core.europe-city`: secondary school, university faculty and
  research block, medical clinic, pharmacy, care home, post office,
  courthouse, prison, cemetery with chapel, a modern church, a small
  chapel, a mosque and a synagogue (generic, original), small and large fire
  stations (bay doors that rise, `door+y`) and police stations, and two
  ground heliports (#221: `heliport`, an air ambulance's, red; and
  `police-heliport`, blue): a raised 22 m pad with its touchdown circle and
  H, a hangar, a crew building, a fuel tank and a windsock. A
  `crematorium` (chapel of rest, low committal hall, a discreet flue), and
  civil protection's facilities: `emergency-shelter` (a two-level bunker
  32 x 22 m under a lawn, 8 m down, with its entrance pavilion, vents and
  sign: the model reaches below ground, declared as 2 basement levels and
  8.5 m; only the 3.5 m pavilion counts as its height), `warning-siren` (a
  10 m mast), `river-gauge` and `tide-gauge` (huts with a staff gauge or a
  radar arm; the water is on the front, +Z, side, and their bank or quay
  wall reaches a little below ground), `fire-watch-camera` (a 24 m lattice
  mast), `seismic-station`, `weather-radar` (a radome on a 26 m tower) and
  `civil-protection-centre` (operations building, three-bay garage whose
  doors rise, radio mast, helipad marking). Masts and towers declare enough
  storeys to stay under 9 m a storey. Type `service`, centred, front (+Z)
  to the street; `services/*.lua` maps them to their service types
  (docs/design/SERVICES.md), the unstaffed facilities with no jobs.
- **`core.europe-parks`** (`europe_parks.py`): playground (swings and a
  roundabout that move by day), football pitch, five-a-side cage,
  basketball and tennis courts, skate park, fountain, bandstand, allotments,
  pond, square paving (granite and Portuguese wave) and steps, park railing
  and gates (open by day), picnic table, and trees: lime, horse chestnut and
  cherry in summer, autumn and winter (cherry also in blossom), birch in
  autumn and winter, a row of cypresses, an old umbrella pine, an olive and
  two palms. The seasons of a species share one skeleton, as separate
  models, each a seasonal look (`season`, `variant_of`) of the summer tree
  (for the birch, `core.europe-starter`'s), so a placed tree turns with the
  year (see "Seasonal looks"); the looks themselves are not in the menu.
  And whole parks, one model each, that the park service types place
  (`services/parks.lua`, docs/design/SERVICES.md): a small park
  (`pocket-park`, 30 x 30 m), a town square (`town-square`, 40 x 30 m,
  with the fountain's jet) and a town park (`town-park`, 120 x 90 m, with a
  pond and groves). All `prop`.
- **`core.europe-waste`** (`europe_waste.py`): landfill, household recycling
  centre, materials recovery facility, transfer station, composting site and
  refuse depot (type `service`), and street containers (`prop`): bring banks
  for four waste streams, underground containers, wheelie and communal bins,
  a recycling litter bin, a clothes bank, a hooklift container. The refuse
  depot is the waste collection service (`services/waste.lua`, issue #283,
  docs/design/SERVICES.md "Garbage"); the other facilities wait for #284.
- **`core.europe-workplaces`** (`europe_workplaces.py`): growable
  workplaces: supermarket, retail park unit, service station, EV charging
  hub, two hotels, covered market, garden centre, a café row with flats
  above; small, mid-rise and headquarters offices and a coworking
  warehouse; three warehouses, a factory with chimneys, food plant, quarry
  and concrete plants, harbour warehouses; a look for each heavy industry
  of the economy (`core.economy/economy/goods.lua`), all current on the
  default start date: mine headframe, oil and gas wellsite
  (`oil-pumpjack`, whose three beam pumps nod, `beam-pump` and
  `pump-crank`), refinery, steel mill, chemical plant, paper mill,
  textile mill, car plant, sawmill and brickworks, their jobs the floor
  area over the industry's `floor_area_per_worker`; vineyard and winery,
  orchard, dairy, olive mill, polytunnels and livestock sheds. The
  generator runs the game's fit test (`PackBuildings.TryFit`, with parking)
  over every plot size of the default ruleset and refuses a model that fits
  none, so farm models are compact yards (farmland covers at most 5 % of a
  plot, at most 1000 m²). The largest heavy-industry plot (120 x 150 m)
  leaves 100 x 125 m inside its setbacks, of which 60 % may be built on and
  45 m high: the refinery and steel mill (96 x 104 m) and the car plant
  (75 x 88 m on two levels) are single-plot units of plants that are far
  bigger in life, and grow only on the largest plots. Of the industry
  looks only the textile mill and sawmill fit light industry too; the rest
  are too big or too tall for it, as their pollution class would keep their
  firms out of it anyway. Chimneys, vents and flares are named
  in `[animation-points]` for the planned smoke, steam and heat haze.
- **`core.europe-ports`**, **`core.europe-airports`**, **`core.europe-railways`**
  (`europe_ports.py`, `europe_airports.py`, `europe_railways.py`, sharing
  `infra.py`): quay sections, a ship-to-shore container crane and a harbour
  crane, container stacks, ferry terminal and linkspan, a passenger ferry
  pier (`ferry-pier`: a 16 m pontoon on guide piles, a gangway hinged at a
  3 m landing on the shore, a shelter; the ferry lines draw it at their own
  piers), a car ferry berth (`car-ferry-pier`: a 44 m two-lane linkspan
  with a footway climbing from a 3 m quay to the ro-pax's car deck 9 m up,
  a lifting gantry on two dolphins with the fenders the ship's stern lies
  against, and a 14 m shore apron with marshalling lanes, a ticket booth
  and a shelter; the car ferry lines draw it at their own piers), marina
  pontoons, lighthouse and bollards (quay edge along X, water on +Z; every
  asset with a `[port]` table, cranes and the ferry terminal included, is
  offered in the props menu, where port facilities are placed, and the
  harbour lighthouse is a landmark, placed from the landmarks menu, #436); two terminals,
  a hangar, a control tower, an airport fire station, a jet bridge, a
  windsock, an airship mooring mast (`airship-mast`: a lattice tower on a
  wheeled truck, its nose cup 12 m up facing +Z, inside a rail circle) and
  a 90 × 30 × 25 m airship hangar (`airship-hangar`, door at -Z), which the
  `air.airship-mast` sites draw, and stand, taxiway, runway and threshold pieces; a rail depot,
  goods shed, freight sidings, a level crossing with half barriers,
  signals, a signal gantry, a buffer stop, a footbridge and a signal box
  (track along X). Their cranes, barriers, hangar doors and windsock are
  named moving parts the game does not move yet (see Moving parts). The
  level crossing's two posts are nodes of their own (`crossing-post`, at
  the post's foot, the lights facing the approaching traffic), each with
  its `barrier` arm nested in it, both declared in `[animation]` parts:
  the game's level crossings and movable bridges draw one post and its
  arm at each barrier on their own roads, the arm turned up about its
  hinge as it rises and stretched to the road's width
  (`CrossingBarrierModel` in `LevelCrossingPresenter.cs`). The
  quay, cranes, ferry terminal, ferry piers, linkspan and marina carry a `[port]` table
  and work as port facilities when placed on the shore (issue #213, see
  "Ports and piers" above); the airport and railway pieces are not in
  play yet.
- **`core.europe-landmarks`** (`europe_landmarks.py`): fourteen original,
  generic landmarks for any map, placed by hand: gothic cathedral,
  romanesque church, ruined abbey, hilltop castle, town walls and gate,
  baroque palace, town hall with belfry, clock tower, triumphal arch, opera
  house, a 30 000-seat stadium, lighthouse on a headland, tower windmill
  (its sails turn, `rotor`) and war memorial. They stand for nothing real:
  none is unique or has a location.
- **Left-hand traffic.** Buses board on the kerb side, so
  `core.europe-vehicles` has each bus with doors twice: the base model with
  its doors on the right (-x in glTF) and an `-lh` version with them on the
  left (`city-bus-lh`, `articulated-bus-lh`, `electric-midibus-lh`,
  `trolleybus-lh`), with the same figures and role. `core.europe-signs` has
  `roundabout-lh` and `warning-roundabout-lh` (clockwise) and `keep-left`.
  An asset made for one side says so with `traffic_side = "right"` or
  `"left"`; its counterpart is the same id with or without `-lh`
  (`AssetCatalog.ForSide`). Traffic draws the version for the rules' road
  side, a line keeps its base vehicle (the `-lh` buses are not extra line
  types), and role picks leave out the other side's models. The props menu
  offers only the props that fit the road side (`roundabout` with right-hand
  traffic, `roundabout-lh` with left-hand), and lists them again when the
  side changes.

Each has a review page and tests like the other packs.

## The base game's creatures

`core.creatures` (`Tools/assets/creatures.py`) holds the giant monsters of
god mode's monster attack (issue #356, see "Giant-monster attack" in
[DISASTERS.md](design/DISASTERS.md)): for now one, the **Lodomar**
(`creature-lodomar`), the game's own original creature, a beast of
estuary mud 41 m tall and 127 m long with a ridge of basalt columns, four
barbels and three eyes that glow at night (`light_` material). It is a
`prop`, but props whose id starts with `creature-` are left out of the
props menu: the disaster draws them. Its front legs are `arm-l`/`arm-r`
and its hind legs `leg-l`/`leg-r` (Moving parts), swung at its own stride.
Symmetric across X, so the game's mirrored X does not change it. Tests:
`MonsterAttackTests`.

## The base game's landmarks

`core.landmarks-portugal` holds the first unique landmarks, each at its
real place. They are drawn by a script like the other base-game assets,
stylised and true to scale, from published measurements; what the sources
do not give (shaft diameters, the shape of the equipment head) is drawn in
the same style. Their description in the script lists the sources.

| Asset | Real structure | Height | Where |
| --- | --- | --- | --- |
| `monsanto-telecom-tower` | Torre de Telecomunicações de Monsanto, Lisbon (Altice) | 120 m: a 62 m concrete shaft and equipment head, a 14 m FM section added later, a 20 m triangular VHF tower, and a mast with the 1.65 m UHF sleeve. Designed in 1993 at 106 m | 38.7272065, −9.1890835; ground about 187 m above sea level |
| `monte-da-virgem-telecom-tower` | Torre de Telecomunicações do Monte da Virgem, Vila Nova de Gaia (Altice), the tallest structure in Portugal | 177 m: a 126 m concrete shaft with a viewing room 104 m up, and a 51 m steel mast. Built 1993 to 1995 | 41.11326, −8.59838; ground about 208 m |

The two look alike apart from their height, so one generator
(`transmitter_tower`) draws both from each tower's measurements: the
transmitter hall at the foot, the tapering concrete shaft, the equipment
head with its platforms and microwave link dishes, the steel lattice
sections with their FM and VHF panels, and the UHF sleeve in aviation red
and white with its light and lightning rod. The 177 m often quoted for
Monsanto is Monte da Virgem's height.

Both broadcast digital TV (one national multiplex), FM radio and mobile;
the ranges (Monsanto 60 km TV, 70 km radio; Monte da Virgem 80 km and
90 km; 6 km mobile) are game-design values for open ground, cut to the
radio horizon by the game. Transmitter powers are left out until a
reliable public source gives them.

The structures still to build, 100 of them from across Europe, are listed
in [LANDMARKS.md](LANDMARKS.md).

```
python3 Tools/assets/landmarks_portugal.py [--list]
```

`LandmarksPackTests` checks the pack (every check without a warning, the
heights, the positions, a real map of Lisbon placing Monsanto but not Gaia's
tower, packing) and the landmark, location and broadcast tables themselves.

`core.landmarks-uk` (`Tools/assets/landmarks_uk.py`, `UkLandmarksPackTests`)
holds the United Kingdom's, a pack of their own as LANDMARKS.md asks:

| Asset | Real structure | Size | Where |
| --- | --- | --- | --- |
| `tower-bridge` | Tower Bridge, London (1894), bascule and suspension bridge (#40) | 244 m between the abutments; towers 65 m above high water on piers in the Thames; a 61 m opening closed by two bascule leaves (8.6 m headroom shut, 42.5 m open, under the high-level walkways); 82.3 m side spans hung from curved lattice chains; blue and white steelwork | 51.5055166, −0.0753637, the middle of the opening where OSM's two bascule ways meet; heading 202.8°, from the north bank to the south |

Its heights are above the sea (`datum = "sea"`, high water taken as 3.3 m),
its road's limit is 20 mph (`[structure] road_speed_kmh = 32`) and its lamps
are `[lights]`. Its two leaves are moving parts, `bascule+z` and `bascule-z`
(each node on its hinge, the leaf reaching to the middle, its counterweighted
tail behind), driven by `bridge`, and its `[movable]` table makes the game
run it as a movable bridge (#39): ships taller than its headroom ask it to
open, the traffic across it waits at barriers while it is open, and the
leaves rise to 86°. Its axis comes from OpenStreetMap (the road's bearing
over the bridge and the outline's agree); the check against the piers in
elevation data, done for the 25 de Abril, is still to do.

```
python3 Tools/assets/landmarks_uk.py [--list]
```

**Movable structures** (#39). A structure asset whose span opens for boats
says so in a `[movable]` table (`MovableSpec`):

```toml
[movable]
kind = "bascule"            # bascule, swing or lift
span_m = 61.0               # the opening, along the road (the model's Z)
width_m = 18.0              # the deck's width: the lanes within it stop at the barriers
closed_clearance_m = 8.6    # headroom over the water shut
open_clearance_m = 42.5     # headroom open; 0 for unlimited
motion = 86.0               # a bascule's leaf angle, a swing's turn (degrees); a lift's rise (metres)
warning_s = 120             # lights and barriers before it moves
raise_s = 90                # seconds to open, and to shut
lower_s = 90
centre = [0.0, 13.5, 0.0]   # the middle of the opening on the road, model axes
```

Placed, it becomes a movable bridge like those the bridge tool builds (see
[ROADS.md](ROADS.md), "Movable bridges"): the road segments under its span
are its traffic and its boats' crossings, and a road's own movable span
under it (an OpenStreetMap bascule way) is taken as the asset's. Its moving
parts are driven by `bridge`, how open it is (each instance its own, found
by where it stands, `MovableBridgeParts`), with motions by node name:
`bascule+z` and `bascule-z` (a leaf reaching from its hinge towards +Z or
-Z, tipping up about X), `swingspan` (turns about Y), `liftspan` (rises).

## Building and demolition sites

Construction is placed instantly and takes realistic time (the ruleset's
`construction` days); demolition is ordered instantly and takes realistic
time too (its `demolition_*` days, see [RULESETS.md](RULESETS.md)). What a
site looks like is a pure function of its progress,
`Core/Zoning/SiteStages.cs`, so every machine draws the same site for the
same calendar time and the view keeps no state. It is redrawn once a
calendar day while there are sites.

**Building**, in phases whose length follows the building (digging grows
with basements, the frame and envelope with storeys):

| Phase | What shows |
| --- | --- |
| Set-up | Hoarding round the plot, site cabins and toilet, materials arriving |
| Excavation | Bare ground, an excavator, a spoil heap growing with the pit, a skip |
| Foundations | The slab cast back to front, a mixer lorry; the tower crane goes up |
| Structure | The concrete frame rises a storey at a time (slabs, columns, a core a storey ahead) inside scaffolding; a tower crane from four storeys or 12 m, a mobile crane below that |
| Envelope | The finished building (its model, or the generated one) appears inside the scaffolding |
| Finishing | Scaffolding and crane gone; fit-out and landscaping behind the hoarding |

**Demolition:**

| Phase | What shows |
| --- | --- |
| Strip-out | The building behind hoarding, wrapped in scaffolding and debris netting |
| Take-down | The frame comes down from the top a storey at a time, a long-reach demolition excavator works, the rubble heap grows |
| Clearance | Rubble carted away, basements broken out and the pit filled; then the plot is free |

A site abandoned part-built is demolished from what stands (only cleared
if nothing rose yet) in the share of the time its progress calls for.

Sites are saved with their buildings (section `zoning.buildings`, see
[SAVES.md](SAVES.md)): their start and end times, and for a demolition the
height that stood, so a loaded city's sites carry on at the same stage.

Sites near the camera are heard by day, with cranes and drills
([AUDIO.md](AUDIO.md) "Building sites").

Tower cranes are the only moving part: the jib slews back and forth, the
trolley runs along it and the hook rises and falls. That motion is
presentation only (frame time, no effect on the city). Hoarding,
scaffolding, netting, frame, rubble and the tower crane's lattice mast
(as tall as the building needs) are part of the building chunk meshes;
cabins and plant are the kit models above, instanced, and simply missing
if `core.europe-construction` is not loaded. The crane's top is the
`tower-crane` model, stood on the mast (boxes stand in while it loads or
without the package). `BuildingPresenter` moves its parts itself, by
their glTF nodes, declared in `[animation]` with the `use` driver so that
anything else drawing the model shows it at rest: `slewing` (the whole
top, turned about its node's origin, the mast's axis), `carriage` (inside
it: the trolley, run along the jib's +Z), `rope` (inside the carriage:
modelled 1 m long down from its node, stretched to the hook's depth) and
`hook` (inside the carriage, at the ropes' foot). Its `[animation-points]`
say where the axis is (`mast`), where the trolley is drawn (`trolley`) and
the furthest it runs (`jib-tip`), so a replacement model can have another
jib.

Code: `Core/Zoning/SiteStages.cs` (phases, what each shows, demolition
days), `UnderDemolition` in `Core/Zoning/Building.cs`,
`BuildingPlacement.Demolish` and `ConstructionSystem` in
`Simulation/Zoning/ZoningSystems.cs`, and `BuildingPresenter` /
`BuildingMeshBuilder.AddSite` in `Presentation/Buildings`. Tests:
`SiteStagesTests` (plain .NET) and `ZoningTests`.

## Asset animations

Assets will animate in three kinds. The first exists, and so do the first
moving parts of the second (wheels and doors, below); the rest is designed
here so that the asset format, the simulation and the view leave room for
it. All three follow the same rules: driven by
simulation state (never by chance in the view), so every player sees the
same city; cheap enough for thousands of buildings (state changes rebuild a
mesh or swap a material, per-frame motion only for a few nearby objects);
and optional for asset makers, with a generic fallback the game draws for
any asset.

**Lifecycle** (built, above): building and demolition sites. A community
asset gets them for free; later an asset may ship its own site stages
(for example a timber frame instead of concrete).

**Living** (planned): what an asset does while it is in use.

- Chimney smoke and steam (industry, heating plants), heat shimmer.
- Turning parts: fans, wind turbines, port and site cranes, a water wheel
  (vehicle wheels and doors are built: see Moving parts).
- Doors and roller shutters opening with opening hours, barriers at car
  parks, level crossings.
- Lit windows and signs by time of day and occupancy, from the
  simulation's hours (see [SKY.md](SKY.md)). Built for windows: on a
  building, materials named `window`, `glass`, `window_*` or `glass_*`
  light up at night, each window box on its own (no mask or UVs needed).
  Shop signs are materials named `fascia_*` (built, none in the base
  game's models yet); per-building occupancy is not in yet.
- Flags and awnings in the wind, trees swaying, fountains running,
  following the weather.
- Seasonal looks: leaves turning and falling, snow on roofs (with the
  weather's snow cover). Built (#387): see "Seasonal looks" below.

**Moving parts** (built): any model can have parts that move, found by
the name of their glTF node, so a model made in Blender only needs its
parts named. The part's mesh sits on that node, about the node's origin.

| Node name | Moves | Driven by |
|---|---|---|
| `wheel` (also `wheel.001`, `wheel_front`...) | Turns about its own X axis (the axle) through its origin, forwards as the vehicle goes forwards | The distance the vehicle has travelled; its radius is the mesh's half height |
| `door+z`, `door-z` | Slides by its own depth along +Z or -Z (a door leaf; two leaves make a double door) | Doors open over 1.5 s once a bus, trolleybus or tram has stopped, and are shut by the time it leaves (`ModelMotion.DoorOpening`) |
| `door+y` | Rises its own height (a sectional bay door) | Nothing yet (a fire station's engines leaving, when there is a fire service); shut |
| `leg-l`, `leg-r`, `arm-l`, `arm-r` | Swing about X at the hip or shoulder, left and right in opposite phase, arms against legs | Distance walked, one stride per 1.5 m, scaled by walking speed (`ModelMotion.SwingDegrees`) |
| `pedal-l`, `pedal-r` | A cyclist's legs rise and fall about the hip | Distance ridden, one pedal turn per 4.4 m |
| `swing` | A pendulum about X through its origin (the top bar), 25° each way | The movement clock, while the place is open (7:00 to 21:00) |
| `spin` | Turns about Y, a turn every 3.5 s | The movement clock, while the place is open |
| `gate-left`, `gate-right` | Hinged at the origin, turn 90° about Y, the two leaves opposite ways | Open by day, shut at night (`ModelMotion.PlaceOpen`) |
| `rotor` | Turns about Z (the shaft) through the hub, 12 turns a minute | The movement clock |
| `beam-pump` | A beam pump's walking beam nods about X through its origin (the bearing on the samson post), 18° either way, 8 strokes a minute: its -Z end (the horse's head) goes down as the +Z end goes up | The movement clock, day and night, when declared in `[animation]` parts (`"beam-pump:clock"`); each pump of a model at its own phase, from its node's X (`ModelMotion.PumpPhase`) |
| `pump-crank` | The pump's cranks and counterweights turn about X (the gearbox shaft), a turn a stroke; modelled pointing up (+Y), level towards +Z when the beam is level, at the top as the beam's +Z end is | As `beam-pump` (`"pump-crank:clock"`), at the phase of the beam at the same X |

`AssetModels.Draw` takes a `ModelPose` (distance travelled, doors open 0
to 1); a model without moving parts draws as before. The traffic view keeps
an odometer per vehicle for its wheels and draws buses and trams standing
at a stop, where they used to vanish while they dwelt. In
`core.europe-vehicles` every wheel turns (a lighter cross on each face
shows it) and the buses, trolleybuses, trams, metro and commuter cars have
sliding doors, flush with the side so the vehicles keep their legal width;
bus doors are on the right-hand side (-x in the generator, glTF), for
driving on the right. The generator refuses a door whose leaves would open
beyond the body. `-osmotiondemo` shows them all at rest and moving.
Not yet: rail vehicles do not run, so their doors open only in the demo.
Named in `core.europe-ports`, `-airports` and `-railways`: `boom`, `jib`,
`ramp`, `barrier` (hinge about the horizontal axis through the origin,
positive raises the tip), `slew` and `vane` (turn about Y), `trolley`
(slides along its boom; nested inside it) and `door+x`, `door-x` (slide
their own width along X). The port cranes' `boom`, `trolley`, `slew` and
`jib` move (see "Port cranes" below), and the level crossing's `barrier`
does at the game's own level crossings (drawn on their roads, not as a
placed model; see `core.europe-railways` above); the others are not moved yet.
Wind-driven parts (`vane`, `windsock`, flags, turbine rotors, windmill
sails) move when an asset declares them with the `wind` driver: see
"Wind-driven parts" below.

**Degradation**: what happens to an asset. Ageing and neglect (issue
#389), fire and flood (issue #391) are drawn.

- **Fire:** smoke and flames while a fire burns, then scorch marks, and a
  burnt-out shell if it is lost; renovation or rebuilding removes them.
  Done (`Core/Assets/DamageMarks.cs`, `Presentation/Buildings/DamageView.cs`,
  `Presentation/Assets/WeatheredMaterials.cs`, shader
  `Resources/Shaders/Flame.shader`), from the fire service's record
  (issue #288, docs/design/SERVICES.md "Fire": `BuildingFire`, its `State`
  and, while burning, `IntensityPercent`). While it burns, upright tongues
  of flame (additive, so they glow by day and night) flicker over its roof
  from one point on a house to five on a big block, taller and brighter the
  fiercer the fire, and thick dark smoke (`DamageMarks.FireSmoke`, drawn
  by the plume view like chimney smoke) rises and drifts on the wind.
  Once the fire has done a quarter of its damage, and after it is out,
  every material is blackened towards soot and dulled (scorched); a
  burnt-out shell is charred nearly black, its glass black (empty
  window holes), with no lit windows, lamps or signs. Like wear, the
  marks are copies of the materials, so alike buildings still draw in
  one batch. The flames follow the movement clock and the fire's
  intensity, never chance.
- **Flood:** from the flood damage record (issue #241,
  `FloodDamageSession`, `FloodDamageRecord`): while water stands in the
  building its walls are dark and wet up to the water line; once it has
  gone, mud and stains up to a darker tide line stay until the repair
  ends. The line stands at the deepest water the flood reached inside
  plus the doorstep (`FloodDamage.DoorstepMm`), never above the walls'
  top. Drawn as a band round the footprint's rectangle, a few centimetres
  proud of the walls (on a model narrower than its footprint, or a
  building with a cut outline, the band follows the rectangle).
- **Disasters (#360):** a building with a damage record
  (`CityDamage`, docs/design/DISASTERS.md "Damage") shows it until it is
  repaired: fire among the causes scorches it (a shell once destroyed),
  water leaves stains and a tide line higher the worse the damage
  (`DamageMarks.WithDisaster`); the worse of these and the building's
  own fire and flood marks shows. The view reads the records through
  `DamageView.Disasters` (by default `DisasterDamage.City`).
- An asset without `fire` in its `degradation` list is never scorched,
  without `flood` never stained; the flames and smoke of a fire burning
  now always show, since they are the event, not a mark.
  **Later:** a model's own `state:burnt` meshes, collapsed roofs and
  floors, smouldering after the fire, embers at night, firefighters'
  water jets, and mud on the pavement round a flooded building.
- **Ageing and weathering:** dirt and faded paint growing with the
  building's condition (`BuildingCondition`, which falls with age, vacancy
  and poor land; docs/design/LAND.md); renovation resets it. Done
  (`Core/Assets/Weathering.cs`, `Presentation/Assets/WeatheredMaterials.cs`):
  as new from 60 % up, then three steps of grime, at worn (below 60 %),
  derelict (below 30 %) and near the bottom (below 10 %). Each step fades
  every material towards its own grey and towards a sooty grey-brown, and
  dulls its shine, as a weathered copy of the material, so alike buildings
  still draw in one batch; works on package models and on the game's own
  building boxes alike. Lamps and signs keep their glow while lived in.
  **Later:** moss, patina on copper, rust on steel and streaks by texture
  (a weathering shader with per-instance amounts).
- **Neglect and abandonment:** an abandoned building's windows and shop
  front are boarded up (window glass, named as for lit windows, drawn as
  plywood), it looks at least derelict, and nothing in it lights up at
  night: no lit windows, lamps or signs (aviation beacons stay on). Done
  (same files). **Later:** graffiti, broken glass, an overgrown garden and
  finally a derelict shell.

An asset's `degradation` list (below) picks what it shows: without
`ageing` it stays clean, without `neglect` it is never boarded up. Windows
still go dark when nobody is inside, since that is not damage.

### Animation keys in asset.toml

An asset declares its living animations and damage states in two tables
of `asset.toml`. The game reads and writes them (`AssetAnimation`), the
asset checks look them over and the asset editor edits them; each effect
is drawn by its own view, which is not built yet for most of them (see
below). TOML in asset files has one level of tables, so the points are a
table of their own, `[animation-points]`, not `[animation.points]`.

```toml
[animation]
living = ["smoke:chimney-1", "steam:vent", "water:basin:hours"]  # effect:point[:driver]
parts = ["vane:wind", "shutter:hours", "boom:use", "leaves:season"]  # glTF node:driver
degradation = ["fire", "flood", "ageing"]  # damage states it shows; leave out for all, [] for none

[animation-points]
chimney-1 = [22.52, 38.6, -12.0]  # metres from the model's origin, model axes (+Y up, front +Z)
vent = [-4.0, 12.5, 3.0]
basin = [0.0, 0.6, 0.0]
```

- **`living`**: effects that come from a named point: `smoke`, `steam`,
  `water` (a fountain's jet, a weir) and `shimmer` (heat haze). Each names a
  key of `[animation-points]`, and may name a driver; without one, water
  runs in opening hours and the rest while the building is in use.
- **`parts`**: moving parts, the glTF node of that name (matched like
  moving parts below: `vane` also moves `vane.001` and `vane_left`) and the
  driver that moves it. A node with a built-in motion (`door+y`, `gate-left`,
  `swing`, `rotor`...) takes the driver's value as how open or how active
  it is; any other name (a vane, a shutter, a boom, a tree's crown) is
  moved by whatever its effect registers (`AnimatedParts.Register`) and
  stays still until then.
- **`degradation`**: the generic damage states it shows: `fire`, `flood`,
  `ageing`, `neglect`. Leave it out for all of them; `[]` for none (a
  monument kept pristine).

Drivers, each a value from 0 to 1 read from the simulation
(`AnimationInputs`), never from chance in the view:

| Driver | Value | For |
|---|---|---|
| `clock` | always 1; the movement clock gives the phase | sails, fans, a water wheel |
| `wind` | wind strength, calm to a gale | flags, windsocks, vanes, wind turbines, trees swaying (#383, #386) |
| `use` | how much the building is in use (occupancy, a plant working) | smoke and steam (#382), port and site cranes |
| `time` | the time of day, midnight to midnight | signs, clocks |
| `hours` | open (1) or shut (0), easing over two minutes at opening and closing; a building with a firm in it keeps that firm's hours, anything else 7:00 to 21:00 | shutters and doors (#384), barriers, fountains (#386) |
| `season` | the time of year from 1 January (half a year on south of the equator) | leaves turning, snow (#387) |
| `bridge` | how open the movable bridge the model stands for is, shut (0) to open (1), each instance its own | bascule leaves, swing and lift spans (#39) |

Unknown effects, drivers and damage states still load (a package made for
a newer game keeps working) and are written back as they were; the checks
warn about them, refuse an effect whose point is missing, and warn about a
part the model has no node for, a point outside the model, or a part listed
twice. In the editor's Animation section each key is a text box, one entry
per line (points as `name = x, y, z`; damage states as a list, empty for
all, `none` for none).

**Shutters and opening hours** (issue #384). A building's `hours` driver
comes from the real opening hours of the firm working in it
(`SiteOpenHours`, built from `EconomyWorld.Firms` and rebuilt once a
calendar day and whenever a firm is founded; with several firms, the most
open one); a building with no firm, a placed prop or a park keeps the
generic table (`ModelMotion.PlaceOpen`). It eases over two calendar
minutes (`SiteOpenHours.EaseMs`), and a firm an outage shuts today stays
shut. `BuildingPresenter` gives each model its premises
(`FirmSiteSlot`) only when the asset declares something driven by `hours`
(`Shutters.SiteFor`), and `Shutters.PoseFor` sets the driver. Parts named
`shutter` (`shutter.001`, `shutter_left`...) have a built-in mover: model
the shutter down (shut), with its node's origin at its top edge under the
roller box; open, it rolls up into the box (scaled towards the origin,
leaving 4 % showing), and comes down again at closing:

```toml
[animation]
parts = ["shutter:hours", "door+z:hours"]
```

Lit shop windows and signs can read the same value with
`Shutters.OpenNow(siteId, calendarMs, fallback)`; the window glow is still
drawn for every building at once (one material per use), so per-building
shop lights are left for when the glow takes a per-instance value.

**The runtime hook.** `ModelPose` carries the drivers' values
(`ModelPose.Drivers`; `ModelPose.Standing` fills them from the calendar,
with the wind's strength from the weather (`WindField.Now`) and every
building in use until buildings have occupancy; a view passes its own with
`WithDrivers`).
`AssetModels` marks each mesh under a declared part with its driver, and
`AnimatedParts.Move` turns the value into the part's motion when it is
drawn. `AnimatedParts.Effects` lists an asset's effects for a pose, each
with its point in the world and its strength, for the smoke, steam and
water views to draw. A declared part nested in another declared part (a
jib inside its slew) also keeps that outer part's name and node frame
(`AssetModel.Part.OuterNode`, `OuterPivot`), so a view can move it with
its outer part; the crane view does. Still to do, in its own issue: damage
states (#389).

**Port cranes** (#390). Cranes declare their moving parts with the `use`
driver, and move while ships are worked (`CraneParts`, called by
`AssetModels.Draw` with the instance's world matrix; the arithmetic is
`CraneMotion`, pure and tested in plain .NET):

```toml
[animation]
parts = ["boom:use", "trolley:use"]  # container crane; a harbour crane: ["slew:use", "jib:use"]
```

| Node name | Moves |
|---|---|
| `boom` | A container crane's boom, modelled level, hinged at its node's origin: raised 80° when the crane is idle, lowered as work starts |
| `trolley` | Along its boom's +Z (model it 18 m out from the hinge), only once the boom is down: out over the ship to a row across its beam (6 to 30 m from the hinge), a pause to pick up the box, back over a lane under the portal (8 to 24 m behind the hinge), a pause to set it down, about 72 s a move, a different row and lane each time; at the end of work it parks 6 m behind the hinge, on the fixed backreach, before the boom rises |
| `slew` | A harbour crane's superstructure, about Y through its origin: from the ship (the jib out over a hatch, within 20° of as drawn) to the quay behind it (150° to 200°) and back, about 90 s a lift; idle, parked at 90° (along the quay) |
| `jib` | Luffs about X at its foot (model it at 50°): out to 28° to 45° over the ship, in to 55° to 70° over the quay, raised to 80° when idle; inside a `slew`, it turns with it |

How hard a crane works (0 idle to 1) is its driver, or what the port says
for the place it stands (`CraneParts.Source`, a callback from world x, z
to the work there: whether a ship is being worked at that berth; set by
the ports of issue #213). Until a source knows, a crane drawn with `ModelPose.Standing`
works all the time, like every building is in use. The value eases over 40
seconds of the movement clock (`CraneMotion.Ease`), so a ship berthing
brings the boom down and then starts the trolley, and its sailing parks the
trolley and raises the boom. Each crane has its own phase and a slightly
different cycle from where it stands, so cranes along a quay do not move in
step. Like the other moving parts they follow the movement clock: still
while paused, quicker at high speed. Presentation only: nothing is saved.
Not yet: the hoist (the spreader and hook keep their height; they would
need a node of their own), containers carried, the crane travelling along
its rails, and the trolley passing through the portal beam over the
waterside legs (the base model has no gap for it).

**Wind-driven parts** (#383). Parts declared with the `wind` driver whose
node is named below move with the weather's wind (`WindParts`, called by
`AssetModels.Draw` with the instance's world matrix, since they need the
wind's direction in the model). Model them as if the wind blew from the
front (+Z in glTF): a vane's arrow and a rotor's face point +Z, a flag or
windsock streams towards -Z from its node's origin (the pole or ring).

| Node name | Moves |
|---|---|
| `vane`, `weathervane` | Turns about Y through its origin to point into the wind |
| `windsock` | Turns downwind about its origin; hangs down in a calm (80°), straight out from a fresh breeze (about 7 m/s), swinging a little |
| `flag`, `banner`, `pennant` | Like a windsock, and flaps: wide and lazy in a light wind, quick and tight in a strong one |
| `awning` | Ripples a few degrees about X (its hinge) |
| `sail` | A boat's or a shade sail: luffs a few degrees about Y (its mast) |
| `rotor`, `blades` | A wind turbine's: turns into the wind about the model's vertical axis through its origin (the tower), and about its own Z by the wind at an 80 m hub: still below 3 m/s, up to 15 turns a minute from 12 m/s, feathered (still) from 25 m/s |
| `sails` | A windmill's: faces the wind like a rotor; still in a calm, 4 to 15 turns a minute, furled in a gale |
| `nacelle`, `cap` | A turbine's or windmill's head: turns into the wind about the tower, like the rotor |

A `rotor` with any other driver keeps the built-in 12 turns a minute.
Any other node with the `wind` driver (a tree's crown) sways like a tree
(below) unless a view registers a mover for its name with
`AnimatedParts.Register`; a view that registers one of the names above
takes it over too. The direction eases over about four seconds of the
movement clock; rotor angles and flapping are summed frame by frame, so a
change of wind never jumps a blade, and each instance is offset by where it
stands so a wind farm does not turn in step. All of it reads the weather
only (`WindField`, see [SKY.md](SKY.md)); nothing is saved or fed back.
Not yet: real cloth (flags are rigid and turn as a whole).

**Trees swaying** (#386). Trees bend in the wind as a whole, a cheap
transform sway: a shear about the model's origin (its foot), so the trunk
stays planted, the top moves most, and it costs one matrix per instance
with GPU instancing kept (`WindSway`, from `AssetModels.Draw`; the
arithmetic is `LivingMotion.Sway`). A prop is a tree when its id is `tree`
or starts `tree-`, or its icon is `trees`, `tree-pine`, `tree-deciduous`,
`tree-palm` or `palmtree`, and it declares no `[animation]` parts: it needs
no key in asset.toml. A tree that declares parts sways only the parts it
gives the `wind` driver (`parts = ["crown:wind"]`), bent about the model's
origin as if the whole tree leant. Still in a calm; a gentle to-and-fro in
a breeze; a steady lean downwind (about 0.5 m at the top of a 16 m tree)
with a stronger sway in a gale; slow gusts swell and fade it. The strength
is the pose's `wind` driver, the direction the weather's
(`WindField.Now`). Gusts cross the city downwind at 7 m/s and every tree
has a small delay of its own from where it stands, so a row of trees ripples
rather than moving in step. Vertex sway in a shader (leaves fluttering,
branches bending separately) would need the trees' own material, and is
not done.

**Fountains** (#386). Every `water` effect of an asset drawn through
`AssetModels.Draw` throws a jet of drops from its point (`FountainView`,
drops from `LivingMotion.JetDrop`): up to 1.8 m above the nozzle, falling
back 0.9 m below it in a ring within a metre, each of its 48 drops on its
own phase of the arc, so the jet is a steady stream. The driver's value
(`hours` by default: 7:00 to 21:00 for a placed prop, easing at opening
and closing) makes it lower and thinner as it starts and stops, and off
while shut; the wind blows the water downwind. Drops are small lit
octahedra, instanced, worked out from the movement clock each frame, so
nothing is kept or saved; they are drawn within 700 m of the camera, at
most 12,000 a frame, nearest jets first. Both base-game fountains
(core.europe-city and core.europe-parks) declare one:

```toml
[animation]
living = ["water:jet:hours"]

[animation-points]
jet = [0.0, 2.6, 0.0]  # the nozzle, metres from the model's origin
```

Not yet: a weir's sheet of water, ripples on the basin, splash sound.

**Smoke and steam** (#382). Every `smoke` and `steam` effect of an asset
drawn through `AssetModels.Draw` with a pose gives off a plume of soft,
camera-facing puffs (`PlumeView`, shader `Resources/Shaders/Plume`). Each
puff's place in its life comes from the movement clock and a seed fixed by
the point's position (`Plumes.At`), so nothing is kept between frames,
saved or pooled, and neighbouring chimneys puff out of step. Smoke is grey,
slow and lingers about ten seconds; steam is white, rises faster and clears
in six. The driver (`use` by default) thins the plume: at 0 nothing shows,
weakly used buildings let out fewer, fainter puffs. The wind
(`WindField.Now`, with its gusts and veering) carries the puffs downwind,
further and laid lower the stronger it blows; in a calm they drift
slowly south. Plumes show in full within 700 m of the
camera and fade out by 2.6 km; at most 6,000 puffs are drawn a frame,
nearest plumes first. Shimmer (heat haze) is not drawn yet. Like the
other moving parts, plumes follow the movement clock, so they stop while
the game is paused and hurry at high speed.

A model may also carry glTF animations or extra meshes named after a
state (`state:burnt`, `state:derelict`) for makers who want their own; the
game would use the generic effect where an asset has none (not read
yet). The generic effects read per-building state that the simulation
keeps: the fire record (`BuildingFire`, issue #288), the flood damage
record (issue #241), disaster damage records (#360), the condition and
vacancy (`BuildingCondition`).

### Seasonal looks

Trees (or any asset) can change with the time of year (#387). Each look
is an asset of its own, with its own model, that names the asset it is a
look of and the season it is for:

```toml
id = "tree-lime-autumn"
season = "autumn"          # spring, summer, autumn or winter
variant_of = "tree-lime"   # an id in this package, or a full id: "core.europe-starter/tree-birch"
```

Placed, the base asset (`tree-lime`) is drawn as the look for the day; a
season with no look shows the base itself (the summer look, unless a
variant claims summer), so an evergreen needs none and a lime with no
blossom stays in leaf in spring. The looks are not offered in the menus
(`AssetCatalog.Props` leaves them out; `AssetCatalog.Seasons` maps each
base to its looks), but a saved game that placed one keeps it, and it
turns with the seasons too. A look whose base is not loaded, or whose
season the game does not know, is an ordinary asset; the checks warn about
a `season` without `variant_of` and the other way round.

When each look shows (`SeasonalLooks.LookOn`) follows a deciduous tree in
temperate Europe, not the astronomical seasons: bare from mid-November to
the end of March, in blossom in April, in leaf from May, turning in
October, half a year on south of the equator. The map's climate moves
these dates by about 2.5 days a degree of its coldest month's mean above
3 °C (`ClimateShiftDays`: Lisbon's trees are bare three weeks less, Oslo's
a fortnight and more longer), a tropical climate (coldest month 18 °C or
more) keeps the summer look, and each tree is up to six days early or late
by where it stands, so a park turns over a fortnight. The view reads the
day the sky shows, so photo mode's day of the year changes the trees as
well. Presentation only (`SeasonalModels.Pick`, called by
`AssetModels.Draw`): nothing is saved, and the simulation never sees which
look is drawn. A look's model loads the first time it is wanted; until it
is ready the tree keeps the look it had.

**Snow on roofs.** While snow lies (the weather's snow cover, as on the
terrain, patchy where it is thin) or a model stands above the snow line,
snow is drawn over every upward face of buildings, props and trees, roofs
up to about 55°, by the `SnowCover` shader (`Resources/Shaders`), the same
mesh drawn again blended on top. Walls, glass, water, lamps, cut-out
materials, vehicles and people get none. It costs nothing without snow:
the overlay is not drawn at all. An asset needs nothing for it. Not yet:
snow as its own look of a model (`state:snow`), icicles, and snow that
melts off heated roofs first.

## The manifest and achievements

The editor writes `manifest.toml` through `ModManifestDraft`, and validates
it by reading it back with the game's `ModManifest.Parse`. It sets
`kind = ["assets"]`.

There is no achievements flag in a manifest, by design ([MODDING.md](MODDING.md)):
each achievement declares which kinds of packages it allows. The editor
says so next to the trophy icon: an asset package counts for every
achievement that allows asset packages.

## Code

| File | What |
| --- | --- |
| `Core/Assets/AssetDefinition.cs` | The schema, `Parse`, `ToToml`, `ReadAll(package)` |
| `Core/Assets/AssetCatalog.cs` | The assets of a game's packages, keys and lookups |
| `Core/Assets/AssetAvailability.cs` | What the calendar offers on a date (`available`, `discontinued`), and the hook for override rules |
| `Core/Assets/AssetDateOverrides.cs` | Overriding dates: policy, cheat, scenario, mod and achievement overrides, who may say what, their order and lifecycle |
| `Core/Zoning/PackBuildings.cs` | Which models fit a plot, and the building they make |
| `Simulation/Assets/PlacedAssets.cs` | Hand-placed props: component, add and remove, save section |
| `Commands/AssetCommands.cs` | `PlaceAssetsCommand`, `RemovePlacedAssetsCommand`, `ClearPlacedAssetsCommand` |
| `Presentation/Assets/AssetModels.cs` | Loading models from packages and drawing them, instanced, in batches of one 256 m map chunk each, skipping batches out of every camera's view (with room for their shadows); `ModelSet` keeps the still parts of instances that stand for many frames in cached batches and poses only the moving parts each frame (#555) |
| `Tests/EditMode/CoreAssetUseTests.cs` | Every core asset is used (grown, chosen by its tables, named by code or content) or listed as props-menu-only or not placed yet (#436) |
| `Presentation/Assets/PlacedAssetPresenter.cs` | Draws the placed props |
| `Presentation/Tools/PropTool.cs`, `UI/Hud/PropsHud.cs` | The props tool, its menu and console commands |
| `Tests/EditMode/AssetCatalogTests.cs`, `PackAssetsInGameTests.cs` | The catalog, fitting models to plots, placing and saving props |
| `Core/Assets/GltfInfo.cs` | Size, triangles, files and extensions of a `.glb`/`.gltf` without loading it; throws only `FormatException`, and walks the nodes with an explicit stack and a budget of `MaxVisits` (200,000) nodes and parts, so repeated children or a 100,000-node chain neither hang nor overflow (`Tests/EditMode/ParserFuzzTests.cs`) |
| `Core/Assets/JsonLite.cs` | The JSON reader `GltfInfo` uses |
| `Core/Assets/AssetChecks.cs` | The checks above |
| `Core/Assets/AssetAnimation.cs` | `[animation]` and `[animation-points]`: effects, driven parts, points, damage states; the drivers' values (`AnimationInputs`) |
| `Presentation/Assets/AnimatedParts.cs` | The runtime hook: moves a declared part by its driver, lists effects to draw, movers that effects register |
| `Core/Assets/CraneMotion.cs` | Port cranes at work: boom, trolley, slew and jib from the work, the clock and the crane's phase; easing the work |
| `Presentation/Assets/CraneParts.cs` | Poses the cranes' parts when drawn; the port's hook for whether a ship is being worked (`Source`) |
| `Tests/EditMode/CraneMotionTests.cs` | The cranes' arithmetic and the base game's cranes declaring their parts (plain .NET) |
| `Core/Assets/Plumes.cs` | Smoke and steam plumes: each puff's place, size and opacity from the clock, use and wind; fading with distance |
| `Presentation/Assets/PlumeView.cs` | Draws the plumes of the assets drawn this frame, instanced (`Resources/Shaders/Plume.shader`) |
| `Tests/EditMode/PlumesTests.cs` | The plumes' arithmetic (plain .NET) |
| `Tests/EditMode/AssetAnimationTests.cs` | Reading, writing, checking and editing the animation keys; the drivers' values |
| `Core/Assets/VehicleSpec.cs` | Vehicle performance, capacity detail, energy, emissions and costs; defaults by role |
| `Core/Assets/VehicleEconomics.cs` | Integer value, maintenance, wear, failure odds, energy and dwell of a vehicle |
| `Core/Assets/AssetPackageFolder.cs` | Import a model, read and write a package folder, check, pack |
| `Core/Modding/ModManifestDraft.cs`, `TomlWriter.cs` | Writing manifests and TOML the game reads |
| `AssetEditor/AssetEditorApp.cs` | The editor's screens |
| `AssetEditor/AssetPreview.cs` | The 3D view (glTFast) |
| `AssetEditor/FileBrowser.cs` | File and folder picker |
| `Editor/AssetEditorBuild.cs` | Scene and the Windows, Linux and macOS player builds |
| `Core/Assets/AssetEditorPlatform.cs` | What differs per system: build paths, Documents, the file browser's top folders, the game's data folder |
| `Tests/EditMode/AssetEditorTests.cs` | Schema, measuring, checks and packing |
| `Tests/EditMode/AssetEditorPlatformTests.cs` | The per-system rules (plain .NET) |
| `Tests/EditMode/EuropeStarterPackTests.cs` | The base game's starter assets pass every check |
| `Tests/EditMode/EuropeVehiclesPackTests.cs` | The base game's vehicles pass every check and have plausible figures |
| `Tests/EditMode/CountryVehiclesPackTests.cs` | The rolling stock packs by country pass every check, carry their route figures and run on lines as whole trains |
| `Tests/EditMode/BasePackDatesTests.cs` | The base packs' dates leave every zone, row place (in each zone of attached buildings, by the game's fit test) and vehicle role offered on the default start date |
| `Tests/EditMode/VehicleSpecTests.cs` | Vehicle tables, defaults, checks and the ageing arithmetic |
| `Tests/EditMode/EuropeCityPackTests.cs` | The city assets and the site kit pass every check |
| `Core/Zoning/SiteStages.cs` | The stages of building and demolition sites |
| `Tests/EditMode/SiteStagesTests.cs` | Site stages and demolition days (plain .NET) |
| `Core/Assets/AssetLandmark.cs` | `AssetLocation` (real-world position, projection onto a map) and `BroadcastSpec` (TV, radio and mobile services, radio horizon) |
| `UI/GameFlow.cs` | `PlaceRealWorldAssets`: a new game on a real map places the landmarks that stand on it |
| `Tests/EditMode/LandmarksPackTests.cs` | The Portuguese landmarks, unique placement data, locations, coverage and their checks |
| `Tools/assets/` | The generators of `core.europe-starter`, `core.europe-vehicles`, `core.europe-city`, `core.europe-construction`, `core.europe-signs`, `core.europe-utilities`, `core.europe-blocks`, `core.europe-transit`, `core.europe-catenary`, `core.europe-underground`, `core.europe-people`, `core.europe-services`, `core.europe-parks`, `core.europe-waste`, `core.europe-workplaces`, `core.europe-ports`, `core.europe-airports`, `core.europe-railways`, `core.europe-landmarks`, `core.landmarks-portugal` and `core.landmarks-uk` |

glTF models load through Unity's glTFast package (Apache-2.0). Its URP
shader graphs are added to the always-included shaders for the asset
editor's build only.
