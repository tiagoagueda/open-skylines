using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Sky;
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

        /// <summary>Budget line of the ski runs' grooming and snowmaking (#426).</summary>
        public const string SkiRunsUpkeepId = "transport.skiruns";

        uint m_Version = uint.MaxValue;
        int m_Minute = -1;
        TransitGraph m_Graph = new TransitGraph();
        readonly Dictionary<int, (Entity entity, RopewayType type)> m_Lines = new Dictionary<int, (Entity, RopewayType)>();

        /// <summary>Lines with a snowmaking run near one of their stations (#426).</summary>
        readonly HashSet<int> m_Snowmade = new HashSet<int>();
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
            m_WindHeld.Clear();
        }

        // The graph follows the lines; the headways follow the time of day.
        void Keep()
        {
            EntityManager em = EntityManager;
            // The ski runs too (#426): snowmaking near a lift keeps it running without natural snow.
            uint version = RopewayEditor.Version(em) + (SkiRunEditor.Version(em) << 20);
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
            // Lifts stop for the wind, and ski lifts on the snow shut without it (#426): the saved weather, so it replays the same.
            using EntityQuery weatherQuery = em.CreateEntityQuery(typeof(WeatherNow));
            bool weathered = weatherQuery.TryGetSingleton(out WeatherNow now) && now.State.Visibility > 0f;
            foreach (TransitGraph.Line gl in m_Graph.Lines)
            {
                int number = PeopleMovers.NumberOf(gl.Id);
                gl.HeadwaySeconds = !m_Lines.TryGetValue(number, out (Entity entity, RopewayType type) l) ? 0
                    : weathered ? (RopewayOperation.StatusOf(l.type, minute, now.State, m_Snowmade.Contains(number)) == RopewayStatus.Open ? l.type.CabinIntervalSeconds : 0)
                    : l.type.HeadwayAt(minute);
            }

            if (weathered)
            {
                NoticeWindHolds(em, minute, now.State, clock.CalendarMs);
            }
        }

        /// <summary>Lines stopped for the wind now, by number: a notice when one stops and when it runs again.</summary>
        readonly HashSet<int> m_WindHeld = new HashSet<int>();

        // A notice when a line stops for the wind (#426) and when it runs again: from the saved weather, so every machine says the same.
        void NoticeWindHolds(EntityManager em, int minute, in WeatherState weather, long calendarMs)
        {
            foreach ((Entity e, CableCarLine line) in RopewayEditor.Lines(em))
            {
                RopewayType type = RopewayCatalog.Type(line.TypeId);
                if (type == null || type.WindHoldMs <= 0f) continue;
                bool held = RopewayOperation.StatusOf(type, minute, weather, type.IsSkiLift && m_Snowmade.Contains(line.Number)) == RopewayStatus.WindHold;
                switch (RopewayOperation.WindHoldChange(m_WindHeld.Contains(line.Number), held))
                {
                    case 1:
                        m_WindHeld.Add(line.Number);
                        Core.Notifications.NotificationFeed.Post(calendarMs, Core.Notifications.NotificationArea.Transport, Core.Notifications.Importance.Warning,
                            new Core.Politics.LocalText("Cable car {0} has stopped for the wind (gusts of {1}).", line.Number, Core.Politics.LocalText.Wind(System.Math.Max(weather.WindSpeed, weather.WindGust))),
                            source: "transport");
                        break;
                    case -1:
                        m_WindHeld.Remove(line.Number);
                        Core.Notifications.NotificationFeed.Post(calendarMs, Core.Notifications.NotificationArea.Transport, Core.Notifications.Importance.Info,
                            new Core.Politics.LocalText("Cable car {0} is running again after the wind.", line.Number), source: "transport");
                        break;
                }
            }
        }

        /// <summary>Whether a run with snowmaking ends near one of a line's stations (#426).</summary>
        public static bool SnowmakingNear(EntityManager em, Entity line)
        {
            foreach (RopewaySupport s in RopewayEditor.Supports(em, line))
            {
                if (s.Station && SkiRunEditor.SnowmakingNear(em, new Unity.Mathematics.float2(s.X, s.Z))) return true;
            }

            return false;
        }

        /// <summary>Whether a cable car of this type runs now: its hours, the wind and, for ski lifts, the snow (#426), made near <paramref name="line"/> too.</summary>
        public static RopewayStatus StatusNow(EntityManager em, RopewayType type, Entity line = default)
        {
            using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
            if (type == null || !clockQuery.TryGetSingleton(out SimClock clock))
            {
                return RopewayStatus.Closed;
            }

            long day = GameCalendar.DayNumber(clock.CalendarMs);
            int minute = (int)((clock.CalendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            using EntityQuery weatherQuery = em.CreateEntityQuery(typeof(WeatherNow));
            return weatherQuery.TryGetSingleton(out WeatherNow now) && now.State.Visibility > 0f
                ? RopewayOperation.StatusOf(type, minute, now.State, line != Entity.Null && type.IsSkiLift && SnowmakingNear(em, line))
                : type.HeadwayAt(minute) > 0 ? RopewayStatus.Open : RopewayStatus.Closed;
        }

        void Rebuild()
        {
            EntityManager em = EntityManager;
            var g = new TransitGraph();
            m_Lines.Clear();
            m_Snowmade.Clear();
            foreach ((Entity e, CableCarLine line) in RopewayEditor.Lines(em))
            {
                RopewayType type = RopewayCatalog.Type(line.TypeId);
                if (type == null || !type.Travellers)
                {
                    continue; // a drag lift or magic carpet carries skiers, not travellers (#426)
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
                if (type.IsSkiLift && SnowmakingNear(em, e))
                {
                    m_Snowmade.Add(line.Number);
                }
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
            // Grooming the ski runs and keeping their snowmaking (#426).
            budget.SetRecurring(SkiRunsUpkeepId, Translations.Mark("Ski runs"), SkiRunEditor.MonthlyUpkeepCents(EntityManager));
        }

        /// <summary>The cable cars of a world, or null when it has none.</summary>
        public static RopewaySystem Of(World world) => world?.GetExistingSystemManaged<RopewaySystem>();
    }
}
