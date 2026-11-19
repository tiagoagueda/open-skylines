using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Economy
{
    /// <summary>A bank loan to the municipality, repaid in equal monthly instalments.</summary>
    public sealed class Loan
    {
        public int Id { get; internal set; }
        public long PrincipalCents { get; internal set; }
        public long OutstandingCents { get; internal set; }
        public int RateBp { get; internal set; }
        public int MonthsLeft { get; internal set; }
        public long MonthlyPaymentCents { get; internal set; }
        public long TakenMs { get; internal set; }
    }

    public enum GrantStatus : byte
    {
        Applied,
        Approved,
        Rejected,
        Completed,
        ClawedBack,
    }

    /// <summary>A project grant the municipality applied for, and how its conditions stand.</summary>
    public sealed class Grant
    {
        public int Id { get; internal set; }
        public GrantRule Rule { get; internal set; }
        public GrantStatus Status { get; internal set; }
        public long AppliedMs { get; internal set; }
        public long DecisionMs { get; internal set; }
        public long DeadlineMs { get; internal set; }

        /// <summary>Spent so far on projects that meet the condition, in cents.</summary>
        public long SpentCents { get; internal set; }

        /// <summary>Whole project cost the grant expects: the grant plus the municipality's share.</summary>
        public long RequiredSpendCents => Rule.CoFundingBp >= EconomyMath.BasisPoints
            ? Rule.AmountCents
            : EconomyMath.MulDiv(Rule.AmountCents, EconomyMath.BasisPoints, EconomyMath.BasisPoints - Rule.CoFundingBp);
    }

    /// <summary>A monthly cost another system runs (a service, a utility), registered by id.</summary>
    public sealed class RecurringCost
    {
        public string Id;
        public string Name;
        public long MonthlyCents;
    }

    /// <summary>
    /// An incentive to attract firms: a business tax break for firms founded
    /// while it is on, and the municipality paying part of their rent.
    /// </summary>
    public sealed class Incentive
    {
        /// <summary>Industry id, or "*" for every industry.</summary>
        public string IndustryId;
        public int TaxReliefBp;
        public int Years;
        public int RentSubsidyBp;
    }

    /// <summary>One closed (or the current) month of the budget, line by line, in cents.</summary>
    public sealed class BudgetMonth
    {
        public int Year;
        public int Month;
        public readonly SortedDictionary<string, long> Income = new SortedDictionary<string, long>(StringComparer.Ordinal);
        public readonly SortedDictionary<string, long> Expenses = new SortedDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>Taxes, fees and transfers: the revenue the debt limit is measured on.</summary>
        public long CurrentRevenue;
        public long ClosingBalance;

        /// <summary>Taxes and fees the municipality could not collect (households without money).</summary>
        public long Uncollected;

        public long TotalIncome => Income.Values.Sum();
        public long TotalExpenses => Expenses.Values.Sum();
        public long Net => TotalIncome - TotalExpenses;
    }

    /// <summary>
    /// The municipality's money: taxes and fees at the rates the player sets
    /// within the ruleset's ranges, transfers from higher government, grants,
    /// bank loans under the legal debt limit, and the costs other systems
    /// charge. Ledger lines are named "kind:id" ("tax:income",
    /// "upkeep:water", "loan:3") so the panels can group them.
    /// </summary>
    public sealed class MunicipalBudget
    {
        public const int HistoryMonths = 36;

        readonly SortedDictionary<string, int> m_TaxRates = new SortedDictionary<string, int>(StringComparer.Ordinal);
        readonly SortedDictionary<string, long> m_Fees = new SortedDictionary<string, long>(StringComparer.Ordinal);
        readonly SortedDictionary<string, RecurringCost> m_Recurring = new SortedDictionary<string, RecurringCost>(StringComparer.Ordinal);
        readonly List<Loan> m_Loans = new List<Loan>();
        readonly List<Grant> m_Grants = new List<Grant>();
        readonly List<Incentive> m_Incentives = new List<Incentive>();
        readonly List<BudgetMonth> m_History = new List<BudgetMonth>();
        int m_NextLoanId = 1;
        int m_NextGrantId = 1;

        public IFiscalRules Rules { get; private set; }
        public long BalanceCents { get; private set; }

        /// <summary>The cheat: spending never fails and the balance shows as unlimited.</summary>
        public bool UnlimitedMoney { get; set; }

        public BudgetMonth Current { get; private set; } = new BudgetMonth();

        /// <summary>Closed months, oldest first, at most <see cref="HistoryMonths"/>.</summary>
        public IReadOnlyList<BudgetMonth> History => m_History;

        public IReadOnlyList<Loan> Loans => m_Loans;
        public IReadOnlyList<Grant> Grants => m_Grants;
        public IReadOnlyList<Incentive> Incentives => m_Incentives;
        public IEnumerable<RecurringCost> RecurringCosts => m_Recurring.Values;

        public long DebtCents => m_Loans.Sum(l => l.OutstandingCents);

        /// <summary>Most debt the rules allow now, in cents.</summary>
        public long DebtLimitCents { get; private set; }

        public bool OverDebtLimit => DebtCents > DebtLimitCents;
        public bool Overdrawn => !UnlimitedMoney && BalanceCents < 0;

        /// <summary>Raised for notifications: (importance 0-3, title, body).</summary>
        /// <summary>Raised for notifications: importance 0-3, English title and body formats, their arguments.</summary>
        internal Action<int, string, string, object[]> Notify = (_, _, _, _) => { };

        public MunicipalBudget(IFiscalRules rules, long calendarMs)
        {
            Rules = rules ?? throw new ArgumentNullException(nameof(rules));
            BalanceCents = rules.StartingCashCents;
            foreach (TaxRate t in rules.Taxes) m_TaxRates[t.Id] = t.RateBp;
            foreach (FeeRule f in rules.Fees) m_Fees[f.Id] = f.AmountCents;
            StartMonth(calendarMs);
            DebtLimitCents = ComputeDebtLimit();
        }

        void StartMonth(long calendarMs)
        {
            Calendar.CalendarDate d = Calendar.GameCalendar.ToDate(calendarMs);
            Current = new BudgetMonth { Year = d.Year, Month = d.Month };
        }

        // ---------- Rates ----------

        public int TaxRateBp(string taxId) => m_TaxRates.TryGetValue(taxId, out int r) ? r : 0;
        public long FeeCents(string feeId) => m_Fees.TryGetValue(feeId, out long c) ? c : 0;

        /// <summary>Every tax on <paramref name="taxBase"/>, with the rate in force.</summary>
        public List<TaxRate> TaxesOn(TaxBase taxBase)
        {
            var list = new List<TaxRate>();
            foreach (TaxRate t in Rules.Taxes)
            {
                if (t.Base != taxBase) continue;
                TaxRate tax = t;
                tax.RateBp = TaxRateBp(t.Id);
                list.Add(tax);
            }

            return list;
        }

        /// <summary>
        /// Takes a rate from the game's rule state (where <c>SetTaxRateCommand</c>
        /// stores what the player chose), without checks: the command checked.
        /// </summary>
        public void SyncTaxRate(string taxId, int rateBp)
        {
            if (m_TaxRates.ContainsKey(taxId)) m_TaxRates[taxId] = rateBp;
        }

        /// <summary>Sets a tax rate. Returns an error message, or null when done.</summary>
        public string SetTaxRate(string taxId, int rateBp)
        {
            foreach (TaxRate t in Rules.Taxes)
            {
                if (t.Id != taxId) continue;
                if (t.SetByState) return $"{t.Name}: the state sets this rate";
                if (rateBp < t.MinRateBp || rateBp > t.MaxRateBp)
                    return $"{t.Name}: the rules allow {t.MinRateBp / 100.0:0.##} % to {t.MaxRateBp / 100.0:0.##} %";
                m_TaxRates[taxId] = rateBp;
                return null;
            }

            return $"there is no tax '{taxId}' in these rules";
        }

        public string SetFee(string feeId, long cents)
        {
            foreach (FeeRule f in Rules.Fees)
            {
                if (f.Id != feeId) continue;
                if (cents < f.MinCents || cents > f.MaxCents)
                    return $"{f.Name}: the rules allow {f.MinCents / 100.0:0.##} to {f.MaxCents / 100.0:0.##} a month";
                m_Fees[feeId] = cents;
                return null;
            }

            return $"there is no fee '{feeId}' in these rules";
        }

        // ---------- Money in and out ----------

        public void Receive(string line, long cents)
        {
            if (cents == 0) return;
            BalanceCents += cents;
            Current.Income.TryGetValue(line, out long v);
            Current.Income[line] = v + cents;
            if (line.StartsWith("tax:", StringComparison.Ordinal) || line.StartsWith("fee:", StringComparison.Ordinal) || line.StartsWith("transfer:", StringComparison.Ordinal))
            {
                Current.CurrentRevenue += cents;
            }
        }

        public void Pay(string line, long cents)
        {
            if (cents == 0) return;
            if (!UnlimitedMoney) BalanceCents -= cents;
            Current.Expenses.TryGetValue(line, out long v);
            Current.Expenses[line] = v + cents;
        }

        /// <summary>Whether a one-off cost can be paid now (the cheat always can).</summary>
        public bool CanAfford(long cents) => UnlimitedMoney || BalanceCents >= cents;

        public void NoteUncollected(long cents) => Current.Uncollected += cents;

        /// <summary>Adds or replaces a monthly cost; 0 removes it.</summary>
        public void SetRecurring(string id, string name, long monthlyCents)
        {
            if (monthlyCents <= 0) m_Recurring.Remove(id);
            else m_Recurring[id] = new RecurringCost { Id = id, Name = name ?? id, MonthlyCents = monthlyCents };
        }

        public void SetIncentive(Incentive incentive)
        {
            m_Incentives.RemoveAll(i => i.IndustryId == incentive.IndustryId);
            if (incentive.TaxReliefBp > 0 || incentive.RentSubsidyBp > 0) m_Incentives.Add(incentive);
        }

        public Incentive IncentiveFor(string industryId) =>
            m_Incentives.FirstOrDefault(i => i.IndustryId == industryId) ?? m_Incentives.FirstOrDefault(i => i.IndustryId == "*");

        /// <summary>Whole currency units with thousands separators, for messages.</summary>
        public static string Money(long cents) => (cents / 100).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);

        // ---------- Loans ----------

        /// <summary>Yearly interest a bank would charge on a new loan that brings debt to <paramref name="debtAfter"/>.</summary>
        public int OfferedRateBp(long debtAfter)
        {
            DebtRule r = Rules.Debt;
            long limit = Math.Max(1, DebtLimitCents);
            long ratioBp = EconomyMath.MulDiv(debtAfter, EconomyMath.BasisPoints, limit);
            // Premium grows with the square of how close the debt is to the limit.
            long premium = EconomyMath.MulDiv(EconomyMath.MulDiv(ratioBp, ratioBp, EconomyMath.BasisPoints), r.RiskPremiumBp, EconomyMath.BasisPoints);
            if (Overdrawn) premium += r.RiskPremiumBp / 2;
            return (int)Math.Min(5000, r.BaseInterestBp + premium);
        }

        /// <summary>Equal monthly payment that repays <paramref name="principal"/> in <paramref name="months"/> at a yearly rate.</summary>
        public static long Annuity(long principal, int rateBp, int months)
        {
            if (months <= 0) return principal;
            if (rateBp <= 0) return (principal + months - 1) / months;
            decimal r = rateBp / 10000m / 12m;
            decimal growth = 1m;
            for (int i = 0; i < months; i++) growth *= 1m + r;
            decimal payment = principal * r * growth / (growth - 1m);
            return (long)decimal.Ceiling(payment);
        }

        /// <summary>Borrows from a bank. Returns an error message, or null when the money arrived.</summary>
        public string TakeLoan(long amountCents, int years, long calendarMs)
        {
            DebtRule rule = Rules.Debt;
            if (amountCents <= 0) return "the amount must be above zero";
            if (years < 1 || years > rule.MaxYears) return $"loans run from 1 to {rule.MaxYears} years";
            long after = DebtCents + amountCents;
            if (after > DebtLimitCents)
                return $"the legal debt limit is {DebtLimitCents / 100:N0}; debt would reach {after / 100:N0}";

            int rate = OfferedRateBp(after);
            var loan = new Loan
            {
                Id = m_NextLoanId++,
                PrincipalCents = amountCents,
                OutstandingCents = amountCents,
                RateBp = rate,
                MonthsLeft = years * 12,
                MonthlyPaymentCents = Annuity(amountCents, rate, years * 12),
                TakenMs = calendarMs,
            };
            m_Loans.Add(loan);
            Receive("loan:" + loan.Id, amountCents);
            return null;
        }

        /// <summary>Pays back part or all of a loan early. Returns an error message, or null.</summary>
        public string RepayLoan(int loanId, long amountCents)
        {
            Loan loan = m_Loans.FirstOrDefault(l => l.Id == loanId);
            if (loan == null) return $"there is no loan {loanId}";
            amountCents = Math.Min(amountCents <= 0 ? loan.OutstandingCents : amountCents, loan.OutstandingCents);
            if (!CanAfford(amountCents)) return "there is not enough money";
            Pay("principal:" + loan.Id, amountCents);
            loan.OutstandingCents -= amountCents;
            if (loan.OutstandingCents <= 0) m_Loans.Remove(loan);
            else loan.MonthlyPaymentCents = Annuity(loan.OutstandingCents, loan.RateBp, loan.MonthsLeft);
            return null;
        }

        long ComputeDebtLimit()
        {
            // Revenue per past year, most recent first; a part year counts as a whole year at its pace.
            var years = new List<long>();
            for (int end = m_History.Count; end > 0; end -= 12)
            {
                int start = Math.Max(0, end - 12);
                long sum = 0;
                for (int i = start; i < end; i++) sum += m_History[i].CurrentRevenue;
                years.Add(sum * 12 / (end - start));
            }

            long limit = Rules.DebtLimitCents(years);
            return Math.Max(m_MinimumDebtLimit, limit);
        }

        /// <summary>Debt limit before the municipality has a revenue history (a new town can still borrow to start).</summary>
        public long MinimumDebtLimitCents
        {
            get => m_MinimumDebtLimit;
            set
            {
                m_MinimumDebtLimit = value;
                DebtLimitCents = ComputeDebtLimit();
            }
        }

        long m_MinimumDebtLimit;

        // ---------- Grants ----------

        /// <summary>Applies for a grant the rules offer. Returns an error message, or null when the application is in.</summary>
        public string ApplyForGrant(string grantId, int population, long calendarMs)
        {
            foreach (GrantRule g in Rules.Grants)
            {
                if (g.Id != grantId) continue;
                if (m_Grants.Any(x => x.Rule.Id == grantId && (x.Status == GrantStatus.Applied || x.Status == GrantStatus.Approved)))
                    return $"{g.Name}: an application is already open";
                if (population < g.MinPopulation)
                    return $"{g.Name}: needs at least {g.MinPopulation:N0} residents";
                m_Grants.Add(new Grant { Id = m_NextGrantId++, Rule = g, Status = GrantStatus.Applied, AppliedMs = calendarMs });
                return null;
            }

            return $"there is no grant '{grantId}' in these rules";
        }

        /// <summary>
        /// A building system reports money spent on a finished project with a
        /// tag ("transit", "school"...). Counts towards grants that require it.
        /// </summary>
        public void ReportProject(string tag, long costCents)
        {
            foreach (Grant g in m_Grants)
            {
                if (g.Status != GrantStatus.Approved || !string.Equals(g.Rule.Requires, tag, StringComparison.Ordinal)) continue;
                g.SpentCents += costCents;
                if (g.SpentCents >= g.RequiredSpendCents)
                {
                    g.Status = GrantStatus.Completed;
                    Notify(1, "{0}: conditions met", "The grant is now ours to keep.", new object[] { g.Rule.Name });
                }

                return;
            }
        }

        // ---------- Month end ----------

        /// <summary>
        /// Closes the month: transfers, recurring costs, loan instalments,
        /// overdraft interest, grant decisions and deadlines, the debt limit.
        /// <paramref name="decide"/> draws whether a grant application succeeds (bp).
        /// </summary>
        internal void CloseMonth(long calendarMs, int population, Func<long, bool> decide)
        {
            foreach (TransferRule t in Rules.Transfers)
            {
                long yearly = t.BasePerYearCents + t.PerResidentPerYearCents * population;
                Receive("transfer:" + t.Id, yearly / 12);
            }

            foreach (RecurringCost c in m_Recurring.Values) Pay("upkeep:" + c.Id, c.MonthlyCents);

            for (int i = m_Loans.Count - 1; i >= 0; i--)
            {
                Loan loan = m_Loans[i];
                long interest = EconomyMath.MulDiv(loan.OutstandingCents, loan.RateBp, 12L * EconomyMath.BasisPoints);
                long payment = Math.Min(loan.MonthlyPaymentCents, loan.OutstandingCents + interest);
                long principal = payment - interest;
                Pay("interest:" + loan.Id, interest);
                Pay("principal:" + loan.Id, principal);
                loan.OutstandingCents -= principal;
                loan.MonthsLeft--;
                if (loan.OutstandingCents <= 0 || loan.MonthsLeft <= 0)
                {
                    if (loan.OutstandingCents > 0) Pay("principal:" + loan.Id, loan.OutstandingCents);
                    m_Loans.RemoveAt(i);
                }
            }

            if (BalanceCents < 0 && !UnlimitedMoney)
            {
                Pay("overdraft", EconomyMath.MulDiv(-BalanceCents, Rules.Debt.OverdraftInterestBp, 12L * EconomyMath.BasisPoints));
            }

            foreach (Grant g in m_Grants)
            {
                if (g.Status == GrantStatus.Applied && calendarMs - g.AppliedMs >= 55L * EconomyMath.MsPerDay)
                {
                    g.DecisionMs = calendarMs;
                    // Applications from municipalities in financial trouble rarely succeed.
                    bool approved = decide(OverDebtLimit || Overdrawn ? 2000 : 7000);
                    if (approved)
                    {
                        g.Status = GrantStatus.Approved;
                        g.DeadlineMs = calendarMs + g.Rule.DeadlineMonths * 30L * EconomyMath.MsPerDay;
                        Receive("grant:" + g.Rule.Id, g.Rule.AmountCents);
                        Notify(1, "{0} approved", "{1} received. Spend {2} on {3} within {4} months, or it is clawed back.",
                            new object[] { g.Rule.Name, Money(g.Rule.AmountCents), Money(g.RequiredSpendCents), g.Rule.Requires, g.Rule.DeadlineMonths });
                    }
                    else
                    {
                        g.Status = GrantStatus.Rejected;
                        Notify(2, "{0} refused", "The application was not successful this time.", new object[] { g.Rule.Name });
                    }
                }
                else if (g.Status == GrantStatus.Approved && calendarMs >= g.DeadlineMs)
                {
                    g.Status = GrantStatus.ClawedBack;
                    Pay("clawback:" + g.Rule.Id, g.Rule.AmountCents);
                    Notify(3, "{0} clawed back", "The conditions were not met by the deadline; the grant has been paid back.", new object[] { g.Rule.Name });
                }
            }

            Current.ClosingBalance = BalanceCents;
            m_History.Add(Current);
            if (m_History.Count > HistoryMonths) m_History.RemoveAt(0);

            bool wasOver = OverDebtLimit;
            DebtLimitCents = ComputeDebtLimit();
            if (OverDebtLimit && !wasOver)
            {
                Notify(3, "Over the legal debt limit", "Debt of {0} is above the limit of {1}. No new loans until it is back under; bankruptcy can follow.",
                    new object[] { Money(DebtCents), Money(DebtLimitCents) });
            }

            if (Overdrawn)
            {
                Notify(2, "The municipality is overdrawn", "The bank charges overdraft interest every month. Raise revenue, cut costs or take a loan.", Array.Empty<object>());
            }

            StartMonth(calendarMs);
        }
    }
}
