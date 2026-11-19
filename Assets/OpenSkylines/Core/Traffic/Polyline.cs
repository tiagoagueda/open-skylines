using System;
using Unity.Mathematics;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// The centre line of a lane or a turn, as points in map coordinates (metres),
    /// with the distance along the line at each point. Movement code only asks
    /// "where is the point this far along", so any curve the road code builds
    /// (Bezier, arc, straight) reaches traffic as a sampled polyline.
    /// </summary>
    public sealed class Polyline
    {
        readonly float3[] m_Points;
        readonly float[] m_Distances;

        public Polyline(params float3[] points)
        {
            if (points == null || points.Length < 2)
            {
                throw new ArgumentException("A polyline needs at least two points.", nameof(points));
            }

            m_Points = (float3[])points.Clone();
            m_Distances = new float[m_Points.Length];
            for (int i = 1; i < m_Points.Length; i++)
            {
                m_Distances[i] = m_Distances[i - 1] + math.distance(m_Points[i - 1], m_Points[i]);
            }
        }

        /// <summary>Length along the line, in metres.</summary>
        public float Length => m_Distances[m_Distances.Length - 1];

        public int PointCount => m_Points.Length;

        public float3 this[int index] => m_Points[index];

        public float3 Start => m_Points[0];

        public float3 End => m_Points[m_Points.Length - 1];

        /// <summary>Direction of travel at the start, on the ground plane, normalised.</summary>
        public float2 StartHeading => Heading(m_Points[0], m_Points[1]);

        /// <summary>Direction of travel at the end, on the ground plane, normalised.</summary>
        public float2 EndHeading => Heading(m_Points[m_Points.Length - 2], m_Points[m_Points.Length - 1]);

        /// <summary>The point <paramref name="distance"/> metres from the start, clamped to the line.</summary>
        public float3 PointAt(float distance)
        {
            int i = Segment(distance, out float t);
            return math.lerp(m_Points[i], m_Points[i + 1], t);
        }

        /// <summary>Unit direction of travel at <paramref name="distance"/> metres from the start.</summary>
        public float3 DirectionAt(float distance)
        {
            int i = Segment(distance, out _);
            return math.normalizesafe(m_Points[i + 1] - m_Points[i], new float3(0f, 0f, 1f));
        }

        /// <summary>The same line, run from end to start.</summary>
        public Polyline Reversed()
        {
            var points = (float3[])m_Points.Clone();
            Array.Reverse(points);
            return new Polyline(points);
        }

        /// <summary>
        /// Whether two lines cross on the ground plane (X and Z), ignoring
        /// touches at their ends.
        /// </summary>
        public static bool Crosses(Polyline a, Polyline b)
        {
            for (int i = 0; i + 1 < a.m_Points.Length; i++)
            {
                float2 p = a.m_Points[i].xz;
                float2 r = a.m_Points[i + 1].xz - p;
                for (int j = 0; j + 1 < b.m_Points.Length; j++)
                {
                    float2 q = b.m_Points[j].xz;
                    float2 s = b.m_Points[j + 1].xz - q;
                    float denominator = Cross(r, s);
                    if (math.abs(denominator) < 1e-6f)
                    {
                        continue; // parallel: lanes side by side never cross
                    }

                    float t = Cross(q - p, s) / denominator;
                    float u = Cross(q - p, r) / denominator;
                    if (Inside(t, i, a.m_Points.Length - 2) && Inside(u, j, b.m_Points.Length - 2))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // Within a segment, but not within a few millimetres of the line's own ends.
        static bool Inside(float t, int segment, int lastSegment)
        {
            const float eps = 1e-3f;
            if (t < 0f || t > 1f)
            {
                return false;
            }

            return !(segment == 0 && t < eps) && !(segment == lastSegment && t > 1f - eps);
        }

        static float Cross(float2 a, float2 b) => a.x * b.y - a.y * b.x;

        static float2 Heading(float3 from, float3 to) => math.normalizesafe(to.xz - from.xz, new float2(0f, 1f));

        int Segment(float distance, out float t)
        {
            int last = m_Points.Length - 2;
            if (distance <= 0f)
            {
                t = 0f;
                return 0;
            }

            if (distance >= Length)
            {
                t = 1f;
                return last;
            }

            int lo = 0;
            int hi = last;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (m_Distances[mid] <= distance)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            float span = m_Distances[lo + 1] - m_Distances[lo];
            t = span > 0f ? (distance - m_Distances[lo]) / span : 0f;
            return lo;
        }
    }
}
