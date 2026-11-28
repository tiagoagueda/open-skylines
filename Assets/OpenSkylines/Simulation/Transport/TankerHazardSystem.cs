using OpenSkylines.Core;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Fires at tanker jetties (issue #428, <see cref="TankerSpills.TakeFires"/>), once per
    /// movement-clock tick: each sets alight the finished building nearest the jetty within
    /// <see cref="ReachMetres"/> (the terminal's buildings, a tank farm's pump house, homes
    /// that stand too near), through the fire service's own fires (<see cref="FireSystem.Ignite"/>),
    /// so the engines are sent and the damage done as for any fire. Ties by entity order.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class TankerHazardSystem : SystemBase
    {
        /// <summary>How far from the jetty a fire on the berth spreads ashore, metres.</summary>
        public const float ReachMetres = 400f;

        /// <summary>Fires lit since the session started (for the console and tests in Unity).</summary>
        public int Lit { get; private set; }

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            var fires = TankerSpills.TakeFires();
            if (fires.Count == 0) return;
            FireSystem fireSystem = World.GetExistingSystemManaged<FireSystem>();
            if (fireSystem == null) return;
            ulong tick = SystemAPI.GetSingleton<SimClock>().Tick;
            using EntityQuery query = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using NativeArray<Entity> buildings = query.ToEntityArray(Allocator.Temp);
            foreach ((float x, float z) in fires)
            {
                Entity best = Entity.Null;
                float bestD = ReachMetres * ReachMetres;
                foreach (Entity e in buildings)
                {
                    float2 c = EntityManager.GetComponentData<Building>(e).Footprint.Centre;
                    float d = math.distancesq(c, new float2(x, z));
                    if (d < bestD || (d == bestD && best != Entity.Null && e.Index < best.Index))
                    {
                        bestD = d;
                        best = e;
                    }
                }

                if (best != Entity.Null && fireSystem.Ignite(best, tick)) Lit++;
            }
        }
    }
}
