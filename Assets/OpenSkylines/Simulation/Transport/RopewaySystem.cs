using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Cable cars in service (issue #196): their stations and sections in the
    /// journey planner's network (<see cref="IPeopleMover"/>, so trips choose
    /// them like any other line), cabins every few seconds while they are
    /// open, the fares of journeys that start on them, their riders month by
    /// month and their running costs in the budget. Cabins are not simulated
    /// one by one: where each is follows from the clock (<see cref="RopewayRun"/>).
    /// Everything follows the saved lines and the clock, so it replays the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class RopewaySystem : SystemBase, IPeopleMover
    {
        /// <summary>Budget line of the running costs.</summary>
        public const string UpkeepId = "transport.ropeways";

        uint m_Version = uint.MaxValue;
        int m_Minute = -1;
        TransitGraph m_Graph = new TransitGraph();
        readonly Dictionary<int, (Entity entity, RopewayType type)> m_Lines = new Dictionary<int, (Entity, RopewayType)>();
        MunicipalBudget m_Budget;
        long m_Upkeep = -1;

        public PeopleMoverKind Kind => PeopleMoverKind.CableCar;

        public TransitGraph Graph
        {
            get
            {
                Keep();
                return m_Graph;
            }
        }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            Keep();
            RollMonth(SystemAPI.GetSingleton<SimClock>().CalendarMs);
            KeepUpkeep();
        }

        /// <summary>Forget what was built from the lines (a game was loaded).</summary>
        public void Invalidate()
        {
            m_Version = uint.MaxValue;
            m_Minute = -1;
            m_Upkeep = -1;
        }

        // The graph follows the lines; the headways follow the time of day.
        void Keep()
        {
            EntityManager em = EntityManager;
            uint version = RopewayEditor.Version(em);
            if (version != m_Version)
            {
                m_Version = version;
                m_Minute = -1;
                m_Upkeep = -1;
                Rebuild();
            }

            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            long day = GameCalendar.DayNumber(clock.CalendarMs);
            int minute = (int)((clock.CalendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            if (minute == m_Minute)
            {
                return;
            }

            m_Minute = minute;
            foreach (TransitGraph.Line gl in m_Graph.Lines)
            {
                int number = PeopleMovers.NumberOf(gl.Id);
                gl.HeadwaySeconds = m_Lines.TryGetValue(number, out (Entity entity, RopewayType type) l) ? l.type.HeadwayAt(minute) : 0;
            }
        }

        void Rebuild()
        {
            EntityManager em = EntityManager;
            var g = new TransitGraph();
            m_Lines.Clear();
            foreach ((Entity e, CableCarLine line) in RopewayEditor.Lines(em))
            {
                RopewayType type = RopewayCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                RopewayLayout built = RopewayLayout.Of(RopewayEditor.Supports(em, e));
                var keys = new List<long>();
                int station = 0;
                foreach (RopewaySupport s in built.Supports)
                {
                    if (!s.Station)
                    {
                        continue;
                    }

                    long key = PeopleMovers.StationKey(PeopleMoverKind.CableCar, line.Number, station++);
                    keys.Add(key);
                    g.AddStop(key, s.X, s.Z);
                }

                if (keys.Count < 2)
                {
                    continue;
                }

                m_Lines[line.Number] = (e, type);
                g.AddLine(RopewayRun.GraphLine(PeopleMovers.LineId(PeopleMoverKind.CableCar, line.Number), type, keys, built.SectionMetres, 0));
            }

            m_Graph = g;
        }

        public bool Runs(int lineId) =>
            PeopleMovers.KindOf(lineId) == PeopleMoverKind.CableCar && m_Lines.ContainsKey(PeopleMovers.NumberOf(lineId));

        /// <summary>The city runs its cable cars itself: the fares are its income.</summary>
        public void ChargeFare(int lineId, long cents)
        {
            if (cents <= 0 || !m_Lines.TryGetValue(PeopleMovers.NumberOf(lineId), out (Entity entity, RopewayType type) l) || !EntityManager.Exists(l.entity))
            {
                return;
            }

            CableCarLine line = EntityManager.GetComponentData<CableCarLine>(l.entity);
            line.FaresThisMonthCents += cents;
            EntityManager.SetComponentData(l.entity, line);
            EconomySession.Current?.Budget?.Receive(BusService.FareIncomeLine, cents);
        }

        public void CountRiders(int lineId, int riders)
        {
            if (riders <= 0 || !m_Lines.TryGetValue(PeopleMovers.NumberOf(lineId), out (Entity entity, RopewayType type) l) || !EntityManager.Exists(l.entity))
            {
                return;
            }

            CableCarLine line = EntityManager.GetComponentData<CableCarLine>(l.entity);
            line.RidersThisMonth += riders;
            EntityManager.SetComponentData(l.entity, line);
        }

        // A new calendar month: this month's riders and fares become last month's.
        void RollMonth(long calendarMs)
        {
            EntityManager em = EntityManager;
            using EntityQuery query = em.CreateEntityQuery(typeof(RopewayNetwork));
            if (!query.TryGetSingletonEntity<RopewayNetwork>(out Entity networkEntity))
            {
                return;
            }

            long month = GameCalendar.MonthNumber(calendarMs);
            RopewayNetwork network = em.GetComponentData<RopewayNetwork>(networkEntity);
            if (network.Month == month)
            {
                return;
            }

            bool first = network.Month == 0;
            network.Month = month;
            em.SetComponentData(networkEntity, network);
            if (first)
            {
                return;
            }

            foreach ((Entity e, CableCarLine line) in RopewayEditor.Lines(em))
            {
                CableCarLine l = line;
                l.RidersLastMonth = l.RidersThisMonth;
                l.FaresLastMonthCents = l.FaresThisMonthCents;
                l.RidersThisMonth = 0;
                l.FaresThisMonthCents = 0;
                em.SetComponentData(e, l);
            }
        }

        // The economy is replaced on every new game, so check the budget each tick (a reference compare).
        void KeepUpkeep()
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null)
            {
                m_Budget = null;
                return;
            }

            if (budget == m_Budget && m_Upkeep >= 0)
            {
                return;
            }

            m_Budget = budget;
            m_Upkeep = RopewayEditor.MonthlyUpkeepCents(EntityManager);
            budget.SetRecurring(UpkeepId, Translations.Mark("Cable cars"), m_Upkeep);
        }

        /// <summary>The cable cars of a world, or null when it has none.</summary>
        public static RopewaySystem Of(World world) => world?.GetExistingSystemManaged<RopewaySystem>();
    }
}
