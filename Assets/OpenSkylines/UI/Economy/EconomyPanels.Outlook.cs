using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Cameras;
using Unity.Mathematics;
using UnityEngine.UIElements;

namespace OpenSkylines.UI.Economy
{
    /// <summary>
    /// The budget's next twelve months (issue #667), and on the economy panel
    /// the trade with outside (issue #748) and the firms that closed (issue #749).
    /// </summary>
    public sealed partial class EconomyPanels
    {
        // ---------- Forecast ----------

        static BudgetForecast ForecastOf(EconomyWorld world) =>
            world.Budget.Forecast(world.Services.Households.Population, BudgetForecast.GrowthFrom(world.History));

        static string MonthAndYear(int year, int month) =>
            // TRANSLATORS: {0} month name, {1} year.
            Translations.TC("date", "{0} {1}", GameDates.MonthName(month), year.ToString("0", Inv));

        /// <summary>At the top of the budget, only when there is bad news.</summary>
        void BuildRunsOut(EconomyWorld world, BudgetForecast forecast)
        {
            if (forecast == null || forecast.RunsOut < 0) return;
            ForecastMonth m = forecast.Months[forecast.RunsOut];
            string text = world.Budget.BalanceCents < 0
                ? Translations.T("The money has run out")
                : Translations.T("Money runs out in {0}", MonthAndYear(m.Year, m.Month));
            m_Body.Add(Line(new Icon(IconKind.Warning),
                Translations.T("As things stand now. The next twelve months are at the bottom of this panel."),
                Cell(text, "os-econ-strong", "os-econ-bad")));
        }

        void BuildForecast(BudgetForecast forecast)
        {
            m_Body.Add(Section(IconKind.Calendar, "The next twelve months, as things stand: income, spending and the balance at each month's end"));
            if (forecast == null)
            {
                m_Body.Add(Ui.Text("The forecast starts when the first month closes.", "os-dim", "os-wrap"));
                return;
            }

            string growth = Translations.T("Last month's taxes and fees at today's rates; the city grows {0} a month, as its jobs did lately. Building, new loans, grants, sales and disasters are left out.",
                Percent(forecast.GrowthBpPerMonth));
            string runsOut = forecast.RunsOut < 0
                ? Translations.T("The money lasts the twelve months")
                : Translations.T("Money runs out in {0}", MonthAndYear(forecast.Months[forecast.RunsOut].Year, forecast.Months[forecast.RunsOut].Month));
            m_Body.Add(Line(new Icon(forecast.RunsOut < 0 ? IconKind.Money : IconKind.Warning), growth,
                Cell(runsOut, "os-econ-strong", forecast.RunsOut < 0 ? "os-econ-good" : "os-econ-bad")));

            foreach (ForecastMonth m in forecast.Months)
            {
                string tip = MonthAndYear(m.Year, m.Month) + "\n" + Translations.T("Income: {0}", Money(m.IncomeCents))
                    + "\n" + Translations.T("Upkeep: {0}", Money(m.UpkeepCents))
                    + "\n" + Translations.T("Loans: {0}", Money(m.LoanCents))
                    + "\n" + Translations.T("Other spending: {0}", Money(m.OtherCents));
                if (m.OverdraftCents > 0) tip += "\n" + Translations.T("Overdraft interest: {0}", Money(m.OverdraftCents));
                m_Body.Add(Line(new Icon(IconKind.Calendar), tip,
                    Cell(MonthAndYear(m.Year, m.Month)),
                    Cell("+" + Money(m.IncomeCents), "os-dim"),
                    Cell("−" + Money(m.ExpensesCents), "os-dim"),
                    Cell(Money(m.ClosingBalanceCents), "os-econ-right", m.ClosingBalanceCents < 0 ? "os-econ-bad" : "os-econ-strong")));
            }
        }

        // ---------- Trade ----------

