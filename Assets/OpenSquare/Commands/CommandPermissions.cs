using System;
using System.Collections.Generic;
using OpenSquare.Core.Politics;

namespace OpenSquare.Commands
{
    /// <summary>A command that names the permission it needs itself (mods' commands do this).</summary>
    public interface IGovernedCommand
    {
        /// <summary>The permission the issuer needs (<see cref="Permissions"/>), or null for none.</summary>
        string Permission { get; }
    }

    /// <summary>
    /// A command whose permission depends on what it acts on (changing or
    /// removing a state road needs the state's permission, a municipal one the
    /// municipality's). Asked just before it applies.
    /// </summary>
    public interface IWorldGovernedCommand
    {
        string PermissionIn(Unity.Entities.EntityManager em);
    }

    /// <summary>
    /// A command that needs several permissions at once, all of them (the
    /// parallel tool lays roads, utility lines and props in one go).
    /// </summary>
    public interface IMultiGovernedCommand
    {
        IEnumerable<string> PermissionsIn(Unity.Entities.EntityManager em);
    }

    /// <summary>
    /// A command that acts at places on the map (a prop, a service building,
    /// a brush stroke). Its permissions are checked at each place, so a
    /// territorial office (a parish president, issue #327) may do it only
    /// inside the district it serves. A command that is not placed acts on the
    /// whole municipality (<see cref="GovernedPlace.CityWide"/>).
    /// </summary>
    public interface IPlacedCommand
    {
        /// <summary>The map positions (x, z) it acts at; empty when it acts nowhere in particular.</summary>
        IEnumerable<Unity.Mathematics.float2> PlacesIn(Unity.Entities.EntityManager em);
    }

    /// <summary>A command that needs to know who issued it (appointments, dismissals).</summary>
    public interface IIssuedCommand
    {
        int Issuer { get; set; }
    }

