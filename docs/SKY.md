# Sky, weather and seasons

The sun, the moon, day and night, the seasons and the weather, for the real
place a map is made from. Decided with Tiago on 19 November 2026: real sun and
moon positions from the map's latitude and longitude and the calendar clock;
a deterministic weather simulation from the seeded random streams with a
climate per map; the weather exposed to the other systems; climate change off
by default.

## Where things are

| Piece | File |
| --- | --- |
| Sun and moon positions, phases, sunrise and sunset | `Core/Sky/Astronomy.cs` |
| Civil time zones and summer time (calendar time is local time) | `Core/Sky/TimeZones.cs` |
| Climate normals per month, and the shipped stations | `Core/Sky/Climate.cs`, `Core/Sky/ClimateCatalog.cs` |
| Weather state, the hourly weather model, its random stream | `Core/Sky/WeatherState.cs`, `WeatherModel.cs`, `SkyRandom.cs` |
| What the weather means for other systems | `Core/Sky/WeatherEffects.cs` |
| Sky at a moment, street lamps and lit windows | `Core/Sky/SkyNow.cs` |
| Current weather for managed code | `Core/Sky/WeatherReport.cs` |
| Map place, zone and climate; ECS singleton | `Core/Sky/Ecs/SkySession.cs`, `Core/Sky/Ecs/WeatherNow.cs` |
| The system that advances the weather, and its save section | `Simulation/Sky/WeatherSystem.cs`, `WeatherSaveSection.cs` |
| Commands that force weather or move time on | `Commands/SkyCommands.cs` |
| Console commands `time`, `weather`, `climate` | `UI/Console/SkyConsoleCommands.cs` |
| Light, sky, fog, lightning, shader globals | `Presentation/Sky/SkyPresenter.cs` |
| Street lamps | `Presentation/Sky/StreetLampPresenter.cs`, `Resources/Shaders/LampGlow.shader` |
| Rain and snow | `Presentation/Sky/WeatherParticles.cs`, `Resources/Shaders/Precipitation.shader` |
| Star sphere, star field, the moon's lit side; the cloud layer | `Core/Sky/NightSky.cs`, `Core/Sky/CloudLayer.cs` |
| Stars, the moon's disc, cloud shadows | `Presentation/Sky/SkyLayersPresenter.cs`, `Resources/Shaders/Stars.shader`, `Moon.shader` |
| Seasons, snow and wet ground on the terrain | `Resources/Shaders/Terrain.shader` |

Everything in `Core/Sky/*.cs` is plain C# and runs in the .NET tests
(`SkyTests`, `NightSkyTests`).

## Time and place

The calendar clock shows **local civil time**, the time on the clocks of the
map's place. `TimeZones` turns it into UTC for the sun and the moon. It knows
the zones of Portugal (mainland, Madeira, the Azores), its neighbours, Western
and Central Europe and the United States, with European and North American
summer time; elsewhere it uses the nautical zone (longitude / 15, no summer
time). Invented maps sit in Lisbon. (The tide still reads the calendar as UTC,
which is the same thing in Lisbon in winter.)

## Sun and moon

Meeus' low-precision formulas: the sun to about 0.01°, the moon to a few
arcminutes, with phase (lit fraction, waxing or waning, age) and distance.
Tested against the 2026 equinox and solstice, Lisbon's sunrise and sunset
times, and the eclipses of 17 February and 3 March 2026.

## Climate

`ClimateCatalog.ForPlace` gives a map the normals of the nearest shipped
station within 120 km (Lisboa, Porto, Faro, Bragança, Funchal, Ponta Delgada:
rounded from the IPMA 1981-2010 normals), or a generic climate from the
latitude elsewhere. A climate holds, per month: mean temperature, daily range,
precipitation, wet days, fog days, thunder days, wind speed and its usual
direction. Monthly values are blended day by day, so the seasons turn
smoothly. Station height plus the standard lapse rate (6.5 °C per km) gives
the temperature and the snow line at other heights.

