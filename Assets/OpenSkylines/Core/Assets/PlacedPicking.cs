using System;

namespace OpenSkylines.Core.Assets
{
    /// <summary>Which hand-placed asset a map point picks (the props tool's move, issue #618), Unity-free so it can be tested.</summary>
    public static class PlacedPicking
    {
        /// <summary>How near its middle a small prop (a bollard, a sign post) is still picked, metres.</summary>
        public const float Reach = 1.5f;

        /// <summary>
        /// How well the point (<paramref name="px"/>, <paramref name="pz"/>)
        /// picks an asset standing at (<paramref name="x"/>, <paramref name="z"/>)
        /// turned <paramref name="yawDegrees"/> clockwise from north (+Z),
        /// <paramref name="width"/> across and <paramref name="depth"/> deep:
        /// the area of its footprint, or of the reach, whichever is larger,
        /// when the point is on either, so of several the smallest wins (a
        /// bench on a paved square, not the square). Negative when the point
        /// misses it.
        /// </summary>
        public static float Score(float px, float pz, float x, float z, float yawDegrees, float width, float depth)
        {
            float dx = px - x, dz = pz - z;
            double yaw = yawDegrees * Math.PI / 180.0;
            float sin = (float)Math.Sin(yaw), cos = (float)Math.Cos(yaw);
            float along = dx * sin + dz * cos;
            float across = dx * cos - dz * sin;
            bool onFootprint = Math.Abs(across) <= width * 0.5f && Math.Abs(along) <= depth * 0.5f;
            if (!onFootprint && dx * dx + dz * dz > Reach * Reach) return -1f;
            return Math.Max(width * depth, 4f * Reach * Reach);
        }
    }
}
