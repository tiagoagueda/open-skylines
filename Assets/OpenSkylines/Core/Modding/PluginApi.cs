using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Politics.Policies;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// The version of the plugin API (docs/PLUGINS.md): what a plugin may
    /// rely on. <see cref="Version"/> is what a manifest's <c>api</c> names;
    /// within one version the API only grows, and each addition raises
    /// <see cref="Level"/>, so a plugin can ask for the level it needs
    /// (<c>api_level</c> in its table) or test <c>game.api.level</c>. Nothing
    /// is ever removed or changes meaning inside a version: that would be
    /// version 2, which the game could then run beside version 1.
    /// </summary>
    public static class PluginApi
    {
        /// <summary>The API version this build speaks, as a manifest names it.</summary>
        public const string Version = "1";

        /// <summary>How far version 1 has grown. Raise it, and add to <see cref="Levels"/>, with every addition.</summary>
        public const int Level = 2;

        /// <summary>What each level added, oldest first, for docs and the console.</summary>
        public static readonly IReadOnlyList<(int level, string added)> Levels = new[]
        {
            (1, "game.api, game.query and game.can; plugin permissions; commands set_fee, take_loan, repay_loan, apply_for_grant, enact_policy, repeal_policy and set_weather; queries api, commands, queries, stats, ruleset, taxes, fees, loans, policies, actor, permissions, declared and may; plugin events (on = { name = fn }, on_event) for every name in PluginEvents.Names (#364)"),
            (2, "queries about places and lists: at, building, buildings, districts, district, households and lines, charged to the plugin's budget; commands build_road, zone, place_service_building and demolish_building; panel inputs (toggle, slider, input) with on_change and an inputs table for draw and on_click; event fields message and arg1... (#513, #587)"),
        };
    }

    /// <summary>
    /// The permissions a plugin declares (<c>permissions = { "finance.taxes" }</c>
    /// in its table): the most it may ever ask for. A command that needs a
    /// permission it did not declare is refused before it is queued; a
    /// declared one still needs the office of the player the plugin acts for
    /// when it applies, like any command (docs/GOVERNANCE.md). A grant is a
    /// permission id or a whole area (<c>finance.*</c>); <c>*</c> is not
    /// allowed: a plugin names what it does, so the player can read it.
    /// </summary>
    public sealed class PluginGrants
    {
        readonly string[] m_Grants;

        PluginGrants(string[] grants)
        {
            m_Grants = grants;
        }

        /// <summary>No permissions: the plugin may issue only commands that need none.</summary>
        public static PluginGrants None { get; } = new PluginGrants(Array.Empty<string>());

        /// <summary>What it declared, sorted, without repeats.</summary>
        public IReadOnlyList<string> Declared => m_Grants;

        /// <summary>
        /// Reads a declaration. Throws <see cref="ArgumentException"/> naming
        /// the first grant that is not a well-formed permission or area, or is <c>*</c>.
        /// </summary>
        public static PluginGrants Parse(IEnumerable<string> declared)
        {
            if (declared == null)
            {
                return None;
            }

            var grants = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string g in declared)
            {
                if (g == "*")
                {
                    throw new ArgumentException("permissions: \"*\" is not allowed; name the permissions or areas (\"finance.*\") the plugin needs");
                }

                if (!Permissions.IsWellFormed(g))
                {
                    throw new ArgumentException($"permissions: \"{g}\" is not a permission (dotted lower-case words, like \"finance.taxes\" or \"finance.*\")");
                }

                grants.Add(g);
            }

            return grants.Count == 0 ? None : new PluginGrants(grants.ToArray());
        }

        /// <summary>True when the declaration covers <paramref name="permission"/>.</summary>
        public bool Covers(string permission) => Permissions.AnyCovers(m_Grants, permission);

        /// <summary>The first of <paramref name="needed"/> the declaration does not cover, or null when it covers them all.</summary>
        public string FirstUndeclared(IEnumerable<string> needed)
        {
            if (needed == null)
            {
                return null;
            }

            foreach (string p in needed)
            {
                if (!string.IsNullOrEmpty(p) && !Covers(p))
                {
                    return p;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Who a plugin's commands are issued by. A plugin runs the same way on
    /// every machine, so in calendar hooks and events it acts for the game's
    /// host (<see cref="GovernanceState.Host"/>, the same number everywhere),
    /// never "whoever runs this copy"; with no government running, for the
    /// local player number. Callbacks a player starts (a plugin's tool or
    /// panel) act for that player instead.
    /// </summary>
    public static class PluginActors
    {
        public static int Host => GovernanceSession.Current?.Host ?? GovernanceActors.LocalPlayer;
    }

    /// <summary>
    /// The read-only data behind the plugin API's queries (<c>game.query</c>),
    /// as plain values: dictionaries with string keys, lists, strings,
    /// doubles and booleans, in a fixed order, read only from simulation
    /// state so every machine sees the same answer at the same tick. Money is
    /// in euros (the game currency) and rates are fractions, as everywhere
    /// in scripts. Unity-free, so the .NET tests check them.
    /// </summary>
    public static class PluginQueries
    {
        static double Euros(long cents) => cents / 100.0;

        static double Fraction(int bp) => bp / 10_000.0;

        /// <summary>The API's version and level.</summary>
        public static Dictionary<string, object> Api() => new Dictionary<string, object>
        {
            ["version"] = PluginApi.Version,
            ["level"] = (double)PluginApi.Level,
        };

        /// <summary>Every tax of the fiscal rules in force, with its rate now: id, name, rate, min, max, set_by ("municipality" or "state").</summary>
        public static List<object> Taxes(MunicipalBudget budget)
        {
            var list = new List<object>();
            if (budget == null)
            {
                return list;
            }

            foreach (TaxRate t in budget.Rules.Taxes.OrderBy(t => t.Id, StringComparer.Ordinal))
            {
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = t.Id,
                    ["name"] = t.Name ?? t.Id,
                    ["rate"] = Fraction(budget.TaxRateBp(t.Id)),
                    ["min"] = Fraction(t.MinRateBp),
                    ["max"] = Fraction(t.MaxRateBp),
                    ["set_by"] = t.SetByState ? "state" : "municipality",
                });
            }

            return list;
        }

        /// <summary>Every municipal fee with its amount now: id, name, amount, min, max (euros).</summary>
        public static List<object> Fees(MunicipalBudget budget)
        {
            var list = new List<object>();
            if (budget == null)
            {
                return list;
            }

            foreach (FeeRule f in budget.Rules.Fees.OrderBy(f => f.Id, StringComparer.Ordinal))
            {
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = f.Id,
                    ["name"] = f.Name ?? f.Id,
                    ["amount"] = Euros(budget.FeeCents(f.Id)),
                    ["min"] = Euros(f.MinCents),
                    ["max"] = Euros(f.MaxCents),
                });
            }

            return list;
        }

        /// <summary>The municipality's loans, oldest first: id, principal, outstanding, monthly_payment (euros), rate, months_left.</summary>
        public static List<object> Loans(MunicipalBudget budget)
        {
            var list = new List<object>();
            if (budget == null)
            {
                return list;
            }

            foreach (Loan l in budget.Loans.OrderBy(l => l.Id))
            {
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = (double)l.Id,
                    ["principal"] = Euros(l.PrincipalCents),
                    ["outstanding"] = Euros(l.OutstandingCents),
                    ["monthly_payment"] = Euros(l.MonthlyPaymentCents),
                    ["rate"] = Fraction(l.RateBp),
                    ["months_left"] = (double)l.MonthsLeft,
                });
            }

            return list;
        }

        /// <summary>The policies in force, by id then district: id, district (0 city-wide), value, since_day.</summary>
        public static List<object> Policies(PolicyBook book)
        {
            var list = new List<object>();
            if (book == null)
            {
                return list;
            }

            foreach (PolicyInForce p in book.All.OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.District))
            {
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = p.Id,
                    ["district"] = (double)p.District,
                    ["value"] = (double)p.Value,
                    ["since_day"] = (double)p.SinceDay,
                });
            }

            return list;
        }

        /// <summary>
        /// Who <paramref name="actor"/> is: player (the number), host (true
        /// when it is the host), offices (ids it holds, sorted) and acting
        /// (offices it runs for someone else, sorted).
        /// </summary>
        public static Dictionary<string, object> Actor(GovernanceState state, int actor)
        {
            var offices = new List<object>();
            var acting = new List<object>();
            if (state != null)
            {
                offices.AddRange(state.OfficesOf(actor).Select(o => o.Id).OrderBy(id => id, StringComparer.Ordinal));
                acting.AddRange(state.ActingFor(actor).Select(o => o.Id).OrderBy(id => id, StringComparer.Ordinal));
            }

            return new Dictionary<string, object>
            {
                ["player"] = (double)actor,
                ["host"] = state == null ? actor == GovernanceActors.LocalPlayer : state.Host == actor,
                ["offices"] = offices,
                ["acting"] = acting,
            };
        }

        /// <summary>
        /// What <paramref name="actor"/> may do now, sorted: its offices'
        /// permissions (anywhere, so a parish president's are listed too).
        /// With no government running, every permission the game knows.
        /// </summary>
        public static List<object> PermissionsOf(GovernanceState state, int actor)
        {
            IEnumerable<string> all = state == null ? Permissions.Builtin : (IEnumerable<string>)state.PermissionsOf(actor);
            return all.OrderBy(p => p, StringComparer.Ordinal).Cast<object>().ToList();
        }

        /// <summary>True when <paramref name="actor"/> may act on <paramref name="permission"/> for the whole municipality now.</summary>
        public static bool May(GovernanceState state, int actor, string permission) =>
            state == null || state.AllowsAt(actor, permission, GovernedPlace.CityWide);
    }
}
