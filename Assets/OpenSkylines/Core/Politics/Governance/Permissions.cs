using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// What an office lets its holder do. A permission is a dotted id
    /// (<c>roads.build</c>, <c>finance.taxes</c>); a grant in a governance
    /// script may end in <c>.*</c> for a whole area (<c>finance.*</c>) or be
    /// <c>*</c> for everything. Commands and toolbar tools each name the
    /// permission they need (see <see cref="ToolPermissions"/> and the
    /// command layer's <c>CommandPermissions</c>); viewing is never
    /// restricted, only acting.
    ///
    /// Mods add permissions in their governance script (<c>permissions</c>
    /// table) under their own prefix, and their commands name them.
    /// </summary>
    public static class Permissions
    {
        // Building and planning the town.
        public const string RoadsBuild = "roads.build";
        /// <summary>Junction control, signs, signals, crossings and tolls.</summary>
        public const string RoadsTraffic = "roads.traffic";
        public const string RoadsDemolish = "roads.demolish";
        public const string TerrainShape = "terrain.shape";
        public const string PlanningZone = "planning.zone";
        public const string PlanningLandUsePlan = "planning.land_use_plan";
        /// <summary>Draw, name, recolour and delete the municipality's districts.</summary>
        public const string PlanningDistricts = "planning.districts";
        public const string BuildingsPlace = "buildings.place";
        public const string BuildingsDemolish = "buildings.demolish";
        public const string PropsPlace = "props.place";

        // Utilities and services.
        public const string UtilitiesBuild = "utilities.build";
        public const string UtilitiesRemove = "utilities.remove";
        public const string UtilitiesOperator = "utilities.operator";
        public const string ServicesBuild = "services.build";
        public const string ServicesLevel = "services.level";

        // Public transport and parking.
        public const string TransportFacilities = "transport.facilities";
        public const string TransportRemove = "transport.remove";
        public const string TransportLines = "transport.lines";

        // Money.
        public const string FinanceTaxes = "finance.taxes";
        public const string FinanceFees = "finance.fees";
        public const string FinanceLoans = "finance.loans";
        public const string FinanceGrants = "finance.grants";
        public const string FinanceIncentives = "finance.incentives";
        public const string FinanceBudget = "finance.budget";

        // Politics. Voting with one's seats and campaigning are open to the opposition too.
        public const string PoliticsVote = "politics.vote";
        public const string PoliticsPropose = "politics.propose";
        public const string PoliticsDecide = "politics.decide";
        public const string PoliticsReferendum = "politics.referendum";
        public const string PoliticsPetition = "politics.petition";
        public const string PoliticsCoalition = "politics.coalition";
        public const string PoliticsCampaign = "politics.campaign";
        public const string PoliticsMotion = "politics.motion";
        /// <summary>Propose growing the municipality: annexing a neighbour's land, merging with a neighbour (issue #337).</summary>
        public const string PoliticsTerritory = "politics.territory";
        /// <summary>Lobby the state: ask it for roads, railways and co-funding, meet the government about it (issue #325).</summary>
        public const string PoliticsLobby = "politics.lobby";
        /// <summary>Negotiate, sign and end agreements with neighbouring municipalities and the region (issue #336).</summary>
        public const string PoliticsAgreements = "politics.agreements";

        // The team: who holds which office.
        public const string TeamAppoint = "team.appoint";
        public const string TeamDismiss = "team.dismiss";
        public const string TeamDelegate = "team.delegate";

        // The central government's assets, only ever held in god mode.
        public const string StateRoads = "state.roads";
        public const string StateRail = "state.rail";
        public const string StateGrid = "state.grid";
        public const string StateServices = "state.services";
        public const string StateTaxes = "state.taxes";
        public const string StateOversight = "state.oversight";

        // The game itself (pace, weather): the host's, whatever office they hold.
        public const string GamePace = "game.pace";
        public const string GameWeather = "game.weather";

        /// <summary>Moving a player between offices outside the rules (dev console, hot-seat testing).</summary>
        public const string GameRoles = "game.roles";

        static readonly string[] s_Builtin =
        {
            RoadsBuild, RoadsTraffic, RoadsDemolish, TerrainShape, PlanningZone, PlanningLandUsePlan, PlanningDistricts, BuildingsPlace, BuildingsDemolish, PropsPlace,
            UtilitiesBuild, UtilitiesRemove, UtilitiesOperator, ServicesBuild, ServicesLevel,
            TransportFacilities, TransportRemove, TransportLines,
            FinanceTaxes, FinanceFees, FinanceLoans, FinanceGrants, FinanceIncentives, FinanceBudget,
            PoliticsVote, PoliticsPropose, PoliticsDecide, PoliticsReferendum, PoliticsPetition, PoliticsCoalition, PoliticsCampaign, PoliticsMotion, PoliticsTerritory, PoliticsLobby, PoliticsAgreements,
            TeamAppoint, TeamDismiss, TeamDelegate,
            StateRoads, StateRail, StateGrid, StateServices, StateTaxes, StateOversight,
            GamePace, GameWeather, GameRoles,
        };

        /// <summary>Every permission the game itself knows, sorted.</summary>
        public static IReadOnlyList<string> Builtin { get; } = s_Builtin.OrderBy(p => p, StringComparer.Ordinal).ToArray();

        /// <summary>True when <paramref name="grant"/> (an id, <c>area.*</c> or <c>*</c>) covers <paramref name="permission"/>.</summary>
        public static bool Covers(string grant, string permission)
        {
            if (string.IsNullOrEmpty(grant) || string.IsNullOrEmpty(permission))
            {
                return false;
            }

            if (grant == "*")
            {
                return true;
            }

            if (grant.EndsWith(".*", StringComparison.Ordinal))
            {
                string area = grant.Substring(0, grant.Length - 1);   // keeps the dot: "finance."
                return permission.StartsWith(area, StringComparison.Ordinal);
            }

            return grant == permission;
        }

        /// <summary>True when any of <paramref name="grants"/> covers <paramref name="permission"/>.</summary>
        public static bool AnyCovers(IEnumerable<string> grants, string permission)
        {
            foreach (string g in grants)
            {
                if (Covers(g, permission))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>True for a well-formed id or grant: lower-case snake_case words separated by dots, optionally ending in <c>.*</c>, or <c>*</c>.</summary>
        public static bool IsWellFormed(string grant)
        {
            if (grant == "*")
            {
                return true;
            }

            if (string.IsNullOrEmpty(grant))
            {
                return false;
            }

            string body = grant.EndsWith(".*", StringComparison.Ordinal) ? grant.Substring(0, grant.Length - 2) : grant;
            if (body.Length == 0)
            {
                return false;
            }

            foreach (string word in body.Split('.'))
            {
                if (word.Length == 0 || !word.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// True when a territorial office (<see cref="OfficeDefinition.Territorial"/>)
        /// may use <paramref name="permission"/> only at places inside its
        /// territory: everything but politics, the team and the game itself,
        /// which are not about places. A mod's own permissions are place-bound.
        /// </summary>
        public static bool IsPlaceBound(string permission) =>
            !string.IsNullOrEmpty(permission) &&
            !permission.StartsWith("politics.", StringComparison.Ordinal) &&
            !permission.StartsWith("team.", StringComparison.Ordinal) &&
            !permission.StartsWith("game.", StringComparison.Ordinal);

        /// <summary>The permissions of <paramref name="known"/> that <paramref name="grants"/> cover, sorted.</summary>
        public static List<string> Expand(IEnumerable<string> grants, IEnumerable<string> known)
        {
            List<string> g = grants.ToList();
            return known.Where(p => AnyCovers(g, p)).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// The permission each toolbar tool needs, by the tool's id (see the
    /// HUD's <c>HudTool.Id</c>). Tools not listed (cameras, panels, overlays)
    /// need none: everyone can look at everything.
    /// </summary>
    public static class ToolPermissions
    {
        // Longest prefix first wins, so the specific ids come before their families.
        static readonly (string prefix, string permission)[] s_Map =
        {
            ("road.bulldoze", Permissions.RoadsDemolish),
            ("road.junction", Permissions.RoadsTraffic),
            ("road.speedzone", Permissions.RoadsTraffic), // issue #734
            ("road.", Permissions.RoadsBuild),
            ("terrain.", Permissions.TerrainShape),
            ("planning.annex", Permissions.PoliticsTerritory), // issue #576: the annex tool
            ("planning.landuse", Permissions.PlanningLandUsePlan),
            ("planning.districts", Permissions.PlanningDistricts),
            ("zoning.build", Permissions.BuildingsPlace),
            ("zoning.demolish", Permissions.BuildingsDemolish),
            ("zoning.", Permissions.PlanningZone),
            ("utility.remove", Permissions.UtilitiesRemove),
            ("utility.demand", null),
            ("utility.", Permissions.UtilitiesBuild),
            ("transport.remove.", Permissions.TransportRemove),
            ("transport.bus.line", Permissions.TransportLines),
            ("transport.", Permissions.TransportFacilities),
            ("props.", Permissions.PropsPlace),
            ("services.remove", Permissions.ServicesBuild),
            ("services.", Permissions.ServicesBuild),
        };

        // Tools added at run time (plugin tools, #366), by exact id; they win over the prefixes.
        static readonly Dictionary<string, string> s_Registered = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Says which permission a tool added at run time needs (a plugin's
        /// tool names its own); null or empty needs none. Replaces an earlier
        /// registration of the same id.
        /// </summary>
        public static void Register(string toolId, string permission)
        {
            if (string.IsNullOrEmpty(toolId))
            {
                throw new ArgumentException("a tool permission needs a tool id", nameof(toolId));
            }

            s_Registered[toolId] = string.IsNullOrEmpty(permission) ? null : permission;
        }

        /// <summary>Forgets a run-time tool's permission.</summary>
        public static void Unregister(string toolId)
        {
            if (toolId != null) s_Registered.Remove(toolId);
        }

        /// <summary>Forgets every run-time tool's permission.</summary>
        public static void ClearRegistered() => s_Registered.Clear();

        /// <summary>The permission a tool or tool option needs, or null when it needs none.</summary>
        public static string For(string toolId)
        {
            if (string.IsNullOrEmpty(toolId))
            {
                return null;
            }

            if (s_Registered.TryGetValue(toolId, out string registered))
            {
                return registered;
            }

            string best = null;
            int bestLength = -1;
            foreach ((string prefix, string permission) in s_Map)
            {
                if (toolId.StartsWith(prefix, StringComparison.Ordinal) && prefix.Length > bestLength)
                {
                    best = permission;
                    bestLength = prefix.Length;
                }
            }

            return best;
        }
    }
}
