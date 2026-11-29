using System;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using UnityEngine;

namespace OpenSkylines.UI.Economy
{
    /// <summary>
    /// Console commands of the economy (documented in docs/COMMANDS.md).
    /// Reading commands print from the running economy; changing ones
    /// enqueue the same commands the panels use.
    /// </summary>
    public static class EconomyConsole
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        public static void RegisterAll()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "budget", Help = "Shows the municipal balance, last month's income and spending, and debt.",
                Run = _ => WithWorld(Budget),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "tax", Usage = "[id percent]", Help = "Lists the taxes, or sets one, for example: tax income 2.5",
                Run = args => WithWorld(w => Tax(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "fee", Usage = "[id amount]", Help = "Lists the fees per household and month, or sets one.",
                Run = args => WithWorld(w => Fee(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "loan", Usage = "[take amount [years] | repay id [amount]]", Help = "Lists loans, borrows from a bank, or repays.",
                Run = args => WithWorld(w => LoanCommand(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "grant", Usage = "[id]", Help = "Lists the grants the rules offer, or applies for one.",
                Run = args => WithWorld(w => GrantCommand(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "bankruptcy", Usage = "[accept]", Help = "Shows whether the municipality is insolvent or bankrupt, or accepts bankruptcy.",
                Run = args => WithWorld(w => BankruptcyCommand(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "incentive", Usage = "industry|* relief% years [rent%]", Help = "Offers new firms a business tax break and part of their rent.",
                Run = args => WithWorld(w => Incentive(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "landoffer", Usage = "[landuse discount% years]", Help = "Lists the cheap land offers, or offers new firms on a land use part (or all) of their rent.",
                Run = args => WithWorld(w => LandOfferCommand(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "training", Usage = "[seats cost]", Help = "Shows the training courses, or trains up to that many unskilled job seekers a month at that cost each.",
                Run = args => WithWorld(w => TrainingCommand(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "renovationgrant", Usage = "[percent]", Help = "Shows the renovation grant, or sets the share of private renovations the municipality pays.",
                Run = args => WithWorld(w => RenovationGrantCommand(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "economy", Usage = "[demo [households]]", Help = "Summarises the economy; 'economy demo' adds made-up households and links to watch it run.",
                Run = args => WithWorld(w => Economy(w, args)),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "goods", Help = "Lists every good: local price, made, used, imported and exported last month.",
                Run = _ => WithWorld(Goods),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "firms", Usage = "[industry]", Help = "Counts firms and workers per industry, or lists one industry's firms.",
                Run = args => WithWorld(w => Firms(w, args)),
            });
        }

        static string WithWorld(Func<EconomyWorld, string> run) =>
            EconomySession.Current is EconomyWorld w ? run(w) : Translations.T("The economy starts with the first tick of a game.");

        static string Money(long cents) => DisplayUnits.Money(cents / 100.0);
        static string Percent(int bp) => DisplayUnits.Number(bp / 100.0, "0.##") + " %";

        static bool TryDecimal(string s, out decimal d) => decimal.TryParse(s.TrimEnd('%'), NumberStyles.Number, Inv, out d);

        static string Budget(EconomyWorld w)
        {
            MunicipalBudget b = w.Budget;
            BudgetMonth m = b.History.LastOrDefault() ?? b.Current;
            var t = new StringBuilder();
            t.AppendLine(Translations.T("Balance {0}{1}", b.UnlimitedMoney ? "∞" : Money(b.BalanceCents), b.Overdrawn ? " (" + Translations.T("overdrawn") + ")" : string.Empty));
            t.AppendLine(Translations.T("{0}: income {1}, spending {2}", b.History.Count > 0 ? Translations.T("Last month") : Translations.T("This month"), Money(m.TotalIncome), Money(m.TotalExpenses)));
            foreach (var kv in m.Income) t.AppendLine($"  + {kv.Key,-28} {Money(kv.Value),14}");
            foreach (var kv in m.Expenses) t.AppendLine($"  - {kv.Key,-28} {Money(kv.Value),14}");
            t.Append(Translations.T("Debt {0} of a legal limit of {1}", Money(b.DebtCents), Money(b.DebtLimitCents)));
            return t.ToString();
        }

        static string Tax(EconomyWorld w, string[] args)
        {
            MunicipalBudget b = w.Budget;
            if (args.Length >= 2)
            {
                if (!TryDecimal(args[1], out decimal pct)) return Translations.T("Use: tax income 2.5");
                TaxRate tax = b.Rules.Taxes.FirstOrDefault(t => t.Id == args[0]);
                int bp = (int)Math.Round(pct * 100m);
                if (tax.Id == null) return Translations.T("There is no tax '{0}'. Type tax for the list.", args[0]);
                // The state's taxes are god mode's (state.taxes, issue #329).
                if (tax.SetByState && !MunicipalBudget.GodMode) return Translations.T("The state sets {0}.", Translations.T(tax.Name));
                if (bp < tax.MinRateBp || bp > tax.MaxRateBp) return Translations.T("{0} may be {1} to {2}.", Translations.T(tax.Name), Percent(tax.MinRateBp), Percent(tax.MaxRateBp));
                CommandQueue.Enqueue(new SetTaxRateCommand(tax.Id, bp, tax.MinRateBp, tax.MaxRateBp));
                if (tax.SetByState) return Translations.T("Asked to set {0} to {1}, as the state.", Translations.T(tax.Name), Percent(bp));
                return Translations.T("Asked to set {0} to {1}; the assembly may have to vote on it first.", Translations.T(tax.Name), Percent(bp));
            }

            return string.Join("\n", b.Rules.Taxes.Select(t =>
                $"{t.Id,-22} {Percent(b.TaxRateBp(t.Id)),8}   " + (t.SetByState
                    ? Translations.T("(state; {0} to the municipality)", Percent(t.MunicipalShareBp))
                    : $"({Percent(t.MinRateBp)} – {Percent(t.MaxRateBp)})") + "  " + Translations.T(t.Name)));
        }

        static string Fee(EconomyWorld w, string[] args)
        {
            MunicipalBudget b = w.Budget;
            if (args.Length >= 2)
            {
                if (!TryDecimal(args[1], out decimal amount)) return Translations.T("Use: fee waste 10");
                CommandQueue.Enqueue(new SetFeeCommand(args[0], (long)Math.Round(amount * 100m)));
                return Translations.T("Fee {0} will be {1} from the next tick.", args[0], Money((long)Math.Round(amount * 100m)));
            }

            return string.Join("\n", b.Rules.Fees.Select(f =>
                $"{f.Id,-22} {Money(b.FeeCents(f.Id)),8}   ({Money(f.MinCents)} – {Money(f.MaxCents)})  {Translations.T(f.Name)}"));
        }

        static string LoanCommand(EconomyWorld w, string[] args)
        {
            MunicipalBudget b = w.Budget;
            if (args.Length >= 2 && args[0] == "take" && TryDecimal(args[1], out decimal amount))
            {
                int years = args.Length >= 3 && int.TryParse(args[2], NumberStyles.Integer, Inv, out int y) ? y : 20;
                long cents = (long)Math.Round(amount * 100m);
                CommandQueue.Enqueue(new TakeLoanCommand(cents, years));
                return Translations.N(years, "Asking the bank for {1} over {0} year, at about {2} a year.", "Asking the bank for {1} over {0} years, at about {2} a year.",
                    Money(cents), Percent(b.OfferedRateBp(b.DebtCents + cents)));
            }

            if (args.Length >= 2 && args[0] == "repay" && int.TryParse(args[1], NumberStyles.Integer, Inv, out int id))
            {
                long cents = args.Length >= 3 && TryDecimal(args[2], out decimal part) ? (long)Math.Round(part * 100m) : 0;
                CommandQueue.Enqueue(new RepayLoanCommand(id, cents));
                return Translations.T("Repaying loan {0}.", id);
            }

            if (args.Length > 0) return Translations.T("Use: loan take 1000000 20, or loan repay 1");
            if (b.Loans.Count == 0) return Translations.T("No loans. A new one now would cost about {0} a year.", Percent(b.OfferedRateBp(b.DebtCents + 1_000_000_00)))
                + "\n" + Translations.T("Credit rating: {0}", CreditRating.Letters(b.Rating.Grade));
            return Translations.T("Credit rating: {0}", CreditRating.Letters(b.Rating.Grade)) + "\n" + string.Join("\n", b.Loans.Select(l =>
                Translations.T("Loan {0}: {1} left at {2}, {3} a month", l.Id, Money(l.OutstandingCents), Percent(l.RateBp), Money(l.MonthlyPaymentCents))
                + ", " + Translations.N(l.MonthsLeft, "{0} month to go", "{0} months to go")));
        }

        static string BankruptcyCommand(EconomyWorld w, string[] args)
        {
            MunicipalBudget b = w.Budget;
            if (args.Length >= 1 && args[0] == "accept")
            {
                if (b.BankruptcyRefusal() is string refusal) return refusal;
                CommandQueue.Enqueue(new DeclareBankruptcyCommand());
                return Translations.T("Accepting bankruptcy: the state takes over the finances from the next tick.");
            }

            if (args.Length > 0) return Translations.T("Use: bankruptcy, or bankruptcy accept");
            string counts = Translations.T("Overdrawn {0} months running, over the debt limit {1} months running.", b.OverdrawnMonths, b.OverLimitMonths);
            switch (b.Standing)
            {
                case FiscalStanding.Insolvent:
                    return Translations.T("Insolvent for {0} months. Type 'bankruptcy accept' to hand the finances to the state.", b.InsolventMonths) + "\n" + counts;
                case FiscalStanding.Bankrupt:
                    return Translations.T("Bankrupt: under the state's recovery programme for {0} months; targets met {1} months running. One-off spending this month {2} of {3}.",
                        b.OversightMonths, b.RecoveryMonths, Money(b.OneOffSpentThisMonthCents), Money(b.OversightSpendingCapCents));
                default:
                    return Translations.T("The finances are sound.") + "\n" + counts;
            }
        }

        static string GrantCommand(EconomyWorld w, string[] args)
        {
            MunicipalBudget b = w.Budget;
            if (args.Length >= 1)
            {
                CommandQueue.Enqueue(new ApplyForGrantCommand(args[0]));
                return Translations.T("Applying for {0}.", args[0]);
            }

            return string.Join("\n", b.Rules.Grants.Select(g =>
            {
                Grant latest = b.Grants.LastOrDefault(x => x.Rule.Id == g.Id);
                return $"{g.Id,-20} {Money(g.AmountCents),12}  {Translations.T(g.Name)} ({g.Requires}, {g.DeadlineMonths}) {(latest == null ? string.Empty : latest.Status.ToString())}";
            }));
        }

        static string Incentive(EconomyWorld w, string[] args)
        {
            if (args.Length < 3 || !TryDecimal(args[1], out decimal relief) || !int.TryParse(args[2], NumberStyles.Integer, Inv, out int years))
            {
                return Translations.T("Use: incentive office 50 5 25 (half the business taxes for 5 years, a quarter of the rent)");
            }

            decimal rent = 0;
            if (args.Length >= 4 && !TryDecimal(args[3], out rent)) return Translations.T("The rent share must be a number.");
            CommandQueue.Enqueue(new SetIncentiveCommand(args[0], (int)Math.Round(relief * 100m), years, (int)Math.Round(rent * 100m)));
            return Translations.T("Incentive for {0} from the next tick.", args[0]);
        }

        static string LandOfferCommand(EconomyWorld w, string[] args)
        {
            IncentiveProgrammes p = w.Budget.Programmes;
            if (args.Length == 0)
            {
                string offers = string.Join("\n", p.LandOffers.Select(o => Translations.T("{0}: {1} off the rent for {2} years", o.LandUse, Percent(o.DiscountBp), o.Years)));
                return (offers.Length > 0 ? offers + "\n" : Translations.T("No cheap land on offer.") + "\n")
                    + Translations.N(p.Leases.Count, "{0} firm on cheap land.", "{0} firms on cheap land.");
            }

            if (args.Length < 3 || !TryDecimal(args[1], out decimal discount) || !int.TryParse(args[2], NumberStyles.Integer, Inv, out int years))
            {
                return Translations.T("Use: landoffer industrial 100 10 (free land on industrial premises for 10 years)");
            }

            CommandQueue.Enqueue(new SetLandIncentiveCommand(args[0], (int)Math.Round(discount * 100m), years));
            return Translations.T("Land offer for {0} from the next tick.", args[0]);
        }

        static string TrainingCommand(EconomyWorld w, string[] args)
        {
            IncentiveProgrammes p = w.Budget.Programmes;
            if (args.Length == 0)
            {
                return Translations.T("Up to {0} courses a month at {1} each; {2} trained last month, {3} in all.",
                    p.TrainingSeats, Money(p.TrainingCostCents), p.TrainedLastMonth, p.TrainedTotal);
            }

            if (args.Length < 2 || !int.TryParse(args[0], NumberStyles.Integer, Inv, out int seats) || !TryDecimal(args[1], out decimal cost))
            {
                return Translations.T("Use: training 20 1500 (up to 20 people a month, 1500 each)");
            }

            CommandQueue.Enqueue(new SetTrainingProgrammeCommand(seats, (long)Math.Round(cost * 100m)));
            return Translations.T("Training from the next tick.");
        }

        static string RenovationGrantCommand(EconomyWorld w, string[] args)
        {
            IncentiveProgrammes p = w.Budget.Programmes;
            if (args.Length == 0)
            {
                return Translations.T("The municipality pays {0} of private renovations; {1} funded so far.", Percent(p.RenovationGrantBp), p.RenovationsFunded);
            }

            if (!TryDecimal(args[0], out decimal share)) return Translations.T("Use: renovationgrant 30");
            CommandQueue.Enqueue(new SetRenovationGrantCommand((int)Math.Round(share * 100m)));
            return Translations.T("Renovation grant from the next tick.");
        }

        static string Economy(EconomyWorld w, string[] args)
        {
            if (args.Length >= 1 && args[0] == "demo")
            {
                int households = args.Length >= 2 && int.TryParse(args[1], NumberStyles.Integer, Inv, out int n) ? n : 3000;
                float half = Core.Terrain.MapSession.Current != null ? Math.Min(Core.Terrain.MapSession.Current.Definition.Width, Core.Terrain.MapSession.Current.Definition.Length) * 0.5f : 8000f;
                CommandQueue.Enqueue(new StartEconomyDemoCommand(households, (int)Math.Max(1000f, half - 100f)));
                return Translations.N(households, "Adding {0} made-up household, links at the map edges and a neighbouring town.", "Adding {0} made-up households, links at the map edges and a neighbouring town.");
            }

            int firms = w.ActiveFirms.Count();
            int jobs = w.ActiveFirms.Sum(f => f.Workers);
            return Translations.T("Firms: {0} (founded {1}, closed {2})\nJobs filled: {3}\nLooking for work: {4}\nCommuting in: {5}\nShipments on the way: {6}\nLinks out: {7}",
                firms, w.Founded, w.Closed, jobs, w.Labour.Sum(l => l.Seekers), w.Labour.Sum(l => l.InCommuters), w.ShipmentsInTransit, w.Links.Count)
                + "\n" + string.Join("  ", w.Labour.Select((l, i) => Translations.T("Wage at skill level {0}: {1}", i + 1, Money(l.WageCents))));
        }

        static string Goods(EconomyWorld w)
        {
            var t = new StringBuilder();
            t.AppendLine($"{"good",-20} {"price",9} {"made",10} {"used",10} {"import",10} {"export",10}");
            foreach (GoodDef g in w.Catalog.Goods)
            {
                GoodStats s = w.GoodsLastMonth[g.Index];
                t.AppendLine($"{g.Id,-20} {Money(s.AveragePriceCents),9} {s.ProducedMu / 1000,10} {s.ConsumedMu / 1000,10} {s.ImportedMu / 1000,10} {s.ExportedMu / 1000,10}");
            }

            return t.ToString().TrimEnd();
        }

        static string Firms(EconomyWorld w, string[] args)
        {
            if (args.Length >= 1)
            {
                return string.Join("\n", w.ActiveFirms.Where(f => f.Industry.Id == args[0]).Take(50).Select(f =>
                    $"#{f.Id} {f.Position} {f.Workers}/{f.TargetWorkers} " + Translations.T("cash {0}, profit {1}", Money(f.Cash), Money(f.LastMonth.Profit))));
            }

            return string.Join("\n", w.ActiveFirms.GroupBy(f => f.Industry.Id).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key,-22} {g.Count(),4} {g.Sum(f => f.Workers),6}"));
        }
    }
}
