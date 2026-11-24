# Environment and disasters design

Detailed design for pollution, climate, tides and disasters, built up
from Tiago's answers. Decisions are dated; open points are marked **Open**.

## Already decided (see roadmap Decisions)

- Weather, climate and seasons affect traffic, energy and water demand,
  and growth.
- Disasters are a setting: off, on with tunable frequency, or triggered by
  hand in god mode, including very improbable ones (meteors) and, in god
  mode only, unrealistic ones (a giant-monster attack).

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
  better.
- **Wildfires** spread through vegetation with the wind and dryness.

## Disaster list (Tiago, 19 November 2026)

**Realistic** disasters happen at random (seeded) with real-world
frequency for the place, when disasters are on, and can also be triggered
in god mode. **God mode only** disasters never happen on their own.

| Disaster | Kind | Ties into |
| --- | --- | --- |
| Earthquake | Realistic | Geology (soft ground amplifies shaking), building codes from the ruleset, underground networks breaking, fires after the quake, can trigger tsunamis and landslides |
| Meteor | Realistic, extremely rare | Impact crater through layer 1, fires, a shock wave; may also be triggered in god mode |
| Wildfire | Realistic | Vegetation and forestry, weather (heat, wind, drought), fire services, smoke as air pollution |
| Tsunami | Realistic on coasts | Sea level and tides (worst at high tide), coastal terrain, often after an offshore earthquake (as Lisbon in 1755); warning and evacuation |
| Storm / thunderstorm | Realistic | Weather system: wind damage, lightning fires, power line outages, heavy rain feeding floods and storm drains, storm surge with tides |
| Tornado | Realistic where the climate allows (rare in Portugal) | Weather system; narrow path of heavy damage |
| Plague (epidemic) | Realistic | People and health: infection spread through households, workplaces, schools and transit; hospital capacity; deaths and absences hitting the labour market; public health measures through politics |
| Volcanic eruption | Realistic only on maps whose geology has volcanoes (for example the Azores) | Geology, lava flows over terrain, ash as air pollution and on roofs and roads, earthquakes before eruptions |
| Sea creature attack | **God mode only** | Coast and ports; damage along its path |

The existing list still applies alongside these: river and coastal floods,
landslides and drought.

## Recovery (decided 19 November 2026)

- Money comes from state emergency funds, insurance payouts and EU
  solidarity funds, by ruleset.
- Rebuilding takes real time.
