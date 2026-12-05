# Government hierarchy and playable roles

Who governs at each tier, which offices exist, who fills them, who answers
to whom, and what each office lets its holder do in the game. A ruleset
names a hierarchy; the game enforces it on every command and greys out
the toolbar tools that are not the player's to use. Design and decisions:
[design/POLITICS.md](design/POLITICS.md) (co-op, roles). Elections, votes
and taxes stay in the ruleset ([RULESETS.md](RULESETS.md)).

The game ships three hierarchies:

| Id | What it is |
| --- | --- |
| `core.rules/generic` | The default: a mayor elected through the municipal assembly, who appoints a deputy, a treasurer and heads of planning, public works, transport, utilities and services (the co-op roles); councillors; a region and a state run by the game |
| `core.rules-portugal/portugal` | Presidente da Câmara, vice-presidente and vereadores with pelouros, vereadores and deputados municipais, presidentes de junta (who sit ex officio in the assembleia), CIM or área metropolitana, CCDR, Governo |
| `core.rules-france/france` | Maire elected by the conseil municipal, adjoints (elected by the council, removed by its vote) and conseillers délégués with délégations, conseillers municipaux, intercommunalité, département with its préfet, région, État |

## How it plays

- **Single player.** The player holds the head office (the mayor). Offices
  nobody holds are run by their appointer, so the mayor has every tool of
  the town until they appoint someone. Appointing a player to an office
  hands that office's tools over.
