using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using Unity.Mathematics;

namespace OpenSkylines.Presentation.Roads
{
    public sealed partial class RoadMeshBuilder
    {
        /// <summary>
        /// A turn pocket cut into a raised strip of a segment (#563, the lane
        /// network's <c>NetLane.Pocket</c>): the strip (a median) lowered to
        /// the carriageway from the side of the lane it widens out of, over
        /// the pocket's length, and over its taper a widening wedge of it.
        /// Positions run along the segment's trimmed curve, 0 at its Start;
        /// <see cref="AtStart"/> for a pocket of the lanes running towards the
        /// Start (it ends there).
        /// </summary>
        public struct PocketCut
        {
            /// <summary>The strip of the cross-section the pocket takes.</summary>
            public int Strip;

            /// <summary>Whether the lane it widens out of is on the strip's left (lower index), so the cut starts at the strip's left edge.</summary>
            public bool FromLeft;

            /// <summary>Whether the pocket ends at the segment's Start.</summary>
            public bool AtStart;

            /// <summary>Where the taper starts and where the pocket is at full width, as shares of the segment from the end it does not reach.</summary>
            public float TaperFrom, FullFrom;

            /// <summary>How much of the strip is cut away at <paramref name="t"/> along the segment: 0 before the taper, 1 in the pocket.</summary>
            public float Share(float t)
            {
                float s = AtStart ? 1f - t : t;
                if (s <= TaperFrom) return 0f;
                if (s >= FullFrom) return 1f;
                return (s - TaperFrom) / math.max(1e-4f, FullFrom - TaperFrom);
            }
        }

        /// <summary>The pockets of the next segment added; the caller fills and clears them around <see cref="AddSegment(in Bezier3, float, CrossSection, bool, bool)"/>.</summary>
        public readonly List<PocketCut> Pockets = new List<PocketCut>();

        /// <summary>
        /// Stretches of the next segment's deck left out, from and to along its
        /// trimmed curve (0 to 1): an open movable span (#564), whose leaves,
        /// swing span or lift span the movable bridge view draws as they move.
        /// The caller fills and clears them as <see cref="Pockets"/>.
        /// </summary>
        public readonly List<float2> DeckGaps = new List<float2>();

        /// <summary>Whether the middle of a stretch from <paramref name="t0"/> to <paramref name="t1"/> lies in a deck gap.</summary>
        bool InDeckGap(float t0, float t1)
        {
            if (DeckGaps.Count == 0) return false;
            float t = (t0 + t1) * 0.5f;
            foreach (float2 g in DeckGaps)
            {
                if (t >= g.x && t <= g.y) return true;
            }

            return false;
        }

        bool PocketOf(int strip, out PocketCut cut)
        {
            foreach (PocketCut c in Pockets)
            {
                if (c.Strip == strip)
                {
                    cut = c;
                    return true;
                }
            }

            cut = default;
            return false;
        }

        /// <summary>
        /// One slice of a raised strip with a pocket cut into it: the cut part at
        /// carriageway level beside the lane it widens out of, the rest raised,
        /// with a kerb along the cut's slanting edge. False (nothing added) where
        /// the slice is clear of the pocket and its taper.
        /// </summary>
        bool AddPocketSlice(in PocketCut cut, float t0, float t1, float3 p0, float3 r0, float3 p1, float3 r1, float2 edge,
            bool leftRaised, bool rightRaised, bool outerLeft, bool outerRight, int subMesh)
        {
            float f0 = cut.Share(t0), f1 = cut.Share(t1);
            if (f0 <= 0f && f1 <= 0f) return false;
            float width = edge.y - edge.x;
            // The boundary between the cut (low) and what is left of the strip (raised), at each end of the slice.
            float b0 = cut.FromLeft ? edge.x + width * f0 : edge.y - width * f0;
            float b1 = cut.FromLeft ? edge.x + width * f1 : edge.y - width * f1;
            float2 low0 = cut.FromLeft ? new float2(edge.x, b0) : new float2(b0, edge.y);
            float2 low1 = cut.FromLeft ? new float2(edge.x, b1) : new float2(b1, edge.y);
            float2 high0 = cut.FromLeft ? new float2(b0, edge.y) : new float2(edge.x, b0);
            float2 high1 = cut.FromLeft ? new float2(b1, edge.y) : new float2(edge.x, b1);

            AddQuadUp(AsphaltSubMesh, p0 + r0 * low0.x + Up(AsphaltY), p0 + r0 * low0.y + Up(AsphaltY),
                p1 + r1 * low1.y + Up(AsphaltY), p1 + r1 * low1.x + Up(AsphaltY));

            if (f0 < 1f || f1 < 1f)
            {
                AddQuadUp(subMesh, p0 + r0 * high0.x + Up(PavementY), p0 + r0 * high0.y + Up(PavementY),
                    p1 + r1 * high1.y + Up(PavementY), p1 + r1 * high1.x + Up(PavementY));
                float3 right = (r0 + r1) * 0.5f;
                // The kerb along the cut, facing it; and the strip's far kerb as before.
                AddWall(p0 + r0 * b0, p1 + r1 * b1, cut.FromLeft ? -right : right);
                if (cut.FromLeft && !rightRaised) AddWall(p0 + r0 * edge.y, p1 + r1 * edge.y, right, outerRight ? EdgeBottom : AsphaltY);
                if (!cut.FromLeft && !leftRaised) AddWall(p0 + r0 * edge.x, p1 + r1 * edge.x, -right, outerLeft ? EdgeBottom : AsphaltY);
            }
            else
            {
                // All of the strip cut away: the kerb of the strip beyond it, if that one is low, faces the pocket instead.
                float3 right = (r0 + r1) * 0.5f;
                if (cut.FromLeft && rightRaised) AddWall(p0 + r0 * edge.y, p1 + r1 * edge.y, -right);
                if (!cut.FromLeft && leftRaised) AddWall(p0 + r0 * edge.x, p1 + r1 * edge.x, right);
            }

            return true;
        }

        /// <summary>
        /// The pocket's markings: a dashed line between it and the lane it widens
        /// out of, along its full width (drivers may move over, as in any lane).
        /// </summary>
        void AddPocketMarkings(in Bezier3 centre, float length, float2[] edges)
        {
            foreach (PocketCut cut in Pockets)
            {
                if (cut.Strip < 0 || cut.Strip >= edges.Length) continue;
                float offset = cut.FromLeft ? edges[cut.Strip].x : edges[cut.Strip].y;
                for (float d = DashGap * 0.5f; d + DashLength <= length; d += DashLength + DashGap)
                {
                    float t0 = d / length, t1 = (d + DashLength) / length;
                    if (cut.Share(t0) >= 1f && cut.Share(t1) >= 1f) AddMarking(centre, t0, t1, offset);
                }
            }
        }
    }
}
