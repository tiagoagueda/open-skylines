using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Rules;
using OpenSquare.Simulation;
using Unity.Entities;

namespace OpenSquare.Scripting
{
    /// <summary>
    /// Which ruleset governs the current game. A scenario can impose one (the
    /// player cannot change it); otherwise the player picks one when starting
    /// a game; otherwise the game's default applies.
    /// </summary>
    public static class Rules
    {
        /// <summary>The ruleset the base game ships, in package core.rules.</summary>
        public const string DefaultRulesetId = "core.rules/default";

        /// <summary>The ruleset in force, or null before a game starts.</summary>
        public static Ruleset Current { get; private set; }

        /// <summary>True when a scenario imposed the ruleset, so the UI must not offer to change it.</summary>
        public static bool ImposedByScenario { get; private set; }

        /// <summary>
        /// God mode (the <c>GodModeGovernment</c> cheat): the player also acts
        /// as the central government, so whatever the state owns or decides
        /// becomes the player's to build, demolish, buy, sell and decide. Set
        /// when a game starts, from its setup; it stays for that game.
        /// </summary>
        public static bool GodMode { get; private set; }

        public static void SetGodMode(bool on)
        {
            GodMode = on;
            Core.People.SocialHousingRules.GodMode = on;
            Core.Services.ServiceOwnership.GodMode = on;
            Core.Economy.MunicipalBudget.GodMode = on; // the state's taxes (issue #329)
            Core.Transport.TransportRules.GodMode = on; // the state's rail depots and stations (issue #619)
        }

        /// <summary>
        /// True when the player may build, run, demolish, buy or sell what
        /// <paramref name="owner"/> holds: the municipality's own and shared
        /// things always, everything in god mode. Intermunicipal and private
        /// assets are negotiated or bought on the market, even in god mode.
        /// </summary>
        public static bool PlayerActsAs(GovernmentLevel owner) =>
            owner == GovernmentLevel.Municipality || owner == GovernmentLevel.Shared || (GodMode && owner == GovernmentLevel.State);

        /// <summary>
        /// Picks the ruleset to play with. A scenario's choice wins over the
        /// player's; a ruleset that is not loaded is an error, never a silent
        /// fallback, because the rules change the game.
        /// </summary>
        public static Ruleset Choose(IReadOnlyList<Ruleset> available, string scenarioRulesetId, string playerRulesetId, out bool imposed)
        {
            imposed = !string.IsNullOrEmpty(scenarioRulesetId);
            string wanted = imposed ? scenarioRulesetId : string.IsNullOrEmpty(playerRulesetId) ? DefaultRulesetId : playerRulesetId;
            Ruleset found = available.FirstOrDefault(r => r.FullId == wanted);
            if (found == null)
            {
                string have = available.Count == 0 ? "none" : string.Join(", ", available.Select(r => r.FullId));
                throw new ScriptException($"ruleset '{wanted}' is not loaded (loaded: {have})");
            }

            return found;
        }