- **Co-op.** Several players share a municipality, each in an office. Empty
  offices are run by the AI (which acts in them: [The game in its offices](#the-game-in-its-offices)), so each player has only their office's tools;
  everything else is visible but greyed ("not your office's"). The mayor
  appoints, reshuffles and dismisses the team. Who starts in which office
  is set in the lobby ([MULTIPLAYER.md](MULTIPLAYER.md#lobby)); the mayor
  may be a player or the AI. Each player sees their own role's panels first
  and hears the advisors of what they can fix: "Co-op roles" in
  [MULTIPLAYER.md](MULTIPLAYER.md#co-op-roles).
- **Elections.** Winning gives the head office. Losing gives the AI the head
  office, ends the term of everyone the head appointed, and seats the
  player in the opposition office (a councillor, a vereador): politics, not
  the town's tools. In multiplayer "the player" is the head the lobby
  seated, the same person on every machine (an AI head: elections move no
  person; [MULTIPLAYER.md](MULTIPLAYER.md#lobby)).
- **God mode.** The player also holds the state's head office, with its
  `state.*` permissions.
- **Delegation.** Some offices (a vereador with a pelouro, an adjoint, a
  deputy mayor) have no fixed area: the appointer hands them part of what
  they may do themselves, and can change or take it back at any time.
- **Votes.** An office marked `appointment_vote` or `dismissal_vote` sends
  the change to politics as a proposal of kind `office_appointment` or
  `office_dismissal`; the ruleset's `approvals` say who votes (France: the
  conseil municipal). Without an approval entry the mayor decides alone.
- **The rules are never refused.** Ruleset and scenario scripts, and
  decisions politics approved, act as `GovernanceActors.Rules`.
- **Plugins are not the rules.** A Lua plugin's commands are issued by the
  game's host (or by the player who used its tool or panel), go through the
  same check and through politics, and may only need permissions the plugin
  declared ([PLUGINS.md](PLUGINS.md), "Commands and governance").

## A governance file

A package lists its hierarchies in `manifest.toml`:

```toml
governance = ["governance/portugal.lua"]
```

A ruleset picks one: `governance = "portugal"` (in its own package),
`governance = "core.rules/generic"` (in another), or an inline table.
Without the key a ruleset uses `core.rules/generic`. A ruleset that names
one is checked against its elections: every body with `elections` must be
one of its `elections.bodies`.

The file returns one table. It holds only data (no functions).

```lua
return {
  id = "portugal",
  name = "Portugal",
  country = "PT",
  description = "...",

  levels = {                                   -- from the top; kinds: state, region, province,
    { id = "estado", name = "Estado", kind = "state" },   -- intermunicipal, municipality, sub_municipal
    { id = "municipio", name = "Município", kind = "municipality", parent = "estado" },
    { id = "freguesia", name = "Freguesia", kind = "sub_municipal", parent = "municipio" },
  },
  player_level = "municipio",                  -- default: the level of kind municipality

  bodies = {                                   -- bodies of several members
    { id = "camara", name = "Câmara Municipal", level = "municipio", elections = "camara" },
  },

  offices = {
    { id = "presidente_camara", name = "Presidente da Câmara", icon = "crown", level = "municipio",
      body = "camara", filled_by = "election", elected_by = "camara", head = true, playable = true,
      permissions = { "politics.*", "team.*", "finance.*", "roads.*" } },
    { id = "vereador_pelouro", name = "Vereador com pelouro", icon = "briefcase", level = "municipio",
      appointed_by = "presidente_camara", chosen_from = "camara", playable = true, max_holders = 16,
      permissions = { "politics.vote" }, delegable = { "finance.*", "roads.*" } },
  },

  opposition_office = "vereador",              -- optional
  state_office = "primeiro_ministro",          -- optional; default: the head office of the state level
  head_office = "presidente_camara",           -- optional; default: the head office of player_level

  permissions = { { id = "harbour.build_quay" } },   -- a mod's own permissions, optional
}
```

### Office keys

| Key | Meaning |
| --- | --- |
| `id`, `name`, `icon` | Names; `icon` is a Lucide name for the pictogram UI. Names are not translated (they are a country's proper names) |
| `level` | The level the office belongs to |
| `body` | The body it sits on or presides, optional |
| `filled_by` | `election`, `appointment` or `ex_officio`. Default: `appointment` with `appointed_by`, `ex_officio` with `holder_of`, else `election` |
| `elected_by` | For an elected office: the body whose vote fills it; leave out for a direct election |
| `appointed_by` | For an appointed office: the office whose holder appoints |
| `holder_of` | For an ex officio office: whoever holds that office holds this one too |
| `chosen_from` | The body appointees come from (recorded for the AI and the team panel) |
| `reports_to` | The office above in the chain of command. Default: `appointed_by` |
| `dismissed_by` | Offices whose holder may remove this one's. Default: the appointer for appointed offices, nobody for elected ones. Anyone above an appointed office in the chain of command may also remove its holder |
| `appointment_vote`, `dismissal_vote` | The change goes to politics first (kinds `office_appointment`, `office_dismissal`) |
| `head` | The head of government of its level. The player's level needs one, elected and playable |
| `playable` | `true`, `false` (run by the game) or `"god_mode"` |
| `max_holders` | How many hold it at once (default 1); for a territorial office, in each district |
| `territorial` | Each holder serves one district and acts on the map only there (below). Default: `true` for an office of a `sub_municipal` level, else `false` |
| `permissions` | What every holder may do (below) |
| `delegable` | What the appointer may hand to each holder, within what the appointer may do |

A wrong file fails when the game loads it, with a message naming the
place (`offices[3] ('treasurer'): 'appointed_by' names no office: 'mayr'`):
unknown keys, missing references, circles in `reports_to` or in
appointments, malformed or unknown permissions, delegation on an elected
office, a head office with several holders.

## Permissions

A grant is a permission id, an area (`finance.*`) or everything (`*`).

| Permission | Lets the holder | Commands and tools |
| --- | --- | --- |
| `roads.build` | Build roads and change their cross-section; close a road tunnel for works (issue #235); name, join and split streets (issues #566, #627) (the municipality's roads) | `BuildRoadCommand`, `BuildRoadGridCommand`, `SetCrossSectionCommand`, `RenameStreetCommand`, `JoinStreetsCommand`, `SplitStreetCommand`, `BuildRoundaboutCommand`, `CloseTunnelForWorksCommand`; road tools and presets, `tunnel close` |
| `roads.traffic` | Set junctions: lights, signs, priority, crossings, tolls, modal filters (bollards, bus gates; issue #168), lorry bans on single roads (issue #167; a district's is the `lorry_ban` policy), road tunnels' dangerous-goods categories (issue #235), a district's kerb parking rules: charge, time limit, residents' permits (issue #183; the parking policies in force there override them), movable bridges' opening rules and openings (issue #39) (the municipality's roads); speed zones painted over streets (issue #734) | `SetSpeedZoneCommand`, `SetJunctionCommand`, `SetJunctionArmCommand`, `ResetJunctionCommand`, `SetJunctionRoundaboutCommand`, `SetModalFilterCommand`, `SetRoadLorryBanCommand`, `SetTunnelDangerousGoodsCommand`, `SetDistrictParkingCommand`, `SetMovableBridgeRulesCommand`, `OpenMovableBridgeCommand`; `bridge` console command; junction tool (each road's lorry button), district panel's parking row, `parking zone` |
| `roads.demolish` | Bulldoze the municipality's roads | `BulldozeRoadCommand`; bulldoze |
| `terrain.shape` | Raise, lower, flatten, smooth, restore the ground; clean up contaminated ground; commission resource surveys; restore worked-out quarries and clay pits; build and remove retaining walls (issue #38) | `TerraformCommand`, `TerraformSlopeCommand` (an even slope between two points), `CleanUpContaminationCommand`, `CommissionSurveyCommand`, `RestorePitCommand`, `BuildWallCommand` and `RemoveWallCommand` for a retaining wall; terrain tools |
| `planning.zone` | Paint and remove zoning | `PaintZoneCommand`, `ZoneAreaCommand` (rectangle, strip along a road, block fill; issue #687); zoning tools |
| `planning.land_use_plan` | Propose land-use plan changes; propose expropriating a private building (issue #324; pulling it down besides also needs `buildings.demolish`); ask for and revoke environmental permits for quarries, mines and fields (issue #136); grant oil pipeline routes and take pipelines out (issue #255: the oil companies build and pay for them); propose listing a building as heritage or lifting its listing (issue #277); declare and lift protected views, which set height limits (issue #119) | `ChangeLandUsePlanCommand`, `RestoreLandUsePlanCommand`, `SetHeritageListingCommand`, `ProtectViewCommand`, `RemoveProtectedViewCommand`, `ExpropriateBuildingCommand`, `RequestExtractionPermitCommand`, `RevokeExtractionPermitCommand`, `BuildOilPipelineCommand`, `RemoveOilPipelineCommand`, `SellPropertyCommand` (selling municipal property, `sell_land`, issue #579); land-use plan tool (and its undo); `expropriate`, `permit`, `pipeline`, `heritage list\|delist` and `heightlimit view` console commands |
| `planning.districts` | Add, rename, recolour, paint and delete districts; mark and remove viewpoints (issue #790) | `CreateDistrictCommand`, `RenameDistrictCommand`, `SetDistrictColourCommand`, `PaintDistrictCommand`, `DeleteDistrictCommand`, `AddViewpointCommand`, `RemoveViewpointCommand`; district tool and panel, viewpoints panel |
| `buildings.place`, `buildings.demolish` | Start and demolish buildings (a protected historic one through politics, `heritage_demolition`, issue #324); build and fill in underground malls | `PlaceBuildingCommand`, `DemolishBuildingCommand`, `PlaceUndergroundMallCommand`, `RemoveUndergroundMallCommand`; `SetClearRuinsCommand` (`buildings.demolish`: ruins pulled down on their own, issue #690) |
| `props.place` | Place, move and remove props and trees | `PlaceAssetsCommand`, `RemovePlacedAssetsCommand`, `MovePlacedAssetCommand`, `ClearPlacedAssetsCommand`; props tool |
| `utilities.build`, `utilities.remove` | Build and remove utility facilities and lines | `PlaceUtilityFacilityCommand`, `BuildSolarPlantCommand`, `BuildDamCommand` (weirs and small dams; a large dam the ruleset leaves to the state needs `state.grid`, as do power lines and substations on a layer the ruleset gives the state, such as the 150 to 400 kV grid, and gas pipelines, mains and stations where it gives the state or a private operator that gas layer, drawn, placed or laid under roads, when asked of the state with `AsState`), `RemoveDamCommand` (a dam the state keeps asks `state.grid` instead, whoever asks, issue #827; not in the scenario editor), `ChooseDamVillageCommand` (a dam's resettlement village, issue #583), `BuildUtilityLineCommand`, `LayRoadUtilityCommand`, `RemoveUtilityCommand` (another level's lines and facilities are not the municipality's to take out, issue #818: done with `AsState`, it asks `state.grid` instead when anything of the state's would go; the same flag makes `SetCrossSectionCommand`, `BulldozeRoadCommand`, `BuildRoundaboutCommand`, `SetJunctionRoundaboutCommand`, `RemovePlacedAssetsCommand`, `MovePlacedAssetCommand` and `ClearPlacedAssetsCommand` ask `state.grid` besides their own permission when a buried line of the state's would change or go; without it a rebuilt road keeps the line and the others are refused); flood walls, levees, quays and canals (issue #38: `BuildWallCommand`, `FloodGateCommand`, `RepairWallCommand`, `RemoveWallCommand`, `DigCanalCommand`, `ReprofileCanalCommand` (a canal's width and depth along its line, issue #571), `RemoveCanalCommand`; the river flood response, whether flood gates close on a warning, issue #344: `SetFloodResponseCommand`; `state.grid` instead where the ruleset gives the state storm drainage, for flood walls and levees, or water sources, for quays and canals); utility tools |
| `utilities.operator` | Choose who runs a municipal utility; buy and sell power and water with neighbours; keep the grid ready for storms (trees trimmed back from the lines, line crews on standby) | `SetUtilityOperatorCommand`, `SignTradeContractCommand`, `EndTradeContractCommand`, `SetStormReadinessCommand` |
| `services.build` | Build and pull down public service buildings (schools, clinics, stations...) the municipality runs | `PlaceServiceBuildingCommand`, `RemoveServiceBuildingCommand`; service placement tool (`services.*` tools) |
| `services.level` | Run them: open and close service buildings, set a service's level (the share of its staff the city pays for), the winter service, a flu vaccination campaign, the epidemic response (advice, schools shut, lockdown), evacuating the low coast before a storm surge (issue #345), ordering and lifting an evacuation (issue #358), including a warning's own zone (#615), and choosing what is repaired first after a disaster (#767) | `EvacuateWarningCommand`, `SetRepairPriorityCommand`, `SetServiceBuildingOpenCommand`, `SetServiceLevelCommand`, `SetWinterServiceCommand` (ploughs and gritters), `SetVaccinationCampaignCommand` and `SetEpidemicResponseCommand` (as the clinics' owner: `state.services` where the state runs them), `EvacuateCoastCommand`, `OrderEvacuationCommand`, `LiftEvacuationCommand`; `winter`, `disease campaign`, `disease response`, `surge evacuate` and `evacuate` console commands |
| `transport.facilities`, `transport.remove` | Build and remove car parks, depots and stops, cable cars, monorails (issue #199), balloon fields and airship masts (issue #222), airports (issue #219) | `PlaceTransportFacilityCommand`, `RemoveTransportFacilityCommand`, `AddCableCarLineCommand`, `RemoveCableCarLineCommand`, `AddSkiRunCommand`, `RemoveSkiRunCommand` (ski runs, #426), `AddMonorailLineCommand`, `RemoveMonorailLineCommand`, `AddAirTourSiteCommand`, `RemoveAirTourSiteCommand`, `PlaceAirportCommand`, `RemoveAirportCommand`; `monorail`, `airtour` and `airport` console commands |
| `transport.lines` | Open, change and close transit lines; set fares and fare zones | `AddBusLineCommand`, `SetBusLineBusesCommand`, `RemoveBusLineCommand`, `SetBusLineServiceCommand`, a line's name (`SetTransitLineNameCommand`, issue #721), a funicular's and a helicopter shuttle's colour (`SetFunicularColourCommand`, `SetHeliLineColourCommand`; a cable car's is `SetCableCarColourCommand`, issue #828), `SetTransitFaresCommand`; what replaces worn vehicles (`SetFleetRenewalCommand`, issue #719); ferry lines with their piers (issue #215): `AddFerryLineCommand`, `RemoveFerryLineCommand`, `SetFerryColourCommand`, `SetFerryTimetableCommand`; a monorail's trains and colour (issue #199): `SetMonorailTrainsCommand`, `SetMonorailColourCommand`; helicopter shuttle lines (issue #425): `AddHeliLineCommand`, `RemoveHeliLineCommand`, and the flight corridors the player draws: `AddHeliCorridorCommand`, `RemoveHeliCorridorCommand`; a robotaxi service's service area (issue #423): `SetServiceAreaCommand`; bus line tool, robotaxi area tools, ferry tool, lines panel and the `heli` console command |
| `finance.taxes`, `finance.fees`, `finance.loans`, `finance.grants`, `finance.incentives` | Money | `SetTaxRateCommand` (a municipal tax; `state.taxes` for the state's), `SetFeeCommand`, `TakeLoanCommand`, `RepayLoanCommand`, `ApplyForGrantCommand`, `SetIncentiveCommand`, `SetLandIncentiveCommand`, `SetTrainingProgrammeCommand`, `SetRenovationGrantCommand`, `SetRooftopSolarSubsidyCommand` |
| `finance.budget` | Share out the budget between departments | `SetBudgetSharesCommand` |
| `politics.vote`, `politics.propose`, `politics.decide`, `politics.referendum`, `politics.petition`, `politics.coalition`, `politics.campaign`, `politics.motion`, `politics.lobby` | Politics (`politics.lobby`: ask the state for works and co-funding, issue #325) | `SetPartyVoteCommand`, `WithdrawProposalCommand`, `EnactPolicyCommand`, `RepealPolicyCommand` (`politics.propose`, then through politics), `DecideProposalCommand`, `SetCityNameCommand` (`politics.decide`: renaming the city, issue #626), `CallReferendumCommand`, `StartPetitionCommand`, `ProposeCoalitionCommand`, `EndCoalitionCommand`, `MakePromiseCommand`, `SetCampaignSpendingCommand`, `NoConfidenceCommand`; `LobbyForWorksCommand`, `LobbyForFundingCommand`, `LobbyForServiceCommand`, `LobbyForGridCommand`, `LobbyForGridFacilityCommand`, `ObjectToStateProjectCommand`, `LobbyMeetingCommand`, `WithdrawLobbyCommand` (`politics.lobby`; a state-run service the state then builds, `StateServiceCommand`, needs `state.services`, a line of its grid, `StateGridCommand`, or a station of it, `StateFacilityCommand`, `state.grid`; the works the state then builds, `StateWorksCommand`, come from the rules and name `state.roads` or `state.rail`) |
| `politics.territory` | Propose growing the municipality: annexing a neighbour's land, merging with a neighbour (issue #337; decided by the ruleset's `annexation` and `merger` approvals). Covered by the mayors' `politics.*` | `AnnexTerritoryCommand`, `MergeNeighbourCommand`; the Planning group's "Annex land" tool (issue #576); `territory annex` and `territory merge` console commands |
| `politics.agreements` | Negotiate, sign and end agreements with neighbouring municipalities and the region (issue #336; signing is decided by the ruleset's `agreement` approvals). Covered by the mayors' `politics.*` | `NegotiateAgreementCommand`, `SignAgreementCommand`, `EndAgreementCommand`; the `agreements` console command |
| `team.appoint`, `team.dismiss`, `team.delegate` | The team | `AppointCommand`, `DismissCommand`, `DelegateCommand` (also checked against the hierarchy) |
| `state.roads`, `state.rail`, `state.grid`, `state.services`, `state.taxes`, `state.oversight` | The central government's (issue #329: each is checked on the commands it covers). `state.roads`: build, rebuild and remove state roads (trunk roads, motorways by default; the ruleset's road class owners), instead of `roads.build` and `roads.demolish`. `state.rail`: the same for the state's railways (main, commuter and high-speed lines by default; the ruleset's `networks.rail` owners), and for the junction commands at a level crossing of one. `state.grid`: the dams, power lines and substations the ruleset gives the state. `state.services`: build and run the services the ruleset gives the state or a private concession (below), instead of `services.build` and `services.level`. `state.taxes`: set a tax the state sets (`set_by = "state"`: VAT, IMT, the state's income tax), instead of `finance.taxes`; no municipal vote. `state.oversight`: the state's say on local decisions, deciding proposals the ruleset leaves to the state (`by = "state"`) and giving the state's opinion where an approval asks for it (`state_opinion`) | God mode; `BuildRoadCommand`, `SetCrossSectionCommand`, `BulldozeRoadCommand`, `BuildRoundaboutCommand`, `BuildRoadGridCommand` (either of its two roads), `AddStructureDeckCommand` and the junction and lane commands on state roads and railways, their presets (`state.roads`, `state.rail`); `BuildDamCommand`, `RemoveDamCommand`, `SetDamRulesCommand`, `ChooseDamVillageCommand`, `BreakDamCommand`, `PlaceUtilityFacilityCommand`, `BuildUtilityLineCommand` asked of the state, and the removals and road works that would take out the state's lines, with `AsState` (issue #818; see the `utilities.build` row) (`state.grid`); the service commands (`state.services`); `SetTaxRateCommand` on a state tax (`state.taxes`); `DecideAsStateCommand`, `GiveStateOpinionCommand`, the politics panel's state buttons (`state.oversight`); `TransferNationalAssetCommand` (buying and selling national assets, issue #330: the asset's own, `state.roads`, `state.rail`, `state.grid` or `state.services`; see "National assets" in [POLITICS.md](POLITICS.md)) |
| `game.pace`, `game.weather`, `game.roles` | The game itself: always the host's | `SetCalendarPaceCommand`, `SetConstructionSpeedCommand` (construction speed), `SetGameSpeedCommand` (multiplayer pace), `SetWeatherCommand`, `TakeOfficeCommand`, `SetDisastersCommand`, `SetDisasterKindCommand` (`game.pace`: which disasters happen and how often, issue #765) |

**Services by who runs them.** A public service's permission follows the
ruleset's `services` table (`ServiceOwnership`, from `Rules.Activate`): a
service category takes the owner of the entry with its id (`police`,
`fire`, `health`...; a category the ruleset does not name is the
municipality's). The municipality's, shared and intermunicipal services
need `services.build` and `services.level`; the state's and private ones
(Portugal and France: health and hospitals, higher education, courts, prisons, the
post; the police is the state's too, but its `municipal_option` lets the
city build its own; generic: courts and prisons) need
`state.services`, which only god mode's offices hold (the head of
government, `playable = "god_mode"`). The commands also refuse a state-run
service outside god mode themselves ("The state runs this service."), so a
game without governance keeps the rule. Who runs a service also decides
who pays: the city's budget takes only its share of the upkeep and build
cost (`municipal_cost_share`; nothing for the state's and private
services, even when god mode builds them). The offices grant them as follows:

| Ruleset | `services.build` and `services.level` | `services.level` only |
| --- | --- | --- |
| Generic (`core.rules`) | Mayor, head of services (`services.*`); deputy mayor by delegation | District manager |
| Portugal | Presidente da Câmara; vice-presidente and vereadores com pelouro by delegation | Presidente da Junta de Freguesia |
| France | Maire; adjoints and conseillers délégués by delegation | Maire délégué |

The table lives in `Commands/CommandPermissions.cs` (commands) and
`ToolPermissions` (toolbar tools, by tool id). A mod's command implements
`IGovernedCommand` to name its permission, `IMultiGovernedCommand` when it
needs several at once (the parallel tool, `BuildParallelCommand`, needs
`roads.build`, `utilities.build` and `props.place` for the strands it lays),
or `IWorldGovernedCommand` when it
depends on what the command acts on (the road commands: a state road needs
`state.roads`). A HUD option can name its own permission (`HudMenuOption.Permission`). Commands not listed (demos,
cheats, the map editor, the rules' own bookkeeping) need none and are named in
`CommandPermissions.Ungoverned`; a test fails when a new command is in
neither. God mode's disasters (`TriggerDisasterCommand`,
`EndDisasterCommand`, issue #343) are among them: the
`GodModeDisasters` cheat chosen at the start is their permission. So is a
tunnel fire set off from the console or a scenario (`StartTunnelFireCommand`,
issue #235), an event like a flood. So are a player dropping out of a live
game and returning (`PlayerDroppedCommand`, `PlayerReturnedCommand`,
issue #376, "AI cover" below): the rules' only, and a copy a player issues is
refused by the command itself. Looking is never restricted.

**Cheats, demos and the scenario's events** (issue #501). Some of the
`Ungoverned` commands change the game rather than play it. They are listed in
`CommandPermissions.ChangesRules`:

- the console's demos: random trips, stub homes and jobs, settled
  households, the traffic and economy demos;
- the calendar jumping ahead, and construction finished at once;
- the scenario's own bookkeeping: `BeginRulesCommand`, `UnlockFeatureCommand`,
  `ObjectiveResultCommand`, `PlayOnAfterScenarioCommand`, scripted
  notifications and asset date overrides;
- the scenario editor's brushes: geology, territory, protected areas,
  contamination, census and building imports;
- events: outbreaks, epidemics, high water, tunnel fires, the surge climate
  and god mode's disasters;
- governing a neighbour.

A player gives one of these only in the scenario editor, when its cheat is
on, or holding `game.roles`, which only the host holds (all of `game.*` is
the host's). The cheats are `InstantConstruction` for finishing
construction, `GodModeDisasters` for the events and disasters, and
`GodModeGovernment` for governing a neighbour. A game with no government
and no multiplayer session (a single player's own console) allows them
too. The rules and the game's AI always may. Anything else is refused,
with a "Not your office's to do" note on the issuer's machine. The rest of
`Ungoverned` is bookkeeping any player may do: offices, a member's own
politics, presence and the traffic view.

**Politics acts for the issuer's party** (issue #546). Votes, petitions,
promises, campaign spending, referendums, coalitions and the mayor's
decisions are the player's party's. A player who changed party
(`GovernanceState.PartyOf`) is refused them. A motion of no confidence
and withdrawing a proposal act for the issuer's own party. A refusal is
shown on the issuer's machine only.

Every command that can go to politics as a proposal knows its issuer
(`IIssuedCommand`), and its proposal is sponsored by the issuer's own party
(`CommandSponsor.Of`). Those commands are:

- taxes, fees, loans, budget shares and fares;
- bus, tram and train lines;
- public service buildings and utility facilities (public works and
  contested projects);
- dams, extraction permits and heritage listing;
- expropriation and pulling down a protected building;
- policies, land-use plan changes and their undo;
- annexation, mergers and agreements with neighbours.

A player still in the player's party sponsors as before. One who changed
party sponsors for their new party, which is not the mayor's side, so even
small works go to a vote. The rules and the game's AI sponsor as the
player's party, unchanged. `Issuer` is never sent: `ApplyCommandsSystem`
sets it from the turn's sender.

The console's `time +N` and `time hh:mm` say before trying when they are
not allowed. Moving the calendar forward is one of the commands above that
change the rules: in a game with a government only the host may, or the
scenario editor.

## Territory

A sub-municipal office (a presidente de junta, a maire délégué, the generic
district manager) governs one part of the town, not all of it (issue #327).
Its territories are the map's districts (drawn with the district tool,
`planning.districts`; they lie inside the municipality): each holder
of a territorial office serves one district (`OfficeHolder.Territory`, its
number), and `max_holders` counts in each district (one presidente per
freguesia).

- **Where it acts.** A territorial office's grants that are about places
  (everything but `politics.*`, `team.*` and `game.*`: `Permissions.IsPlaceBound`)
  apply only at places inside its district. Its holder votes and campaigns
  like anyone, but places props, opens a school or builds only in their
  district, and never acts on the whole town at once (a service level, a
  tax, clearing every prop): those are city-wide. The rest of their offices
  (an ex officio seat in the assembly) are not territorial.
- **Commands at a place.** A command that acts somewhere implements
  `IPlacedCommand` (`PlacesIn`: the map positions); `ApplyCommandsSystem`
  checks every permission it needs at the district of each place
  (`GovernanceSession.AllowsAt`, `GovernanceState.PermissionsAt`). A
  command that is not placed is checked city-wide (`GovernedPlace.CityWide`).
  Placed so far: `PlaceAssetsCommand` (every copy), `MovePlacedAssetCommand` (where the asset stands and where it goes), `RemovePlacedAssetsCommand`
  (the brush's centre and every asset it would remove, issue #549: the centre
  and rim alone could miss a sliver of another district), `PlaceServiceBuildingCommand`,
  `RemoveServiceBuildingCommand`, `SetServiceBuildingOpenCommand` (the
  building), `TerraformCommand` (the brush's centre and eight points on its
  rim, `CommandPermissions.Circle`, issue #547), `TerraformSlopeCommand` (both
  ends' circles and the strip's middle and edges every 32 m, issue #699). Refused outside the district: "Only in the district your office
  serves".
  `GovernanceState` keeps each (player, place) permission set it works out
  (issue #558: the toolbar asks for every tool each frame) and drops them all
  as soon as a fingerprint of what they are made from changes: the holder
  lists, each holder's player, territory and delegation, the players who
  dropped out, the host and the vacancy policy. `PermissionsAt` returns a copy
  the caller may change.
- **The toolbar** asks whether the player may act somewhere
  (`GovernedPlace.Anywhere`), so a parish president keeps the props tool
  and is refused only where it is not theirs.
- **Filling one.** `Appoint` takes the district (`AppointCommand.Territory`;
  refused without one: "Choose the district this office serves"), and so do
  `SetElected` and `Seat` (the rules, for elections) and `TakeOffice` (the
  console's `gov role <office> <district>`). A person holds one seat of an
  office; the AI (party colleagues) may serve several districts, and
  `DismissCommand.Territory` removes just one of them. The team panel lists
  the seats with their district and offers appointments district by district
  (`TeamOffice.FreeTerritories`, from the districts the panel passes to
  `GovernanceTeam.Offices`).
- **Saves.** The `governance` section keeps each holder's district from
  version 2; holders in older saves serve none (they act nowhere on the map
  until appointed again). A deleted district leaves its holders with nowhere
  to act.

Shipped: the generic `district_manager` (appointed by the mayor, playable,
one per district: `services.level`, `props.place`), Portugal's
`presidente_junta` and France's `maire_delegue` (elected; the game does not
hold parish elections yet, so only the rules or the console seat them).

## The team panel

Players see and change the team in the **team panel**: the Team button
(pictogram: a network) in the toolbar's Politics group, or a click on the
role beside the city's name on the top bar. It shares the politics panel's
place, so one is open at a time. Pictograms first, words in tooltips:

- At the top, what the local player may do: one pictogram per area
  (roads, finance, politics...), every permission in the tooltip.
- Then each level of the hierarchy, from the state down, one card per
  office: the office's own pictogram (`icon`) and name, how it is filled and
  removed in the tooltip, and the areas it may act on. The player's own
  offices are marked.
- Under each office its holders (a person, or a robot for a party colleague
  the game plays), or a dashed circle when it is vacant, with whoever runs it
  meanwhile (or a robot when the game does).
- Actions, shown only where the rules allow them to the local player:
  appoint (a person with a plus: pick a party colleague, yourself or another
  player who may hold it), dismiss (a person with a cross), resign (leave,
  only your own appointed office) and delegation (a key, then one toggle per
  permission the appointer may hand: lit when given). An office marked
  `appointment_vote` or `dismissal_vote` says "goes to a vote" in the
  button's tooltip.

Every action is a governance command (`AppointCommand`, `DismissCommand`,
`ResignCommand`, `DelegateCommand`), so the rules are checked again when it
applies, a refusal is posted to the timeline, and a change that needs a vote
becomes a proposal. The panel lists the players it knows (the local player
and anyone holding an office) until a co-op lobby gives it the roster
(`GovernanceTeam.Offices(state, viewer, players)`).

The panel also carries a member's own politics (next section): a megaphone
on your own seat in the team (speak out), and beside what you may do, a
ballot (run against the head) and a flag (change party: one button per
other party). The head sees none of them. A party colleague's tooltip
gives their loyalty.

## The team's politics

Team members disagree, in public, and the fired stay in the game
(issue #328; design: [design/POLITICS.md](design/POLITICS.md), "Disagreement is
politics"). The team is the appointed offices of the player's level. What
anyone says in public is a `TeamStatement`, published as politics news of
kind `team`, so it moves opinion like any story: against the governing
party, and for the party a defector joined (a quiet copy for that party,
not shown in the feed or the timeline: `NewsItem.Importance` -1).

- **Party colleagues the game plays** have a loyalty to the head, 0 to
  10 000 (start 7 000). Once a month it moves a quarter of the way towards
  1 000 + ¾ of the head's approval; firing a colleague shakes the rest
  (-1 500 each), taking responsibilities back from one costs them 2 000,
  handing them more gives 500. Below 4 000 they criticise the head in
  public (at most every 90 days); below 1 500 they resign in protest.
  All of this only while a person is the head.
- **Former members.** Someone fired, or a colleague who quit in protest,
  is kept (`GovernanceState.FormerMembers`, at most 20). A month later a
  colleague the game plays decides: fired, they run against the head at the
  next election (to win the job back or replace them); quit, they join the
  rival party nearest the governing party's line. During the campaign they
  campaign every month. After the election their story is over.
- **People decide for themselves** (any person but the head): speak out
  (`SpeakOutCommand`, a team member, at most every 30 days), change party
  (`ChangePartyCommand`; the party players start in brings them home) and
  run against the head (`RunAgainstMayorCommand`, for the party they
  changed to, if any). A defector or a candidate leaves the team. These
  commands need no office's permission (they are in
  `CommandPermissions.Ungoverned`): `GovernanceState` checks the issuer.
  Console: `gov speak`, `gov party <id>`, `gov run`, `gov team`.

What a candidacy does at the polls is through opinion only: votes still go
to parties, and seating a person who wins against the head waits for the
co-op lobby (how it assigns elected offices is open).

## The game in its offices

An office the game runs acts (issue #328): one of the player's level that
no person holds or runs (a vacancy in co-op, `VacancyPolicy.Ai`; an office
the head gave a party colleague the game plays; the AI's own team after the
player lost an election). It has the office's own powers
(`GovernanceState.Allows(GovernanceActors.Ai, ...)`), and once a month
(`GovernanceState.StepTeam` returns true) `GovernanceSystem` asks
`OfficeAi.Plan` what to do and queues it as commands of
`GovernanceActors.Ai`, checked and gated by politics like a player's. The
head office is the AI mayor's (politics' agenda), not this.

Duties so far, for the first such office holding `finance.loans` (its own,
or delegated to a colleague the game plays): when the city is overdrawn,
borrow the overdraft and a month's spending (rounded up to 10 000, within
the debt limit, half the longest term; not under the state's oversight nor
while a loan waits for a vote); with three months' spending and the whole
loan to spare, repay the smallest loan (never the restructuring loan).
Other offices (services, transport, planning) do nothing yet.

**Saves.** The `governance` section keeps the team's politics from version
3 (loyalties, former members, changed parties, candidacies); older saves
start with a loyal team and nobody fired.

## AI cover

When a player drops out of a live game (issue #376,
[MULTIPLAYER.md](MULTIPLAYER.md#ai-cover)), the game runs their offices
until they return, as if those offices were vacant under
`VacancyPolicy.Ai`, while the player keeps them (`GovernanceState.Drop`,
`Return`, `IsDropped`, `HeadCovered`, `CoveredOffices`;
`Core/Politics/Governance/GovernanceCover.cs`):

- **Who acts.** A dropped player has no permissions and acts as no office.
  `GovernanceActors.Ai` gets their seats' powers (own grants and what was
  delegated to them, a territorial seat's only in its district), so
  `RunByAi` is true there and `OfficeAi` does the monthly duties. Vacant
  offices they ran as appointer go to the game too. The AI does not appoint,
  dismiss or delegate in their name (`ActsAs` stays false for it).
- **A dropped head.** `AiMayorSystem` governs: it builds by the governing
  party's own line and open build promises (`AiCover.Agenda`), and decides
  proposals awaiting the mayor's decision on the day before their deadline
  (`AiCover.Approves`), rather than let them lapse as refused. Politics' own
  AI mayor (`PoliticsWorld`'s monthly agenda, and in January tax changes
  towards the party's economic line, tabled as the mayor's proposals) runs
  too while `HeadCovered`, as it does when the player is in opposition.
- **What was in flight.** Their proposals stay open and go through politics
  as usual (votes, consultations, the state). Commands they had queued that
  apply after the drop are refused by `ApplyCommandsSystem` and never
  applied.
- **Return.** They act again in every office they still hold; one lost
  meanwhile by the rules (an election, the head's term ending, a dismissal)
  stays lost. What the game did while covering stays.
- **News.** Each covered office records a `CoveredByAi` event ("Player 2
  dropped out: the game runs Treasurer until they return"), each office
  taken back a `Returned` one; `GovernanceSystem` posts them to the timeline.
- **Saves.** The `governance` section keeps who has dropped out from
  version 4; older saves read with nobody dropped. In single player nobody
  ever drops, so nothing changes.

**Where drops come from.** Only the rules issue the two commands, and
nobody sends them over the network: each machine enqueues them with
`CommandQueue.EnqueueFromRules` when the lockstep session's turn for a tick
carries its own `PlayerDropped(P)` or `PlayerReturned(P)` entry, so every
machine applies them at the same tick. A copy with a player as issuer
(every command decoded from a peer carries its sender) is refused.

Not covered yet: a dropped player with no government running (no ruleset)
has nothing to cover and their commands are not refused.

## One government per municipality

In multiplayer a player may run a neighbouring municipality next to
another player's (issue #442; the lobby seats them:
[MULTIPLAYER.md](MULTIPLAYER.md#lobby), "Neighbours governed by players").
Each neighbour with players seated in it has a `GovernanceState` of its own
under the game's hierarchy: its offices, holders, delegations, team
politics, AI cover and permissions, apart from the governed municipality's
(`GovernanceSession.Current`, number 1 on the territory layer).

- **Who belongs where.** `GovernanceSession.MunicipalityOf(player)` is the
  neighbour the lobby seated them in, else the governed municipality (the
  AI, the rules and anyone watching too). `GovernmentOf(player)` is that
  municipality's government, `For(number)` a municipality's, `Local` the
  local player's. `Allows`, `AllowsAt` and `LocalMay` ask the actor's own
  government; with no neighbour governments (single player, one-municipality
  multiplayer) every one of them is `Current`, so nothing changes there.
- **Commands carry the municipality they act on.** A placed command
  (`IPlacedCommand`) and the commands that build on the land (roads, their
  cross-sections and roundabouts, the road grid, zoning, buildings and their
  demolition, district painting: `Commands/LandPlaces.cs`) act on the
  municipalities their places lie in (the territory layer,
  `CommandPermissions.MunicipalPlacesOf`); any other acts on its issuer's
  municipality, and a command done for a neighbour by the game
  (`InMunicipalityCommand`: what its politics enacted, the game's duties in
  its offices) on that neighbour. Once a neighbour has a government,
  `ApplyCommandsSystem` checks each permission against the government of the
  municipality acted on (`MunicipalChecks.Check`), at the district of each
  place: a neighbour's player acts only on their own land, and the governed
  municipality's players act on a player-run neighbour's land only through
  its government (so not at all unless they hold an office there). Land of a
  neighbour nobody governs as a player is checked as the governed
  municipality's, as before. Refused: "That is another municipality's land,
  and its own government's to decide." The land commands stay city-wide for
  a territorial office's district check, so single player is unchanged. The
  game's own permissions (`game.*`) follow the host wherever they play
  (`GovernanceSession.FollowHost`: every government has the same host).
- **City-wide commands in a neighbour.** Those that act only on the
  municipality's own budget and politics (`NeighbourCommands.CityWide`: a
  tax rate, a fee, a loan and its repayment, a party vote, deciding and
  withdrawing proposals, promises, campaign spending, a motion of no
  confidence, a new district) are a neighbour's player's to give in their
  own municipality. Everything else city-wide (a service level, a policy,
  the utilities' operator, the budget shares, renaming or deleting a
  district) acts on the governed municipality's town and is refused there:
  "This acts on the main municipality's whole town; in yours, act on your own
  land, your budget and your assembly."
- **Its own budget, politics and census** (`GovernanceSession.Worlds.cs`).
  Every neighbour government has a `MunicipalBudget` of its own (the
  economy's fiscal rules, its own starting cash, rates, fees and loans), a
  `PoliticsWorld` of its own (the governed municipality's political rules;
  its electorate is the households whose home lies on its land,
  `TerritoryVoters`; its city readings its budget and census,
  `NeighbourCity`) and a census (`MunicipalCensus`). They are made at a tick
  boundary (`EnsureNeighbourWorlds`, from the government system, on every
  machine), never when something only looks. While one of its players'
  commands applies, `GovernanceSession.EnterMunicipality` makes them the
  economy's budget (`EconomyWorld.Budget`, through `BudgetScope`; the
  governed municipality's is `HomeBudget`) and the running politics
  (`PoliticsSession.Current`, through `PoliticsSession.Scoped`; the governed
  municipality's is `PoliticsSession.Home`): what they build is paid from
  their budget, their tax and fee changes and loans go to their assembly
  under the ruleset's approvals, and what their politics enacts is carried
  out for them (`InMunicipalityCommand`, from the rules).
- **Its month.** On the first tick of a month the government system counts
  the households on each neighbour's land (`MunicipalCensusCount`: residents,
  adults, workers, job seekers, income, and what they owe under the
  neighbour's own rates), then closes its budget's month
  (`CloseNeighbourMonths`: those taxes and fees as `tax:residents`, the
  state's transfers by its residents, its upkeep and loans).
- **Its politics and elections.** Its politics steps a day at a time with
  the game (`StepNeighbourPolitics`): its assembly, proposals, votes,
  referendums and elections. Its elections are about its head as the lobby
  seated it (`ElectionPlayerOf`): winning keeps them the head office, losing
  gives it to the AI and seats them in the opposition, as in the governed
  municipality.
- **The team.** Appointments, dismissals, delegations, resignations, a
  member's own politics, `TakeOfficeCommand` and the AI cover's
  `PlayerDroppedCommand`/`PlayerReturnedCommand` act on the issuer's (or
  the player's) own government; an office that needs a vote goes to the
  neighbour's own assembly. Once a month the team's politics steps with its
  own politics' climate, and the game does its duties in the offices the
  neighbour leaves to it (`OfficeAi`, with its own treasury: borrowing when
  overdrawn, repaying when flush), as commands done for it.
- **Districts and territorial offices.** Districts are painted on a
  neighbour's governed land like the main municipality's (the district
  layer already takes governed neighbours' land); painting is a land
  command, so on a neighbour's land it is checked against its government at
  the district painted, and a neighbour's territorial offices (filled with
  the district, as anywhere) act only in their district there.
- **What the player sees.** The toolbar's greying, the team panel, the role
  on the top bar, the panels' co-op notes, the budget panel, the politics
  panel and the advisors (their budget and politics readings, through
  `EnterMunicipality`) follow `GovernanceSession.Local`. The top bar shows the
  neighbour's name, its residents from its census (`LocalMunicipality`; the
  neighbours' record until the first month is counted) and its own balance.
- **Saves.** The `governance` section (`GovernanceSession.SaveVersion` 6)
  follows the governed municipality's government with the neighbours'
  (number, then the same state, then, from layout 6, the person its
  elections are about, its budget, its politics with their layout, and its
  census) and who sits in them (player, neighbour), all bounded on reading
  (at most 253 governments and 1 024 seats, 64 MB a block; a bad number, a
  seat in a neighbour with no government, an unknown layout, a negative
  count are refused). A loaded budget and politics wait as saved until the
  next tick makes them (so a save from a machine that has not made them yet
  is the same). Layout 5 saves have no neighbour budgets or politics: they
  are made fresh at the next tick. Older saves have no neighbour governments.

**Its people.** When a neighbour comes to be governed, its record's
residents move into the homes standing on its land as households
(`TerritorySettlement`, issue #576; see [PEOPLE.md](PEOPLE.md), "Governed
neighbours"). They vote in the neighbour's own elections, not the main
municipality's (`IMunicipalVoters`: the people model's directory gives each
municipality its own households). Their taxes go to their own budget: the
economy is one, so they pay the main municipality's taxes and fees with the
rest, and once a month, when the neighbour's census is counted, each is
refunded those and charged its own municipality's instead, and the main
municipality hands what it took from them to the neighbour
(`transfer:neighbours_residents`); the neighbour receives what they owe
under its own rates (`tax:residents`). No money is made or lost.

**Its firms** (issue #576). When a neighbour comes to be governed, its
record's jobs become firms on the free sites of its land, through the
economy's own founding (`NeighbourFirms.Found`: each industry of the
catalogue in turn, each firm sized to the jobs left, within its industry's
workers and its site's floor). The business taxes the firms on a
player-run neighbour's land paid the main municipality last month, at the
main municipality's share, are handed to the neighbour each month
(`transfer:neighbours_firms`, `tax:firms`): zero-sum.

**Simplifications, by design for now.** A neighbour's firms pay the main
municipality's business tax rates (its own rates are its residents'). The advisors' readings of
the map (traffic, services, pollution) are the whole simulation's; only
their budget and politics readings follow the neighbour. A district lying
across two municipalities' land is checked where each stroke falls.

## Where it lives

| Where | What |
| --- | --- |
| `Core/Politics/Governance` | The model, plain C#: `GovernanceDefinition`, `GovernanceReader` (with `DataTable`), `GovernanceState` (who holds what, appoint, dismiss, delegate, elections, saves), `Permissions`, `ToolPermissions`, `GovernanceSession`, `GovernanceText`. Linked into the pure .NET build |
| `Scripting/LuaData.cs`, `GovernanceCatalog.cs` | Lua tables to data; the hierarchies the packages declare |
| `Scripting/GovernanceSystem.cs` | Starts the government with the ruleset's hierarchy, follows elections and god mode, posts changes to the timeline |
| `Scripting/GovernanceSaveSection.cs` | Saved games (section `governance`) |
| `Commands/CommandQueue.cs`, `ApplyCommandsSystem.cs` | Every command carries its issuer; a command the issuer may not do is refused and posted to the timeline |
| `Core/Politics/Governance/GovernanceSession.Municipalities.cs`, `GovernanceSession.Worlds.cs`, `NeighbourWorlds.cs`, `MunicipalChecks.cs`, `LocalMunicipality.cs`; `Core/Economy/BudgetScope.cs`; `Commands/MunicipalCommands.cs`, `LandPlaces.cs`; `Simulation/People/MunicipalCensusCount.cs` | One government per governed municipality (issue #442): the neighbours' own governments, budgets, politics and census, who belongs where, the check against the government of the municipality acted on, commands done for a neighbour, the top bar's figures |
| `Core/Politics/Governance/GovernanceCover.cs`, `Commands/MultiplayerCommands.cs` | AI cover for players who drop out of a live game ("AI cover"): `PlayerDroppedCommand`, `PlayerReturnedCommand` |
| `Commands/GovernanceCommands.cs` | `AppointCommand`, `DismissCommand`, `ResignCommand`, `DelegateCommand`, `TakeOfficeCommand`; a member's own politics: `SpeakOutCommand`, `ChangePartyCommand`, `RunAgainstMayorCommand` |
| `Core/Politics/Governance/GovernanceTeamPolitics.cs`, `OfficeAi.cs` | The team's politics (loyalty, speaking out, former members) and the game's duties in the offices it runs (below) |
| `UI/Hud/Hud.cs` | Tools outside the local player's offices are greyed |
| `Core/Politics/Governance/GovernanceTeam.cs` | The team panel's model: every office level by level, its holders, who runs it while vacant, and what the viewer may do (appoint whom, dismiss, resign, delegate), from `GovernanceState.CanAppoint`, `CanDismiss`, `CanDelegate`, `IsPlayableBy` |
| `UI/Politics/TeamHud.cs` | The team panel (below) |
| `UI/Console/GovernanceConsole.cs` | The `gov` console command, kept for developers |
| `Tests/EditMode/GovernanceModelTests.cs`, `GovernanceTeamPoliticsTests.cs`, `GovernanceScriptTests.cs` | Run in Unity and with `dotnet test DotNet/OpenSquare.Pure.sln` (the script tests load the shipped files with the real interpreter; `git lfs pull` first so `Lua.dll` is there) |

For other systems:

| You want | Call |
| --- | --- |
| Whether the local player may do something | `GovernanceSession.LocalMay(Permissions.TransportLines)` |
| Whether a player may | `GovernanceSession.Allows(player, permission)` |
| Who holds an office | `GovernanceSession.Current.HoldersOf("treasurer")` |
| A command that is the rules' doing | `CommandQueue.EnqueueFromRules(command)` |
| The next game in co-op | `LobbyStart.Arm(LobbyStart.Plan(lobby, localPlayer))`: sets `GovernanceSession.LocalPlayer` and `NextVacancies` (`VacancyPolicy.Ai` when the municipality is shared) and seats the lobby's head and roles when the government starts ([MULTIPLAYER.md](MULTIPLAYER.md#lobby)) |
| The government a player is checked against | `GovernanceSession.GovernmentOf(player)` (a neighbour's own, issue #442; `Current` in single player); the local player's: `GovernanceSession.Local` |
| A player dropped out of or returned to a live game | `CommandQueue.EnqueueFromRules(new PlayerDroppedCommand(player))`, `PlayerReturnedCommand`, from the session's turn entries on every machine ("AI cover") |

The municipality's own territory exists (the governed municipality and its
neighbours, [MAPS.md](MAPS.md#municipality-boundary-and-territory)): outside
the scenario editor, zoning, the land-use plan and districts change only
inside it.

Not built yet: parish elections (assigning
elected sub-municipal offices to players; the model takes the district,
[Territory](#territory)), more placed commands (zoning, buildings, roads and
terrain are still checked city-wide, so a territorial office cannot be given
them usefully); the game's duties in offices it runs beyond the treasury
([The game in its offices](#the-game-in-its-offices)).
