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
   play icon then copies it into the game's content folder (`Mods` on
   disk); switch it on in the main menu's Content page.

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
| `icon` | Optional: the pictogram the game's menus show for it, a [Lucide](https://lucide.dev) icon name such as `trees` or `lamp`. The game draws only the icons it carries (`UI/Common/LucideIcons.cs`); any other name falls back to a generic one |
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
  track, see the rail presets).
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
reliability. The asset editor shows these checks but does not edit the
fields yet: write them in `asset.toml`.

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
speeds become the lanes' limits when traffic runs across a structure asset
(#34); until then they are its data. A structure with `datum = "sea"`
stands on the map's sea level instead of on the ground under its origin
(`StructureSpec.BaseHeight`): a bridge's origin is over a river bed and a
viaduct's over a slope, and two assets that meet, such as the 25 de Abril
bridge and its north viaduct, must stand at one level.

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
(`PlaceAssetsCommand`); the menu lists the `prop` type. Placed assets are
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

**For later work.** Policies do not exist yet as a system: when one bans
or keeps assets, enacting it issues `SetAssetDateOverridesCommand(Policy,
id, lines)` and repealing it `RemoveAssetDateOverridesCommand`. The console
and the UI do not list overrides yet.

**For other systems** (car parks, depots, stations): `AssetModels.Draw(fullId
or key, position, yaw)` draws any asset's model for the frame and returns
false until it has loaded; `AssetModels.YawOf(forward)` turns a ground
direction into the yaw that faces the model's front along it;
`AssetCatalog.Current.Find(fullId)` gives its definition.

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
| `transport` | Negative spaces, levels or bays, or parking spaces on no level | Under 20 m² of floor a parking space, under 45 m² a bus bay, or under 135 m² a tram bay |
| `landmark` | A unique growable building or vehicle | |
| `dates` | (an unreadable `available` or `discontinued` stops the file loading) | `discontinued` is before `available` |
| `location` | Latitude or longitude off the Earth, a heading outside 0 to 360, or a vehicle with a location | A location on an asset that is not unique |
| `broadcast` | Negative figures, no antenna height, no service, or a service with no range | Antennas above the model's top, or a range beyond the radio horizon from a 500 m hill |
| `vehicle` | A vehicle with no mode (an unreadable file), a top speed outside 1 to 1 200 km/h, or negative passengers, cargo or other figures | |
| `vehicle-capacity`, `vehicle-performance`, `vehicle-energy`, `vehicle-costs` | Implausible or inconsistent vehicle figures (see "Vehicles" above); a source the mode cannot use or a hybrid without a second source is an error | |
| `manifest` | The manifest would not load (id, version, ranges), uses the `core.` prefix, conflicts with itself or lists a package twice | |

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
four models, that every place in a row (`placement`) is still filled, and that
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

`core.europe-vehicles` holds 38 generic European vehicles, none copying a
real make: hatchback, saloon, estate, taxi, police car, panel van, rigid and
articulated lorries, city, articulated and trolley buses, a battery-electric
midibus (8.5 m) and minibus (7 m) for low-demand lines and outlying
neighbourhoods, coach, fire engine, ambulance, refuse lorry, bicycle and
motorcycle; the long modern tram and three single-car heritage-style trams
(a two-axle heritage tram, a compact metre-gauge hill tram for steep, tight
old-town streets, and a 14 m double-ended streetcar on two bogies), metro car, commuter
train car, high-speed power car and coach, electric locomotive, container,
tank and hopper wagons; ro-pax ferry, container feeder ship and fishing
trawler; narrow-body airliner, regional turboprop, helicopter and hot-air
balloon. Sizes follow typical European dimensions and EU road limits (2.55 m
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
mixer lorry, pallets of bricks, rebar and formwork, mobile crane. They are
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

`core.europe-signs` holds 36 vertical traffic signs after the 1968 Vienna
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
  with dashes (`power.grid_hv` is `power-grid-hv`). `UtilityView` draws them
  in place of the facility boxes; the utility map modes keep the coloured
  boxes, and a facility without a model stays a box. `EuropeUtilitiesPackTests`
  fails when a facility type has no model, or one that does not fit its site.
- **`core.europe-blocks`** (`Tools/assets/europe_blocks.py`): buildings that
  make a street: corner blocks, corner shops and a corner pub (left and right
  hands, a second street front on +X or -X), brick, Flemish and Lisbon
  terraces with end units in both hands, two semi-detached pairs (a whole
  pair per model, since one model stands on one plot), and mid-rise blocks
  with shops below. The corner, end and middle units carry `placement`, so
  they grow on corner plots, at the ends of rows and between neighbours.
- **`core.europe-transit`** (`Tools/assets/europe_transit.py`): tram stop,
  metro entrance, small rail station, rail platform and canopy (20 m
  sections to repeat), bus interchange, taxi rank and bike-share dock. +Z
  faces where the vehicles stop. The transit tools place stops from
  `TransportCatalog`, which does not list these yet; the props menu shows
  the `prop` ones.
- **`core.europe-catenary`** (`Tools/assets/europe_catenary.py`): supports
  for traction wires, type `utility` like the power poles. Railway: single
  and twin cantilever masts, 2- and 4-track portals, and a tension mast that
  ends a wire section. Tram: centre and side poles. Trolleybus: a span-wire
  pole and a bracket pole. The wires run along X and each support's +Z
  faces the track it reaches over (turn the far-side copy 180°); the
  generator's `ATTACH` table, printed by `--list`, gives where each mast
  stands and where each wire hangs (rail contact wire 5.5 m, messenger
  6.7 m; tram 6 m; trolleybus 5.8 m, span-wire eye 7 m). The road wire
  presenter stands the span-wire pole along streets with tram or
  trolleybus wires; railways have no catenary yet, as they cannot be built.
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
  stations (bay doors that rise, `door+y`) and police stations. Type
  `service`, centred, front (+Z) to the street. Nothing maps them to service
  coverage yet.
- **`core.europe-parks`** (`europe_parks.py`): playground (swings and a
  roundabout that move by day), football pitch, five-a-side cage,
  basketball and tennis courts, skate park, fountain, bandstand, allotments,
  pond, square paving (granite and Portuguese wave) and steps, park railing
  and gates (open by day), picnic table, and trees: lime, horse chestnut and
  cherry in summer, autumn and winter (cherry also in blossom), birch in
  autumn and winter, a row of cypresses, an old umbrella pine, an olive and
  two palms. The seasons of a species share one skeleton, as separate
  models; the game cannot swap them by season yet (it would need `season`
  and `variant_of` keys). All `prop`.
- **`core.europe-waste`** (`europe_waste.py`): landfill, household recycling
  centre, materials recovery facility, transfer station, composting site and
  refuse depot (type `service`), and street containers (`prop`): bring banks
  for four waste streams, underground containers, wheelie and communal bins,
  a recycling litter bin, a clothes bank, a hooklift container. The game has
  no waste service yet.
- **`core.europe-workplaces`** (`europe_workplaces.py`): growable
  workplaces: supermarket, retail park unit, service station, EV charging
  hub, two hotels, covered market, garden centre, a café row with flats
  above; small, mid-rise and headquarters offices and a coworking
  warehouse; three warehouses, a factory with chimneys, food plant, quarry
  and concrete plants, harbour warehouses; vineyard and winery, orchard,
  dairy, olive mill and polytunnels. The generator runs the game's fit test
  (`PackBuildings.TryFit`, with parking) over every plot size of the default
  ruleset and refuses a model that fits none, so farm models are compact
  yards (farmland covers at most 5 % of a plot). Chimneys and vents are
  named in `[animation-points]` for the planned smoke.
- **`core.europe-ports`**, **`core.europe-airports`**, **`core.europe-railways`**
  (`europe_ports.py`, `europe_airports.py`, `europe_railways.py`, sharing
  `infra.py`): quay sections, a ship-to-shore container crane and a harbour
  crane, container stacks, ferry terminal and linkspan, marina pontoons,
  lighthouse and bollards (quay edge along X, water on +Z); two terminals,
  a hangar, a control tower, an airport fire station, a jet bridge, a
  windsock, and stand, taxiway, runway and threshold pieces; a rail depot,
  goods shed, freight sidings, a level crossing with half barriers,
  signals, a signal gantry, a buffer stop, a footbridge and a signal box
  (track along X). Their cranes, barriers, hangar doors and windsock are
  named moving parts the game does not move yet (see Moving parts). Nothing
  places them: there are no ports, airports or railways in play yet.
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

Tower cranes are the only moving part: the jib slews back and forth, the
trolley runs along it and the hook rises and falls. That motion is
presentation only (frame time, no effect on the city). Hoarding,
scaffolding, netting, frame and rubble are part of the building chunk
meshes; cabins and plant are the kit models above, instanced, and simply
missing if `core.europe-construction` is not loaded.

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
  weather's snow cover).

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
Named in `core.europe-ports`, `-airports` and `-railways` but not moved
yet (no port, airport or railway runs): `boom`, `jib`, `ramp`, `barrier`
(hinge about the horizontal axis through the origin, positive raises the
tip), `slew` and `vane` (turn about Y), `trolley` (slides along its boom;
nested inside it) and `door+x`, `door-x` (slide their own width along X).
The wind does not turn sails or windsocks yet: there is no wind in the
weather.

**Degradation** (planned): what happens to an asset.

- **Fire:** smoke and flames while a fire burns (from the fire service and
  disaster systems), then scorch marks, and a burnt-out shell if it is
  lost; repair or demolition removes them.
- **Flood:** the water line on walls while flooded, then stains and mud
  until cleaned (from the water and disaster systems).
- **Ageing and weathering:** dirt, faded paint, moss, patina on copper,
  rust on steel, growing slowly with the building's age and upkeep;
  renovation resets it.
- **Neglect and abandonment:** boarded windows, graffiti, broken glass,
  an overgrown garden and finally a derelict shell, from vacancy, the
  housing market and upkeep.

How assets will declare them, so the format can grow without breaking
packages (not read by the game yet; planned keys):

```toml
[animation]
living = ["smoke:chimney", "lights:windows"]   # generic effects at named points
degradation = ["fire", "flood", "ageing"]       # which generic states it shows (default: all)

[animation-points]
chimney = [4.0, 34.6, -14.0]                    # model-space anchor points, metres
```

A model may also carry glTF animations or extra meshes named after a
state (`state:burnt`, `state:derelict`) for makers who want their own; the
game would use the generic effect where an asset has none. The simulation
side needs per-building state that does not exist yet: a fire or flood
record, an age and condition value, and vacancy. Those come with the fire
service, disasters, upkeep and the housing market on the roadmap.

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
| `Presentation/Assets/AssetModels.cs` | Loading models from packages and drawing them, instanced |
| `Presentation/Assets/PlacedAssetPresenter.cs` | Draws the placed props |
| `Presentation/Tools/PropTool.cs`, `UI/Hud/PropsHud.cs` | The props tool, its menu and console commands |
| `Tests/EditMode/AssetCatalogTests.cs`, `PackAssetsInGameTests.cs` | The catalog, fitting models to plots, placing and saving props |
| `Core/Assets/GltfInfo.cs` | Size, triangles, files and extensions of a `.glb`/`.gltf` without loading it |
| `Core/Assets/JsonLite.cs` | The JSON reader `GltfInfo` uses |
| `Core/Assets/AssetChecks.cs` | The checks above |
| `Core/Assets/VehicleSpec.cs` | Vehicle performance, capacity detail, energy, emissions and costs; defaults by role |
| `Core/Assets/VehicleEconomics.cs` | Integer value, maintenance, wear, failure odds, energy and dwell of a vehicle |
| `Core/Assets/AssetPackageFolder.cs` | Import a model, read and write a package folder, check, pack |
| `Core/Modding/ModManifestDraft.cs`, `TomlWriter.cs` | Writing manifests and TOML the game reads |
| `AssetEditor/AssetEditorApp.cs` | The editor's screens |
| `AssetEditor/AssetPreview.cs` | The 3D view (glTFast) |
| `AssetEditor/FileBrowser.cs` | File and folder picker |
| `Editor/AssetEditorBuild.cs` | Scene and player build |
| `Tests/EditMode/AssetEditorTests.cs` | Schema, measuring, checks and packing |
| `Tests/EditMode/EuropeStarterPackTests.cs` | The base game's starter assets pass every check |
| `Tests/EditMode/EuropeVehiclesPackTests.cs` | The base game's vehicles pass every check and have plausible figures |
| `Tests/EditMode/BasePackDatesTests.cs` | The base packs' dates leave every zone, row place and vehicle role offered on the default start date |
| `Tests/EditMode/VehicleSpecTests.cs` | Vehicle tables, defaults, checks and the ageing arithmetic |
| `Tests/EditMode/EuropeCityPackTests.cs` | The city assets and the site kit pass every check |
| `Core/Zoning/SiteStages.cs` | The stages of building and demolition sites |
| `Tests/EditMode/SiteStagesTests.cs` | Site stages and demolition days (plain .NET) |
| `Core/Assets/AssetLandmark.cs` | `AssetLocation` (real-world position, projection onto a map) and `BroadcastSpec` (TV, radio and mobile services, radio horizon) |
| `UI/GameFlow.cs` | `PlaceRealWorldAssets`: a new game on a real map places the landmarks that stand on it |
| `Tests/EditMode/LandmarksPackTests.cs` | The Portuguese landmarks, unique placement data, locations, coverage and their checks |
| `Tools/assets/` | The generators of `core.europe-starter`, `core.europe-vehicles`, `core.europe-city`, `core.europe-construction`, `core.europe-signs`, `core.europe-utilities`, `core.europe-blocks`, `core.europe-transit`, `core.europe-catenary`, `core.europe-underground`, `core.europe-people`, `core.europe-services`, `core.europe-parks`, `core.europe-waste`, `core.europe-workplaces`, `core.europe-ports`, `core.europe-airports`, `core.europe-railways`, `core.europe-landmarks` and `core.landmarks-portugal` |

glTF models load through Unity's glTFast package (Apache-2.0). Its URP
shader graphs are added to the always-included shaders for the asset
editor's build only.
