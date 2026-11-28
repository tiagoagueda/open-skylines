# Environment and disasters design

Detailed design for pollution, climate, tides and disasters, built up
from Tiago's answers. Decisions are dated; open points are marked **Open**.

## Already decided (see roadmap Decisions)

- Weather, climate and seasons affect traffic, energy and water demand,
  and growth.
- Disasters are a setting: off, on with tunable frequency, or triggered by
  hand in god mode, including very improbable ones (meteors) and, in god
  mode only, unrealistic ones (a giant-monster attack). The scheduler,
  the trigger and the API every disaster builds on: [DISASTERS.md](DISASTERS.md).

## Weather and seasons

Built: see [SKY.md](../SKY.md) for the sun, moon, climate, weather model
and how other systems read the weather.

## Pollution (decided 19 November 2026)

- **Air** drifts with the wind from the weather system.
- **Water** flows downstream along real rivers and into estuaries and the
  sea; outfalls, runoff and spills add to it.
- **Noise** falls off with distance and is blocked by terrain, buildings
  and noise barriers.
- **Ground** pollution stays where it is until cleaned up, and can reach
  groundwater.

### Air pollution: what is built (issue #112)

The field is the saved number layer **`air-pollution`** (`AirPollution.LayerName`,
32 m cells, see [LAYERS.md](LAYERS.md)): µg/m³ of fine particles (PM2.5)
the city adds above the clean background, 0 and up. Other systems read it
with `AirPollutionSession.At(x, z)` or the layer's `Sample`/`Mean` (land
value, #109, reads it this way). Model: `Core/Air/AirPollution.cs` (plain
C#); stepping: `Simulation/Air/AirPollutionSystem.cs`.

Once a game hour, in this fixed order:

