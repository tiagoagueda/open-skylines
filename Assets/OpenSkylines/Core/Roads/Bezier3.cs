using Unity.Mathematics;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// Cubic Bezier curve in world space. Roads, lanes and junction connections
    /// are all described by one of these. Road geometry is flat for now, so the
    /// queries that need a plane (closest point, crossings, offsets) work on XZ.
    /// </summary>
    public struct Bezier3
    {
        public float3 A;
        public float3 B;
        public float3 C;
        public float3 D;

        public Bezier3(float3 a, float3 b, float3 c, float3 d)
        {
            A = a;
            B = b;
            C = c;
            D = d;
        }

        /// <summary>A straight line from a to d with evenly spaced control points.</summary>
        public static Bezier3 Line(float3 a, float3 d) =>
            new Bezier3(a, math.lerp(a, d, 1f / 3f), math.lerp(a, d, 2f / 3f), d);

        /// <summary>
        /// The cubic equivalent of a quadratic curve through a, bent towards
        /// control, ending at d. This is what the curved road tool draws.
        /// </summary>
        public static Bezier3 FromQuadratic(float3 a, float3 control, float3 d) =>
            new Bezier3(a, a + (control - a) * (2f / 3f), d + (control - d) * (2f / 3f), d);

        public readonly float3 Position(float t)
        {
            float u = 1f - t;
            return u * u * u * A + 3f * u * u * t * B + 3f * u * t * t * C + t * t * t * D;
        }

        /// <summary>First derivative (not normalised).</summary>
        public readonly float3 Derivative(float t)
        {
            float u = 1f - t;
            return 3f * u * u * (B - A) + 6f * u * t * (C - B) + 3f * t * t * (D - C);
        }

        /// <summary>Unit direction of travel on the XZ plane at t.</summary>
        public readonly float3 Direction(float t)
        {
            float3 d = Derivative(t);
            d.y = 0f;
            if (math.lengthsq(d) < 1e-8f)
            {
                // Degenerate control points at an end: fall back to the chord.
                d = D - A;
                d.y = 0f;
            }

            return math.normalizesafe(d, new float3(0f, 0f, 1f));
        }

        /// <summary>Unit vector to the right of the direction of travel, on XZ.</summary>
        public readonly float3 Right(float t) => RightOf(Direction(t));

        public static float3 RightOf(float3 direction) => new float3(direction.z, 0f, -direction.x);

        /// <summary>Arc length, approximated with a polyline of the given number of steps.</summary>
        public readonly float Length(int steps = 24)
        {
            float length = 0f;
            float3 previous = A;
            for (int i = 1; i <= steps; i++)
            {
                float3 p = Position(i / (float)steps);
                length += math.distance(previous, p);
                previous = p;
            }

            return length;
        }

        public readonly Bezier3 Reversed() => new Bezier3(D, C, B, A);

        /// <summary>Splits the curve at t into two curves that meet exactly at Position(t).</summary>
        public readonly void Split(float t, out Bezier3 left, out Bezier3 right)
        {
            float3 ab = math.lerp(A, B, t);
            float3 bc = math.lerp(B, C, t);
            float3 cd = math.lerp(C, D, t);
            float3 abc = math.lerp(ab, bc, t);
            float3 bcd = math.lerp(bc, cd, t);
            float3 p = math.lerp(abc, bcd, t);
            left = new Bezier3(A, ab, abc, p);
            right = new Bezier3(p, bcd, cd, D);
        }

        /// <summary>The part of the curve between t0 and t1 (t0 &lt; t1).</summary>
        public readonly Bezier3 Sub(float t0, float t1)
        {
            if (t0 <= 0f && t1 >= 1f)
            {
                return this;
            }

            Split(t1, out Bezier3 head, out _);
            if (t0 <= 0f || t1 <= 0f)
            {
                return head;
            }

            head.Split(t0 / t1, out _, out Bezier3 middle);
            return middle;
        }

        /// <summary>
        /// Moves the end points to new positions and shifts the inner control
        /// points with them, keeping the curve's shape near each end.
        /// </summary>
        public readonly Bezier3 WithEnds(float3 a, float3 d) => new Bezier3(a, B + (a - A), C + (d - D), d);

        /// <summary>
        /// Approximate parallel curve, <paramref name="offset"/> metres to the right
        /// (negative for left). Exact for straight lines, close for gentle curves.
        /// </summary>
        public readonly Bezier3 Offset(float offset)
        {
            float3 r0 = Right(0f) * offset;
            float3 r1 = Right(1f) * offset;
            float3 rMid = Right(0.5f) * offset;

            var result = new Bezier3(A + r0, B + r0, C + r1, D + r1);

            // Pull the inner control points so the midpoint lands on the offset
            // midpoint; this keeps lanes on curves at a constant distance.
            float3 error = (Position(0.5f) + rMid) - result.Position(0.5f);
            error.y = 0f;
            result.B += error * (4f / 3f);
            result.C += error * (4f / 3f);
            return result;
        }

        /// <summary>Parameter of the point on the curve closest to p, measured on XZ.</summary>
        public readonly float ClosestT(float3 p, int steps = 32)
        {
            float bestT = 0f;
            float bestD = float.MaxValue;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float d = DistanceSqXZ(Position(t), p);
                if (d < bestD)
                {
                    bestD = d;
                    bestT = t;
                }
            }

            // Refine around the best sample.
            float step = 1f / steps;
            for (int i = 0; i < 12; i++)
            {
                step *= 0.5f;
                float t0 = math.max(0f, bestT - step);
                float t1 = math.min(1f, bestT + step);
                float d0 = DistanceSqXZ(Position(t0), p);
                float d1 = DistanceSqXZ(Position(t1), p);
                if (d0 < bestD)
                {
                    bestD = d0;
                    bestT = t0;
                }

                if (d1 < bestD)
                {
                    bestD = d1;
                    bestT = t1;
                }
            }

            return bestT;
        }

        public readonly float DistanceXZ(float3 p) => math.sqrt(DistanceSqXZ(Position(ClosestT(p)), p));

        /// <summary>Axis-aligned bounds of the control points on XZ (min.xy, max.xy), which contain the curve.</summary>
        public readonly float4 BoundsXZ()
        {
            float2 a = A.xz, b = B.xz, c = C.xz, d = D.xz;
            float2 min = math.min(math.min(a, b), math.min(c, d));
            float2 max = math.max(math.max(a, b), math.max(c, d));
            return new float4(min, max);
        }

        public static float DistanceSqXZ(float3 a, float3 b)
        {
            float2 d = a.xz - b.xz;
            return math.dot(d, d);
        }
    }
}
