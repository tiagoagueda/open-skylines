using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// Pure geometry used by the road editor, the lane builder and the mesh
    /// builder. Keeping it here means the simulation and the view agree on where
    /// junctions start and end.
    /// </summary>
    public static class RoadGeometry
    {
        /// <summary>One segment end as seen from the node it meets.</summary>
        public struct NodeArm
        {
            /// <summary>Unit direction pointing away from the node along the segment, on XZ.</summary>
            public float3 Direction;

            /// <summary>Length of the segment; caps the trim so short segments keep some road.</summary>
            public float SegmentLength;

            public float Angle => math.atan2(Direction.z, Direction.x);
        }

        /// <summary>
        /// Direction pointing away from a node along a segment. atStart is true
        /// when the node is the segment's Start.
        /// </summary>
        public static float3 ArmDirection(in Bezier3 curve, bool atStart) =>
            atStart ? curve.Direction(0f) : -curve.Direction(1f);

        /// <summary>
        /// How far each arm must be cut back from the node so neighbouring roads do
        /// not overlap. Arms are given in any order; trims come back in the same order.
        /// </summary>
        public static void ComputeTrims(IReadOnlyList<NodeArm> arms, float[] trims)
        {
            int count = arms.Count;
            if (count <= 1)
            {
                if (count == 1)
                {
                    trims[0] = 0f;
                }

                return;
            }

            // Sort arm indices counter-clockwise by angle.
            var order = new int[count];
            for (int i = 0; i < count; i++)
            {
                order[i] = i;
            }

            Array.Sort(order, (x, y) => arms[x].Angle.CompareTo(arms[y].Angle));

            // Junctions with three or more arms get at least a box the width of the road.
            float minimum = count >= 3 ? RoadSpec.HalfWidth : 0f;

            for (int k = 0; k < count; k++)
            {
                int i = order[k];
                int next = order[(k + 1) % count];
                int previous = order[(k + count - 1) % count];

                float trim = math.max(
                    TrimForGap(AngleBetweenCcw(arms[i].Direction, arms[next].Direction)),
                    TrimForGap(AngleBetweenCcw(arms[previous].Direction, arms[i].Direction)));
                trim = math.max(trim, minimum);
                trims[i] = math.min(trim, arms[i].SegmentLength * 0.45f);
            }
        }

        /// <summary>
        /// Distance from the node at which two roads separated by gapRadians stop
        /// overlapping. Gaps of 180 degrees or more never overlap on that side.
        /// </summary>
        static float TrimForGap(float gapRadians)
        {
            if (gapRadians >= math.PI - 0.01f)
            {
                return 0f;
            }

            float half = math.max(gapRadians * 0.5f, 0.05f);
            // A small margin keeps kerbs from touching in sharp corners.
            return RoadSpec.HalfWidth / math.tan(half) + 0.5f;
        }

        /// <summary>Counter-clockwise angle from a to b on XZ, in [0, 2pi).</summary>
        public static float AngleBetweenCcw(float3 a, float3 b)
        {
            float angle = math.atan2(b.z, b.x) - math.atan2(a.z, a.x);
            if (angle < 0f)
            {
                angle += 2f * math.PI;
            }

            return angle;
        }

        /// <summary>A place where two curves cross on XZ.</summary>
        public struct Crossing
        {
            public float TA;
            public float TB;
            public float3 Point;
        }

        /// <summary>
        /// Finds the points where two curves cross on XZ, by intersecting polyline
        /// approximations. Accurate to well under a metre at road scale.
        /// </summary>
        public static void FindCrossings(in Bezier3 a, float lengthA, in Bezier3 b, float lengthB, List<Crossing> results)
        {
            float4 ba = a.BoundsXZ();
            float4 bb = b.BoundsXZ();
            if (ba.x > bb.z || bb.x > ba.z || ba.y > bb.w || bb.y > ba.w)
            {
                return;
            }

            int stepsA = math.clamp((int)(lengthA / 3f), 4, 96);
            int stepsB = math.clamp((int)(lengthB / 3f), 4, 96);

            var pointsB = new float2[stepsB + 1];
            for (int j = 0; j <= stepsB; j++)
            {
                pointsB[j] = b.Position(j / (float)stepsB).xz;
            }

            float2 previousA = a.A.xz;
            for (int i = 1; i <= stepsA; i++)
            {
                float2 currentA = a.Position(i / (float)stepsA).xz;
                for (int j = 1; j <= stepsB; j++)
                {
                    if (!SegmentsIntersect(previousA, currentA, pointsB[j - 1], pointsB[j], out float u, out float v))
                    {
                        continue;
                    }

                    float ta = (i - 1 + u) / stepsA;
                    float tb = (j - 1 + v) / stepsB;
                    float3 point = a.Position(ta);

                    // A crossing exactly at a polyline vertex is found twice.
                    bool duplicate = false;
                    foreach (Crossing existing in results)
                    {
                        if (Bezier3.DistanceSqXZ(existing.Point, point) < 0.25f)
                        {
                            duplicate = true;
                            break;
                        }
                    }

                    if (!duplicate)
                    {
                        results.Add(new Crossing { TA = ta, TB = tb, Point = point });
                    }
                }

                previousA = currentA;
            }
        }

        /// <summary>2D segment intersection; u and v are the parameters on each segment.</summary>
        public static bool SegmentsIntersect(float2 p0, float2 p1, float2 q0, float2 q1, out float u, out float v)
        {
            float2 r = p1 - p0;
            float2 s = q1 - q0;
            float denominator = r.x * s.y - r.y * s.x;
            u = v = 0f;
            if (math.abs(denominator) < 1e-9f)
            {
                return false; // Parallel or collinear: no single crossing point.
            }

            float2 qp = q0 - p0;
            u = (qp.x * s.y - qp.y * s.x) / denominator;
            v = (qp.x * r.y - qp.y * r.x) / denominator;
            // A little tolerance so a road passing exactly through a vertex is not missed.
            const float epsilon = 1e-4f;
            return u >= -epsilon && u <= 1f + epsilon && v >= -epsilon && v <= 1f + epsilon;
        }
    }
}
