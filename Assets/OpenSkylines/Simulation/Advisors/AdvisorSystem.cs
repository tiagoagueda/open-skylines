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
    /// The advisors: every two minutes of play (<see cref="AdvisorBoard.LookTicks"/>, issue #669), gathers what they watch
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

        // The trips of the last full window of play (ten minutes).
        readonly AdvisorTrafficWindow m_Traffic = new AdvisorTrafficWindow();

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
            m_Traffic.Reset();
            Array.Clear(m_OverNow, 0, m_OverNow.Length);
            Array.Clear(m_OverBefore, 0, m_OverBefore.Length);
            m_OverMonth = long.MinValue;
            m_MemoryOwner = AnyOwner;
        }

        /// <summary>
        /// The memory is of what one player heard (co-op routes advice by role). A loaded memory that is
        /// another player's (a joiner took the coordinator's snapshot) is forgotten: this player's board
        /// starts from what this player has heard, nothing (#447). Checked on the first run after a load,
        /// not on reading, because a joiner learns its player number only after the snapshot is read.
        /// </summary>
        public void CheckMemoryOwner()
        {
            if (m_MemoryOwner == AnyOwner)
            {
                return;
            }

            if (m_MemoryOwner != GovernanceSession.LocalPlayer) m_Board.Reset();
            m_MemoryOwner = AnyOwner;
        }

        /// <summary>No player's memory to check: a new game, or a save from before the memory had an owner.</summary>
        public const int AnyOwner = int.MinValue;

        // The player whose advice the loaded memory is (who saved it). A joiner's player differs: its board starts afresh.
        int m_MemoryOwner = AnyOwner;

        protected override void OnUpdate()
        {
            SimClock clock = m_Clock.GetSingleton<SimClock>();
            long now = clock.CalendarMs;
            long tick = (long)clock.Tick;

            CheckMemoryOwner();

            if (!m_Board.IsDue(tick))
            {
                return;
            }

            // A neighbour's player hears about their own budget and politics (issue #442); what the advisors read
            // of the map is the full simulation's. Output only: the scope ends before anything else runs.
            using (GovernanceSession.EnterMunicipality(GovernanceSession.LocalMunicipality))
            {
                Gather(now, tick);
            }
            // Co-op roles (issue #375): each advisor speaks to the role that can fix what it found (CoopRoles.Hears). Output only.
            GovernanceState government = GovernanceSession.Local;   // the local player's municipality's (issue #442)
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

        void Gather(long now, long tick)
        {
            AdvisorReadings r = m_Readings;
            r.CalendarMs = now;
            r.PlayTick = tick;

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

            r.TripsEnded = r.TripsJammed = r.TrafficMinutes = 0;
            TrafficSim sim = TrafficSystem.Of(World);
            AdvisorGather.Gridlocks(r, sim?.Gridlocks);
            TrafficStats st = sim?.Stats;
            if (st != null)
            {
                long ended = (long)st.Arrived + st.GridlockRemovals + st.StuckRemovals + st.FloodRemovals + st.EditRemovals;
                long jammed = (long)st.GridlockRemovals + st.StuckRemovals;
                m_Traffic.Observe(r, tick, ended, jammed);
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

        /// <summary>The board's memory and the baselines the daily run compares with (<see cref="AdvisorSaveSection"/>, #447).</summary>
        internal void WriteState(System.IO.BinaryWriter w)
        {
            // Version 2: whose memory it is; an owner still unchecked since a load stays that owner.
            w.Write(m_MemoryOwner != AnyOwner ? m_MemoryOwner : GovernanceSession.LocalPlayer);
            m_Board.Write(w);
            m_Traffic.Write(w);
            w.Write(m_OverMonth);
            w.Write(m_OverNow.Length);
            for (int d = 0; d < m_OverNow.Length; d++)
            {
                w.Write(m_OverNow[d]);
                w.Write(m_OverBefore[d]);
            }
        }

        /// <summary>Reads what <see cref="WriteState"/> wrote. Departments the save has and this game has not are skipped.</summary>
        internal void ReadState(System.IO.BinaryReader r, int version)
        {
            m_MemoryOwner = version >= 2 ? r.ReadInt32() : AnyOwner;
            m_Board.Read(r, version);
            if (version >= 3)
            {
                m_Traffic.Read(r);
            }
            else
            {
                // The old daily baselines are no window: start one.
                r.ReadInt64();
                r.ReadInt64();
                m_Traffic.Reset();
            }

            m_OverMonth = r.ReadInt64();
            int n = Core.Saving.BoundedRead.Count(r, 2, 1024, "the advisors' departments");
            Array.Clear(m_OverNow, 0, m_OverNow.Length);
            Array.Clear(m_OverBefore, 0, m_OverBefore.Length);
            for (int d = 0; d < n; d++)
            {
                bool now = r.ReadBoolean(), before = r.ReadBoolean();
                if (d < m_OverNow.Length)
                {
                    m_OverNow[d] = now;
                    m_OverBefore[d] = before;
                }
            }
        }

        /// <summary>Starts the advisors afresh, as for a new game (a save from before their memory was saved).</summary>
        internal void ForgetState() => OnFeedCleared();

        /// <summary>Whose advice the board remembers after a load, until its first run checks it (tests).</summary>
        public int MemoryOwner => m_MemoryOwner;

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

    /// <summary>
    /// What the advisors remember (#447): what each check last posted and
    /// when, the tick they last looked on, and the traffic window and budget
    /// baselines, so a loaded game does not repeat advice
    /// it already gave. Read after the timeline (900), whose restore starts
    /// the advisors afresh. One machine's own (co-op routes advice by role),
    /// so the multiplayer hash leaves it out (<c>DesyncHashPlan.LocalOnly</c>).
    /// A save without it starts the advisors afresh, as before.
    /// </summary>
    [Core.Saving.SaveSection]
    public sealed class AdvisorSaveSection : Core.Saving.SaveSection
    {
        public const string SectionId = "advisors.board";

        public override string Id => SectionId;
        // 2: whose memory it is (the player who saved it), before the board.
        // 3: play ticks (#669): the board's layout 3 and the traffic window in place of the daily baselines.
        public override int Version => AdvisorBoard.Layout;
        public override int Order => 910;

        public override void Write(Core.Saving.SaveWriter w)
        {
            AdvisorSystem system = w.EntityManager.World.GetExistingSystemManaged<AdvisorSystem>();
            w.Out.Write(system != null);
            system?.WriteState(w.Out);
        }

        public override void Read(Core.Saving.SaveReader r)
        {
            AdvisorSystem system = r.EntityManager.World.GetExistingSystemManaged<AdvisorSystem>();
            if (!r.In.ReadBoolean())
            {
                system?.ForgetState();
                return;
            }

            if (system != null)
            {
                system.ReadState(r.In, r.Version);
            }
            else
            {
                // No advisors in this world (a test's): read past their memory.
                if (r.Version >= 2) r.In.ReadInt32();
                new AdvisorBoard().Read(r.In, r.Version);
                if (r.Version >= 3)
                {
                    new AdvisorTrafficWindow().Read(r.In);
                }
                else
                {
                    r.In.ReadInt64();
                    r.In.ReadInt64();
                }

                r.In.ReadInt64();
                int n = r.ReadCount(2, 1024, "the advisors' departments");
                for (int d = 0; d < 2 * n; d++) r.In.ReadBoolean();
            }
        }

        public override void ReadMissing(Core.Saving.SaveReader r) =>
            r.EntityManager.World.GetExistingSystemManaged<AdvisorSystem>()?.ForgetState();
    }
}
