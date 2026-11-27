using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.Traffic;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Runs the service vehicles (issue #281, docs/design/SERVICES.md "Service
    /// vehicles") once per movement-clock tick, after the traffic has stepped:
    /// brings the <see cref="ServiceDispatcher"/>'s buildings up to date when
    /// any was added, removed, opened, closed or re-staffed, follows the
    /// traffic, hands over the trips that ended, and moves every run on.
    /// Services make calls on <see cref="Dispatcher"/> and register their
    /// handlers there (<see cref="Of"/>). Saved by <see cref="ServiceDispatchSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TrafficSystem))]
    public sealed partial class ServiceDispatchSystem : SystemBase
    {
        EntityQuery m_Buildings;
        ulong m_Signature;
        bool m_Synced;
        ServiceRegistry m_Registry;
        int m_RegistryVersion = -1;

        /// <summary>The world's dispatcher: calls, vehicles out, handlers.</summary>
        public ServiceDispatcher Dispatcher { get; } = new ServiceDispatcher();

        /// <summary>Service vehicles on the traffic.</summary>
        public ServiceTrafficRoads Roads { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Roads = new ServiceTrafficRoads(Dispatcher);
            m_Buildings = GetEntityQuery(ComponentType.ReadOnly<ServiceBuilding>());
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            SyncBuildings();
            Roads.Follow(TrafficOf(World), clock.Tick);
            Roads.Flush(clock.Tick);
            Dispatcher.Update(clock.Tick, Roads);
        }

        /// <summary>The traffic on the player's roads, or null (none yet, or a demo grid runs).</summary>
        internal static TrafficSim TrafficOf(World world)
        {
            TrafficSystem traffic = world.GetExistingSystemManaged<TrafficSystem>();
            return traffic != null && !traffic.DemoActive ? traffic.Sim : null;
        }

        /// <summary>The buildings are read again at the next update (a loaded game).</summary>
        internal void Resync() => m_Synced = false;

        /// <summary>
        /// Hands the dispatcher the buildings whenever their ids, types, places,
        /// opening or staffing changed (a hash of them, so a loaded game and the
        /// running one agree on the tick it happens), or the registry did.
        /// </summary>
        void SyncBuildings()
        {
            using NativeArray<ServiceBuilding> all = m_Buildings.ToComponentDataArray<ServiceBuilding>(Allocator.Temp);
            ulong h = 14695981039346656037UL;
            void Mix(long v)
            {
                h = (h ^ (ulong)v) * 1099511628211UL;
            }

            Mix(all.Length);
            var sorted = new List<ServiceBuilding>(all.Length);
            foreach (ServiceBuilding b in all) sorted.Add(b);
            sorted.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach (ServiceBuilding b in sorted)
            {
                Mix(b.Id);
                Mix(b.TypeKey);
                Mix(b.Open ? 1 : 0);
                Mix(b.StaffingBp);
                Mix(System.BitConverter.SingleToInt32Bits(b.Position.x));
                Mix(System.BitConverter.SingleToInt32Bits(b.Position.y));
            }

            ServiceRegistry registry = ServiceRegistry.Current;
            if (m_Synced && h == m_Signature && registry == m_Registry && registry.Version == m_RegistryVersion) return;
            m_Synced = true;
            m_Signature = h;
            m_Registry = registry;
            m_RegistryVersion = registry.Version;
            var points = new List<ServicePoint>(sorted.Count);
            foreach (ServiceBuilding b in sorted)
            {
                points.Add(new ServicePoint { Id = b.Id, TypeKey = b.TypeKey, X = b.Position.x, Z = b.Position.y, StaffingBp = b.StaffingBp, Open = b.Open });
            }

            Dispatcher.SetBuildings(points, registry);
        }

        /// <summary>The dispatcher of a world, or null when it has no such system.</summary>
        public static ServiceDispatcher Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<ServiceDispatchSystem>()?.Dispatcher;
    }

    /// <summary>
    /// Service vehicles in saved games: the dispatcher's counters and totals,
    /// every call not yet over and every vehicle out with the traffic agent
    /// driving it (<see cref="ServiceDispatcher.Write"/>), and whether those
    /// agents are on the saved traffic. Read after the traffic
    /// (<see cref="TrafficSaveSection"/>, 520): legs whose agent the loaded
    /// traffic does not have end at once, by estimate. A save without it had
    /// no service vehicles out.
    /// </summary>
    [SaveSection]
    public sealed class ServiceDispatchSaveSection : SaveSection
    {
        public override string Id => "services.dispatch";
        public override int Version => ServiceDispatcher.SaveVersion;

        /// <summary>After the service buildings (430) and the traffic (520), next to the household trips (540).</summary>
        public override int Order => 545;

        public override void Write(SaveWriter w)
        {
            World world = w.EntityManager.World;
            ServiceDispatchSystem system = world.GetExistingSystemManaged<ServiceDispatchSystem>();
            w.Out.Write(system != null);
            if (system == null) return;
            TrafficSim current = ServiceDispatchSystem.TrafficOf(world);
            w.Out.Write(current != null && system.Roads.Bound == current);
            system.Dispatcher.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            World world = r.EntityManager.World;
            ServiceDispatchSystem system = world.GetExistingSystemManaged<ServiceDispatchSystem>();
            if (!r.In.ReadBoolean())
            {
                Reset(world, system);
                return;
            }

            bool onTraffic = r.In.ReadBoolean();
            if (system == null)
            {
                new ServiceDispatcher().Read(r.In, r.Version); // skip it
                return;
            }

            system.Dispatcher.Read(r.In, r.Version);
            system.Resync();
            TrafficSystem traffic = world.GetExistingSystemManaged<TrafficSystem>();
            system.Roads.Adopt(ServiceDispatchSystem.TrafficOf(world), traffic?.Tick ?? 0, onTraffic);
        }

        /// <summary>A save from before service vehicles: none are out.</summary>
        public override void ReadMissing(SaveReader r) => Reset(r.EntityManager.World, r.EntityManager.World.GetExistingSystemManaged<ServiceDispatchSystem>());

        static void Reset(World world, ServiceDispatchSystem system)
        {
            if (system == null) return;
            system.Dispatcher.Clear();
            system.Resync();
            TrafficSystem traffic = world.GetExistingSystemManaged<TrafficSystem>();
            system.Roads.Adopt(ServiceDispatchSystem.TrafficOf(world), traffic?.Tick ?? 0, false);
        }
    }
}
