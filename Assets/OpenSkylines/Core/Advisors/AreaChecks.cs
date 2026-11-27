using System;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Advisors
{
    // Advisor checks by area (issue #96), after the first ones in FirstChecks.cs.
    // Thresholds are constants so tests and docs/ADVISORS.md can name them.

    // ---------------------------------------------------------------- Finance

    /// <summary>Finance: a good share of last month's taxes, fees and utility bills could not be collected.</summary>
    public sealed class UncollectedCheck : AdvisorCheck
    {
        /// <summary>Uncollected over what was due (collected plus uncollected), basis points, that draws advice and that makes it urgent.</summary>
        public const long HighBp = 500, SevereBp = 1_500;

        public override string Id => "finance.uncollected";
        public override NotificationArea Area => NotificationArea.Finance;
        public override AdvisorCadence Cadence => AdvisorCadence.Monthly;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            long due = r.LastMonthRevenueCents + r.LastMonthUncollectedCents;
            if (!r.HasBudget || !r.HasClosedMonth || r.LastMonthUncollectedCents <= 0 || due <= 0)
            {
                return false;
            }

            long shareBp = r.LastMonthUncollectedCents * 10_000 / due;
            if (shareBp < HighBp)
            {
                return false;
            }

            advice = new Advice(shareBp >= SevereBp ? 2 : 1, Importance.Warning,
                Translations.T("Households cannot pay"),
                Translations.T("Last month {0} of taxes, fees and utility bills went unpaid: {1} of what was due.",
                    MunicipalBudget.Money(r.LastMonthUncollectedCents), DisplayUnits.Permille((int)(shareBp / 10))),
                Translations.T("Lower the taxes and fees that weigh most on households, and zone land for jobs so more of them earn a wage."));
            return true;
        }
    }

    /// <summary>
    /// A budget department over its share for a second month running (the
    /// budget's own alert told the first month): roads putting maintenance
    /// off, transport cutting service, utilities or services overspending.
    /// Speaks for the department's own area.
    /// </summary>
    public sealed class DepartmentCheck : AdvisorCheck
    {
        /// <summary>Months of upkeep behind that make a maintenance backlog urgent.</summary>
        public const long SevereBacklogMonths = 3;

        /// <summary>A service level below this, basis points, makes a cut urgent.</summary>
        public const int SevereServiceBp = 7_500;

        readonly string m_Department;

        public DepartmentCheck(string departmentId) => m_Department = departmentId;

        public override string Id => AreaOf(m_Department).ToString().ToLowerInvariant() + ".budget." + m_Department;
        public override NotificationArea Area => AreaOf(m_Department);
        public override AdvisorCadence Cadence => AdvisorCadence.Monthly;

        /// <summary>Monthly runs; a two-month cool-down keeps a standing overrun from being told every month.</summary>
        public override long CooldownMs => 60L * GameCalendar.MsPerDay;

        public static NotificationArea AreaOf(string departmentId) => departmentId switch
        {
            Departments.Roads => NotificationArea.Transport,
            Departments.Transport => NotificationArea.Transport,
            Departments.Utilities => NotificationArea.Utilities,
            _ => NotificationArea.Services,
        };

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (!r.HasBudget || r.UnlimitedMoney)
            {
                return false;
            }

            DepartmentReading d = default;
            bool found = false;
            foreach (DepartmentReading x in r.Departments)
            {
                if (x.Id == m_Department)
                {
                    d = x;
                    found = true;
                    break;
                }
            }

            if (!found || !d.Over || !d.WasOver || d.AllocationCents < 0)
            {
                return false;
            }

            string name = Translations.T(d.Name);
            switch (d.Rule)
            {
                case OverrunRule.DeferMaintenance:
                {
                    // Advice once a full month of upkeep is behind.
                    if (d.NeedCents <= 0 || d.BacklogCents < d.NeedCents)
                    {
                        return false;
                    }

                    long months = d.BacklogCents / d.NeedCents;
                    advice = new Advice(months >= SevereBacklogMonths ? 2 : 1, Importance.Warning,
                        Translations.T("{0}: maintenance falling behind", name),
                        Translations.T("{0} of upkeep is behind, about {1} months of it, and its share of {2} a month does not cover {3}.",
                            MunicipalBudget.Money(d.BacklogCents), DisplayUnits.Count(months), MunicipalBudget.Money(d.AllocationCents),
                            MunicipalBudget.Money(d.NeedCents)),
                        Translations.T("Raise its share in the budget panel until the backlog is paid off, or remove roads the city does not need."));
                    return true;
                }

                case OverrunRule.CutService:
                    if (d.ServiceLevelBp >= 10_000)
                    {
                        return false;
                    }

                    advice = new Advice(d.ServiceLevelBp < SevereServiceBp ? 2 : 1, Importance.Warning,
                        Translations.T("{0}: running a reduced service", name),
                        Translations.T("For a second month it runs only {0} of its service: its share of {1} a month against costs of {2}.",
                            DisplayUnits.Permille(d.ServiceLevelBp / 10), MunicipalBudget.Money(d.AllocationCents), MunicipalBudget.Money(d.NeedCents)),
                        Translations.T("Raise its share in the budget panel, or run fewer vehicles on the emptiest lines so the rest keep their timetable."));
                    return true;

                default:
                    advice = new Advice(1, Importance.Notable,
                        Translations.T("{0}: over its share again", name),
                        Translations.T("For a second month it spent {0} against a share of {1}; the money comes from the rest of the budget.",
                            MunicipalBudget.Money(d.NeedCents), MunicipalBudget.Money(d.AllocationCents)),
                        Translations.T("Set its share to what it really costs in the budget panel, and take the difference from a department with room to spare."));
                    return true;
            }
        }
    }

    // ---------------------------------------------------------------- Planning

    /// <summary>Planning: households with no home and too few empty homes for them.</summary>
    public sealed class HousingCheck : AdvisorCheck
    {
        /// <summary>Homeless households that draw advice, and their share of all households (basis points) that makes it urgent.</summary>
        public const int MinimumHomeless = 10;
        public const long SevereBp = 500;

        public override string Id => "planning.housing";
        public override NotificationArea Area => NotificationArea.Planning;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;

            // Empty homes enough for them: they are moving in, or cannot afford those (the price, not the supply).
            if (r.HomelessHouseholds < MinimumHomeless || r.VacantHomes >= r.HomelessHouseholds || r.Households <= 0)
            {
                return false;
            }

            long shareBp = r.HomelessHouseholds * 10_000L / r.Households;
            advice = new Advice(shareBp >= SevereBp ? 2 : 1, Importance.Warning,
                Translations.T("Not enough homes"),
                Translations.T("{0} households have no home, and only {1} homes stand empty.", DisplayUnits.Count(r.HomelessHouseholds),
                    DisplayUnits.Count(r.VacantHomes)),
                Translations.T("Zone more residential land, denser near transport and jobs, and give it roads, power and water."));
            return true;
        }
    }

    /// <summary>Planning: many homes stand empty (more than a healthy market's spare).</summary>
    public sealed class EmptyHomesCheck : AdvisorCheck
    {
        /// <summary>Empty homes over all homes, basis points, that draw advice and that make it urgent.</summary>
        public const long HighBp = 1_500, SevereBp = 3_000;

        /// <summary>Fewer empty homes than this is not a trend.</summary>
        public const int MinimumVacant = 50;

        public override string Id => "planning.empty_homes";
        public override NotificationArea Area => NotificationArea.Planning;
        public override AdvisorCadence Cadence => AdvisorCadence.Monthly;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            long housed = Math.Max(0, r.Households - r.HomelessHouseholds);
            long homes = housed + r.VacantHomes;
            if (r.VacantHomes < MinimumVacant || homes <= 0)
            {
                return false;
            }

            long shareBp = r.VacantHomes * 10_000L / homes;
            if (shareBp < HighBp)
            {
                return false;
            }

            advice = new Advice(shareBp >= SevereBp ? 2 : 1, Importance.Notable,
                Translations.T("Many homes stand empty"),
                Translations.T("{0} homes have nobody living in them: {1} of all homes.", DisplayUnits.Count(r.VacantHomes),
                    DisplayUnits.Permille((int)(shareBp / 10))),
                Translations.T("Stop zoning homes for now; zone jobs and shops instead and keep taxes bearable, so people want to move here."));
            return true;
        }
    }

    /// <summary>Planning: firms cannot fill their jobs (the other side of unemployment).</summary>
    public sealed class WorkerShortageCheck : AdvisorCheck
    {
        /// <summary>Open jobs over all jobs (filled plus open), basis points, that draw advice and that make it urgent.</summary>
        public const long HighBp = 1_000, SevereBp = 2_500;

        /// <summary>Fewer open jobs than this is not a trend.</summary>
        public const int MinimumVacancies = 50;

        public override string Id => "planning.workers";
        public override NotificationArea Area => NotificationArea.Planning;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;

            // Open jobs with as many people looking: a mismatch of skills or places, not a shortage.
            if (r.JobVacancies < MinimumVacancies || r.JobSeekers * 2 >= r.JobVacancies)
            {
                return false;
            }

            long jobs = (long)r.Workers + r.JobVacancies;
            long shareBp = r.JobVacancies * 10_000L / Math.Max(1, jobs);
            if (shareBp < HighBp)
            {
                return false;
            }

            advice = new Advice(shareBp >= SevereBp ? 2 : 1, Importance.Warning,
                Translations.T("Businesses short of workers"),
                Translations.T("{0} jobs stand open: {1} of all jobs, with only {2} residents looking for work.", DisplayUnits.Count(r.JobVacancies),
                    DisplayUnits.Permille((int)(shareBp / 10)), DisplayUnits.Count(r.JobSeekers)),
                Translations.T("Zone more homes near the jobs, and connect the city to its neighbours by road or rail so workers can commute in."));
            return true;
        }
    }

    // ---------------------------------------------------------------- Transport

    /// <summary>Transport: snow and ice slow many roads and the winter service could do more.</summary>
    public sealed class SnowCheck : AdvisorCheck
    {
        /// <summary>Road segments slowed by snow that draw advice, and badly slowed ones that make it urgent.</summary>
        public const int MinimumSlowed = 20, SevereBad = 20;

        public override string Id => "transport.snow";
        public override NotificationArea Area => NotificationArea.Transport;
        public override long CooldownMs => 7L * GameCalendar.MsPerDay;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (r.RoadsSnowSlowed < MinimumSlowed || r.WinterService >= r.WinterServiceTop)
            {
                return false;
            }

            advice = new Advice(r.RoadsSnowBad >= SevereBad ? 2 : 1, Importance.Warning,
                Translations.T("Snow slows the roads"),
                Translations.T("Snow and ice slow traffic on {0} roads, {1} of them badly.", DisplayUnits.Count(r.RoadsSnowSlowed),
                    DisplayUnits.Count(r.RoadsSnowBad)),
                r.WinterService <= 0
                    ? Translations.T("The city has no winter service: set one up so ploughs and gritters clear the main roads.")
                    : Translations.T("Raise the winter service level so ploughs and gritters reach more roads; the fleet costs more each month."));
            return true;
        }
    }

    /// <summary>Transport: full vehicles leave riders behind at the stops.</summary>
    public sealed class TransitCrowdingCheck : AdvisorCheck
    {
        /// <summary>Riders left behind over riders who wanted to board, basis points, that draw advice and that make it urgent.</summary>
        public const long HighBp = 500, SevereBp = 1_500;

        /// <summary>Fewer riders left behind in a day than this is noise.</summary>
        public const int MinimumLeftBehind = 50;

        public override string Id => "transport.crowding";
        public override NotificationArea Area => NotificationArea.Transport;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            long wanted = r.TransitBoardings + r.TransitLeftBehind;
            if (r.TransitLeftBehind < MinimumLeftBehind || wanted <= 0)
            {
                return false;
            }

            long shareBp = r.TransitLeftBehind * 10_000 / wanted;
            if (shareBp < HighBp)
            {
                return false;
            }

            advice = new Advice(shareBp >= SevereBp ? 2 : 1, Importance.Warning,
                Translations.T("Crowded public transport"),
                Translations.T("Yesterday {0} riders were left behind at stops by full vehicles: {1} of those who wanted to board.",
                    DisplayUnits.Count(r.TransitLeftBehind), DisplayUnits.Permille((int)(shareBp / 10))),
                Translations.T("Run the busiest lines more often at the peak, or give them larger vehicles."));
            return true;
        }
    }

    /// <summary>Transport: lines that run nearly empty, costing more than they carry.</summary>
    public sealed class QuietLinesCheck : AdvisorCheck
    {
        /// <summary>A line's load factor (passenger-km over place-km), basis points, below which it runs nearly empty.</summary>
        public const int QuietBp = 500;

        public override string Id => "transport.quiet_lines";
        public override NotificationArea Area => NotificationArea.Transport;
        public override AdvisorCadence Cadence => AdvisorCadence.Monthly;
        public override long CooldownMs => 90L * GameCalendar.MsPerDay;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (r.TransitQuietLines <= 0)
            {
                return false;
            }

            string body = r.TransitQuietLines == 1
                ? Translations.T("Line {0} ran nearly empty yesterday: {1} of its places were used.", r.TransitQuietestLine,
                    DisplayUnits.Permille(r.TransitQuietestLoadBp / 10))
                : Translations.T("{0} lines ran nearly empty yesterday; line {1} used only {2} of its places.", DisplayUnits.Count(r.TransitQuietLines),
                    r.TransitQuietestLine, DisplayUnits.Permille(r.TransitQuietestLoadBp / 10));
            advice = new Advice(1, Importance.Notable, Translations.T("Lines running empty"), body,
                Translations.T("Run it less often or with smaller vehicles, or move its stops to streets where people live and work."));
            return true;
        }
    }

    /// <summary>Transport: fares pay for little of what the lines cost.</summary>
    public sealed class FareRecoveryCheck : AdvisorCheck
    {
        /// <summary>Fares over running costs, basis points, below which there is advice, and below which it is more pressing.</summary>
        public const long LowBp = 2_000, SevereBp = 1_000;

        /// <summary>Running costs a month below this, in cents, are too small to bother the player with.</summary>
        public const long MinimumCostCents = 1_000_00;

        public override string Id => "transport.fares";
        public override NotificationArea Area => NotificationArea.Transport;
        public override AdvisorCadence Cadence => AdvisorCadence.Monthly;
        public override long CooldownMs => 90L * GameCalendar.MsPerDay;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (!r.HasBudget || r.UnlimitedMoney || !r.HasClosedMonth || r.LastMonthTransitCostCents < MinimumCostCents)
            {
                return false;
            }

            long recoveryBp = Math.Max(0, r.LastMonthFaresCents) * 10_000 / r.LastMonthTransitCostCents;
            if (recoveryBp >= LowBp)
            {
                return false;
            }

            advice = new Advice(recoveryBp < SevereBp ? 2 : 1, Importance.Notable,
                Translations.T("Fares cover little of the cost"),
                Translations.T("Last month fares brought in {0} against {1} of running costs: {2}.", MunicipalBudget.Money(r.LastMonthFaresCents),
                    MunicipalBudget.Money(r.LastMonthTransitCostCents), DisplayUnits.Permille((int)(recoveryBp / 10))),
                Translations.T("Raise fares a little, or cut the emptiest lines and run the busy ones more often, so more of each trip is paid for."));
            return true;
        }
    }

    // ---------------------------------------------------------------- Utilities

    /// <summary>Utilities: many buildings get slower internet than people expect this year.</summary>
    public sealed class BroadbandCheck : AdvisorCheck
    {
        /// <summary>Buildings slower than expected over all buildings reached, basis points, that draw advice and that make it urgent.</summary>
        public const long HighBp = 2_500, SevereBp = 5_000;

        /// <summary>Fewer buildings than this is not a city yet.</summary>
        public const int MinimumBuildings = 20;

        public override string Id => "utilities.broadband";
        public override NotificationArea Area => NotificationArea.Utilities;
        public override AdvisorCadence Cadence => AdvisorCadence.Monthly;
        public override long CooldownMs => 90L * GameCalendar.MsPerDay;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (r.BroadbandExpectedKbps <= 0 || r.BroadbandBuildings < MinimumBuildings || r.BroadbandShort <= 0)
            {
                return false;
            }

            long shareBp = r.BroadbandShort * 10_000L / r.BroadbandBuildings;
            if (shareBp < HighBp)
            {
                return false;
            }

            advice = new Advice(shareBp >= SevereBp ? 2 : 1, Importance.Notable,
                Translations.T("Slow internet"),
                Translations.T("{0} buildings, {1} of them, get slower internet than people expect today. Offices and shops settle where it is fast.",
                    DisplayUnits.Count(r.BroadbandShort), DisplayUnits.Permille((int)(shareBp / 10))),
                Translations.T("Lay fibre cables from a fibre exchange to the slow streets, or put up mobile masts near them."));
            return true;
        }
    }

    // ---------------------------------------------------------------- Politics

    /// <summary>Politics: few electors approve of the player as mayor; names what they mind most.</summary>
    public sealed class ApprovalCheck : AdvisorCheck
    {
        /// <summary>Approval, basis points, below which there is advice, and below which it is urgent.</summary>
        public const int LowBp = 4_000, SevereBp = 3_000;

        public override string Id => "politics.approval";
        public override NotificationArea Area => NotificationArea.Politics;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (!r.HasPolitics || !r.PlayerIsMayor || r.ApprovalBp >= LowBp)
            {
                return false;
            }

            // An election coming makes it more pressing.
            int severity = (r.ApprovalBp < SevereBp ? 2 : 1) + (r.InCampaign ? 1 : 0);
            string approval = DisplayUnits.Permille(r.ApprovalBp / 10);
            string body = r.WorstTopic >= 0
                ? Translations.T("Only {0} of electors approve of the mayor. What they are least happy with: {1}.", approval,
                    Translations.T(Topics.Name((Topic)r.WorstTopic)))
                : Translations.T("Only {0} of electors approve of the mayor.", approval);
            advice = new Advice(severity, Importance.Warning, Translations.T("Approval is low"), body, FixFor(r.WorstTopic));
            return true;
        }

        /// <summary>What to do about the topic electors mind most (translated).</summary>
        public static string FixFor(int topic)
        {
            switch (topic)
            {
                case (int)Topic.Commute:
                    return Translations.T("Shorten commutes: ease the jammed roads and run public transport between homes and jobs.");
                case (int)Topic.Housing:
                    return Translations.T("Homes cost too much: zone more residential land, denser where land is short.");
                case (int)Topic.Services:
                    return Translations.T("Keep the services' share of the budget up and bring services within reach of every neighbourhood.");
                case (int)Topic.Pollution:
                    return Translations.T("Keep industry and heavy traffic away from homes, and treat the sewage before it reaches the rivers.");
                case (int)Topic.Noise:
                    return Translations.T("Route heavy traffic around neighbourhoods and keep industry and railways away from homes.");
                case (int)Topic.Safety:
                    return Translations.T("Fewer people without work or money means less crime: zone land for jobs and keep taxes bearable.");
                case (int)Topic.Jobs:
                    return Translations.T("Zone commercial, office or industrial land and connect it by road.");
                case (int)Topic.Taxes:
                    return Translations.T("Lower local taxes and fees in the budget panel, as far as the budget allows.");
                default:
                    return Translations.T("Keep the promises made, and deal with what people complain about in the news.");
            }
        }
    }

    /// <summary>Politics: proposals wait for the player's decision as mayor; an undecided one is rejected at its deadline.</summary>
    public sealed class DecisionsCheck : AdvisorCheck
    {
        /// <summary>Days to the nearest deadline at or under which it is urgent.</summary>
        public const long UrgentDays = 3;

        public override string Id => "politics.decisions";
        public override NotificationArea Area => NotificationArea.Politics;
        public override long CooldownMs => 7L * GameCalendar.MsPerDay;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (!r.HasPolitics || !r.PlayerIsMayor || r.DecisionsWaiting <= 0)
            {
                return false;
            }

            long days = Math.Max(0, r.NearestDecisionDays);
            advice = new Advice(days <= UrgentDays ? 2 : 1, Importance.Warning,
                Translations.N(r.DecisionsWaiting, "{0} decision waiting", "{0} decisions waiting"),
                Translations.N(days, "The first deadline is in {0} day; a proposal left undecided is rejected.",
                    "The first deadline is in {0} days; a proposal left undecided is rejected."),
                Translations.T("Open the proposals in the politics panel and approve or reject each one."));
            return true;
        }
    }

    /// <summary>Politics: a promise the player's party made falls due soon.</summary>
    public sealed class PromisesCheck : AdvisorCheck
    {
        /// <summary>Days before a promise's due day when the advisor reminds of it, and when it is urgent.</summary>
        public const long SoonDays = 60, UrgentDays = 14;

        public override string Id => "politics.promises";
        public override NotificationArea Area => NotificationArea.Politics;

        public override bool Evaluate(AdvisorReadings r, out Advice advice)
        {
            advice = default;
            if (!r.HasPolitics || r.PromisesDueSoon <= 0 || string.IsNullOrEmpty(r.NearestPromise))
            {
                return false;
            }

            long days = Math.Max(0, r.NearestPromiseDays);
            string body = Translations.N(days, "We promised: {1}. It falls due in {0} day.", "We promised: {1}. It falls due in {0} days.", r.NearestPromise);
            if (r.PromisesDueSoon > 1)
            {
                body += " " + Translations.N(r.PromisesDueSoon - 1, "{0} more promise falls due soon after.", "{0} more promises fall due soon after.");
            }

            advice = new Advice(days <= UrgentDays ? 2 : 1, Importance.Notable, Translations.T("A promise falls due"), body,
                Translations.T("Do what it asks before then: a broken promise costs the party trust at the next election."));
            return true;
        }
    }
}
