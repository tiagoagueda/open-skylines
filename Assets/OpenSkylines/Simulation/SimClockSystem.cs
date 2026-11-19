using OpenSkylines.Core;
using Unity.Burst;
using Unity.Entities;

namespace OpenSkylines.Simulation
{
    /// <summary>
    /// Creates the <see cref="SimClock"/> singleton and advances it once per tick.
    /// Runs last in the tick so every other system sees the same tick number.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup), OrderLast = true)]
    [BurstCompile]
    public partial struct SimClockSystem : ISystem
    {
        /// <summary>Seed for a new world until save/load and the new-city screen exist.</summary>
        public const uint DefaultWorldSeed = 0x0C17B11Du;

        public void OnCreate(ref SystemState state)
        {
            if (!SystemAPI.HasSingleton<SimClock>())
            {
                Entity clock = state.EntityManager.CreateEntity(typeof(SimClock));
                state.EntityManager.SetName(clock, "SimClock");
                state.EntityManager.SetComponentData(clock, new SimClock { Tick = 0, WorldSeed = DefaultWorldSeed });
            }
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            ref SimClock clock = ref SystemAPI.GetSingletonRW<SimClock>().ValueRW;
            clock.Tick++;
        }
    }
}
