# Land use, zoning and buildings design

Detailed design for the land-use plan, zoning and buildings, built up from
Tiago's answers. Decisions are dated; open points are marked **Open**.

## Already decided (see roadmap Decisions)

- The land-use plan layer is inspired by the French PLU, with a simpler,
  game-friendly set of zone types. It is set in the scenario editor
  (seeded from OSM land use) and changes in game only through politics.
- Buildings are generated from footprint, height and style rules;
  hand-made landmarks come later. Stylised look, true to scale.
- Construction is placed instantly and built over realistic time; growth
  is redevelopment, not instant upgrades.
- Private owners and developers decide what gets built on zoned land.

## Zones (decided 19 November 2026)

- A zone states a main use and real planning rules: maximum height,
  density (floor area per plot area), setbacks and parking requirements.
  Defaults come from the ruleset; the player paints zones inside what the
  land-use plan allows.
- **Zones are not exclusive.** A commercial zone may hold a small share of
  housing; a residential zone may have small local businesses (corner
  shops, cafés, offices on the ground floor). The ruleset sets the allowed
  shares per zone.

## Plots (decided 19 November 2026)

- **First implementation:** square or rectangular plots generated along
  road frontages.
- **Later:** real plots from OSM or cadastre data on imported cities,
  irregular generated plots elsewhere, and merging or splitting plots for
  larger or smaller buildings.

## Heritage (decided 19 November 2026)

- Protected heritage areas and buildings are defined by the local urban
  plan (part of the land-use plan layer).
- Demolishing or heavily altering a building in a protected area needs
  approval through politics and costs a lot.
- Heritage raises tourism and land value.

## Ageing and renovation (decided 19 November 2026)

- Buildings age. Ageing buildings lower the attractiveness of their area
  and its land value.
- Owners renovate when it pays; neglected buildings become derelict.
- The municipality can encourage renovation with tax reductions or
  subsidies, or require it; the rules are in the ruleset script.
