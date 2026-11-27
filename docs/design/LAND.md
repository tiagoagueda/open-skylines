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

## How it works now (19 November 2026)

Code: `Core/Zoning` (rules, plots, building generator), `Simulation/Zoning`
(plots service, placement, construction, development), `Commands/ZoningCommands.cs`,
`Presentation/Tools/ZoningTool.cs`, `Presentation/Buildings`, `UI/Hud/ZoningHud.cs`.

- **Two layers.** The land-use plan (`landuse`, 16 m cells, one of the
  `LandUse` classes) belongs to the scenario. The player's zoning
  (`zoning`, 8 m cells, the ruleset's zone index + 1) is painted only on
  cells whose plan class the zone allows (`plan` in the ruleset). Both are
  category layers kept as sparse overrides, saved like the plan.
- **Plan changes.** `ChangeLandUsePlanCommand` carries who makes it: the
  scenario editor, `PlanAuthority.Politics` (a decision already taken), or
  `PlanAuthority.Player`, the land-use plan tool (L, `LandUseTool`, its
  legend in the HUD, `UI/Hud/LandUseLegend.cs`). In the scenario editor the
  player's change is the editor's and applies as the brush moves. In a game
  a whole stroke is one request, checked against the issuer's office
  (`planning.land_use_plan`) and put through politics as decision kind
  `land_use_plan_change` (`PoliticalGate.LandUsePlanChange`): where the
  ruleset wants a consultation or a vote it becomes a proposal, and its
  approved copy changes the plan once enacted (kept in saved games while it
  is open). With no politics running the change applies at once. After a
  change, zoning the new plan no longer allows is cleared there; standing
  buildings stay.
- **Undo.** Each command keeps what the cells it changed were (`Before`);
  Ctrl+Z or the legend's undo button sends `RestoreLandUsePlanCommand` with
  the last stroke's cells, governed the same way (free in the editor,
  through politics in a game). A stroke that was only proposed has nothing
  to undo (withdraw the proposal instead), and zoning a change cleared does
  not come back.
- **Zone rules** come from the ruleset (`land_use_classes`): height, floor
  area ratio, site coverage, front, side and rear setbacks, plot sizes,
  shares of each use (minimum and maximum, so zones are not exclusive),
  parking per home and per 100 m² of other uses. See
  [MODDING.md](../MODDING.md).
- **Plots.** `PlotLayout` walks every road stretch in a stable order, on
  both sides, laying rectangles from the pavement's edge with frontages and
  depths from the zone; a plot that would overlap a road or another plot is
  shrunk or skipped, and it must lie in one zone. Roads come through
  `IRoadFrontageSource` (`EcsRoadFrontage` reads the road network;
  `RoadEdgeList` is the stand-in for tests). Each road's own width,
  pavements included, sets where its plots start. Plots are cut to the
  models that can grow there (`PlotService.WidthsFor`): in a zone of
  attached buildings a plot is a model's own width, under the zone's usual
  minimum frontage if need be, so a terrace's houses touch; in a detached
  zone it is a model's width, the side gaps and up to 1.5 m more. A row
  starts, and ends with the last plot that fits, on the width of an end or
  corner model. Once laid, every plot knows its open sides and corners
  (`Plot.Ends`, left and right as seen from the street): no plot of its
  zone beside it, and a street within 10 m along that side. Plots are
  derived data, rebuilt when roads, zoning, rules, buildings or the loaded
  packages change; plots under buildings are kept.
- **Buildings.** `BuildingGenerator` makes a building for a plot: the
  footprint inside the setbacks and coverage, floors within the height
  limit (roof included) and floor area ratio, a mix of uses within the
  shares (secondary uses under 20 m² go to the main use; a tall shop front
  only when shops fill half the ground floor), homes (one house up to
  300 m², else flats of 85 m²) and jobs from floor area, parking on the
  plot then in basements. **Every building has at least one basement
  level**, up to five for parking; if parking still cannot be provided the
  building gets fewer floors.
- **Construction.** Placing is instant (`PlaceBuildingCommand`); the
  building is a site (`UnderConstruction`) until its build time passes on
  the calendar: `base_days + days_per_basement_level × levels +
  days_per_floor × floors + days_per_100m2 × floor area / 100`. Defaults
  give about 7 months for a house, a year or more for a block, two to
  three years for a tower.
- **Demolition** is ordered at once and takes real time as well
  (`UnderDemolition`): the building is emptied straight away (it loses its
  firm premises and no longer counts for homes or jobs), comes down over
  `demolition_base_days + demolition_days_per_floor × floors +
  demolition_days_per_basement_level × levels + demolition_days_per_100m2 ×
  floor area / 100`, and frees its plot when the site is clear. A site
  abandoned part-built is cleared in the share of that time its progress
  calls for. The instant-construction cheat builds and demolishes at once.
- **Who builds.** Until demand exists, `DevelopmentSystem` stands in for
  developers: once a day each free plot has a 1 in 60 chance of a new
  site, at most 8 a day, from a seeded stream. Broadband around the plot
  raises or lowers that chance, strongly for offices, less for shops,
  barely for homes (NETWORKS.md, "Broadband draws offices and shops"). The player can also start
  one by hand. `growth off` in the console stops it.
- **Look.** Stylised boxes at true size: walls in a palette colour, shop
  fronts, window bands, gable roofs on houses, flat roofs elsewhere; building
  and demolition sites go through the stages in [ASSETS.md](../ASSETS.md),
  "Building and demolition sites".

**Open:** demand and land value deciding what developers build; plot
merging and splitting; OSM and cadastre plots on imported cities; slopes
(the ground floor sits at the highest corner and a plinth fills the rest);
heritage protection; ageing and renovation.