    /// <summary>
    /// The permission each of the game's commands needs, checked against the
    /// issuer's offices before it applies (<see cref="ApplyCommandsSystem"/>).
    /// Commands not listed (scripts' bookkeeping, demos, cheats, the map
    /// editor) need none. The table is the single place to look up which
    /// office may do what; docs/GOVERNANCE.md lists it for players.
    /// </summary>
    public static class CommandPermissions
    {
        static readonly Dictionary<Type, string> s_ByType = new Dictionary<Type, string>
        {
            // Roads and the ground.
            { typeof(BuildRoadCommand), Permissions.RoadsBuild },
            { typeof(BuildRoadGridCommand), Permissions.RoadsBuild },
            { typeof(SetCrossSectionCommand), Permissions.RoadsBuild },
            { typeof(RenameStreetCommand), Permissions.RoadsBuild }, // issue #566
            { typeof(JoinStreetsCommand), Permissions.RoadsBuild }, // issue #627
            { typeof(SplitStreetCommand), Permissions.RoadsBuild }, // issue #627
            { typeof(BuildRoundaboutCommand), Permissions.RoadsBuild },
            { typeof(AddStructureDeckCommand), Permissions.RoadsBuild },
            { typeof(BulldozeRoadCommand), Permissions.RoadsDemolish },
            { typeof(TerraformCommand), Permissions.TerrainShape },
            { typeof(TerraformSlopeCommand), Permissions.TerrainShape },
            { typeof(CleanUpContaminationCommand), Permissions.TerrainShape },
            { typeof(CommissionSurveyCommand), Permissions.TerrainShape },
            { typeof(RestorePitCommand), Permissions.TerrainShape }, // issue #135

            // Planning and buildings.
            { typeof(PaintZoneCommand), Permissions.PlanningZone },
            { typeof(ZoneAreaCommand), Permissions.PlanningZone }, // issue #687
            { typeof(SetSpeedZoneCommand), Permissions.RoadsTraffic }, // issue #734
            { typeof(ChangeLandUsePlanCommand), Permissions.PlanningLandUsePlan },
            { typeof(RestoreLandUsePlanCommand), Permissions.PlanningLandUsePlan },
            { typeof(RequestExtractionPermitCommand), Permissions.PlanningLandUsePlan }, // environmental permits, issue #136
            { typeof(RevokeExtractionPermitCommand), Permissions.PlanningLandUsePlan },
            { typeof(BuildOilPipelineCommand), Permissions.PlanningLandUsePlan }, // issue #255: the oil companies build, the city grants the route
            { typeof(RemoveOilPipelineCommand), Permissions.PlanningLandUsePlan },
            { typeof(SetHeritageListingCommand), Permissions.PlanningLandUsePlan }, // issue #277: listing is part of the urban plan
            { typeof(ProtectViewCommand), Permissions.PlanningLandUsePlan }, // issue #119: protected views are part of the plan
            { typeof(RemoveProtectedViewCommand), Permissions.PlanningLandUsePlan },
            { typeof(CreateDistrictCommand), Permissions.PlanningDistricts },
            { typeof(RenameDistrictCommand), Permissions.PlanningDistricts },
            { typeof(SetDistrictColourCommand), Permissions.PlanningDistricts },
            { typeof(DeleteDistrictCommand), Permissions.PlanningDistricts },
            { typeof(PaintDistrictCommand), Permissions.PlanningDistricts },
            { typeof(SetDistrictDeliveryWindowCommand), Permissions.PlanningDistricts }, // issue #182
            { typeof(AddViewpointCommand), Permissions.PlanningDistricts }, // issue #790: the city's places on the plan
            { typeof(RemoveViewpointCommand), Permissions.PlanningDistricts },
            { typeof(SetDistrictParkingCommand), Permissions.RoadsTraffic }, // issue #183: kerb charges, time limits, residents' permits
            { typeof(SetMovableBridgeRulesCommand), Permissions.RoadsTraffic }, // issue #39: when a movable bridge opens
            { typeof(OpenMovableBridgeCommand), Permissions.RoadsTraffic },
            { typeof(PlaceBuildingCommand), Permissions.BuildingsPlace },
            { typeof(DemolishBuildingCommand), Permissions.BuildingsDemolish },
            { typeof(SetClearRuinsCommand), Permissions.BuildingsDemolish }, // issue #690: ruins pulled down on their own
            // Expropriation (issue #324): a public-utility declaration, part of planning; pulling it down besides needs no more.
            { typeof(ExpropriateBuildingCommand), Permissions.PlanningLandUsePlan },
            { typeof(PlaceUndergroundMallCommand), Permissions.BuildingsPlace },
            { typeof(RemoveUndergroundMallCommand), Permissions.BuildingsDemolish },
            // Social housing is a public service (issue #267): taking a building into the stock or giving it back.
            // Cable cars (issue #196): built and removed as transport facilities, coloured like lines.
            { typeof(AddCableCarLineCommand), Permissions.TransportFacilities },
            { typeof(RemoveCableCarLineCommand), Permissions.TransportRemove },
            { typeof(AddSkiRunCommand), Permissions.TransportFacilities },
            { typeof(RemoveSkiRunCommand), Permissions.TransportRemove },
            // Ferry lines (issue #215): opened, run and closed as transit lines (their piers come with them).
            { typeof(AddFerryLineCommand), Permissions.TransportLines },
            { typeof(RemoveFerryLineCommand), Permissions.TransportLines },
            { typeof(SetFerryColourCommand), Permissions.TransportLines },
            { typeof(SetFerryTimetableCommand), Permissions.TransportLines },
            { typeof(SetCableCarColourCommand), Permissions.TransportLines },
            { typeof(SetFunicularColourCommand), Permissions.TransportLines }, // issue #828
            { typeof(SetHeliLineColourCommand), Permissions.TransportLines }, // issue #828
            // Monorails (issue #199): built and removed as transport facilities; their trains and colour as lines.
            { typeof(AddMonorailLineCommand), Permissions.TransportFacilities },
            { typeof(RemoveMonorailLineCommand), Permissions.TransportRemove },
            { typeof(SetMonorailTrainsCommand), Permissions.TransportLines },
            { typeof(SetMonorailColourCommand), Permissions.TransportLines },
            // Balloon fields and airship masts (issue #222): transport facilities too.
            { typeof(AddAirTourSiteCommand), Permissions.TransportFacilities },
            { typeof(RemoveAirTourSiteCommand), Permissions.TransportRemove },
            { typeof(AddHeliLineCommand), Permissions.TransportLines },
            { typeof(RemoveHeliLineCommand), Permissions.TransportLines },
            { typeof(AddHeliCorridorCommand), Permissions.TransportLines }, // flight corridors the player draws (#425)
            { typeof(RemoveHeliCorridorCommand), Permissions.TransportLines },
            // A robotaxi service's service area (issue #423): where the operator may pick up and drop off.
            { typeof(SetServiceAreaCommand), Permissions.TransportLines },
            { typeof(TakeIntoSocialHousingCommand), Permissions.ServicesBuild },
            { typeof(ReleaseSocialHousingCommand), Permissions.ServicesBuild },
            // Public service buildings name their own (services.build, services.level or
            // state.services, by who runs the service): ServiceCommands.cs.
            { typeof(PlaceAssetsCommand), Permissions.PropsPlace },
            { typeof(RemovePlacedAssetsCommand), Permissions.PropsPlace },
            { typeof(MovePlacedAssetCommand), Permissions.PropsPlace }, // issue #591
            { typeof(ClearPlacedAssetsCommand), Permissions.PropsPlace },

            // Utilities.
            { typeof(PlaceUtilityFacilityCommand), Permissions.UtilitiesBuild },
            { typeof(BuildSolarPlantCommand), Permissions.UtilitiesBuild },
            { typeof(BuildUtilityLineCommand), Permissions.UtilitiesBuild },
            { typeof(LayRoadUtilityCommand), Permissions.UtilitiesBuild },
            { typeof(RemoveUtilityCommand), Permissions.UtilitiesRemove },
            { typeof(SetUtilityOperatorCommand), Permissions.UtilitiesOperator },
            { typeof(BuildUtilityGalleryCommand), Permissions.UtilitiesBuild },
            { typeof(RemoveUtilityGalleryCommand), Permissions.UtilitiesRemove },
            // Buying and selling power and water with neighbours (issue #245): the network's operator.
            { typeof(SignTradeContractCommand), Permissions.UtilitiesOperator },
            { typeof(EndTradeContractCommand), Permissions.UtilitiesOperator },
            // Storm readiness (issue #348): trimming trees back from the lines, line crews on standby; the grid's operator.
            { typeof(SetStormReadinessCommand), Permissions.UtilitiesOperator },
            // Evacuating the low coast before a storm surge (issue #345): civil protection, a municipal service.
            { typeof(EvacuateCoastCommand), Permissions.ServicesLevel },
            // Ordering and lifting an evacuation (issue #358): the mayor as head of the municipal civil protection.
            { typeof(OrderEvacuationCommand), Permissions.ServicesLevel },
            { typeof(LiftEvacuationCommand), Permissions.ServicesLevel },
            { typeof(EvacuateWarningCommand), Permissions.ServicesLevel }, // a warning's own zone (#615)
            { typeof(SetRepairPriorityCommand), Permissions.ServicesLevel }, // what is repaired first after a disaster (#767)

            // Transport.
            { typeof(PlaceTransportFacilityCommand), Permissions.TransportFacilities },
            { typeof(RemoveTransportFacilityCommand), Permissions.TransportRemove },
            { typeof(AddBusLineCommand), Permissions.TransportLines },
            { typeof(SetBusLineBusesCommand), Permissions.TransportLines },
            { typeof(RemoveBusLineCommand), Permissions.TransportLines },
            { typeof(SetBusLineServiceCommand), Permissions.TransportLines },
            { typeof(SetTransitLineNameCommand), Permissions.TransportLines }, // issue #721
            { typeof(SetBusLineTimetableCommand), Permissions.TransportLines },
            { typeof(SetBusLineMixCommand), Permissions.TransportLines },
            { typeof(SetBusLineStopsCommand), Permissions.TransportLines },
            { typeof(SetBusLineOutsideCommand), Permissions.TransportLines },
            { typeof(SetTransitFaresCommand), Permissions.TransportLines },
            { typeof(BuyTransitVehiclesCommand), Permissions.TransportLines },
            { typeof(SellTransitVehiclesCommand), Permissions.TransportLines },
            { typeof(SetFleetRenewalCommand), Permissions.TransportLines },

            // Money.
            // SetTaxRateCommand names its own: finance.taxes, or state.taxes for a tax the state sets (issue #329).
            { typeof(SetFeeCommand), Permissions.FinanceFees },
            { typeof(TakeLoanCommand), Permissions.FinanceLoans },
            { typeof(RepayLoanCommand), Permissions.FinanceLoans },
            { typeof(ApplyForGrantCommand), Permissions.FinanceGrants },
            { typeof(SetIncentiveCommand), Permissions.FinanceIncentives },
            { typeof(SetLandIncentiveCommand), Permissions.FinanceIncentives },
            { typeof(SetTrainingProgrammeCommand), Permissions.FinanceIncentives },
            { typeof(SetRenovationGrantCommand), Permissions.FinanceIncentives },
            { typeof(SetRooftopSolarSubsidyCommand), Permissions.FinanceIncentives }, // issue #36
            { typeof(SetBudgetSharesCommand), Permissions.FinanceBudget },
            { typeof(DeclareBankruptcyCommand), Permissions.FinanceBudget }, // accepting bankruptcy (issue #306); politics' copy comes from the rules

            // Politics.
            { typeof(SetPartyVoteCommand), Permissions.PoliticsVote },
            { typeof(CallReferendumCommand), Permissions.PoliticsReferendum },
            { typeof(StartPetitionCommand), Permissions.PoliticsPetition },
            { typeof(WithdrawProposalCommand), Permissions.PoliticsPropose },
            { typeof(EnactPolicyCommand), Permissions.PoliticsPropose }, // issues #318, #319: then through politics
            { typeof(RepealPolicyCommand), Permissions.PoliticsPropose },
            { typeof(DecideProposalCommand), Permissions.PoliticsDecide },
            { typeof(SetCityNameCommand), Permissions.PoliticsDecide }, // issue #626: the head names the city
            { typeof(ProposeCoalitionCommand), Permissions.PoliticsCoalition },
            { typeof(EndCoalitionCommand), Permissions.PoliticsCoalition },
            { typeof(MakePromiseCommand), Permissions.PoliticsCampaign },
            { typeof(SetCampaignSpendingCommand), Permissions.PoliticsCampaign },
            { typeof(NoConfidenceCommand), Permissions.PoliticsMotion },
            // Growing the municipality (issue #337): proposed by the mayor's side, decided by the ruleset's approvals.
            { typeof(AnnexTerritoryCommand), Permissions.PoliticsTerritory },
            { typeof(MergeNeighbourCommand), Permissions.PoliticsTerritory },
            // Lobbying the state (issue #325): the mayor's office asks; the state builds what it grants
            // (StateWorksCommand names its own, state.roads or state.rail, and comes from the rules).
            { typeof(LobbyForWorksCommand), Permissions.PoliticsLobby },
            { typeof(LobbyForFundingCommand), Permissions.PoliticsLobby },
            { typeof(LobbyMeetingCommand), Permissions.PoliticsLobby },
            { typeof(WithdrawLobbyCommand), Permissions.PoliticsLobby },
            { typeof(LobbyForServiceCommand), Permissions.PoliticsLobby }, // issue #579: a service the state runs
            { typeof(LobbyForGridCommand), Permissions.PoliticsLobby }, // issue #579: a line of the state's grid
            { typeof(LobbyForGridFacilityCommand), Permissions.PoliticsLobby }, // issue #608: a station of it (StateFacilityCommand names its own)
            { typeof(ObjectToStateProjectCommand), Permissions.PoliticsLobby }, // issue #579: the city's say on the state's projects
            { typeof(StateWorksCommand), Permissions.StateRoads },
            // Agreements with neighbours and the region (issue #336): the mayor's office negotiates;
            // signing agreed terms is what an approved agreement proposal carries out.
            { typeof(NegotiateAgreementCommand), Permissions.PoliticsAgreements },
            { typeof(SignAgreementCommand), Permissions.PoliticsAgreements },
            { typeof(EndAgreementCommand), Permissions.PoliticsAgreements },
            // God mode: the state's say on local decisions (issue #329).
            { typeof(DecideAsStateCommand), Permissions.StateOversight },
            { typeof(GiveStateOpinionCommand), Permissions.StateOversight },
            // God mode buying and selling national assets (issue #330) names its own (state.roads,
            // state.rail, state.grid or state.services, by the asset): TransferNationalAssetCommand.

            // The game itself: the host's.
            { typeof(SetCalendarPaceCommand), Permissions.GamePace },
            { typeof(SetConstructionSpeedCommand), Permissions.GamePace }, // how long building takes (#714)
            { typeof(SetGameSpeedCommand), Permissions.GamePace }, // a multiplayer game's shared pace (#371)
            { typeof(SetWeatherCommand), Permissions.GameWeather },
            { typeof(SetDisastersCommand), Permissions.GamePace }, // which disasters happen and how often (#765)
            { typeof(SetDisasterKindCommand), Permissions.GamePace },
        };