        /// <summary>Makes a ruleset the one in force. Disposes the previous one.</summary>
        public static void Activate(Ruleset ruleset, bool imposedByScenario)
        {
            if (Current != null && Current != ruleset)
            {
                Current.Dispose();
            }

            Current = ruleset;
            ImposedByScenario = imposedByScenario;
            Core.Utilities.UtilityRules.Current = ruleset == null ? null : UtilityRulesOf(ruleset);
            Core.Utilities.TelecomEras.Current = ruleset?.Telecom?.Clone();
            Core.Utilities.RooftopSolarRules.Current = ruleset?.RooftopSolar?.Clone();
            // Invented maps build in the style of the ruleset's country (real maps in their place's).
            Core.Zoning.BuildingStyles.RulesetCountry = ruleset?.Country ?? string.Empty;
            // Money is shown in its currency (issue #772); amounts do not change.
            Core.Setup.Currency.Current = ruleset?.Currency ?? Core.Setup.Currency.None;
            // And their neighbours are named in it (issue #626).
            Core.Naming.CityNameCatalog.RulesetCountry = ruleset?.Country ?? string.Empty;
            Core.Transport.TransportRules.Current = ruleset == null ? null : TransportRulesOf(ruleset);
            Core.People.SocialHousingRules.Current = ruleset == null ? null : SocialHousingRulesOf(ruleset);
            Core.Services.ServiceOwnership.Current = ruleset == null ? null : ServiceOwnershipOf(ruleset);
            Core.Rail.RailRules.Current = ruleset == null ? null : RailRulesOf(ruleset);
            Core.Roads.RoadCostRules.Current = ruleset == null ? null : RoadCostRulesOf(ruleset);
            Core.Underground.TunnelRules.Current = ruleset?.Tunnels?.Clone();
            Core.Transit.TransitRules.Current = ruleset?.Transit;
            Core.Zoning.ZoneCatalog.Set(ruleset?.Zones, ruleset?.Construction);
            Core.Roads.RoadEngineering.Set(ruleset == null ? null : RoadLimitsOf(ruleset));
            Core.Roads.RoadSpeedRules.Current = ruleset == null ? null : RoadSpeedRulesOf(ruleset);
            Core.Transport.BusStopRules.Current = ruleset == null ? null : BusStopRulesOf(ruleset); // issue #824
            Core.Traffic.LorryRules.Current = ruleset == null ? null : LorryRulesOf(ruleset);
            Core.Transport.DeliveryWindows.RulesetDefault = ruleset?.Traffic?.LorryDeliveryWindow; // issue #182
            Core.Roads.RoadCurves.Set(ruleset == null ? null : RoadCurvesOf(ruleset));
            Core.Roads.Bridges.BridgeRules.Current = ruleset?.Bridges;
            Core.Traffic.TrafficPriorityRules.Current = ruleset == null ? null : TrafficPriorityRulesOf(ruleset);
            Core.Disasters.DisasterRules.Current = ruleset?.Disasters; // issue #342; null is the defaults
            Core.Disasters.EarthquakeRules.Current = ruleset?.Earthquakes?.Clone(); // issue #346; null is the defaults
            if (ruleset?.SchoolCalendar is Core.People.SchoolCalendar calendar) Core.People.SchoolCalendar.Current = calendar;
            else Core.People.SchoolCalendar.UseDefault();
            Core.People.PublicHolidayCalendar.Current = ruleset?.PublicHolidays; // issue #760; null is the default
        }

        /// <summary>Who goes first in traffic, from the ruleset's <c>traffic</c> table.</summary>
        public static Core.Traffic.TrafficPriorityRules TrafficPriorityRulesOf(Ruleset ruleset)
        {
            TrafficRules traffic = ruleset.Traffic;
            if (traffic == null)
            {
                return Core.Traffic.TrafficPriorityRules.Default;
            }

            Core.Traffic.PriorityRule junction = traffic.JunctionPriority switch
            {
                JunctionPriority.Left => Core.Traffic.PriorityRule.YieldToLeft,
                JunctionPriority.FirstToArrive => Core.Traffic.PriorityRule.FirstCome,
                _ => Core.Traffic.PriorityRule.YieldToRight,
            };
            Core.Traffic.TurnOnRedRule turnOnRed = traffic.TurnOnRed switch
            {
                TurnOnRed.KerbSideAfterStop => Core.Traffic.TurnOnRedRule.NearSideAfterStop,
                TurnOnRed.WhereSigned => Core.Traffic.TurnOnRedRule.WhereSigned,
                _ => Core.Traffic.TurnOnRedRule.Never,
            };
            return new Core.Traffic.TrafficPriorityRules(junction, traffic.RoundaboutPriority == RoundaboutPriority.Circulating,
                traffic.PedestrianPriorityAtCrossings, turnOnRed, traffic.EmergencySignalPreemption,
                traffic.TransitSignalPriority, traffic.TramPriority); // #430
        }