        void BuildTrade(EconomyWorld world)
        {
            // Last month's, or this month's so far in a city's first month.
            bool closed = world.History.Count > 0;
            List<TradeLine> lines = EconomyWorld.TradeLines(closed ? world.GoodsLastMonth : world.GoodsThisMonth);
            m_Body.Add(Section(IconKind.Handshake, closed
                ? Translations.Mark("Trade with outside last month: sold, bought and the balance")
                : Translations.Mark("Trade with outside this month so far: sold, bought and the balance")));
            if (lines.Count == 0)
            {
                m_Body.Add(Ui.Text("Nothing was traded with outside.", "os-dim"));
                return;
            }

            long exports = lines.Sum(l => l.ExportCents);
            long imports = lines.Sum(l => l.ImportCents);
            var top = Ui.Box("os-row", "os-wrap");
            top.Add(Stat(IconKind.Income, Money(exports), "Exports: what outside buyers paid, hotel guests' rooms included"));
            top.Add(Stat(IconKind.Expense, Money(imports), "Imports: goods bought outside, household shopping outside and outside hauliers included"));
            top.Add(Stat(IconKind.Money, Signed(exports - imports), "Trade balance", exports < imports ? "os-econ-bad" : "os-econ-good"));
            m_Body.Add(top);

            foreach (TradeLine l in lines)
            {
                GoodDef g = world.Catalog.Goods[l.Good];
                string tip = Translations.T(g.Name) + "\n" + Translations.T("Exported: {0} {1}, {2}", DisplayUnits.Money(l.ExportedMu / 1000.0), g.Unit, Money(l.ExportCents))
                    + "\n" + Translations.T("Imported: {0} {1}, {2}", DisplayUnits.Money(l.ImportedMu / 1000.0), g.Unit, Money(l.ImportCents));
                VisualElement row = Line(new Icon(g.Icon), tip,
                    Cell("↑" + Money(l.ExportCents), "os-econ-good"),
                    Cell("↓" + Money(l.ImportCents), "os-econ-bad"),
                    Cell(Signed(l.BalanceCents), "os-econ-right", l.BalanceCents < 0 ? "os-econ-bad" : "os-econ-good"));
                row.name = "trade-" + g.Id;
                m_Body.Add(row);
            }
        }

        static string Signed(long cents) => cents < 0 ? "−" + Money(-cents) : "+" + Money(cents);

        // ---------- Closures ----------

        const int ClosuresListed = 8;

        static string ReasonText(ClosureReason reason) => reason switch
        {
            ClosureReason.NoStaff => Translations.T("No workers for four months"),
            ClosureReason.NoSales => Translations.T("No sales for four months"),
            ClosureReason.Losses => Translations.T("Losses, and the cash ran out"),
            _ => Translations.T("Debts above three months of wages"),
        };

        static string ReasonHelp(ClosureReason reason) => reason switch
        {
            ClosureReason.NoStaff => Translations.T("More homes within reach of work, or better ways to get there, bring workers."),
            ClosureReason.NoSales => Translations.T("There is no demand for what it sells: customers too far away, too few, or buying elsewhere."),
            _ => Translations.T("Its costs were above its sales: business taxes, rents, wages, supplies and freight."),
        };

        void BuildClosures(EconomyWorld world)
        {
            m_Body.Add(Section(IconKind.Critical, "Firms closed in the last twelve months, and why"));
            IReadOnlyList<FirmClosure> closures = world.Closures;
            if (closures.Count == 0)
            {
                m_Body.Add(Ui.Text("No firm has closed.", "os-dim"));
                return;
            }

            // By reason, the commonest first.
            foreach (IGrouping<ClosureReason, FirmClosure> group in closures.GroupBy(c => c.Reason).OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
            {
                int jobs = group.Sum(c => c.Workers);
                VisualElement row = Line(new Icon(IconKind.Warning),
                    ReasonHelp(group.Key) + "\n" + Translations.N(jobs, "{0} job lost", "{0} jobs lost"),
                    Cell(group.Count().ToString("#,0", Inv), "os-econ-strong"),
                    Cell(ReasonText(group.Key), "os-econ-right"));
                row.name = "closure-reason-" + group.Key;
                m_Body.Add(row);
            }

            // The latest ones; each can be looked at on the map.
            foreach (FirmClosure c in closures.Reverse().Take(ClosuresListed))
            {
                IndustryDef industry = world.Catalog.Industry(c.IndustryId);
                string name = industry != null ? Translations.T(industry.Name) : c.IndustryId;
                string when = MonthAndYear(1970 + c.Month / 12, c.Month % 12 + 1);
                FirmAccounts a = c.LastMonth;
                string tip = name + ", " + when + "\n" + ReasonText(c.Reason)
                    + "\n" + Translations.T("Last month: sales {0}", Money(a.Revenue))
                    + "\n" + Translations.T("Wages {0}, rent {1}, taxes {2}", Money(a.Wages), Money(a.Rent), Money(a.Taxes))
                    + "\n" + Translations.T("Supplies {0}, freight {1}", Money(a.Inputs), Money(a.Freight))
                    + "\n" + Translations.T("Cash when it closed: {0}", Money(c.CashCents));
                var point = new float3(c.Position.X, 0f, c.Position.Z);
                VisualElement row = Line(new Icon(IconKind.Building), tip,
                    Cell(name, "os-econ-right"),
                    Cell(when, "os-dim"),
                    Small(IconKind.Focus, "Go to", () => UnityEngine.Object.FindAnyObjectByType<RtsCameraController>()?.JumpTo(point)));
                row.name = "closure-" + c.FirmId;
                m_Body.Add(row);
            }
        }
    }
}
