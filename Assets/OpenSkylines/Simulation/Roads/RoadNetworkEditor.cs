using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Every change to the road graph goes through here: building roads (with
    /// snapping, splitting and new junctions where roads cross) and bulldozing.
    /// Called from commands at a tick boundary, on the main thread. The read-only
    /// queries (FindNode, FindSegment) are also used by the road tool for its
    /// preview, so the preview snaps exactly like the real build.
    /// </summary>
    public static class RoadNetworkEditor
    {
        public static Entity GetOrCreateNetwork(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(RoadNetwork));
            if (query.TryGetSingletonEntity<RoadNetwork>(out Entity network))
            {
                return network;
            }

            network = em.CreateEntity(typeof(RoadNetwork));
            em.SetName(network, "RoadNetwork");
            return network;
        }

        public static uint GetVersion(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(RoadNetwork));
            return query.TryGetSingleton(out RoadNetwork network) ? network.Version : 0u;
        }

        // ---------------------------------------------------------------- queries

        /// <summary>Closest node within radius of p (on XZ), or Entity.Null.</summary>
        public static Entity FindNode(EntityManager em, float3 p, float radius)
        {
            using var query = em.CreateEntityQuery(typeof(RoadNode));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadNode> nodes = query.ToComponentDataArray<RoadNode>(Allocator.Temp);

            Entity best = Entity.Null;
            float bestSq = radius * radius;
            for (int i = 0; i < nodes.Length; i++)
            {
                float d = Bezier3.DistanceSqXZ(nodes[i].Position, p);
                if (d <= bestSq)
                {
                    bestSq = d;
                    best = entities[i];
                }
            }

            return best;
        }

        /// <summary>Closest segment within radius of p (on XZ), or Entity.Null; t is the closest point on it.</summary>
        public static Entity FindSegment(EntityManager em, float3 p, float radius, out float t)
        {
            using var query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);

            Entity best = Entity.Null;
            float bestDistance = radius;
            t = 0f;
            for (int i = 0; i < segments.Length; i++)
            {
                Bezier3 curve = segments[i].Curve;
                float4 bounds = curve.BoundsXZ();
                if (p.x < bounds.x - radius || p.x > bounds.z + radius || p.z < bounds.y - radius || p.z > bounds.w + radius)
                {
                    continue;
                }

                float ct = curve.ClosestT(p);
                float d = math.sqrt(Bezier3.DistanceSqXZ(curve.Position(ct), p));
                if (d <= bestDistance)
                {
                    bestDistance = d;
                    best = entities[i];
                    t = ct;
                }
            }

            return best;
        }

        /// <summary>
        /// Where a road drawn to p would attach: an existing node, a point on a
        /// segment, or p itself. Used by the tool preview and by BuildRoad.
        /// </summary>
        public static float3 SnapPoint(EntityManager em, float3 p, out bool snapped)
        {
            Entity node = FindNode(em, p, RoadSpec.SnapRadius);
            if (node != Entity.Null)
            {
                snapped = true;
                return em.GetComponentData<RoadNode>(node).Position;
            }

            Entity segment = FindSegment(em, p, RoadSpec.SnapRadius, out float t);
            if (segment != Entity.Null)
            {
                snapped = true;
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                float along = t * data.Length;
                if (along < RoadSpec.SnapRadius)
                {
                    return em.GetComponentData<RoadNode>(data.Start).Position;
                }

                if (data.Length - along < RoadSpec.SnapRadius)
                {
                    return em.GetComponentData<RoadNode>(data.End).Position;
                }

                return data.Curve.Position(t);
            }

            snapped = false;
            return new float3(p.x, 0f, p.z);
        }

        /// <summary>Whether a road along this curve would be accepted by BuildRoad (ignoring snapping).</summary>
        public static bool IsBuildable(in Bezier3 curve)
        {
            if (curve.Length() < RoadSpec.MinSegmentLength)
            {
                return false;
            }

            float4 bounds = curve.BoundsXZ();
            if (MapSession.HasMap)
            {
                TerrainMap terrain = MapSession.Current;
                MapDefinition map = terrain.Definition;
                if (!map.Contains(bounds.xy) || !map.Contains(bounds.zw))
                {
                    return false;
                }

                // No roads through water (sea, rivers, lakes) until there are bridges.
                int steps = math.max(2, (int)(curve.Length() / map.CellSize));
                for (int i = 0; i <= steps; i++)
                {
                    float3 p = curve.Position(i / (float)steps);
                    if (terrain.IsWater(p.xz))
                    {
                        return false;
                    }
                }

                return true;
            }

            float limit = SimConstants.MapHalfSize;
            return bounds.x >= -limit && bounds.y >= -limit && bounds.z <= limit && bounds.w <= limit;
        }

        // ---------------------------------------------------------------- edits

        /// <summary>
        /// Builds a road along the curve. Ends snap to nearby nodes or split nearby
        /// segments; wherever the road crosses an existing road, both are split and
        /// joined with a junction. Returns the number of segments created.
        /// </summary>
        public static int BuildRoad(EntityManager em, Bezier3 curve) =>
            BuildRoad(em, curve, TerraformContext.ScenarioEditor, out _);

        /// <summary>
        /// Builds a road and, with a map open, grades the ground under each new
        /// segment through layer 1. The grading is priced in the given context.
        /// </summary>
        public static int BuildRoad(EntityManager em, Bezier3 curve, TerraformContext context, out TerraformResult grading)
        {
            grading = default;
            curve.A.y = curve.B.y = curve.C.y = curve.D.y = 0f;
            if (!IsBuildable(curve))
            {
                return 0;
            }

            GetOrCreateNetwork(em);
            var touched = new HashSet<Entity>();

            Entity startNode = ResolveEndpoint(em, curve.A, touched);
            Entity endNode = ResolveEndpoint(em, curve.D, touched);
            if (startNode == endNode)
            {
                Commit(em, touched);
                return 0;
            }

            curve = curve.WithEnds(Position(em, startNode), Position(em, endNode));
            float length = curve.Length();

            // Junctions where the new road crosses existing segments.
            var stops = new List<(float t, Entity node)> { (0f, startNode), (1f, endNode) };
            foreach (var crossing in CollectCrossings(em, curve, length, startNode, endNode))
            {
                Entity node = JoinAtCrossing(em, crossing.segment, crossing.tOnSegment, crossing.point, stops, touched);
                stops.Add((crossing.tOnRoad, node));
            }

            stops.Sort((x, y) => x.t.CompareTo(y.t));

            int created = 0;
            for (int i = 1; i < stops.Count; i++)
            {
                (float t0, Entity n0) = stops[i - 1];
                (float t1, Entity n1) = stops[i];
                if (n0 == n1)
                {
                    continue;
                }

                Bezier3 piece = curve.Sub(t0, t1).WithEnds(Position(em, n0), Position(em, n1));
                if (DuplicateOf(em, n0, n1, piece))
                {
                    continue;
                }

                Entity segment = CreateSegment(em, n0, n1, piece);
                if (MapSession.HasMap)
                {
                    TerraformResult result = RoadGrading.Grade(MapSession.Current, em.GetComponentData<RoadSegment>(segment),
                        Position(em, n0).y, Position(em, n1).y, context, out float3[] profile);
                    grading.Volume += result.Volume;
                    grading.Cost += result.Cost;
                    grading.Applied |= result.Applied;

                    // Keep the curve's inner control points at the profile's heights.
                    RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                    data.Curve.B.y = profile[profile.Length / 3].y;
                    data.Curve.C.y = profile[profile.Length * 2 / 3].y;
                    em.SetComponentData(segment, data);
                }

                touched.Add(n0);
                touched.Add(n1);
                created++;
            }

            Commit(em, touched);
            return created;
        }

        /// <summary>Removes the segment closest to p within radius. Nodes left with no road are removed too.</summary>
        public static bool Bulldoze(EntityManager em, float3 p, float radius)
        {
            Entity segment = FindSegment(em, p, radius, out _);
            if (segment == Entity.Null)
            {
                return false;
            }

            var touched = new HashSet<Entity>();
            RemoveSegment(em, segment, touched, removeOrphanNodes: true);
            Commit(em, touched);
            return true;
        }

        /// <summary>The segment joining two nodes, or Entity.Null.</summary>
        public static Entity SegmentBetween(EntityManager em, Entity a, Entity b)
        {
            DynamicBuffer<NodeSegment> buffer = em.GetBuffer<NodeSegment>(a);
            for (int i = 0; i < buffer.Length; i++)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(buffer[i].Segment);
                if ((s.Start == a && s.End == b) || (s.Start == b && s.End == a))
                {
                    return buffer[i].Segment;
                }
            }

            return Entity.Null;
        }

        // ---------------------------------------------------------------- internals

        /// <summary>
        /// Whether the nodes are already joined by a segment along (nearly) the same
        /// path. Two different roads between the same nodes, such as a straight one
        /// and a curve, are allowed.
        /// </summary>
        static bool DuplicateOf(EntityManager em, Entity a, Entity b, in Bezier3 piece)
        {
            float3 middle = piece.Position(0.5f);
            DynamicBuffer<NodeSegment> buffer = em.GetBuffer<NodeSegment>(a);
            for (int i = 0; i < buffer.Length; i++)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(buffer[i].Segment);
                bool sameEnds = (s.Start == a && s.End == b) || (s.Start == b && s.End == a);
                if (sameEnds && Bezier3.DistanceSqXZ(s.Curve.Position(0.5f), middle) < RoadSpec.HalfWidth * RoadSpec.HalfWidth)
                {
                    return true;
                }
            }

            return false;
        }

        static float3 Position(EntityManager em, Entity node) => em.GetComponentData<RoadNode>(node).Position;

        static Entity ResolveEndpoint(EntityManager em, float3 p, HashSet<Entity> touched)
        {
            Entity node = FindNode(em, p, RoadSpec.SnapRadius);
            if (node != Entity.Null)
            {
                return node;
            }

            Entity segment = FindSegment(em, p, RoadSpec.SnapRadius, out float t);
            if (segment != Entity.Null)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                float along = t * data.Length;
                if (along < RoadSpec.SnapRadius)
                {
                    return data.Start;
                }

                if (data.Length - along < RoadSpec.SnapRadius)
                {
                    return data.End;
                }

                return SplitSegment(em, segment, t, touched);
            }

            node = CreateNode(em, OnGround(p));
            touched.Add(node);
            return node;
        }

        static List<(Entity segment, float tOnSegment, float tOnRoad, float3 point)> CollectCrossings(
            EntityManager em, in Bezier3 curve, float length, Entity startNode, Entity endNode)
        {
            var result = new List<(Entity, float, float, float3)>();
            var found = new List<RoadGeometry.Crossing>();

            using var query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);

            for (int i = 0; i < segments.Length; i++)
            {
                found.Clear();
                RoadGeometry.FindCrossings(curve, length, segments[i].Curve, segments[i].Length, found);
                foreach (RoadGeometry.Crossing c in found)
                {
                    // Crossings at the new road's own ends are already joined.
                    if (Bezier3.DistanceSqXZ(c.Point, curve.A) < RoadSpec.SnapRadius * RoadSpec.SnapRadius ||
                        Bezier3.DistanceSqXZ(c.Point, curve.D) < RoadSpec.SnapRadius * RoadSpec.SnapRadius)
                    {
                        continue;
                    }

                    result.Add((entities[i], c.TB, c.TA, c.Point));
                }
            }

            // Split each existing segment from its far end backwards, so a segment
            // crossed twice still has valid parameters for the second split.
            result.Sort((x, y) =>
            {
                int bySegment = x.Item1.Index.CompareTo(y.Item1.Index);
                return bySegment != 0 ? bySegment : y.Item2.CompareTo(x.Item2);
            });
            return result;
        }

        static Entity JoinAtCrossing(EntityManager em, Entity segment, float t, float3 point,
            List<(float t, Entity node)> stops, HashSet<Entity> touched)
        {
            const float merge = RoadSpec.JunctionMergeRadius * RoadSpec.JunctionMergeRadius;

            // Another crossing (for example the four arms of an existing junction)
            // may already have made a node here.
            foreach ((float _, Entity node) in stops)
            {
                if (Bezier3.DistanceSqXZ(Position(em, node), point) < merge)
                {
                    return node;
                }
            }

            if (!em.Exists(segment))
            {
                // Split earlier in this build; find the piece that holds the point now.
                segment = FindSegment(em, point, 1f, out t);
                if (segment == Entity.Null)
                {
                    Entity lone = CreateNode(em, OnGround(point));
                    touched.Add(lone);
                    return lone;
                }
            }

            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            if (Bezier3.DistanceSqXZ(Position(em, data.Start), point) < merge)
            {
                return data.Start;
            }

            if (Bezier3.DistanceSqXZ(Position(em, data.End), point) < merge)
            {
                return data.End;
            }

            return SplitSegment(em, segment, t, touched);
        }

        /// <summary>Height of the ground for a new free-standing node, or 0 with no map.</summary>
        static float3 OnGround(float3 p) => new float3(p.x, MapSession.HasMap ? MapSession.Current.HeightAt(p.xz) : 0f, p.z);

        static Entity CreateNode(EntityManager em, float3 position)
        {
            Entity node = em.CreateEntity(typeof(RoadNode), typeof(NodeSegment), typeof(PersistentId));
            em.SetComponentData(node, new RoadNode { Position = position });
            em.SetComponentData(node, new PersistentId { Value = PersistentIds.Take(em) });
            return node;
        }

        static Entity CreateSegment(EntityManager em, Entity start, Entity end, Bezier3 curve)
        {
            Entity segment = em.CreateEntity(typeof(RoadSegment), typeof(PersistentId));
            em.SetComponentData(segment, new PersistentId { Value = PersistentIds.Take(em) });
            em.SetComponentData(segment, new RoadSegment
            {
                Start = start,
                End = end,
                Curve = curve,
                Length = curve.Length(),
            });
            em.GetBuffer<NodeSegment>(start).Add(new NodeSegment { Segment = segment });
            em.GetBuffer<NodeSegment>(end).Add(new NodeSegment { Segment = segment });
            return segment;
        }

        /// <summary>Splits a segment at t with a new node; returns the node.</summary>
        static Entity SplitSegment(EntityManager em, Entity segment, float t, HashSet<Entity> touched)
        {
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            data.Curve.Split(t, out Bezier3 left, out Bezier3 right);

            Entity node = CreateNode(em, left.D);
            RemoveSegment(em, segment, touched, removeOrphanNodes: false);
            CreateSegment(em, data.Start, node, left);
            CreateSegment(em, node, data.End, right);
            touched.Add(node);
            touched.Add(data.Start);
            touched.Add(data.End);
            return node;
        }

        static void RemoveSegment(EntityManager em, Entity segment, HashSet<Entity> touched, bool removeOrphanNodes)
        {
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            foreach (Entity node in new[] { data.Start, data.End })
            {
                DynamicBuffer<NodeSegment> buffer = em.GetBuffer<NodeSegment>(node);
                for (int i = buffer.Length - 1; i >= 0; i--)
                {
                    if (buffer[i].Segment == segment)
                    {
                        buffer.RemoveAt(i);
                    }
                }

                touched.Add(node);
            }

            em.DestroyEntity(segment);

            if (removeOrphanNodes)
            {
                foreach (Entity node in new[] { data.Start, data.End })
                {
                    if (em.Exists(node) && em.GetBuffer<NodeSegment>(node).Length == 0)
                    {
                        em.DestroyEntity(node);
                    }
                }
            }
        }

        /// <summary>Recomputes junction trims at every touched node and bumps revisions.</summary>
        static void Commit(EntityManager em, HashSet<Entity> touched)
        {
            Entity networkEntity = GetOrCreateNetwork(em);
            RoadNetwork network = em.GetComponentData<RoadNetwork>(networkEntity);
            network.Version++;
            em.SetComponentData(networkEntity, network);
            uint version = network.Version;

            var arms = new List<RoadGeometry.NodeArm>();
            var segments = new List<Entity>();
            var trims = new float[8];

            // Sorted so the result never depends on HashSet ordering.
            var nodes = new List<Entity>(touched);
            nodes.Sort((a, b) => a.Index.CompareTo(b.Index));

            foreach (Entity node in nodes)
            {
                if (!em.Exists(node))
                {
                    continue;
                }

                arms.Clear();
                segments.Clear();
                DynamicBuffer<NodeSegment> buffer = em.GetBuffer<NodeSegment>(node);
                for (int i = 0; i < buffer.Length; i++)
                {
                    Entity s = buffer[i].Segment;
                    RoadSegment data = em.GetComponentData<RoadSegment>(s);
                    segments.Add(s);
                    arms.Add(new RoadGeometry.NodeArm
                    {
                        Direction = RoadGeometry.ArmDirection(data.Curve, data.Start == node),
                        SegmentLength = data.Length,
                    });
                }

                if (trims.Length < arms.Count)
                {
                    trims = new float[arms.Count];
                }

                RoadGeometry.ComputeTrims(arms, trims);

                for (int i = 0; i < segments.Count; i++)
                {
                    RoadSegment data = em.GetComponentData<RoadSegment>(segments[i]);
                    if (data.Start == node)
                    {
                        data.StartTrim = trims[i];
                    }
                    else
                    {
                        data.EndTrim = trims[i];
                    }

                    data.Revision = version;
                    em.SetComponentData(segments[i], data);
                }

                RoadNode nodeData = em.GetComponentData<RoadNode>(node);
                nodeData.Revision = version;
                em.SetComponentData(node, nodeData);
            }
        }
    }
}
