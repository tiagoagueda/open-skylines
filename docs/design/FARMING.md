# Farming: fields and crops (#310)

Farms work fields, and the fields grow crops by the season and the climate.
The soil (#120, [LAYERS.md](LAYERS.md) "Soil fertility") and the year's
weather decide what each harvest yields, and the farm's output follows it.

Code: `Core/Farming/Crops.cs` (the crops, when they are sown, what climates
suit them, the rotation) and `Core/Farming/FarmFields.cs` (the fields, a
day on them, saving), both Unity-free and tested in .NET by `FarmingTests`;
`Simulation/Zoning/FarmingSystem.cs` (`FarmingSession`, `FarmingSystem`,
the `farming.fields` save section); `Presentation/Buildings/FieldPresenter.cs`
draws them.

## Fields

Every finished, not abandoned building whose main use is farming lays out
fields on its plot (`FarmFields.Plan`): the ground behind the farmstead and
an 8 m yard (`YardDepth`), from the plot's rear edge, if at least 20 m deep
(`MinFieldDepth`); cut across into up to three strips at least 30 m wide
(`MaxStrips`, `MinStripWidth`) with a 3 m track between. A field's id is
the farm's persistent id times four plus its strip, so a farm's fields sit
together in id order.

Each day `FarmingSystem` brings the fields in line with the buildings
(`FarmFields.Sync`): fields of new farms appear bare, with their first crop
chosen and the yield expected of it on their soil; a farm gone takes its
fields; a field kept takes the new shape and role, and a crop in the ground
grows on.

What a farm grows (`FarmRole`) follows the firm working the building, by
what its industry makes (`FarmingSystem.RoleOf`): fruit and vegetables a
market garden (`Garden`), livestock or milk pasture (`Pasture`), any other
agricultural producer arable (`Arable`); no firm: the fields lie fallow
after what is in the ground is brought in.

## Crops

| Crop | Sown | Base °C | Degree days | Season | Frost °C | Heat limit °C | Rain mm | Drought | Wear a year |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Winter wheat | Autumn, falling through 13 °C | 0 | 2000 | 300 days | -18 | 27 | 400 to 1000 | 0.6 | 0.03 |
| Spring barley | Spring, rising through 6 °C | 0 | 1500 | 150 | -6 | 26 | 350 to 1000 | 0.6 | 0.025 |
| Maize | 12 °C | 10 | 1300 | 170 | -1 | 32 | 600 to 1400 | 1 | 0.045 |
| Potatoes | 8 °C | 7 | 1100 | 150 | -1 | 24 | 550 to 1200 | 1 | 0.05 |
| Sorghum | 16 °C | 10 | 1800 | 150 | 0 | 37 | 300 to 1000 | 0.3 | 0.035 |
| Vegetables | Whenever the normal is 9 °C or more, a week after the last harvest | 5 | 900 | 100 | -2 | 30 | 300 to 1400 | 0.3 (watered) | 0.04 |
| Grass | Never: cut every 550 degree days | 5 | 550 | | -25 | 25 | 600 to 2000 | 0.8 | 0.005 |
| Clover ley | 7 °C | 5 | 900 | 160 | -10 | 27 | 500 to 1500 | 0.7 | -0.02 |

Sowing days come from the climate's normals (`Crops.SowDay`, colder by 6.5
°C a kilometre above the station): the first day the daily normal rises
(spring crops) or falls (winter crops) through the crop's sowing
temperature; where it never gets that cold, the coolest day; where it never
gets that warm, never. The southern hemisphere's seasons follow by
themselves. A field is sown on the first day in the 20 days from then
(`SowingWindowDays`) that the weather allows field work (70 %,
`WeatherEffects.FieldWorkPermille`), and on the last whatever the weather.

How well a crop suits the climate (`Crops.SuitabilityPermille`): the degree
days its season gives against what it needs (grass: three cuts a year),
times the rain (a fifth of a crop at half its need, all of it in its
range, 60 % at twice the top), times the heat (the warmest month over its
limit, down to 30 % eight degrees over), times, for winter crops, a winter
cold enough (all of it with the coldest month at 10 °C or under, 30 % from
16 °C).

Arable farms rotate through four slots (`Crops.Choose`): wheat (or
sorghum), barley (or maize), potatoes (or maize or sorghum), then a clover
ley that puts nitrogen back. Each slot takes its first crop unless another
suits the climate at least 150 thousandths better (`PreferenceMargin`);
below 300 (`LeastWorthSowing`) the field rests fallow for a year. A farm's
strips start at different points of the rotation.

## A day on the fields

Each hour `FarmingSystem` gathers the simulated weather (temperature,
precipitation, field work); at the start of each day it steps every field
in id order with yesterday's (`FarmFields.StepDay`):

