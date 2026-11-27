using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>Singleton holding the world's <see cref="SportsEventLog"/> (issue #295).</summary>
    public sealed class SportsEventState : IComponentData
    {
        public SportsEventLog Log = new SportsEventLog();
    }

    /// <summary>
    /// Sports events (issue #295, docs/design/SERVICES.md "Sports venues and
    /// events"). Each new day, right after households plan theirs
    /// (<see cref="DayPlanSystem"/>) and before trips are handed out, every
    /// open venue whose service type lists <c>events</c> holds those that fall
    /// on the day (<see cref="SportsEvents.IsHeld"/>):
    /// <list type="number">
    /// <item>the residents aged 12 and over in its catchment are counted; the
    /// event draws its share of them (cut by the weather if open air and by
    /// staffing), within its seats, and fans from outside take theirs;</item>
    /// <item>who of the city goes is drawn among those not away from home at
    /// the time (<see cref="SportsEvents.Choose"/>; one event a day each);</item>
    /// <item>each goes as a leisure trip to the venue before kick-off and a
    /// trip home after the final whistle, merged into the day's schedule, so
    /// crowds drive, park and walk through traffic like any other trip
    /// (sampled at faster paces like every other trip);</item>
    /// <item>tickets come in and the day's cost goes out on the budget, line
    /// <c>events:&lt;category&gt;</c>; the event goes into the log.</item>
    /// </list>
    /// Deterministic (households in id order, draws keyed by seed, venue, day
    /// and person), and saved: the trips with the day's schedule, the log in
    /// <c>services.events</c>.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(DayPlanSystem))]
    [UpdateBefore(typeof(TripDispatchSystem))]
    public partial class SportsEventSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay) return;
            CompleteDependency();
            RunDay(EntityManager, clock);
        }

        /// <summary>The world's event log.</summary>
        public static SportsEventLog Log(EntityManager em) => State(em).Log;

        internal static void Replace(EntityManager em, SportsEventLog log) => State(em).Log = log ?? new SportsEventLog();

        static SportsEventState State(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(SportsEventState));
            if (!q.IsEmpty) return em.GetComponentData<SportsEventState>(q.GetSingletonEntity());
            Entity e = em.CreateEntity();
            em.SetName(e, "SportsEvents"); // i18n-ignore: entity name for the debugger
            var state = new SportsEventState();
            em.AddComponentData(e, state);
            return state;
        }

        struct Fan
        {
            public Entity Household;
            public Household Home;
            public ulong PersonId;
        }

        /// <summary>Holds the day's events: public so tests can run a day. Returns the events held.</summary>
        public static List<SportsEventRecord> RunDay(EntityManager em, in SimClock clock)
        {
            var held = new List<SportsEventRecord>();
            SportsEventLog log = Log(em);
            int day = (int)clock.DayNumber;
            if (log.LastDay >= day) return held;
            log.LastDay = day;

            // The venues holding something today, by id.
            var today = new List<(ServiceBuilding building, ServiceType type, int spec)>();
            foreach (ServiceBuilding b in ServiceBuildings.All(em))
            {
                if (!b.Open || b.StaffingBp <= 0) continue;
                ServiceType type = ServiceRegistry.Current.Find(b.TypeKey);
                if (type == null) continue;
                for (int s = 0; s < type.Events.Count; s++)
                {
                    if (SportsEvents.IsHeld(type.Events[s], b.Id, b.BuiltDay, day)) today.Add((b, type, s));
                }
            }

            if (today.Count == 0) return held;

            using EntityQuery pq = em.CreateEntityQuery(typeof(PeopleSingleton));
            if (!pq.TryGetSingletonEntity<PeopleSingleton>(out Entity people)) return held;
            TripExchange exchange = em.GetComponentData<TripExchange>(people);
            int sampleEvery = math.max(1, exchange.SampleEvery);
            long dayStart = (long)day * GameCalendar.MsPerDay;

            // Who is away from home when: from the day's schedule (trips out until the trip home).
            var away = new Dictionary<ulong, List<(long from, long to)>>();
            var open = new Dictionary<ulong, long>();
            DynamicBuffer<ScheduledTrip> schedule = em.GetBuffer<ScheduledTrip>(people);
            for (int i = math.max(0, exchange.Cursor); i < schedule.Length; i++)
            {
                TripRequest t = schedule[i].Trip;
                if (t.Purpose == TripPurpose.Home)
                {
                    long from = open.TryGetValue(t.PersonId, out long o) ? o : long.MinValue;
                    open.Remove(t.PersonId);
                    AddAway(away, t.PersonId, from, t.DepartCalendarMs);
                }
                else if (!open.ContainsKey(t.PersonId))
                {
                    open[t.PersonId] = t.DepartCalendarMs;
                }
            }

            foreach (KeyValuePair<ulong, long> kv in open) AddAway(away, kv.Key, kv.Value, long.MaxValue);

            // Everyone who might go, households in id order.
            var fans = new List<Fan>();
            using (NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp))
            {
                foreach (Entity e in households)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.IsHomeless) continue;
                    DynamicBuffer<Person> members = em.GetBuffer<Person>(e);
                    for (int i = 0; i < members.Length; i++)
                    {
                        if (Demography.AgeOn(members[i].BirthDay, day) >= SportsEvents.MinAge)
                            fans.Add(new Fan { Household = e, Home = h, PersonId = members[i].Id });
                    }
                }
            }

            int weatherPercent = 100;
            if (Core.Sky.WeatherOutlook.TryForDay(em, day, clock.WorldSeed, out Core.Sky.WeatherState outlook))
                weatherPercent = Core.Sky.WeatherEffects.LeisureTripPercent(outlook);

            var going = new HashSet<ulong>();
            var added = new List<TripRequest>();
            MunicipalBudget budget = EconomySession.Current?.Budget;
            foreach ((ServiceBuilding venue, ServiceType type, int s) in today)
            {
                SportsEventSpec spec = type.Events[s];
                var at = new float3(venue.Position.x, 0f, venue.Position.y);
                long windowFrom = dayStart + (spec.StartMinute - 90) * (long)GameCalendar.MsPerMinute;
                long windowTo = dayStart + (spec.StartMinute + spec.DurationMinutes + 30) * (long)GameCalendar.MsPerMinute;
                int interested = 0;
                var free = new List<ulong>();
                var byId = new Dictionary<ulong, Fan>();
                foreach (Fan f in fans)
                {
                    if (spec.CatchmentMetres > 0 && math.distance(f.Home.HomePosition.xz, venue.Position) > spec.CatchmentMetres) continue;
                    interested++;
                    if (going.Contains(f.PersonId) || Busy(away, f.PersonId, windowFrom, windowTo)) continue;
                    free.Add(f.PersonId);
                    byId[f.PersonId] = f;
                }

                SportsAttendance want = SportsEvents.Attendance(spec, interested, venue.StaffingBp, weatherPercent);
                List<ulong> chosen = SportsEvents.Choose(free, want.Residents, clock.WorldSeed, venue.Id, day, s);
                int trips = 0;
                foreach (ulong id in chosen)
                {
                    going.Add(id);
                    ulong draw = SportsEvents.Draw(clock.WorldSeed, venue.Id, day, s, id);
                    if (!SportsEvents.Sampled(draw, sampleEvery)) continue;
                    Fan f = byId[id];
                    bool car = f.Home.Cars > 0;
                    var home = new PlaceRef(PlaceKind.Home, f.Home.HomeId, f.Home.HomePosition);
                    var place = new PlaceRef(PlaceKind.Leisure, venue.Id, at);
                    int travel = DayPlanner.EstimateTravelSeconds(math.distance(f.Home.HomePosition, at), car);
                    int leave = SportsEvents.LeaveMinute(spec, travel, draw);
                    int back = math.min(SportsEvents.BackMinute(spec, draw), DayPlanner.LatestReturnMinute);
                    added.Add(Trip(f, id, home, place, TripPurpose.Leisure, dayStart + leave * (long)GameCalendar.MsPerMinute, car, sampleEvery));
                    added.Add(Trip(f, id, place, home, TripPurpose.Home, dayStart + back * (long)GameCalendar.MsPerMinute, car, sampleEvery));
                    trips++;
                }

                var record = new SportsEventRecord
                {
                    Day = day,
                    VenueId = venue.Id,
                    TypeId = type.Id,
                    Kind = spec.Kind,
                    Name = spec.Name,
                    StartMinute = spec.StartMinute,
                    Residents = chosen.Count,
                    Visitors = want.Visitors,
                    Trips = trips,
                    TicketCents = (chosen.Count + (long)want.Visitors) * spec.TicketCents,
                    CostCents = spec.CostCents,
                };
                string line = "events:" + type.CategoryId;
                budget?.Receive(line, record.TicketCents);
                budget?.Pay(line, record.CostCents);
                log.Add(record);
                held.Add(record);
            }

            if (added.Count > 0) Merge(em, people, added, day);
            return held;
        }

        static TripRequest Trip(in Fan f, ulong personId, PlaceRef from, PlaceRef to, TripPurpose purpose, long departMs, bool car, int weight) =>
            new TripRequest
            {
                Household = f.Household,
                HouseholdId = f.Home.Id,
                PersonId = personId,
                DepartCalendarMs = departMs,
                From = from,
                To = to,
                Purpose = purpose,
                CarAvailable = (byte)(car ? 1 : 0),
                Weight = (ushort)math.max(1, weight),
            };

        static void AddAway(Dictionary<ulong, List<(long, long)>> away, ulong person, long from, long to)
        {
            if (!away.TryGetValue(person, out List<(long, long)> list)) away[person] = list = new List<(long, long)>();
            list.Add((from, to));
        }

        static bool Busy(Dictionary<ulong, List<(long from, long to)>> away, ulong person, long from, long to)
        {
            if (!away.TryGetValue(person, out List<(long from, long to)> list)) return false;
            foreach ((long a, long b) in list)
            {
                if (a < to && b > from) return true;
            }

            return false;
        }

        /// <summary>Puts the event trips into the day's schedule, in departure order, numbered again as <see cref="DayPlanSystem"/> numbers them.</summary>
        static void Merge(EntityManager em, Entity people, List<TripRequest> added, int day)
        {
            TripExchange exchange = em.GetComponentData<TripExchange>(people);
            DynamicBuffer<ScheduledTrip> schedule = em.GetBuffer<ScheduledTrip>(people);
            int cursor = math.clamp(exchange.Cursor, 0, schedule.Length);
            var list = new NativeList<TripRequest>(schedule.Length - cursor + added.Count, Allocator.Temp);
            for (int i = cursor; i < schedule.Length; i++) list.Add(schedule[i].Trip);
            long nextDayMs = ((long)day + 1) * GameCalendar.MsPerDay;
            foreach (TripRequest t in added)
            {
                list.Add(t);
                if (t.DepartCalendarMs < nextDayMs) exchange.PlannedToday += t.Weight;
            }

            list.Sort(new DayPlanner.DepartureOrder());
            schedule.Clear();
            schedule.ResizeUninitialized(list.Length);
            ulong dayBits = (ulong)(uint)day << 32;
            for (int i = 0; i < list.Length; i++)
            {
                TripRequest t = list[i];
                t.TripId = dayBits | (uint)i;
                schedule[i] = new ScheduledTrip { Trip = t };
            }

            list.Dispose();
            exchange.Cursor = 0;
            em.SetComponentData(people, exchange);
        }
    }

    /// <summary>
    /// Saves the sports event log (<see cref="SportsEventLog.Write"/>): totals,
    /// per venue, the latest events and the last day held. The day's event
    /// trips are saved with the people's schedule. A save without it had no
    /// events held.
    /// </summary>
    [SaveSection]
    public sealed class SportsEventSaveSection : SaveSection
    {
        public override string Id => "services.events";
        public override int Version => 1;

        /// <summary>After the service levels (431).</summary>
        public override int Order => 432;

        public override void Write(SaveWriter w) => SportsEventSystem.Log(w.EntityManager).Write(w.Out);

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            SportsEventSystem.Replace(r.EntityManager, SportsEventLog.Read(i));
        }

        public override void ReadMissing(SaveReader r) => SportsEventSystem.Replace(r.EntityManager, new SportsEventLog());
    }
}
