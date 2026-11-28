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
  offices are run by the AI, so each player has only their office's tools;
  everything else is visible but greyed ("not your office's"). The mayor
  appoints, reshuffles and dismisses the team.
- **Elections.** Winning gives the head office. Losing gives the AI the head
  office, ends the term of everyone the head appointed, and seats the
  player in the opposition office (a councillor, a vereador): politics, not
  the town's tools.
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
| `max_holders` | How many hold it at once (default 1) |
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
| `roads.build` | Build roads and change their cross-section (the municipality's roads) | `BuildRoadCommand`, `BuildRoadGridCommand`, `SetCrossSectionCommand`, `BuildRoundaboutCommand`; road tools and presets |
| `roads.traffic` | Set junctions: lights, signs, priority, crossings, tolls (the municipality's roads) | `SetJunctionCommand`, `SetJunctionArmCommand`, `ResetJunctionCommand`, `SetJunctionRoundaboutCommand`; junction tool |
| `roads.demolish` | Bulldoze the municipality's roads | `BulldozeRoadCommand`; bulldoze |
| `terrain.shape` | Raise, lower, flatten, smooth, restore the ground; clean up contaminated ground; commission resource surveys; restore worked-out quarries and clay pits | `TerraformCommand`, `CleanUpContaminationCommand`, `CommissionSurveyCommand`, `RestorePitCommand`; terrain tools |
| `planning.zone` | Paint and remove zoning | `PaintZoneCommand`; zoning tools |
| `planning.land_use_plan` | Propose land-use plan changes | `ChangeLandUsePlanCommand`, `RestoreLandUsePlanCommand`; land-use plan tool (and its undo) |
| `planning.districts` | Add, rename, recolour, paint and delete districts | `CreateDistrictCommand`, `RenameDistrictCommand`, `SetDistrictColourCommand`, `PaintDistrictCommand`, `DeleteDistrictCommand`; district tool and panel |
| `buildings.place`, `buildings.demolish` | Start and demolish buildings; build and fill in underground malls | `PlaceBuildingCommand`, `DemolishBuildingCommand`, `PlaceUndergroundMallCommand`, `RemoveUndergroundMallCommand` |
| `props.place` | Place and remove props and trees | `PlaceAssetsCommand`, `RemovePlacedAssetsCommand`, `ClearPlacedAssetsCommand`; props tool |
| `utilities.build`, `utilities.remove` | Build and remove utility facilities and lines | `PlaceUtilityFacilityCommand`, `BuildSolarPlantCommand`, `BuildDamCommand` (weirs and small dams; a large dam the ruleset leaves to the state needs `state.grid`, as do power lines and substations on a layer the ruleset gives the state, such as the 150 to 400 kV grid, when asked of the state with `AsState`), `RemoveDamCommand`, `BuildUtilityLineCommand`, `LayRoadUtilityCommand`, `RemoveUtilityCommand`; utility tools |
| `utilities.operator` | Choose who runs a municipal utility; buy and sell power and water with neighbours | `SetUtilityOperatorCommand`, `SignTradeContractCommand`, `EndTradeContractCommand` |
| `services.build` | Build and pull down public service buildings (schools, clinics, stations...) the municipality runs | `PlaceServiceBuildingCommand`, `RemoveServiceBuildingCommand`; service placement tool (`services.*` tools) |
| `services.level` | Run them: open and close service buildings, set a service's level (the share of its staff the city pays for), the winter service, a flu vaccination campaign | `SetServiceBuildingOpenCommand`, `SetServiceLevelCommand`, `SetWinterServiceCommand` (ploughs and gritters), `SetVaccinationCampaignCommand` (as the clinics' owner: `state.services` where the state runs them); `winter` and `disease campaign` console commands |
| `transport.facilities`, `transport.remove` | Build and remove car parks, depots and stops | `PlaceTransportFacilityCommand`, `RemoveTransportFacilityCommand` |
| `transport.lines` | Open, change and close transit lines; set fares and fare zones | `AddBusLineCommand`, `SetBusLineBusesCommand`, `RemoveBusLineCommand`, `SetBusLineServiceCommand`, `SetTransitFaresCommand`; bus line tool and lines panel |
| `finance.taxes`, `finance.fees`, `finance.loans`, `finance.grants`, `finance.incentives` | Money | `SetTaxRateCommand`, `SetFeeCommand`, `TakeLoanCommand`, `RepayLoanCommand`, `ApplyForGrantCommand`, `SetIncentiveCommand`, `SetLandIncentiveCommand`, `SetTrainingProgrammeCommand`, `SetRenovationGrantCommand`, `SetRooftopSolarSubsidyCommand` |
| `finance.budget` | Share out the budget between departments | `SetBudgetSharesCommand` |
| `politics.vote`, `politics.propose`, `politics.decide`, `politics.referendum`, `politics.petition`, `politics.coalition`, `politics.campaign`, `politics.motion` | Politics | `SetPartyVoteCommand`, `WithdrawProposalCommand`, `DecideProposalCommand`, `CallReferendumCommand`, `StartPetitionCommand`, `ProposeCoalitionCommand`, `EndCoalitionCommand`, `MakePromiseCommand`, `SetCampaignSpendingCommand`, `NoConfidenceCommand` |
| `team.appoint`, `team.dismiss`, `team.delegate` | The team | `AppointCommand`, `DismissCommand`, `DelegateCommand` (also checked against the hierarchy) |
| `state.roads`, `state.rail`, `state.grid`, `state.services`, `state.taxes`, `state.oversight` | The central government's. `state.roads`: build, rebuild and remove state roads (trunk roads, motorways by default; the ruleset's road class owners), instead of `roads.build` and `roads.demolish`. `state.services`: build and run the services the ruleset gives the state or a private concession (below), instead of `services.build` and `services.level` | God mode; `BuildRoadCommand`, `SetCrossSectionCommand`, `BulldozeRoadCommand`, `BuildRoundaboutCommand` and the junction commands on state roads; their presets |
| `game.pace`, `game.weather`, `game.roles` | The game itself: always the host's | `SetCalendarPaceCommand`, `SetWeatherCommand`, `TakeOfficeCommand` |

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
neither. Looking is
never restricted.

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

