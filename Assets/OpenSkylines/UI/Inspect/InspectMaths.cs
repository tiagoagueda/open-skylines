using System;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The arithmetic of click-to-inspect, Unity-free: where a ray from the
    /// camera meets an upright box (a building, a vehicle), so the nearest
    /// thing under the cursor can be picked without colliders.
    /// </summary>
    public static class InspectMaths
    {
        /// <summary>Returned by <see cref="RayBox"/> when the ray misses.</summary>
        public const float Miss = -1f;

        /// <summary>
        /// Where a ray first enters an upright box standing on an oriented
        /// rectangle: centre (<paramref name="cx"/>, <paramref name="cz"/>), unit
        /// depth axis (<paramref name="fx"/>, <paramref name="fz"/>), half the width
        /// across it and half the depth along it, from height <paramref name="y0"/>
        /// up to <paramref name="y1"/>. The right axis is (fz, -fx), as for
        /// <c>Core.Zoning.Rect2</c>. Returns the distance along the ray in units of
        /// its direction (0 when it starts inside), or <see cref="Miss"/>.
        /// </summary>
        public static float RayBox(float ox, float oy, float oz, float dx, float dy, float dz,
            float cx, float cz, float fx, float fz, float halfWidth, float halfDepth, float y0, float y1)
        {
            float rx = fz, rz = -fx;
            float px = ox - cx, pz = oz - cz;
            float originAcross = px * rx + pz * rz;
            float originAlong = px * fx + pz * fz;
            float dirAcross = dx * rx + dz * rz;
            float dirAlong = dx * fx + dz * fz;

            float tMin = 0f, tMax = float.MaxValue;
            if (!Slab(originAcross, dirAcross, -halfWidth, halfWidth, ref tMin, ref tMax)) return Miss;
            if (!Slab(originAlong, dirAlong, -halfDepth, halfDepth, ref tMin, ref tMax)) return Miss;
            if (!Slab(oy, dy, Math.Min(y0, y1), Math.Max(y0, y1), ref tMin, ref tMax)) return Miss;
            return tMin;
        }

        /// <summary>
        /// Where a ray first enters an upright prism standing on a building's
        /// real outline (<see cref="Core.Zoning.FootprintOutline"/>, courtyards
        /// open), from height <paramref name="y0"/> up to <paramref name="y1"/>:
        /// its walls, roof or floor. Same units and result as <see cref="RayBox"/>.
        /// </summary>
        public static float RayPrism(float ox, float oy, float oz, float dx, float dy, float dz,
            Core.Zoning.FootprintOutline outline, float y0, float y1)
        {
            if (outline == null) return Miss;
            float lo = Math.Min(y0, y1), hi = Math.Max(y0, y1);
            if (oy >= lo && oy <= hi && outline.Contains(ox, oz)) return 0f;

            float best = Miss;
            void Consider(float t)
            {
                if (t >= 0f && (best == Miss || t < best)) best = t;
            }

            // Roof and floor.
            if (Math.Abs(dy) > 1e-9f)
            {
                foreach (float y in new[] { lo, hi })
                {
                    float t = (y - oy) / dy;
                    if (t >= 0f && outline.Contains(ox + dx * t, oz + dz * t)) Consider(t);
                }
            }

            // Walls: where the ray crosses an edge in plan, within the height.
            for (int r = 0; r < outline.RingCount; r++)
            {
                float[] ring = outline.Ring(r);
                int n = ring.Length / 2;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    float ax = ring[2 * i], az = ring[2 * i + 1];
                    float ex = ring[2 * j] - ax, ez = ring[2 * j + 1] - az;
                    float denom = dx * ez - dz * ex;
                    if (Math.Abs(denom) < 1e-9f) continue;
                    float wx = ax - ox, wz = az - oz;
                    float t = (wx * ez - wz * ex) / denom;
                    float s = (wx * dz - wz * dx) / denom;
                    if (t < 0f || s < 0f || s > 1f) continue;
                    float y = oy + dy * t;
                    if (y >= lo && y <= hi) Consider(t);
                }
            }

            return best;
        }

        /// <summary>
        /// Whether a hit at <paramref name="distance"/> along the ray is in view:
        /// not behind the ground the ray meets at <paramref name="groundDistance"/>
        /// (with a little slack, so a building on a slope is not hidden by its own plot).
        /// </summary>
        public static bool InFrontOfGround(float distance, float groundDistance, float slack = 2f) =>
            distance >= 0f && distance <= groundDistance + slack;

        static bool Slab(float origin, float direction, float min, float max, ref float tMin, ref float tMax)
        {
            if (Math.Abs(direction) < 1e-9f)
            {
                return origin >= min && origin <= max;
            }

            float t1 = (min - origin) / direction;
            float t2 = (max - origin) / direction;
            if (t1 > t2)
            {
                (t1, t2) = (t2, t1);
            }

            if (t1 > tMin) tMin = t1;
            if (t2 < tMax) tMax = t2;
            return tMin <= tMax;
        }
    }
}
