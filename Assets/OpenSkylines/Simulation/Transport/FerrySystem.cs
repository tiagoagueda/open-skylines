using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Ferry lines in service (issue #215): their piers and crossings in the
    /// journey planner's network (<see cref="IPeopleMover"/>, so trips choose
    /// them like any other line), departures at each line's timetable
    /// headway, the car crossings of car ferries for drivers (a car trip
    /// takes the ferry when it beats the road, or there is no road), the
    /// fares of journeys that start on them and of the cars, riders and cars
    /// month by month, the car decks filling hour by hour, and the running
    /// costs in the budget. Vessels are not simulated one by one until boats
    /// are agents (#214): where each is follows from the clock
    /// (<see cref="FerryService.VesselAt"/>). Everything follows the saved
    /// lines and the clock, so it replays the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class FerrySystem : SystemBase, IPeopleMover
    {
        /// <summary>Budget line of the running costs.</summary>
        public const string UpkeepId = "transport.ferries";

        /// <summary>A drive this short needs no road (from the pier's gate to the ramp, say), metres.</summary>
        const float NoRoadNeededMetres = 50f;

        sealed class LineInfo
        {
            public Entity Entity;
            public FerryType Type;
            public Timetable Timetable;
            public List<(float x, float z)> Piers;
            public List<float> SectionMetres;
            public int Headway;
        }

        uint m_Version = uint.MaxValue;
        long m_Minute = -1;
        TransitGraph m_Graph = new TransitGraph();
        readonly Dictionary<int, LineInfo> m_Lines = new Dictionary<int, LineInfo>();
        readonly List<FerryCarCrossing> m_Crossings = new List<FerryCarCrossing>();
        readonly List<FerryCarCrossing> m_Open = new List<FerryCarCrossing>();
        MunicipalBudget m_Budget;
        long m_Upkeep = -1;

        public PeopleMoverKind Kind => PeopleMoverKind.Ferry;

        public TransitGraph Graph
        {
            get
            {
                Keep();
                return m_Graph;
            }
        }

        /// <summary>The car crossings running now (car ferries only).</summary>
        public IReadOnlyList<FerryCarCrossing> CarCrossings
        {
            get
            {
                Keep();
                return m_Crossings;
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

        // The graph follows the lines; the headways follow the timetables and the time of day.
        void Keep()
        {
            EntityManager em = EntityManager;
            uint version = FerryEditor.Version(em);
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

            long minutes = clock.CalendarMs / GameCalendar.MsPerMinute;
            if (minutes == m_Minute)
            {
                return;
            }

            m_Minute = minutes;
            long day = GameCalendar.DayNumber(clock.CalendarMs);
            int minute = (int)((clock.CalendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            ServiceDay serviceDay = Timetable.DayOf((int)day, Core.People.PublicHolidayCalendar.Current.IsHoliday((int)day));
            foreach (LineInfo l in m_Lines.Values)
            {
                l.Headway = l.Timetable.HeadwayAt(serviceDay, minute);
            }

            foreach (TransitGraph.Line gl in m_Graph.Lines)
            {
                gl.HeadwaySeconds = m_Lines.TryGetValue(PeopleMovers.NumberOf(gl.Id), out LineInfo l) ? l.Headway : 0;
            }

            for (int i = 0; i < m_Crossings.Count; i++)
            {
                FerryCarCrossing c = m_Crossings[i];
                c.HeadwaySeconds = m_Lines.TryGetValue(c.Line, out LineInfo l) ? l.Headway : 0;
                m_Crossings[i] = c;
            }
        }

        void Rebuild()
        {
            EntityManager em = EntityManager;
            var g = new TransitGraph();
            m_Lines.Clear();
            m_Crossings.Clear();
            foreach ((Entity e, FerryLine line) in FerryEditor.Lines(em))
            {
                FerryType type = FerryCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                FerryRoute route = FerryEditor.Route(em, e);
                if (route.Piers < 2)
                {
                    continue;
                }

                List<(float x, float z)> piers = FerryEditor.Piers(route);
                var keys = new List<long>();
                for (int p = 0; p < piers.Count; p++)
                {
                    long key = PeopleMovers.StationKey(PeopleMoverKind.Ferry, line.Number, p);
                    keys.Add(key);
                    g.AddStop(key, piers[p].x, piers[p].z);
                }

                var info = new LineInfo
                {
                    Entity = e, Type = type, Timetable = FerryEditor.TimetableOf(em, e, type), Piers = piers, SectionMetres = new List<float>(route.SectionMetres),
                };
                m_Lines[line.Number] = info;
                g.AddLine(FerryService.GraphLine(PeopleMovers.LineId(PeopleMoverKind.Ferry, line.Number), type, keys, info.SectionMetres, 0));
                FerryService.CarCrossings(line.Number, type, piers, info.SectionMetres, 0, m_Crossings, FerryEditor.PierBerths(em, e));
            }

            m_Graph = g;
        }

        public bool Runs(int lineId) =>
            PeopleMovers.KindOf(lineId) == PeopleMoverKind.Ferry && m_Lines.ContainsKey(PeopleMovers.NumberOf(lineId));

        /// <summary>The city runs its ferries itself: the fares are its income.</summary>
        public void ChargeFare(int lineId, long cents)
        {
            if (cents <= 0 || !TryLine(PeopleMovers.NumberOf(lineId), out Entity e))
            {
                return;
            }

            FerryLine line = EntityManager.GetComponentData<FerryLine>(e);
            line.FaresThisMonthCents += cents;
            EntityManager.SetComponentData(e, line);
            EconomySession.Current?.Budget?.Receive(BusService.FareIncomeLine, cents);
        }

        public void CountRiders(int lineId, int riders)
        {
            if (riders <= 0 || !TryLine(PeopleMovers.NumberOf(lineId), out Entity e))
            {
                return;
            }

            FerryLine line = EntityManager.GetComponentData<FerryLine>(e);
            line.RidersThisMonth += riders;
            EntityManager.SetComponentData(e, line);
        }

        bool TryLine(int number, out Entity e)
        {
            e = Entity.Null;
            if (!m_Lines.TryGetValue(number, out LineInfo l) || !EntityManager.Exists(l.Entity))
            {
                return false;
            }

            e = l.Entity;
            return true;
        }

        /// <summary>
        /// The best car trip with a ferry crossing from one point to another, on
        /// the roads as traffic sees them, among the car ferries running now
        /// whose decks still have room this hour; not Ok when there is none.
        /// </summary>
        public FerryCarQuote QuoteCar(float3 from, float3 to, TrafficTravelTimes driving, long valueOfTimeCentsPerHour, long calendarMs)
        {
            Keep();
            if (m_Crossings.Count == 0 || driving == null)
            {
                return new FerryCarQuote { Crossing = -1 };
            }

            long hour = calendarMs / GameCalendar.MsPerHour;
            PortFacilities ports = PortSession.Current;
            m_Open.Clear();
            float direct = math.distance(from.xz, to.xz);
            foreach (FerryCarCrossing c in m_Crossings)
            {
                // Only piers on the way: no drive far out of the way to a ferry (and no road searches for it).
                float detour = math.distance(from.xz, new float2(c.FromX, c.FromZ)) + math.distance(new float2(c.ToX, c.ToZ), to.xz);
                if (detour <= 2f * direct + 3000f && HasRoom(c.Line, hour) && PortHasRoom(ports, c.FromBerth, calendarMs) && PortHasRoom(ports, c.ToBerth, calendarMs))
                {
                    m_Open.Add(c);
                }
            }

            float Drive(float ax, float az, float bx, float bz)
            {
                float dx = bx - ax, dz = bz - az;
                if (dx * dx + dz * dz <= NoRoadNeededMetres * NoRoadNeededMetres)
                {
                    return 0f;
                }

                int s = driving.DriveSeconds(new MapPoint((int)math.round(ax), (int)math.round(az)), new MapPoint((int)math.round(bx), (int)math.round(bz)));
                return s > 0 ? s : -1f;
            }

            return FerryService.BestCarTrip(m_Open, from.x, from.z, to.x, to.z, Drive, valueOfTimeCentsPerHour);
        }

        // Whether a line's car decks have room left this hour.
        bool HasRoom(int number, long hour)
        {
            if (!m_Lines.TryGetValue(number, out LineInfo l) || !EntityManager.Exists(l.Entity))
            {
                return false;
            }

            FerryLine line = EntityManager.GetComponentData<FerryLine>(l.Entity);
            int booked = line.CarHour == hour ? line.CarsThisHour : 0;
            return booked < FerryService.CarsPerHour(l.Type, l.Headway);
        }

        // Whether the linkspan a pier stands at (issue #213) can still roll vehicles on and off this hour; a pier of the line's own always can.
        static bool PortHasRoom(PortFacilities ports, long berth, long nowMs)
        {
            if (berth == 0 || ports == null)
            {
                return true;
            }

            PortBerth? b = ports.Berth(berth);
            PortLine line = b.HasValue ? ports.LineOf(b.Value.FacilityId) : null;
            return line == null || !line.HandlesAll(PortCargo.Vehicles) || ports.Handled(line.Id, PortUnit.Vehicles, nowMs) < line.Capacity(PortCargo.Vehicles);
        }

        // Counts the cars a crossing takes at the ports its piers stand at (their hour's handling, saved with the ports).
        static void TakeAtPort(PortFacilities ports, long berth, int cars, long nowMs)
        {
            if (berth == 0 || ports == null)
            {
                return;
            }

            PortBerth? b = ports.Berth(berth);
            PortLine line = b.HasValue ? ports.LineOf(b.Value.FacilityId) : null;
            if (line != null)
            {
                ports.Take(line.Id, PortCargo.Vehicles, cars, nowMs);
            }
        }

        /// <summary>Books <paramref name="cars"/> cars on a quoted crossing: they fill this hour's decks, count for the month and pay the fare (the city's income).</summary>
        public void TakeCar(in FerryCarQuote quote, int cars, long calendarMs)
        {
            if (!quote.Ok || cars <= 0 || !TryLine(quote.Line, out Entity e))
            {
                return;
            }

            long hour = calendarMs / GameCalendar.MsPerHour;
            FerryLine line = EntityManager.GetComponentData<FerryLine>(e);
            if (line.CarHour != hour)
            {
                line.CarHour = hour;
                line.CarsThisHour = 0;
            }

            long cents = quote.FareCents * cars;
            line.CarsThisHour += cars;
            line.CarsThisMonth += cars;
            line.CarFaresThisMonthCents += cents;
            EntityManager.SetComponentData(e, line);
            PortFacilities ports = PortSession.Current;
            TakeAtPort(ports, quote.FromBerth, cars, calendarMs);
            TakeAtPort(ports, quote.ToBerth, cars, calendarMs);
            if (cents > 0)
            {
                EconomySession.Current?.Budget?.Receive(BusService.FareIncomeLine, cents);
            }
        }

        /// <summary>Vessels a line runs at its busiest, and its timetable's headway now (0: not running).</summary>
        public (int vessels, int headway) Service(int number)
        {
            Keep();
            return m_Lines.TryGetValue(number, out LineInfo l) ? (FerryService.Vessels(l.Type, l.SectionMetres, l.Timetable), l.Headway) : (0, 0);
        }

        // A new calendar month: this month's riders, cars and fares become last month's.
        void RollMonth(long calendarMs)
        {
            EntityManager em = EntityManager;
            using EntityQuery query = em.CreateEntityQuery(typeof(FerryNetwork));
            if (!query.TryGetSingletonEntity<FerryNetwork>(out Entity networkEntity))
            {
                return;
            }

            long month = GameCalendar.MonthNumber(calendarMs);
            FerryNetwork network = em.GetComponentData<FerryNetwork>(networkEntity);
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

            foreach ((Entity e, FerryLine line) in FerryEditor.Lines(em))
            {
                FerryLine l = line;
                l.RidersLastMonth = l.RidersThisMonth;
                l.FaresLastMonthCents = l.FaresThisMonthCents;
                l.CarsLastMonth = l.CarsThisMonth;
                l.CarFaresLastMonthCents = l.CarFaresThisMonthCents;
                l.RidersThisMonth = 0;
                l.FaresThisMonthCents = 0;
                l.CarsThisMonth = 0;
                l.CarFaresThisMonthCents = 0;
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
            m_Upkeep = FerryEditor.MonthlyUpkeepCents(EntityManager);
            budget.SetRecurring(UpkeepId, Translations.Mark("Ferries"), m_Upkeep);
        }

        /// <summary>The ferries of a world, or null when it has none.</summary>
        public static FerrySystem Of(World world) => world?.GetExistingSystemManaged<FerrySystem>();
    }
}