        /// <summary>
        /// Every permission <paramref name="command"/> needs in the world as it
        /// is now (empty for none). The issuer needs all of them.
        /// </summary>
        public static IEnumerable<string> AllFor(ISimCommand command, Unity.Entities.EntityManager em)
        {
            if (command is IMultiGovernedCommand multi)
            {
                foreach (string p in multi.PermissionsIn(em))
                {
                    if (p != null) yield return p;
                }

                yield break;
            }

            string one = For(command, em);
            if (one != null) yield return one;
        }

        /// <summary>
        /// Where <paramref name="command"/> acts, for territorial offices: the
        /// districts (<see cref="GovernedPlace.NoDistrict"/> outside every one)
        /// of its places, sorted, or <see cref="GovernedPlace.CityWide"/> alone
        /// for a command that is not placed (or no map is loaded).
        /// </summary>
        public static IReadOnlyList<int> PlacesOf(ISimCommand command, Unity.Entities.EntityManager em)
        {
            if (!(command is IPlacedCommand placed) || !Core.Terrain.MapSession.HasMap)
            {
                return s_CityWide;
            }

            var districts = new SortedSet<int>();
            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
            foreach (Unity.Mathematics.float2 xz in placed.PlacesIn(em))
            {
                districts.Add(Core.Terrain.Layers.DistrictLayer.At(map, xz));
            }

            return districts.Count == 0 ? s_CityWide : new List<int>(districts);
        }

