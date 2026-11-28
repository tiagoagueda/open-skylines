using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// The structures over a place (issue #35): the decks of the bridges and
    /// viaducts kept on road and rail segments (<see cref="RoadBridgeSpan"/>),
    /// cut into short pieces with the height of their underside, and their
    /// supports (a pier or abutment where each span ends). Facilities, placed
    /// assets and growing buildings ask here whether they fit under them
    /// (<see cref="OverheadClearance"/>). Derived from the saved spans; never saved.
    /// </summary>
    public static class OverheadStructures
    {
        /// <summary>Half a pier's thickness along the deck, metres (a pier is as wide as the deck it carries).</summary>
        public const float PierHalfThickness = 1f;

        /// <summary>The plan box of a footprint.</summary>
        public static PlanBox Box(in Rect2 r) =>
            new PlanBox(new Vector2(r.Centre.x, r.Centre.y), new Vector2(r.Forward.x, r.Forward.y), r.HalfSize.y, r.HalfSize.x);

        /// <summary>
        /// Adds the deck pieces and supports of every bridge whose segment comes
        /// within <paramref name="bounds"/> (min x, min z, max x, max z).
        /// </summary>
        public static void Collect(EntityManager em, float4 bounds, List<OverheadDeck> decks, List<PlanBox> supports)
        {
            BridgeRules rules = BridgeRules.Current;
            using EntityQuery query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                Entity e = entities[i];
                if (!em.HasBuffer<RoadBridgeSpan>(e))
                {
                    continue;
                }

                DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(e, isReadOnly: true);
                if (spans.Length == 0)
                {
                    continue;
                }

                RoadSegment s = segments[i];
                float half = SegmentCrossSection.HalfWidth(em, e);
                float4 b = s.Curve.BoundsXZ();
                if (b.z + half < bounds.x || b.x - half > bounds.z || b.w + half < bounds.y || b.y - half > bounds.w)
                {
                    continue;
                }

                for (int k = 0; k < spans.Length; k++)
                {
                    RoadBridgeSpan span = spans[k];
                    float length = math.max(0.01f, (span.T1 - span.T0) * s.Length);
                    int pieces = math.max(1, (int)math.ceil(length / OverheadClearance.PieceLength));
                    float3 p0 = s.Curve.Position(span.T0);
                    float under0 = p0.y - OverheadClearance.DepthUnder(span.Type, length, 0f, span.Above != 0, rules);
                    for (int j = 1; j <= pieces; j++)
                    {
                        float u = j / (float)pieces;
                        float3 p1 = s.Curve.Position(math.lerp(span.T0, span.T1, u));
                        float under1 = p1.y - OverheadClearance.DepthUnder(span.Type, length, u, span.Above != 0, rules);
                        decks?.Add(new OverheadDeck(PlanBox.Between(new Vector2(p0.x, p0.z), new Vector2(p1.x, p1.z), half), math.min(under0, under1)));
                        p0 = p1;
                        under0 = under1;
                    }

                    if (supports == null)
                    {
                        continue;
                    }

                    // A support where each span starts, and where the last of a run of spans ends (an abutment).
                    supports.Add(Support(s.Curve, span.T0, half));
                    bool runEnds = k == spans.Length - 1 || math.abs(spans[k + 1].T0 - span.T1) > 1e-4f;
                    if (runEnds)
                    {
                        supports.Add(Support(s.Curve, span.T1, half));
                    }
                }
            }

            CollectLandmarks(em, bounds, decks, supports);
        }

        /// <summary>
        /// Placed structures that declare their solid parts and deck ([clearance],
        /// issue #571: a landmark bridge): within <paramref name="bounds"/>, their
        /// deck pieces with the height of their underside, and their solids as supports.
        /// </summary>
        public static void CollectLandmarks(EntityManager em, float4 bounds, List<OverheadDeck> decks, List<PlanBox> supports)
        {
            var solids = new List<Core.Assets.ClearanceSolid>();
            var pieces = new List<Core.Assets.ClearanceDeckPiece>();
            foreach ((Core.Assets.ClearanceSolid solid, Core.Assets.ClearanceDeckPiece piece, bool isSolid) in LandmarkParts(em, bounds, solids, pieces))
            {
                if (isSolid)
                {
                    supports?.Add(new PlanBox(new Vector2(solid.X, solid.Z), new Vector2(solid.AxisX, solid.AxisZ), solid.HalfAlong, solid.HalfAcross));
                }
                else
                {
                    decks?.Add(new OverheadDeck(PlanBox.Between(new Vector2(piece.X0, piece.Z0), new Vector2(piece.X1, piece.Z1), piece.HalfWidth), piece.Underside));
                }
            }
        }

        static readonly List<(Assets.PlacedAsset, Core.Assets.AssetDefinition)> s_WithClearance = new List<(Assets.PlacedAsset, Core.Assets.AssetDefinition)>();
        static (ulong world, uint version, Core.Assets.AssetCatalog catalog) s_WithClearanceKey;

        /// <summary>The placed assets that declare a [clearance], found again only when placed assets or the catalog change (props are many).</summary>
        static List<(Assets.PlacedAsset, Core.Assets.AssetDefinition)> WithClearance(EntityManager em)
        {
            Core.Assets.AssetCatalog catalog = Core.Assets.AssetCatalog.Current;
            var key = (em.World != null ? em.World.SequenceNumber : 0ul, Assets.PlacedAssets.Version(em), catalog);
            if (s_WithClearanceKey.world == key.Item1 && s_WithClearanceKey.version == key.Item2 && s_WithClearanceKey.catalog == catalog && s_WithClearanceKey.catalog != null)
            {
                return s_WithClearance;
            }

            s_WithClearance.Clear();
            s_WithClearanceKey = key;
            if (catalog == null) return s_WithClearance;
            foreach (Assets.PlacedAsset placed in Assets.PlacedAssets.All(em))
            {
                Core.Assets.AssetDefinition d = catalog.Find(placed.AssetKey)?.Definition;
                if (d?.Clearance != null) s_WithClearance.Add((placed, d));
            }

            return s_WithClearance;
        }

        /// <summary>
        /// The solids and deck pieces of every placed asset with a
        /// <see cref="Core.Assets.ClearanceSpec"/> whose own footprint comes within
        /// <paramref name="bounds"/> (min x, min z, max x, max z), standing on its
        /// base (<see cref="Core.Assets.StructureSpec.BaseHeight"/>). The lists are scratch.
        /// </summary>
        public static IEnumerable<(Core.Assets.ClearanceSolid solid, Core.Assets.ClearanceDeckPiece piece, bool isSolid)> LandmarkParts(
            EntityManager em, float4 bounds, List<Core.Assets.ClearanceSolid> solids, List<Core.Assets.ClearanceDeckPiece> pieces)
        {
            foreach ((Assets.PlacedAsset placed, Core.Assets.AssetDefinition d) in WithClearance(em))
            {
                float reach = (float)math.max(d.WidthMetres, d.DepthMetres) * 0.75f + 50f;
                if (placed.Position.x + reach < bounds.x || placed.Position.x - reach > bounds.z ||
                    placed.Position.y + reach < bounds.y || placed.Position.y - reach > bounds.w)
                {
                    continue;
                }

                float ground = Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.GroundHeight(placed.Position.x, placed.Position.y) : 0f;
                float sea = Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.Current.Definition.SeaLevel : 0f;
                solids.Clear();
                pieces.Clear();
                d.Clearance.Place(placed.Position.x, placed.Position.y, placed.Yaw, Core.Assets.StructureSpec.BaseHeight(d, ground, sea), solids, pieces);
                foreach (Core.Assets.ClearanceSolid s in solids) yield return (s, default, true);
                foreach (Core.Assets.ClearanceDeckPiece p in pieces)
                {
                    if (math.max(p.X0, p.X1) + p.HalfWidth < bounds.x || math.min(p.X0, p.X1) - p.HalfWidth > bounds.z ||
                        math.max(p.Z0, p.Z1) + p.HalfWidth < bounds.y || math.min(p.Z0, p.Z1) - p.HalfWidth > bounds.w)
                    {
                        continue;
                    }

                    yield return (default, p, false);
                }
            }
        }

        static PlanBox Support(in Bezier3 curve, float t, float half)
        {
            float3 at = curve.Position(t);
            float2 along = math.normalizesafe(curve.Direction(t).xz, new float2(1f, 0f));
            return new PlanBox(new Vector2(at.x, at.z), new Vector2(along.x, along.y), PierHalfThickness, half);
        }

        /// <summary>
        /// Whether something <paramref name="height"/> metres tall standing at
        /// <paramref name="baseHeight"/> on a footprint fits under the bridges
        /// there with <paramref name="clearance"/> kept over it, clear of their supports.
        /// </summary>
        public static OverheadVerdict Check(EntityManager em, in Rect2 footprint, float baseHeight, float height, float clearance)
        {
            var decks = new List<OverheadDeck>();
            var supports = new List<PlanBox>();
            Collect(em, footprint.Bounds(), decks, supports);
            return OverheadClearance.Check(decks, supports, Box(footprint), baseHeight, height, clearance, BridgeRules.Current.PierMargin);
        }

        /// <summary>
        /// How tall a building standing at <paramref name="baseHeight"/> on a
        /// footprint may be under the bridges there (their building clearance
        /// kept); infinite with none over it, at most 0 on a support or with no room.
        /// </summary>
        public static float BuildingHeadroom(EntityManager em, in Rect2 footprint, float baseHeight)
        {
            OverheadVerdict v = Check(em, footprint, baseHeight, 0f, BridgeRules.Current.BuildingClearance);
            return v.Problem == OverheadProblem.Support ? 0f : v.Headroom;
        }

        /// <summary>
        /// Why a building <paramref name="height"/> metres tall may not stand at
        /// <paramref name="baseHeight"/> on a footprint under a bridge, or above
        /// the height limit there (an airport cone or a protected view, issue #119)
        /// (translated, saying by how much it is too tall), or null when it fits.
        /// </summary>
        public static string BuildingRefusal(EntityManager em, in Rect2 footprint, float baseHeight, float height) =>
            HeightLimitRefusal(Core.Terrain.MapSession.Current, footprint, baseHeight, height) ??
            Reason(Check(em, footprint, baseHeight, height, BridgeRules.Current.BuildingClearance));

        /// <summary>
        /// The lowest height limit over a footprint (world Y; issue #119,
        /// <see cref="Core.Terrain.Layers.HeightLimitSet.LowestOver"/>), or
        /// positive infinity with none there or no map.
        /// </summary>
        public static float HeightLimitOver(Core.Terrain.TerrainMap map, in Rect2 footprint)
        {
            if (map == null) return float.PositiveInfinity;
            Core.Terrain.Layers.HeightLimitSet limits = map.HeightLimits;
            if (limits.IsEmpty) return float.PositiveInfinity;
            return limits.LowestOver(footprint.Centre.x, footprint.Centre.y, footprint.Forward.x, footprint.Forward.y, footprint.HalfSize.x, footprint.HalfSize.y);
        }

        /// <summary>Why something that tall may not stand on a footprint under the height limits (issue #119), or null when it fits.</summary>
        public static string HeightLimitRefusal(Core.Terrain.TerrainMap map, in Rect2 footprint, float baseHeight, float height)
        {
            float limit = HeightLimitOver(map, footprint);
            if (Core.Terrain.Layers.HeightLimits.Fits(limit, baseHeight, height)) return null;
            Core.Terrain.Layers.HeightLimitSource source = map.HeightLimits.SourceAt(footprint.Centre.x, footprint.Centre.y);
            return Core.Terrain.Layers.HeightLimits.Refusal(limit, baseHeight, height, source);
        }

        /// <summary>
        /// <see cref="HeightLimitRefusal"/> for something <paramref name="height"/>
        /// tall standing on the lowest ground under its footprint's corners and
        /// middle, as the service tool stands a building (issue #573: the
        /// stations and other buildings transport editors place, so a command
        /// from any source is checked the same); null with no map.
        /// </summary>
        public static string FootprintHeightLimitRefusal(in Rect2 footprint, float height)
        {
            if (!Core.Terrain.MapSession.HasMap) return null;
            float low = Core.Terrain.MapSession.GroundHeight(footprint.Centre.x, footprint.Centre.y);
            System.Span<float2> corners = stackalloc float2[4];
            footprint.Corners(corners);
            foreach (float2 c in corners) low = math.min(low, Core.Terrain.MapSession.GroundHeight(c.x, c.y));
            return HeightLimitRefusal(Core.Terrain.MapSession.Current, footprint, low, height);
        }

        /// <summary>
        /// Why a structure along a line, its top running straight from point
        /// to point (x, z, world Y of the top), may not be built under the
        /// height limits (issue #573, <see cref="Core.Terrain.Layers.HeightLimitSet.RefusalAlongLine"/>),
        /// or null when it keeps under them or there is no map.
        /// </summary>
        public static string LineHeightRefusal(IReadOnlyList<(float x, float z, float top)> line, float halfWidth)
        {
            if (!Core.Terrain.MapSession.HasMap) return null;
            Core.Terrain.Layers.HeightLimitSet limits = Core.Terrain.MapSession.Current.HeightLimits;
            return limits.IsEmpty ? null : limits.RefusalAlongLine(line, halfWidth);
        }

        /// <summary>A model's height from the asset catalog (its asset's height), metres, or <paramref name="fallback"/> when there is none.</summary>
        public static float ModelHeight(string assetId, float fallback)
        {
            if (string.IsNullOrEmpty(assetId)) return fallback;
            Core.Assets.AssetDefinition d = Core.Assets.AssetCatalog.Current?.Find(assetId)?.Definition;
            return d != null && d.HeightMetres > 0 ? (float)d.HeightMetres : fallback;
        }

        /// <summary>The player's reason for a verdict, or null when it is clear.</summary>
        public static string Reason(in OverheadVerdict verdict) => verdict.Problem switch
        {
            OverheadProblem.Support => Translations.T("A bridge pier stands here."),
            OverheadProblem.LowClearance => Translations.T("Too tall to fit under the bridge: {0} short of clearance.", DisplayUnits.Height(verdict.Short)),
            _ => null,
        };

        /// <summary>Whether a parameter of a segment's curve lies on one of its bridge spans, at least <paramref name="inset"/> inside it.</summary>
        public static bool OnDeck(EntityManager em, Entity segment, float t, float inset = 1e-4f)
        {
            if (!em.HasBuffer<RoadBridgeSpan>(segment))
            {
                return false;
            }

            DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(segment, isReadOnly: true);
            for (int i = 0; i < spans.Length; i++)
            {
                if (t > spans[i].T0 + inset && t < spans[i].T1 - inset)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
