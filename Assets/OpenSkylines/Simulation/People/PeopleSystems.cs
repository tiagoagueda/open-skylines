using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// The population simulation: households and their people. Runs in the
    /// tick after the commands, in this order:
    /// <list type="number">
    /// <item><see cref="PeopleCalendarSystem"/>: closes a month or year in the statistics.</item>
    /// <item><see cref="LifeCycleSystem"/> (daily): births, deaths, school, retirement.</item>
    /// <item><see cref="HousingMarketSystem"/> (when buildings change): the zoned homes and who lives in them.</item>
    /// <item><see cref="HouseholdMonthSystem"/> (monthly): jobs, money, moving in, out and within.</item>
    /// <item><see cref="DayPlanSystem"/> (daily): every household plans its trips.</item>
    /// <item><see cref="PopulationStatsSystem"/> (daily): recounts the population.</item>
    /// <item><see cref="TripDispatchSystem"/> (every tick): hands due trips to traffic.</item>
    /// <item>TransitDemandSystem (every tick): chooses each trip's mode; public transport trips ride.</item>
    /// <item><see cref="HouseholdTrafficSystem"/> (every tick): walking, cycling and car trips go into traffic as agents.</item>
    /// <item><see cref="TripStandInSystem"/> (every tick): settles what traffic could not carry; <see cref="TripOutcomeSystem"/>.</item>
    /// </list>
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public partial class PeopleSystemGroup : ComponentSystemGroup
    {
    }

    /// <summary>The people singleton: settings, ids, statistics, the trip exchange and their buffers.</summary>
    public struct PeopleSingleton : IComponentData
    {
    }

    public static class PeopleWorld
    {
        /// <summary>Creates the people singleton if the world has none.</summary>
        public static Entity Ensure(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(PeopleSingleton));
            if (query.TryGetSingletonEntity<PeopleSingleton>(out Entity existing))
            {
                return existing;
            }

            Entity e = em.CreateEntity(typeof(PeopleSingleton), typeof(PeopleSettings), typeof(PeopleIds), typeof(PopulationStats), typeof(TripExchange));
            em.SetName(e, "People"); // i18n-ignore: entity name for the debugger
            em.SetComponentData(e, PeopleSettings.Default);
            em.SetComponentData(e, new PeopleIds { NextHouseholdId = 1 });
            em.SetComponentData(e, new TripExchange { SampleEvery = 1 });
            em.AddBuffer<ScheduledTrip>(e);
            em.AddBuffer<TripRequest>(e);
            em.AddBuffer<TripOutcome>(e);
            em.AddBuffer<PopulationMonth>(e);
            em.AddBuffer<DisplacedHousehold>(e);
            DynamicBuffer<AgePyramidBand> pyramid = em.AddBuffer<AgePyramidBand>(e);
            pyramid.ResizeUninitialized(AgePyramidBand.Count);
            for (int i = 0; i < AgePyramidBand.Count; i++)
            {
                pyramid[i] = default;
            }

            return e;
        }
    }

    /// <summary>Closes the month and the year in the statistics before anything else of the new day happens.</summary>
    [UpdateInGroup(typeof(PeopleSystemGroup), OrderFirst = true)]
    public partial struct PeopleCalendarSystem : ISystem
    {
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<SimClock>();
            PeopleWorld.Ensure(state.EntityManager);
        }

        public void OnUpdate(ref SystemState state)
        {
            // Households belong to the economy while one runs (it pays wages and hires).
            bool economy = Core.Economy.EconomySession.Current != null;
            if (economy && !(Core.Economy.EconomySession.Services.Households is HouseholdDirectory))
            {
                Core.Economy.EconomySession.Services.Households = PeopleEconomy.Connect(state.World);
            }
            else if (!economy && PeopleEconomy.External)
            {
                PeopleEconomy.Disconnect();
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewMonth)
            {
                return;
            }

            RefRW<PopulationStats> stats = SystemAPI.GetSingletonRW<PopulationStats>();
            DynamicBuffer<PopulationMonth> history = SystemAPI.GetSingletonBuffer<PopulationMonth>();
            ref PopulationStats s = ref stats.ValueRW;
            history.Add(new PopulationMonth
            {
                Month = (int)GameCalendar.MonthNumber(clock.PreviousCalendarMs),
                Residents = s.Residents,
                Households = s.Households,
                Births = s.BirthsThisMonth,
                Deaths = s.DeathsThisMonth,
                Arrivals = s.ArrivalsThisMonth,
                Departures = s.DeparturesThisMonth,
                Workers = s.Workers,
                JobSeekers = s.JobSeekers,
            });
            if (history.Length > PopulationMonth.Kept)
            {
                history.RemoveRange(0, history.Length - PopulationMonth.Kept);
            }

            s.BirthsThisMonth = s.DeathsThisMonth = s.ArrivalsThisMonth = s.DeparturesThisMonth = 0;
            s.HouseholdsArrivedThisMonth = s.HouseholdsLeftThisMonth = 0;
            if (clock.StartedNewYear)
            {
                s.BirthsThisYear = s.DeathsThisYear = s.ArrivalsThisYear = s.DeparturesThisYear = 0;
            }
        }
    }

    /// <summary>
    /// Every calendar day, every person may die, give birth, start school,
    /// finish it, graduate or retire, each drawn from their own seeded random
    /// stream in a parallel Burst job. The consequences that touch other
    /// systems (giving a job back, an empty home) are handled afterwards on the
    /// main thread, in a fixed order.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(PeopleCalendarSystem))]
    public partial class LifeCycleSystem : SystemBase
    {
        EntityQuery m_Households;

        /// <summary>Today's deaths, in event order, with their homes: the deathcare system's hearses collect them (issue #291).</summary>
        public readonly System.Collections.Generic.List<LifeEvent> DeathsToday = new System.Collections.Generic.List<LifeEvent>();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();
            m_Households = GetEntityQuery(ComponentType.ReadWrite<Household>(), ComponentType.ReadWrite<Person>());
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay)
            {
                return;
            }

            // A heat wave or hard frost today raises deaths, almost all among the old (issue #339).
            PeopleSettings settings = SystemAPI.GetSingleton<PeopleSettings>();
            if (Core.Sky.WeatherOutlook.TryForDay(EntityManager, clock.DayNumber, clock.WorldSeed, out Core.Sky.WeatherState outlook))
            {
                // Felt where people live: the heat island (#116) makes a heat wave worse and a frost milder.
                float island = OpenSkylines.Simulation.Zoning.HeatIslandSession.HomesDegreesNow(EntityManager) * Core.Terrain.Layers.HeatIsland.WeatherFactor(outlook);
                outlook = Core.Terrain.Layers.HeatIsland.Warmer(outlook, island);
                settings.MortalityPercent = settings.MortalityPercent * Core.Sky.WeatherEffects.HeatColdMortalityPercent(outlook) / 100;
            }

            DeathsToday.Clear();
            var events = new NativeQueue<LifeEvent>(Allocator.TempJob);
            new LifeCycleJob
            {
                Today = (int)clock.DayNumber,
                Seed = clock.WorldSeed,
                Settings = settings,
                Events = events.AsParallelWriter(),
            }.ScheduleParallel(m_Households, Dependency).Complete();

            NativeArray<LifeEvent> list = events.ToArray(Allocator.Temp);
            events.Dispose();
            list.Sort(new LifeEventOrder());

            RefRW<PopulationStats> stats = SystemAPI.GetSingletonRW<PopulationStats>();
            foreach (LifeEvent e in list)
            {
                switch (e.Kind)
                {
                    case LifeEventKind.Death:
                        stats.ValueRW.DeathsThisMonth++;
                        stats.ValueRW.DeathsThisYear++;
                        DeathsToday.Add(e);
                        if (e.JobId >= 0) CityMarkets.Jobs.Release(e.JobId, e.PersonId);
                        break;
                    case LifeEventKind.Birth:
                        stats.ValueRW.BirthsThisMonth++;
                        stats.ValueRW.BirthsThisYear++;
                        break;
                    case LifeEventKind.Retired:
                        if (e.JobId >= 0) CityMarkets.Jobs.Release(e.JobId, e.PersonId);
                        break;
                }
            }

            list.Dispose();
            HouseholdOps.RemoveEmptyHouseholds(EntityManager);
        }

        [BurstCompile]
        partial struct LifeCycleJob : IJobEntity
        {
            public int Today;
            public uint Seed;
            public PeopleSettings Settings;
            public NativeQueue<LifeEvent>.ParallelWriter Events;

            void Execute(ref Household household, DynamicBuffer<Person> members) =>
                LifeCycle.StepDay(ref household, members, Today, Seed, Settings, Events);
        }

        struct LifeEventOrder : System.Collections.Generic.IComparer<LifeEvent>
        {
            public int Compare(LifeEvent a, LifeEvent b)
            {
                int c = a.HouseholdId.CompareTo(b.HouseholdId);
                if (c != 0) return c;
                c = a.PersonId.CompareTo(b.PersonId);
                return c != 0 ? c : ((int)a.Kind).CompareTo((int)b.Kind);
            }
        }
    }

    /// <summary>
    /// Every morning each household plans its day (parallel Burst job), and
    /// the trips are sorted into one schedule by departure time.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(HouseholdMonthSystem))]
    public partial class DayPlanSystem : SystemBase
    {
        EntityQuery m_Households;

        /// <summary>Today's shops, restaurants and bars and the visits planned to each (issue #297); not saved.</summary>
        public Core.Economy.TripVenues Venues { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();
            m_Households = GetEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay)
            {
                return;
            }

            EntityManager em = EntityManager;
            Entity singleton = SystemAPI.GetSingletonEntity<PeopleSingleton>();
            TripExchange exchange = em.GetComponentData<TripExchange>(singleton);
            int sampleEvery = DayPlanner.SampleEvery(clock.Pace);

            // The epidemic response (issue #353): shut schools are a holiday every day; a lockdown keeps people in.
            Core.Services.EpidemicResponse response = OpenSkylines.Simulation.Services.DiseaseSystem.Of(World)?.Response ?? Core.Services.EpidemicResponse.None;
            var trips = new NativeQueue<TripRequest>(Allocator.TempJob);
            new PlanJob
            {
                Day = (int)clock.DayNumber,
                Seed = clock.WorldSeed,
                SampleEvery = sampleEvery,
                Calendar = CalendarUnder(SchoolCalendar.Current, response),
                Holiday = PublicHolidayCalendar.Current.At((int)clock.DayNumber),
                Trips = trips.AsParallelWriter(),
            }.ScheduleParallel(m_Households, Dependency).Complete();

            NativeArray<TripRequest> planned = trips.ToArray(Allocator.Temp);
            trips.Dispose();
            int shoppingPercent = Core.Services.EpidemicRules.ShoppingTripPercent(response);
            int leisurePercent = Core.Services.EpidemicRules.LeisureTripPercent(response);
            if (Core.Sky.WeatherOutlook.TryForDay(em, clock.DayNumber, clock.WorldSeed, out Core.Sky.WeatherState outlook))
            {
                shoppingPercent = shoppingPercent * Core.Sky.WeatherEffects.ShoppingTripPercent(outlook) / 100;
                leisurePercent = leisurePercent * Core.Sky.WeatherEffects.LeisureTripPercent(outlook) / 100;
            }

            planned = KeepForWeather(planned, (int)clock.DayNumber, clock.WorldSeed, shoppingPercent, leisurePercent);
            planned = KeepForLockdown(planned, (int)clock.DayNumber, clock.WorldSeed, Core.Services.EpidemicRules.WorkTripPercent(response));

            // The ill stay at home (issue #290): no work, school, shopping or outings today.
            planned = KeepForIllness(planned, OpenSkylines.Simulation.Services.DiseaseSession.Ill);

            // Households evacuated (issue #358) make no trips of their own while away.
            planned = KeepForEvacuation(planned, EvacuationSystem.Of(World));

            // Shopping and going out go to the economy's shops, restaurants and
            // bars open at the time (issue #297), in schedule order so the
            // picks never depend on job order; without any, the household's places.
            planned.Sort(new DayPlanner.DepartureOrder());
            Venues = Core.Economy.TripVenues.From(Core.Economy.EconomySession.Current);
            TripDestinations.Resolve(planned, Venues, clock.WorldSeed);

            // Some daytime outings go to see one of the city's viewpoints instead of the park (issue #790).
            if (ViewpointSession.Current.All.Count > 0)
            {
                ViewpointVisits.Resolve(planned, ViewpointStreets.Reachable(em), clock.WorldSeed);
            }

            // Trips planned yesterday for after midnight (home from a night out
            // or a late shift, issue #272) are not sent yet: they join today's.
            DynamicBuffer<ScheduledTrip> schedule = em.GetBuffer<ScheduledTrip>(singleton);
            long dayStartMs = clock.DayNumber * GameCalendar.MsPerDay;
            var list = new NativeList<TripRequest>(planned.Length + 16, Allocator.Temp);
            for (int i = math.max(0, exchange.Cursor); i < schedule.Length; i++)
            {
                if (schedule[i].Trip.DepartCalendarMs >= dayStartMs)
                {
                    list.Add(schedule[i].Trip);
                }
            }

            list.AddRange(planned);
            planned.Dispose();
            list.Sort(new DayPlanner.DepartureOrder());

            schedule.Clear();
            schedule.ResizeUninitialized(list.Length);
            ulong dayBits = (ulong)(uint)(int)clock.DayNumber << 32;
            long nextDayMs = dayStartMs + GameCalendar.MsPerDay;
            int plannedToday = 0;
            for (int i = 0; i < list.Length; i++)
            {
                TripRequest t = list[i];
                t.TripId = dayBits | (uint)i;
                // Counted on the day they leave: those after midnight count tomorrow.
                if (t.DepartCalendarMs < nextDayMs) plannedToday += t.Weight;
                schedule[i] = new ScheduledTrip { Trip = t };
            }

            list.Dispose();
            exchange.Cursor = 0;
            exchange.SampleEvery = sampleEvery;
            exchange.PlannedToday = plannedToday;
            exchange.RequestedToday = 0;
            exchange.CompletedToday = 0;
            exchange.TravelSecondsToday = 0;
            em.SetComponentData(singleton, exchange);
        }

        /// <summary>Random stream of the weather's say in shopping and going out.</summary>
        public const uint WeatherStreamId = 0x50454F0Eu;

        /// <summary>
        /// The day's weather keeps some people in (issue #339): each person's
        /// shopping trip goes ahead with <paramref name="shoppingPercent"/>
        /// chance and their outing with <paramref name="leisurePercent"/>
        /// (<c>WeatherEffects.ShoppingTripPercent</c>, <c>LeisureTripPercent</c>),
        /// and the trip home goes with the trip out (the same draw, keyed by the
        /// person, the day and what they went for). Other trips are kept.
        /// Disposes <paramref name="planned"/> and returns the kept trips, in
        /// the same order.
        /// </summary>
        public static NativeArray<TripRequest> KeepForWeather(NativeArray<TripRequest> planned, int day, uint worldSeed, int shoppingPercent, int leisurePercent)
        {
            if (shoppingPercent >= 100 && leisurePercent >= 100)
            {
                return planned;
            }

            var kept = new NativeList<TripRequest>(planned.Length, Allocator.Temp);
            for (int i = 0; i < planned.Length; i++)
            {
                TripRequest t = planned[i];
                PlaceKind kind = t.Purpose == TripPurpose.Home ? t.From.Kind : t.To.Kind;
                bool shopping = kind == PlaceKind.Shops && (t.Purpose == TripPurpose.Shopping || t.Purpose == TripPurpose.Home);
                bool leisure = kind == PlaceKind.Leisure && (t.Purpose == TripPurpose.Leisure || t.Purpose == TripPurpose.Home);
                if (shopping || leisure)
                {
                    int percent = shopping ? shoppingPercent : leisurePercent;
                    ulong key = t.PersonId ^ ((ulong)(shopping ? 1 : 2) << 60);
                    if (SimRandom.ForKey(worldSeed, WeatherStreamId, day, key).NextInt(0, 100) >= percent)
                    {
                        continue;
                    }
                }

                kept.Add(t);
            }

            planned.Dispose();
            NativeArray<TripRequest> result = kept.ToArray(Allocator.Temp);
            kept.Dispose();
            return result;
        }

        /// <summary>
        /// Drops every trip of the people in <paramref name="ill"/> (issue #290,
        /// <c>DiseaseSession.IllToday</c>): they stay home. Children an ill
        /// parent would have taken to school stay home with them. Disposes
        /// <paramref name="planned"/> when anything is dropped and returns the
        /// kept trips, in the same order.
        /// </summary>
        /// <summary>Drops the planned trips of households away under an evacuation order (issue #358, <see cref="EvacuationSystem"/>).</summary>
        public static NativeArray<TripRequest> KeepForEvacuation(NativeArray<TripRequest> planned, EvacuationLedger evacuation)
        {
            if (evacuation == null || evacuation.EvacueeCount == 0)
            {
                return planned;
            }

            var kept = new NativeList<TripRequest>(planned.Length, Allocator.Temp);
            for (int i = 0; i < planned.Length; i++)
            {
                if (!evacuation.IsEvacuating(planned[i].HouseholdId)) kept.Add(planned[i]);
            }

            planned.Dispose();
            NativeArray<TripRequest> result = kept.ToArray(Allocator.Temp);
            kept.Dispose();
            return result;
        }

        public static NativeArray<TripRequest> KeepForIllness(NativeArray<TripRequest> planned, System.Collections.Generic.HashSet<ulong> ill)
        {
            if (ill == null || ill.Count == 0)
            {
                return planned;
            }

            var kept = new NativeList<TripRequest>(planned.Length, Allocator.Temp);
            for (int i = 0; i < planned.Length; i++)
            {
                if (!ill.Contains(planned[i].PersonId)) kept.Add(planned[i]);
            }

            planned.Dispose();
            NativeArray<TripRequest> result = kept.ToArray(Allocator.Temp);
            kept.Dispose();
            return result;
        }

        /// <summary>The school calendar under an epidemic response (issue #353): every day a school holiday while the schools are shut; day care stays open for key workers.</summary>
        public static SchoolCalendar CalendarUnder(SchoolCalendar calendar, Core.Services.EpidemicResponse response)
        {
            if (!Core.Services.EpidemicRules.SchoolsShut(response)) return calendar;
            calendar.School.Clear();
            calendar.School.Add(HolidayPeriod.Dates(1, 1, 12, 31));
            return calendar;
        }

        /// <summary>Random stream of who works from home in a lockdown.</summary>
        public const uint LockdownStreamId = 0x50454F0Fu;

        /// <summary>
        /// A lockdown keeps workers at home (issue #353): each person's
        /// journeys to work and back go ahead with <paramref name="workPercent"/>
        /// chance (one draw by person and day); those who also take children to
        /// day care keep their round. Disposes <paramref name="planned"/> when
        /// anything is dropped and returns the kept trips, in the same order.
        /// </summary>
        public static NativeArray<TripRequest> KeepForLockdown(NativeArray<TripRequest> planned, int day, uint worldSeed, int workPercent)
        {
            if (workPercent >= 100)
            {
                return planned;
            }

            var escorts = new System.Collections.Generic.HashSet<ulong>();
            for (int i = 0; i < planned.Length; i++)
            {
                if (planned[i].Purpose == TripPurpose.Escort) escorts.Add(planned[i].PersonId);
            }

            var kept = new NativeList<TripRequest>(planned.Length, Allocator.Temp);
            for (int i = 0; i < planned.Length; i++)
            {
                TripRequest t = planned[i];
                bool work = t.Purpose == TripPurpose.Work || t.From.Kind == PlaceKind.Work;
                if (work && !escorts.Contains(t.PersonId)
                    && SimRandom.ForKey(worldSeed, LockdownStreamId, day, t.PersonId).NextInt(0, 100) >= workPercent)
                {
                    continue;
                }

                kept.Add(t);
            }

            planned.Dispose();
            NativeArray<TripRequest> result = kept.ToArray(Allocator.Temp);
            kept.Dispose();
            return result;
        }

        [BurstCompile]
        partial struct PlanJob : IJobEntity
        {
            public int Day;
            public uint Seed;
            public int SampleEvery;
            public SchoolCalendar Calendar;
            public HolidayDay Holiday;
            public NativeQueue<TripRequest>.ParallelWriter Trips;

            void Execute(Entity entity, in Household household, in DynamicBuffer<Person> members) =>
                DayPlanner.Plan(entity, household, members.AsNativeArray(), Day, Seed, SampleEvery, Calendar, Holiday, Trips);
        }
    }

    /// <summary>
    /// Every tick, hands the trips whose departure time has come to traffic by
    /// appending them to the <see cref="TripRequest"/> buffer. Trips of
    /// households that left in the meantime are dropped; those of people from
    /// outside (<see cref="OutsideVisitorSystem"/>) always go.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(PopulationStatsSystem))]
    public partial struct TripDispatchSystem : ISystem
    {
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<SimClock>();
            state.RequireForUpdate<PeopleSingleton>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            long now = SystemAPI.GetSingleton<SimClock>().CalendarMs;
            Entity singleton = SystemAPI.GetSingletonEntity<PeopleSingleton>();
            RefRW<TripExchange> exchange = SystemAPI.GetComponentRW<TripExchange>(singleton);
            DynamicBuffer<ScheduledTrip> schedule = SystemAPI.GetBuffer<ScheduledTrip>(singleton);
            int cursor = exchange.ValueRO.Cursor;
            if (cursor >= schedule.Length || schedule[cursor].Trip.DepartCalendarMs > now)
            {
                return;
            }

            DynamicBuffer<TripRequest> outbox = SystemAPI.GetBuffer<TripRequest>(singleton);
            ComponentLookup<Household> households = SystemAPI.GetComponentLookup<Household>(true);
            while (cursor < schedule.Length && schedule[cursor].Trip.DepartCalendarMs <= now)
            {
                TripRequest trip = schedule[cursor].Trip;
                cursor++;
                // People from outside (issue #212) have no household here: their trips always go.
                if ((households.TryGetComponent(trip.Household, out Household h) && h.Id == trip.HouseholdId)
                    || OutsideVisitors.IsOutsideTrip(trip.HouseholdId, trip.PersonId))
                {
                    outbox.Add(trip);
                    exchange.ValueRW.RequestedToday++;
                }
            }

            exchange.ValueRW.Cursor = cursor;
        }
    }

    /// <summary>
    /// Stands in for traffic where it can't carry a trip (no roads yet, no road
    /// near either end, no route, or public transport not ridden): every trip
    /// still requested arrives at once, with a travel time from the distance.
    /// <see cref="HouseholdTrafficSystem"/> runs first and takes the trips
    /// traffic carries. Does nothing while <see cref="TripExchange.ExternalTraffic"/> is set.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(TripDispatchSystem))]
    public partial struct TripStandInSystem : ISystem
    {
        public void OnCreate(ref SystemState state) => state.RequireForUpdate<PeopleSingleton>();

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            Entity singleton = SystemAPI.GetSingletonEntity<PeopleSingleton>();
            if (SystemAPI.GetComponent<TripExchange>(singleton).ExternalTraffic != 0)
            {
                return;
            }

            DynamicBuffer<TripRequest> outbox = SystemAPI.GetBuffer<TripRequest>(singleton);
            if (outbox.Length == 0)
            {
                return;
            }

            DynamicBuffer<TripOutcome> inbox = SystemAPI.GetBuffer<TripOutcome>(singleton);
            for (int i = 0; i < outbox.Length; i++)
            {
                TripRequest t = outbox[i];
                float metres = Unity.Mathematics.math.distance(t.From.Position, t.To.Position);
                bool car = t.CarAvailable != 0 && metres > 1500f;

                // Mode choice (TransitDemandSystem) may have decided already; otherwise a rule of thumb.
                TravelMode mode = t.Mode != TravelMode.None ? t.Mode : car ? TravelMode.Car : metres < 1500f ? TravelMode.Walk : TravelMode.PublicTransport;
                inbox.Add(new TripOutcome
                {
                    TripId = t.TripId,
                    Household = t.Household,
                    HouseholdId = t.HouseholdId,
                    PersonId = t.PersonId,
                    Purpose = t.Purpose,
                    Mode = mode,
                    TravelSeconds = t.Mode != TravelMode.None ? DayPlanner.EstimateTravelSeconds(metres, mode) : DayPlanner.EstimateTravelSeconds(metres, car),
                    Arrived = 1,
                    Weight = t.Weight,
                });
            }

            outbox.Clear();
        }
    }

    /// <summary>
    /// Reads what traffic reports back: commute times feed each household's
    /// satisfaction, and the day's travel statistics.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup), OrderLast = true)]
    public partial struct TripOutcomeSystem : ISystem
    {
        public void OnCreate(ref SystemState state) => state.RequireForUpdate<PeopleSingleton>();

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            Entity singleton = SystemAPI.GetSingletonEntity<PeopleSingleton>();
            DynamicBuffer<TripOutcome> inbox = SystemAPI.GetBuffer<TripOutcome>(singleton);
            if (inbox.Length == 0)
            {
                return;
            }

            RefRW<TripExchange> exchange = SystemAPI.GetComponentRW<TripExchange>(singleton);
            ComponentLookup<Household> households = SystemAPI.GetComponentLookup<Household>();
            for (int i = 0; i < inbox.Length; i++)
            {
                TripOutcome o = inbox[i];

                // Statistics count the real trips a sampled one stands for; the
                // household's commute below is agent-level and counts it once.
                int weight = TripSampling.WeightOf(o.Weight, exchange.ValueRO.SampleEvery);
                TripSampling.Count(ref exchange.ValueRW.CompletedToday, ref exchange.ValueRW.TravelSecondsToday, o.TravelSeconds, weight);
                // A part split off a trip (TripSampling.SplitOff, issue #541) is not the person's commute a second time.
                bool commute = (o.Purpose == TripPurpose.Work || o.Purpose == TripPurpose.School) && !TripSampling.IsSplitOff(o.TripId);
                if (!commute || !households.TryGetComponent(o.Household, out Household h) || h.Id != o.HouseholdId)
                {
                    continue;
                }

                // Moving average over roughly the last ten commutes.
                int minutes = o.Arrived != 0 ? o.TravelSeconds / 60 : 120;
                h.CommuteMinutes = (ushort)(h.CommuteMinutes == 0 ? minutes : (h.CommuteMinutes * 9 + minutes) / 10);
                households[o.Household] = h;
            }

            inbox.Clear();
        }
    }
}
