using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Advisors
{
    // The first advisor checks (issue #95); more by area in AreaChecks.cs (#96).
    // Thresholds are constants here so tests and docs can name them.

    /// <summary>
    /// Finance: the last month closed in deficit; says how long the cash lasts
    /// at that rate. Before the first month closes (about 30 hours of play at
    /// the default pace) it warns instead when the cash covers only a few
    /// months of the standing costs (#669).
    /// </summary>
    public sealed class BudgetDeficitCheck : AdvisorCheck
    {
        /// <summary>Months of standing costs the cash must cover before the first month closes, and below which it is more urgent.</summary>
        public const long EarlyMonths = 6, EarlyUrgentMonths = 3;

        public override string Id => "finance.deficit";
        public override NotificationArea Area => NotificationArea.Finance;
        public override AdvisorCadence Cadence => AdvisorCadence.Monthly;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (!r.HasBudget || r.UnlimitedMoney)
            {
                return false;
            }

            if (!r.HasClosedMonth)
            {
                return EvaluateFirstMonth(r, out advice);
            }

            if (r.LastMonthNetCents >= 0)
            {
                return false;
            }

            long loss = -r.LastMonthNetCents;
            long monthsLeft = r.BalanceCents <= 0 ? 0 : r.BalanceCents / loss;
            int severity = monthsLeft < 3 ? 3 : monthsLeft < 12 ? 2 : 1;
            string body = r.BalanceCents <= 0
                ? Translations.T("Last month we spent {0} more than we took in, and the cash is gone.", MunicipalBudget.Money(loss))
                : Translations.T("Last month we spent {0} more than we took in. At this rate the cash lasts about {1} months.",
                    MunicipalBudget.Money(loss), DisplayUnits.Count(monthsLeft));
            advice = new Advice(severity, severity >= 2 ? Importance.Warning : Importance.Notable,
                Translations.T("Spending more than we earn"), body,
                Translations.T("Raise taxes or fees, trim service budgets, or grow the tax base by zoning more land."));
            return true;
        }

        static bool EvaluateFirstMonth(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (r.CommittedMonthlyCents <= 0)
            {
                return false;
            }

            long covered = Math.Max(0, r.BalanceCents) / r.CommittedMonthlyCents;
            if (covered >= EarlyMonths)
            {
                return false;
            }

            int severity = covered < EarlyUrgentMonths ? 2 : 1;
            advice = new Advice(severity, severity >= 2 ? Importance.Warning : Importance.Notable,
                Translations.T("Standing costs are high for our cash"),
                Translations.T("Upkeep, services and loans cost about {0} a month, and the cash covers {1} full months of them. The first month's accounts are not closed yet.",
                    MunicipalBudget.Money(r.CommittedMonthlyCents), DisplayUnits.Count(covered)),
                Translations.T("Hold back on what costs upkeep until the town pays for it: zone land first, so residents and firms bring in taxes."));
            return true;
        }
    }

    /// <summary>Finance: debt close to the legal limit (over it is already a critical alert from the budget).</summary>
    public sealed class DebtNearLimitCheck : AdvisorCheck
    {
        /// <summary>Debt at this share of the limit, in basis points, draws advice; <see cref="SevereBp"/> makes it more urgent.</summary>
        public const long NearBp = 8_000, SevereBp = 9_500;

        public override string Id => "finance.debt";
        public override NotificationArea Area => NotificationArea.Finance;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (!r.HasBudget || r.DebtLimitCents <= 0 || r.DebtCents <= 0 || r.DebtCents > r.DebtLimitCents)
            {
                return false;
            }

            long shareBp = r.DebtCents * 10_000 / r.DebtLimitCents;
            if (shareBp < NearBp)
            {
                return false;
            }

            advice = new Advice(shareBp >= SevereBp ? 2 : 1, Importance.Warning,
                Translations.T("Debt near the legal limit"),
                Translations.T("Debt of {0} is {1} of the limit of {2}.", MunicipalBudget.Money(r.DebtCents),
                    DisplayUnits.Permille((int)(shareBp / 10)), MunicipalBudget.Money(r.DebtLimitCents)),
                Translations.T("Avoid new loans and repay early where you can; the limit grows with revenue."));
            return true;
        }
    }

    /// <summary>Planning: many residents looking for work.</summary>
    public sealed class UnemploymentCheck : AdvisorCheck
    {
        /// <summary>Unemployment, in basis points, that draws advice and that makes it urgent.</summary>
        public const long HighBp = 1_000, SevereBp = 2_000;

        /// <summary>Below this labour force a handful of job seekers is not a trend.</summary>
        public const int MinimumLabourForce = 100;

        public override string Id => "planning.jobs";
        public override NotificationArea Area => NotificationArea.Planning;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            long labour = (long)r.Workers + r.JobSeekers;
            if (labour < MinimumLabourForce)
            {
                return false;
            }

            long rateBp = r.JobSeekers * 10_000L / labour;
            if (rateBp < HighBp)
            {
                return false;
            }

            advice = new Advice(rateBp >= SevereBp ? 2 : 1, Importance.Warning,
                Translations.T("Unemployment is high"),
                Translations.T("{0} residents are looking for work: {1} of the labour force.", DisplayUnits.Count(r.JobSeekers),
                    DisplayUnits.Permille((int)(rateBp / 10))),
                Translations.T("Zone more commercial, office or industrial land and connect it by road, or link the city to jobs beyond the map."));
            return true;
        }
    }

    /// <summary>Transport: many trips over the last minutes of play ended stuck in gridlock.</summary>
    public sealed class TrafficJamCheck : AdvisorCheck
    {
        /// <summary>Share of the window's trips removed as gridlocked or stuck, in basis points, that draws advice and that makes it urgent.</summary>
        public const long JammedBp = 500, SevereBp = 1_500;

        /// <summary>Fewer jammed trips than this in a window is noise.</summary>
        public const int MinimumJammed = 10;

        public override string Id => "transport.jams";
        public override NotificationArea Area => NotificationArea.Transport;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (r.TripsJammed < MinimumJammed || r.TripsEnded <= 0)
            {
                return false;
            }

            long shareBp = Math.Min(10_000L, r.TripsJammed * 10_000L / r.TripsEnded);
            if (shareBp < JammedBp)
            {
                return false;
            }

            advice = new Advice(shareBp >= SevereBp ? 2 : 1, Importance.Warning,
                Translations.T("Traffic jams"),
                Translations.T("{0} trips in the last {2} minutes of play were given up in gridlock: {1} of all trips.", DisplayUnits.Count(r.TripsJammed),
                    DisplayUnits.Permille((int)(shareBp / 10)), DisplayUnits.Count(r.TrafficMinutes)),
                Translations.T("Add lanes or a second route around the busiest roads, give crowded junctions signals or roundabouts, and offer public transport."),
                r.WorstJam);
            return true;
        }
    }

    /// <summary>Utilities: electricity or drinking water demand not met, telling a shortage of supply from a network that cannot carry it.</summary>
    public sealed class UtilityShortfallCheck : AdvisorCheck
    {
        public enum Utility : byte
        {
            Power,
            Water,
            Gas,
            Heat,
        }

        /// <summary>Share of demand met, in basis points, below which there is advice, and below which it is urgent.</summary>
        public const long ShortBp = 9_500, SevereBp = 7_500;

        readonly Utility m_Utility;

        public UtilityShortfallCheck(Utility utility) => m_Utility = utility;

        public override string Id => m_Utility switch
        {
            Utility.Power => "utilities.power",
            Utility.Water => "utilities.water",
            Utility.Gas => "utilities.gas",
            _ => "utilities.heat",
        };
        public override NotificationArea Area => NotificationArea.Utilities;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            UtilityReading u = m_Utility switch
            {
                Utility.Power => r.Power,
                Utility.Water => r.Water,
                Utility.Gas => r.Gas,
                _ => r.Heat,
            };

            // A city that has built no supply of this kind (a town on wells, say) is not nagged.
            if (u.Demand <= 0 || u.Capacity <= 0)
            {
                return false;
            }

            long suppliedBp = u.SuppliedBp;
            if (suppliedBp >= ShortBp)
            {
                return false;
            }

            bool shortOfSupply = u.Capacity < u.Demand;

            // Enough supply, and buildings off the network: that is the "never connected" warning's to give.
            if (!shortOfSupply && u.NotConnected > 0)
            {
                return false;
            }
            string met = DisplayUnits.Permille((int)(suppliedBp / 10));
            int severity = suppliedBp < SevereBp ? 2 : 1;
            if (m_Utility == Utility.Power)
            {
                advice = new Advice(severity, Importance.Warning,
                    Translations.T("Electricity demand not met"),
                    Translations.T("Only {0} of the electricity the city asks for reaches it.", met),
                    shortOfSupply
                        ? Translations.T("The plants cannot make enough: build more generation, or storage for the hours without sun or wind.")
                        : Translations.T("The plants make enough but the grid cannot carry it: upgrade overloaded lines or add another route."));
            }
            else if (m_Utility == Utility.Gas)
            {
                advice = new Advice(severity, Importance.Warning,
                    Translations.T("Gas demand not met"),
                    Translations.T("Only {0} of the gas the city burns for heat and cooking reaches it.", met),
                    shortOfSupply
                        ? Translations.T("The city gate stations cannot take in enough: build another gas city gate station.")
                        : Translations.T("There is gas enough but the mains cannot carry it: lay larger gas mains or another route."));
            }
            else if (m_Utility == Utility.Heat)
            {
                advice = new Advice(severity, Importance.Warning,
                    Translations.T("District heat demand not met"),
                    Translations.T("Only {0} of the heat the district heating customers ask for reaches them.", met),
                    shortOfSupply
                        ? Translations.T("The heating plants cannot make enough: build another district heating plant.")
                        : Translations.T("The plants make enough heat but the pipes cannot carry it: lay larger heating pipes or another route."));
            }
            else
            {
                advice = new Advice(severity, Importance.Warning,
                    Translations.T("Water demand not met"),
                    Translations.T("Only {0} of the drinking water the city asks for reaches it.", met),
                    shortOfSupply
                        ? Translations.T("There is not enough water to give: build more pumping, wells or treatment.")
                        : Translations.T("There is water enough but the mains cannot carry it: lay larger pipes or another main."));
            }

            return true;
        }
    }
}
