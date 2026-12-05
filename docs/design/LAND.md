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
- **Pending changes on the overlay.** While the plan overlay is up, every
  open proposal carrying a plan change (or an undo) shows in diagonal
  stripes of its new class's colour over the plan as it is, and the legend
  counts them. `PendingLandUsePlan` (`Commands/ZoningCommands.cs`) works out
  the cells from the open proposals and the plan as they are (where two
  overlap the newer wins; cells already of that class are left out);
  `LandUseTool` keeps them in a drawing-only layer it hands the terrain as
  `TerrainRenderer.OverlayMarks`, rebuilt when the open proposals or the
  plan change. Nothing of it is saved beyond the proposals themselves; once
  a proposal is enacted, rejected or withdrawn its stripes go.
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
  three years for a tower. Each day a site buys its day of building work
  from building firms, who hire workers and buy materials, and the share
  nobody could do holds it up (issue #276, `PrivateConstructionWork`; see
  "Private construction" in [ECONOMY.md](../ECONOMY.md)).
- **Construction speed** (issues #633, #714, `GameSetup.ConstructionSpeed`,
  `ConstructionSpeeds` in `Core/Setup/GameSetup.cs`). The ruleset's times
  are the realistic ones; the game builds at one of three speeds:

  | Speed | Time taken | A default-ruleset house (45-day permit, about 122 days of works) |
  | --- | --- | --- |
  | Realistic | the ruleset's | about 167 days |
  | Brisk | a fifth | about 34 days |
  | Fast | a fiftieth | about 4 days: a couple of minutes at a month an hour and 4× |

  Days are rounded up, never below one. It scales building permits, private
  building and demolition (redevelopment too), road building and
  rebuilding, tunnels, dams' building stages (not the filling) and
  airports. It does not change the calendar, permit fees, building prices,
  repairs, inspections and maintenance closures, disaster repairs or
  political and environmental approvals. A building keeps its realistic
  days (`Building.BuildDays`): its builders buy a realistic day's work each
  day of the shorter site, so a faster speed also buys less building work
  in all, and local builders are not asked for fifty times as much a day.
  The difficulty presets set it too (Hard: Brisk; [UI.md](../UI.md)
  "Difficulty"). The new-game screen offers **Fast** first and remembers the
  choice; a
  scenario may set it. Older saves, and a setup nobody chose (tests), are
  Realistic. During the game the pause menu changes it
  (`SetConstructionSpeedCommand`, the host's `game.pace`): what is under way
  takes the new speed too, the share done staying and the rest getting
  shorter or longer (kept in saved times, by integer arithmetic; whole-day
  works are rounded up, so switching back and forth can add days). The
  instant-construction cheat still finishes everything at once. Not yet: a
  script or console command to change it.
- **Building permits** (issue #323, `Core/Zoning/BuildingPermits.cs`, the
  ruleset's `building_permits`). Before work starts the developer waits for
  the permit: the site's `UnderConstruction.StartMs` is placement plus the
  permit's days for its gross floor area (Portugal: 120, 150 or 200 days by
  the RJUE), and its end is that much later too. Until then the builders,
  the weather and the economy leave it alone (they skip sites whose start is
  still to come) and the inspector says "Waiting for its building permit".
  The application pays the municipality the fee (`fee:building_permits`).
  Nothing new is saved: the start and end were saved already, so older
  saves load unchanged. Not built yet: the view still draws the site's
  hoarding and cabins while it waits, and permits are never refused (a
  plan change or a protected area after the application does not stop it).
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
  a farm looked for land); its swatch fades as the demand falls. Under
  the rows, one line gives **the single biggest reason** (issue #678,
  `DevelopmentDemand.MainReason`; `demand` prints it too): when attraction
  is under 30, whichever pulls it down more, too few jobs or a worse life
  than elsewhere; else, for the use in most demand (homes first on a tie,
  then the larger shortfall), the largest part of what is wanted: for
  homes the homeless, those who would move in or the empty homes moves
  need; for business no jobs (the job seekers' share outweighs the firms')
  or no shops, offices, industrial or farm space; or that what is wanted
  is empty or being built; or that taxes hold it back. Taxes weigh on
  demand (issue #828): each side's **tax pressure** (`TaxPressure`) is the
  mean, over the taxes that fall on it, of the rate in force as a share of
  the ruleset's own rate, which is taken as neutral (income, sales and
  home property taxes on households; profit and business property taxes
  on firms; a tax with no neutral rate is left out). At the neutral rate
  nothing changes; no tax counts for more than twice its neutral rate: at
  that rate or more the households that would move in, or the floor
  area firms look for, are 20 % fewer, and with no tax 20 % more
  (`DevelopmentDemand.TaxWeightPercent`, a default to tune). Taxes are
  named as the reason, before the others, when for the use in most demand
  they took away a tenth of what would be wanted and more than is still
  wanted ("Held back by taxes"). A household's satisfaction and the
  attraction of the city still do not count them. Not yet: taxes as a
  term of the city's attraction, rates by district,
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
  redevelopment too. An abandoned building (below) counts as old enough.
  Protected heritage (listed, or in a heritage area; see "Heritage
  protection" below) is never redeveloped.
  **Later:** ruleset-tunable thresholds and demand from the demand model
  (#258).
- **Ageing, renovation, dereliction and abandonment** (issue #269,
  `Core/Zoning/BuildingAgeing.cs`, `Simulation/Zoning/BuildingAgeingSystem.cs`).
  Every finished building has a `BuildingCondition` (saved with it): a
  condition from 0 to 1000 (`Percent`, 0 to 100, for the inspector and the
  look), the year it was last renovated, and whether it is abandoned. Once a
  month, in persistent-id order with a seeded stream of its own, each one
  wears: 2 thousandths a month (about 2.4 % a year), 1 more per 40 years of
  age (at most 2), 2 more when less than half of it is in use, 1 more on
  blighted land (land value below 700), 6 more for homes and shops inside a
  tanker jetty's or tank farm's safety distance, which are never renovated
  or brought back either (issue #428, see "Tankers and their terminals" in
  [TRANSIT.md](../TRANSIT.md)). Buildings found without one (just
  finished, or from older saves) start as new less the wear of their years,
  never below 400 (800 when the age is unknown). Below 600 a building is
  **worn**, and its owner may **renovate** it when that pays (land value at
  least 500, some demand for the space): 1.5 % a month just worn, up to
  4.5 % at the bottom, scaled by the land value and the municipality's
  incentive (`BuildingAgeingSystem.IncentivePermille`, 1000 for none) and,
  for private owners, the municipality's renovation grant (issue #312; see
  ECONOMY.md, "Incentives"), which also pays its share of the cost;
  renovation makes it as new at once. Below 300 it is **derelict**. A
  derelict building with nobody in it, or any below 100, is **abandoned**:
  its homes leave the housing market (households living there are evicted
  with notice, as in a demolition) and its firm premises go. An abandoned
  building keeps rotting until it is redeveloped, demolished, or brought
  back where the space is in demand (at least 500) on good land (1 % a
  month at best), with new premises. Worn and derelict homes are less
  attractive: their quality (30 to 70 of 100) follows the condition, and
  households choosing a home weigh a worn building's distance up to 2.5
  times further (`BuildingAgeing.AttractionPermille`). The building
  inspector shows the condition. **Later:** renovation taking time and
  money (a site, the owner's costs), the municipality's incentives and
  requirements from the ruleset script, derelict buildings lowering the
  land value around them, rents following the condition, households moving
  out of derelict homes. **The look** (issue #389, `Core/Assets/Weathering.cs`):
  worn buildings show grime and faded paint, a step more when derelict and
  near the bottom; an abandoned one is boarded up and its windows stay dark
  at night; renovation makes it clean again (see "Degradation" in
  [ASSETS.md](../ASSETS.md)).
- **Clearing ruins automatically** (issue #690, `GameSetup.ClearRuins`, off
  by default, saved in `core.game`; turned on or off in the toolbar's City
  group, **Disasters and ruins**, by `SetClearRuinsCommand`, permission
  `buildings.demolish`). While on, once a game day `RuinClearanceSystem`
  starts demolishing, in persistent-id order, every abandoned or burnt-out
  building and every one a disaster destroyed (its repair is then dropped);
  it comes down over the usual demolition days and frees its plot
  (`RuinRules.ShouldClear`). Left standing: a building still burning, one
  a disaster damaged short of destroying it (empty only while it is
  repaired), and protected heritage. An abandoned building that goes this
  way can no longer be brought back. Service buildings are not touched
  (damaged ones are closed while the city repairs them).
- **Land value** (issue #109, `Core/Economy/LandValue.cs`,
  `Simulation/Zoning/LandValueSession.cs`, map mode
  `UI/Hud/LandValueOverlay.cs`). A derived number layer, `land-value`, in €
  per m² of land on 8 m cells (see [LAYERS.md](LAYERS.md)), present only
  within 64 m of a road on the ground (not viaducts or tunnels): land further
  away is not building land and the layer is empty there. Each cell is an
  index times 250 € per m² (an ordinary street with nothing near is 1, the
  index runs from 0.3 to 3). The index multiplies: walkability (the
  `walkability` layer of #117, 0.85 to 1.15, neutral without it); a bonus of
  up to +40 % for services with quality or leisure points within their
  reach (scaled by staffing, added up to 100 points), +15 % for parks and
  nature in the land-use plan within 250 m, +25 % for water within 250 m,
  +10 % for standing 40 m above the ground 300 m around (a view), +10 % for
  tree cover (`tree-cover`, #115); up to -35 % for noise (`noise`, #110,
  from 45 to 75 dB, read in whole decibels); up to -30 % for fine particles
  (`air-pollution`, #112, from 2 to 30 µg/m³ above the background); up to
  -25 % for crime (`crime`, #287, index 10 to 60, `LandValue.CrimeLoss`); and
  0.9 to 1.1 for the city's demand for space (the mean of homes' and
  premises', from vacancy, as developers see it). Layers that do not exist
  count as neutral. The layer is rebuilt at the start of the tick after the
  roads or the service buildings (placed, moved, removed) change or a
  calendar month starts (`LandValueSystem`, or whichever reader comes
  first). New buildings change only the demand, which is read then. It is
  saved with that key (`zoning.land-value`, see [SAVES.md](../SAVES.md)), so a
  loaded game keeps the same values and rebuilds on the same tick as one
  never saved. **A
  plot's value** (`LandValueSession.PlotPermille`) is the layer's mean over
  the building's footprint against an ordinary plot, in thousandths, times
  what sewage problems and floods take off there (the sanitation field, as
  before); 1000 where the layer has nothing. It scales **home rents** (the
  stand-in rent by bedrooms; households pass over homes they cannot afford,
  and sitting tenants pay the new rent from the next month, as the housing
  market is recounted when the layer changes), **firm premises' rents and
  assessed values** (so business taxes), and is what **redevelopment** and
  **ageing** weigh (blight below 700, renovation from 500). The **map mode**
  (Overlays, Land value) tints building land pale to deep green, up to
  twice the ordinary value, with a legend and the value where the camera
  looks; it only reads the layer. **Why it is worth that** (issue #750,
  `LandValue.Explain`, `LandValueSession.Explain`): the legend lists the four
  factors that weigh most within 100 m of where the camera looks, and a
  building's card (Surroundings) its plot's value and the four for its plot,
  each as what it adds to or takes off the value. A factor's figure is its
  share of an ordinary plot for what adds up (services, parks, water, view,
  trees) and how far from 1 it multiplies for the rest, averaged over up to
  36 places of the area within reach of a road; under 1 % it is left out.
  The factors are read as things stand now (noise, air, trees and crime live;
  the rest as gathered at the first look since the last rebuild), so they can
  differ a little from the month's map, and looking never rebuilds it.
  Sewage and floods, uncollected waste, a waste facility nearby and a tanker
  terminal's safety distance, which the plot's figure takes off on top of
  the layer, are factors too (`LandValuePenalties`,
  `LandValueSession.PenaltiesAt`), each as how far from 1 it multiplies, and
  they count in the explained value as they do in the plot's. **Later:** derelict buildings and
  contaminated ground lowering it, heritage and landmarks raising it,
  demand by district and by use, developers choosing what to build by it,
  property tax from it, and its history.
- **Rents and prices** (issue #273, `Core.Economy.RentMarket`,
  `RentMarketSession`). Every asking rent is a base on an ordinary plot for
  a new building (homes: the stand-in rent by bedrooms; premises: a rate per
  m² by use) times the plot's value, the building's quality and its
  segment's **rent index**. Quality is from the condition
  (`BuildingAgeing.HomeQuality`, 70 new to 30 derelict): a new building pays
  in full, a derelict one 20 % less. There is an index for homes and one for
  each business use (shops, offices, industry, farming), 1000 at the start,
  between 500 and 3000. On the first day of each month (`RentMarketSystem`,
  after the housing market counts its homes and before households pay) each
  index moves with its vacancy against a natural one (homes 5 %, shops and
  offices 8 %, industry and farming 10 %; homes counted by the housing
  market without the social stock, premises by floor area, empty when no
  firm is in them): half the gap, at most 2 % a month either way, and not
  at all within 1 point of it, so rents are sticky. Sitting tenants and
  firms pay the month's asking rent (social tenants at most it). **Prices**
  for sales are months of rent (`RentMarket.PriceMonths`: homes 200, shops
  125, offices and industry 150, farming 200); a premises' assessed value,
  and so its business tax, is its price. Asking rents and prices:
  `ZonedHousingMarket.AskingRent`/`AskingPrice` per home number,
  `FirmSite.MonthlyRentCents`/`AssessedValueCents` per premises, or
  `RentMarket.Rent`/`Price` for anything else (owners, #274; home sales,
  #275). The indices are saved (`economy.rents`). **Later:** indices by
  district, rents fixed for a lease and raised at renewal (now every tenant
  pays the asking rent), underground mall units following the shops index,
  owners setting rents (#274), and sales (#275).
- **Owners** (issue #274, `Core/Zoning/BuildingOwnership.cs`,
  `Simulation/Zoning/BuildingOwnershipSystem.cs`). Every finished building
  has an owner (`BuildingOwner`, saved with it): a **landlord** (a private
  landlord or property firm, numbered 1 to 40, so one owns many buildings),
  the **firm** that uses its premises, the **households living in it**
  (owner-occupiers, each owning its home), the **municipality** (its social
  housing stock, #267) or the **state** (social housing a ruleset gives the
  state). Whenever the buildings or the stock change, a building without one
  gets one from what it is, never from who is in it, so a loaded game
  chooses the same (`BuildingOwnership.Choose`, a hash of the world seed and
  its persistent id): social housing is public; houses (one or two homes)
  are owner-occupied 75 % of the time, blocks of flats 45 %, else let by a
  landlord; industrial and farm works are their firm's half of the time
  (the first firm to move in; when it leaves they are sold to a landlord),
  everything else is let. A building taken into social housing becomes the
  municipality's at the stock's price; one given back is sold to a
  landlord, its tenants staying. **Money:** tenants' rents (the month's
  rent, #273) go to the owner, social tenants' to the budget as before;
  owner-occupiers pay no rent but their own costs, the home's upkeep (to the
  building) and a mortgage, 40 % of the market rent, which leaves the city
  (`BuildingOwnership.OwnerOccupierCostCents`), so owning is cheaper than
  renting and owners move for cost less often. Once a month firms renting
  premises pay their owner (the municipality's take goes to the budget's
  `property:rents`; a firm owning its works still pays the economy's
  premises rent, booked nowhere, as before), and owners pay the upkeep (40 €
  a home, 0.20 € a m² of business floor area; the social homes' upkeep stays
  the budget's own line). Private owners keep an account per building
  (`BalanceCents`, negative when they borrowed). **Renovation** (#269) is
  the owner's: it pays (250 € a m², from the account, or the municipality's
  share from the budget's `social_housing:renovation`), and how ready it is
  scales the chance: a landlord or firm with the money fully, one that must
  borrow half; owner-occupiers, who must agree, 80 %; the municipality only
  when its budget can pay. The building inspector shows the owner and last
  month's rents and upkeep. The record holds the day the owner got it and
  the price paid; a change of owner sets `Kind`/`OwnerId`, `SinceDay` and
  `PriceCents` and starts a fresh account.
- **Heritage protection** (issue #277, `Core/Zoning/HeritageListing.cs`,
  pure and tested in .NET by `HeritageListingTests`;
  `Simulation/Zoning/HeritageProtection.cs`, Unity tests
  `HeritageProtectionTests`; `Commands/HeritageCommands.cs`). A building
  is protected heritage when it is **listed** (`HeritageListed` on its
  entity, with the year it was listed; saved in `zoning.heritage`) or
  its footprint centre stands in a **protected heritage area** (the
  map's `protected` layer, see [MAPS.md](../MAPS.md), "Protected
  areas"). `HeritageProtection.IsProtected(em, building)` is what the
  rest of the game asks (`IsListed` and `InHeritageArea` for either
  alone). What a protected building refuses:
  - **Demolition** without approval: in a game it comes down only
    through a `heritage_demolition` proposal (see "Expropriation and
    heritage demolition" below, #324).
  - **Redevelopment**: developers never replace it with a bigger
    building (`RedevelopmentSystem`).
  - **Rooftop panels**: its households put no solar panels on its roof
    (`RooftopSolarOps`).
  - Zoning on heritage areas was already refused (#118); a listed
    building outside one keeps its zone but is not rebuilt.

  **Listing** (`SetHeritageListingCommand`, console `heritage list|delist
  [x z]`, needs `planning.land_use_plan`): the scenario editor and god
  mode list and delist at once. In a game listing is part of the urban
  plan, so it is a `land_use_plan_change` proposal (not contested;
  conservation for it, growth against); lifting a listing is as grave as
  demolition and is a `heritage_demolition` proposal (always contested,
  courts can hear a challenge). The approved copy (payload
  `zoning.heritage_listing`, by map point) is carried out once enacted.
  A delisted building in a heritage area stays protected by the area.
  **Real places:** OpenStreetMap buildings tagged `heritage=*` or
  `listed_status=*` (not "no") stand listed in a new game
  (`HeritageListing.ListedByTags`, `OsmBuilding.Heritage`, buildings file
  version 2; maps imported before keep none listed until imported
  again); `historic=*` alone does not list. The building inspector says
  when a building is listed (and since when) or in a heritage area.
  **Later:** heritage raising tourism and land value, a tool and
  inspector button for listing, listed service buildings and landmarks,
  listed buildings drowned by a reservoir counting like heritage land
  (#399), and the owner's duty to keep a listed building in repair.
- **Expropriation and heritage demolition** (issue #324,
  `Core/Zoning/Expropriation.cs`, `Commands/ExpropriationCommands.cs`).
  The municipality may expropriate a finished private building (a
  landlord's, a firm's or its owner-occupiers'; not social housing or the
  state's) with `ExpropriateBuildingCommand` (console `expropriate
  [demolish] [x z]`). In a game it is a proposal of kind `expropriation`
  (the ruleset says who decides: the default and Portuguese assemblies,
  France's préfet; courts can hear a challenge), contested when people
  live there; its cost is the compensation, the building at 800 € a m² of
  floor, its plot at 100 € a m² and 5 000 € for the procedure
  (`Expropriation.CompensationCents`), so the ruleset's tiers by amount
  apply. Once enacted the approved copy (saved as payload
  `buildings.expropriate`, naming the building's persistent id, so a
  building put up there meanwhile is not taken) pays it from the budget
  (`property:expropriation`) and makes the building the municipality's
  property (`BuildingOwner` kind municipality, owner id 1,
  `Expropriation.MunicipalPropertyId`, against 0 for the social housing
  stock): owner-occupiers are bought out at what they paid less their
  mortgage and rent from then on, tenants and firms stay and pay their
  rents to the budget (`property:rents`), and the budget pays its upkeep
  (`property:upkeep`). It stays the municipality's (it is not sold like
  social housing given back) unless it is taken into social housing,
  where it joins the stock. With `demolish` it is then pulled down.
  **Heritage demolition:** in a game a protected building (listed, or in
  a protected heritage area, `HeritageProtection.IsProtected`, #277)
  comes down only through politics: `DemolishBuildingCommand` submits a
  `heritage_demolition` proposal (always contested; one per building) and
  its approved copy (payload `buildings.demolish`) pulls it down once
  enacted, paying besides the demolition the survey, recording and
  salvage, 300 € a m² of floor and at least 50 000 €
  (`HeritageDemolition.CostCents`, budget line
  `property:heritage_demolition`). Other buildings come down as before.
  God mode skips both votes; the scenario editor neither votes nor pays.
  What became of a proposal or a refusal is posted on the planning
  timeline. **Later:** a tool and inspector button for expropriation,
  expropriating land with no building on it (plots, farmland), the
  municipality selling or letting what it expropriated, owners going to
  court over the compensation, dams' and roads' land going through the
  same proposal, and "heavily altering" a protected building (a
  redevelopment the owner asks for) needing the same approval.
- **Home sales** (issue #275, `HomeSales`, `HomeSaleRules` and
  `PropertyTransferTax` in `Core/Zoning/BuildingOwnership.cs`,
  `HomeSalesOps` in `Simulation/Zoning/BuildingOwnershipSystem.cs`). The
  homes of owner-occupied buildings (not social ones) are sold flat by
  flat: each household has its own deed (`Household.Tenure`, `HomePriceCents`,
  `MortgageCents`, `MortgagePaymentCents`, saved with it). A household
  moving into one (a newcomer, someone leaving home, a household moving or
  rehoused within the city) buys it at the asking price
  (`ZonedHousingMarket.AskingPrice`, 200 months' rent) when its savings,
  less a month's income kept back, cover a 10 % deposit and the property
  transfer tax, and the mortgage instalment (3.5 %, 30 years, an annuity)
  is at most 35 % of its income; it puts all its savings above that into
  the deposit. Otherwise it rents the flat from its owner, the rent going
  to the building's account like a landlord's. The buyer pays the transfer
  tax of the ruleset (`TaxBase.PropertyTransfer`: Portugal's IMT, with its
  own-home brackets through the `tax_due` hook; France's droits de mutation,
  the commune's 1.2 %; the default ruleset's 2 %), whose municipal share
  reaches the budget's `tax:<id>` line. An owner then pays each month its
  home's upkeep (to the building) and the instalment, which pays the
  mortgage down, until it is paid off. A household moving within the city
  sells first, at the asking price of the day, and keeps the price less
  what it still owes (the seller pays no tax); a partner moving in with
  someone sells theirs and the couple keeps the proceeds. A household that
  leaves the city or dies out sells outside the game; one whose building
  is pulled down loses the deed with it (its value and mortgage settled
  outside the city), and one whose building is taken into social housing
  is bought out at what it paid less its mortgage and rents from then on.
  The population a game starts with (and a census settlement) bought before
  the game: it owns where the building is owner-occupied, with half the
  price owed over 15 years, and paid no tax. Households from older saves
  have no deed (`HomeTenure.Unknown`) and own exactly when their building
  is owner-occupied, paying as before (40 % of the market rent) until they
  next move. A building finished so lately it has no owner yet counts as
  what `BuildingOwnership.Choose` will make it. Deterministic: main thread,
  household id order, integer and decimal arithmetic.
  **Later:** landlords as real firms with
  accounts across their buildings, owners setting rents and choosing
  tenants, ruleset-tunable shares and costs (and deposit, mortgage and
  affordability rules), whole buildings sold between landlords and firms
  (with the transfer tax on other urban property), buyers searching by
  price rather than rent, buy-to-let in landlord buildings, the deed and
  sales shown in the inspector, and the state's buildings besides social
  housing.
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
heritage raising tourism and land value (protection itself is built, see
"Heritage protection"); renovation requirements from the ruleset (the
grants are in, issue #312), and blight spreading to the land value around derelict
buildings (see "Ageing, renovation, dereliction and abandonment").

## Waterworks terrain grading (issue #624)

Quays, retaining walls, levees and canal banks grade the adaptive terrain
detail layer as well as coarse earthworks (`Core/Terrain/Waterworks.Detail.cs`).
Near a face the requested spacing is 1 m, easing to 2–4 m farther away;
64 m tiles share the finest spacing needed within each tile. A quay's apron
and dredged bed meet opposite sides of its face within a detail sample.
Concrete flood walls keep the ground beneath them. Road and plot walls use
the existing fine road-bed and pad grading.

Waterworks keep saved restoration records for the samples they own, including
overlapping structures. Removal restores the original surface where it has
not subsequently been edited, while preserving later structures and edits
at their absolute elevations. Old saves without restoration records retain
their earthworks. Play-time water reads the detail surface at its existing
grid samples; this does not increase the water simulation's resolution.
See [Waterworks in MAPS.md](../MAPS.md) for the construction and save rules.

## Rent and affordability map modes (issue #754)

Two map modes set what homes cost against what households earn
(`Core/People/Affordability.cs`, pure, tested by `AffordabilityTests`;
gathered on demand by `Simulation/People/AffordabilitySession.cs`, at most
every 5 s; `UI/Hud/AffordabilityOverlay.cs`). A home's cost is
`Household.MonthlyRentCents`: a tenant's rent (a social tenant's from its
income), or an owner's upkeep and mortgage instalment.

- **Rent and affordability** colours where people live by the share of
  income the homes within 150 m take (their costs summed over their incomes
  summed, at most 100 %). The note gives, where the camera looks, the share,
  the mean cost and income, and how many households pay more than they can
  afford (`HomeMoving.RentTooHigh`: over 40 % of income and over a twelfth
  of their savings); then the city's.
- **Displacement** colours where households were pushed out of their homes
  in the past 365 days, by how many within 150 m. The note splits them: moved
  for a cheaper home (`HouseholdMonthSystem.MoveHomes`, reason rent too
  high; counted at the old home), left the city while paying more than they
  could afford (the month's leavers; the cost need not have been their only
  reason), and lost their home (`HouseholdOps.LoseHome`: demolished,
  redeveloped or no longer fit to live in, whether or not another was found).

The displaced households are saved (`people.displacement`, see
[SAVES.md](../SAVES.md)), at most 4000, the oldest dropped first
(`Core/People/Displacement.cs`). Nothing in the simulation reads them or the
map modes, and a save from before has none.

Not yet: district and statistics figures and their history, young people and
movers who found no home they could afford, newcomers priced out before
arriving, where the displaced went, and rents by district (the rent index is
the city's).
