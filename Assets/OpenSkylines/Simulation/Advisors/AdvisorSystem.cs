using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Advisors;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Sky;
using OpenSkylines.Simulation.Economy;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Advisors
{
    /// <summary>
    /// The advisors: once per calendar day, gathers what they watch
    /// (<see cref="AdvisorReadings"/>) from the budget and its departments, the
    /// economy's labour market, the people recount and the housing market, the
    /// traffic and its gridlock log, the snow on the roads, yesterday's public
    /// transport, the last utility solve and politics, runs the <see cref="AdvisorBoard"/>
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

        // Departments over their share as of this month's close and the month before, and the month they were read in.
        readonly bool[] m_OverNow = new bool[Departments.Count];
        readonly bool[] m_OverBefore = new bool[Departments.Count];
        long m_OverMonth = long.MinValue;

        /// <summary>Speed a road's snow takes, thousandths, from which it counts as badly slowed.</summary>
        public const int BadSnowLossPermille = 300;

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
            Array.Clear(m_OverNow, 0, m_OverNow.Length);
            Array.Clear(m_OverBefore, 0, m_OverBefore.Length);
            m_OverMonth = long.MinValue;
        }

        protected override void OnUpdate()
        {
            long now = m_Clock.GetSingleton<SimClock>().CalendarMs;
            if (!m_Board.IsDue(now))
            {
                return;
            }

            Gather(now);
            // Co-op roles (issue #375): each advisor speaks to the role that can fix what it found (CoopRoles.Hears). Output only.
            GovernanceState government = GovernanceSession.Current;
            int local = GovernanceSession.LocalPlayer;
            List<PostedAdvice> advice = m_Board.Run(m_Readings, IsMuted,
                (check, area, severity) => CoopRoles.Hears(government, local, check, area, severity));
            foreach (PostedAdvice p in advice)
            {
                Advice a = p.Advice;
                float3? where = a.Where is AdvicePlace w ? new float3(w.X, w.Y, w.Z) : (float3?)null;
                string body = a.FullBody;
                if (p.Hearing == AdvisorHearing.Summary)
                {
                    string note = CoopRoles.SummaryNote(government, local, p.CheckId, p.Area);
                    if (note.Length > 0) body += " " + note;
                }

                NotificationFeed.Post(p.CalendarMs, p.Area, a.Importance, a.Title, body, where, p.Source);
            }
        }

        void Gather(long now)
        {
            AdvisorReadings r = m_Readings;
            r.CalendarMs = now;

            EconomyWorld economy = EconomySession.Current;
            MunicipalBudget budget = economy?.Budget;
            TrackDepartments(budget, now);
            AdvisorGather.Budget(r, budget, m_OverBefore);
            AdvisorGather.Labour(r, economy);

            PopulationStats people = m_People.CalculateEntityCount() == 1 ? m_People.GetSingleton<PopulationStats>() : default;
            r.Workers = people.Workers;
            r.JobSeekers = people.JobSeekers;
            r.Households = people.Households;
            r.HomelessHouseholds = people.Homeless;
            r.VacantHomes = CityMarkets.Housing?.VacantHomes ?? 0;

            r.TripsEnded = r.TripsJammed = 0;
            TrafficSim sim = TrafficSystem.Of(World);
            AdvisorGather.Gridlocks(r, sim?.Gridlocks);
            TrafficStats st = sim?.Stats;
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
            r.Gas = Reading(UtilityStatus.Gas);
            r.Heat = Reading(UtilityStatus.Heat);
            r.BroadbandBuildings = UtilityStatus.Telecom.Buildings;
            r.BroadbandShort = UtilityStatus.Telecom.Short;
            r.BroadbandExpectedKbps = UtilityStatus.Telecom.ExpectedKbps;

            r.WinterService = (int)RoadSnowSession.Level;
            r.WinterServiceTop = (int)WinterServiceLevel.Full;
            r.RoadsSnowSlowed = r.RoadsSnowBad = 0;
            if (RoadSnowSession.AnyLoss)
            {
                foreach (Entity road in RoadSnowSession.LossKeys)
                {
                    r.RoadsSnowSlowed++;
                    if (RoadSnowSession.SpeedLossPermilleOf(road) >= BadSnowLossPermille)
                    {
                        r.RoadsSnowBad++;
                    }
                }
            }

            AdvisorGather.Transit(r, TransportSystem.Of(World)?.Buses?.Book);
            AdvisorGather.Politics(r, PoliticsSession.Current);
        }

        /// <summary>On the first run of a month, what was "over this month" becomes "over the month before" (the budget closed a month).</summary>
        void TrackDepartments(MunicipalBudget budget, long now)
        {
            long month = GameCalendar.MonthNumber(now);
            if (month == m_OverMonth)
            {
                return;
            }

            bool firstRead = m_OverMonth == long.MinValue;
            m_OverMonth = month;
            Array.Copy(m_OverNow, m_OverBefore, m_OverNow.Length);
            IReadOnlyList<DepartmentSpending> spending = budget?.Spending;
            for (int d = 0; d < m_OverNow.Length; d++)
            {
                m_OverNow[d] = spending != null && d < spending.Count && spending[d].Over;

                // After a start or a load there is no month before to compare with: stay quiet until one passes.
                if (firstRead)
                {
                    m_OverBefore[d] = false;
                }
            }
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