        /// <summary>
        /// Grade and clearance limits per kind of road, from the ruleset's road
        /// classes that name a <c>game_class</c>. The first class naming a kind wins.
        /// </summary>
        public static Func<Core.Roads.Lanes.RoadClass, (float grade, float clearance)?> RoadLimitsOf(Ruleset ruleset) => roadClass =>
        {
            string wanted = roadClass.ToString();
            RoadClassRule rule = ruleset.Traffic?.RoadClasses?.FirstOrDefault(c => string.Equals(c.GameClass, wanted, StringComparison.OrdinalIgnoreCase));
            return rule == null ? ((float, float)?)null : (rule.MaxGradeBp / 10_000f, rule.MinClearanceCm / 100f);
        };

        /// <summary>
        /// Speed limits per kind of road, for everyone and for heavy goods vehicles
        /// and buses, from the ruleset's road classes that name a <c>game_class</c>
        /// (the first class naming a kind wins).
        /// </summary>
        public static Core.Roads.RoadSpeedRules RoadSpeedRulesOf(Ruleset ruleset) => Core.Roads.RoadSpeedRules.From(roadClass =>
        {
            string wanted = roadClass.ToString();
            RoadClassRule rule = ruleset.Traffic?.RoadClasses?.FirstOrDefault(c => string.Equals(c.GameClass, wanted, StringComparison.OrdinalIgnoreCase));
            return rule == null ? ((int, int)?)null : (rule.SpeedLimitKmh, rule.HeavySpeedLimitKmh);
        });

        /// <summary>
        /// Where buses may stop per kind of road (issue #824), from the ruleset's road classes that
        /// name a <c>game_class</c> (the first class naming a kind wins; kinds none names keep the default).
        /// </summary>
        public static Core.Transport.BusStopRules BusStopRulesOf(Ruleset ruleset) => Core.Transport.BusStopRules.From(roadClass =>
        {
            string wanted = roadClass.ToString();
            RoadClassRule rule = ruleset.Traffic?.RoadClasses?.FirstOrDefault(c => string.Equals(c.GameClass, wanted, StringComparison.OrdinalIgnoreCase));
            return rule?.BusStops;
        });

        /// <summary>
        /// Where lorries may drive per kind of road (issue #166): the lanes one way from which
        /// they keep out of the overtaking lane, from the ruleset's road classes that name a
        /// <c>game_class</c> (the first class naming a kind wins).
        /// </summary>
        public static Core.Traffic.LorryRules LorryRulesOf(Ruleset ruleset) => Core.Traffic.LorryRules.From(roadClass =>
        {
            string wanted = roadClass.ToString();
            RoadClassRule rule = ruleset.Traffic?.RoadClasses?.FirstOrDefault(c => string.Equals(c.GameClass, wanted, StringComparison.OrdinalIgnoreCase));
            return rule?.LorryOffsideBanFrom;
        });

        /// <summary>
        /// Design speed and least curve radius per kind of road, from the ruleset's
        /// road classes that name a <c>game_class</c> (the first wins). The radius
        /// is a hard limit for classes that are not <c>urban</c>; urban streets may
        /// curve tighter at a lower advised speed. A class without a radius takes
        /// the standard one for its design speed.
        /// </summary>
        public static Func<Core.Roads.Lanes.RoadClass, (float designKmh, float radius, bool strict)?> RoadCurvesOf(Ruleset ruleset) => roadClass =>
        {
            string wanted = roadClass.ToString();
            RoadClassRule rule = ruleset.Traffic?.RoadClasses?.FirstOrDefault(c => string.Equals(c.GameClass, wanted, StringComparison.OrdinalIgnoreCase));
            if (rule == null)
            {
                return null;
            }

            float radius = rule.MinCurveRadiusCm > 0 ? rule.MinCurveRadiusCm / 100f : Core.Roads.RoadCurves.RadiusFor(rule.DesignSpeedKmh);
            return ((float)rule.DesignSpeedKmh, radius, !rule.Urban);
        };

