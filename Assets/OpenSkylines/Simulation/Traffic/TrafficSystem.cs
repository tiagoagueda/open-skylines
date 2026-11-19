using OpenSkylines.Core;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Runs the traffic engine once per movement-clock tick, after player commands
    /// and before the clocks advance. Holds the one <see cref="TrafficSim"/> of the
    /// world; commands replace it when the lane network is rebuilt, and
    /// presentation reads it.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public sealed partial class TrafficSystem : SystemBase
    {
        /// <summary>The running traffic, or null before any lane network exists.</summary>
        public TrafficSim Sim { get; set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            Sim?.Step(SystemAPI.GetSingleton<SimClock>().Tick);
        }

        /// <summary>The traffic of a world, or null when the world has no traffic system or no network yet.</summary>
        public static TrafficSim Of(World world) => world?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
    }
}