- **Bare**: fallow or stubble. Sown when the season comes (above); a fallow
  field moves on in the rotation after a year; grass goes straight to
  growing.
- **Sown**, then **growing** from 8 % of its degree days: it adds the day's
  mean above its base. A coldest hour below its frost limit takes 5 % of
  its condition and 1 % more per degree; more than 14 warm days in a row
  (over 20 °C) without 5 mm of rain take 1 % a day times its drought
  sensitivity; a downpour over 50 mm takes 3 %. A crop that has not
  ripened by the end of its season is brought in as it is, for the share
  of its degree days it had.
- **Ripe**: brought in on the first day the weather allows field work
  (80 %), or after 14 days whatever the weather, losing 2 % a day after the
  first week.

A harvest yields, against prime farmland in a good year, thousandths:
`SoilFertility.YieldPermille` of the field's mean fertility now, times the
crop's suitability, times its condition, times its ripeness. Grass, cut,
grows again; vegetables are sown again; other crops leave stubble and the
rotation moves on.

## Into the economy

A farm's yield (`FarmFields.FarmYieldPermille`) is the mean of its fields'
last cash harvests (clover is not one: a clover year keeps the last), or,
before the first, what is expected of their soil and climate. Each day
`FarmingSystem` gives the economy every farm site's yield
(`EconomyWorld.SetFarmYields`), and agricultural producers there make that
share of their usual output (on top of the hour's field work, #339). The
grain, fruit and vegetables, livestock and milk are the economy's goods as
before: the harvest is stored and sold through the year, so output follows
the last harvest rather than coming all at once. Farms without fields
(plots with no room) make their full output.

## Soil wear

The fields are a provider of `SoilFertilitySystem` (`SoilFertilitySystem.Providers`):
each field wears the soil under it at its crop's rate while the crop is in
the ground, nothing while bare (the soil recovers then); clover gives back.
Their farms' plots are left out of the plot-wide wear
(`SoilFertilitySystem.PlotWornByFields`), so the farmstead's ground no
longer wears.

## Drawn

`FieldPresenter` draws every field as a sheet just above the ground, in
6 m rows of two shades along its depth: fallow grass, pale stubble, brown
sown earth, green growing crops darkening as they grow, gold ripe grain,
browner ripe maize and potatoes. Rebuilt when a field's crop or stage
changes or the ground does.

## Saving

`farming.fields` (version 2, Order 416, after the buildings; version 2 adds irrigation per field, #398): the format,
the last day stepped, the hour last gathered and the weather gathered since
(hours, temperature and rain sums, coldest hour, field work), harvests all
game, then every field by id: farm, centre, direction, half width and
depth, how much colder than the station, role, rotation slot, crop, stage,
degree days, condition, the day its stage began, dry days, last yield,
harvests. Everything a day depends on is saved, so a loaded game farms as
the saved one. A save from before #310 has no section: the fields are laid
out on the first day, bare, with the yields expected of their soil.

## Irrigation (#398)

Fields in an irrigation scheme's district (see "Irrigation" in
[DAMS.md](DAMS.md), `Core/Farming/Irrigation.cs`) are watered each day
with the share of their need the scheme's reservoir or river intake gave
(`FarmFields.Irrigate`; `FarmField.Irrigated`, `WaterPermille`):

- **No drought:** a field watered at least 80 % of its need
  (`WateredPermille`) counts as rained on that day: its dry spell ends. A
  smaller share softens the drought's damage by as much.
- **Yields more:** the crop's suitability runs from dry farming to
  irrigated (`Crops.SuitabilityPermille(..., irrigated: true)`: the climate's
  rain no longer falls short; too much still harms) by the share of its need
  watered over its season (`SeasonWaterPermille`, a running mean, a tenth a
  day). In a shortage the farms get a share only, and the yield falls with it.
- **Thirstier crops:** an irrigated field chooses its crops by the irrigated
  suitability (`Crops.Choose(..., irrigated)`), so maize, potatoes and
  vegetables take over where dry farming would grow cereals or lie fallow; a
  bare field chooses again when it starts or stops being irrigated.
- **Drawn:** irrigated growing crops are a deeper green.

## Not yet

- Rice, orchards, olive groves and vineyards are not crops; groundwater is
  not raised by irrigation.
- Vineyards, orchards and olive groves are not crops yet: their buildings
  farm like any other agricultural premises by their firm's industry.
- Fields lie only behind the farmstead on its own plot; farmland in the
  land-use plan without a farm building is not cropped; fields do not
  spread onto neighbouring land.
- No inspect panel, overlay, console command or notification for fields
  and harvests yet (`FarmingSystem.LastHarvests` holds yesterday's).
- Snow is not drawn on fields; crops have no 3D plants.
- Forestry and vegetation growth: [FORESTRY.md](FORESTRY.md) (#311). A
  forestry firm on a farm leaves its fields fallow.
