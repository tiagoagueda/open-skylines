using System;
using System.Collections.Generic;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Commands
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
            { typeof(BuildRoundaboutCommand), Permissions.RoadsBuild },
            { typeof(AddStructureDeckCommand), Permissions.RoadsBuild },
            { typeof(BulldozeRoadCommand), Permissions.RoadsDemolish },
            { typeof(TerraformCommand), Permissions.TerrainShape },
            { typeof(CleanUpContaminationCommand), Permissions.TerrainShape },
            { typeof(CommissionSurveyCommand), Permissions.TerrainShape },
            { typeof(RestorePitCommand), Permissions.TerrainShape }, // issue #135

            // Planning and buildings.
            { typeof(PaintZoneCommand), Permissions.PlanningZone },
            { typeof(ChangeLandUsePlanCommand), Permissions.PlanningLandUsePlan },
            { typeof(RestoreLandUsePlanCommand), Permissions.PlanningLandUsePlan },
            { typeof(CreateDistrictCommand), Permissions.PlanningDistricts },
            { typeof(RenameDistrictCommand), Permissions.PlanningDistricts },
            { typeof(SetDistrictColourCommand), Permissions.PlanningDistricts },
            { typeof(DeleteDistrictCommand), Permissions.PlanningDistricts },
            { typeof(PaintDistrictCommand), Permissions.PlanningDistricts },
            { typeof(SetDistrictDeliveryWindowCommand), Permissions.PlanningDistricts }, // issue #182
            { typeof(PlaceBuildingCommand), Permissions.BuildingsPlace },
            { typeof(DemolishBuildingCommand), Permissions.BuildingsDemolish },
            { typeof(PlaceUndergroundMallCommand), Permissions.BuildingsPlace },
            { typeof(RemoveUndergroundMallCommand), Permissions.BuildingsDemolish },
            // Social housing is a public service (issue #267): taking a building into the stock or giving it back.
            // Cable cars (issue #196): built and removed as transport facilities, coloured like lines.
            { typeof(AddCableCarLineCommand), Permissions.TransportFacilities },
            { typeof(RemoveCableCarLineCommand), Permissions.TransportRemove },
            { typeof(SetCableCarColourCommand), Permissions.TransportLines },
            { typeof(TakeIntoSocialHousingCommand), Permissions.ServicesBuild },
            { typeof(ReleaseSocialHousingCommand), Permissions.ServicesBuild },
            // Public service buildings name their own (services.build, services.level or
            // state.services, by who runs the service): ServiceCommands.cs.
            { typeof(PlaceAssetsCommand), Permissions.PropsPlace },
            { typeof(RemovePlacedAssetsCommand), Permissions.PropsPlace },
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

            // Transport.
            { typeof(PlaceTransportFacilityCommand), Permissions.TransportFacilities },
            { typeof(RemoveTransportFacilityCommand), Permissions.TransportRemove },
            { typeof(AddBusLineCommand), Permissions.TransportLines },
            { typeof(SetBusLineBusesCommand), Permissions.TransportLines },
            { typeof(RemoveBusLineCommand), Permissions.TransportLines },
            { typeof(SetBusLineServiceCommand), Permissions.TransportLines },
            { typeof(SetBusLineTimetableCommand), Permissions.TransportLines },
            { typeof(SetBusLineMixCommand), Permissions.TransportLines },
            { typeof(SetBusLineStopsCommand), Permissions.TransportLines },
            { typeof(SetBusLineOutsideCommand), Permissions.TransportLines },
            { typeof(SetTransitFaresCommand), Permissions.TransportLines },
            { typeof(BuyTransitVehiclesCommand), Permissions.TransportLines },
            { typeof(SellTransitVehiclesCommand), Permissions.TransportLines },

            // Money.
            { typeof(SetTaxRateCommand), Permissions.FinanceTaxes },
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
            { typeof(DecideProposalCommand), Permissions.PoliticsDecide },
            { typeof(ProposeCoalitionCommand), Permissions.PoliticsCoalition },
            { typeof(EndCoalitionCommand), Permissions.PoliticsCoalition },
            { typeof(MakePromiseCommand), Permissions.PoliticsCampaign },
            { typeof(SetCampaignSpendingCommand), Permissions.PoliticsCampaign },
            { typeof(NoConfidenceCommand), Permissions.PoliticsMotion },

            // The game itself: the host's.
            { typeof(SetCalendarPaceCommand), Permissions.GamePace },
            { typeof(SetWeatherCommand), Permissions.GameWeather },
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
            // Until annexation, mergers (M7) and multiplayer, only the scenario editor and the console take a neighbour over (issue #305).
            "GovernNeighbourCommand",
        };

        /// <summary>Every command type the table governs, with its permission, for docs and tests.</summary>
        public static IEnumerable<KeyValuePair<Type, string>> Table => s_ByType;
    }
}
