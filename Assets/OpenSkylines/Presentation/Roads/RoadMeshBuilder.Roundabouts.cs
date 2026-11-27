using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using Unity.Mathematics;

namespace OpenSkylines.Presentation.Roads
{
    public sealed partial class RoadMeshBuilder
    {
        /// <summary>How high the central island's grass stands above the pavement, metres.</summary>
        const float IslandRise = 0.15f;

        /// <summary>While true, the lane line of a spiral-marked ring spirals out to the outer kerb by the segment's end.</summary>
        bool m_SpiralToEnd;

        /// <summary>
        /// One segment of a roundabout's ring: the road as <see cref="AddSegment(in Bezier3, float, CrossSection)"/>
        /// draws it, with the lane line spiralling out to the outer kerb where a road
        /// leaves at the segment's end (<paramref name="spiralToEnd"/>, on rings with spiral
        /// markings), and its wedge of the central island, kerbed and grassed, from the
        /// untrimmed <paramref name="full"/> curve so the wedges of the ring close the disc.
        /// </summary>
        public void AddRingSegment(in Bezier3 trimmed, float trimmedLength, in Bezier3 full, CrossSection section, bool spiralToEnd)
        {
            m_SpiralToEnd = spiralToEnd && RoundaboutDesign.Discipline(section) == RingLaneDiscipline.Spiral;
            try
            {
                AddSegment(trimmed, trimmedLength, section);
            }
            finally
            {
                m_SpiralToEnd = false;
            }

            AddIslandWedge(full, section.HalfWidth);
        }

        /// <summary>
        /// The line between ring lanes k-1 and k as a spiral: it runs at its place over the
        /// first part of the segment, then sweeps out to the outer edge of the carriageway,
        /// so the outer lane ends at the exit and the inner lane takes its place. False
        /// (nothing drawn) unless a spiral was asked for.
        /// </summary>
        bool AddSpiralLine(in Bezier3 centre, float length, CrossSection section, float2[] edges, int k)
        {
            if (!m_SpiralToEnd)
            {
                return false;
            }

            // The outer lane is the one on the footway's side.
            int sidewalk = section.Lanes.FindIndex(l => l.Type == LaneType.Sidewalk);
            float from = edges[k].x;
            float to = sidewalk > k ? edges[k].y : edges[k - 1].x;
            const float Dash = 2f, Gap = 2f;
            for (float d = Gap * 0.5f; d + Dash <= length; d += Dash + Gap)
            {
                float t0 = d / length, t1 = (d + Dash) / length;
                AddMarking(centre, t0, t1, math.lerp(from, to, math.smoothstep(0.35f, 1f, t0)),
                    math.lerp(from, to, math.smoothstep(0.35f, 1f, t1)));
            }

            return true;
        }

        void AddMarking(in Bezier3 centre, float t0, float t1, float offset0, float offset1)
        {
            float3 p0 = centre.Position(t0) + centre.Right(t0) * offset0;
            float3 p1 = centre.Position(t1) + centre.Right(t1) * offset1;
            float3 r0 = centre.Right(t0) * MarkingHalfWidth;
            float3 r1 = centre.Right(t1) * MarkingHalfWidth;
            p0.y = m_OnDeck ? p0.y + MarkingY : MarkingY;
            p1.y = m_OnDeck ? p1.y + MarkingY : MarkingY;
            AddQuadUp(MarkingSubMesh, p0 - r0, p0 + r0, p1 + r1, p1 - r1);
        }

        /// <summary>
        /// The piece of the central island inside one ring segment: grass a little above
        /// the pavement, from the circle's centre out to the inner kerb, with the kerb's face.
        /// </summary>
        void AddIslandWedge(in Bezier3 ring, float halfWidth)
        {
            float2 a = ring.A.xz, m = ring.Position(0.5f).xz, d = ring.D.xz;
            if (!Circumcentre(a, m, d, out float2 centre))
            {
                return;
            }

            float radius = math.distance(centre, a) - halfWidth;
            if (radius < 1f)
            {
                return;
            }

            // The island is on the side the ring bends to.
            float2 d0 = ring.Direction(0f).xz, d1 = ring.Direction(1f).xz;
            float inner = d0.x * d1.y - d0.y * d1.x > 0f ? -halfWidth : halfWidth;

            float length = ring.Length();
            int steps = math.clamp((int)math.ceil(length / 2f), 2, 64);
            int rings = math.clamp((int)math.ceil(radius / 3f), 1, 16);
            float top = PavementY + IslandRise;
            float3 c = new float3(centre.x, 0f, centre.y);
            float3 previous = default;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float3 edge = Flat(ring.Position(t) + ring.Right(t) * inner);
                if (i > 0)
                {
                    for (int r = 0; r < rings; r++)
                    {
                        float f0 = r / (float)rings, f1 = (r + 1) / (float)rings;
                        float3 a0 = math.lerp(c, previous, f0), a1 = math.lerp(c, previous, f1);
                        float3 b0 = math.lerp(c, edge, f0), b1 = math.lerp(c, edge, f1);
                        if (r == 0)
                        {
                            AddTriangleUp(GrassSubMesh, c + Up(top), a1 + Up(top), b1 + Up(top));
                        }
                        else
                        {
                            AddQuadUp(GrassSubMesh, a0 + Up(top), a1 + Up(top), b1 + Up(top), b0 + Up(top));
                        }
                    }

                    // The island's kerb, facing the ring.
                    float3 outward = math.normalizesafe((previous + edge) * 0.5f - c);
                    AddWall(previous, edge, outward, PavementY, top);
                }

                previous = edge;
            }
        }

        /// <summary>Centre of the circle through three points on XZ; false when they are in line.</summary>
        static bool Circumcentre(float2 a, float2 b, float2 c, out float2 centre)
        {
            // Relative to a, for precision far from the map's origin.
            b -= a;
            c -= a;
            float d = 2f * (b.x * c.y - b.y * c.x);
            centre = default;
            if (math.abs(d) < 1e-4f)
            {
                return false;
            }

            float b2 = math.lengthsq(b), c2 = math.lengthsq(c);
            centre = a + new float2(c.y * b2 - b.y * c2, b.x * c2 - c.x * b2) / d;
            return true;
        }
    }
}
