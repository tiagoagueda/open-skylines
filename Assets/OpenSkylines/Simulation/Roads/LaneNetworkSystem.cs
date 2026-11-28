using System.Collections.Generic;
using OpenSkylines.Core.Politics.Policies;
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

        /// <summary>The heavy-traffic bans the lanes were built with (<see cref="LaneNetworkSystem.LorryBanStamp"/>, issue #167).</summary>
        public ulong LorryBanStamp;

        /// <summary>The speed limit policies the lanes were built with (<see cref="LaneNetworkSystem.SpeedCapStamp"/>, issue #319).</summary>
        public ulong SpeedCapStamp;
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
            if (current != null && current.Network.RoadVersion == network.Version && current.LorryBanStamp == LorryBanStamp()
                && current.SpeedCapStamp == SpeedCapStamp())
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
                LorryBanStamp = LorryBanStamp(),
                SpeedCapStamp = SpeedCapStamp(),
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
        /// What the lanes' heavy-traffic bans depend on (issue #167, <see cref="Core.Traffic.LorryBans.Stamp"/>):
        /// the roads' own bans, the heavy-traffic policies in force and, while any is, the district
        /// layer and the districts. The lanes are rebuilt when it changes; 0 with no map.
        /// </summary>
        public static ulong LorryBanStamp()
        {
            if (!Core.Terrain.MapSession.HasMap)
            {
                return 0;
            }

            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
            uint districts = unchecked(map.DistrictCells.Revision * 65599u + map.Districts.Revision);
            return Core.Traffic.LorryBans.Stamp(map.LorryBans, PolicySession.Book, PolicySession.Catalog, districts);
        }

        /// <summary>
        /// What the lanes' speed limits under policies depend on (issue #319,
        /// <see cref="PolicyEffects.SpeedCapStamp"/>): the speed limit policies in force and,
        /// while one is in force in a district, the district layer. The lanes are rebuilt when it changes.
        /// </summary>
        public static ulong SpeedCapStamp()
        {
            uint districts = Core.Terrain.MapSession.HasMap
                ? unchecked(Core.Terrain.MapSession.Current.DistrictCells.Revision * 65599u + Core.Terrain.MapSession.Current.Districts.Revision)
                : 0u;
            return PolicyEffects.SpeedCapStamp(PolicySession.Book, PolicySession.Catalog, districts);
        }

        /// <summary>
        /// A road's cross-section under the speed limit policies in force where its middle lies
        /// (issue #319, <see cref="PolicyMechanism.SpeedLimit"/>): local streets and collectors
        /// keep to the lower limit; faster roads, footways, railways and the state's roads keep theirs.
        /// The road itself is not changed: repealing the policy gives its own limit back.
        /// </summary>
        static CrossSection WithSpeedPolicy(CrossSection section, in RoadSegment data)
        {
            if (section == null || PolicySession.Book.Count == 0 || !PolicyEffects.SpeedCapApplies(section.Class)
                || RailSections.RailOf(section) != null || RoadCosts.IsState(section))
            {
                return section;
            }

            byte district = 0;
            if (Core.Terrain.MapSession.HasMap)
            {
                Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
                district = Core.Terrain.Layers.DistrictLayer.At(map, data.Curve.Position(0.5f).xz);
                if (!map.Districts.Contains(district)) district = 0;
            }

            int cap = PolicyEffects.SpeedCapKmh(PolicySession.Book, PolicySession.Catalog, district);
            float limit = PolicyEffects.CappedLimit(section.SpeedLimit, cap);
            return limit < section.SpeedLimit ? section.WithSpeedLimit(limit) : section;
        }

        /// <summary>
        /// The heavy-traffic ban on a road (issue #167): the stricter of its own (by
        /// <see cref="SegmentKey"/>, <see cref="Core.Traffic.LorryBans"/>) and the heavy-traffic
        /// policy of the district its middle lies in. A policy is the municipality's, so it leaves
        /// the state's roads (motorways, trunk roads) open; <paramref name="section"/> is the
        /// road's cross-section, read when not given.
        /// </summary>
        public static Core.Traffic.LorryBan LorryBanOf(EntityManager em, Entity segment, CrossSection section = null)
        {
            if (!Core.Terrain.MapSession.HasMap || !em.HasComponent<RoadSegment>(segment))
            {
                return Core.Traffic.LorryBan.None;
            }

            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
            Core.Traffic.LorryBan district = Core.Traffic.LorryBan.None;
            if (Core.Traffic.LorryBans.AnyPolicy(PolicySession.Book, PolicySession.Catalog) &&
                !RoadCosts.IsState(section ?? SegmentCrossSection.Read(em, segment)))
            {
                float3 middle = em.GetComponentData<RoadSegment>(segment).Curve.Position(0.5f);
                byte id = Core.Terrain.Layers.DistrictLayer.At(map, middle.xz);
                id = map.Districts.Contains(id) ? id : (byte)0;
                district = Core.Traffic.LorryBans.DistrictBan(PolicySession.Book, PolicySession.Catalog, id);
            }

            return map.LorryBans.For(SegmentKey(em, segment), district);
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
            // Road tunnels' dangerous-goods categories (issue #235): their lanes keep out the loads each forbids.
            Dictionary<Entity, Core.Underground.TunnelAdr> dangerousGoods = Underground.TunnelOperationsSystem.Categories(em);
            foreach (Entity segment in segmentEntities)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                CrossSection section = WithSpeedPolicy(SegmentCrossSection.Read(em, segment), data); // issue #319
                (VehicleMask filterAtStart, VehicleMask filterAtEnd) = ModalFilterEditor.ReadInput(em, segment); // issue #168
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
                    // Heavy-traffic bans on the road or its district (issue #167).
                    Lorries = LorryBanOf(em, segment, section),
                    DangerousGoods = dangerousGoods.TryGetValue(segment, out Core.Underground.TunnelAdr adr) ? adr : Core.Underground.TunnelAdr.Auto,
                    FilterAtStart = filterAtStart,
                    FilterAtEnd = filterAtEnd,
                    // A landmark deck's advisory speed (issue #591).
                    AdvisorySpeed = em.HasComponent<LandmarkDeck>(segment) ? em.GetComponentData<LandmarkDeck>(segment).AdvisorySpeed : 0f,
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
