using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Advisors;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Core.Politics
{
    /// <summary>Whose a toolbar tool, a panel or a group is, from the local player's seat.</summary>
    public enum RoleStanding : byte
    {
        /// <summary>Not co-op, or something everyone uses (cameras, statistics, the team): shown as always.</summary>
        Everyone,

        /// <summary>The local player's office acts on it: shown first, as usual.</summary>
        Own,

        /// <summary>Another role's (a teammate's, or an office the game runs): reachable, but marked as not theirs.</summary>
        Others,
    }

    /// <summary>
    /// Co-op roles (issue #375): from the offices the local player holds
    /// (<see cref="GovernanceSession.LocalPlayer"/>) to what the HUD shows them
    /// and which advisors speak to them. Pure and read on demand from the
    /// running <see cref="GovernanceState"/>, so it follows appointments,
    /// elections and AI cover the moment the offices change.
    ///
    /// Single player (no government yet, or nobody but the local player in
    /// any office and vacancies run by their appointer) is not co-op:
    /// everything is <see cref="RoleStanding.Everyone"/> and every advisor is
    /// heard, exactly as before. See docs/MULTIPLAYER.md, "Co-op roles".
    /// </summary>
    public static class CoopRoles
    {
        /// <summary>From this severity the head of the team hears advice a teammate is responsible for.</summary>
        public const int EscalatedSeverity = 2;

        // What fixes each advisor check: grants (ids or area.*), any of which is enough.
        static readonly Dictionary<string, string[]> s_CheckFixers = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["finance.deficit"] = new[] { Permissions.FinanceTaxes, Permissions.FinanceFees, Permissions.FinanceLoans },
            ["finance.debt"] = new[] { Permissions.FinanceLoans },
            ["finance.uncollected"] = new[] { Permissions.FinanceTaxes, Permissions.FinanceFees },
            ["planning.jobs"] = new[] { Permissions.PlanningZone },
            ["planning.housing"] = new[] { Permissions.PlanningZone },
            ["planning.empty_homes"] = new[] { Permissions.PlanningZone },
            ["planning.workers"] = new[] { Permissions.PlanningZone },
            ["transport.jams"] = new[] { Permissions.RoadsTraffic, Permissions.RoadsBuild },
            ["transport.snow"] = new[] { Permissions.ServicesLevel },            // the winter service
            ["transport.crowding"] = new[] { Permissions.TransportLines },
            ["transport.quiet_lines"] = new[] { Permissions.TransportLines },
            ["transport.fares"] = new[] { Permissions.TransportLines },
            ["transport.budget.roads"] = new[] { Permissions.FinanceBudget },
            ["transport.budget.transport"] = new[] { Permissions.FinanceBudget },
            ["utilities.budget.utilities"] = new[] { Permissions.FinanceBudget },
            ["services.budget.services"] = new[] { Permissions.FinanceBudget },
            ["utilities.broadband"] = new[] { Permissions.UtilitiesBuild },
            ["politics.approval"] = new[] { Permissions.PoliticsDecide },
            ["politics.decisions"] = new[] { Permissions.PoliticsDecide },
            ["politics.promises"] = new[] { Permissions.PoliticsDecide },
        };

        // Panels that need no permission to open but belong to an area, by tool id prefix (longest wins).
        static readonly (string prefix, string[] grants)[] s_PanelGrants =
        {
            ("economy.", new[] { "finance.*" }),
            ("politics.panel", new[] { "politics.*" }),
        };

        /// <summary>
        /// What fixes what an advisor check found: the grants (permission ids
        /// or <c>area.*</c>) of which any one is enough. A check not in the
        /// table (a mod's) takes its area's; General, Environment and Citizens
        /// have none (the head of the team hears them).
        /// </summary>
        public static IReadOnlyList<string> FixersOf(string checkId, NotificationArea area)
        {
            if (checkId != null && s_CheckFixers.TryGetValue(checkId, out string[] fixers))
            {
                return fixers;
            }

            if (checkId != null && checkId.StartsWith("utilities.", StringComparison.Ordinal))
            {
                return new[] { Permissions.UtilitiesBuild, Permissions.UtilitiesOperator };   // power, water, gas, heat
            }

            return GrantsOf(area);
        }

        /// <summary>The grants an advisor area as a whole stands for.</summary>
        public static IReadOnlyList<string> GrantsOf(NotificationArea area) => area switch
        {
            NotificationArea.Finance => new[] { "finance.*" },
            NotificationArea.Planning => new[] { "planning.*", "buildings.*" },
            NotificationArea.Transport => new[] { "transport.*", "roads.*" },
            NotificationArea.Utilities => new[] { "utilities.*" },
            NotificationArea.Services => new[] { "services.*" },
            NotificationArea.Politics => new[] { Permissions.PoliticsDecide },
            _ => Array.Empty<string>(),
        };

        /// <summary>
        /// The grants that make a toolbar tool or panel someone's: its
        /// permission, or for a panel that needs none, its area's
        /// (the budget: <c>finance.*</c>). Empty: everyone's.
        /// </summary>
        public static IReadOnlyList<string> GrantsOfTool(string toolId, string permission)
        {
            if (!string.IsNullOrEmpty(permission))
            {
                return new[] { permission };
            }

            if (string.IsNullOrEmpty(toolId))
            {
                return Array.Empty<string>();
            }

            string[] best = null;
            int bestLength = -1;
            foreach ((string prefix, string[] grants) in s_PanelGrants)
            {
                if (toolId.StartsWith(prefix, StringComparison.Ordinal) && prefix.Length > bestLength)
                {
                    best = grants;
                    bestLength = prefix.Length;
                }
            }

            return best ?? (IReadOnlyList<string>)Array.Empty<string>();
        }

        /// <summary>
        /// True in co-op: a government is running and either the game runs
        /// vacant offices (<see cref="VacancyPolicy.Ai"/>, the co-op lobby) or
        /// another human holds or runs an office.
        /// </summary>
        public static bool IsCoop(GovernanceState state, int local)
        {
            if (state == null)
            {
                return false;
            }

            return state.Vacancies == VacancyPolicy.Ai || Humans(state).Any(p => p != local);
        }

        /// <summary>Every human who holds or runs an office, ascending.</summary>
        public static List<int> Humans(GovernanceState state)
        {
            var result = new SortedSet<int>();
            if (state == null)
            {
                return result.ToList();
            }

            foreach (OfficeDefinition o in state.Definition.Offices)
            {
                foreach (OfficeHolder h in state.HoldersOf(o.Id))
                {
                    if (GovernanceActors.IsHuman(h.Player)) result.Add(h.Player);
                }

                foreach (int p in state.ActingPlayers(o.Id))
                {
                    result.Add(p);
                }
            }

            return result.ToList();
        }

        /// <summary>True when <paramref name="player"/> has a permission one of <paramref name="grants"/> covers.</summary>
        public static bool MayAny(GovernanceState state, int player, IEnumerable<string> grants)
        {
            if (state == null)
            {
                return true;
            }

            List<string> g = grants?.Where(x => !string.IsNullOrEmpty(x)).ToList() ?? new List<string>();
            if (g.Count == 0)
            {
                return true;
            }

            SortedSet<string> mine = state.PermissionsOf(player);
            return mine.Any(p => Permissions.AnyCovers(g, p));
        }

        /// <summary>Other humans than <paramref name="local"/> who have one of <paramref name="grants"/>, ascending.</summary>
        public static List<int> OthersWhoMay(GovernanceState state, int local, IEnumerable<string> grants)
        {
            if (state == null)
            {
                return new List<int>();
            }

            List<string> g = grants?.ToList() ?? new List<string>();
            return Humans(state).Where(p => p != local && MayAny(state, p, g)).ToList();
        }

        /// <summary>Whose something needing one of <paramref name="grants"/> is, seen by <paramref name="local"/>.</summary>
        public static RoleStanding StandingOf(GovernanceState state, int local, IReadOnlyList<string> grants)
        {
            if (grants == null || grants.Count == 0 || !IsCoop(state, local))
            {
                return RoleStanding.Everyone;
            }

            return MayAny(state, local, grants) ? RoleStanding.Own : RoleStanding.Others;
        }

        /// <summary>A toolbar tool or panel's standing (<see cref="GrantsOfTool"/>).</summary>
        public static RoleStanding StandingOfTool(GovernanceState state, int local, string toolId, string permission) =>
            StandingOf(state, local, GrantsOfTool(toolId, permission));

        /// <summary>A whole toolbar group: the local player's when one of its tools is, everyone's when one is, else another role's.</summary>
        public static RoleStanding StandingOfGroup(IEnumerable<RoleStanding> tools)
        {
            bool any = false, everyone = false;
            foreach (RoleStanding t in tools)
            {
                any = true;
                if (t == RoleStanding.Own) return RoleStanding.Own;
                if (t == RoleStanding.Everyone) everyone = true;
            }

            return !any || everyone ? RoleStanding.Everyone : RoleStanding.Others;
        }

        /// <summary>
        /// Who else holds what <paramref name="grants"/> cover, in words:
        /// "Player 2 (Treasurer)", several joined by commas, "the game" when
        /// only an office the game runs does; null when nobody does.
        /// </summary>
        public static string Holders(GovernanceState state, int local, IReadOnlyList<string> grants)
        {
            if (state == null || grants == null || grants.Count == 0)
            {
                return null;
            }

            List<int> others = OthersWhoMay(state, local, grants);
            if (others.Count > 0)
            {
                return string.Join(", ", others.Select(p =>
                {
                    string office = OfficeFor(state, p, grants)?.Name;
                    string who = GovernanceText.Who(p, local);
                    return office == null ? who : Translations.T("{0} ({1})", who, office);
                }));
            }

            return MayAny(state, GovernanceActors.Ai, grants) ? Translations.T("run by the game") : null;
        }

        /// <summary>The office through which <paramref name="player"/> has one of <paramref name="grants"/> (the head office first), or null.</summary>
        public static OfficeDefinition OfficeFor(GovernanceState state, int player, IReadOnlyList<string> grants)
        {
            if (state == null)
            {
                return null;
            }

            var known = state.Definition.KnownPermissions;
            IEnumerable<OfficeDefinition> held = state.OfficesOf(player)
                .OrderBy(o => o.Id == state.Definition.HeadOffice ? 0 : 1);
            foreach (OfficeDefinition o in held)
            {
                foreach (OfficeHolder h in state.HoldersOf(o.Id).Where(h => h.Player == player))
                {
                    if (Permissions.Expand(o.Grants.Concat(h.Delegated), known).Any(p => Permissions.AnyCovers(grants, p)))
                    {
                        return o;
                    }
                }
            }

            foreach (OfficeDefinition o in state.ActingFor(player))
            {
                if (Permissions.Expand(o.Grants, known).Any(p => Permissions.AnyCovers(grants, p)))
                {
                    return o;
                }
            }

            return state.OfficesOf(player).FirstOrDefault();
        }

        /// <summary>
        /// Whether an advisor's advice reaches <paramref name="local"/>
        /// (issue #375). Not co-op: always. In co-op an advisor speaks to
        /// whoever can fix what it found (<see cref="FixersOf"/>). The head
        /// of the team also hears what no human can fix (offices the game
        /// runs, or nobody's), and, as a summary, advice a teammate is
        /// responsible for once it is getting serious
        /// (<see cref="EscalatedSeverity"/> and up). Everyone else hears
        /// only their own. A muted advisor is never evaluated at all
        /// (the board's own rule), whatever this says.
        /// </summary>
        public static AdvisorHearing Hears(GovernanceState state, int local, string checkId, NotificationArea area, int severity)
        {
            if (!IsCoop(state, local))
            {
                return AdvisorHearing.Heard;
            }

            IReadOnlyList<string> fixers = FixersOf(checkId, area);
            if (fixers.Count > 0 && MayAny(state, local, fixers))
            {
                return AdvisorHearing.Heard;
            }

            if (!state.ActsAs(local, state.Definition.HeadOffice))
            {
                return AdvisorHearing.NotHeard;
            }

            if (fixers.Count == 0 || OthersWhoMay(state, local, fixers).Count == 0)
            {
                return AdvisorHearing.Heard;
            }

            return severity >= EscalatedSeverity ? AdvisorHearing.Summary : AdvisorHearing.NotHeard;
        }

        /// <summary>
        /// The line at the top of another role's panel (the budget for the
        /// transport manager): whose it is to change. Null when the panel is
        /// the local player's or everyone's, and outside co-op.
        /// </summary>
        public static string PanelNote(GovernanceState state, int local, string toolId)
        {
            IReadOnlyList<string> grants = GrantsOfTool(toolId, null);
            if (StandingOf(state, local, grants) != RoleStanding.Others)
            {
                return null;
            }

            string who = Holders(state, local, grants);
            return who == null
                ? Translations.T("Not your office's to change: you can look, but its decisions are another role's.")
                : Translations.T("Not your office's to change: you can look, but its decisions are for {0}.", who);
        }

        /// <summary>The line added to advice the head hears as a summary: who is responsible for it.</summary>
        public static string SummaryNote(GovernanceState state, int local, string checkId, NotificationArea area)
        {
            string who = Holders(state, local, FixersOf(checkId, area));
            return who == null ? string.Empty : Translations.T("{0} is responsible for this; you hear it because it is getting worse.", who);
        }

        /// <summary>
        /// Changes whenever anything this class reads changes: the
        /// government itself, the local player, the vacancy rule, who holds
        /// which office, what was delegated and who dropped out. The HUD compares it to
        /// rebuild the toolbar when offices change hands.
        /// </summary>
        public static string Signature(GovernanceState state, int local)
        {
            if (state == null)
            {
                return string.Empty;
            }

            var b = new StringBuilder();
            b.Append(state.Definition.Id).Append('|').Append(local).Append('|').Append((int)state.Vacancies).Append('|').Append(state.Host);
            b.Append("|away=").Append(string.Join(",", state.DroppedPlayers));   // AI cover (#376): a dropped player's powers are the game's meanwhile
            foreach (OfficeDefinition o in state.Definition.Offices)
            {
                IReadOnlyList<OfficeHolder> holders = state.HoldersOf(o.Id);
                if (holders.Count == 0) continue;
                b.Append(';').Append(o.Id).Append('=');
                foreach (OfficeHolder h in holders)
                {
                    b.Append(h.Player).Append('/').Append(h.Territory).Append('/').Append(string.Join("+", h.Delegated)).Append(',');
                }
            }

            return b.ToString();
        }
    }
}
