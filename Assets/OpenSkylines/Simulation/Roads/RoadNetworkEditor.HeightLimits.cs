using System.Collections.Generic;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Terrain;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>Height limits for roads (issue #573): viaducts, embankments and bridges' towers under airport cones and protected views.</summary>
    public static partial class RoadNetworkEditor
    {
        /// <summary>A road this far or more above the ground counts as raised (an embankment or a viaduct), metres.</summary>
        const float RaisedAbove = 0.5f;

        /// <summary>
        /// Marks a plan <see cref="RoadPlan.Problem.HeightLimit"/> when what it
        /// raises above the ground (its deck on structures or embankments, and
        /// over each bridge span what stands on the deck,
        /// <see cref="BridgeRules.SuperstructureAt"/>) would reach above the
        /// map's height limits. A road on the ground is left alone: it raises
        /// nothing above the ground it lies on.
        /// </summary>
        static void CheckHeightLimits(TerrainMap map, RoadPlan plan, float halfWidth)
        {
            if (map == null || map.HeightLimits.IsEmpty || plan.Profile.Count == 0) return;
            BridgeRules rules = BridgeRules.Current;
            bool designs = plan.Bridges.Count == plan.PieceStarts.Count;
            var points = new List<(float x, float z)>();
            var tops = new List<float>();
            float worst = 0f, worstLimit = 0f, worstX = 0f, worstZ = 0f;
            for (int p = 0; p < plan.PieceStarts.Count; p++)
            {
                int start = plan.PieceStarts[p];
                int end = p + 1 < plan.PieceStarts.Count ? plan.PieceStarts[p + 1] : plan.Profile.Count;
                BridgeDesign design = designs ? plan.Bridges[p] : null;
                points.Clear();
                tops.Clear();
                float along = 0f;
                for (int k = start; k < end; k++)
                {
                    float3 q = plan.Profile[k];
                    if (k > start) along += math.distance(plan.Profile[k - 1].xz, q.xz);
                    bool structure = k < plan.OnStructure.Count && plan.OnStructure[k];
                    bool tunnel = k < plan.InTunnel.Count && plan.InTunnel[k];
                    bool raised = !tunnel && (structure || q.y - map.HeightAt(q.xz) >= RaisedAbove);
                    points.Add((q.x, q.z));
                    // A stretch of road on the ground or in a tunnel stands at its ground: it cannot be over a limit the ground is not.
                    tops.Add(raised ? q.y + Superstructure(design, rules, along) : float.NegativeInfinity);
                }

                float over = map.HeightLimits.WorstExcessAlong(points, tops, halfWidth, out float limit, out float x, out float z);
                if (over > worst)
                {
                    worst = over;
                    worstLimit = limit;
                    worstX = x;
                    worstZ = z;
                }
            }

            if (worst <= 0f) return;
            plan.Issue = RoadPlan.Problem.HeightLimit;
            plan.HeightLimitShort = worst;
            plan.HeightLimitSource = map.HeightLimits.SourceAt(worstX, worstZ);
        }

        /// <summary>
        /// A road under a landmark structure that declares its parts ([clearance],
        /// issue #571): through one of its towers or piers it is
        /// <see cref="RoadPlan.Problem.Pier"/>; under its deck with less than
        /// <paramref name="clearance"/> below the underside (or in the deck
        /// itself) it is <see cref="RoadPlan.Problem.CrossingHeight"/>, with
        /// <see cref="RoadPlan.ClearanceShort"/> how much lower it would have to
        /// go, as under a road bridge. A road over the deck is the bridge
        /// designer's (it keeps clear of the deck's top).
        /// </summary>
        static void CheckUnderLandmarks(EntityManager em, RoadPlan plan, float halfWidth, float clearance)
        {
            if (plan.Profile.Count == 0) return;
            float4 box = new float4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
            foreach (float3 p in plan.Profile) box = new float4(math.min(box.x, p.x), math.min(box.y, p.z), math.max(box.z, p.x), math.max(box.w, p.z));
            box += new float4(-halfWidth, -halfWidth, halfWidth, halfWidth);
            var solids = new List<Core.Assets.ClearanceSolid>();
            var pieces = new List<Core.Assets.ClearanceDeckPiece>();
            float worst = 0f;
            foreach ((Core.Assets.ClearanceSolid solid, Core.Assets.ClearanceDeckPiece piece, bool isSolid) in OverheadStructures.LandmarkParts(em, box, solids, pieces))
            {
                for (int k = 0; k < plan.Profile.Count; k++)
                {
                    float3 q = plan.Profile[k];
                    if (k < plan.InTunnel.Count && plan.InTunnel[k]) continue; // a tunnel passes below everything
                    if (isSolid)
                    {
                        var f = new Core.Zoning.Rect2(new float2(solid.X, solid.Z), new float2(solid.AxisX, solid.AxisZ), new float2(solid.HalfAcross, solid.HalfAlong));
                        // On its top (within a deck's join height: the road off the Ponte's Almada anchorage, #591) is over it.
                        if (q.y < solid.Top - LandmarkDeckJoinHeight && Inside(f, q.xz, halfWidth))
                        {
                            plan.Issue = RoadPlan.Problem.Pier;
                            return;
                        }

                        continue;
                    }

                    float2 a = new float2(piece.X0, piece.Z0), b = new float2(piece.X1, piece.Z1);
                    var deck = new Core.Zoning.Rect2((a + b) * 0.5f, math.normalizesafe(b - a, new float2(0f, 1f)), new float2(piece.HalfWidth, math.distance(a, b) * 0.5f));
                    if (q.y >= piece.Top || !Inside(deck, q.xz, halfWidth)) continue; // over it, or beside it
                    float shortBy = q.y + clearance - piece.Underside;
                    if (shortBy > worst) worst = shortBy;
                }
            }

            if (worst > 0.01f)
            {
                plan.Issue = RoadPlan.Problem.CrossingHeight;
                plan.ClearanceShort = worst;
            }
        }

        /// <summary>Whether a road's centre point, <paramref name="halfWidth"/> wide each side, comes over a footprint.</summary>
        static bool Inside(in Core.Zoning.Rect2 f, float2 p, float halfWidth)
        {
            float2 d = p - f.Centre;
            return math.abs(math.dot(d, f.Right)) <= f.HalfSize.x + halfWidth && math.abs(math.dot(d, f.Forward)) <= f.HalfSize.y + halfWidth;
        }

        /// <summary>What stands on the deck at a point of a piece's bridges, metres over it.</summary>
        static float Superstructure(BridgeDesign design, BridgeRules rules, float along)
        {
            if (design == null) return 0f;
            float top = 0f;
            foreach (BridgeStructure structure in design.Structures)
            {
                if (along < structure.From || along > structure.To) continue;
                foreach (BridgeSpan span in structure.Spans)
                {
                    if (along >= span.From && along <= span.To) top = math.max(top, rules.SuperstructureAt(span, along - span.From));
                }
            }

            return top;
        }
    }
}
