using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Cameras;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI.Economy
{
    /// <summary>
    /// The budget and economy panels, opened from two toolbar buttons. Visual
    /// first: pictograms and numbers, names in tooltips. They read the running
    /// <see cref="EconomyWorld"/> and act only through commands.
    /// </summary>
    public sealed partial class EconomyPanels : MonoBehaviour
    {
        enum Page
        {
            None,
            Budget,
            Economy,
        }

        VisualElement m_Root;
        VisualElement m_Panel;
        VisualElement m_Body;
        ScrollView m_Scroll;
        Page m_Page;
        IVisualElementScheduledItem m_Refresh;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<EconomyPanels>() != null)
            {
                return;
            }

            new GameObject("Economy panels").AddComponent<EconomyPanels>();
        }

        void Start()
        {
            m_Root = Ui.CreateDocument(gameObject, 1);
            m_Panel = Ui.Box("os-panel", "os-econ-panel", "os-col", "os-hidden");
            m_Root.Add(m_Panel);
            Tooltips.Enable(m_Root);
            Register();
            HudRegistry.Changed += RegisterIfCleared;
            Translations.Changed += Rebuild;
            m_Refresh = m_Root.schedule.Execute(Refresh).Every(1000);
        }

        void OnDestroy()
        {
            HudRegistry.Changed -= RegisterIfCleared;
            Translations.Changed -= Rebuild;
        }

        // The HUD clears its registry when a city ends; put the buttons back for the next one.
        void RegisterIfCleared()
        {
            if (HudRegistry.Tools.All(t => t.Id != "economy.budget")) Register();
        }

        void Register()
        {
            HudRegistry.Register(new HudTool
            {
                Id = "economy.budget", Group = "City", Order = 90, Name = "Budget", Icon = IconKind.Finance,
                IsActive = () => m_Page == Page.Budget, Toggle = () => Show(m_Page == Page.Budget ? Page.None : Page.Budget),
            });
            HudRegistry.Register(new HudTool
            {
                Id = "economy.economy", Group = "City", Order = 90, Name = "Economy", Icon = IconKind.Economy,
                IsActive = () => m_Page == Page.Economy, Toggle = () => Show(m_Page == Page.Economy ? Page.None : Page.Economy),
            });
        }

        void Show(Page page)
        {
            m_Page = page;
            m_Panel.SetShown(page != Page.None);
            Rebuild();
        }

        // A page shown afresh or another language: built anew.
        void Rebuild() => Build(force: true);

        // Every second: the figures change, the rows mostly do not (issue #559).
        void Refresh() => Build(force: false);

        /// <summary>
        /// Builds the page, detached, then either updates the rows on screen in
        /// place from it (<see cref="UiPatch"/>: no relayout, no flicker, the
        /// reader's place kept) or, when rows came or went, swaps it in.
        /// </summary>
        void Build(bool force)
        {
            if (m_Panel == null || m_Page == Page.None) return;
            var fresh = new VisualElement();
            ScrollView scroll;
            // A neighbour's player sees their own municipality's budget (issue #442); the governed municipality's for everyone else.
            using (Core.Politics.GovernanceSession.EnterMunicipality(Core.Politics.GovernanceSession.LocalMunicipality))
            {
                scroll = BuildPage(fresh);
            }
            if (!force && UiPatch.PatchChildren(m_Panel, fresh))
            {
                return;
            }

            // Rows came or went: keep the reader's place.
            Vector2 offset = m_Scroll?.scrollOffset ?? Vector2.zero;
            m_Panel.Clear();
            while (fresh.childCount > 0) m_Panel.Add(fresh[0]);
            m_Scroll = scroll;
            scroll.schedule.Execute(() => scroll.scrollOffset = offset);
        }

        ScrollView BuildPage(VisualElement page)
        {
            EconomyWorld world = EconomySession.Current;

            var header = Ui.Box("os-row", "os-econ-header");
            header.Add(new Icon(m_Page == Page.Budget ? IconKind.Finance : IconKind.Economy));
            header.Add(Ui.Box("os-grow"));
            header.Add(Ui.IconButton(IconKind.Close, "Close", () => Show(Page.None)));
            page.Add(header);

            // Co-op roles (issue #375): another role's panel says whose it is.
            string roleNote = Core.Politics.CoopRoles.PanelNote(Core.Politics.GovernanceSession.Local, Core.Politics.GovernanceSession.LocalPlayer,
                m_Page == Page.Budget ? "economy.budget" : "economy.economy");
            if (roleNote != null) page.Add(Ui.Raw(roleNote, "os-dim", "os-wrap"));

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("os-grow");
            m_Body = scroll.contentContainer;
            page.Add(scroll);

            if (world == null)
            {
                m_Body.Add(Ui.Text("The economy starts with the first tick of a game.", "os-dim"));
                return scroll;
            }

            if (m_Page == Page.Budget) BuildBudget(world);
            else BuildEconomy(world);
            return scroll;
        }

        // ---------- Pieces ----------

        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        static string Money(long cents) => DisplayUnits.Money(cents / 100.0);

        // In the player's language (issue #549): DisplayUnits formats with the game's culture.
        static string Percent(int bp) => Translations.T("{0} %", DisplayUnits.Number(bp / 100.0, bp % 100 == 0 ? "0" : bp % 10 == 0 ? "0.0" : "0.00"));

        static VisualElement Stat(IconKind icon, string value, [Localised] string tooltip, string valueClass = null)
        {
            var stat = Ui.Box("os-stat", "os-econ-stat");
            stat.Add(new Icon(icon));
            Label label = Ui.Raw(value, "os-stat-value");
            if (valueClass != null) label.AddToClassList(valueClass);
            stat.Add(label);
            Ui.LocaliseTooltip(stat, tooltip);
            return stat;
        }

        static VisualElement Section(IconKind icon, [Localised] string tooltip)
        {
            var row = Ui.Box("os-row", "os-econ-section");
            row.Add(new Icon(icon));
            Ui.LocaliseTooltip(row, tooltip);
            return row;
        }

        static VisualElement Line(VisualElement icon, string tooltip, params VisualElement[] cells)
        {
            var row = Ui.Box("os-row", "os-econ-line");
            row.Add(icon);
            foreach (VisualElement c in cells) row.Add(c);
            if (tooltip != null) row.tooltip = tooltip;
            return row;
        }

        static Label Cell(string text, params string[] classes)
        {
            Label l = Ui.Raw(text, "os-econ-cell");
            foreach (string c in classes) l.AddToClassList(c);
            return l;
        }

        static Button Small(IconKind icon, [Localised] string tooltip, Action clicked) => Ui.IconButton(icon, tooltip, clicked, "os-econ-small");

        static IconKind LineIcon(string line)
        {
            string kind = line.Split(':')[0];
            return kind switch
            {
                "tax" => IconKind.Tax,
                "fee" => IconKind.Money,
                "tariff" => IconKind.Utilities,
                "concession" => IconKind.Handshake,
                "transfer" => IconKind.Politics,
                "grant" => IconKind.Grant,
                "cofunding" => IconKind.Handshake,
                "clawback" => IconKind.Critical,
                "loan" or "interest" or "principal" => IconKind.Loan,
                "upkeep" or "backlog" or "repairs" => IconKind.Building,
                "construction" => IconKind.Mountain,
                "incentive" => IconKind.Shop,
                "overdraft" => IconKind.Warning,
                "flood" => IconKind.Rain,
                "disposal" => IconKind.Bulldoze,
                "events" => IconKind.Trophy,
                _ => IconKind.Money,
            };
        }

        string LineName(EconomyWorld world, string line)
        {
            string[] parts = line.Split(new[] { ':' }, 2);
            string id = parts.Length > 1 ? parts[1] : string.Empty;
            IFiscalRules rules = world.Budget.Rules;
            switch (parts[0])
            {
                case "tax": return Translations.T(rules.Taxes.FirstOrDefault(t => t.Id == id).Name ?? id);
                case "fee":
                    if (line == Core.Zoning.BuildingPermitRules.FeeLine) return Translations.T("Building permit fees");
                    return Translations.T(rules.Fees.FirstOrDefault(f => f.Id == id).Name ?? id);
                case "tariff": return TariffName(id);
                case "concession": return id == "rent" ? Translations.T("Utility concessions: rent") : id == "penalties" ? Translations.T("Utility concessions: penalties")
                    : id == "compensation" ? Translations.T("Utility concessions bought out") : line;
                case "transfer": return Translations.T(rules.Transfers.FirstOrDefault(t => t.Id == id).Name ?? id);
                // The state's co-funding the mayor lobbied for (issue #325) is a grant the rules do not list.
                case "grant": return Translations.T(rules.Grants.FirstOrDefault(g => g.Id == id).Name ?? world.Budget.Grants.FirstOrDefault(g => g.Rule.Id == id)?.Rule.Name ?? id);
                case "clawback": return Translations.T("Grant clawed back: {0}", Translations.T(rules.Grants.FirstOrDefault(g => g.Id == id).Name
                    ?? world.Budget.Grants.FirstOrDefault(g => g.Rule.Id == id)?.Rule.Name ?? id));
                case "cofunding": return Translations.T("Our share of state works");
                case "loan": return Translations.T("Loan {0} received", id);
                case "interest": return Translations.T("Interest on loan {0}", id);
                case "principal": return Translations.T("Repayment of loan {0}", id);
                case "upkeep": return Translations.T(world.Budget.RecurringCosts.FirstOrDefault(c => c.Id == id)?.Name ?? id);
                case "construction": return Translations.T("Construction and terraforming");
                case "disposal": return DisposalName(id);
                case "sales": return id == "recycling" ? Translations.T("Recycled materials sold") : id == "composting" ? Translations.T("Compost sold") : line;
                case "incentive": return Translations.T("Rent paid for new firms (incentive)");
                case "subsidy": return id == "rooftop_solar" ? Translations.T("Rooftop solar subsidies") : line;
                case "overdraft": return Translations.T("Overdraft interest");
                case "repairs": return id == "bridges" ? Translations.T("Bridge inspections and repairs") : Translations.T("Road resurfacing");
                case "flood": return id == "roads" ? Translations.T("Flood repairs: streets") : Translations.T("Flood repairs: public buildings");
                case "events": return Translations.T("Sports events: tickets and running costs");
                case "attractions": return Translations.T("Attractions: tickets bought by hotel guests");
                case "assets": return id == "rents" ? Translations.T("Rents of the shops and restaurants in the city's landmarks") : line;
                case "trade": return Translations.T("Electricity and water sold to neighbours");
                case "fines": return id == "river_flow" ? Translations.T("Fines: the river below a dam kept under its minimum flow") : line;
                case "backlog": return Translations.T("Maintenance put off, now done: {0}", Translations.T(Departments.All.FirstOrDefault(d => d.Id == id)?.Name ?? id));
                default: return line;
            }
        }

        /// <summary>A budget line of waste disposal (issues #283 and #284).</summary>
        static string DisposalName(string id) => id switch
        {
            "export" => Translations.T("Waste trucked out of the city"),
            "haul" => Translations.T("Waste hauled to the facilities"),
            "landfill" => Translations.T("Landfill tax"),
            "incinerator" => Translations.T("Incineration tax"),
            _ => Translations.T("Waste disposal"),
        };

        /// <summary>A budget line of utility bills the city collects (<see cref="Core.Utilities.UtilityTariffs"/>).</summary>
        static string TariffName(string id) => id switch
        {
            "electricity" => Translations.T("Electricity bills"),
            "water" => Translations.T("Water bills"),
            "sewage" => Translations.T("Sewage bills"),
            "gas" => Translations.T("Gas bills"),
            "heating" => Translations.T("District heating bills"),
            _ => id,
        };

        /// <summary>Insolvency and the state's recovery programme (issue #306): the player may accept bankruptcy here.</summary>
        void BuildStanding(MunicipalBudget b)
        {
            if (b.Insolvent)
            {
                string tip = Translations.T("Insolvent: overdrawn {0} months running, over the debt limit {1} months running.", b.OverdrawnMonths, b.OverLimitMonths)
                    + "\n" + Translations.T("Accepting bankruptcy hands the finances to the state: debts rolled into one long loan, taxes at their maximum, no new loans, a monthly ceiling on one-off spending. A scenario is lost and goes on as a sandbox.");
                Button accept = Small(IconKind.Critical, "Accept bankruptcy", () => CommandQueue.Enqueue(new DeclareBankruptcyCommand()));
                m_Body.Add(Line(new Icon(IconKind.Critical), tip, Cell(Translations.T("Insolvent"), "os-econ-strong", "os-econ-bad"), Ui.Box("os-grow"), accept));
            }
            else if (b.UnderOversight)
            {
                string tip = Translations.T("Bankrupt: the state runs the finances. One-off spending this month {0} of {1} allowed.", Money(b.OneOffSpentThisMonthCents), Money(b.OversightSpendingCapCents))
                    + "\n" + Translations.T("The programme ends after {0} months once the balance is positive and the debt within the limit for {1} months running ({2} so far).",
                        MunicipalBudget.MinOversightMonths, MunicipalBudget.RecoveryMonthsNeeded, b.RecoveryMonths);
                m_Body.Add(Line(new Icon(IconKind.Politics), tip, Cell(Translations.T("Under the state's recovery programme"), "os-econ-strong", "os-econ-bad")));
            }
        }

        // ---------- Budget ----------

        void BuildBudget(EconomyWorld world)
        {
            MunicipalBudget b = world.Budget;
            BudgetMonth last = b.History.Count > 0 ? b.History[b.History.Count - 1] : null;
            BudgetMonth month = last ?? b.Current;

            var top = Ui.Box("os-row", "os-wrap");
            top.Add(Stat(IconKind.Money, b.UnlimitedMoney ? "∞" : Money(b.BalanceCents), "Balance", b.Overdrawn ? "os-econ-bad" : null));
            top.Add(Stat(IconKind.Income, Money(month.TotalIncome), last == null ? "Income this month so far" : "Income last month"));
            top.Add(Stat(IconKind.Expense, Money(month.TotalExpenses), last == null ? "Spending this month so far" : "Spending last month"));
            top.Add(Stat(IconKind.Loan, Money(b.DebtCents) + " / " + Money(b.DebtLimitCents), "Debt and the legal limit", b.OverDebtLimit ? "os-econ-bad" : null));
            top.Add(CreditStat(b));
            m_Body.Add(top);
            BuildStanding(b);
            BudgetForecast forecast = ForecastOf(world);
            BuildRunsOut(world, forecast);

            // Taxes and fees, each with - and + inside the ruleset's range.
            m_Body.Add(Section(IconKind.Tax, "Taxes"));
            foreach (TaxRate t in b.Rules.Taxes)
            {
                TaxRate tax = t;
                int rate = b.TaxRateBp(t.Id);
                int step = Math.Max(1, (t.MaxRateBp - t.MinRateBp) / 20);
                if (step > 10) step = step / 10 * 10;
                month.Income.TryGetValue("tax:" + t.Id, out long raised);
                bool asState = t.SetByState && MunicipalBudget.GodMode && Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateTaxes);
                if (asState)
                {
                    // God mode: the state's rate is the player's, a point at a time (state.taxes, issue #329).
                    step = Math.Min(step, 100);
                    m_Body.Add(Line(new Icon(IconKind.Politics),
                        Translations.T("{0}: set by the state; {1} of it reaches the municipality", Translations.T(t.Name), Percent(t.MunicipalShareBp)),
                        Small(IconKind.Minus, "Lower", () => CommandQueue.Enqueue(new SetTaxRateCommand(tax.Id, Math.Max(tax.MinRateBp, rate - step), tax.MinRateBp, tax.MaxRateBp))),
                        Cell(Percent(rate), "os-econ-strong"),
                        Small(IconKind.Plus, "Raise", () => CommandQueue.Enqueue(new SetTaxRateCommand(tax.Id, Math.Min(tax.MaxRateBp, rate + step), tax.MinRateBp, tax.MaxRateBp))),
                        Cell(Money(raised), "os-econ-right", "os-dim")));
                    continue;
                }

                if (t.SetByState)
                {
                    // State taxes: shown with what reaches the municipality, not changeable.
                    m_Body.Add(Line(new Icon(IconKind.Politics),
                        Translations.T("{0}: set by the state; {1} of it reaches the municipality", Translations.T(t.Name), Percent(t.MunicipalShareBp)),
                        Ui.Box("os-econ-small-space"), Cell(Percent(rate), "os-dim"), Ui.Box("os-econ-small-space"),
                        Cell(Money(raised), "os-econ-right", "os-dim")));
                    continue;
                }

                m_Body.Add(Line(new Icon(IconKind.Tax),
                    Translations.T("{0}: {1} to {2} allowed", Translations.T(t.Name), Percent(t.MinRateBp), Percent(t.MaxRateBp)),
                    Small(IconKind.Minus, "Lower", () => CommandQueue.Enqueue(new SetTaxRateCommand(tax.Id, Math.Max(tax.MinRateBp, rate - step), tax.MinRateBp, tax.MaxRateBp))),
                    Cell(Percent(rate), "os-econ-strong"),
                    Small(IconKind.Plus, "Raise", () => CommandQueue.Enqueue(new SetTaxRateCommand(tax.Id, Math.Min(tax.MaxRateBp, rate + step), tax.MinRateBp, tax.MaxRateBp))),
                    Cell(Money(raised), "os-econ-right", "os-dim")));
            }

            foreach (FeeRule f in b.Rules.Fees)
            {
                FeeRule fee = f;
                long amount = b.FeeCents(f.Id);
                long step = Math.Max(1_00, (f.MaxCents - f.MinCents) / 20 / 100 * 100);
                month.Income.TryGetValue("fee:" + f.Id, out long raised);
                m_Body.Add(Line(new Icon(IconKind.Money),
                    Translations.T("{0}, per household a month", Translations.T(f.Name)),
                    Small(IconKind.Minus, "Lower", () => CommandQueue.Enqueue(new SetFeeCommand(fee.Id, Math.Max(fee.MinCents, amount - step)))),
                    Cell(Money(amount), "os-econ-strong"),
                    Small(IconKind.Plus, "Raise", () => CommandQueue.Enqueue(new SetFeeCommand(fee.Id, Math.Min(fee.MaxCents, amount + step)))),
                    Cell(Money(raised), "os-econ-right", "os-dim")));
            }

            BuildDepartments(b);

            // Where the money came from and went.
            m_Body.Add(Section(IconKind.Income, last == null ? "Income this month so far" : "Income last month"));
            foreach (KeyValuePair<string, long> kv in month.Income.OrderByDescending(kv => kv.Value).Take(10))
            {
                m_Body.Add(Line(new Icon(LineIcon(kv.Key)), LineName(world, kv.Key), Cell(Money(kv.Value), "os-econ-right")));
            }

            m_Body.Add(Section(IconKind.Expense, last == null ? "Spending this month so far" : "Spending last month"));
            foreach (KeyValuePair<string, long> kv in month.Expenses.OrderByDescending(kv => kv.Value).Take(10))
            {
                m_Body.Add(Line(new Icon(LineIcon(kv.Key)), LineName(world, kv.Key), Cell(Money(kv.Value), "os-econ-right")));
            }

            if (month.Uncollected > 0)
            {
                m_Body.Add(Line(new Icon(IconKind.Warning), Translations.T("Taxes and fees households could not pay"), Cell(Money(month.Uncollected), "os-econ-right", "os-econ-bad")));
            }

            // Loans: the ones running, and new ones at the rate a bank offers now.
            m_Body.Add(Section(IconKind.Loan, "Loans"));
            foreach (Loan l in b.Loans)
            {
                Loan loan = l;
                VisualElement loanRow = Line(new Icon(IconKind.Loan),
                    Translations.T("Loan {0}: {1} a month", l.Id, Money(l.MonthlyPaymentCents)) + "\n"
                        + Translations.N(l.MonthsLeft, "{0} month left", "{0} months left"),
                    Cell(Money(l.OutstandingCents), "os-econ-strong"), Cell(Percent(l.RateBp), "os-dim"),
                    Small(IconKind.Close, "Repay in full", () => CommandQueue.Enqueue(new RepayLoanCommand(loan.Id))));
                loanRow.name = "loan-" + l.Id; // another loan in the same place is another row
                m_Body.Add(loanRow);
            }

            var offers = Ui.Box("os-row", "os-wrap");
            foreach (long amount in new[] { 1_000_000_00L, 5_000_000_00L, 20_000_000_00L })
            {
                long a = amount;
                int rate = b.OfferedRateBp(b.DebtCents + a);
                // A ruleset may let loans run for fewer than 20 years (bank.max_years, issue #549).
                int years = Math.Max(1, Math.Min(20, b.Rules.Debt.MaxYears));
                Button take = Ui.Button(string.Empty, () => CommandQueue.Enqueue(new TakeLoanCommand(a, years)), "os-econ-offer");
                take.Add(new Icon(IconKind.Plus));
                take.Add(Ui.Raw(Money(a)));
                take.SetEnabled(b.DebtCents + a <= b.DebtLimitCents && !b.UnderOversight);
                take.tooltip = Translations.N(years, "Borrow {1} over {0} year at {2} a year", "Borrow {1} over {0} years at {2} a year", Money(a), Percent(rate))
                    + "\n" + Translations.T("Credit rating with this loan: {0}", CreditRating.Letters(b.RatingWithDebt(b.DebtCents + a).Grade));
                offers.Add(take);
            }

            m_Body.Add(offers);

            // Grants the rules offer, and how each application stands.
            if (b.Rules.Grants.Count > 0)
            {
                m_Body.Add(Section(IconKind.Grant, "Grants"));
                foreach (GrantRule g in b.Rules.Grants)
                {
                    GrantRule rule = g;
                    Grant latest = b.Grants.LastOrDefault(x => x.Rule.Id == g.Id);
                    string state = latest == null ? null : latest.Status switch
                    {
                        GrantStatus.Applied => Translations.T("Applied, waiting for a decision"),
                        GrantStatus.Approved => Translations.T("Approved: {0} of {1} spent", Money(latest.SpentCents), Money(latest.RequiredSpendCents)),
                        GrantStatus.Rejected => Translations.T("Refused"),
                        GrantStatus.Completed => Translations.T("Conditions met"),
                        _ => Translations.T("Clawed back"),
                    };
                    string tip = Translations.T("{0}: {1}, the municipality pays {2} of the project, spent on {3}", Translations.T(g.Name), Money(g.AmountCents), Percent(g.CoFundingBp), Translations.T(g.Requires))
                        + "\n" + Translations.N(g.DeadlineMonths, "Deadline: {0} month after approval", "Deadline: {0} months after approval");
                    if (state != null) tip += "\n" + state;
                    bool open = latest != null && (latest.Status == GrantStatus.Applied || latest.Status == GrantStatus.Approved);
                    Button apply = Small(IconKind.Plus, "Apply", () => CommandQueue.Enqueue(new ApplyForGrantCommand(rule.Id)));
                    apply.SetEnabled(!open);
                    IconKind mark = latest == null ? IconKind.Grant : latest.Status switch
                    {
                        GrantStatus.Approved or GrantStatus.Completed => IconKind.Grant,
                        GrantStatus.Applied => IconKind.Calendar,
                        _ => IconKind.Warning,
                    };
                    m_Body.Add(Line(new Icon(mark), tip, Cell(Money(g.AmountCents), "os-econ-strong"), Ui.Box("os-grow"), apply));
                }
            }

            BuildForecast(forecast);
        }

        /// <summary>The credit rating (issue #747), with what moves it and what a small new loan would cost.</summary>
        static VisualElement CreditStat(MunicipalBudget b)
        {
            CreditAssessment a = b.Rating;
            var stat = Ui.Box("os-stat", "os-econ-stat");
            stat.Add(new Icon(IconKind.Loan));
            Label label = Ui.Raw(CreditRating.Letters(a.Grade), "os-stat-value");
            if (a.Grade >= CreditGrade.Bb) label.AddToClassList("os-econ-bad");
            stat.Add(label);

            var lines = new List<string>
            {
                Translations.T("Credit rating, from AAA (best) to CCC. It sets the rate on new loans: {0} a year just now. Loans already running keep theirs.", Percent(b.OfferedRateBp(b.DebtCents))),
                Translations.T("Debt: {0} of the legal limit", DisplayUnits.Permille(a.DebtSharePermille)),
            };
            if (a.BalancePoints > 0) lines.Add(Translations.T("The overdraft lowers it."));
            else if (a.BalancePoints < 0) lines.Add(Translations.N(CreditRating.ReserveMonths, "A reserve of over {0} month of revenue helps it.", "A reserve of over {0} months of revenue helps it."));
            if (a.DeficitPoints > 0) lines.Add(Translations.T("Running spending above running revenue over the last year lowers it."));
            if (a.HeldDown) lines.Add(b.UnderOversight ? Translations.T("The state's recovery programme holds it at the bottom.") : Translations.T("Insolvency holds it down."));
            stat.tooltip = string.Join("\n", lines);
            return stat;
        }

        const int ShareStepBp = 500;

        static readonly IconKind[] DepartmentIcons = { IconKind.Road, IconKind.Transport, IconKind.Utilities, IconKind.Building };

        /// <summary>Budget shares per department (finance.budget): each share with − and +, and last month's spending against it.</summary>
        void BuildDepartments(MunicipalBudget b)
        {
            m_Body.Add(Section(IconKind.Finance, "Departments: their share of the budget, and what they spent last month"));
            IReadOnlyList<int> shares = b.Shares;
            long operating = b.OperatingBudgetCents;
            for (int d = 0; d < Departments.Count; d++)
            {
                Department dep = Departments.All[d];
                DepartmentSpending s = b.Spending[d];
                int index = d;
                IconKind icon = d < DepartmentIcons.Length ? DepartmentIcons[d] : IconKind.Building;
                long need = b.MonthlyNeedCents(dep.Id);
                string rule = dep.Rule switch
                {
                    OverrunRule.DeferMaintenance => Translations.T("Over its share, it puts maintenance off and catches up when there is room."),
                    OverrunRule.CutService => Translations.T("Over its share, it cuts its service."),
                    _ => Translations.T("Over its share, it spends anyway, with a warning."),
                };
                string tip = Translations.T(dep.Name) + "\n" + rule + "\n" + Translations.T("Its costs: {0} a month", Money(need));
                if (s.BacklogCents > 0) tip += "\n" + Translations.T("Maintenance put off: {0}", Money(s.BacklogCents));
                if (s.ServiceLevelBp < 10_000) tip += "\n" + Translations.T("Paid for {0} of its costs last month", Percent(s.ServiceLevelBp));

                if (shares == null)
                {
                    m_Body.Add(Line(new Icon(icon), tip, Ui.Box("os-econ-small-space"), Cell("–", "os-dim"), Ui.Box("os-econ-small-space"),
                        Cell(Money(need), "os-econ-right", "os-dim")));
                    continue;
                }

                long allocation = b.AllocationCents(dep.Id);
                tip += "\n" + Translations.T("Its share: {0} of {1} a month", Money(allocation), Money(operating));
                m_Body.Add(Line(new Icon(icon), tip,
                    Small(IconKind.Minus, "Smaller share", () => CommandQueue.Enqueue(new SetBudgetSharesCommand(Shifted(shares, index, -ShareStepBp)))),
                    Cell(Percent(shares[d]), "os-econ-strong"),
                    Small(IconKind.Plus, "Bigger share", () => CommandQueue.Enqueue(new SetBudgetSharesCommand(Shifted(shares, index, ShareStepBp)))),
                    Cell(Money(s.SpentCents) + " / " + Money(allocation), "os-econ-right", s.Over ? "os-econ-bad" : "os-dim")));
            }

            var actions = Ui.Box("os-row", "os-wrap");
            if (shares == null)
            {
                actions.Add(Small(IconKind.Plus, "Share out the budget between departments, starting from what each needs now",
                    () => CommandQueue.Enqueue(new SetBudgetSharesCommand(b.SuggestedShares()))));
            }
            else
            {
                int unshared = 10_000 - shares.Sum();
                if (unshared > 0) actions.Add(Cell(Translations.T("Not shared out: {0}", Percent(unshared)), "os-dim"));
                actions.Add(Small(IconKind.Close, "Stop sharing out the budget: every department spends what it needs",
                    () => CommandQueue.Enqueue(new SetBudgetSharesCommand(null))));
            }

            m_Body.Add(actions);
        }

        /// <summary>The shares with one changed by <paramref name="deltaBp"/>, kept within 0 and what the others leave.</summary>
        static int[] Shifted(IReadOnlyList<int> shares, int index, int deltaBp)
        {
            int[] next = shares.ToArray();
            int others = next.Sum() - next[index];
            next[index] = Math.Max(0, Math.Min(10_000 - others, next[index] + deltaBp));
            return next;
        }

        // ---------- Economy ----------

        void BuildEconomy(EconomyWorld world)
        {
            List<Firm> firms = world.ActiveFirms.ToList();
            int seekers = world.Labour.Sum(l => l.Seekers);
            var top = Ui.Box("os-row", "os-wrap");
            top.Add(Stat(IconKind.Building, firms.Count.ToString("#,0", Inv), "Firms"));
            top.Add(Stat(IconKind.Jobs, firms.Sum(f => f.Workers).ToString("#,0", Inv), "Jobs filled"));
            top.Add(Stat(IconKind.Residents, seekers.ToString("#,0", Inv), "People looking for work"));
            top.Add(Stat(IconKind.Transport, world.Labour.Sum(l => l.InCommuters).ToString("#,0", Inv), "Workers commuting in from outside"));
            top.Add(Stat(IconKind.Freight, world.ShipmentsInTransit.ToString("#,0", Inv), "Shipments on the way"));
            m_Body.Add(top);

            // Wages by skill level: four steps, from no qualification to expert.
            m_Body.Add(Section(IconKind.Jobs, "Wages and jobs by skill level"));
            string[] levels = { Translations.Mark("No qualification"), Translations.Mark("Vocational"), Translations.Mark("Degree"), Translations.Mark("Expert") };
            for (int s = 0; s < world.Labour.Length; s++)
            {
                SkillMarket m = world.Labour[s];
                var level = Ui.Box("os-row", "os-econ-level");
                for (int i = 0; i <= s; i++) level.Add(Ui.Box("os-econ-pip"));
                m_Body.Add(Line(level,
                    Translations.T("{0}\nWorking: {1}\nCommuting in: {2}\nJobs open: {3}\nLooking for work: {4}", Translations.T(levels[s]), m.Employed, m.InCommuters, m.Vacancies, m.Seekers),
                    Cell(Money(m.WageCents), "os-econ-strong"),
                    Cell("+" + m.Vacancies.ToString("#,0", Inv), "os-econ-good"),
                    Cell("−" + m.Seekers.ToString("#,0", Inv), "os-econ-bad")));
            }

            // Goods: local price, made and used, imports and exports last month.
            m_Body.Add(Section(IconKind.Freight, "Goods last month: price, made, used, imported, exported"));
            IReadOnlyList<GoodStats> stats = world.GoodsLastMonth.Any(g => g.ProducedMu + g.ConsumedMu > 0) ? world.GoodsLastMonth : world.GoodsThisMonth;
            foreach (GoodDef g in world.Catalog.Goods)
            {
                GoodStats st = stats[g.Index];
                if (st.ProducedMu + st.ConsumedMu + st.ImportedMu + st.ExportedMu == 0) continue;
                string unit = g.Unit;
                string Q(long mu) => DisplayUnits.Money(mu / 1000.0);
                m_Body.Add(Line(new Icon(g.Icon),
                    Translations.T("{0} ({1})", Translations.T(g.Name), unit),
                    Cell(st.AveragePriceCents > 0 ? Money(st.AveragePriceCents) : "–", "os-econ-strong"),
                    Cell(Q(st.ProducedMu)), Cell(Q(st.ConsumedMu), "os-dim"),
                    Cell("↓" + Q(st.ImportedMu), "os-econ-bad"), Cell("↑" + Q(st.ExportedMu), "os-econ-good")));
            }

            // Industries: firms, workers and last month's profit.
            m_Body.Add(Section(IconKind.Building, "Industries: firms, workers, profit last month"));
            foreach (IGrouping<IndustryDef, Firm> group in firms.GroupBy(f => f.Industry).OrderByDescending(g => g.Sum(f => f.Workers)))
            {
                IndustryDef i = group.Key;
                string icon = world.Catalog.Goods[i.Offers().First()].Icon;
                long profit = group.Sum(f => f.LastMonth.Profit);
                m_Body.Add(Line(new Icon(icon), Translations.T(i.Name),
                    Cell(group.Count().ToString("#,0", Inv), "os-econ-strong"),
                    Cell(group.Sum(f => f.Workers).ToString("#,0", Inv)),
                    Cell(Money(profit), profit < 0 ? "os-econ-bad" : "os-econ-good")));
            }

            BuildTrade(world);
            BuildClosures(world);
        }
    }
}
