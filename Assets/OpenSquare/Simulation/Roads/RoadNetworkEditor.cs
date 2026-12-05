using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Bridges;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Underground;
using OpenSquare.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Roads
{
    /// <summary>
    /// Every change to the road graph goes through here: building roads (with
    /// snapping, splitting and new junctions where roads cross) and bulldozing.
    /// Called from commands at a tick boundary, on the main thread. The read-only
    /// queries (FindNode, FindSegment) are also used by the road tool for its
    /// preview, so the preview snaps exactly like the real build.
    /// </summary>
    public static partial class RoadNetworkEditor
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

        static float s_EndpointSnap = RoadSpec.SnapRadius;

        /// <summary>
        /// Runs <paramref name="build"/> (a <see cref="BuildRoad(EntityManager, Bezier3, CrossSection, RoadVerticalMode, TerraformContext, out TerraformResult, out RoadGrading.StructureResult)"/>
        /// or <see cref="Plan(EntityManager, Bezier3, CrossSection, RoadVerticalMode, TerraformContext)"/>) with the
        /// ends joining existing roads within <paramref name="radius"/> metres instead of
        /// <see cref="RoadSpec.SnapRadius"/>: roads laid side by side closer than that
        /// must not join each other at their ends.
        /// </summary>
        public static T WithEndpointSnap<T>(float radius, System.Func<T> build)
        {
            float old = s_EndpointSnap;
            s_EndpointSnap = math.max(0.01f, radius);
            try
            {
                return build();
            }
            finally
            {
                s_EndpointSnap = old;
            }
        }

        // ---------------------------------------------------------------- spatial index (issue #566)

        static World s_IndexWorld;
        static RoadSpatialGrid s_NodeGrid, s_SegmentGrid;
        static readonly Dictionary<int, Entity> s_NodeOf = new Dictionary<int, Entity>(), s_SegmentOf = new Dictionary<int, Entity>();

        /// <summary>How much wider than asked the index is searched, metres, so rounding never leaves out what the scan finds.</summary>
        const float IndexPad = 0.05f;

        /// <summary>
        /// Runs <paramref name="build"/> with a spatial index of the road nodes and
        /// segments (a <see cref="RoadSpatialGrid"/>), so <see cref="FindNode"/>,
        /// <see cref="FindSegment(EntityManager, float3, float, out float)"/> and the
        /// crossing search look only near where they are asked instead of at every
        /// road: an import of thousands of streets (<c>ImportStreetsCommand</c>) is
        /// then about linear rather than quadratic. The answers are the plain scan's
        /// (candidates are tested as the scan tests them, ties to the lower entity
        /// index in both). The index is built here from the world and kept up to date
        /// by the editor's own changes; it is only for a batch of edits that run
        /// inside <paramref name="build"/>, through this editor, on one world.
        /// </summary>
        public static T WithSpatialIndex<T>(EntityManager em, System.Func<T> build)
        {
            if (s_IndexWorld != null)
            {
                return build(); // already indexed (a nested batch)
            }

            s_NodeGrid = new RoadSpatialGrid();
            s_SegmentGrid = new RoadSpatialGrid();
            s_NodeOf.Clear();
            s_SegmentOf.Clear();
            using (var nodes = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNode>()))
            using (NativeArray<Entity> entities = nodes.ToEntityArray(Allocator.Temp))
            using (NativeArray<RoadNode> data = nodes.ToComponentDataArray<RoadNode>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++) IndexNode(entities[i], data[i].Position);
            }

            using (var segments = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>()))
            using (NativeArray<Entity> entities = segments.ToEntityArray(Allocator.Temp))
            using (NativeArray<RoadSegment> data = segments.ToComponentDataArray<RoadSegment>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++) IndexSegment(entities[i], data[i].Curve);
            }

            s_IndexWorld = em.World;
            try
            {
                return build();
            }
            finally
            {
                s_IndexWorld = null;
                s_NodeGrid = s_SegmentGrid = null;
                s_NodeOf.Clear();
                s_SegmentOf.Clear();
            }
        }

        /// <summary>Whether the queries on this world go through the spatial index.</summary>
        static bool Indexed(EntityManager em) => s_IndexWorld != null && em.World == s_IndexWorld;

        static void IndexNode(Entity node, float3 position)
        {
            s_NodeOf[node.Index] = node;
            s_NodeGrid.Add(node.Index, position.x, position.z);
        }

        /// <summary>A segment's box is its curve's control points' on the ground, which never change once it is laid (only heights do).</summary>
        static void IndexSegment(Entity segment, in Bezier3 curve)
        {
            float4 b = curve.BoundsXZ();
            s_SegmentOf[segment.Index] = segment;
            s_SegmentGrid.Add(segment.Index, b.x, b.y, b.z, b.w);
        }

        static void Unindex(RoadSpatialGrid grid, Dictionary<int, Entity> of, Entity e)
        {
            if (of.TryGetValue(e.Index, out Entity held) && held == e)
            {
                of.Remove(e.Index);
                grid.Remove(e.Index);
            }
        }

        // ---------------------------------------------------------------- queries

        /// <summary>Closest node within radius of p (on XZ), or Entity.Null; of nodes as near, the lowest entity index.</summary>
        public static Entity FindNode(EntityManager em, float3 p, float radius)
        {
            Entity best = Entity.Null;
            float radiusSq = radius * radius, bestSq = radiusSq;
            if (Indexed(em))
            {
                // The spatial index (issue #566): only the nodes near p, tested as the scan below tests them.
                var near = new List<int>();
                s_NodeGrid.Query(p.x - radius - IndexPad, p.z - radius - IndexPad, p.x + radius + IndexPad, p.z + radius + IndexPad, near);
                foreach (int key in near)
                {
                    Entity e = s_NodeOf[key];
                    if (!em.Exists(e) || !em.HasComponent<RoadNode>(e)) continue;
                    float d = Bezier3.DistanceSqXZ(em.GetComponentData<RoadNode>(e).Position, p);
                    if (d <= radiusSq && RoadSpatialGrid.Nearer(d, e.Index, bestSq, best.Index, best != Entity.Null))
                    {
                        bestSq = d;
                        best = e;
                    }
                }

                return best;
            }

            using var query = em.CreateEntityQuery(typeof(RoadNode));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadNode> nodes = query.ToComponentDataArray<RoadNode>(Allocator.Temp);
            for (int i = 0; i < nodes.Length; i++)
            {
                float d = Bezier3.DistanceSqXZ(nodes[i].Position, p);
                if (d <= radiusSq && RoadSpatialGrid.Nearer(d, entities[i].Index, bestSq, best.Index, best != Entity.Null))
                {
                    bestSq = d;
                    best = entities[i];
                }
            }

            return best;
        }

        /// <summary>Closest segment within radius of p (on XZ), or Entity.Null; t is the closest point on it.</summary>
        public static Entity FindSegment(EntityManager em, float3 p, float radius, out float t) => FindSegment(em, p, radius, out t, null);

        /// <summary>The nearest segment of one network (roads, tram track or railway) within <paramref name="radius"/>; null network for any.</summary>
        public static Entity FindSegment(EntityManager em, float3 p, float radius, out float t, Core.Roads.Lanes.TrackNetwork? network)
        {
            Entity best = Entity.Null;
            float bestDistance = radius;
            t = 0f;
            if (Indexed(em))
            {
                // The spatial index (issue #566): only the segments whose bounds come near p.
                var near = new List<int>();
                s_SegmentGrid.Query(p.x - radius - IndexPad, p.z - radius - IndexPad, p.x + radius + IndexPad, p.z + radius + IndexPad, near);
                foreach (int key in near)
                {
                    Entity e = s_SegmentOf[key];
                    if (!em.Exists(e) || !em.HasComponent<RoadSegment>(e)) continue;
                    TrySegment(em, e, em.GetComponentData<RoadSegment>(e).Curve, p, radius, network, ref best, ref bestDistance, ref t);
                }

                return best;
            }

            using var query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                TrySegment(em, entities[i], segments[i].Curve, p, radius, network, ref best, ref bestDistance, ref t);
            }

            return best;
        }

        /// <summary>One segment of <see cref="FindSegment(EntityManager, float3, float, out float, Core.Roads.Lanes.TrackNetwork?)"/>: nearer, or as near with a lower entity index.</summary>
        static void TrySegment(EntityManager em, Entity segment, in Bezier3 curve, float3 p, float radius, Core.Roads.Lanes.TrackNetwork? network,
            ref Entity best, ref float bestDistance, ref float t)
        {
            float4 bounds = curve.BoundsXZ();
            if (p.x < bounds.x - radius || p.x > bounds.z + radius || p.z < bounds.y - radius || p.z > bounds.w + radius)
            {
                return;
            }

            float ct = curve.ClosestT(p);
            float d = math.sqrt(Bezier3.DistanceSqXZ(curve.Position(ct), p));
            if (d <= radius && RoadSpatialGrid.Nearer(d, segment.Index, bestDistance, best.Index, best != Entity.Null) &&
                (network == null || SegmentCrossSection.Read(em, segment).Network == network.Value))
            {
                bestDistance = d;
                best = segment;
                t = ct;
            }
        }

        /// <summary>
        /// Where a road drawn to p would attach: an existing node, a point on a
        /// segment, or p itself. Used by the tool preview and by BuildRoad.
        /// </summary>
        public static float3 SnapPoint(EntityManager em, float3 p, out bool snapped)
        {
            // As BuildRoad snaps an end on the ground: not to a landmark deck's middle overhead (#591).
            float level = OnGround(p).y;
            Entity node = FindJoinableNode(em, p, RoadSpec.SnapRadius, level);
            if (node != Entity.Null)
            {
                snapped = true;
                return em.GetComponentData<RoadNode>(node).Position;
            }

            Entity segment = FindJoinableSegment(em, p, RoadSpec.SnapRadius, level, out float t);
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
        public static int BuildRoad(EntityManager em, Bezier3 curve, TerraformContext context, out TerraformResult grading) =>
            BuildRoad(em, curve, null, context, out grading);

        /// <summary>The cross-section new roads get when none is given: the default preset for the game's traffic side.</summary>
        public static CrossSection DefaultCrossSection() =>
            RoadPresets.Get(RoadPresets.Default, GameSetup.Current.TrafficSides.Road);

        /// <summary>
        /// Builds a road with the given cross-section (null for the default preset)
        /// and grades the ground under each new segment through layer 1, priced in
        /// the given context. Segments of existing roads split by the new one keep
        /// their own cross-sections.
        /// </summary>
        public static int BuildRoad(EntityManager em, Bezier3 curve, CrossSection section, TerraformContext context, out TerraformResult grading) =>
            BuildRoad(em, curve, section, RoadVerticalMode.FollowTerrain, context, out grading, out _);

        /// <summary>
        /// Works out what building a road would do, changing nothing: whether it is
        /// allowed, its profile, earthworks, viaducts and price. The road tool's
        /// preview and <see cref="BuildRoad(EntityManager, Bezier3, CrossSection, RoadVerticalMode, TerraformContext, out TerraformResult, out RoadGrading.StructureResult)"/>
        /// both use it, so the preview never promises what the build refuses.
        /// </summary>
        public static RoadPlan Plan(EntityManager em, Bezier3 curve, CrossSection section, RoadVerticalMode mode, TerraformContext context,
            DigMethod? dig = null, TunnelLayout layout = TunnelLayout.Auto, RoadShape shape = default)
        {
            RoadPlan plan = Plan(em, curve, section, mode, context, estimate: true, dig, layout, shape);
            section ??= DefaultCrossSection();
            plan.StateRoad = RoadCosts.IsState(section);
            if (plan.Valid && context != TerraformContext.ScenarioEditor)
            {
                Bezier3 flat = curve;
                flat.A.y = flat.B.y = flat.C.y = flat.D.y = 0f;
                plan.Construction = OpenSquare.Simulation.Utilities.UtilityEditor.RoadBuildCost(section, flat, flat.Length());   // trenches by the ground (#233)
                plan.UpkeepPerYearCents = RoadCosts.UpkeepPerYear(section, flat.Length()).Total;
                if (plan.Bridges.Count > 0)
                {
                    plan.UpkeepPerYearCents += BridgeUpkeepPerYearCents(plan.Bridges, section.TotalWidth);   // #153
                }

                if (context == TerraformContext.Game)
                {
                    // How long the road outside its tunnels takes to build (#152), as BuildRoad will schedule it.
                    var works = new RoadBuildQuantities
                    {
                        Class = section.Class,
                        Width = section.TotalWidth,
                        Length = math.max(0.0, flat.Length() - plan.Tunnel.Length),
                        Cut = plan.Earthworks.Cut,
                        Fill = plan.Earthworks.Fill,
                        StructureLength = plan.Structures.Length,
                        Structures = plan.Structures.Bridges,
                        DigCostBp = MapSession.HasMap && plan.Profile.Count > 0
                            ? RoadGrading.CuttingDigCostBp(MapSession.Current, plan.Profile.ToArray(),
                                plan.OnStructure.Count == plan.Profile.Count ? plan.OnStructure.ToArray() : null, 0f)
                            : 10_000,
                    };
                    plan.BuildDays = works.Length > 0.5
                        ? OpenSquare.Core.Setup.ConstructionSpeeds.Days(RoadWorksRules.Current.BuildDays(works), OpenSquare.Core.Setup.GameSetup.Current.ConstructionSpeed)
                        : 0;
                }
            }

            return plan;
        }

        static RoadPlan Plan(EntityManager em, Bezier3 curve, CrossSection section, RoadVerticalMode mode, TerraformContext context, bool estimate,
            DigMethod? dig = null, TunnelLayout layout = TunnelLayout.Auto, RoadShape shape = default)
        {
            var plan = new RoadPlan { Mode = mode, Dig = dig, Layout = layout, Shape = shape };
            section ??= DefaultCrossSection();
            // A railway climbs only as steeply as its kind allows (1.25 % for mixed main lines, 3.5 % high speed).
            plan.MaxGrade = RailSections.RailOf(section) is Core.Rail.RailCrossSection rail
                ? Core.Rail.RailRules.Current.MaxGradeOf(rail) // a rack system its own (#427: Locher 48 %)
                : RoadEngineering.MaxGrade(section.Class);
            if (section.Validate().Count > 0)
            {
                plan.Issue = RoadPlan.Problem.BadCrossSection;
                return plan;
            }

            // A railway curves no tighter than its kind's least radius (a train slows for any curve too tight for its line speed).
            if (RailSections.RailOf(section) is Core.Rail.RailCrossSection railway)
            {
                plan.Railway = true;
                plan.Radius = RailSections.MinRadius(curve);
                plan.LeastRadius = Core.Rail.RailRules.Current.MinCurveRadius(railway.Kind, 0f, railway.GaugeMm);
                if (plan.Radius < plan.LeastRadius)
                {
                    plan.Issue = RoadPlan.Problem.TooTightCurve;
                    return plan;
                }
            }
            else
            {
                // A road curves no tighter than its class's least radius for its design speed outside towns;
                // an urban street may, and traffic slows to the advised speed there (RoadCurves).
                float limitKmh = section.SpeedLimit * 3.6f;
                plan.Radius = RailSections.MinRadius(curve);
                plan.LeastRadius = RoadCurves.MinRadius(section.Class, limitKmh);
                if (RoadCurves.Refuses(section.Class, plan.Radius, limitKmh))
                {
                    plan.Issue = RoadPlan.Problem.TooTightCurve;
                    return plan;
                }

                plan.AdvisedSpeedKmh = RoadCurves.AdvisedSpeedKmh(section.Class, plan.Radius, limitKmh);
            }

            curve.A.y = curve.B.y = curve.C.y = curve.D.y = 0f;
            float flatLength = curve.Length();
            if (flatLength < RoadSpec.MinSegmentLength)
            {
                plan.Issue = RoadPlan.Problem.TooShort;
                return plan;
            }

            if (!InsideMap(curve))
            {
                plan.Issue = RoadPlan.Problem.OutsideMap;
                return plan;
            }

            // As BuildRoad resolves them, at the level each new end would stand (a landmark deck joins only at its own, #591).
            Entity startNode = PeekEndpoint(em, curve.A, out float3 start, out bool startFree, EndElevation(mode, shape.StartElevation));
            Entity endNode = PeekEndpoint(em, curve.D, out float3 end, out bool endFree, EndElevation(mode, shape.EndElevation));

            // Two systems' running tracks are kept apart outside the depots (#433): no metro end on a main line.
            if ((!startFree && KeepsApart(em, section, startNode, curve.A, plan)) || (!endFree && KeepsApart(em, section, endNode, curve.D, plan)))
            {
                plan.Issue = RoadPlan.Problem.SystemsApart;
                return plan;
            }

            // A road with an end on a road in the air is a ramp (#164): it comes down on structures
            // where high and on an embankment lower down, never as earth piled under the deck; its
            // free end stands on the ground. BuildRoad builds it with the plan's mode and shape.
            if (ViaductRamps.MustElevate(mode.Elevates(), !startFree && Aloft(start), !endFree && Aloft(end)))
            {
                mode = RoadVerticalMode.ConstantSlopeElevated;
                shape.StartElevation = shape.EndElevation = 0f;
                plan.Mode = mode;
                plan.Shape = shape;
                plan.Ramp = true;
            }

            // Bridges come with viaducts; other roads stay out of the water.
            if (!mode.Elevates() && !IsBuildable(curve))
            {
                plan.Issue = RoadPlan.Problem.Water;
                return plan;
            }

            if (startFree) start.y += EndElevation(mode, shape.StartElevation);
            if (endFree) end.y += EndElevation(mode, shape.EndElevation);
            var exempt = new HashSet<int>();
            if (mode.Tunnels())
            {
                AddSegmentsAt(em, startNode, exempt);
                AddSegmentsAt(em, endNode, exempt);
            }
            if (startNode != Entity.Null && startNode == endNode)
            {
                plan.Issue = RoadPlan.Problem.TooShort;
                return plan;
            }

            curve = curve.WithEnds(start, end);
            plan.StartHeight = start.y;
            plan.EndHeight = end.y;

            // Where it crosses other roads: a junction, or over or under them.
            var stops = new List<(float t, float height)> { (0f, start.y), (1f, end.y) };
            foreach (var crossing in CollectCrossings(em, curve, curve.Length(), startNode, endNode))
            {
                switch (DecideCrossing(em, crossing.segment, crossing.tOnSegment, crossing.tOnRoad, crossing.point,
                            start.y, end.y, section, mode, out float height))
                {
                    case CrossingKind.Junction when KeepsApart(em, section, crossing.segment, plan):
                        plan.Issue = RoadPlan.Problem.SystemsApart;
                        break;
                    case CrossingKind.Junction:
                        plan.Junctions++;
                        stops.Add((crossing.tOnRoad, height));
                        exempt.Add(crossing.segment.Index);
                        break;
                    case CrossingKind.Separate:
                        plan.GradeSeparations++;
                        if (plan.Valid && PierBlocks(em, crossing.segment, crossing.tOnSegment, crossing.tOnRoad, crossing.point,
                                start.y, end.y, mode, section.HalfWidth))
                        {
                            plan.Issue = RoadPlan.Problem.Pier;
                        }

                        break;
                    case CrossingKind.NoLevelCrossing:
                        plan.Issue = RoadPlan.Problem.LevelCrossing;
                        break;
                    default:
                        plan.Issue = RoadPlan.Problem.CrossingHeight;
                        plan.ClearanceShort = UnderDeckShort(em, crossing.segment, crossing.tOnSegment, crossing.tOnRoad, crossing.point,
                            start.y, end.y, section, mode);
                        break;
                }
            }

            stops.Sort((x, y) => x.t.CompareTo(y.t));
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            bool tunnels = map != null && mode.Tunnels();
            List<UndergroundVolume> underground = tunnels ? UndergroundIndex.Collect(em) : null;

            // Under water a tunnelled road dives to tunnel depth at its grade and climbs back out:
            // its bends are nodes of their own (breaks), so each piece keeps an even slope.
            var dives = new HashSet<float>();
            if (tunnels)
            {
                var bends = new List<(float t, float height)>();
                for (int i = 1; i < stops.Count; i++)
                {
                    TunnelDives.Plan(map, curve, stops[i - 1], stops[i], section, plan.MaxGrade, bends);
                }

                foreach ((float t, float height) bend in bends)
                {
                    stops.Add(bend);
                    dives.Add(bend.t);
                    plan.Breaks.Add(bend);
                }

                stops.Sort((x, y) => x.t.CompareTo(y.t));
            }

            // A tunnel runs on through a dive's bends: the pieces between junctions are assessed together.
            var group = new TunnelDives.Group();
            for (int i = 1; i < stops.Count; i++)
            {
                if (stops[i].t - stops[i - 1].t < 1e-4f)
                {
                    continue;
                }

                Bezier3 piece = curve.Sub(stops[i - 1].t, stops[i].t);
                float3[] profile = PieceProfile(map, piece, stops[i - 1].height, stops[i].height, mode, plan.MaxGrade);
                bool[] structure = map != null && Bridged(mode)
                    ? PlanBridges(em, map, piece, profile, section, plan)
                    : new bool[profile.Length];
                bool[] tunnel = tunnels ? UndergroundTunnels.InTunnel(map, profile, section.Class) : new bool[profile.Length];
                if (tunnels)
                {
                    group.Add(profile, tunnel, stops[i - 1].t, stops[i].t);
                    if (i == stops.Count - 1 || !dives.Contains(stops[i].t))
                    {
                        group.Assess(map, plan, section, dig, layout, underground, exempt, context == TerraformContext.Game);
                    }
                }

                if (mode != RoadVerticalMode.FollowTerrain)
                {
                    plan.Grade = math.max(plan.Grade, RoadGrading.SteepestGrade(profile));
                }

                plan.PieceStarts.Add(plan.Profile.Count);
                plan.Profile.AddRange(profile);
                plan.OnStructure.AddRange(structure);
                plan.InTunnel.AddRange(tunnel);
                if (map == null)
                {
                    continue;
                }

                for (int k = 0; k < profile.Length; k++)
                {
                    if (!structure[k] && !tunnel[k] && map.IsWater(profile[k].xz))
                    {
                        plan.Issue = plan.Valid ? RoadPlan.Problem.Water : plan.Issue;
                    }
                }

                if (!estimate)
                {
                    continue;
                }

                bool[] graded = mode == RoadVerticalMode.FollowTerrain ? null : structure;
                TerraformResult earth = RoadGrading.GradeOutsideTunnels(map, profile, graded, tunnel, section.HalfWidth, context, apply: false, walls: plan.Shape.Walls);

                // Retaining walls instead of slopes (issue #571): priced with the road's structures.
                if (plan.Shape.Walls)
                {
                    plan.Structures += new RoadGrading.StructureResult { Cost = RoadGrading.RoadWalls(map, profile, graded, tunnel, section.HalfWidth, context, 0, apply: false) / 100.0 };
                }

                plan.Earthworks.Volume += earth.Volume;
                plan.Earthworks.Cost += earth.Cost;
                plan.Earthworks.Cut += earth.Cut;
                plan.Earthworks.Fill += earth.Fill;
                plan.Structures += Bridged(mode)
                    ? Priced(plan.Bridges[plan.Bridges.Count - 1], context)
                    : RoadGrading.Structures(map, profile, structure, section.HalfWidth * 2f, context);
            }

            // A last piece too short to plan leaves its group unassessed.
            group.Assess(map, plan, section, dig, layout, underground, exempt, context == TerraformContext.Game);

            if (mode == RoadVerticalMode.FollowTerrain && plan.Profile.Count > 1)
            {
                plan.Grade = RoadGrading.SteepestGrade(plan.Profile.ToArray());
            }

            if (plan.Valid && plan.Tunnel.Problem != null)
            {
                plan.Issue = RoadPlan.Problem.Tunnel;
            }

            // Constant slopes keep to the class's limit (a little slack for rounding). Track keeps to it
            // even on the ground: a train cannot climb what a road may, so a railway over steep ground is graded or bridged.
            if (plan.Valid && (mode != RoadVerticalMode.FollowTerrain || section.Network != TrackNetwork.Road) && plan.Grade > plan.MaxGrade + 0.0005f)
            {
                plan.Issue = RoadPlan.Problem.TooSteep;
            }

            // How long it would have to be to climb from end to end within the limit (a ramp off a viaduct, #164).
            if (plan.Issue == RoadPlan.Problem.TooSteep)
            {
                float least = ViaductRamps.LeastLength(plan.EndHeight - plan.StartHeight, plan.MaxGrade);
                plan.LeastLength = least > flatLength + 0.5f ? least : 0f;
            }

            // Airport cones and protected views (issue #573): what the road raises off the ground keeps under them.
            if (plan.Valid)
            {
                CheckHeightLimits(map, plan, section.HalfWidth);
            }

            // Under a landmark bridge's deck (issue #571): its towers and piers, and the room under its underside.
            if (plan.Valid)
            {
                CheckUnderLandmarks(em, plan, section.HalfWidth, RoadEngineering.MinClearance(section.Class));
            }

            return plan;
        }

        static float3[] PieceProfile(TerrainMap map, in Bezier3 piece, float startHeight, float endHeight, RoadVerticalMode mode, float maxGrade)
        {
            if (mode != RoadVerticalMode.FollowTerrain)
            {
                return RoadGrading.ConstantProfile(piece, startHeight, endHeight);
            }

            if (map != null)
            {
                return RoadGrading.Profile(map, piece, startHeight, endHeight, maxGrade);
            }

            float3[] flat = RoadGrading.ConstantProfile(piece, startHeight, endHeight);
            return flat;
        }

        enum CrossingKind
        {
            Junction,
            Separate,
            Refused,
            /// <summary>Level, but a railway there forbids level crossings.</summary>
            NoLevelCrossing,
        }

        /// <summary>
        /// Whether a new road meets an existing one where they cross, or passes
        /// over or under it: a viaduct passes over a road it clears by that road's
        /// clearance plus the deck, and any road passes under a viaduct that clears
        /// it. Level roads join (the junction takes the existing road's height),
        /// on a viaduct only when the new road is carried on structures too (a
        /// junction in the air, #164); any other road meeting a viaduct, or a
        /// crossing too close to pass and too far apart to join, is refused.
        /// </summary>
        static CrossingKind DecideCrossing(EntityManager em, Entity segment, float tOnSegment, float tOnRoad, float3 point,
            float startHeight, float endHeight, CrossSection section, RoadVerticalMode mode, out float height)
        {
            RoadSegment existing = em.GetComponentData<RoadSegment>(segment);
            float ground = MapSession.HasMap ? MapSession.Current.HeightAt(point.xz) : 0f;
            height = existing.Curve.Position(tOnSegment).y;
            float mine = mode == RoadVerticalMode.FollowTerrain ? ground : math.lerp(startHeight, endHeight, tOnRoad);
            float over = mine - height;

            RoadClass below = em.HasComponent<RoadCrossSectionInfo>(segment)
                ? em.GetComponentData<RoadCrossSectionInfo>(segment).Class
                : RoadClass.Local;
            if (mode.Elevates() && over >= RoadEngineering.MinClearance(below) + RoadEngineering.DeckDepth)
            {
                return CrossingKind.Separate;
            }

            // Tunnels pass under what is above them, and roads pass over tunnels, with the tunnel's roof between.
            if (mode.Tunnels() && ground - mine >= RoadEngineering.TunnelFrom(section.Class)
                && -over >= RoadEngineering.MinClearance(section.Class) + RoadEngineering.TunnelRoof + RoadEngineering.TunnelFloor)
            {
                return CrossingKind.Separate;
            }

            if (existing.InTunnelAt(tOnSegment, ground, below)
                && over >= RoadEngineering.MinClearance(below) + RoadEngineering.TunnelRoof + RoadEngineering.TunnelFloor)
            {
                return CrossingKind.Separate;
            }

            bool existingOnStructure = existing.OnStructureAt(tOnSegment, ground);
            if (existingOnStructure && -over >= RoadEngineering.MinClearance(section.Class) + RoadEngineering.DeckDepth)
            {
                return CrossingKind.Separate;
            }

            // On the viaduct only a road carried on structures too, level with it there, joins it: in the air (#164).
            if (existingOnStructure && !ViaductRamps.JoinsAtHeight(mode.Elevates(), over, RoadEngineering.JoinTolerance))
            {
                return CrossingKind.Refused;
            }

            // A constant slope that meets a road far off its line would bend into a junction
            // it was not drawn to have; only roads close to level join.
            if (mode != RoadVerticalMode.FollowTerrain && math.abs(over) > RoadEngineering.JoinTolerance)
            {
                return CrossingKind.Refused;
            }

            // High-speed lines, metros and third-rail lines never cross a street on the level.
            if (RailSections.LevelCrossingForbidden(section, SegmentCrossSection.Read(em, segment)))
            {
                return CrossingKind.NoLevelCrossing;
            }

            return CrossingKind.Junction;
        }

        /// <summary>
        /// Whether a railway drawn with <paramref name="section"/> would join, at
        /// <paramref name="node"/> (or, with none, on the segment under <paramref name="at"/>),
        /// track of another system no train of its runs on (#433,
        /// <see cref="Core.Transit.TrainRoutes.TracksJoin"/>): the kinds go in the plan.
        /// </summary>
        static bool KeepsApart(EntityManager em, CrossSection section, Entity node, float3 at, RoadPlan plan)
        {
            if (RailSections.RailOf(section) == null) return false;
            if (node == Entity.Null)
            {
                Entity under = FindSegment(em, at, s_EndpointSnap, out _);
                return under != Entity.Null && KeepsApart(em, section, under, plan);
            }

            return MeetsApart(em, section, node, Entity.Null, plan);
        }

        /// <summary>Whether <paramref name="segment"/> rebuilt as <paramref name="section"/> would meet, at either end, track it must keep apart from (#433).</summary>
        static bool SystemsMeetAt(EntityManager em, Entity segment, CrossSection section)
        {
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            return MeetsApart(em, section, data.Start, segment, null) || MeetsApart(em, section, data.End, segment, null);
        }

        /// <summary>Whether a segment other than <paramref name="except"/> at <paramref name="node"/> (its own list of segments) is track to keep apart from.</summary>
        static bool MeetsApart(EntityManager em, CrossSection section, Entity node, Entity except, RoadPlan plan)
        {
            if (node == Entity.Null || !em.Exists(node) || !em.HasBuffer<NodeSegment>(node)) return false;
            using NativeArray<NodeSegment> at = em.GetBuffer<NodeSegment>(node, isReadOnly: true).ToNativeArray(Allocator.Temp);
            foreach (NodeSegment s in at)
            {
                if (s.Segment != except && em.Exists(s.Segment) && KeepsApart(em, section, s.Segment, plan)) return true;
            }

            return false;
        }

        static bool s_AllowSystemLinks;

        /// <summary>
        /// Junctions between two systems' tracks built while <see cref="AllowingSystemLinks"/>
        /// ran (#433): a real map's links, counted for the import's summary.
        /// </summary>
        public static int SystemLinksBuilt { get; private set; }

        /// <summary>
        /// Runs <paramref name="build"/> letting railways join track of another system
        /// (#433), counting each such junction in <see cref="SystemLinksBuilt"/> (reset
        /// here): a real map's metro-to-main-line links (a depot connection, a shared
        /// station throat) are imported as they stand, whatever order their pieces come
        /// in. The player's track tool never does this.
        /// </summary>
        public static T AllowingSystemLinks<T>(System.Func<T> build)
        {
            bool was = s_AllowSystemLinks;
            s_AllowSystemLinks = true;
            if (!was) SystemLinksBuilt = 0;
            try
            {
                return build();
            }
            finally
            {
                s_AllowSystemLinks = was;
            }
        }

        /// <summary>Whether a railway drawn with <paramref name="section"/> may not join <paramref name="segment"/>'s track (#433).</summary>
        static bool KeepsApart(EntityManager em, CrossSection section, Entity segment, RoadPlan plan)
        {
            if (RailSections.RailOf(section) is not Core.Rail.RailCrossSection mine ||
                RailSections.RailOf(SegmentCrossSection.Read(em, segment)) is not Core.Rail.RailCrossSection theirs ||
                Core.Transit.TrainRoutes.TracksJoin(mine.Kind, theirs.Kind))
            {
                return false;
            }

            // An import lets a real map's link through, and counts it.
            if (s_AllowSystemLinks)
            {
                if (plan != null) plan.SystemLinks++;
                return false;
            }

            if (plan != null) plan.ApartKinds = (mine.Kind, theirs.Kind);
            return true;
        }

        /// <summary>
        /// Where a road end would attach, without changing anything: the node it
        /// joins (or null) and the point with its height; <paramref name="free"/>
        /// when it would be a new node standing on its own (not on another road).
        /// </summary>
        static Entity PeekEndpoint(EntityManager em, float3 p, out float3 position, out bool free, float elevation = 0f)
        {
            free = false;
            // The same choice as ResolveEndpoint: a landmark deck's middle overhead is not joined (#591).
            float level = OnGround(p).y + elevation;
            Entity node = FindJoinableNode(em, p, s_EndpointSnap, level);
            if (node != Entity.Null)
            {
                position = Position(em, node);
                return node;
            }

            Entity segment = FindJoinableSegment(em, p, s_EndpointSnap, level, out float t);
            if (segment != Entity.Null)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                float along = t * data.Length;
                if (along < s_EndpointSnap)
                {
                    position = Position(em, data.Start);
                    return data.Start;
                }

                if (data.Length - along < s_EndpointSnap)
                {
                    position = Position(em, data.End);
                    return data.End;
                }

                position = data.Curve.Position(t);
                return Entity.Null;
            }

            position = OnGround(p);
            free = true;
            return Entity.Null;
        }

        static bool InsideMap(in Bezier3 curve)
        {
            float4 bounds = curve.BoundsXZ();
            if (MapSession.HasMap)
            {
                MapDefinition map = MapSession.Current.Definition;
                return map.Contains(bounds.xy) && map.Contains(bounds.zw);
            }

            float limit = SimConstants.MapHalfSize;
            return bounds.x >= -limit && bounds.y >= -limit && bounds.z <= limit && bounds.w <= limit;
        }

        /// <summary>
        /// Builds a road with the given cross-section (null for the default preset)
        /// and vertical mode. Following the terrain, the profile follows the ground
        /// and the ground is graded to it; with a constant slope the road rises
        /// evenly between its junctions, and the ground is cut and filled to it, or
        /// (elevated) the high parts go on a viaduct and only cuttings are dug.
        /// Earthworks are priced in the context; viaducts in <paramref name="structures"/>.
        /// A road whose <see cref="Plan"/> is not valid is not built (returns 0).
        /// </summary>
        public static int BuildRoad(EntityManager em, Bezier3 curve, CrossSection section, RoadVerticalMode mode, TerraformContext context,
            out TerraformResult grading, out RoadGrading.StructureResult structures, DigMethod? dig = null,
            TunnelLayout layout = TunnelLayout.Auto, RoadShape shape = default, List<Entity> createdSegments = null)
        {
            grading = default;
            structures = default;
            section ??= DefaultCrossSection();
            curve.A.y = curve.B.y = curve.C.y = curve.D.y = 0f;
            RoadPlan checkedPlan = Plan(em, curve, section, mode, context, estimate: false, dig, layout, shape);
            if (!checkedPlan.Valid)
            {
                return 0;
            }

            if (s_AllowSystemLinks) SystemLinksBuilt += checkedPlan.SystemLinks;

            // A ramp off a viaduct is built elevated, its free end on the ground (#164).
            mode = checkedPlan.Mode;
            shape = checkedPlan.Shape;

            // Tunnels are priced as road structures, like viaducts.
            structures.Length += checkedPlan.Tunnel.Length;
            structures.Cost += checkedPlan.Tunnel.Cost;

            GetOrCreateNetwork(em);
            var touched = new HashSet<Entity>();

            Entity startNode = ResolveEndpoint(em, curve.A, touched, EndElevation(mode, shape.StartElevation));
            Entity endNode = ResolveEndpoint(em, curve.D, touched, EndElevation(mode, shape.EndElevation));
            if (startNode == endNode)
            {
                Commit(em, touched);
                return 0;
            }

            curve = curve.WithEnds(Position(em, startNode), Position(em, endNode));
            float length = curve.Length();
            float startHeight = curve.A.y, endHeight = curve.D.y;

            // Junctions where the new road crosses existing segments at their level.
            var stops = new List<(float t, Entity node)> { (0f, startNode), (1f, endNode) };
            foreach (var crossing in CollectCrossings(em, curve, length, startNode, endNode))
            {
                // A segment split by an earlier junction of this road: decide on the piece that holds the point now.
                Entity crossed = crossing.segment;
                float tCrossed = crossing.tOnSegment;
                if (!em.Exists(crossed))
                {
                    crossed = FindSegment(em, crossing.point, 1f, out tCrossed);
                }

                if (crossed != Entity.Null &&
                    DecideCrossing(em, crossed, tCrossed, crossing.tOnRoad, crossing.point,
                        startHeight, endHeight, section, mode, out _) == CrossingKind.Separate)
                {
                    continue;
                }

                Entity node = JoinAtCrossing(em, crossing.segment, crossing.tOnSegment, crossing.point, stops, touched);
                stops.Add((crossing.tOnRoad, node));
            }

            // Each tunnel is its own stretch of road: a node at each portal (and at the bends of a dive under water),
            // unless a junction or another node is already that close.
            float closest = RoadSpec.MinSegmentLength / math.max(length, 1e-3f);
            foreach ((float t, float height) cut in checkedPlan.Breaks)
            {
                bool near = false;
                for (int i = 0; i < stops.Count; i++)
                {
                    near |= math.abs(stops[i].t - cut.t) < closest;
                }

                if (near)
                {
                    continue;
                }

                float3 at = curve.Position(cut.t);
                Entity bend = CreateNode(em, new float3(at.x, cut.height, at.z));
                touched.Add(bend);
                stops.Add((cut.t, bend));
            }

            stops.Sort((x, y) => x.t.CompareTo(y.t));
            bool split = mode.Tunnels() && checkedPlan.TunnelStretches.Count > 0;

            // The road takes time to build (#152): what it involves, read before the ground is graded.
            bool takesTime = context == TerraformContext.Game;
            var works = new RoadBuildQuantities
            {
                Class = section.Class,
                Width = section.TotalWidth,
                DigCostBp = takesTime && MapSession.HasMap && checkedPlan.Profile.Count > 0
                    ? RoadGrading.CuttingDigCostBp(MapSession.Current, checkedPlan.Profile.ToArray(),
                        checkedPlan.OnStructure.Count == checkedPlan.Profile.Count ? checkedPlan.OnStructure.ToArray() : null, 0f)
                    : 10_000,
            };
            double viaductBefore = structures.Length;
            List<Entity> worksSegments = takesTime ? new List<Entity>() : null;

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

                // In a tunnel stretch the tunnel's limits hold (signs at the portals); the approaches
                // are ordinary roads, elevated where high and in a cutting where low.
                int stretch = split ? StretchOf(checkedPlan.TunnelStretches, t0, t1) : -1;
                CrossSection pieceSection = section;
                RoadVerticalMode pieceMode = split && stretch < 0 ? RoadVerticalMode.ConstantSlopeElevated : mode;
                if (stretch >= 0)
                {
                    int limit = checkedPlan.TunnelStretches[stretch].Run.SpeedLimitKmh;
                    if (limit > 0 && section.SpeedLimit > limit / 3.6f + 0.01f)
                    {
                        pieceSection = section.WithSpeedLimit(limit / 3.6f);
                    }
                }

                Entity segment = CreateSegment(em, n0, n1, piece, pieceSection, pieceMode);
                createdSegments?.Add(segment);
                if (stretch >= 0)
                {
                    // Each piece of the tunnel carries its share of the tunnel's upkeep and load.
                    RoadPlan.TunnelStretch s = checkedPlan.TunnelStretches[stretch];
                    double share = math.saturate(Overlap(s, t0, t1) / math.max(s.To - s.From, 1e-6f));
                    // Built over the days its design takes, closed to traffic meanwhile (TunnelConstructionSystem).
                    TunnelConstructionSystem.Schedule(em, context, s.Run.Days, out long worksStart, out int worksDays);
                    em.AddComponentData(segment, new RoadTunnel
                    {
                        Method = s.Run.Method ?? DigMethod.TunnelBoring,
                        Layout = layout,
                        UpkeepPerYearCents = (long)math.round(s.Run.UpkeepPerYear * 100.0 * share),
                        LoadKw = (float)(s.Run.LoadKw * share),
                        Stretch = true,
                        WorksStartMs = worksStart,
                        WorksDays = worksDays,
                    });
                }
                else if (worksSegments != null)
                {
                    worksSegments.Add(segment);
                    works.Length += piece.Length();
                }

                GradeSegment(em, segment, section.HalfWidth, section.HalfWidth * 2f, context, ref grading, ref structures, shape.Bridge, newRoad: true, walls: shape.Walls);

                touched.Add(n0);
                touched.Add(n1);
                created++;
            }

            if (worksSegments != null && worksSegments.Count > 0)
            {
                // Built over the days its works take, closed to traffic meanwhile (RoadWorksSystem); tunnels have their own.
                works.Cut = grading.Cut;
                works.Fill = grading.Fill;
                works.StructureLength = structures.Length - viaductBefore;
                works.Structures = structures.Bridges;   // the designed bridges of this road (#153); tunnels carry none
                int days = RoadWorksRules.Current.BuildDays(works);
                foreach (Entity segment in worksSegments)
                {
                    RoadWorksSystem.Start(em, segment, RoadWorksKind.Construction, days, phased: false, context);
                }
            }

            Commit(em, touched);
            return created;
        }

        /// <summary>
        /// Changes a built road's cross-section in place (lane editing): lanes,
        /// sidewalks, surfaces and utility lines, without demolishing it. A wider
        /// road grades more ground, priced in the context. Returns false if the
        /// cross-section is invalid or the segment does not exist.
        /// </summary>
        public static bool SetCrossSection(EntityManager em, Entity segment, CrossSection section, TerraformContext context, out TerraformResult grading) =>
            SetCrossSection(em, segment, section, context, out grading, out _);

        /// <summary>
        /// As <see cref="SetCrossSection(EntityManager, Entity, CrossSection, TerraformContext, out TerraformResult)"/>;
        /// a wider viaduct also costs the extra deck, in <paramref name="structures"/>.
        /// </summary>
        public static bool SetCrossSection(EntityManager em, Entity segment, CrossSection section, TerraformContext context,
            out TerraformResult grading, out RoadGrading.StructureResult structures)
        {
            grading = default;
            structures = default;
            if (!em.Exists(segment) || !em.HasComponent<RoadSegment>(segment) || section == null || section.Validate().Count > 0)
            {
                return false;
            }

            float oldHalfWidth = SegmentCrossSection.HalfWidth(em, segment);
            CrossSection old = SegmentCrossSection.Read(em, segment);
            // A railway changed to another kind keeps apart from the other systems it meets at its ends (#433).
            if (RailSections.RailOf(section) is Core.Rail.RailCrossSection changed && RailSections.RailOf(old)?.Kind != changed.Kind &&
                SystemsMeetAt(em, segment, section))
            {
                return false;
            }

            SegmentCrossSection.Write(em, segment, section);
            if (section.HalfWidth > oldHalfWidth + 0.01f)
            {
                // A road built with walls (#571) is widened with walls: the old ones come down and new ones go up at the new kerbs.
                bool walled = IsWalled(em, segment);
                if (walled) OpenSquare.Simulation.Utilities.WaterworksSession.Current?.RemoveRoadWalls(RoadId(em, segment), forget: false);
                GradeSegment(em, segment, section.HalfWidth, (section.HalfWidth - oldHalfWidth) * 2f, context, ref grading, ref structures, walls: walled);
            }

            RoadSegment data = em.GetComponentData<RoadSegment>(segment);

            // Rebuilding the strips takes roadworks (#152), half the road at a time so the rest stays open.
            float reworked = RoadWorksSystem.ReworkedWidth(old, section);
            if (reworked > 0f && context == TerraformContext.Game)
            {
                bool phased = section.Lanes.Count >= 2;
                int days = RoadWorksRules.Current.RebuildDays(section.Class, data.Length, reworked, phased);
                RoadWorksSystem.Start(em, segment, RoadWorksKind.Rebuild, days, phased, context);
            }

            Commit(em, new HashSet<Entity> { data.Start, data.End });
            return true;
        }

        /// <summary>
        /// Signs segments at new speed limits, m/s (issue #734): only the limit
        /// changes, so there is no grading and no roadworks, and the network is
        /// rebuilt once for all of them.
        /// </summary>
        public static void SetSpeedLimits(EntityManager em, IReadOnlyList<(Entity segment, float limit)> changes)
        {
            var touched = new HashSet<Entity>();
            foreach ((Entity segment, float limit) in changes)
            {
                CrossSection section = SegmentCrossSection.Read(em, segment);
                section.SpeedLimit = limit;
                SegmentCrossSection.Write(em, segment, section);
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                touched.Add(data.Start);
                touched.Add(data.End);
            }

            if (touched.Count > 0) Commit(em, touched);
        }

        /// <summary>
        /// Grades the ground for a segment as its vertical mode says, and prices
        /// <paramref name="structureWidth"/> metres of viaduct deck where it is elevated.
        /// </summary>
        static void GradeSegment(EntityManager em, Entity segment, float halfWidth, float structureWidth, TerraformContext context,
            ref TerraformResult grading, ref RoadGrading.StructureResult structures, BridgeStyle bridge = BridgeStyle.Auto, bool newRoad = false,
            bool walls = false)
        {
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            if (data.Vertical != RoadVerticalMode.FollowTerrain)
            {
                // The road rises evenly between its ends: a cubic whose control points are evenly spaced in height.
                float h0 = data.Curve.A.y, h1 = data.Curve.D.y;
                data.Curve.B.y = math.lerp(h0, h1, 1f / 3f);
                data.Curve.C.y = math.lerp(h0, h1, 2f / 3f);
                em.SetComponentData(segment, data);
            }

            if (!MapSession.HasMap)
            {
                return;
            }

            TerrainMap map = MapSession.Current;
            TerraformResult result;
            if (data.Vertical == RoadVerticalMode.FollowTerrain)
            {
                if (walls)
                {
                    // Retaining walls instead of slopes (#571), from the ground before it is graded, along the profile Grade works out.
                    float3[] planned = RoadGrading.Profile(map, data.Curve, Position(em, data.Start).y, Position(em, data.End).y);
                    structures += BuildRoadWalls(em, segment, map, planned, null, null, halfWidth, context);
                }

                result = RoadGrading.Grade(map, data, halfWidth, Position(em, data.Start).y, Position(em, data.End).y, context, out float3[] profile, walls);

                // Keep the curve's inner control points at the profile's heights.
                data.Curve.B.y = profile[profile.Length / 3].y;
                data.Curve.C.y = profile[profile.Length * 2 / 3].y;
                em.SetComponentData(segment, data);
            }
            else
            {
                float3[] profile = RoadGrading.CurveProfile(data.Curve);
                bool[] structure = null;
                if (Bridged(data.Vertical))
                {
                    // A new road gets its bridges designed and kept; a widened one keeps its piers and pays for the extra deck.
                    RoadGrading.StructureResult price;
                    structure = newRoad
                        ? BuildBridges(em, segment, map, profile, halfWidth, bridge, context, out price)
                        : WidenBridges(em, segment, map, profile, structureWidth, context, out price);
                    structures += price;
                }

                bool[] tunnel = data.Vertical.Tunnels()
                    ? UndergroundTunnels.InTunnel(em, segment, map, profile)
                    : null;
                if (walls) structures += BuildRoadWalls(em, segment, map, profile, structure, tunnel, halfWidth, context);
                result = RoadGrading.GradeOutsideTunnels(map, profile, structure, tunnel, halfWidth, context, apply: true, walls: walls);
            }

            grading.Volume += result.Volume;
            grading.Cost += result.Cost;
            grading.Cut += result.Cut;
            grading.Fill += result.Fill;
            grading.Applied |= result.Applied;
        }

        /// <summary>Builds a road's retaining walls (issue #571, <see cref="RoadGrading.RoadWalls"/>) and prices them as its structures.</summary>
        static RoadGrading.StructureResult BuildRoadWalls(EntityManager em, Entity segment, TerrainMap map, float3[] profile, bool[] structure, bool[] tunnel, float halfWidth,
            TerraformContext context)
        {
            long now = 0;
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<OpenSquare.Core.SimClock>()))
            {
                if (q.CalculateEntityCount() == 1) now = q.GetSingleton<OpenSquare.Core.SimClock>().CalendarMs;
            }

            ulong id = RoadId(em, segment);
            long cents = RoadGrading.RoadWalls(map, profile, structure, tunnel, halfWidth, context, now, apply: true, roadId: id);
            OpenSquare.Simulation.Utilities.WaterworksSession.Current?.MarkWalledRoad(id, true);
            return new RoadGrading.StructureResult { Cost = cents / 100.0 };
        }

        /// <summary>A segment's persistent id, which its walls (#571) are kept under; 0 for none.</summary>
        static ulong RoadId(EntityManager em, Entity segment) =>
            em.Exists(segment) && em.HasComponent<PersistentId>(segment) ? em.GetComponentData<PersistentId>(segment).Value : 0;

        /// <summary>Whether a segment was built with retaining walls instead of slopes (#571).</summary>
        public static bool IsWalled(EntityManager em, Entity segment) =>
            OpenSquare.Simulation.Utilities.WaterworksSession.Current?.IsWalledRoad(RoadId(em, segment)) == true;

        /// <summary>
        /// A segment going (removed, bulldozed, its pieces taken by a split
        /// already): its walls come down with it (#571). The refund is the
        /// command's (<see cref="OpenSquare.Simulation.Utilities.WaterworksSession.RoadWallDemolitionCents"/>).
        /// </summary>
        static void RemoveRoadWalls(EntityManager em, Entity segment)
        {
            OpenSquare.Simulation.Utilities.WaterworksSession.Current?.RemoveRoadWalls(RoadId(em, segment), forget: true);
        }

        /// <summary>A segment split into two pieces: its walls go to the piece nearest each part of them (#571).</summary>
        static void SplitRoadWalls(EntityManager em, ulong oldId, Entity leftSegment, Entity rightSegment)
        {
            Waterworks works = OpenSquare.Simulation.Utilities.WaterworksSession.Current;
            if (works == null || oldId == 0 || (!works.IsWalledRoad(oldId) && works.RoadWallsOf(oldId).Count == 0)) return;
            ulong left = RoadId(em, leftSegment), right = RoadId(em, rightSegment);
            Bezier3 a = em.GetComponentData<RoadSegment>(leftSegment).Curve, b = em.GetComponentData<RoadSegment>(rightSegment).Curve;
            works.SplitRoadWalls(oldId, new[] { left, right }, (x, z) =>
            {
                var p = new float3(x, 0f, z);
                return a.DistanceXZ(p) <= b.DistanceXZ(p) ? left : right;
            });
        }

        /// <summary>Adds the entity index of every segment that ends at a node.</summary>
        static void AddSegmentsAt(EntityManager em, Entity node, HashSet<int> into)
        {
            if (node == Entity.Null)
            {
                return;
            }

            if (Indexed(em) && em.HasBuffer<NodeSegment>(node))
            {
                // The node's own list of segments: the same set, without a scan (issue #566).
                foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
                {
                    into.Add(s.Segment.Index);
                }

                return;
            }

            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].Start == node || segments[i].End == node)
                {
                    into.Add(entities[i].Index);
                }
            }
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

        /// <summary>Removes one segment (a reservoir's water reaching it, issue #399). Nodes left with no road are removed too. False when it is gone already.</summary>
        public static bool Bulldoze(EntityManager em, Entity segment)
        {
            if (segment == Entity.Null || !em.Exists(segment) || !em.HasComponent<RoadSegment>(segment)) return false;
            var touched = new HashSet<Entity>();
            RemoveSegment(em, segment, touched, removeOrphanNodes: true);
            Commit(em, touched);
            return true;
        }

        /// <summary>
        /// The node at p: an existing node within <paramref name="radius"/>, or a new one
        /// splitting the nearest segment there (both pieces keep its cross-section).
        /// Entity.Null when there is no road. Used to put a toll or a crossing along a road.
        /// </summary>
        public static Entity NodeAt(EntityManager em, float3 p, float radius)
        {
            Entity node = FindNode(em, p, radius);
            if (node != Entity.Null)
            {
                return node;
            }

            Entity segment = FindSegment(em, p, radius, out float t);
            if (segment == Entity.Null)
            {
                return Entity.Null;
            }

            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            float along = t * data.Length;
            if (along < RoadSpec.MinSegmentLength)
            {
                return data.Start;
            }

            if (data.Length - along < RoadSpec.MinSegmentLength)
            {
                return data.End;
            }

            var touched = new HashSet<Entity>();
            node = SplitSegment(em, segment, t, touched);
            Commit(em, touched);
            return node;
        }

        /// <summary>Marks a node as changed (new version), so the lane network and views rebuild.</summary>
        public static void Touch(EntityManager em, Entity node) => Commit(em, new HashSet<Entity> { node });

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

        static Entity ResolveEndpoint(EntityManager em, float3 p, HashSet<Entity> touched, float elevation = 0f)
        {
            // The level the new end stands at: a landmark's deck is joined there only at that level (#591).
            float level = OnGround(p).y + elevation;
            Entity node = FindJoinableNode(em, p, s_EndpointSnap, level);
            if (node != Entity.Null)
            {
                return node;
            }

            Entity segment = FindJoinableSegment(em, p, s_EndpointSnap, level, out float t);
            if (segment != Entity.Null)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                float along = t * data.Length;
                if (along < s_EndpointSnap)
                {
                    return data.Start;
                }

                if (data.Length - along < s_EndpointSnap)
                {
                    return data.End;
                }

                return SplitSegment(em, segment, t, touched);
            }

            node = CreateNode(em, OnGround(p) + new float3(0f, elevation, 0f));
            touched.Add(node);
            return node;
        }

        static List<(Entity segment, float tOnSegment, float tOnRoad, float3 point)> CollectCrossings(
            EntityManager em, in Bezier3 curve, float length, Entity startNode, Entity endNode)
        {
            var result = new List<(Entity, float, float, float3)>();
            var found = new List<RoadGeometry.Crossing>();
            Bezier3 road = curve; // an in parameter cannot be used by the local function

            void Cross(Entity other, in RoadSegment data)
            {
                found.Clear();
                RoadGeometry.FindCrossings(road, length, data.Curve, data.Length, found);
                foreach (RoadGeometry.Crossing c in found)
                {
                    // Crossings at the new road's own ends are already joined.
                    if (Bezier3.DistanceSqXZ(c.Point, road.A) < RoadSpec.SnapRadius * RoadSpec.SnapRadius ||
                        Bezier3.DistanceSqXZ(c.Point, road.D) < RoadSpec.SnapRadius * RoadSpec.SnapRadius)
                    {
                        continue;
                    }

                    result.Add((other, c.TB, c.TA, c.Point));
                }
            }

            if (Indexed(em))
            {
                // The spatial index (issue #566): only segments whose bounds meet the road's (FindCrossings tests no others).
                float4 bounds = curve.BoundsXZ();
                var near = new List<int>();
                s_SegmentGrid.Query(bounds.x - IndexPad, bounds.y - IndexPad, bounds.z + IndexPad, bounds.w + IndexPad, near);
                foreach (int key in near)
                {
                    Entity e = s_SegmentOf[key];
                    if (em.Exists(e) && em.HasComponent<RoadSegment>(e)) Cross(e, em.GetComponentData<RoadSegment>(e));
                }
            }
            else
            {
                using var query = em.CreateEntityQuery(typeof(RoadSegment));
                using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
                using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
                for (int i = 0; i < segments.Length; i++)
                {
                    Cross(entities[i], segments[i]);
                }
            }

            // Split each existing segment from its far end backwards, so a segment
            // crossed twice still has valid parameters for the second split; then
            // along the new road, so the order never depends on the order searched.
            result.Sort((x, y) =>
            {
                int bySegment = x.Item1.Index.CompareTo(y.Item1.Index);
                if (bySegment != 0) return bySegment;
                int along = y.Item2.CompareTo(x.Item2);
                return along != 0 ? along : x.Item3.CompareTo(y.Item3);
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
            Entity node = em.CreateEntity(typeof(RoadNode), typeof(NodeSegment), typeof(JunctionOutline), typeof(PersistentId));
            em.SetComponentData(node, new RoadNode { Position = position });
            em.SetComponentData(node, new PersistentId { Value = PersistentIds.Take(em) });
            if (Indexed(em)) IndexNode(node, position);
            return node;
        }

        static Entity CreateSegment(EntityManager em, Entity start, Entity end, Bezier3 curve, CrossSection section,
            RoadVerticalMode vertical = RoadVerticalMode.FollowTerrain)
        {
            Entity segment = em.CreateEntity(typeof(RoadSegment), typeof(PersistentId));
            em.SetComponentData(segment, new PersistentId { Value = PersistentIds.Take(em) });
            em.SetComponentData(segment, new RoadSegment
            {
                Start = start,
                End = end,
                Curve = curve,
                Length = curve.Length(),
                Vertical = vertical,
            });
            SegmentCrossSection.Write(em, segment, section);
            if (TryNow(em, out long now))
            {
                em.AddComponentData(segment, new RoadBuilt { CalendarMs = now });
            }

            em.GetBuffer<NodeSegment>(start).Add(new NodeSegment { Segment = segment });
            em.GetBuffer<NodeSegment>(end).Add(new NodeSegment { Segment = segment });
            if (Indexed(em)) IndexSegment(segment, curve);
            return segment;
        }

        /// <summary>The calendar time now, when the world has a clock.</summary>
        static bool TryNow(EntityManager em, out long calendarMs)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (q.CalculateEntityCount() == 1)
            {
                calendarMs = q.GetSingleton<SimClock>().CalendarMs;
                return true;
            }

            calendarMs = 0;
            return false;
        }

        /// <summary>Splits a segment at t with a new node; returns the node.</summary>
        static Entity SplitSegment(EntityManager em, Entity segment, float t, HashSet<Entity> touched)
        {
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            data.Curve.Split(t, out Bezier3 left, out Bezier3 right);
            // Both pieces keep the road's lanes and utility lines; splits keep its direction.
            CrossSection section = SegmentCrossSection.Read(em, segment);
            bool dated = em.HasComponent<RoadBuilt>(segment);
            RoadBuilt built = dated ? em.GetComponentData<RoadBuilt>(segment) : default;

            List<RoadBridgeSpan> bridges = ReadBridgeSpans(em, segment);
            bool tunnelled = em.HasComponent<RoadTunnel>(segment);
            RoadTunnel tunnel = tunnelled ? em.GetComponentData<RoadTunnel>(segment) : default;
            bool underWorks = em.HasComponent<RoadWorks>(segment);
            RoadWorks works = underWorks ? em.GetComponentData<RoadWorks>(segment) : default;
            bool carried = em.HasComponent<SharedStructure>(segment);
            SharedStructure share = carried ? em.GetComponentData<SharedStructure>(segment) : default;
            bool filtered = em.HasComponent<RoadModalFilter>(segment);
            RoadModalFilter filter = filtered ? em.GetComponentData<RoadModalFilter>(segment) : default;
            string name = StreetNameEditor.Get(em, segment); // #566: both pieces keep the street's name
            uint street = StreetEditor.StreetOf(em, segment); // #627: and stay on its street
            bool landmark = em.HasComponent<LandmarkDeck>(segment);   // #591: both pieces stay the landmark's deck
            LandmarkDeck owner = landmark ? em.GetComponentData<LandmarkDeck>(segment) : default;

            Entity node = CreateNode(em, left.D);
            ulong oldId = RoadId(em, segment);
            var walls = OpenSquare.Simulation.Utilities.WaterworksSession.Current;
            List<WaterWall> keptWalls = walls?.RoadWallsOf(oldId);
            bool walled = walls != null && walls.IsWalledRoad(oldId);
            foreach (WaterWall kept in keptWalls ?? new List<WaterWall>()) kept.RoadId = 0;   // kept from RemoveSegment: they go to the pieces (#571)
            RemoveSegment(em, segment, touched, removeOrphanNodes: false);
            Entity leftSegment = CreateSegment(em, data.Start, node, left, section, data.Vertical);
            Entity rightSegment = CreateSegment(em, node, data.End, right, section, data.Vertical);
            if (keptWalls != null && (walled || keptWalls.Count > 0))
            {
                foreach (WaterWall kept in keptWalls) kept.RoadId = oldId;
                walls.MarkWalledRoad(oldId, walled);
                SplitRoadWalls(em, oldId, leftSegment, rightSegment);
            }
            SplitBridges(em, bridges, t, leftSegment, rightSegment);
            if (tunnelled)
            {
                SplitTunnel(em, tunnel, left.Length(), right.Length(), leftSegment, rightSegment);
            }

            CarrySharedStructure(em, segment, carried, share, leftSegment, rightSegment);   // #34
            StreetNameEditor.Carry(em, name, street, leftSegment, rightSegment);
            if (filtered)
            {
                ModalFilterEditor.CarryOverSplit(em, filter, leftSegment, rightSegment); // #168: each end's filter stays at its end
            }

            foreach (Entity piece in new[] { leftSegment, rightSegment })
            {
                // The pieces are as old as the road they came from, and under its works until they end.
                if (dated) em.SetComponentData(piece, built);
                else if (em.HasComponent<RoadBuilt>(piece)) em.RemoveComponent<RoadBuilt>(piece);
                if (underWorks) em.AddComponentData(piece, works);
                if (landmark) em.AddComponentData(piece, owner);
            }
            touched.Add(node);
            touched.Add(data.Start);
            touched.Add(data.End);
            return node;
        }

        /// <summary>
        /// The tunnel stretch a piece of a new road (curve parameters t0 to t1) is
        /// part of: the one covering at least half of it, or -1 for an approach.
        /// </summary>
        static int StretchOf(List<RoadPlan.TunnelStretch> stretches, float t0, float t1)
        {
            for (int i = 0; i < stretches.Count; i++)
            {
                if (Overlap(stretches[i], t0, t1) * 2f >= t1 - t0)
                {
                    return i;
                }
            }

            return -1;
        }

        static float Overlap(in RoadPlan.TunnelStretch s, float t0, float t1) => math.max(0f, math.min(s.To, t1) - math.max(s.From, t0));

        /// <summary>
        /// Both pieces of a split tunnelled segment stay tunnelled, dug the same
        /// way; its upkeep and electric load are shared by length, adding up to
        /// the whole.
        /// </summary>
        static void SplitTunnel(EntityManager em, RoadTunnel tunnel, float leftLength, float rightLength, Entity left, Entity right)
        {
            float total = leftLength + rightLength;
            double share = total > 1e-3f ? leftLength / total : 0.5;
            RoadTunnel a = tunnel, b = tunnel;
            a.UpkeepPerYearCents = (long)math.round(tunnel.UpkeepPerYearCents * share);
            b.UpkeepPerYearCents = tunnel.UpkeepPerYearCents - a.UpkeepPerYearCents;
            a.LoadKw = (float)(tunnel.LoadKw * share);
            b.LoadKw = tunnel.LoadKw - a.LoadKw;
            em.AddComponentData(left, a);
            em.AddComponentData(right, b);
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

            bool indexed = Indexed(em);
            if (indexed) Unindex(s_SegmentGrid, s_SegmentOf, segment);
            RemoveRoadWalls(em, segment);   // its retaining walls come down with it (#571)
            em.DestroyEntity(segment);

            if (removeOrphanNodes)
            {
                foreach (Entity node in new[] { data.Start, data.End })
                {
                    if (em.Exists(node) && em.GetBuffer<NodeSegment>(node).Length == 0)
                    {
                        if (indexed) Unindex(s_NodeGrid, s_NodeOf, node);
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

            var arms = new List<IntersectionGeometry.Arm>();
            var segments = new List<Entity>();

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
                    float half = SegmentCrossSection.HalfWidth(em, s);
                    segments.Add(s);
                    arms.Add(new IntersectionGeometry.Arm
                    {
                        Centre = IntersectionGeometry.Sample(data.Curve, fromEnd: data.Start != node),
                        LeftHalfWidth = half,
                        RightHalfWidth = half,
                    });
                }

                IntersectionGeometry.Result shape = IntersectionGeometry.Compute(arms);

                for (int i = 0; i < segments.Count; i++)
                {
                    RoadSegment data = em.GetComponentData<RoadSegment>(segments[i]);
                    if (data.Start == node)
                    {
                        data.StartTrim = shape.Trims[i];
                    }
                    else
                    {
                        data.EndTrim = shape.Trims[i];
                    }

                    data.Revision = version;
                    em.SetComponentData(segments[i], data);
                }

                DynamicBuffer<JunctionOutline> outline = em.HasBuffer<JunctionOutline>(node)
                    ? em.GetBuffer<JunctionOutline>(node)
                    : em.AddBuffer<JunctionOutline>(node);
                outline.Clear();
                foreach (float2 p in shape.Polygon)
                {
                    outline.Add(new JunctionOutline { Point = p });
                }

                RoadNode nodeData = em.GetComponentData<RoadNode>(node);
                nodeData.Revision = version;
                em.SetComponentData(node, nodeData);
            }
        }
    }
}
