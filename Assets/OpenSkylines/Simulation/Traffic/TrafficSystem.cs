using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Runs the traffic engine once per movement-clock tick, after player commands
    /// and before the clocks advance. Holds the one <see cref="TrafficSim"/> of the
    /// world; commands replace it when the lane network is rebuilt, and
    /// presentation reads it. Also holds what traffic offers the economy:
    /// <see cref="Freight"/>, <see cref="TravelTimes"/> and <see cref="ExternalConnections"/>,
    /// which it plugs into <see cref="EconomySession.Services"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public sealed partial class TrafficSystem : SystemBase
    {
        /// <summary>The running traffic, or null before any lane network exists.</summary>
        public TrafficSim Sim { get; set; }

        /// <summary>Movement-clock tick of the last update.</summary>
        public ulong Tick { get; private set; }

        /// <summary>For EconomySession.Services: shipments by truck over the traffic network.</summary>
        public TrafficFreightCarrier Freight { get; private set; }

        /// <summary>For EconomySession.Services: commute times over the traffic network.</summary>
        public TrafficTravelTimes TravelTimes { get; private set; }

        /// <summary>For EconomySession.Services: roads leaving the map.</summary>
        public RoadExternalConnections ExternalConnections { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Freight = new TrafficFreightCarrier(() => Sim, () => Tick);
            TravelTimes = new TrafficTravelTimes(() => Sim);
            ExternalConnections = new RoadExternalConnections(World);
        }

        protected override void OnUpdate()
        {
            Tick = SystemAPI.GetSingleton<SimClock>().Tick;
            PlugIntoEconomy();
            Sim?.Step(Tick);
        }

        // The economy forgets its services on every new game, so check each tick (three reference compares).
        void PlugIntoEconomy()
        {
            EconomyServices services = EconomySession.Services;
            if (services.Freight != Freight)
            {
                services.Freight = Freight;
            }

            if (services.Travel != TravelTimes)
            {
                services.Travel = TravelTimes;
            }

            if (services.Connections != ExternalConnections)
            {
                services.Connections = ExternalConnections;
            }
        }

        /// <summary>The traffic of a world, or null when the world has no traffic system or no network yet.</summary>
        public static TrafficSim Of(World world) => world?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
    }
}
