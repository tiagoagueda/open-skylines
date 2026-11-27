using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// The city's health service (issue #289, docs/design/SERVICES.md "Health"),
    /// on <see cref="HealthCare"/>:
    /// <list type="bullet">
    /// <item>every morning, applies yesterday's outcomes to the people (health
    /// lost for good; the deaths of poorly cared-for emergencies), sends the
    /// patients whose stay is over home, takes stock of the hospitals' beds,
    /// and draws today's emergencies (accidents, illness by age and health,
    /// heat or cold from the weather, issue #339) at times through the day;</item>
    /// <item>every tick, calls an ambulance (<see cref="ServiceDispatcher"/>,
    /// emergency) for each emergency that is due. At the faster paces one in
    /// <see cref="TripSampling.SampleEvery"/> drives; the others take the
    /// month's mean response time.</item>
    /// </list>
    /// Overcrowded hospitals give the homes they serve less healthcare
    /// (<see cref="ServiceCityLife.HealthcareAccess"/>). Saved by <see cref="HealthSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(LifeCycleSystem))]
    [UpdateAfter(typeof(ServiceMonthSystem))]
    public sealed partial class HealthSystem : SystemBase
    {
        /// <summary>Random stream of the daily emergency draws.</summary>
        public const uint StreamId = 0x48454C01u; // "HEL" 1

        AmbulanceHandler m_Handler;
        uint m_BuildingsVersion = uint.MaxValue;
        bool m_KeepHospitals;

        /// <summary>The world's health service.</summary>
        public HealthCare Care { get; } = new HealthCare();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();
            m_Handler = new AmbulanceHandler(Care);

            // Handlers are code: there before the dispatcher's first update, also in a loaded game.
            World.GetOrCreateSystemManaged<ServiceDispatchSystem>().Dispatcher.Handle(HealthRules.AmbulanceCall, m_Handler);
        }

        /// <summary>The health service of a world, or null when it has none.</summary>
        public static HealthCare CareOf(World world) => world?.GetExistingSystemManaged<HealthSystem>()?.Care;

        /// <summary>A game was loaded: the hospitals read with it stand until the buildings next change.</summary>
        internal void Loaded() => m_KeepHospitals = true;

        /// <summary>A game without health state was loaded: start afresh, the hospitals read again at the next update.</summary>
        internal void Reset()
        {
            Care.Clear();
            m_KeepHospitals = false;
            m_BuildingsVersion = uint.MaxValue;
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(World);
            dispatcher?.Handle(HealthRules.AmbulanceCall, m_Handler);

            uint version = ServiceBuildings.Version(EntityManager);
            if (m_KeepHospitals)
            {
                m_KeepHospitals = false;
                m_BuildingsVersion = version;
            }

            if (clock.StartedNewDay)
            {
                CompleteDependency();
                int today = (int)clock.DayNumber;
                if (clock.StartedNewMonth) Care.StartMonth();
                ApplyOutcomes();
                RefreshHospitals();
                m_BuildingsVersion = version;
                Care.Discharge(today);
                Draw(clock, today);
            }
            else if (version != m_BuildingsVersion)
            {
                m_BuildingsVersion = version;
                RefreshHospitals();
            }

            CallDue(clock, dispatcher);
        }

        /// <summary>The hospitals' beds now (their type's, times staffing) and the beds everyone else in their catchment takes.</summary>
        void RefreshHospitals()
        {
            ServiceCoverageMap map = ServiceBuildings.Coverage(EntityManager);
            var list = new List<HospitalBeds>();
            foreach (ServicePoint p in ServiceBuildings.Points(EntityManager))
            {
                ServiceType type = ServiceRegistry.Current.Find(p.TypeKey);
                if (type == null || type.Beds <= 0) continue;
                list.Add(new HospitalBeds
                {
                    Id = p.Id,
                    Beds = HealthRules.BedsOf(type, p.StaffingBp, p.Open),
                    Background = p.Open && type.Demand == ServiceDemand.Residents ? HealthRules.BackgroundInpatients(map.Load(p.Id)) : 0,
                });
            }

            Care.SetHospitals(list);
        }

        /// <summary>Today's emergencies: each person, by their own seeded draw, at a time through the day.</summary>
        void Draw(SimClock clock, int today)
        {
            int heatCold = 100;
            if (Core.Sky.WeatherOutlook.TryForDay(EntityManager, clock.DayNumber, clock.WorldSeed, out Core.Sky.WeatherState outlook))
            {
                heatCold = Core.Sky.WeatherEffects.HeatColdMortalityPercent(outlook);
            }

            int sampleEvery = TripSampling.SampleEvery(clock.Pace);
            long dayStart = clock.DayNumber * GameCalendar.MsPerDay;
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(EntityManager, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = EntityManager.GetComponentData<Household>(e);
                if (h.IsHomeless) continue; // not followed: no home to send an ambulance to
                DynamicBuffer<Person> members = EntityManager.GetBuffer<Person>(e, true);
                for (int i = 0; i < members.Length; i++)
                {
                    Person p = members[i];
                    int age = Demography.AgeOn(p.BirthDay, today);
                    int healthPercent = Demography.HealthMortalityPercent(p.Health, age);
                    Random random = SimRandom.ForKey(clock.WorldSeed, StreamId, today, p.Id);
                    if (random.NextUInt() % 1_000_000u >= (uint)HealthRules.EmergencyPpm(age, healthPercent, heatCold)) continue;
                    EmergencyCause cause = HealthRules.CauseOf(age, healthPercent, heatCold, random.NextUInt());
                    bool critical = random.NextInt(0, 100) < HealthRules.CriticalPercent(cause, age);
                    long due = dayStart + random.NextInt(0, (int)GameCalendar.MsPerDay);
                    uint draw = random.NextUInt();
                    bool dispatch = sampleEvery <= 1 || random.NextInt(0, sampleEvery) == 0;
                    Care.Report(h.Id, p.Id, age, cause, critical, h.HomePosition.x, h.HomePosition.z, due, draw, dispatch);
                }
            }
        }

        /// <summary>Calls an ambulance for every emergency due by now; those not driven are answered by estimate.</summary>
        void CallDue(SimClock clock, ServiceDispatcher dispatcher)
        {
            if (Care.Pending.Count == 0 || Care.Pending[0].DueMs > clock.CalendarMs) return;
            bool fleet = HasFleet();
            foreach (Emergency e in Care.TakeDue(clock.CalendarMs))
            {
                if (dispatcher == null || !e.Dispatch)
                {
                    if (fleet && dispatcher != null) Care.Resolve(e, Care.EstimatedResponseSeconds, 0, true);
                    else Care.Resolve(e, HealthRules.RegionalResponseSeconds, 0, false);
                    continue;
                }

                long job = dispatcher.Call(new ServiceCall
                {
                    Category = HealthRules.HospitalCategory,
                    Kind = HealthRules.AmbulanceCall,
                    X = e.X,
                    Z = e.Z,
                    Emergency = true,
                    Target = e.Id,
                    Amount = 1,
                    ExpiresAfterTicks = (ulong)HealthRules.ExpireSeconds * SimConstants.TicksPerSecond,
                }, clock.Tick);
                Care.Called(e, job);
            }
        }

        /// <summary>Whether any open hospital keeps ambulances.</summary>
        bool HasFleet()
        {
            foreach (ServicePoint p in ServiceBuildings.Points(EntityManager))
            {
                ServiceType type = ServiceRegistry.Current.Find(p.TypeKey);
                if (type?.Vehicles != null && type.CategoryId == HealthRules.HospitalCategory && type.Vehicles.FleetAt(p.StaffingBp, p.Open) > 0) return true;
            }

            return false;
        }

        /// <summary>What the emergencies did: health lost for good, and the deaths (their jobs given back, the statistics counted).</summary>
        void ApplyOutcomes()
        {
            List<HealthOutcome> outcomes = Care.TakeOutcomes();
            if (outcomes.Count == 0) return;
            var byId = new Dictionary<uint, Entity>();
            using (NativeArray<Entity> households = HouseholdOps.SortedHouseholds(EntityManager, Allocator.Temp))
            {
                foreach (Entity e in households) byId[EntityManager.GetComponentData<Household>(e).Id] = e;
            }

            int deaths = 0;
            foreach (HealthOutcome o in outcomes)
            {
                if (!byId.TryGetValue(o.HouseholdId, out Entity e)) continue; // moved away or gone
                DynamicBuffer<Person> members = EntityManager.GetBuffer<Person>(e);
                for (int i = 0; i < members.Length; i++)
                {
                    Person p = members[i];
                    if (p.Id != o.PersonId) continue;
                    if (o.Dies)
                    {
                        if (p.JobId >= 0) CityMarkets.Jobs.Release(p.JobId, p.Id);
                        members.RemoveAt(i);
                        deaths++;
                    }
                    else if (o.HealthLoss > 0)
                    {
                        p.Health = (byte)math.clamp(p.Health - o.HealthLoss, 1, 100);
                        members[i] = p;
                    }

                    break;
                }
            }

            if (deaths == 0) return;
            using (EntityQuery q = EntityManager.CreateEntityQuery(typeof(PopulationStats)))
            {
                if (q.CalculateEntityCount() == 1)
                {
                    Entity statsEntity = q.GetSingletonEntity();
                    PopulationStats stats = EntityManager.GetComponentData<PopulationStats>(statsEntity);
                    stats.DeathsThisMonth += deaths;
                    stats.DeathsThisYear += deaths;
                    EntityManager.SetComponentData(statsEntity, stats);
                }
            }

            HouseholdOps.RemoveEmptyHouseholds(EntityManager);
        }
    }

    /// <summary>
    /// The health service in saved games (<see cref="HealthCare.Write"/>):
    /// emergencies not yet called and those an ambulance is on, the patients in
    /// hospital, outcomes not yet applied, each hospital's beds, the extra
    /// inpatients (disease), and this and last month's numbers. After the
    /// service vehicles (545), whose jobs it refers to. A save without it had
    /// no emergencies under way.
    /// </summary>
    [SaveSection]
    public sealed class HealthSaveSection : SaveSection
    {
        public override string Id => "services.health";
        public override int Version => HealthCare.SaveVersion;
        public override int Order => 546;

        public override void Write(SaveWriter w)
        {
            HealthSystem system = w.EntityManager.World.GetExistingSystemManaged<HealthSystem>();
            w.Out.Write(system != null);
            system?.Care.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            HealthSystem system = r.EntityManager.World.GetExistingSystemManaged<HealthSystem>();
            if (!r.In.ReadBoolean())
            {
                system?.Reset();
                return;
            }

            HealthCare care = system?.Care ?? new HealthCare();
            care.Read(r.In, r.Version);
            system?.Loaded();
        }

        public override void ReadMissing(SaveReader r) =>
            r.EntityManager.World.GetExistingSystemManaged<HealthSystem>()?.Reset();
    }
}
