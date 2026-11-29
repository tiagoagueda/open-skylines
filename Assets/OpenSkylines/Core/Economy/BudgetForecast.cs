using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenSkylines.Core.Economy
{
    /// <summary>One projected month of the budget, in cents.</summary>
    public sealed class ForecastMonth
    {
        public int Year;
        public int Month;

        /// <summary>Taxes, fees, tariffs, transfers and other recurring income still to come in the month.</summary>
        public long IncomeCents;

        /// <summary>The departments' monthly costs, with maintenance caught up on.</summary>
        public long UpkeepCents;

        /// <summary>Loan interest and repayments.</summary>
        public long LoanCents;

        /// <summary>Other recurring spending, as in recent months.</summary>
        public long OtherCents;

        public long OverdraftCents;
        public long ClosingBalanceCents;

        public long ExpensesCents => UpkeepCents + LoanCents + OtherCents + OverdraftCents;
        public long NetCents => IncomeCents - ExpensesCents;
    }

    /// <summary>The budget's next twelve months (issue #667). Read only: it changes nothing and is not saved.</summary>
    public sealed class BudgetForecast
    {
        public const int Length = 12;

        public readonly List<ForecastMonth> Months = new List<ForecastMonth>(Length);

        /// <summary>The growth assumed, basis points of today's size a month.</summary>
        public int GrowthBpPerMonth;

        /// <summary>Index in <see cref="Months"/> of the first month that ends below zero; -1 when none does.</summary>
        public int RunsOut = -1;

        public const int MaxGrowthBp = 200;
        const int GrowthWindow = 7;

        /// <summary>
        /// The city's growth a month from the jobs filled (residents' and
        /// in-commuters') over the last months closed: the change per month
        /// against the first of them, within ±2 %. Jobs, not revenue, so that
        /// a change of tax rate is not taken for growth. 0 with under three months.
        /// </summary>
        public static int GrowthFrom(IReadOnlyList<EconomyMonth> history)
        {
            if (history == null || history.Count < 3) return 0;
            int n = Math.Min(GrowthWindow, history.Count);
            EconomyMonth first = history[history.Count - n];
            EconomyMonth last = history[history.Count - 1];
            long from = first.Employed + first.InCommuters;
            if (from <= 0) return 0;
            long change = last.Employed + last.InCommuters - from;
            return (int)EconomyMath.Clamp(change * EconomyMath.BasisPoints / from / (n - 1), -MaxGrowthBp, MaxGrowthBp);
        }
    }

    /// <summary>
    /// The projection behind <see cref="BudgetForecast"/>: last month's taxes,
    /// fees and tariffs at today's rates, growing with the city; transfers by
    /// the rules' formula; the departments' monthly costs as they are now,
    /// within their shares; each loan's own instalments; overdraft interest.
    /// One-off money (building, loans, grants, sales, disasters) is left out.
    /// </summary>
    public sealed partial class MunicipalBudget
    {
        // The rates in force when the last month closed: what its taxes and fees were charged at.
        readonly SortedDictionary<string, int> m_ClosedTaxRates = new SortedDictionary<string, int>(StringComparer.Ordinal);
        readonly SortedDictionary<string, long> m_ClosedFees = new SortedDictionary<string, long>(StringComparer.Ordinal);

        void NoteClosedRates()
        {
            m_ClosedTaxRates.Clear();
            foreach (KeyValuePair<string, int> r in m_TaxRates) m_ClosedTaxRates[r.Key] = r.Value;
            m_ClosedFees.Clear();
            foreach (KeyValuePair<string, long> f in m_Fees) m_ClosedFees[f.Key] = f.Value;
        }

        internal void WriteClosedRates(BinaryWriter w)
        {
            w.Write(m_ClosedTaxRates.Count);
            foreach (KeyValuePair<string, int> r in m_ClosedTaxRates)
            {
                w.Write(r.Key);
                w.Write(r.Value);
            }

            w.Write(m_ClosedFees.Count);
            foreach (KeyValuePair<string, long> f in m_ClosedFees)
            {
                w.Write(f.Key);
                w.Write(f.Value);
            }
        }

        internal void ReadClosedRates(BinaryReader r)
        {
            ClearClosedRates();
            int taxes = r.ReadInt32();
            for (int i = 0; i < taxes; i++)
            {
                string id = r.ReadString();
                m_ClosedTaxRates[id] = r.ReadInt32();
            }

            int fees = r.ReadInt32();
            for (int i = 0; i < fees; i++)
            {
                string id = r.ReadString();
                m_ClosedFees[id] = r.ReadInt64();
            }
        }

        /// <summary>Games saved before the forecast: last month's lines are taken as charged at today's rates.</summary>
        internal void ClearClosedRates()
        {
            m_ClosedTaxRates.Clear();
            m_ClosedFees.Clear();
        }

        // Money that comes or goes once: not projected.
        static readonly string[] s_OneOffPrefixes =
        {
            "loan:", "grant:", "cofunding:", "refund:", "clawback:", "construction:", "sale:", "flood:", "damage:", "recovery:", "disasters:", "dams:", "events:",
        };

        static readonly string[] s_OneOffLines =
        {
            "property:national_assets", "property:expropriation", "property:heritage_demolition", "transit:vehicles", "transit:vehicle_sales",
            "concession:compensation", "incentive:training", "incentive:renovation", "social_housing:renovation",
        };

        static bool IsOneOff(string line) =>
            s_OneOffPrefixes.Any(p => line.StartsWith(p, StringComparison.Ordinal)) || Array.IndexOf(s_OneOffLines, line) >= 0;

        static bool Starts(string line, string prefix) => line.StartsWith(prefix, StringComparison.Ordinal);

        /// <summary>Income that grows and shrinks with the city.</summary>
        static bool Grows(string line) => Starts(line, "tax:") || Starts(line, "fee:") || Starts(line, "tariff:") || line == "concession:rent";

        /// <summary>Lines the projection works out itself.</summary>
        bool WorkedOut(string line) =>
            Starts(line, "interest:") || Starts(line, "principal:") || Starts(line, "backlog:") || line == "overdraft"
            || (Starts(line, "upkeep:") && m_Recurring.ContainsKey(line.Substring("upkeep:".Length)));

        /// <summary>A tax or fee line of last month as today's rate would have raised it.</summary>
        long AtTodaysRate(string line, long cents)
        {
            if (Starts(line, "tax:"))
            {
                string id = line.Substring(4);
                if (m_ClosedTaxRates.TryGetValue(id, out int then) && then > 0 && m_TaxRates.TryGetValue(id, out int now) && now != then)
                    return EconomyMath.MulDiv(cents, now, then);
            }
            else if (Starts(line, "fee:"))
            {
                string id = line.Substring(4);
                if (m_ClosedFees.TryGetValue(id, out long then) && then > 0 && m_Fees.TryGetValue(id, out long now) && now != then)
                    return EconomyMath.MulDiv(cents, now, then);
            }

            return cents;
        }

        /// <summary>
        /// The next twelve months, the first being the one now running (what it
        /// already took in and spent is not counted again). Null before a month
        /// has closed: there is nothing yet to go by.
        /// </summary>
        public BudgetForecast Forecast(int population, int growthBpPerMonth)
        {
            if (m_History.Count == 0) return null;
            var forecast = new BudgetForecast { GrowthBpPerMonth = growthBpPerMonth };
            BudgetMonth last = m_History[m_History.Count - 1];

            // Each line's usual month, before growth.
            var growing = new SortedDictionary<string, long>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, long> kv in last.Income)
            {
                if (Grows(kv.Key)) growing[kv.Key] = AtTodaysRate(kv.Key, kv.Value);
            }

            // Everything else that recurs: the average of the last three months.
            int recent = Math.Min(3, m_History.Count);
            var otherIncome = new SortedDictionary<string, long>(StringComparer.Ordinal);
            var otherSpending = new SortedDictionary<string, long>(StringComparer.Ordinal);
            for (int i = m_History.Count - recent; i < m_History.Count; i++)
            {
                foreach (KeyValuePair<string, long> kv in m_History[i].Income)
                {
                    if (Grows(kv.Key) || IsOneOff(kv.Key) || Rules.Transfers.Any(t => "transfer:" + t.Id == kv.Key)) continue;
                    otherIncome.TryGetValue(kv.Key, out long v);
                    otherIncome[kv.Key] = v + kv.Value;
                }

                foreach (KeyValuePair<string, long> kv in m_History[i].Expenses)
                {
                    if (WorkedOut(kv.Key) || IsOneOff(kv.Key)) continue;
                    otherSpending.TryGetValue(kv.Key, out long v);
                    otherSpending[kv.Key] = v + kv.Value;
                }
            }

            var owed = m_Loans.Select(l => l.OutstandingCents).ToArray();
            var left = m_Loans.Select(l => l.MonthsLeft).ToArray();
            long[] backlog = m_Departments.Select(d => d.BacklogCents).ToArray();
            long operating = OperatingBudgetCents;
            long balance = BalanceCents;
            int year = Current.Year, month = Current.Month;

            for (int k = 0; k < BudgetForecast.Length; k++)
            {
                var m = new ForecastMonth { Year = year, Month = month };
                long factor = Math.Max(0, EconomyMath.BasisPoints + (long)growthBpPerMonth * (k + 1));
                // What the running month already holds is in the balance: only the rest is to come.
                bool running = k == 0;

                foreach (KeyValuePair<string, long> kv in growing)
                    m.IncomeCents += ToCome(EconomyMath.MulDiv(kv.Value, factor, EconomyMath.BasisPoints), running, Current.Income, kv.Key);
                foreach (KeyValuePair<string, long> kv in otherIncome)
                    m.IncomeCents += ToCome(kv.Value / recent, running, Current.Income, kv.Key);
                foreach (TransferRule t in Rules.Transfers)
                {
                    long residents = EconomyMath.MulDiv(population, factor, EconomyMath.BasisPoints);
                    m.IncomeCents += (t.BasePerYearCents + t.PerResidentPerYearCents * residents) / 12;
                }

                foreach (KeyValuePair<string, long> kv in otherSpending)
                    m.OtherCents += ToCome(kv.Value / recent, running, Current.Expenses, kv.Key);

                for (int d = 0; d < Departments.Count; d++)
                {
                    long need = MonthlyNeedCents(Departments.All[d].Id);
                    OverrunRule rule = Departments.All[d].Rule;
                    if (m_Shares == null || rule == OverrunRule.Overspend)
                    {
                        m.UpkeepCents += need;
                        continue;
                    }

                    long allocation = EconomyMath.MulDiv(EconomyMath.MulDiv(operating, factor, EconomyMath.BasisPoints), m_Shares[d], EconomyMath.BasisPoints);
                    long paid = Math.Min(need, allocation);
                    m.UpkeepCents += paid;
                    if (rule != OverrunRule.DeferMaintenance) continue;
                    long catchUp = Math.Min(allocation - paid, backlog[d]);
                    m.UpkeepCents += catchUp;
                    backlog[d] += need - paid - catchUp;
                }

                // Each loan as CloseMonth pays it.
                for (int i = 0; i < owed.Length; i++)
                {
                    if (owed[i] <= 0) continue;
                    long interest = EconomyMath.MulDiv(owed[i], m_Loans[i].RateBp, 12L * EconomyMath.BasisPoints);
                    long payment = Math.Min(m_Loans[i].MonthlyPaymentCents, owed[i] + interest);
                    owed[i] -= payment - interest;
                    if (--left[i] <= 0 && owed[i] > 0)
                    {
                        payment += owed[i];
                        owed[i] = 0;
                    }

                    m.LoanCents += payment;
                }

                balance += m.IncomeCents - m.UpkeepCents - m.LoanCents - m.OtherCents;
                if (balance < 0 && !UnlimitedMoney)
                {
                    m.OverdraftCents = EconomyMath.MulDiv(-balance, Rules.Debt.OverdraftInterestBp, 12L * EconomyMath.BasisPoints);
                    balance -= m.OverdraftCents;
                }

                m.ClosingBalanceCents = balance;
                if (balance < 0 && !UnlimitedMoney && forecast.RunsOut < 0) forecast.RunsOut = k;
                forecast.Months.Add(m);

                if (++month > 12)
                {
                    month = 1;
                    year++;
                }
            }

            return forecast;
        }

        static long ToCome(long usual, bool running, SortedDictionary<string, long> soFar, string line)
        {
            if (!running) return usual;
            soFar.TryGetValue(line, out long had);
            return Math.Max(0, usual - had);
        }
    }
}