1. **Sources** emit grams an hour, each added at its place (`AddPoint`), one
   gram raising a cell by 1e6 / (cell area x 100 m mixing height) µg/m³:
   - traffic: each road's cars (0.5 g) and lorries and buses (3 g) counted on
     it that moment, spread along it a point per 32 m, roads in the lane
     network's order;
   - industry: active firms, workers x a rate by the industry's pollution
     class (0, 0.05, 0.3, 1.5 g per worker for classes 0 to 3), by firm id;
   - burning plants (`AirPollution.FacilityGramsPerHour`, mods may add):
     waste to energy 40 g; dispatched power plants at full output, scaled
     by their output at the last solve (coal 600 g, biomass 150 g, combined
     cycle 20 g, gas peakers 15 g; issue #247); heating plants (gas boiler 15 g, biomass 120 g)
     at a hot-water share all year plus the rest with the heating load
     (0 at 15.5 °C, full 20 °C colder), by persistent id;
   - homes' own heating: 0.04 g x the heating load per household, by household id.
2. **Drift**: the field moves downwind (the hour's mean wind from
   `WeatherNow`; a 3 m/s westerly with no weather) as far as the wind goes in
   60 s (`CarrySeconds`: game hours are short, so plumes stay on the map), a
   cell or less a step (`NumberLayer.Advect`), the direction to the nearest of
   16 compass points from a fixed table. What crosses the map's edge is gone.
3. **Spreading**: `Diffuse` at 0.05 + 0.02 per m/s of wind (at most 0.2).
4. **Clearing**: `Decay` with a half-life of 12 h in still air, shortened by
   wind (divided by 1 + speed / 4 m/s) and at most 3 h in rain or snow
   (0.3 mm/h or more); the share kept is the Padé form of 2^(-1/h).

Deterministic: only +, -, x, / on floats, sources in fixed order, stepped by
the calendar hour (at most 24 at once). The hour last stepped is saved in
`environment.air`; the field in `core.number-layers`.

**Effects.** Health: each month people at home drift towards a health a point
lower for every 6 µg/m³ above 10 (the WHO's aim), at most 15
(`AirPollution.HealthPenalty`, in `HouseholdMonthSystem`). Bands of the
European air quality index (`AirPollution.Band`: good to 10, fair 20,
moderate 25, poor 50, very poor 75, extremely poor above) for UI wording.

**Map mode.** "Air pollution" in the overlays (`UI/Hud/AirPollutionOverlay.cs`):
`NumberRamp.Intensity(75, 2)`, hidden at 2 µg/m³ or less, a legend in µg/m³,
and a note with the wind and last hour's shares by source.

**Not done yet:** emissions follow vehicles counted at the hour rather than
the hour's flow; no inversion (lower mixing height on cold still nights),
terrain sheltering or buildings blocking; no NO2 or ozone, only particles;
no effect on quality of life, tourism or demand beyond health and land value;
no policies (low-emission zones, filters). Volcanic
ash (issue #354) raises the field while it falls: see "Volcanic eruption"
in [DISASTERS.md](DISASTERS.md). **Wildfire smoke** (issue #580): each cell
a wildfire is burning when the hour is stepped is a source of its own
(`AirSourceKind.Fire`, `WildfireSmoke.GramsPerHour`): its fuel share of 2 kg
of vegetation a m², 12 g of fine particles a kg burnt (Andreae 2019), 2 %
of it near the ground (the rest rises with the fire's heat), carried and
spread downwind like any emission; the legend gives its share while a fire burns.

## Climate change (decided 19 November 2026)

- Optional setting, **off by default**. When on, the climate shifts over
  decades: hotter summers, more intense storms and droughts, sea level
  rise threatening low-lying areas.

## Tides (decided 19 November 2026)

- Sea and estuary water levels rise and fall with real tides (the Tagus
  estuary at Lisbon has a range of up to about 4 m at spring tides).
- Tides affect low-lying land, quays and ports, ferry piers, sewage and
  storm outfalls, river levels near the mouth, and coastal floods (a storm
  surge at high tide is the worst case).
- The map stores the tidal range and timing per coast, from real data on
  real places. The water system treats sea level as a value that changes
  over time, not a constant.

## Disaster realism (decided 19 November 2026)

- **Floods** come from rainfall over the real terrain and river network,
  and from the sea (storm surge, tides). Dams hold back flood peaks and can
  overtop or break; see [dams](DAMS.md).
- **Earthquake** damage depends on geology (soft ground amplifies shaking)
  and on building codes from the ruleset, so newer buildings survive
  better. Built (issue #346): see "Earthquake" in [DISASTERS.md](DISASTERS.md).
- **Wildfires** spread through vegetation with the wind and dryness.

## Disaster list (Tiago, 19 November 2026)

**Realistic** disasters happen at random (seeded) with real-world
frequency for the place, when disasters are on, and can also be triggered
in god mode. **God mode only** disasters never happen on their own.

| Disaster | Kind | Ties into |
| --- | --- | --- |
| Earthquake | Realistic | Geology (soft ground amplifies shaking), building codes from the ruleset, underground networks breaking, fires after the quake, can trigger tsunamis and landslides |
| Meteor | Realistic, extremely rare | Impact crater through layer 1, fires, a shock wave; may also be triggered in god mode |
| Wildfire | Realistic | Vegetation and forestry, weather (heat, wind, drought), fire services, smoke as air pollution. Built (issue #347): fire spreading cell by cell through the fire fuel layer (#125) with the wind, the slope and the fire danger, into the city as building fires, burning forest stands, fire engines to its head and regional water bombers, a fire danger rating and threat notices; see "Wildfire" in [SERVICES.md](SERVICES.md). Smoke as air pollution (issue #580, "Air pollution" above). Not yet: flames drawn on the ground |
| Tsunami | Realistic on coasts | Sea level and tides (worst at high tide), coastal terrain, often after an offshore earthquake (as Lisbon in 1755); warning and evacuation. Built: [DISASTERS.md](DISASTERS.md) "Tsunami" |
| Storm / thunderstorm | Realistic | Weather system: wind damage, lightning fires, power line outages, heavy rain feeding floods and storm drains, storm surge with tides |
| Tornado | Realistic where the climate allows (rare in Portugal) | Weather system; narrow path of heavy damage. Built (issue #349): the European rate by map area and out of severe thunderstorms, EF0 to EF5 along a track downwind, a Rankine vortex's damage through the damage model, power lines down, the weather radar's nine-minute warning and sirens along the track, the funnel; see "Tornado" in [DISASTERS.md](DISASTERS.md). Not yet: casualties taken from the households, trees and debris |
| Plague (epidemic) | Realistic | People and health: infection spread through households, workplaces, schools and transit; hospital capacity; deaths and absences hitting the labour market; public health measures through politics. Built (issue #353): pandemic influenza or cholera (spreading where the town is dirty) on the disease model, two weeks' warning, the hospitals and ambulances, the response (advice, schools shut, lockdown); see "Epidemics" in [SERVICES.md](SERVICES.md). Not yet: the response through politics, the lost day's work |
| Volcanic eruption | Realistic only on maps whose geology has volcanoes (for example the Azores) | Geology, lava flows over terrain, ash as air pollution and on roofs and roads, earthquakes before eruptions. Built (issue #354): unrest and alert levels, lava into the terrain, ash on the ground, in the air and on roofs, airports shut, a volcanic quake; see "Volcanic eruption" in [DISASTERS.md](DISASTERS.md) |
| Sea creature attack | **God mode only** | Coast and ports; damage along its path |

The existing list still applies alongside these: river and coastal floods,
landslides and drought.

## Recovery (decided 19 November 2026)

- Money comes from state emergency funds, insurance payouts and EU
  solidarity funds, by ruleset.
- Rebuilding takes real time.
