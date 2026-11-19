# Third-party assets

Every art, audio or font file not made for this project is listed here with its
author, source and license. Allowed licenses: CC0, CC BY (with attribution here).
No Asset Store content.

| File or folder | Author | Source | License |
| --- | --- | --- | --- |
| (none yet) | | | |

## Code libraries

Allowed licenses: MIT, BSD, Apache-2.0 (with its notice). Full texts sit next
to the files.

| File or folder | Author | Source | License |
| --- | --- | --- | --- |
| `LuaCSharp/Lua.dll`, `Lua.Annotations.dll` (Lua-CSharp 0.5.8) | Yusuke Nakada | https://github.com/nuskey8/Lua-CSharp | MIT |
| `LuaCSharp/Microsoft.Bcl.*.dll`, `System.Runtime.CompilerServices.Unsafe.dll` | .NET Foundation | https://github.com/dotnet/runtime | MIT |

## Data shipped with the game

- **Tide constants** (`Assets/OpenSkylines/Resources/Data/tides_eot20.bytes`):
  derived from EOT20, Hart-Davis, M., Piccioni, G., Dettmering, D., Schwatke,
  C., Passaro, M., Seitz, F. (2021). *EOT20 - A global Empirical Ocean Tide
  model from multi-mission satellite altimetry*. SEANOE.
  https://doi.org/10.17882/79489. Licensed under CC BY 4.0
  (https://creativecommons.org/licenses/by/4.0/). Changes: kept only ocean
  points next to land every 0.25 degrees, and only the M2, S2, N2, K1 and O1
  constituents, rounded to 1 mm and 0.01 degree. Built by
  `Tools/tides/build_tide_table.py`.

## Data downloaded when making a map (not shipped)

- **Elevation**: Copernicus DEM GLO-30, (c) DLR e.V. 2010-2014 and (c) Airbus
  Defence and Space GmbH 2014-2018, provided under COPERNICUS by the European
  Union and ESA. Each imported map records this in its `map.json`.
- **Water, coastlines and land use**: (c) OpenStreetMap contributors, ODbL 1.0.
