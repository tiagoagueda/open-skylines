using OpenSkylines.Core;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Accessibility;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Keeps service coverage on travel time over the networks (issue #280,
    /// docs/design/SERVICES.md): makes <see cref="ServiceBuildings.Reach"/> a
    /// <see cref="TravelTimeReach"/>, gives it new travel graphs
    /// (#117's <see cref="AccessGraphBuilder"/>, walking and driving) whenever
    /// the traffic network is rebuilt from new roads, and drops its kept catchments at the start of each
    /// month, before the month's assignment (<see cref="ServiceMonthSystem"/>).
    /// Derived from the roads, so nothing is saved: a loaded game builds the
    /// same graphs from the same roads.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateBefore(typeof(ServiceMonthSystem))]
    public partial class ServiceReachSystem : SystemBase
    {
        TravelTimeReach m_Reach;
        TrafficNetwork m_Built;

        /// <summary>The reach this world's coverage uses.</summary>
        public TravelTimeReach Reach => m_Reach;

        protected override void OnCreate()
        {
            m_Reach = new TravelTimeReach();
            ServiceBuildings.Reach = m_Reach;
        }

        protected override void OnDestroy()
        {
            if (ServiceBuildings.Reach == m_Reach) ServiceBuildings.Reach = StraightLineReach.Instance;
        }

        protected override void OnUpdate()
        {
            // Another world (a test, a second city) may have taken the static seam since.
            if (ServiceBuildings.Reach != m_Reach) ServiceBuildings.Reach = m_Reach;
            Follow();
            if (SystemAPI.TryGetSingleton(out SimClock clock) && clock.StartedNewMonth) m_Reach.Forget();
        }

        /// <summary>Takes up the traffic network built from the current roads; drops the graphs when the roads are gone.</summary>
        void Follow()
        {
            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            TrafficNetwork network = traffic != null && traffic.FollowsRoads ? traffic.Sim.Network : null;
            if (network != null)
            {
                if (network == m_Built) return;
                Use(network);
            }
            else if (m_Built != null && LaneNetworkSystem.Get(EntityManager)?.Network == null)
            {
                Use(null);
            }
        }

        void Use(TrafficNetwork network)
        {
            m_Reach.SetNetworks(AccessGraphBuilder.Build(network, AccessMode.Walk), AccessGraphBuilder.Build(network, AccessMode.Car));
            m_Built = network;
        }

        /// <summary>Builds the graphs from a traffic network now (tests; a loaded game before its first tick).</summary>
        public void UseNetwork(TrafficNetwork network) => Use(network);
    }
}
