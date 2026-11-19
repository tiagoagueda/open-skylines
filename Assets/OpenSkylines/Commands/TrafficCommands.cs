using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Lays a demo grid of streets with lanes, sidewalks and signals at a point on
    /// the map and fills it with car and pedestrian trips. A stand-in until lanes
    /// come from the player's roads; trips are drawn from the world seed so the
    /// demo replays the same.
    /// </summary>
    public sealed class StartTrafficDemoCommand : ISimCommand
    {
        public readonly float3 Origin;
        public readonly int Size;
        public readonly int Trips;

        /// <summary>The ruleset's junction priority and crossing rule, read by the caller (commands can't see rulesets).</summary>
        public readonly PriorityRule Priority;
        public readonly bool PedestriansFirstAtCrossings;

        public StartTrafficDemoCommand(float3 origin, int size = 4, int trips = 400, PriorityRule priority = PriorityRule.YieldToRight,
            bool pedestriansFirstAtCrossings = true)
        {
            Origin = origin;
            Size = math.clamp(size, 2, 12);
            Trips = math.clamp(trips, 0, 20000);
            Priority = priority;
            PedestriansFirstAtCrossings = pedestriansFirstAtCrossings;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TrafficSystem system = entityManager.World.GetExistingSystemManaged<TrafficSystem>();
            if (system == null)
            {
                return;
            }

            TrafficNetwork network = GridNetwork.Build(new GridNetwork.Options
            {
                Columns = Size,
                Rows = Size,
                Origin = Origin - new float3((Size - 1) * 50f, 0f, (Size - 1) * 50f),
                DriveOnRight = GameSetup.Current.TrafficSides.Road == TrafficSide.Right,
                Priority = Priority,
                PedestriansFirstAtCrossings = PedestriansFirstAtCrossings,
            });
            var sim = new TrafficSim(network);
            system.Sim = sim;

            using EntityQuery query = entityManager.CreateEntityQuery(typeof(SimClock));
            uint seed = query.TryGetSingleton(out SimClock clock) ? clock.WorldSeed : 1u;
            var random = Random.CreateFromIndex(seed ^ (uint)tick);
            var driving = new List<int>();
            var sidewalks = new List<int>();
            foreach (Lane lane in network.Lanes)
            {
                (lane.IsWalkway ? sidewalks : driving).Add(lane.Id);
            }

            for (int i = 0; i < Trips; i++)
            {
                bool walk = random.NextFloat() < 0.3f;
                List<int> lanes = walk ? sidewalks : driving;
                int from = lanes[random.NextInt(lanes.Count)];
                int to = lanes[random.NextInt(lanes.Count)];
                float fromDist = random.NextFloat(0.1f, 0.9f) * network.Lanes[from].Length;
                float toDist = random.NextFloat(0.1f, 0.9f) * network.Lanes[to].Length;
                ulong depart = tick + (ulong)random.NextInt(0, 5 * 60 * SimConstants.TicksPerSecond);
                sim.AddTrip(walk ? TravelMode.Walk : TravelMode.Car, from, fromDist, to, toDist, depart);
            }
        }
    }

    /// <summary>
    /// Chooses where traffic moves every tick (detailed) and where it moves by
    /// events. A command, not a camera setting, because the choice can change
    /// trip times slightly and replays must agree.
    /// </summary>
    public sealed class SetTrafficDetailCommand : ISimCommand
    {
        public readonly DetailMode Mode;

        /// <summary>Min X, min Z, max X, max Z, in map metres, for <see cref="DetailMode.Area"/>.</summary>
        public readonly float4 Area;

        public SetTrafficDetailCommand(DetailMode mode, float4 area = default)
        {
            Mode = mode;
            Area = area;
        }

        public void Apply(EntityManager entityManager, ulong tick) => TrafficSystem.Of(entityManager.World)?.SetDetail(Mode, Area);
    }

    /// <summary>Takes all traffic and its lane network away.</summary>
    public sealed class ClearTrafficCommand : ISimCommand
    {
        public void Apply(EntityManager entityManager, ulong tick)
        {
            TrafficSystem system = entityManager.World.GetExistingSystemManaged<TrafficSystem>();
            if (system != null)
            {
                system.Sim = null;
            }
        }
    }
}
