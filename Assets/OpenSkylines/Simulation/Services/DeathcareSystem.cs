using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Deathcare (issue #291, docs/design/SERVICES.md "Deathcare"). Every
    /// calendar day, after the deaths (<see cref="LifeCycleSystem.DeathsToday"/>),
    /// hands the deceased to the <see cref="DeathcareLedger"/>, which calls
    /// hearses of the <see cref="Deathcare.Category"/> category and buries or
    /// cremates them as they come back; then shows each cemetery's graves taken
    /// and each crematorium's cremations this month as its <see cref="ServiceBuilding.Load"/>.
    /// Before households take stock (<see cref="HouseholdMonthSystem"/>), so
    /// the uncollected weigh on that month's satisfaction and health
    /// (<see cref="ServiceCityLife"/>). Saved by <see cref="DeathcareSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(LifeCycleSystem))]
    [UpdateAfter(typeof(ServiceMonthSystem))]
    [UpdateBefore(typeof(HouseholdMonthSystem))]
    public sealed partial class DeathcareSystem : SystemBase
    {
        ServiceDispatcher m_Handled;
        ulong m_Signature;
        bool m_Synced;
        ServiceRegistry m_Registry;
        int m_RegistryVersion = -1;

        /// <summary>The world's deathcare: the deceased not yet laid to rest, graves, cremations.</summary>
        public DeathcareLedger Ledger { get; } = new DeathcareLedger();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();
            // Handlers are code, not state: there before a loaded game's first tick.
            HandleCalls(World.GetOrCreateSystemManaged<ServiceDispatchSystem>().Dispatcher);
        }

        void HandleCalls(ServiceDispatcher dispatcher)
        {
            if (dispatcher == null || dispatcher == m_Handled) return;
            dispatcher.Handle(Deathcare.CallKind, new Hearses(this));
            m_Handled = dispatcher;
        }

        protected override void OnUpdate()
        {
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(World);
            HandleCalls(dispatcher);
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay) return;
            CompleteDependency();
            if (clock.StartedNewMonth) Ledger.NewMonth();
            Sync();
            LifeCycleSystem life = World.GetExistingSystemManaged<LifeCycleSystem>();
            if (life != null)
            {
                foreach (LifeEvent e in life.DeathsToday)
                {
                    Ledger.Died(e.Home.x, e.Home.z, (int)clock.DayNumber, e.HouseholdId);
                }
            }

            Ledger.Day((int)clock.DayNumber, dispatcher, clock.Tick);
            ShowLoads(EntityManager, Ledger);
        }

        /// <summary>The buildings are read again at the next use (a loaded game).</summary>
        internal void Resync() => m_Synced = false;

        /// <summary>
        /// Hands the ledger the service buildings whenever their ids, types,
        /// places, opening or staffing changed (a hash, as the dispatcher's), or
        /// the registry did. Also before every hearse event, so a loaded game
        /// and the running one see the same buildings.
        /// </summary>
        void Sync()
        {
            List<ServicePoint> points = ServiceBuildings.Points(EntityManager);
            ulong h = 14695981039346656037UL;
            void Mix(long v) => h = (h ^ (ulong)v) * 1099511628211UL;
            Mix(points.Count);
            foreach (ServicePoint p in points)
            {
                Mix(p.Id);
                Mix(p.TypeKey);
                Mix(p.Open ? 1 : 0);
                Mix(p.StaffingBp);
                Mix(System.BitConverter.SingleToInt32Bits(p.X));
                Mix(System.BitConverter.SingleToInt32Bits(p.Z));
            }

            ServiceRegistry registry = ServiceRegistry.Current;
            if (m_Synced && h == m_Signature && registry == m_Registry && registry.Version == m_RegistryVersion) return;
            m_Synced = true;
            m_Signature = h;
            m_Registry = registry;
            m_RegistryVersion = registry.Version;
            Ledger.SetBuildings(points, registry);
        }

        /// <summary>A cemetery's load is its graves taken; a crematorium's, its cremations this month.</summary>
        static void ShowLoads(EntityManager em, DeathcareLedger ledger)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                ServiceBuilding b = em.GetComponentData<ServiceBuilding>(e);
                ServiceType t = ServiceRegistry.Current.Find(b.TypeKey);
                if (!Deathcare.IsDeathcare(t)) continue;
                int load = t.Demand == ServiceDemand.Graves ? ledger.GravesUsed(b.Id) : ledger.CremationsThisMonth(b.Id);
                if (load == b.Load) continue;
                b.Load = load;
                em.SetComponentData(e, b);
            }
        }

        /// <summary>The deathcare of a world, or null when it has no such system.</summary>
        public static DeathcareLedger Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<DeathcareSystem>()?.Ledger;

        /// <summary>The ledger's hearse events, with the buildings brought up to date first.</summary>
        sealed class Hearses : ServiceJobHandler
        {
            readonly DeathcareSystem m_System;

            public Hearses(DeathcareSystem system) => m_System = system;

            public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
            {
                m_System.Sync();
                m_System.Ledger.Arrived(dispatcher, job, tick);
            }

            public override void Completed(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
            {
                m_System.Sync();
                m_System.Ledger.Completed(dispatcher, job, tick);
            }

            public override void Returned(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
            {
                m_System.Sync();
                m_System.Ledger.Returned(dispatcher, job, tick);
            }

            public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick)
            {
                m_System.Sync();
                m_System.Ledger.Failed(dispatcher, job, why, tick);
            }
        }
    }

    /// <summary>
    /// Deathcare in saved games: the deceased not yet laid to rest with their
    /// hearse calls, the graves taken in each cemetery, this month's
    /// cremations and the totals (<see cref="DeathcareLedger.Write"/>). Read
    /// after the service vehicles (545), whose calls it refers to. A save
    /// without it (before #291) had nobody waiting and every grave free.
    /// </summary>
    [SaveSection]
    public sealed class DeathcareSaveSection : SaveSection
    {
        public override string Id => "services.deathcare";
        public override int Version => DeathcareLedger.SaveVersion;

        public override int Order => 549;

        public override void Write(SaveWriter w)
        {
            DeathcareLedger ledger = DeathcareSystem.Of(w.EntityManager.World);
            w.Out.Write(ledger != null);
            ledger?.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            World world = r.EntityManager.World;
            DeathcareLedger ledger = DeathcareSystem.Of(world);
            if (!r.In.ReadBoolean())
            {
                ledger?.Clear();
            }
            else
            {
                (ledger ?? new DeathcareLedger()).Read(r.In, r.Version);
            }

            world.GetExistingSystemManaged<DeathcareSystem>()?.Resync();
        }

        public override void ReadMissing(SaveReader r)
        {
            World world = r.EntityManager.World;
            DeathcareSystem.Of(world)?.Clear();
            world.GetExistingSystemManaged<DeathcareSystem>()?.Resync();
        }
    }
}