Adding a station is adding its normals to `ClimateCatalog`; per-map climate
files are a follow-up.

## The weather model

`WeatherModel` runs once per **calendar hour**, whatever the pace:

- **At midnight** it plans the day from the climate's normals for that day of
  the year and from yesterday: wet or dry (a two-state chain, so wet and dry
  spells last), how much rain (exponential around the wet-day mean) and when,
  thunder, morning fog on calm dry days, the day's temperature anomaly
  (carries 70 % over to the next day), wind strength and direction, cloud.
- **Each hour** follows the plan: rain heavier mid-spell, clouds thicker
  around it, temperature from the normal, the anomaly and a daily swing
  smaller under cloud, wind stronger in the afternoon and in storms, fog
  densest after dawn. Rain, sleet or snow by temperature. Snow piles up below
  freezing and melts above it; rain wets the streets and sun and wind dry
  them.

Twenty simulated years of Lisbon reproduce its monthly temperatures within
1 °C and its rainfall within 15 % (`SkyTests`).

**Determinism.** Random numbers come from `SkyRandom` (integer SplitMix64)
seeded by the world seed and the day or hour number, so the weather of an
hour depends only on the seed, the map's place and the hours before.
`WeatherNow` (an ECS singleton) holds the state; the `sky.weather` save
section stores it with the climate-change setting.

**Climate change** is `GameSetup.ClimateChange`, off by default, chosen on the
new-game screen. When on, temperatures rise by 0.025 °C a year from the game's
start year, summers get warmer and drier, and storms and downpours heavier.

## Reading the weather from other systems

```csharp
// Managed code (utilities, audio, economy):
WeatherState w = WeatherReport.Current;
float water = baseWater * WeatherEffects.WaterDemandFactor(w);
float power = basePower * WeatherEffects.ElectricityDemandFactor(w);
WeatherReport.HourChanged += OnWeatherHour;
WeatherReport.ConditionChanged += (from, to) => ...;

// Burst jobs and systems:
WeatherState w = SystemAPI.GetSingleton<WeatherNow>().State;

// The sky at a moment (sun height for solar panels, darkness for lights):
SkyNow sky = SkySession.SkyAt(clock.CalendarMs);
float sun = WeatherEffects.SolarIrradiance(sky.Sun.ElevationDegrees, w.CloudCover);
```

`WeatherEffects` has electricity, heating and water demand factors, a
traffic speed factor (rain, snow, ice, fog) and a headway factor (the longer
gap drivers leave in bad weather), an outdoor activity factor
(leisure, tourism), solar irradiance, wind at a height (turbines), runoff for
storm drains, and when roads need gritting or ploughing. `WeatherState` also
carries lightning strikes per hour (fires, power lines), wind direction (air
pollution drift), snow on the ground and recent rainfall (floods).

Traffic uses the speed and headway factors: `TrafficSystem` reads
`WeatherNow` once a tick and passes them to `TrafficSim.SetWeather`, so cars,
buses and bikes slow down and keep further apart in rain, snow, ice and fog
(people on foot slow half as much; trams and trains are not affected). It
reads the simulated state, not `WeatherReport` or the sky on screen, so the
traffic stays deterministic. See [docs/design/TRAFFIC.md](design/TRAFFIC.md).

`NightLights.WindowLitShare(use, hour, darkness)` gives the share of a
building's windows lit by hour for homes, offices, shops and industry; the
shader globals `_OsDarkness` and `_OsHourOfDay` let a building shader do the
same on the GPU.

## On screen

One directional light follows the sun, with its colour going orange near the
horizon, and fades over to the moon at night (brightness by phase). The
procedural sky, the ambient light and the haze follow the sun and the clouds;
fog density comes from the visibility (3.912 / visibility, so 30 km on a
clear day is a light haze at 1:1 scale). Lightning flashes light the scene in
storms and raise `SkyPresenter.LightningFlashed` for thunder.

