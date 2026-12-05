using System.Collections.Generic;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Bridges;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Roads
{
    /// <summary>
    /// Bridges: what an elevated road passes over (water from the map, roads it
    /// crosses over, buildings under it), the bridge design for each piece of
    /// road (<see cref="BridgeDesigner"/>), the spans kept on each segment, and
    /// keeping new roads clear of existing piers.
    /// </summary>
    public static partial class RoadNetworkEditor
    {
        /// <summary>True for slope modes whose high parts go on bridges. (Becomes mode.Elevates() with tunnels.)</summary>
        static bool Bridged(RoadVerticalMode mode) => mode.Elevates();

        /// <summary>Whether a point of road stands in the air, high enough above the ground to be on a viaduct (#164).</summary>
        static bool Aloft(float3 p) =>
            ViaductRamps.Aloft(p.y, MapSession.HasMap ? MapSession.Current.HeightAt(p.xz) : 0f, BridgeRules.Current);

        /// <summary>
        /// A new free-standing end's height above the ground: only constant slopes
        /// leave the ground, and only modes that tunnel may start below it.
        /// </summary>
        static float EndElevation(RoadVerticalMode mode, float elevation) =>
            mode == RoadVerticalMode.FollowTerrain ? 0f
            : math.clamp(elevation, mode.Tunnels() ? -RoadShape.MaxDepth : 0f, RoadShape.MaxElevation);

        /// <summary>
        /// Designs the bridges of one piece of a planned road (between junctions),
        /// records the design on the plan and returns which profile points are on
        /// structures. A design with issues makes the plan invalid.
        /// </summary>
        static bool[] PlanBridges(EntityManager em, TerrainMap map, in Bezier3 piece, float3[] profile, CrossSection section, RoadPlan plan)
        {
            BridgeDesign design = DesignBridges(em, map, piece, profile, section.HalfWidth, plan.Bridge, Entity.Null, out BridgePath path);
            plan.Bridges.Add(design);
            if (!design.Valid && plan.Valid)
            {
                plan.Issue = RoadPlan.Problem.Bridge;
                plan.BridgeIssue = Worst(design);
            }

            return Flags(path, design);
        }

        /// <summary>The issue to tell the player about: the biggest shortfall.</summary>
        static BridgeIssue Worst(BridgeDesign design)
        {
            BridgeIssue worst = design.Issues[0];
            foreach (BridgeIssue issue in design.Issues)
            {
                if (issue.Short > worst.Short) worst = issue;
            }

            return worst;
        }

        static bool[] Flags(BridgePath path, BridgeDesign design)
        {
            var flags = new bool[path.Points.Length];
            for (int k = 0; k < flags.Length; k++)
            {
                flags[k] = design.OnStructure(path.Along[k]);
            }

            return flags;
        }

        /// <summary>Price of a design in a context: nothing in the scenario editor.</summary>
        static RoadGrading.StructureResult Priced(BridgeDesign design, TerraformContext context, double widthShare = 1.0) =>
            new RoadGrading.StructureResult
            {
                Length = design.Length,
                Cost = context == TerraformContext.Game ? design.Cost * widthShare : 0.0,
                Bridges = design.Quantities,
            };

        /// <summary>Yearly upkeep of new bridges <paramref name="width"/> metres wide (#153), cents: each span's deck by its type.</summary>
        public static long BridgeUpkeepPerYearCents(IEnumerable<BridgeDesign> designs, float width)
        {
            long cents = 0;
            foreach (BridgeDesign design in designs)
            {
                foreach (BridgeStructure structure in design.Structures)
                {
                    foreach (BridgeSpan span in structure.Spans)
                    {
                        cents += BridgeUpkeep.Current.UpkeepPerYearCents(span.Type, span.Length * (double)width, 0.0);
                    }
                }
            }

            return cents;
        }

        /// <summary>
        /// The bridges along a profile of <paramref name="curve"/>, avoiding the
        /// segment <paramref name="self"/> (when the road is already built).
        /// </summary>
        static BridgeDesign DesignBridges(EntityManager em, TerrainMap map, in Bezier3 curve, float3[] profile, float halfWidth,
            BridgeStyle style, Entity self, out BridgePath path)
        {
            path = new BridgePath(profile);
            BridgeStation[] stations = path.Stations(map);
            List<BridgeObstacle> obstacles = Obstacles(em, curve, path, halfWidth, self);
            return BridgeDesigner.Design(stations, obstacles, halfWidth * 2f, style, BridgeRules.Current);
        }

        /// <summary>
        /// What the road passes over besides water: roads it crosses above (their
        /// clearance, no pier on them) and buildings under it (their roofs, no
        /// pier on them). Crossings at the road's own ends are junctions, not obstacles.
        /// </summary>
        static List<BridgeObstacle> Obstacles(EntityManager em, in Bezier3 curve, BridgePath path, float halfWidth, Entity self)
        {
            var obstacles = new List<BridgeObstacle>();
            float length = path.Length;
            if (length <= 0f)
            {
                return obstacles;
            }

            // Roads below: under the spatial index (#566) only the segments whose bounds meet the road's (FindCrossings
            // finds no others), else every segment; in the order of their entity index either way, so both give the same.
            var found = new List<RoadGeometry.Crossing>();
            var candidates = new List<(Entity entity, RoadSegment data)>();
            if (Indexed(em))
            {
                float4 box = curve.BoundsXZ();
                var nearby = new List<int>();
                s_SegmentGrid.Query(box.x - IndexPad, box.y - IndexPad, box.z + IndexPad, box.w + IndexPad, nearby);
                foreach (int key in nearby)
                {
                    Entity e = s_SegmentOf[key];
                    if (em.Exists(e) && em.HasComponent<RoadSegment>(e)) candidates.Add((e, em.GetComponentData<RoadSegment>(e)));
                }
            }
            else
            {
                using var query = em.CreateEntityQuery(typeof(RoadSegment));
                using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
                using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
                for (int i = 0; i < segments.Length; i++) candidates.Add((entities[i], segments[i]));
            }

            candidates.Sort((x, y) => x.entity.Index.CompareTo(y.entity.Index));
            foreach ((Entity other, RoadSegment data) in candidates)
            {
                if (other == self || (self != Entity.Null && SameStructure(em, self, other)))
                {
                    continue; // Itself, or another deck of its own structure (#34).
                }

                found.Clear();
                RoadGeometry.FindCrossings(curve, length, data.Curve, data.Length, found);
                foreach (RoadGeometry.Crossing c in found)
                {
                    float along = path.AlongAt(c.TA);
                    if (along < RoadSpec.SnapRadius || length - along < RoadSpec.SnapRadius)
                    {
                        continue;
                    }

                    float below = data.Curve.Position(c.TB).y;
                    if (path.PositionAt(along).y - below <= RoadEngineering.JoinTolerance)
                    {
                        continue; // A junction, or this road passes under that one.
                    }

                    float otherHalf = SegmentCrossSection.HalfWidth(em, other);
                    RoadClass otherClass = em.HasComponent<RoadCrossSectionInfo>(other)
                        ? em.GetComponentData<RoadCrossSectionInfo>(other).Class
                        : RoadClass.Local;
                    float sine = math.abs(math.cross(path.DirectionAt(along), data.Curve.Direction(c.TB)).y);
                    float half = otherHalf / math.max(0.3f, sine);
                    obstacles.Add(new BridgeObstacle(ObstacleKind.Road, along - half, along + half,
                        below + RoadEngineering.MinClearance(otherClass), noPiers: true));
                }
            }

            // Buildings under it.
            float4 bounds = curve.BoundsXZ();
            float reach = math.max(1f, halfWidth - 0.5f); // Under the deck, not merely beside it.
            using (var query = em.CreateEntityQuery(typeof(Building)))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                foreach (Building b in buildings)
                {
                    AddUnder(path, bounds, reach, b.Footprint, b.GroundLevel + b.Height, obstacles);
                }
            }

            // Public services, car parks, depots and stations, and utility works under it (issue #35): their roofs too.
            float GroundUnder(float2 p) => MapSession.HasMap ? MapSession.GroundHeight(p.x, p.y) : 0f;
            Core.Assets.AssetCatalog catalog = Core.Assets.AssetCatalog.Current;
            using (var query = em.CreateEntityQuery(typeof(Services.ServiceBuilding)))
            using (NativeArray<Services.ServiceBuilding> services = query.ToComponentDataArray<Services.ServiceBuilding>(Allocator.Temp))
            {
                foreach (Services.ServiceBuilding b in services)
                {
                    Core.Assets.AssetDefinition d = catalog?.Find(b.AssetKey)?.Definition;
                    bool sized = d != null && d.WidthMetres > 0 && d.DepthMetres > 0;
                    float2 size = sized ? new float2((float)d.WidthMetres, (float)d.DepthMetres) : new float2(20f);
                    float height = sized ? (float)math.max(3.0, d.HeightMetres) : 8f;
                    float yaw = math.radians(b.Yaw);
                    var f = new Rect2(b.Position, new float2(math.sin(yaw), math.cos(yaw)), size * 0.5f);
                    AddUnder(path, bounds, reach, f, GroundUnder(b.Position) + height, obstacles);
                }
            }

            foreach ((Entity _, Transport.TransportFacility t) in Transport.TransportEditor.Facilities(em))
            {
                Core.Transport.TransportFacilityType type = Core.Transport.TransportCatalog.Type(t.Type.ToString());
                if (type == null || type.IsUndergroundStation || type.Kind == Core.Transport.TransportFacilityKind.BusStop && !type.OffStreet)
                {
                    continue; // Below the street, or a stop at the kerb of a road the bridge already clears.
                }

                AddUnder(path, bounds, reach, t.Footprint(type), GroundUnder(t.Position.xz) + Transport.TransportEditor.StandingHeight(type, t.Levels), obstacles);
            }

            using (var query = em.CreateEntityQuery(typeof(Core.Utilities.UtilityFacility)))
            using (NativeArray<Core.Utilities.UtilityFacility> works = query.ToComponentDataArray<Core.Utilities.UtilityFacility>(Allocator.Temp))
            {
                foreach (Core.Utilities.UtilityFacility u in works)
                {
                    Core.Utilities.FacilityType type = Core.Utilities.UtilityCatalog.Facility(u.Type.ToString());
                    if (type == null || type.Size <= 0f)
                    {
                        continue;
                    }

                    var f = new Rect2(u.Position.xz, new float2(math.sin(u.Yaw), math.cos(u.Yaw)), new float2(type.Size) * 0.5f);
                    AddUnder(path, bounds, reach, f, GroundUnder(u.Position.xz) + Utilities.UtilityEditor.StandingHeight(type), obstacles);
                }
            }

            // Landmark structures that declare their parts ([clearance], issue #571): a new bridge keeps clear of
            // their towers and piers, and over their deck where it passes above it. One passing under their deck is
            // not held here (its clearance under a landmark deck is not checked yet; see docs/ROADS.md).
            var solids = new List<Core.Assets.ClearanceSolid>();
            var pieces = new List<Core.Assets.ClearanceDeckPiece>();
            float4 near = new float4(bounds.x - halfWidth, bounds.y - halfWidth, bounds.z + halfWidth, bounds.w + halfWidth);
            foreach ((Core.Assets.ClearanceSolid solid, Core.Assets.ClearanceDeckPiece piece, bool isSolid) in OverheadStructures.LandmarkParts(em, near, solids, pieces))
            {
                if (isSolid)
                {
                    var f = new Rect2(new float2(solid.X, solid.Z), new float2(solid.AxisX, solid.AxisZ), new float2(solid.HalfAcross, solid.HalfAlong));
                    AddUnder(path, bounds, reach, f, solid.Top, obstacles);
                    continue;
                }

                float2 a = new float2(piece.X0, piece.Z0), b = new float2(piece.X1, piece.Z1);
                float2 axis = math.normalizesafe(b - a, new float2(0f, 1f));
                var deck = new Rect2((a + b) * 0.5f, axis, new float2(piece.HalfWidth, math.distance(a, b) * 0.5f));
                if (Above(path, deck, reach, piece.Underside))
                {
                    AddUnder(path, bounds, reach, deck, piece.Top, obstacles);
                }
            }

            return obstacles;
        }

        /// <summary>
        /// Adds a building-like obstacle for each stretch of the road's centre
        /// line over a footprint whose roof is at <paramref name="roof"/>: the
        /// deck keeps the building clearance over it and stands no pier on it.
        /// </summary>
        static void AddUnder(BridgePath path, float4 bounds, float reach, in Rect2 f, float roof, List<BridgeObstacle> obstacles)
        {
            float radius = math.length(f.HalfSize) + reach;
            if (f.Centre.x + radius < bounds.x || f.Centre.x - radius > bounds.z || f.Centre.y + radius < bounds.y || f.Centre.y - radius > bounds.w)
            {
                return;
            }

            int first = -1;
            for (int k = 0; k <= path.Points.Length; k++)
            {
                bool inside = k < path.Points.Length && Under(f, path.Points[k].xz, reach);
                if (inside && first < 0)
                {
                    first = k;
                }
                else if (!inside && first >= 0)
                {
                    float from = path.Along[math.max(0, first - 1)], to = path.Along[math.min(path.Points.Length - 1, k)];
                    obstacles.Add(new BridgeObstacle(ObstacleKind.Building, (path.Along[first] + from) * 0.5f, (path.Along[k - 1] + to) * 0.5f,
                        roof + BridgeRules.Current.BuildingClearance, noPiers: true));
                    first = -1;
                }
            }
        }

        /// <summary>Whether a point of the road's centre line is within <paramref name="reach"/> of a footprint.</summary>
        /// <summary>Whether the road crosses a footprint anywhere at or above <paramref name="height"/> (over a landmark's deck, not under it).</summary>
        static bool Above(BridgePath path, in Rect2 footprint, float reach, float height)
        {
            foreach (float3 p in path.Points)
            {
                if (p.y >= height && Under(footprint, p.xz, reach)) return true;
            }

            return false;
        }

        static bool Under(in Rect2 footprint, float2 p, float reach)
        {
            float2 d = p - footprint.Centre;
            float across = math.abs(math.dot(d, footprint.Right)), along = math.abs(math.dot(d, footprint.Forward));
            return across <= footprint.HalfSize.x + reach && along <= footprint.HalfSize.y + reach;
        }

        // ------------------------------------------------------------------ built segments

        /// <summary>
        /// Designs the bridges of a newly built elevated segment, keeps its spans
        /// on it, and returns which profile points are on structures and the price.
        /// </summary>
        static bool[] BuildBridges(EntityManager em, Entity segment, TerrainMap map, float3[] profile, float halfWidth, BridgeStyle style,
            TerraformContext context, out RoadGrading.StructureResult price)
        {
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            BridgeDesign design = DesignBridges(em, map, data.Curve, profile, halfWidth, style, segment, out BridgePath path);
            StoreBridges(em, segment, path, design);
            price = Priced(design, context);
            return Flags(path, design);
        }

        /// <summary>
        /// Prices <paramref name="extraWidth"/> metres more deck on a segment's
        /// existing spans (a road widened in place), and returns its structure flags.
        /// </summary>
        static bool[] WidenBridges(EntityManager em, Entity segment, TerrainMap map, float3[] profile, float extraWidth,
            TerraformContext context, out RoadGrading.StructureResult price)
        {
            var path = new BridgePath(profile);
            BridgeStation[] stations = path.Stations(map);
            price = default;
            var flags = new bool[profile.Length];
            if (!em.HasBuffer<RoadBridgeSpan>(segment))
            {
                return flags;
            }

            DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(segment, isReadOnly: true);
            BridgeRules rules = BridgeRules.Current;
            for (int i = 0; i < spans.Length; i++)
            {
                float a = path.AlongAt(spans[i].T0), b = path.AlongAt(spans[i].T1);
                price.Length += b - a;
                if (context == TerraformContext.Game)
                {
                    price.Cost += rules.SpanCost(spans[i].Type, b - a, extraWidth, BridgeDesigner.MeanHeight(stations, a, b));
                }

                for (int k = 0; k < flags.Length; k++)
                {
                    flags[k] |= path.Along[k] >= a - 1e-3f && path.Along[k] <= b + 1e-3f;
                }
            }

            return flags;
        }

        static void StoreBridges(EntityManager em, Entity segment, BridgePath path, BridgeDesign design)
        {
            DynamicBuffer<RoadBridgeSpan> buffer = em.HasBuffer<RoadBridgeSpan>(segment)
                ? em.GetBuffer<RoadBridgeSpan>(segment)
                : em.AddBuffer<RoadBridgeSpan>(segment);
            buffer.Clear();
            foreach (BridgeStructure structure in design.Structures)
            {
                foreach (BridgeSpan span in structure.Spans)
                {
                    buffer.Add(new RoadBridgeSpan { T0 = path.TAt(span.From), T1 = path.TAt(span.To), Type = span.Type, Above = (byte)(span.Above ? 1 : 0) });
                }
            }
        }

        /// <summary>A segment's kept bridge spans, or null when it has none.</summary>
        static List<RoadBridgeSpan> ReadBridgeSpans(EntityManager em, Entity segment)
        {
            if (!em.HasBuffer<RoadBridgeSpan>(segment))
            {
                return null;
            }

            var spans = new List<RoadBridgeSpan>();
            DynamicBuffer<RoadBridgeSpan> source = em.GetBuffer<RoadBridgeSpan>(segment, isReadOnly: true);
            for (int i = 0; i < source.Length; i++) spans.Add(source[i]);
            return spans;
        }

        /// <summary>Gives the two pieces of a segment split at <paramref name="t"/> the parts of its bridges that fall on them.</summary>
        static void SplitBridges(EntityManager em, List<RoadBridgeSpan> spans, float t, Entity left, Entity right)
        {
            if (spans == null)
            {
                return;
            }

            DynamicBuffer<RoadBridgeSpan> l = em.AddBuffer<RoadBridgeSpan>(left);
            foreach (RoadBridgeSpan s in spans)
            {
                if (s.T0 < t - 1e-5f)
                {
                    l.Add(new RoadBridgeSpan { T0 = s.T0 / t, T1 = math.min(s.T1, t) / t, Type = s.Type, Above = s.Above });
                }
            }

            DynamicBuffer<RoadBridgeSpan> r = em.AddBuffer<RoadBridgeSpan>(right);
            foreach (RoadBridgeSpan s in spans)
            {
                if (s.T1 > t + 1e-5f)
                {
                    r.Add(new RoadBridgeSpan { T0 = (math.max(s.T0, t) - t) / (1f - t), T1 = (s.T1 - t) / (1f - t), Type = s.Type, Above = s.Above });
                }
            }
        }

        /// <summary>
        /// Whether a new road passing under an existing bridge where they cross
        /// would run into one of its piers. Roads passing over it never do.
        /// </summary>
        static bool PierBlocks(EntityManager em, Entity segment, float tOnSegment, float tOnRoad, float3 point,
            float startHeight, float endHeight, RoadVerticalMode mode, float halfWidth)
        {
            RoadSegment existing = em.GetComponentData<RoadSegment>(segment);
            float ground = MapSession.HasMap ? MapSession.Current.HeightAt(point.xz) : 0f;
            float mine = mode == RoadVerticalMode.FollowTerrain ? ground : math.lerp(startHeight, endHeight, tOnRoad);
            return existing.Curve.Position(tOnSegment).y > mine && PierInTheWay(em, segment, tOnSegment, halfWidth);
        }

        /// <summary>
        /// How much lower a new road passing under an existing bridge where they
        /// cross would have to go to keep its class's clearance under the deck,
        /// metres (issue #35); 0 when it does not pass under one.
        /// </summary>
        static float UnderDeckShort(EntityManager em, Entity segment, float tOnSegment, float tOnRoad, float3 point,
            float startHeight, float endHeight, CrossSection section, RoadVerticalMode mode)
        {
            RoadSegment existing = em.GetComponentData<RoadSegment>(segment);
            float ground = MapSession.HasMap ? MapSession.Current.HeightAt(point.xz) : 0f;
            float mine = mode == RoadVerticalMode.FollowTerrain ? ground : math.lerp(startHeight, endHeight, tOnRoad);
            float over = mine - existing.Curve.Position(tOnSegment).y;
            if (over >= 0f || !existing.OnStructureAt(tOnSegment, ground))
            {
                return 0f;
            }

            return math.max(0f, RoadEngineering.MinClearance(section.Class) + RoadEngineering.DeckDepth + over);
        }

        /// <summary>
        /// Whether a pier of an existing bridge stands where a road
        /// <paramref name="halfWidth"/> metres wide would pass under it.
        /// </summary>
        static bool PierInTheWay(EntityManager em, Entity segment, float tOnSegment, float halfWidth)
        {
            if (!em.HasBuffer<RoadBridgeSpan>(segment))
            {
                return false;
            }

            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(segment, isReadOnly: true);
            float room = halfWidth + 1f + BridgeRules.Current.PierMargin;
            for (int i = 1; i < spans.Length; i++)
            {
                if (math.abs(spans[i].T0 - spans[i - 1].T1) > 1e-4f)
                {
                    continue; // An abutment: the end of one bridge, the start of the next.
                }

                if (math.abs(spans[i].T0 - tOnSegment) * data.Length < room)
                {
                    return true;
                }
            }

            return false;
        }

        // ------------------------------------------------------------------ reading

        /// <summary>
        /// A segment's bridge spans: the ones kept on it, or (for roads saved
        /// before bridges were kept) designed afresh. Empty for roads on the ground.
        /// </summary>
        public static List<RoadBridgeSpan> BridgeSpans(EntityManager em, Entity segment)
        {
            var list = new List<RoadBridgeSpan>();
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            if (!Bridged(data.Vertical))
            {
                return list;
            }

            if (em.HasBuffer<RoadBridgeSpan>(segment))
            {
                DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(segment, isReadOnly: true);
                for (int i = 0; i < spans.Length; i++) list.Add(spans[i]);
                return list;
            }

            if (!MapSession.HasMap)
            {
                return list;
            }

            float3[] profile = RoadGrading.CurveProfile(data.Curve);
            BridgeDesign design = DesignBridges(em, MapSession.Current, data.Curve, profile, SegmentCrossSection.HalfWidth(em, segment),
                BridgeStyle.Auto, segment, out BridgePath path);
            foreach (BridgeStructure structure in design.Structures)
            {
                foreach (BridgeSpan span in structure.Spans)
                {
                    list.Add(new RoadBridgeSpan { T0 = path.TAt(span.From), T1 = path.TAt(span.To), Type = span.Type, Above = (byte)(span.Above ? 1 : 0) });
                }
            }

            return list;
        }
    }
}
