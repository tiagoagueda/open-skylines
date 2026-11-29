using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Utilities;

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

        /// <summary>Taxes, fees, utility tariffs and transfers: the revenue the debt limit is measured on.</summary>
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
    public sealed partial class MunicipalBudget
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

        /// <summary>As <see cref="Notify"/>, for a warning that bankruptcy is coming (the auto-pause rules, issue #709); unset, such warnings go to <see cref="Notify"/>.</summary>
        internal Action<int, string, string, object[]> NotifyBankruptcyWarning;

        void WarnOfBankruptcy(int importance, string title, string body, object[] args) =>
            (NotifyBankruptcyWarning ?? Notify)(importance, title, body, args);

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

        /// <summary>
        /// God mode (issue #329): the player acts as the state too, so the
        /// rates the state sets (<see cref="TaxRate.SetByState"/>) are theirs
        /// to set, within the ruleset's range, with <c>state.taxes</c>.
        /// </summary>
        public static bool GodMode;

        /// <summary>True when <paramref name="taxId"/> is a tax the state sets under <paramref name="rules"/>.</summary>
        public static bool IsStateTax(IFiscalRules rules, string taxId)
        {
            if (rules == null || taxId == null) return false;
            foreach (TaxRate t in rules.Taxes)
            {
                if (t.Id == taxId) return t.SetByState;
            }

            return false;
        }

        /// <summary>What setting the tax's rate needs: <c>state.taxes</c> for a tax the state sets, else <c>finance.taxes</c>.</summary>
        public static string TaxPermission(IFiscalRules rules, string taxId) =>
            IsStateTax(rules, taxId) ? Politics.Permissions.StateTaxes : Politics.Permissions.FinanceTaxes;

        /// <summary>True when the player may set the tax's rate at all: a municipal tax, or the state's in god mode.</summary>
        public static bool PlayerSets(IFiscalRules rules, string taxId) => GodMode || !IsStateTax(rules, taxId);

        /// <summary>Every tax on <paramref name="taxBase"/>, with the rate in force.</summary>
        public List<TaxRate> TaxesOn(TaxBase taxBase)
        {
            var list = new List<TaxRate>();
            TaxesOn(taxBase, list);
            return list;
        }

        /// <summary>As <see cref="TaxesOn(TaxBase)"/>, into a list of the caller's (cleared first), so a loop allocates nothing.</summary>
        public void TaxesOn(TaxBase taxBase, List<TaxRate> into)
        {
            into.Clear();
            foreach (TaxRate t in Rules.Taxes)
            {
                if (t.Base != taxBase) continue;
                TaxRate tax = t;
                tax.RateBp = TaxRateBp(t.Id);
                into.Add(tax);
            }
        }

        /// <summary>
        /// Takes a rate from the game's rule state (where <c>SetTaxRateCommand</c>
        /// stores what the player chose), without checks: the command checked.
        /// </summary>
        public void SyncTaxRate(string taxId, int rateBp)
        {
            // Under the state's recovery programme the rate cannot go below its floor (Bankruptcy.cs).
            if (m_TaxRates.ContainsKey(taxId)) m_TaxRates[taxId] = Math.Max(rateBp, TaxFloorBp(taxId));
        }

        /// <summary>Sets a tax rate. Returns an error message, or null when done.</summary>
        public string SetTaxRate(string taxId, int rateBp)
        {
            foreach (TaxRate t in Rules.Taxes)
            {
                if (t.Id != taxId) continue;
                if (t.SetByState) return Translations.T("{0}: the state sets this rate.", Translations.T(t.Name));
                if (rateBp < t.MinRateBp || rateBp > t.MaxRateBp)
                    return Translations.T("{0}: the rules allow {1} to {2}.", Translations.T(t.Name), Percent(t.MinRateBp), Percent(t.MaxRateBp));
                if (rateBp < TaxFloorBp(taxId))
                    return Translations.T("{0}: under the state's recovery programme it stays at {1}.", Translations.T(t.Name), Percent(TaxFloorBp(taxId)));
                m_TaxRates[taxId] = rateBp;
                return null;
            }

            return Translations.T("There is no tax '{0}' in these rules.", taxId);
        }

        public string SetFee(string feeId, long cents)
        {
            foreach (FeeRule f in Rules.Fees)
            {
                if (f.Id != feeId) continue;
                if (cents < f.MinCents || cents > f.MaxCents)
                    return Translations.T("{0}: the rules allow {1} to {2} a month.", Translations.T(f.Name), Money(f.MinCents), Money(f.MaxCents));
                m_Fees[feeId] = cents;
                return null;
            }

            return Translations.T("There is no fee '{0}' in these rules.", feeId);
        }

        // ---------- Money in and out ----------

        public void Receive(string line, long cents)
        {
            if (cents == 0) return;
            BalanceCents += cents;
            Current.Income.TryGetValue(line, out long v);
            Current.Income[line] = v + cents;
            if (line.StartsWith("tax:", StringComparison.Ordinal) || line.StartsWith("fee:", StringComparison.Ordinal) || line.StartsWith("transfer:", StringComparison.Ordinal) ||
                line.StartsWith("tariff:", StringComparison.Ordinal) || line == "concession:rent")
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

        /// <summary>
        /// Whether a one-off cost can be paid now (the cheat always can). Under
        /// the state's recovery programme it must also fit the month's spending
        /// ceiling (<see cref="OversightSpendingCapCents"/>).
        /// </summary>
        public bool CanAfford(long cents) => UnlimitedMoney || (BalanceCents >= cents && WithinOversightCeiling(cents));

        public void NoteUncollected(long cents) => Current.Uncollected += cents;

        /// <summary>
        /// Adds or replaces a monthly cost; 0 removes it. The game's difficulty
        /// scales it (<see cref="GameSetup.UpkeepPercent"/>, #645): callers give
        /// the full cost, and the budget keeps and saves the scaled one.
        /// </summary>
        public void SetRecurring(string id, string name, long monthlyCents)
        {
            monthlyCents = Difficulty.Scale(monthlyCents, GameSetup.Current.UpkeepPercent);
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

        /// <summary>Whole currency units, in the language's number style, for messages.</summary>
        public static string Money(long cents) => DisplayUnits.Money(cents / 100.0);

        static string DeadlineText(long calendarMs)
        {
            Calendar.CalendarDate d = Calendar.GameCalendar.ToDate(calendarMs);
            return d.Year.ToString("0000", System.Globalization.CultureInfo.InvariantCulture) + "-" + d.Month.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }

        static string Percent(int bp) => DisplayUnits.Number(bp / 100.0, "0.##") + " %";

        // ---------- Loans ----------

        /// <summary>Yearly interest a bank would charge on a new loan that brings debt to <paramref name="debtAfter"/>.</summary>
        public int OfferedRateBp(long debtAfter)
        {
            DebtRule r = Rules.Debt;
            // The base rate plus what the credit rating costs (CreditRating.cs, issue #747).
            long premium = CreditRating.PremiumBp(RatingWithDebt(debtAfter).Grade, r.RiskPremiumBp);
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
            if (amountCents <= 0) return Translations.T("The amount must be above zero.");
            if (UnderOversight) return Translations.T("Under the state's recovery programme the municipality cannot borrow.");
            if (years < 1 || years > rule.MaxYears) return Translations.N(rule.MaxYears, "Loans run for 1 to {0} year.", "Loans run for 1 to {0} years.");
            long after = DebtCents + amountCents;
            if (after > DebtLimitCents)
                return Translations.T("The legal debt limit is {0}; debt would reach {1}.", Money(DebtLimitCents), Money(after));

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
            if (loan == null) return Translations.T("There is no loan {0}.", loanId);
            amountCents = Math.Min(amountCents <= 0 ? loan.OutstandingCents : amountCents, loan.OutstandingCents);
            if (!CanAfford(amountCents)) return Translations.T("There is not enough money.");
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
                    return Translations.T("{0}: an application is already open.", Translations.T(g.Name));
                if (population < g.MinPopulation)
                    return Translations.N(g.MinPopulation, "{1}: needs at least {0} resident.", "{1}: needs at least {0} residents.", Translations.T(g.Name));
                m_Grants.Add(new Grant { Id = m_NextGrantId++, Rule = g, Status = GrantStatus.Applied, AppliedMs = calendarMs });
                return null;
            }

            return Translations.T("There is no grant '{0}' in these rules.", grantId);
        }

        /// <summary>
        /// A grant decided elsewhere (the state's co-funding the mayor lobbied
        /// for, issue #325): approved at once and paid now, on the same terms as
        /// the rules' grants: clawed back unless the whole project is reported
        /// spent on <see cref="GrantRule.Requires"/> by the deadline.
        /// </summary>
        public Grant AwardGrant(GrantRule rule, long calendarMs)
        {
            var g = new Grant
            {
                Id = m_NextGrantId++, Rule = rule, Status = GrantStatus.Approved, AppliedMs = calendarMs, DecisionMs = calendarMs,
                DeadlineMs = calendarMs + rule.DeadlineMonths * 30L * EconomyMath.MsPerDay,
            };
            m_Grants.Add(g);
            Receive("grant:" + rule.Id, rule.AmountCents);
            Notify(1, Translations.Mark("{0} approved"), Translations.Mark("{1} received. Spend {2} on {3} by {4}, or it is paid back."),
                new object[] { rule.Name, Money(rule.AmountCents), Money(g.RequiredSpendCents), rule.Requires, DeadlineText(g.DeadlineMs) });
            return g;
        }

        /// <summary>
        /// A building system reports money spent on a finished project with a
        /// tag ("transit", "school"...). Counts towards grants that require it.
        /// </summary>
        public void ReportProject(string tag, long costCents) => ReportProject(costCents, tag);

        /// <summary>
        /// The same for a project with more than one tag (a bus depot is both
        /// "transport" and "transit"; see <see cref="ProjectTags"/>). The cost
        /// counts once, towards the first approved grant that requires any of them.
        /// </summary>
        public void ReportProject(long costCents, params string[] tags) => ReportProject(costCents, default(ProjectSite), tags);

        /// <summary>The same, saying what the project is and where, for its opening ceremony (issue #762).</summary>
        public void ReportProject(long costCents, ProjectSite site, params string[] tags)
        {
            if (tags == null || tags.Length == 0) return;
            ProjectReported?.Invoke(this, costCents, tags[0], site);
            foreach (Grant g in m_Grants)
            {
                if (g.Status != GrantStatus.Approved || Array.IndexOf(tags, g.Rule.Requires) < 0) continue;
                g.SpentCents += costCents;
                if (g.SpentCents >= g.RequiredSpendCents)
                {
                    g.Status = GrantStatus.Completed;
                    Notify(1, Translations.Mark("{0}: conditions met"), Translations.Mark("The grant is now ours to keep."), new object[] { g.Rule.Name });
                }

                return;
            }
        }

        /// <summary>
        /// Raised for every project reported: the budget that paid, the cost in
        /// cents, the first (broad) tag, and what and where it is when the
        /// builder says. Output only, for the city's chronicle (#672); nothing
        /// in the simulation may listen.
        /// </summary>
        public static event Action<MunicipalBudget, long, string, ProjectSite> ProjectReported;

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

            // Each department within its budget share, when the budget is shared out (BudgetDepartments.cs).
            PayRecurringCosts();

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
                        Notify(1, Translations.Mark("{0} approved"), Translations.Mark("{1} received. Spend {2} on {3} by {4}, or it is paid back."),
                            new object[] { g.Rule.Name, Money(g.Rule.AmountCents), Money(g.RequiredSpendCents), g.Rule.Requires, DeadlineText(g.DeadlineMs) });
                    }
                    else
                    {
                        g.Status = GrantStatus.Rejected;
                        Notify(2, Translations.Mark("{0} refused"), Translations.Mark("The application was not successful this time."), new object[] { g.Rule.Name });
                    }
                }
                else if (g.Status == GrantStatus.Approved && calendarMs >= g.DeadlineMs)
                {
                    g.Status = GrantStatus.ClawedBack;
                    Pay("clawback:" + g.Rule.Id, g.Rule.AmountCents);
                    Notify(3, Translations.Mark("{0} clawed back"), Translations.Mark("The conditions were not met by the deadline; the grant has been paid back."), new object[] { g.Rule.Name });
                }
            }

            Current.ClosingBalance = BalanceCents;
            m_History.Add(Current);
            NoteClosedRates(); // what this month's taxes and fees were charged at (BudgetForecast.cs)
            if (m_History.Count > HistoryMonths) m_History.RemoveAt(0);

            bool wasOver = OverDebtLimit;
            DebtLimitCents = ComputeDebtLimit();
            if (OverDebtLimit && !wasOver)
            {
                WarnOfBankruptcy(3, Translations.Mark("Over the legal debt limit"), Translations.Mark("Debt of {0} is above the limit of {1}. No new loans until it is back under; bankruptcy can follow."),
                    new object[] { Money(DebtCents), Money(DebtLimitCents) });
            }

            if (Overdrawn)
            {
                // Told every month, but a warning only in the first (the months are counted just below).
                Action<int, string, string, object[]> tell = OverdrawnMonths == 0 ? WarnOfBankruptcy : Notify;
                tell(2, Translations.Mark("The municipality is overdrawn"), Translations.Mark("The bank charges overdraft interest every month. Raise revenue, cut costs or take a loan."), Array.Empty<object>());
            }

            // Insolvency and the state's recovery programme (issue #306, Bankruptcy.cs).
            StepStanding();

            StartMonth(calendarMs);
        }
    }

    /// <summary>What a reported project is and where; the default says neither.</summary>
    public readonly struct ProjectSite
    {
        /// <summary>English, translated when shown ("Primary school").</summary>
        public readonly string Name;

        readonly float m_X, m_Z;
        readonly bool m_Placed;

        public ProjectSite(string name, float x, float z)
        {
            Name = name;
            m_X = x;
            m_Z = z;
            m_Placed = true;
        }

        /// <summary>World metres; NaN when nowhere in particular.</summary>
        public float X => m_Placed ? m_X : float.NaN;

        public float Z => m_Placed ? m_Z : float.NaN;
    }

    /// <summary>
    /// The tags a finished project reports to<see cref="MunicipalBudget.ReportProject(long, string[])"/>,
    /// which a grant's <c>requires</c> names: the broad one for what kind of
    /// building it is ("roads", "transport", "utilities") and, where it fits,
    /// what it is for ("transit", "water", "school"). <see cref="All"/> lists
    /// every tag something reports, so content's grants can be checked
    /// against it (issue #577).
    /// </summary>
    public static class ProjectTags
    {
        public const string Roads = "roads";
        public const string Transport = "transport";
        public const string Utilities = "utilities";
        public const string Transit = "transit";
        public const string Water = "water";

        /// <summary>A building taken into the municipality's social housing stock (issue #267).</summary>
        public const string SocialHousing = "social_housing";

        /// <summary>Any service building (the budget department; issue #300).</summary>
        public const string Services = Departments.Services;

        /// <summary>A school: an <c>education.*</c> service but day care and higher education (as promises count it, issue #577).</summary>
        public const string School = Politics.PromiseTags.School;

        /// <summary>The fixed tags (a service building also reports its category id, such as "education.primary").</summary>
        public static readonly IReadOnlyList<string> All = new[] { Roads, Transport, Utilities, Transit, Water, SocialHousing, Services, School };

        /// <summary>A service building: services, its category id, and "school" for a school.</summary>
        public static string[] ForService(string categoryId)
        {
            var tags = new List<string> { Services };
            if (!string.IsNullOrEmpty(categoryId)) tags.Add(categoryId);
            if (Politics.PromiseTags.ForService(categoryId) == School) tags.Add(School);
            return tags.ToArray();
        }

        /// <summary>Buying and refitting a building for social housing.</summary>
        public static string[] ForSocialHousing() => new[] { SocialHousing };

        /// <summary>A road, or tram or railway track (<paramref name="track"/>), which is also transit.</summary>
        public static string[] ForRoad(bool track) => track ? new[] { Roads, Transit } : new[] { Roads };

        /// <summary>A car park is only transport; depots, stops and stations are transit too.</summary>
        public static string[] ForTransport(TransportFacilityKind kind)
        {
            switch (kind)
            {
                case TransportFacilityKind.SurfaceParking:
                case TransportFacilityKind.ParkingGarage:
                case TransportFacilityKind.UndergroundParking:
                    return new[] { Transport };
                default:
                    return new[] { Transport, Transit };
            }
        }

        /// <summary>Water supply, sewerage and drainage are water too; power, gas, telecom and heating only utilities.</summary>
        public static string[] ForUtility(UtilityLayer layer)
        {
            switch (layer)
            {
                case UtilityLayer.WaterSources:
                case UtilityLayer.WaterBulk:
                case UtilityLayer.WaterDistribution:
                case UtilityLayer.SewageCollection:
                case UtilityLayer.SewageTreatment:
                case UtilityLayer.StormDrainage:
                    return new[] { Utilities, Water };
                default:
                    return new[] { Utilities };
            }
        }
    }
}