`SkyLayersPresenter` draws what the procedural skybox does not, all on the
far plane just after the skybox so the city hides them:

- **Stars**: 3000 fixed random stars down to magnitude 5.5, the same on every
  map, about three times more per magnitude fainter, white, bluish or orange.
  `NightSky.EquatorialToWorld` turns the sphere for the map's latitude and the
  local sidereal time, so the pole star stands due north at the latitude's
  height and the sky wheels once a sidereal day. They come out as the sun goes
  from 3° to 14° below the horizon (`NightSky.StarVisibility`), dim in haze
  and near the horizon, vanish in fog, and twinkle a little. Each is a few
  pixels wide whatever the zoom.
- **The moon's disc** where `Astronomy.Moon` puts it, drawn about three times
  its real size (0.75° radius) so it reads on screen. It is lit as a half
  sphere by the sun's direction in the disc's frame
  (`NightSky.MoonSunInDiscFrame`), which gives both the phase and which side
  is lit (the right side of an evening crescent seen from the north), with
  darker seas and a faint earthshine at night. It shows pale by day. The
  skybox's own sun disc is switched off once the light has gone over to the
  moon.
- **Cloud shadows**: `CloudLayer` is a tiling noise field cut at the quantile
  that covers exactly the weather's cloud fraction, drifting downwind at
  twice the ground wind (real seconds). It becomes the main light's cookie
  (6 km tile), so URP Lit buildings and props and the terrain get the
  shadows. They are darkest (60 % of the sun blocked) under broken cloud and
  fade out towards overcast, which is already evenly dim, and towards a clear
  sky, where the cookie is removed. The same layer, seen overhead at 1.5 km,
  hides stars and the moon where it covers the sky (globals `_OsCloudTex`,
  `_OsCloudMap`, `_OsCloudActive`). The water does not take the cookie yet.

Street lamps stand along every road at the pavement edge, 8 m high, every
32 m staggered from side to side, and switch on at dusk like photocells,
earlier under heavy cloud or fog. Rain falls as streaks and snow as flakes
around the camera, slanted by the wind.

The terrain's grass follows the season from the climate (green when the
month is wet and mild, straw in a dry summer), the snow line follows the
temperature, fresh snow covers the lowlands, and wet ground is darker.
Shader globals: `_OsSkyActive`, `_OsGrassTint`, `_OsSnowLine`,
`_OsSnowCover`, `_OsWetness`, `_OsStreetLights`, `_OsDarkness`,
`_OsHourOfDay`.

The top bar shows a weather pictogram and the temperature; the tooltip has
the details.

## Photo mode

`SkyPresenter` registers photo mode's time of day, day of the year and
weather (As it is, Clear, Cloudy, Rain, Snow, Fog) in `PhotoModeControls`.
While photo mode is open the presenter draws that moment and weather instead
of the city's: the sun and moon from `SkySession.SkyAt` at the chosen time,
the weather from `WeatherModel.Preview` (the forced-weather numbers on a copy
of the hour, with wet streets or lying snow to match). Everything that reads
`SkyPresenter.Sky`, `ShownWeather` and `StreetLights` (rain and snow, street
lamps, stars, the moon and cloud shadows) and the shader globals follow. It is a preview only: the clock and
`WeatherNow` are untouched, and closing photo mode shows the city's sky again
at once. See [CAMERA.md](CAMERA.md#photo-mode).

## Still to do

- Volumetric or layered clouds drawn in the sky (their shadows and the stars
  they hide already follow `CloudLayer`); cloud shadows on the water.
- Per-map climate files and more stations; a real time-zone table.
- Trees and fields changing with the seasons (with vegetation, M6).
- Storm surge, floods and wildfire weather hooks (M9 disasters).
- Thunder and rain sounds on `SkyPresenter.LightningFlashed` and
  `WeatherReport.ConditionChanged` (audio).
