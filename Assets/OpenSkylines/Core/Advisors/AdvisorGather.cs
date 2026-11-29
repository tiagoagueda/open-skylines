using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Advisors
{
    /// <summary>
    /// The trips that ended, and those given up as jammed, over the last full
    /// window of play: the traffic totals only grow, so the window is their
    /// growth. A window rather than the time since the last look, so the
    /// thresholds do not depend on how often the advisors look, nor the
    /// figures on the calendar's pace.
    /// </summary>
    public sealed class AdvisorTrafficWindow
    {
        /// <summary>How long a window is: ten minutes of play.</summary>
        public static readonly long WindowTicks = AdvisorBoard.Minutes(10);

        // The totals and tick the running window started at (a start of -1: none yet), and the last full window's figures.
        long m_StartTick = -1, m_StartEnded, m_StartJammed;
        int m_Ended, m_Jammed, m_Minutes;

        public void Reset()
        {
            m_StartTick = -1;
            m_StartEnded = m_StartJammed = 0;
            m_Ended = m_Jammed = m_Minutes = 0;
        }

        /// <summary>Takes the totals at a look and fills the readings with the last full window's figures (nothing before the first).</summary>
        public void Observe(AdvisorReadings r, long tick, long totalEnded, long totalJammed)
        {
            // The first look, and totals that went down (a new traffic after a load), only start a window.
            if (m_StartTick < 0 || tick < m_StartTick || totalEnded < m_StartEnded || totalJammed < m_StartJammed)
            {
                m_StartTick = tick;
                m_StartEnded = totalEnded;
                m_StartJammed = totalJammed;
            }
            else if (tick - m_StartTick >= WindowTicks)
            {
                m_Ended = (int)Math.Min(int.MaxValue, totalEnded - m_StartEnded);
                m_Jammed = (int)Math.Min(int.MaxValue, totalJammed - m_StartJammed);
                m_Minutes = (int)Math.Min(int.MaxValue, (tick - m_StartTick) / AdvisorBoard.Minutes(1));
                m_StartTick = tick;
                m_StartEnded = totalEnded;
                m_StartJammed = totalJammed;
            }

            r.TripsEnded = m_Ended;
            r.TripsJammed = m_Jammed;
            r.TrafficMinutes = m_Minutes;
        }

        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(m_StartTick);
            w.Write(m_StartEnded);
            w.Write(m_StartJammed);
            w.Write(m_Ended);
            w.Write(m_Jammed);
            w.Write(m_Minutes);
        }

        public void Read(System.IO.BinaryReader r)
        {
            m_StartTick = r.ReadInt64();
            m_StartEnded = r.ReadInt64();
            m_StartJammed = r.ReadInt64();
            m_Ended = r.ReadInt32();
            m_Jammed = r.ReadInt32();
            m_Minutes = r.ReadInt32();
        }
    }

    /// <summary>
    /// Fills parts of <see cref="AdvisorReadings"/> from the Unity-free models
    /// (budget, economy, politics, transit statistics, gridlock log), so the
    /// gathering is tested in .NET; <c>AdvisorSystem</c> calls these on each
    /// look. Each pass is over short lists (departments, budget lines, lines,
    /// proposals, promises, remembered gridlock spots).
    /// </summary>
    public static class AdvisorGather
    {
        /// <summary>The budget line public transport fares are booked on (<c>BusService.FareIncomeLine</c>).</summary>
        public const string FareLine = "fee:transit_fares";

        /// <summary>Lines whose spending is public transport's: running costs and concessions ("transit:..."), and the fleet's monthly cost.</summary>
        public const string TransitCostPrefix = "transit:", TransitUpkeepPrefix = "upkeep:transit.";

        /// <summary>
        /// Cash, debt, the last closed month and the departments.
        /// <paramref name="wasOver"/> holds, per department in order, whether it
        /// was over its share the month before; the caller keeps it between months.
        /// </summary>
        public static void Budget(AdvisorReadings r, MunicipalBudget budget, IReadOnlyList<bool> wasOver = null)
        {
            r.Departments.Clear();
            r.HasBudget = budget != null;
            if (budget == null)
            {
                r.HasClosedMonth = false;
                r.LastMonthNetCents = r.LastMonthRevenueCents = r.LastMonthUncollectedCents = 0;
                r.LastMonthFaresCents = r.LastMonthTransitCostCents = 0;
                r.CommittedMonthlyCents = 0;
                return;
            }

            long committed = 0;
            foreach (RecurringCost cost in budget.RecurringCosts) committed += cost.MonthlyCents;
            foreach (Loan loan in budget.Loans) committed += loan.MonthlyPaymentCents;
            r.CommittedMonthlyCents = committed;
            r.UnlimitedMoney = budget.UnlimitedMoney;
            r.BalanceCents = budget.BalanceCents;
            r.DebtCents = budget.DebtCents;
            r.DebtLimitCents = budget.DebtLimitCents;
            r.HasClosedMonth = budget.History.Count > 0;
            BudgetMonth last = r.HasClosedMonth ? budget.History[budget.History.Count - 1] : null;
            r.LastMonthNetCents = last?.Net ?? 0;
            r.LastMonthRevenueCents = last?.CurrentRevenue ?? 0;
            r.LastMonthUncollectedCents = last?.Uncollected ?? 0;
            r.LastMonthFaresCents = last != null && last.Income.TryGetValue(FareLine, out long fares) ? fares : 0;
            long transitCost = 0;
            if (last != null)
            {
                foreach (KeyValuePair<string, long> e in last.Expenses)
                {
                    if (e.Key.StartsWith(TransitCostPrefix, StringComparison.Ordinal) || e.Key.StartsWith(TransitUpkeepPrefix, StringComparison.Ordinal))
                    {
                        transitCost += e.Value;
                    }
                }
            }

            r.LastMonthTransitCostCents = transitCost;

            IReadOnlyList<DepartmentSpending> spending = budget.Spending;
            for (int d = 0; d < spending.Count && d < Departments.Count; d++)
            {
                DepartmentSpending s = spending[d];
                Department dep = Departments.All[d];
                r.Departments.Add(new DepartmentReading
                {
                    Id = dep.Id,
                    Name = dep.Name,
                    Rule = dep.Rule,
                    NeedCents = s.NeedCents,
                    AllocationCents = s.AllocationCents,
                    BacklogCents = s.BacklogCents,
                    ServiceLevelBp = s.ServiceLevelBp,
                    Over = s.Over,
                    WasOver = wasOver != null && d < wasOver.Count && wasOver[d],
                });
            }
        }

        /// <summary>Open jobs firms could not fill, all skills.</summary>
        public static void Labour(AdvisorReadings r, EconomyWorld economy)
        {
            int open = 0;
            if (economy != null)
            {
                foreach (SkillMarket m in economy.Labour)
                {
                    open += Math.Max(0, m.Vacancies);
                }
            }

            r.JobVacancies = open;
        }

        /// <summary>Yesterday's riders, riders left behind and the lines that ran nearly empty (<see cref="QuietLinesCheck.QuietBp"/>).</summary>
        public static void Transit(AdvisorReadings r, TransitStatsBook book)
        {
            r.TransitLines = 0;
            r.TransitBoardings = r.TransitLeftBehind = 0;
            r.TransitQuietLines = r.TransitQuietestLine = 0;
            r.TransitQuietestLoadBp = 0;
            if (book == null)
            {
                return;
            }

            long scale = Math.Max(1, book.TripsPerRider);
            int quietest = int.MaxValue;

            // Line numbers in order, so a tie names the same line on every machine.
            foreach (KeyValuePair<int, LineDayStats> e in Sorted(book.Yesterday))
            {
                LineDayStats s = e.Value;
                if (s.VehicleKm <= 0)
                {
                    continue;
                }

                r.TransitLines++;
                r.TransitBoardings += s.TotalBoardings * scale;
                r.TransitLeftBehind += s.TotalDenied * scale;
                int load = s.LoadFactorBp;
                if (load < QuietLinesCheck.QuietBp)
                {
                    r.TransitQuietLines++;
                    if (load < quietest)
                    {
                        quietest = load;
                        r.TransitQuietestLine = e.Key;
                        r.TransitQuietestLoadBp = load;
                    }
                }
            }
        }

        static IEnumerable<KeyValuePair<int, LineDayStats>> Sorted(IReadOnlyDictionary<int, LineDayStats> lines)
        {
            if (lines is SortedDictionary<int, LineDayStats>)
            {
                return lines;
            }

            var list = new List<KeyValuePair<int, LineDayStats>>(lines);
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            return list;
        }

        /// <summary>The remembered gridlock spot with the most vehicles taken off (the lowest key on a tie), or none.</summary>
        public static void Gridlocks(AdvisorReadings r, GridlockLog log)
        {
            r.WorstJam = null;
            if (log == null)
            {
                return;
            }

            int most = 0;
            foreach (GridlockSpot s in log.Spots)
            {
                if (s.TakenOff > most)
                {
                    most = s.TakenOff;
                    r.WorstJam = new AdvicePlace(s.X, s.Y, s.Z);
                }
            }
        }

        /// <summary>Approval, the topic electors mind most, decisions waiting for the player as mayor and the player's promises falling due.</summary>
        public static void Politics(AdvisorReadings r, PoliticsWorld world)
        {
            r.HasPolitics = world != null && world.Started;
            r.DecisionsWaiting = r.PromisesDueSoon = 0;
            r.NearestDecisionDays = r.NearestPromiseDays = 0;
            r.NearestPromise = null;
            r.WorstTopic = -1;
            r.WorstTopicBp = 5_000;
            if (!r.HasPolitics)
            {
                r.PlayerIsMayor = r.InCampaign = false;
                r.ApprovalBp = 5_000;
                return;
            }

            long today = world.Day;
            r.PlayerIsMayor = world.PlayerIsMayor;
            r.InCampaign = world.InCampaign;
            r.ApprovalBp = world.ApprovalBp;

            int[] topics = world.Electorate.TopicSatisfaction;
            for (int t = 0; t < topics.Length; t++)
            {
                if (r.WorstTopic < 0 || topics[t] < r.WorstTopicBp)
                {
                    r.WorstTopic = t;
                    r.WorstTopicBp = topics[t];
                }
            }

            long nearest = long.MaxValue;
            if (r.PlayerIsMayor)
            {
                foreach (Proposal p in world.Proposals)
                {
                    if (p.Stage == ProposalStage.AwaitingDecision && p.Rule.By == Approver.Mayor)
                    {
                        r.DecisionsWaiting++;
                        nearest = Math.Min(nearest, p.StageEndsDay - today);
                    }
                }
            }

            r.NearestDecisionDays = r.DecisionsWaiting > 0 ? nearest : 0;

            Promise next = null;
            foreach (Promise p in world.Promises)
            {
                if (p.PartyId != world.PlayerPartyId || p.Status != PromiseStatus.Open || p.DueDay < today || p.DueDay - today > PromisesCheck.SoonDays)
                {
                    continue;
                }

                r.PromisesDueSoon++;
                if (next == null || p.DueDay < next.DueDay)
                {
                    next = p;
                }
            }

            if (next != null)
            {
                r.NearestPromise = next.Spec.Describe();
                r.NearestPromiseDays = next.DueDay - today;
            }
        }
    }
}