## Where it lives

| Where | What |
| --- | --- |
| `Core/Politics/Governance` | The model, plain C#: `GovernanceDefinition`, `GovernanceReader` (with `DataTable`), `GovernanceState` (who holds what, appoint, dismiss, delegate, elections, saves), `Permissions`, `ToolPermissions`, `GovernanceSession`, `GovernanceText`. Linked into the pure .NET build |
| `Scripting/LuaData.cs`, `GovernanceCatalog.cs` | Lua tables to data; the hierarchies the packages declare |
| `Scripting/GovernanceSystem.cs` | Starts the government with the ruleset's hierarchy, follows elections and god mode, posts changes to the timeline |
| `Scripting/GovernanceSaveSection.cs` | Saved games (section `governance`) |
| `Commands/CommandQueue.cs`, `ApplyCommandsSystem.cs` | Every command carries its issuer; a command the issuer may not do is refused and posted to the timeline |
| `Commands/GovernanceCommands.cs` | `AppointCommand`, `DismissCommand`, `ResignCommand`, `DelegateCommand`, `TakeOfficeCommand` |
| `UI/Hud/Hud.cs` | Tools outside the local player's offices are greyed |
| `Core/Politics/Governance/GovernanceTeam.cs` | The team panel's model: every office level by level, its holders, who runs it while vacant, and what the viewer may do (appoint whom, dismiss, resign, delegate), from `GovernanceState.CanAppoint`, `CanDismiss`, `CanDelegate`, `IsPlayableBy` |
| `UI/Politics/TeamHud.cs` | The team panel (below) |
| `UI/Console/GovernanceConsole.cs` | The `gov` console command, kept for developers |
| `Tests/EditMode/GovernanceModelTests.cs`, `GovernanceScriptTests.cs` | Run in Unity and with `dotnet test DotNet/OpenSkylines.Pure.sln` (the script tests load the shipped files with the real interpreter; `git lfs pull` first so `Lua.dll` is there) |

For other systems:

| You want | Call |
| --- | --- |
| Whether the local player may do something | `GovernanceSession.LocalMay(Permissions.TransportLines)` |
| Whether a player may | `GovernanceSession.Allows(player, permission)` |
| Who holds an office | `GovernanceSession.Current.HoldersOf("treasurer")` |
| A command that is the rules' doing | `CommandQueue.EnqueueFromRules(command)` |
| The next game in co-op | `GovernanceSession.NextVacancies = VacancyPolicy.Ai` (the lobby, when it exists) |

The municipality's own territory exists (the governed municipality and its
neighbours, [MAPS.md](MAPS.md#municipality-boundary-and-territory)): outside
the scenario editor, zoning, the land-use plan and districts change only
inside it.

Not built yet: sub-municipal territory (a parish president acting only in their parish), assigning
elected sub-municipal offices to players, the AI acting in offices it runs,
and public disagreement inside the team.