        /// <summary>
        /// Road prices from the ruleset's <c>road_costs</c> table, owners from
        /// its road classes that name a <c>game_class</c> (the first class naming
        /// a kind wins; kinds no class names keep the default: trunk roads and
        /// motorways the state's, the rest the municipality's).
        /// </summary>
        public static Core.Roads.RoadCostRules RoadCostRulesOf(Ruleset ruleset)
        {
            Core.Roads.RoadCostRules rules = (ruleset.RoadCosts ?? Core.Roads.RoadCostRules.Default()).Clone();
            foreach (Core.Roads.Lanes.RoadClass c in (Core.Roads.Lanes.RoadClass[])Enum.GetValues(typeof(Core.Roads.Lanes.RoadClass)))
            {
                string wanted = c.ToString();
                RoadClassRule rule = ruleset.Traffic?.RoadClasses?.FirstOrDefault(r => string.Equals(r.GameClass, wanted, StringComparison.OrdinalIgnoreCase));
                if (rule != null)
                {
                    rules.Owners[(int)c] = rule.Owner switch
                    {
                        GovernmentLevel.Municipality => Core.Transport.TransportOwner.Municipal,
                        GovernmentLevel.Shared => Core.Transport.TransportOwner.Municipal,
                        GovernmentLevel.Intermunicipal => Core.Transport.TransportOwner.Regional,
                        GovernmentLevel.State => Core.Transport.TransportOwner.State,
                        _ => Core.Transport.TransportOwner.Private,
                    };
                }
            }

            return rules;
        }

        /// <summary>The utility ownership a ruleset's <c>networks</c> table gives, with its <c>concessions</c> terms.</summary>
        public static Core.Utilities.UtilityRules UtilityRulesOf(Ruleset ruleset)
        {
            Core.Utilities.UtilityRules rules = Core.Utilities.UtilityRules.FromOwners((network, part) => ruleset.NetworkOwner(network, part) switch
            {
                GovernmentLevel.Municipality => Core.Utilities.UtilityOwner.Municipal,
                GovernmentLevel.Shared => Core.Utilities.UtilityOwner.Municipal,
                GovernmentLevel.Intermunicipal => Core.Utilities.UtilityOwner.Regional,
                _ => Core.Utilities.UtilityOwner.State,
            });
            if (ruleset.Concessions != null) rules.Concessions = ruleset.Concessions.Clone();
            if (ruleset.Rivers != null) rules.Rivers = ruleset.Rivers.Clone();
            rules.RegionalCostShareBp = ruleset.RegionalCostShareBp;
            return rules;
        }

        /// <summary>
        /// Who runs each public service, from the ruleset's <c>services</c>
        /// table (issue #282): what the service commands' permissions follow.
        /// </summary>
        public static Core.Services.ServiceOwnership ServiceOwnershipOf(Ruleset ruleset)
        {
            var ownership = new Core.Services.ServiceOwnership();
            foreach (ServiceRule s in ruleset.Services)
            {
                ownership.Set(s.Id, s.Owner switch
                {
                    GovernmentLevel.Municipality => Core.Services.ServiceOwner.Municipality,
                    GovernmentLevel.Shared => Core.Services.ServiceOwner.Shared,
                    GovernmentLevel.Intermunicipal => Core.Services.ServiceOwner.Intermunicipal,
                    GovernmentLevel.State => Core.Services.ServiceOwner.State,
                    _ => Core.Services.ServiceOwner.Private,
                }, s.MunicipalOption, s.MunicipalCostShareBp);
            }

            return ownership;
        }

