using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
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
    /// that match the roads. Deterministic: entities are visited in persistent
    /// id order, so a loaded game numbers its lanes as the saved one did.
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

        /// <summary>
        /// The key a road segment's lanes are keyed by (<see cref="LaneNetworkBuilder.LaneKey"/>):
        /// its persistent id, the same after a save and load, so lanes, kerbs and chargers keep
        /// their keys and saved traffic finds its lanes again. A segment without one (made by
        /// hand in a test) is keyed by its entity, in the top half of the range.
        /// </summary>
        public static ulong SegmentKey(EntityManager em, Entity segment)
        {
            ulong id = em.HasComponent<PersistentId>(segment) ? em.GetComponentData<PersistentId>(segment).Value : 0;
            return id != 0 ? id : (1UL << 63) | ((ulong)(uint)segment.Index << 32) | (uint)segment.Version;
        }

        /// <summary>
        /// A segment's cross-section while it is closed for works: the same
        /// strips, all roadworks (<see cref="LaneType.Construction"/>), which no
        /// vehicle, train or walker uses. Lane count and keys stay as they are.
        /// </summary>
        public static CrossSection ClosedForWorks(CrossSection section)
        {
            CrossSection copy = section.Clone();
            for (int i = 0; i < copy.Lanes.Count; i++)
            {
                LaneSpec lane = copy.Lanes[i];
                lane.Type = LaneType.Construction;
                lane.Turns = TurnMask.None;
                copy.Lanes[i] = lane;
            }

            return copy;
        }

        /// <summary>
        /// As <see cref="ClosedForWorks(CrossSection)"/>, closing only the strips
        /// marked in <paramref name="closedStrips"/> (phased works,
        /// <see cref="RoadWorksSystem.Closures"/>); null closes them all.
        /// </summary>
        public static CrossSection ClosedForWorks(CrossSection section, bool[] closedStrips)
        {
            if (closedStrips == null)
            {
                return ClosedForWorks(section);
            }

            CrossSection copy = section.Clone();
            for (int i = 0; i < copy.Lanes.Count && i < closedStrips.Length; i++)
            {
                if (!closedStrips[i])
                {
                    continue;
                }

                LaneSpec lane = copy.Lanes[i];
                lane.Type = LaneType.Construction;
                lane.Turns = TurnMask.None;
                copy.Lanes[i] = lane;
            }

            return copy;
        }

        /// <summary>Roads in the order they were made (persistent id), which a loaded game keeps; entities without an id after, by index.</summary>
        static Entity[] InSavedOrder(EntityManager em, Entity[] entities)
        {
            var keys = new ulong[entities.Length];
            for (int i = 0; i < entities.Length; i++)
            {
                ulong id = em.HasComponent<PersistentId>(entities[i]) ? em.GetComponentData<PersistentId>(entities[i]).Value : 0;
                keys[i] = id != 0 ? id : (1UL << 63) | (uint)entities[i].Index;
            }

            System.Array.Sort(keys, entities);
            return entities;
        }

        /// <summary>Reads the road graph into the builder's input, in the order the roads were made.</summary>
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
            nodeEntities = InSavedOrder(em, nodes.ToArray());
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
            segmentEntities = InSavedOrder(em, segments.ToArray());
            // Segments closed for works (roads and tunnels being built, the roads over a cut and cover trench,
            // rebuilds and repairs, all or half at a time) keep their lanes as roadworks.
            Dictionary<Entity, bool[]> closed = RoadWorksSystem.Closures(em);
            foreach (Entity segment in segmentEntities)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                CrossSection section = SegmentCrossSection.Read(em, segment);
                input.Segments.Add(new NetworkInput.Segment
                {
                    Key = SegmentKey(em, segment),
                    Start = nodeIndex[data.Start],
                    End = nodeIndex[data.End],
                    Curve = data.Curve,
                    StartTrim = data.StartTrim,
                    EndTrim = data.EndTrim,
                    Section = closed.TryGetValue(segment, out bool[] strips) ? ClosedForWorks(section, strips) : section,
                    // A tunnelled road: traffic keeps its lane and longer gaps (TunnelRules), the whole segment for now.
                    Tunnel = data.Vertical.Tunnels(),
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
