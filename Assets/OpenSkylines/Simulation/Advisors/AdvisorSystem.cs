using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Advisors;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Simulation.Economy;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Advisors
{
    /// <summary>
    /// The advisors: once per calendar day, gathers what they watch
    /// (<see cref="AdvisorReadings"/>) from the budget, the people recount, the
    /// traffic and the last utility solve, runs the <see cref="AdvisorBoard"/>
    /// and posts its advice to the <see cref="NotificationFeed"/> with the
    /// advisor's id as the source. Areas the player muted are skipped
    /// (<see cref="IsMuted"/>, set by the UI from the user settings). Output
    /// only: nothing in the simulation reads what it posts. See docs/ADVISORS.md.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(EconomySystem))]
    [UpdateAfter(typeof(UnconnectedBuildingSystem))]
    public sealed partial class AdvisorSystem : SystemBase
    {
        /// <summary>Whether the player switched an area's advisor off. Set by the UI; null means none is.</summary>
        public static Func<NotificationArea, bool> IsMuted;

        readonly AdvisorBoard m_Board = AdvisorBoard.WithFirstChecks();
        readonly AdvisorReadings m_Readings = new AdvisorReadings();
        EntityQuery m_Clock, m_People;

        // Traffic totals at the last daily run, to count the day's trips (-1: no baseline yet).
        long m_LastEnded = -1, m_LastJammed = -1;

        /// <summary>The board, for tests and for adding checks.</summary>
        public AdvisorBoard Board => m_Board;

        protected override void OnCreate()
        {
            m_Clock = GetEntityQuery(ComponentType.ReadOnly<SimClock>());
            m_People = GetEntityQuery(ComponentType.ReadOnly<PeopleSingleton>(), ComponentType.ReadOnly<PopulationStats>());
            RequireForUpdate(m_Clock);
            NotificationFeed.Cleared += OnFeedCleared;
        }

        protected override void OnDestroy() => NotificationFeed.Cleared -= OnFeedCleared;

        /// <summary>A new game or a load empties the timeline: start the advisors afresh too.</summary>
        void OnFeedCleared()
        {
            m_Board.Reset();
            m_LastEnded = m_LastJammed = -1;
        }

        protected override void OnUpdate()
        {
            long now = m_Clock.GetSingleton<SimClock>().CalendarMs;
            if (!m_Board.IsDue(now))
            {
                return;
            }

            Gather(now);
            List<PostedAdvice> advice = m_Board.Run(m_Readings, IsMuted);
            foreach (PostedAdvice p in advice)
            {
                Advice a = p.Advice;
                float3? where = a.Where is AdvicePlace w ? new float3(w.X, w.Y, w.Z) : (float3?)null;
                NotificationFeed.Post(p.CalendarMs, p.Area, a.Importance, a.Title, a.FullBody, where, p.Source);
            }
        }

        void Gather(long now)
        {
            AdvisorReadings r = m_Readings;
            r.CalendarMs = now;

            MunicipalBudget budget = EconomySession.Current?.Budget;
            r.HasBudget = budget != null;
            if (budget != null)
            {
                r.UnlimitedMoney = budget.UnlimitedMoney;
                r.BalanceCents = budget.BalanceCents;
                r.DebtCents = budget.DebtCents;
                r.DebtLimitCents = budget.DebtLimitCents;
                r.HasClosedMonth = budget.History.Count > 0;
                r.LastMonthNetCents = r.HasClosedMonth ? budget.History[budget.History.Count - 1].Net : 0;
            }

            PopulationStats people = m_People.CalculateEntityCount() == 1 ? m_People.GetSingleton<PopulationStats>() : default;
            r.Workers = people.Workers;
            r.JobSeekers = people.JobSeekers;

            r.TripsEnded = r.TripsJammed = 0;
            TrafficStats st = TrafficSystem.Of(World)?.Stats;
            if (st != null)
            {
                long ended = (long)st.Arrived + st.GridlockRemovals + st.StuckRemovals + st.FloodRemovals + st.EditRemovals;
                long jammed = (long)st.GridlockRemovals + st.StuckRemovals;

                // The first day after a start or a load only sets the baseline; totals that went down (a new traffic) do too.
                if (m_LastEnded >= 0 && ended >= m_LastEnded && jammed >= m_LastJammed)
                {
                    r.TripsEnded = (int)Math.Min(int.MaxValue, ended - m_LastEnded);
                    r.TripsJammed = (int)Math.Min(int.MaxValue, jammed - m_LastJammed);
                }

                m_LastEnded = ended;
                m_LastJammed = jammed;
            }

            r.Power = Reading(UtilityStatus.Power);
            r.Water = Reading(UtilityStatus.Water);
        }

        static UtilityReading Reading(in UtilityTotals t) => new UtilityReading
        {
            Demand = t.Demand,
            Served = t.Served,
            Capacity = t.Capacity,
            NotConnected = t.NotConnected,
        };

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => IsMuted = null;
    }
}