        /// <summary>
        /// Who runs social housing and the municipality's share of its costs,
        /// from the ruleset's <c>services.social_housing</c> (issue #267).
        /// </summary>
        public static Core.People.SocialHousingRules SocialHousingRulesOf(Ruleset ruleset)
        {
            ServiceRule service = ruleset.Service("social_housing");
            Core.People.SocialHousingRules rules = Core.People.SocialHousingRules.Default();
            rules.Owner = service.Owner switch
            {
                GovernmentLevel.Municipality => Core.People.SocialHousingOwner.Municipal,
                GovernmentLevel.Shared => Core.People.SocialHousingOwner.Shared,
                GovernmentLevel.Intermunicipal => Core.People.SocialHousingOwner.Intermunicipal,
                GovernmentLevel.State => service.MunicipalOption ? Core.People.SocialHousingOwner.Municipal : Core.People.SocialHousingOwner.State,
                _ => service.MunicipalOption ? Core.People.SocialHousingOwner.Municipal : Core.People.SocialHousingOwner.Private,
            };
            rules.MunicipalCostShareBp = service.MunicipalOption && service.Owner != GovernmentLevel.Shared ? 10_000 : service.MunicipalCostShareBp;
            if (rules.Owner == Core.People.SocialHousingOwner.State) rules.MunicipalCostShareBp = 0;
            return rules;
        }

        /// <summary>
        /// Costs from the ruleset's <c>transport_facilities</c> table, owners
        /// from its <c>networks</c> table: <c>parking.off_street</c> for car
        /// parks, <c>transit.bus</c> for bus depots and stops, <c>rail.tram</c> for tram depots.
        /// </summary>
        public static Core.Transport.TransportRules TransportRulesOf(Ruleset ruleset)
        {
            Core.Transport.TransportRules rules = ruleset.TransportFacilities ?? Core.Transport.TransportRules.Default();
            Core.Transport.TransportOwner Owner(Core.Transport.TransportFacilityKind kind)
            {
                (string network, string part) = Core.Transport.TransportRules.RulesetPart(kind);
                return ruleset.NetworkOwner(network, part) switch
                {
                    GovernmentLevel.Municipality => Core.Transport.TransportOwner.Municipal,
                    GovernmentLevel.Shared => Core.Transport.TransportOwner.Municipal,
                    GovernmentLevel.Intermunicipal => Core.Transport.TransportOwner.Regional,
                    GovernmentLevel.State => Core.Transport.TransportOwner.State,
                    _ => Core.Transport.TransportOwner.Private,
                };
            }

            rules.ParkingOwner = Owner(Core.Transport.TransportFacilityKind.SurfaceParking);
            rules.BusOwner = Owner(Core.Transport.TransportFacilityKind.BusDepot);
            rules.TramOwner = Owner(Core.Transport.TransportFacilityKind.TramDepot);
            rules.RailOwner = Owner(Core.Transport.TransportFacilityKind.RailDepot);
            return rules;
        }

        /// <summary>
        /// Railway rules from the ruleset's <c>rail</c> table, owners from the
        /// <c>rail</c> part of its <c>networks</c> table (unnamed kinds are the
        /// municipality's). Running sides come from the game's setup.
        /// </summary>
        public static Core.Rail.RailRules RailRulesOf(Ruleset ruleset)
        {
            Core.Rail.RailRules rules = (ruleset.Rail ?? Core.Rail.RailRules.Default()).Clone();
            foreach (Core.Rail.RailKind kind in (Core.Rail.RailKind[])Enum.GetValues(typeof(Core.Rail.RailKind)))
            {
                (string network, string part) = Core.Rail.RailRules.RulesetPart(kind);
                rules.SetOwner(kind, ruleset.NetworkOwner(network, part) switch
                {
                    GovernmentLevel.Municipality => Core.Transport.TransportOwner.Municipal,
                    GovernmentLevel.Shared => Core.Transport.TransportOwner.Municipal,
                    GovernmentLevel.Intermunicipal => Core.Transport.TransportOwner.Regional,
                    GovernmentLevel.State => Core.Transport.TransportOwner.State,
                    _ => Core.Transport.TransportOwner.Private,
                });
            }

            return rules;
        }