        /// <summary>
        /// Where <paramref name="command"/> acts, by municipality (the territory
        /// layer's value) and district, for the check once neighbours have
        /// governments of their own (issue #442, <see cref="MunicipalChecks"/>):
        /// distinct pairs, sorted; null for a command that is not placed (or no map is loaded).
        /// </summary>
        public static IReadOnlyList<MunicipalPlace> MunicipalPlacesOf(ISimCommand command, Unity.Entities.EntityManager em)
        {
            // Placed commands, and the land commands (roads, zoning, buildings: LandPlaces), which stay city-wide for districts.
            IEnumerable<Unity.Mathematics.float2> where = command is IPlacedCommand placed ? placed.PlacesIn(em) : LandPlaces.Of(command);
            if (where == null || !Core.Terrain.MapSession.HasMap)
            {
                return null;
            }

            var seen = new SortedSet<(byte, int)>();
            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
            foreach (Unity.Mathematics.float2 xz in where)
            {
                seen.Add((Core.Terrain.Layers.TerritoryLayer.At(map, xz), Core.Terrain.Layers.DistrictLayer.At(map, xz)));
            }

            var result = new List<MunicipalPlace>(seen.Count);
            foreach ((byte municipality, int district) in seen) result.Add(new MunicipalPlace(municipality, district));
            return result.Count == 0 ? null : result;
        }

