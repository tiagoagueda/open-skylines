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
