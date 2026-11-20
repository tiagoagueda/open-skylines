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

            /// <summary>Half the road's width; 0 for the original 12 m road.</summary>
            public float HalfWidth;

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
        /// not overlap, treating each arm as straight (see <see cref="Lanes.IntersectionGeometry"/>
        /// for curved arms). Arms are given in any order; trims come back in the same order.
        /// </summary>
        public static void ComputeTrims(IReadOnlyList<NodeArm> arms, float[] trims)
        {
            var geometryArms = new List<Lanes.IntersectionGeometry.Arm>(arms.Count);
            foreach (NodeArm arm in arms)
            {
                float half = arm.HalfWidth > 0f ? arm.HalfWidth : RoadSpec.HalfWidth;
                float2 d = math.normalizesafe(arm.Direction.xz, new float2(1f, 0f));
                geometryArms.Add(new Lanes.IntersectionGeometry.Arm
                {
                    Centre = new[] { float2.zero, d * math.max(arm.SegmentLength, 0.01f) },
                    LeftHalfWidth = half,
                    RightHalfWidth = half,
                });
            }

            float[] result = Lanes.IntersectionGeometry.Compute(geometryArms).Trims;
            for (int i = 0; i < result.Length; i++)
            {
                trims[i] = result[i];
            }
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