        static readonly int[] s_CityWide = { GovernedPlace.CityWide };

        /// <summary>The places a brush of <paramref name="radius"/> at <paramref name="centre"/> acts at, for <see cref="IPlacedCommand"/>: its centre and eight points on its rim.</summary>
        public static IEnumerable<Unity.Mathematics.float2> Circle(Unity.Mathematics.float2 centre, float radius)
        {
            yield return centre;
            for (int k = 0; k < 8; k++)
            {
                float a = k * (Unity.Mathematics.math.PI / 4f);
                yield return centre + radius * new Unity.Mathematics.float2(Unity.Mathematics.math.cos(a), Unity.Mathematics.math.sin(a));
            }
        }

        /// <summary>The permission <paramref name="command"/> needs in the world as it is now, or null for none.</summary>
        public static string For(ISimCommand command, Unity.Entities.EntityManager em) =>
            command is IWorldGovernedCommand world ? world.PermissionIn(em) : For(command);

        /// <summary>The permission <paramref name="command"/> needs, or null for none.</summary>
        public static string For(ISimCommand command)
        {
            if (command is IGovernedCommand governed)
            {
                return governed.Permission;
            }

            return command != null && s_ByType.TryGetValue(command.GetType(), out string permission) ? permission : null;
        }

        /// <summary>
        /// Commands that need no office on purpose: the console's cheats and
        /// demos, scenario bookkeeping, the scenario editor's own tools and the
        /// governance commands, which check the appointer themselves. A test
        /// fails when a new command is neither governed nor listed here.
        /// </summary>
        public static readonly IReadOnlyCollection<string> Ungoverned = new HashSet<string>
        {
            "AddRandomTripsCommand", "AddStubHomesAndJobsCommand", "AdvanceCalendarCommand", "AdvanceConstructionCommand",
            "BeginRulesCommand", "ClearTrafficCommand", "CreateMarkerCommand", "ObjectiveResultCommand", "PaintGeologyCommand", "PaintGeologyOverrideCommand", "RestoreGeologyCommand", "SeedContaminationCommand", "SeedOutbreakCommand", "PaintTerritoryCommand", "PaintProtectedAreaCommand",
            "PostNotificationCommand", "SetTrafficDetailCommand", "SetTrafficViewCommand", "SettleHouseholdsCommand", "SettleCensusCommand", "ImportOsmBuildingsCommand", "StartEconomyDemoCommand",
            "StartTrafficDemoCommand", "UnlockFeatureCommand", "PlayOnAfterScenarioCommand",
            // Asset date overrides come from policies once enacted (their proposal is what is governed) or the scenario.
            "SetAssetDateOverridesCommand", "RemoveAssetDateOverridesCommand",
            "AppointCommand", "DismissCommand", "DelegateCommand", "ResignCommand",
            // A member's own politics (issue #328): any person but the head, checked by GovernanceState.
            "SpeakOutCommand", "ChangePartyCommand", "RunAgainstMayorCommand",
            // Governing a neighbour as a municipality of its own (issue #305): the scenario editor's and the console's, and later
            // multiplayer's. In a game the governed way to take land over is annexation or merger (issue #337, politics.territory).
            "GovernNeighbourCommand",
            // Done for a neighbour governed by players (issue #442): checked as the command it carries, against that neighbour's government.
            "InMunicipalityCommand",
            // A neighbour's request for the city's land, once politics approved it (issue #576): the rules' only.
            "CedeTerritoryCommand",
            // A storm surge or river flood (issue #38) is the scenario's or the console's event, like an outbreak.
            "StartHighWaterCommand",
            // A fire in a road tunnel (issue #235): the scenario's or the console's event too.
            "StartTunnelFireCommand",
            // How big storm surges get on the map's sea (issue #345): the scenario's or the console's setting.
            "SetSurgeClimateCommand",
            // An epidemic of a chosen type (issue #353): the console's and the scenario's, like an outbreak.
            "StartEpidemicCommand",
            // God mode's disasters (issues #342, #343): the GodModeDisasters cheat is the permission (or a scenario's script).
            "TriggerDisasterCommand", "EndDisasterCommand",
            // A player dropping out of a live game and returning (issue #376): the rules' only (each machine enqueues them
            // from the session's own turn entries, never from the network); a player's copy is refused by the command itself.
            "PlayerDroppedCommand", "PlayerReturnedCommand",
        };

