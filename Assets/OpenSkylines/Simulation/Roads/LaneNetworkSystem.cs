using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Singleton holding the current <see cref="LaneNetwork"/>: the interface
    /// traffic and pathfinding read lanes, turns, conflicts and junction control
    /// from. Replaced (never changed in place) whenever the road graph changes,
    /// so a reader holding the old one keeps a consistent picture for its tick.
    /// </summary>
    public sealed class LaneNetworkSingleton : IComponentData
    {
        public LaneNetwork Network;

        /// <summary>Road entity of each segment index in <see cref="Network"/>, so lanes map back to roads.</summary>
        public Entity[] Segments;

        /// <summary>Road node entity of each junction index.</summary>
        public Entity[] Nodes;
    }

    /// <summary>
    /// Rebuilds the lane network after road edits, at the start of the tick
    /// right after commands are applied, so every system in the tick sees lanes
    /// that match the roads. Deterministic: entities are visited in index order.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class LaneNetworkSystem : SystemBase
    {
        EntityQuery m_NetworkQuery;

        protected override void OnCreate()
        {
            m_NetworkQuery = GetEntityQuery(typeof(RoadNetwork));
        }

        protected override void OnUpdate()
        {
            if (!m_NetworkQuery.TryGetSingleton(out RoadNetwork network))
            {
                return;
            }

            LaneNetworkSingleton current = Get(EntityManager);
            if (current != null && current.Network.RoadVersion == network.Version)
            {
                return;
            }

            Rebuild(EntityManager);
        }

        /// <summary>The current lane network singleton, or null before any road exists.</summary>
        public static LaneNetworkSingleton Get(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(LaneNetworkSingleton));
            return query.IsEmpty ? null : em.GetComponentData<LaneNetworkSingleton>(query.GetSingletonEntity());
        }

        /// <summary>Builds the lane network from the road entities now and stores it as the singleton.</summary>
        public static LaneNetworkSingleton Rebuild(EntityManager em)
        {
            NetworkInput input = ReadInput(em, out Entity[] segments, out Entity[] nodes);
            var singleton = new LaneNetworkSingleton
            {
                Network = LaneNetworkBuilder.Build(input),
                Segments = segments,
                Nodes = nodes,
            };

            using EntityQuery query = em.CreateEntityQuery(typeof(LaneNetworkSingleton));
            if (query.IsEmpty)
            {
                Entity entity = em.CreateEntity();
                em.SetName(entity, "LaneNetwork");
                em.AddComponentData(entity, singleton);
            }
            else
            {
                em.SetComponentData(query.GetSingletonEntity(), singleton);
            }

            return singleton;
        }

        /// <summary>Reads the road graph into the builder's input, in entity index order.</summary>
        public static NetworkInput ReadInput(EntityManager em, out Entity[] segmentEntities, out Entity[] nodeEntities)
        {
            var input = new NetworkInput
            {
                Side = GameSetup.Current.TrafficSides.Road,
                TramSide = GameSetup.Current.TrafficSides.Tram,
                RoadVersion = RoadNetworkEditor.GetVersion(em),
            };

            using EntityQuery nodeQuery = em.CreateEntityQuery(typeof(RoadNode));
            using NativeArray<Entity> nodes = nodeQuery.ToEntityArray(Allocator.Temp);
            nodeEntities = nodes.ToArray();
            System.Array.Sort(nodeEntities, (a, b) => a.Index.CompareTo(b.Index));
            var nodeIndex = new Dictionary<Entity, int>(nodeEntities.Length);
            foreach (Entity node in nodeEntities)
            {
                nodeIndex[node] = input.Nodes.Count;
                List<float2> outline = null;
                if (em.HasBuffer<JunctionOutline>(node))
                {
                    DynamicBuffer<JunctionOutline> buffer = em.GetBuffer<JunctionOutline>(node, isReadOnly: true);
                    if (buffer.Length >= 3)
                    {
                        outline = new List<float2>(buffer.Length);
                        for (int i = 0; i < buffer.Length; i++)
                        {
                            outline.Add(buffer[i].Point);
                        }
                    }
                }

                input.Nodes.Add(new NetworkInput.Node
                {
                    Position = em.GetComponentData<RoadNode>(node).Position,
                    Outline = outline,
                });
            }

            using EntityQuery segmentQuery = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> segments = segmentQuery.ToEntityArray(Allocator.Temp);
            segmentEntities = segments.ToArray();
            System.Array.Sort(segmentEntities, (a, b) => a.Index.CompareTo(b.Index));
            foreach (Entity segment in segmentEntities)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = ((ulong)(uint)segment.Index << 32) | (uint)segment.Version,
                    Start = nodeIndex[data.Start],
                    End = nodeIndex[data.End],
                    Curve = data.Curve,
                    StartTrim = data.StartTrim,
                    EndTrim = data.EndTrim,
                    Section = SegmentCrossSection.Read(em, segment),
                });
            }

            // What the player set at junctions, by segment index.
            var segmentIndex = new Dictionary<Entity, int>(segmentEntities.Length);
            for (int i = 0; i < segmentEntities.Length; i++)
            {
                segmentIndex[segmentEntities[i]] = i;
            }

            for (int i = 0; i < nodeEntities.Length; i++)
            {
                input.Nodes[i].Junction = JunctionEditor.ReadInput(em, nodeEntities[i], segmentIndex);
            }

            return input;
        }
    }
}
