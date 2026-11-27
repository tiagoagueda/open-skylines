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
  larger or smaller buildings (first version built: see "Merging and
  splitting plots" below).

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
- **Real plots.** On a map of a real place the land parcels from
  OpenStreetMap or the national cadastre (`plots.bin`, `RealPlots`; see
  [MAPS.md](../MAPS.md#plots)) are laid first, in key order
  (`PlotLayout.PlaceReal`): a parcel becomes a plot where its middle is
  zoned for buildings, it lies in the one zone, faces the nearest road within
  12 m of one of its sides and overlaps no road or plot; it must be at least
  half the zone's narrowest frontage and shallowest depth and at most three
  times its widest frontage, a deeper one keeps the zone's deepest plot at
  its front, and one over the road gives up to 6 m of its front. Its key names
  the parcel. Generated plots then fill the rest, so a map without parcels,
  or land between them, is cut as before.
- **Buildings.** `BuildingGenerator` makes a building for a plot: the
  footprint inside the setbacks and coverage, floors within the height
  limit (roof included) and floor area ratio, a mix of uses within the
  shares (secondary uses under 20 m² go to the main use; a tall shop front
  only when shops fill half the ground floor), homes (one house up to
  300 m², else flats of 85 m²) and jobs from floor area, parking on the
  plot then in basements. **Every building has at least one basement
  level**, up to five for parking; if parking still cannot be provided the
  building gets fewer floors.
- **Footprints that aren't rectangles** (#263, `FootprintOutline`,
  `BuildingGenerator.Shape`). About a third of the generated houses and
  blocks deep and wide enough (12 by 10 m) lose a back corner and become an
  L; a block of three or more floors as wide as 32 m on a plot whose
  buildable depth reaches 28 m mostly becomes a perimeter block round a
  courtyard back to the rear setback, wings as deep as the building was,
  within the zone's site coverage and floor area ratio. The shape comes from
  the style seed, not the random stream. Floor areas, homes, jobs, parking
  and basements follow the outline's area; the footprint becomes its
  bounding rectangle. Sheds, farm buildings and package models stay
  rectangles. Real buildings from OpenStreetMap keep their own outline
  ([MAPS.md](../MAPS.md)). The outline is saved with the building
  (`FootprintPoint`). Drawn with walls and window bands along every edge
  (courtyard walls face in), a flat roof behind a parapet or a hipped
  approximation (every edge slopes in to the outline moved in, capped
  flat); picking (`InspectMaths.RayPrism`) and demolishing use the outline.
  Not yet: stepped bases and entrance steps on slopes (the base is the
  outline in concrete down to the lowest ground), building and demolition
  sites (still drawn on the footprint rectangle), outlines from real plots
  (#261) and merged plots (#260), other generated shapes (U, T, corner blocks
  turning the corner).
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
- **Who builds: demand** (issue #258, `Core/Zoning/DevelopmentDemand.cs`,
  `DevelopmentSystem` in `Simulation/Zoning/ZoningSystems.cs`). Once a day
  developers read what the city asks for, by use:
  - *homes*: the households that would move in this month (an
    attraction of 30 or more out of 100, the same as newcomers use, draws
    up to 4 % of the households a month at 100, and at least 20 households
    even on an empty map), the homeless, and 4 % of the homes kept empty
    for moves, less the homes empty or being built;
  - *shops, offices, industry, farms*: the floor area firms looked for at
    the last month's end and did not find (a new firm with no site, or one
    that wanted bigger premises: `EconomyWorld.PremisesWantedM2`, saved),
    plus 25 m² for each job seeker the open jobs do not take (40 % shops,
    20 % offices, 40 % industry), less the premises standing empty or being
    built.
  Each use's demand is the share of what is wanted that nothing yet
  supplies (0 to 100 %). A free plot's daily chance of a site is 1 in 30
  times the demand for the uses its zone allows (weighed by the middle of
  their shares), times the broadband factor around it, strongly for
  offices, less for shops, barely for homes (NETWORKS.md, "Broadband draws
  offices and shops"). The plots drawn are built best first (highest
  chance), at most 8 a day, and every site started takes its homes and
  floor area off the day's demand, so developers stop once the need is met.
  A world with no people simulated (tests, demos) wants everything. The
  player can also start one by hand. `growth off` in the console stops it;
  `demand` prints the demand. **The demand indicator**: a legend titled
  Demand, shown while a zoning tool is in hand or the zoning map is on, has
  a row per use with its demand and what is still wanted (farms only when
  a farm looked for land); its swatch fades as the demand falls. Not yet:
  land value and rents deciding which plots pay best (M4), developers
  choosing what to build on a plot by its return (the building still comes
  from the zone's rules), and demand by district.
- **Redevelopment** (issue #259, `Core/Zoning/Redevelopment.cs`,
  `Simulation/Zoning/RedevelopmentSystem.cs`). Buildings level up by being
  replaced, never upgraded in place. Once a day developers look at every
  finished zoned building, in persistent-id order. One is worth replacing
  when the zone now on its whole plot (it may have been raised, or the
  building went up small) allows at least 1.5 times its floor area — worked
  out by generating the biggest building the zone allows there, every storey
  it permits — it is at least 15 years old (unknown age, from older saves,
  counts as old enough), the city is short of the space the zone's main use
  needs (vacant homes for housing zones, vacant firm premises for the
  others: demand 1000 ‰ with none empty, 0 at 10 % empty, at least 500 ‰
  needed) and the land is worth at least 700 ‰ (sewage and floods blight
  it). Such a building then has a small daily chance — about once in ten
  years for a case just over the line, up to three times likelier for a
  much bigger gain, scaled by demand, land value and broadband (as for new
  development) — with at most 2 starts a day, from a seeded stream of its
  own. It comes down through an ordinary demolition site (households lose
  their homes and firms their premises, as with any demolition; see
  [PEOPLE.md](../PEOPLE.md)), and the site remembers the plan
  (`UnderDemolition.RedevelopZone`, saved): as soon as it is clear the
  biggest building the zone allows goes up on the same plot (a package model
  only if it is 1.5 times the old floor area). If the plot's zoning changed
  meanwhile it is left free for ordinary development. `growth off` stops
  redevelopment too. **Later:** ruleset-tunable thresholds, demand from the
  demand model (#258), renovation, and heritage protection.
- **Look.** Stylised boxes at true size: walls in a palette colour, shop
  fronts, window bands, gable roofs on houses, flat roofs elsewhere; building
  and demolition sites go through the stages in [ASSETS.md](../ASSETS.md),
  "Building and demolition sites".
- **Regional styles** (issue #264, `Core.Zoning.BuildingStyles`), so a
  Lisbon street looks unlike an Amsterdam one. A style is a region's six
  wall colours, its tile and flat roof colours, and its eras. The region
  comes from a real map's place (the Low Countries from a box of their
  own, everywhere else from the place's time zone, `TimeZones.IdForPlace`);
  an invented map, or a place the table does not know, takes the ruleset's
  `country`; with neither, the generic look the game always had. Regions:
  generic, Iberian (lime white, ochre, salmon, azulejo blue; terracotta
  hipped roofs), Low Countries (brick; gables to the street; tall
  windows), British (red and yellow brick, stucco, slate), Nordic (Falu
  red, ochre; black roofs), Central Europe (pastel render, red-brown
  tiles), Mediterranean (ochre, sienna; low hipped roofs, then white flat
  roofs after 1945), North America (painted siding, front gables). An era
  is a span of build years compared like an asset's `available` and
  `discontinued` dates (from inclusive, until exclusive); it picks which of
  the region's colours buildings use, how a pitched roof is drawn (ridge
  along the street, gable to the street, hipped, or flat behind a
  parapet), how much of it rises, and the window band. Each building keeps
  the year it went up (`Building.BuiltYear`, saved from `zoning.buildings`
  version 3; buildings from OSM take `start_date`); 0, in older saves or
  untagged OSM buildings, means the game's start year. Presentation only:
  floors, roof kind and height stay the generator's, and the drawn roof
  never rises above them. The presenter recolours the six wall materials
  and the roofs when the style changes. Not yet: package models tagged by
  region (growables still come from every loaded pack, by date), a map or
  scenario choosing its style by name (`BuildingStyles.ById` is there for
  it), styles defined in packages or rulesets instead of code, and
  details beyond colour, roof and windows (balconies, cornices, tiles on
  façades).

- **Slopes** (issue #262, `Core.Zoning.SlopedSite`). Each kind of building
  takes plots up to a steepest slope, by its main use: homes 35 %, offices
  25 %, shops 20 %, farm buildings 18 %, industry 10 % (rise over run
  across the footprint). On a steeper plot nothing grows. The ground floor
  is level with the street (the higher front corner), so the entrance is on
  the street side; where the hill rises behind, the building is dug in at
  most a storey (3 m) and the floor rises above that, with steps up from
  the pavement as far as the front garden allows. Placing grades a pad into
  the plot through layer 1: the ground under the footprint goes to the
  floor level (cut at most 3 m, filled at most 1 m), with 1:1.5 batters back
  to the natural ground, never beyond the plot nor in its last metre on the
  street. The earth moved adds a day per 250 m³ to the build. The rest of
  the fall is drawn: a concrete plinth under 1.5 m, above that a base
  stepped down the slope in strips, each down to its own ground, where full
  storeys show on the low side as lower-ground floors with lit windows.
  Grown package models stand on the same base. The pad's earthworks are
  dug slower and priced dearer in hard or wet ground (issue #232, see
  [GEOLOGY.md](../GEOLOGY.md) "Where it is used"), which, with the
  foundations and basement, can put a developer off. Not yet: the pad's
  earthworks cost nobody money; the 8 m terrain grid blurs pads (the
  detail layer in the roadmap's "Adaptive terrain resolution" would sharpen
  them); a pad can lift or lower a neighbour's ground by up to one cell's
  interpolation; lower-ground floors are drawn but add no floor area.

- **Merging and splitting plots** (issue #260, `Core.Zoning.PlotChanges`,
  used by `DevelopmentSystem`). When a developer picks a free plot, a roll
  from its own seeded stream (`PlotChangeStream`; two numbers drawn per
  plot, whatever is chosen) decides whether it reshapes it first. In a
  dense zone (floor area ratio 1.5 or more) 3 in 10 developers merge it
  with the free plots beside it on the same street, left then right: same
  zone and road, facing the same way to within about 3.6°, street sides in
  line to 1.5 m, at most 1 m apart; up to 3 plots and twice the zone's
  widest frontage. The merged plot spans them, as deep as the shallowest,
  keeps the smallest key and its outer ends' open sides and corners, and
  gets one bigger building. In a sparse zone (floor area ratio under 1) a
  plot at least twice the zone's narrowest frontage is split half the
  time, at a place drawn to the half metre with both parts at least that
  narrowest frontage; the building takes the part on the plot's right as
  seen from the street (keeping its key) and the rest goes back to the
  layout, which relays it on the next rebuild. Medium zones do neither.
  Plots merged into a building placed earlier the same day are skipped;
  if nothing grows on the reshaped plot, the developer builds on the plot
  as laid out. Nothing new is saved: a merged or split plot only lasts
  while a building stands on it, and the building's saved plot
  (`Building.Plot`, `Building.PlotKey`) keeps it when plots are rebuilt on
  load; once demolished the land is laid out afresh.
  `DevelopmentSystem.MergeAndSplit` turns it off. Not yet: demand and land
  value deciding when merging or splitting pays (the chances and
  thresholds are constants in code, not ruleset values), redeveloping
  across plots that already hold buildings (assembling a block from old
  houses), and the player merging or splitting plots by hand.

**Open:** land value deciding what developers build; real plots in their
own outline and those that touch no street (OSM and cadastre plots are
otherwise laid, see "Real plots" above);
heritage protection; ageing and renovation.