        /// <summary>
        /// The <see cref="Ungoverned"/> commands that change the game rather
        /// than play it (issue #501): the console's cheats and demos, the
        /// scenario's events and bookkeeping, the scenario editor's brushes.
        /// The rest of <see cref="Ungoverned"/> is bookkeeping any player may
        /// do (offices, a member's own politics, presence). A human issuer
        /// gives these only when <see cref="MayChangeRules"/>; the value is
        /// the cheat that also lets any player give it, or None.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, Core.Setup.Cheats> ChangesRules = new Dictionary<string, Core.Setup.Cheats>
        {
            { "AddRandomTripsCommand", Core.Setup.Cheats.None }, { "AddStubHomesAndJobsCommand", Core.Setup.Cheats.None },
            { "AdvanceCalendarCommand", Core.Setup.Cheats.None }, { "AdvanceConstructionCommand", Core.Setup.Cheats.InstantConstruction },
            { "BeginRulesCommand", Core.Setup.Cheats.None }, { "ClearTrafficCommand", Core.Setup.Cheats.None },
            { "ObjectiveResultCommand", Core.Setup.Cheats.None }, { "PlayOnAfterScenarioCommand", Core.Setup.Cheats.None },
            { "UnlockFeatureCommand", Core.Setup.Cheats.None }, { "PostNotificationCommand", Core.Setup.Cheats.None },
            { "PaintGeologyCommand", Core.Setup.Cheats.None }, { "PaintGeologyOverrideCommand", Core.Setup.Cheats.None },
            { "RestoreGeologyCommand", Core.Setup.Cheats.None }, { "SeedContaminationCommand", Core.Setup.Cheats.None },
            { "PaintTerritoryCommand", Core.Setup.Cheats.None }, { "PaintProtectedAreaCommand", Core.Setup.Cheats.None },
            { "SettleHouseholdsCommand", Core.Setup.Cheats.None }, { "SettleCensusCommand", Core.Setup.Cheats.None },
            { "ImportOsmBuildingsCommand", Core.Setup.Cheats.None }, { "StartEconomyDemoCommand", Core.Setup.Cheats.None },
            { "StartTrafficDemoCommand", Core.Setup.Cheats.None },
            { "SetAssetDateOverridesCommand", Core.Setup.Cheats.None }, { "RemoveAssetDateOverridesCommand", Core.Setup.Cheats.None },
            { "GovernNeighbourCommand", Core.Setup.Cheats.GodModeGovernment },
            { "SeedOutbreakCommand", Core.Setup.Cheats.GodModeDisasters }, { "StartEpidemicCommand", Core.Setup.Cheats.GodModeDisasters },
            { "StartHighWaterCommand", Core.Setup.Cheats.GodModeDisasters }, { "StartTunnelFireCommand", Core.Setup.Cheats.GodModeDisasters },
            { "SetSurgeClimateCommand", Core.Setup.Cheats.GodModeDisasters },
            { "TriggerDisasterCommand", Core.Setup.Cheats.GodModeDisasters }, { "EndDisasterCommand", Core.Setup.Cheats.GodModeDisasters },
        };