        public static void Clear()
        {
            Current?.Dispose();
            Current = null;
            ImposedByScenario = false;
            GodMode = false;
            Core.Utilities.UtilityRules.Current = null;
            Core.Utilities.TelecomEras.Current = null;
            Core.Utilities.RooftopSolarRules.Current = null;
            Core.Setup.Currency.Current = Core.Setup.Currency.None;
            Core.Naming.CityNameCatalog.RulesetCountry = string.Empty;
            Core.Transport.TransportRules.Current = null;
            Core.People.SocialHousingRules.Current = null;
            Core.People.SocialHousingRules.GodMode = false;
            Core.Economy.MunicipalBudget.GodMode = false;
            Core.Transport.TransportRules.GodMode = false;
            Core.Rail.RailRules.Current = null;
            Core.Roads.RoadCostRules.Current = null;
            Core.Underground.TunnelRules.Current = null;
            Core.Transit.TransitRules.Current = null;
            Core.Zoning.ZoneCatalog.Clear();
            Core.Roads.RoadEngineering.Reset();
            Core.Roads.RoadSpeedRules.Current = null;
            Core.Transport.BusStopRules.Current = null;
            Core.Traffic.LorryRules.Current = null;
            Core.Transport.DeliveryWindows.RulesetDefault = null;
            Core.Traffic.TrafficPriorityRules.Current = null;
            Core.Disasters.EarthquakeRules.Current = null;
            Core.People.SchoolCalendar.UseDefault();
            Core.People.PublicHolidayCalendar.Current = null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }

    /// <summary>
    /// Runs the ruleset's calendar hooks (on_new_day, on_new_month) on the main
    /// thread, at a fixed point in the tick: after player commands, before the
    /// clock advances. Commands a hook issues apply at the start of the next
    /// tick, like a player's.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class RulesetHookSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            Ruleset rules = Rules.Current;
            if (rules == null)
            {
                return;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            EntityManager em = EntityManager;
            RulesQueries.IsUnlocked = id => RulesStateAccess.IsUnlocked(em, id);
            try
            {
                rules.RunCalendarHooks(clock);
            }
            catch (ScriptException e)
            {
                // A broken hook must not stop the city; report it and carry on.
                UnityEngine.Debug.LogError(e.Message);
            }
        }
    }

    /// <summary>
    /// Runs the scenario of the game, if any, once per calendar day after the
    /// ruleset's hooks: checks its unlock rules and objectives and runs its
    /// calendar hooks. What changes is queued as commands, applied at the
    /// start of the next tick like a player's.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(RulesetHookSystem))]
    public partial class ScenarioSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            Scenario scenario = Scenarios.Current;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (scenario == null || !clock.StartedNewDay)
            {
                return;
            }

            EntityManager em = EntityManager;
            if (!RulesStateAccess.TryGet(em, out _) || ScenarioEnd.ShouldAsk(RulesStateAccess.State(em).Outcome, RulesStateAccess.State(em).PlayingOn))
            {
                // Not begun yet (the begin command is still queued), or won or lost and the
                // player not yet asked whether to keep playing. Once they keep playing, unlock
                // rules (still locked ones, when the scenario's rules stay) and hooks run again.
                return;
            }

            RulesQueries.IsUnlocked = id => RulesStateAccess.IsUnlocked(em, id);
            try
            {
                foreach (ISimCommand command in scenario.Evaluate(clock, id => RulesStateAccess.HasObjective(em, id, out bool failed) ? failed : (bool?)null))
                {
                    CommandQueue.EnqueueFromRules(command);
                }
            }
            catch (ScriptException e)
            {
                UnityEngine.Debug.LogError(e.Message);
            }
        }
    }
}
