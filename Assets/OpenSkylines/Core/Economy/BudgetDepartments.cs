using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Economy
{
    /// <summary>What a department does in a month whose costs are above its allocation.</summary>
    public enum OverrunRule : byte
    {
        /// <summary>Pays up to the allocation; the rest of the upkeep is put off as a backlog, paid first when a later month has room.</summary>
        DeferMaintenance,

        /// <summary>Pays up to the allocation and runs a smaller service (<see cref="DepartmentSpending.ServiceLevelBp"/>); nothing is carried over.</summary>
        CutService,

        /// <summary>Pays everything anyway (the water and the power cannot stop) and warns.</summary>
        Overspend,
    }

    /// <summary>A department of the municipality, with a share of the budget.</summary>
    public sealed class Department
    {
        public readonly string Id;

        /// <summary>English, for <see cref="Translations.T(string)"/>.</summary>
        public readonly string Name;

        public readonly OverrunRule Rule;

        internal Department(string id, string name, OverrunRule rule)
        {
            Id = id;
            Name = name;
            Rule = rule;
        }
    }

    /// <summary>How a department's last month went against its allocation.</summary>
    public sealed class DepartmentSpending
    {
        public string Id;

        /// <summary>What its monthly costs came to, in cents.</summary>
        public long NeedCents;

        /// <summary>Its share of the operating budget that month, in cents; -1 when the budget is not shared out.</summary>
        public long AllocationCents = -1;

        /// <summary>What it paid, in cents (with any backlog it caught up on).</summary>
        public long SpentCents;

        /// <summary>Maintenance put off and not yet done, in cents (<see cref="OverrunRule.DeferMaintenance"/>).</summary>
        public long BacklogCents;

        /// <summary>Share of its costs it could pay, 0 to 10 000 (<see cref="OverrunRule.CutService"/> runs that much of its service).</summary>
        public int ServiceLevelBp = EconomyMath.BasisPoints;

        /// <summary>It needed more than its allocation.</summary>
        public bool Over;
    }

    /// <summary>
    /// The departments the budget is shared out between, and which of the
    /// budget's monthly costs (<see cref="MunicipalBudget.SetRecurring"/>)
    /// each one pays, by the cost's id.
    /// </summary>
    public static class Departments
    {
        public const string Roads = "roads";
        public const string Transport = "transport";
        public const string Utilities = "utilities";
        public const string Services = "services";

        /// <summary>In a fixed order: shares are given in this order.</summary>
        public static readonly IReadOnlyList<Department> All = new[]
        {
            new Department(Roads, Translations.Mark("Roads"), OverrunRule.DeferMaintenance),
            new Department(Transport, Translations.Mark("Transport"), OverrunRule.CutService),
            new Department(Utilities, Translations.Mark("Utilities"), OverrunRule.Overspend),
            new Department(Services, Translations.Mark("Services and administration"), OverrunRule.Overspend),
        };

        public static int Count => All.Count;

        public static int IndexOf(string id)
        {
            for (int i = 0; i < All.Count; i++)
            {
                if (All[i].Id == id) return i;
            }

            return -1;
        }

        /// <summary>
        /// The department that pays a monthly cost: <c>roads</c> (and <c>roads.*</c>) the roads;
        /// <c>transport.*</c> and <c>transit.*</c> transport; <c>utilities.*</c> the utilities;
        /// anything else services and administration.
        /// </summary>
        public static int ForCost(string costId)
        {
            if (costId == null) return All.Count - 1;
            if (Is(costId, "roads")) return 0;
            if (Is(costId, "transport") || Is(costId, "transit")) return 1;
            if (Is(costId, "utilities")) return 2;
            return 3;
        }

        static bool Is(string id, string prefix) =>
            id == prefix || (id.Length > prefix.Length && id[prefix.Length] == '.' && id.StartsWith(prefix, StringComparison.Ordinal));

        /// <summary>Null when <paramref name="shares"/> are one per department, each 0 to 100 %, together at most 100 %; else why not (translated).</summary>
        public static string Check(IReadOnlyList<int> shares)
        {
            if (shares == null || shares.Count != All.Count) return Translations.N(All.Count, "Give a share for the {0} department.", "Give a share for each of the {0} departments.");
            long sum = 0;
            foreach (int s in shares)
            {
                if (s < 0 || s > EconomyMath.BasisPoints) return Translations.T("Each share is 0 to 100 %.");
                sum += s;
            }

            return sum > EconomyMath.BasisPoints ? Translations.T("The shares add up to more than 100 %.") : null;
        }

        /// <summary>"roads=2500,transport=2000,...": shares in basis points, for a proposal's effect.</summary>
        public static string Format(IReadOnlyList<int> shares)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < All.Count && i < shares.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(All[i].Id).Append('=').Append(shares[i].ToString(CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }

        /// <summary>Reads <see cref="Format"/>; a department left out gets 0. Null when it cannot be read.</summary>
        public static int[] Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var shares = new int[All.Count];
            foreach (string part in text.Split(','))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) return null;
                int i = IndexOf(part.Substring(0, eq));
                if (i < 0 || !int.TryParse(part.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bp)) return null;
                shares[i] = bp;
            }

            return shares;
        }
    }

    /// <summary>
    /// Budget shares per department (<c>finance.budget</c>): the player shares
    /// the operating budget out, and each department pays its monthly costs
    /// within its share, or does what its <see cref="OverrunRule"/> says.
    /// Until shares are set every department pays what it needs.
    /// </summary>
    public sealed partial class MunicipalBudget
    {
        int[] m_Shares;
        readonly DepartmentSpending[] m_Departments = NewDepartments();

        static DepartmentSpending[] NewDepartments() => Departments.All.Select(d => new DepartmentSpending { Id = d.Id }).ToArray();

        /// <summary>Whether the budget is shared out between departments.</summary>
        public bool HasShares => m_Shares != null;

        /// <summary>Each department's share in basis points, in <see cref="Departments.All"/> order; null when not shared out.</summary>
        public IReadOnlyList<int> Shares => m_Shares;

        /// <summary>A share as shown to the player ("25 %").</summary>
        public static string SharePercent(int bp) => Percent(bp);

        public int ShareBp(string departmentId)
        {
            int i = Departments.IndexOf(departmentId);
            return m_Shares != null && i >= 0 ? m_Shares[i] : 0;
        }

        /// <summary>How each department's last month went, in <see cref="Departments.All"/> order.</summary>
        public IReadOnlyList<DepartmentSpending> Spending => m_Departments;

        /// <summary>How much of its service a department runs, 0 to 10 000 (10 000 for one with no limit).</summary>
        public int ServiceLevelBp(string departmentId)
        {
            int i = Departments.IndexOf(departmentId);
            return i >= 0 ? m_Departments[i].ServiceLevelBp : EconomyMath.BasisPoints;
        }

        /// <summary>
        /// Shares the budget out, in basis points per department in
        /// <see cref="Departments.All"/> order (what is left over is not
        /// spent); null stops sharing it out. Returns an error message, or null.
        /// </summary>
        public string SetBudgetShares(IReadOnlyList<int> shares)
        {
            if (shares == null)
            {
                m_Shares = null;
                return null;
            }

            string error = Departments.Check(shares);
            if (error != null) return error;
            m_Shares = shares.ToArray();
            return null;
        }

        /// <summary>
        /// What the shares divide each month, in cents: the average monthly
        /// revenue (taxes, fees and transfers) of the closed months of the
        /// last year, or this month's so far before any month has closed.
        /// </summary>
        public long OperatingBudgetCents
        {
            get
            {
                int n = Math.Min(12, m_History.Count);
                if (n == 0) return Math.Max(0, Current.CurrentRevenue);
                long sum = 0;
                for (int i = m_History.Count - n; i < m_History.Count; i++) sum += m_History[i].CurrentRevenue;
                return Math.Max(0, sum / n);
            }
        }

        /// <summary>A department's allocation for a month now, in cents; -1 when the budget is not shared out.</summary>
        public long AllocationCents(string departmentId)
        {
            int i = Departments.IndexOf(departmentId);
            if (m_Shares == null || i < 0) return -1;
            return EconomyMath.MulDiv(OperatingBudgetCents, m_Shares[i], EconomyMath.BasisPoints);
        }

        /// <summary>
        /// Shares to start from: what each department needs now, rounded up to
        /// whole percent of the operating budget, scaled down when together
        /// they need more than all of it; equal shares when there is no revenue yet.
        /// </summary>
        public int[] SuggestedShares()
        {
            int n = Departments.Count;
            var shares = new int[n];
            long operating = OperatingBudgetCents;
            if (operating <= 0)
            {
                for (int d = 0; d < n; d++) shares[d] = EconomyMath.BasisPoints / n / 100 * 100;
                return shares;
            }

            long sum = 0;
            for (int d = 0; d < n; d++)
            {
                long need = MonthlyNeedCents(Departments.All[d].Id);
                long bp = (EconomyMath.MulDiv(need, EconomyMath.BasisPoints, operating) + 99) / 100 * 100;
                shares[d] = (int)Math.Min(EconomyMath.BasisPoints, bp);
                sum += shares[d];
            }

            if (sum > EconomyMath.BasisPoints)
            {
                for (int d = 0; d < n; d++) shares[d] = (int)(EconomyMath.MulDiv(shares[d], EconomyMath.BasisPoints, sum) / 100 * 100);
            }

            return shares;
        }

        /// <summary>What a department's monthly costs come to now, in cents.</summary>
        public long MonthlyNeedCents(string departmentId)
        {
            int d = Departments.IndexOf(departmentId);
            long sum = 0;
            foreach (RecurringCost c in m_Recurring.Values)
            {
                if (Departments.ForCost(c.Id) == d) sum += c.MonthlyCents;
            }

            return sum;
        }

        /// <summary>Month end: each department pays its monthly costs within its allocation (see <see cref="OverrunRule"/>).</summary>
        void PayRecurringCosts()
        {
            long operating = OperatingBudgetCents;
            var costs = new List<RecurringCost>[Departments.Count];
            for (int d = 0; d < costs.Length; d++) costs[d] = new List<RecurringCost>();
            foreach (RecurringCost c in m_Recurring.Values) costs[Departments.ForCost(c.Id)].Add(c);

            for (int d = 0; d < Departments.Count; d++)
            {
                Department dep = Departments.All[d];
                DepartmentSpending s = m_Departments[d];
                long need = costs[d].Sum(c => c.MonthlyCents);
                long allocation = m_Shares == null ? long.MaxValue : EconomyMath.MulDiv(operating, m_Shares[d], EconomyMath.BasisPoints);
                bool wasOver = s.Over;
                long paid;
                long spent;
                if (dep.Rule == OverrunRule.Overspend)
                {
                    paid = PayUpTo(costs[d], long.MaxValue);
                    spent = paid;
                }
                else
                {
                    paid = PayUpTo(costs[d], allocation);
                    spent = paid;
                    if (dep.Rule == OverrunRule.DeferMaintenance)
                    {
                        // Last months' backlog first, from what is left; this month's unpaid upkeep joins it.
                        long catchUp = Math.Min(allocation - paid, s.BacklogCents);
                        Pay("backlog:" + dep.Id, catchUp);
                        spent += catchUp;
                        s.BacklogCents += need - paid - catchUp;
                    }
                }

                s.NeedCents = need;
                s.AllocationCents = m_Shares == null ? -1 : allocation;
                s.SpentCents = spent;
                s.Over = need > allocation;
                s.ServiceLevelBp = need <= 0 ? EconomyMath.BasisPoints : (int)EconomyMath.MulDiv(paid, EconomyMath.BasisPoints, need);
                if (s.Over && !wasOver) NotifyOverrun(dep, s);
            }
        }

        long PayUpTo(List<RecurringCost> costs, long limit)
        {
            long paid = 0;
            foreach (RecurringCost c in costs)
            {
                long p = Math.Min(c.MonthlyCents, limit - paid);
                if (p <= 0) break;
                Pay("upkeep:" + c.Id, p);
                paid += p;
            }

            return paid;
        }

        void NotifyOverrun(Department dep, DepartmentSpending s)
        {
            switch (dep.Rule)
            {
                case OverrunRule.DeferMaintenance:
                    Notify(2, Translations.Mark("{0}: maintenance put off"), Translations.Mark("Its share is {1} a month and its upkeep {2}. The rest waits: {3} of work is now behind."),
                        new object[] { dep.Name, Money(s.AllocationCents), Money(s.NeedCents), Money(s.BacklogCents) });
                    break;
                case OverrunRule.CutService:
                    Notify(2, Translations.Mark("{0}: service cut"), Translations.Mark("Its share is {1} a month against costs of {2}; it runs {3} of its service."),
                        new object[] { dep.Name, Money(s.AllocationCents), Money(s.NeedCents), Percent(s.ServiceLevelBp) });
                    break;
                default:
                    Notify(2, Translations.Mark("{0}: over its budget share"), Translations.Mark("It spent {2} against a share of {1} a month. It overspends rather than stop: raise its share or cut its costs."),
                        new object[] { dep.Name, Money(s.AllocationCents), Money(s.NeedCents) });
                    break;
            }
        }

        // ---------- Saves (economy save version 3) ----------

        internal void WriteDepartments(BinaryWriter w)
        {
            w.Write(m_Shares != null);
            w.Write(m_Departments.Length);
            for (int d = 0; d < m_Departments.Length; d++)
            {
                DepartmentSpending s = m_Departments[d];
                w.Write(s.Id);
                w.Write(m_Shares != null ? m_Shares[d] : 0);
                w.Write(s.NeedCents);
                w.Write(s.AllocationCents);
                w.Write(s.SpentCents);
                w.Write(s.BacklogCents);
                w.Write(s.ServiceLevelBp);
                w.Write(s.Over);
            }
        }

        /// <summary>Reads <see cref="WriteDepartments"/>; departments no longer known are dropped, new ones start with no share.</summary>
        internal void ReadDepartments(BinaryReader r)
        {
            ResetDepartments();
            bool hasShares = r.ReadBoolean();
            int[] shares = hasShares ? new int[Departments.Count] : null;
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string id = r.ReadString();
                int share = r.ReadInt32();
                var s = new DepartmentSpending
                {
                    Id = id,
                    NeedCents = r.ReadInt64(),
                    AllocationCents = r.ReadInt64(),
                    SpentCents = r.ReadInt64(),
                    BacklogCents = r.ReadInt64(),
                    ServiceLevelBp = r.ReadInt32(),
                    Over = r.ReadBoolean(),
                };
                int d = Departments.IndexOf(id);
                if (d < 0) continue;
                m_Departments[d] = s;
                if (shares != null) shares[d] = share;
            }

            m_Shares = shares;
        }

        /// <summary>No shares and nothing behind: games saved before budget shares.</summary>
        internal void ResetDepartments()
        {
            m_Shares = null;
            DepartmentSpending[] fresh = NewDepartments();
            Array.Copy(fresh, m_Departments, fresh.Length);
        }
    }
}