        /// <summary>
        /// Whether <paramref name="issuer"/> may give <paramref name="command"/>
        /// (true for every command not in <see cref="ChangesRules"/>). The
        /// rules and the game's AI always may; a player may in the scenario
        /// editor, in a game with no government and no multiplayer session (a
        /// single player's own console), when the command's cheat is on, or
        /// holding <c>game.roles</c>, which only the host holds of right
        /// (the game's own permissions, <c>game.*</c>). Deterministic: it reads
        /// the game's setup and the government, the same on every machine.
        /// </summary>
        public static bool MayChangeRules(ISimCommand command, int issuer)
        {
            if (command == null || !GovernanceActors.IsHuman(issuer) || !ChangesRules.TryGetValue(command.GetType().Name, out Core.Setup.Cheats cheat))
            {
                return true;
            }

            if (Core.GameSession.IsScenarioEditor)
            {
                return true;
            }

            if (cheat != Core.Setup.Cheats.None && (Core.Setup.GameSetup.Current?.Has(cheat) ?? false))
            {
                return true;
            }

            if (GovernanceSession.Current == null)
            {
                return !Multiplayer.MultiplayerRuntime.InSession;
            }

            return GovernanceSession.Allows(issuer, Permissions.GameRoles);
        }

        /// <summary>Every command type the table governs, with its permission, for docs and tests.</summary>
        public static IEnumerable<KeyValuePair<Type, string>> Table => s_ByType;
    }
}
