using System;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// The numbers of an even slope graded between two points (issue #699;
    /// <c>Terraformer.GradeSlope</c> moves the ground). Unity-free, tested in
    /// .NET (<c>SlopeRunTests</c>).
    /// </summary>
    public static class SlopeRun
    {
        /// <summary>The ends of a slope are at least this far apart on the map, metres.</summary>
        public const float MinLength = 1f;

        /// <summary>The longest slope one command grades, metres: the earthworks are worked out sample by sample.</summary>
        public const float MaxLength = 2000f;

        /// <summary>The narrowest and widest half-width of the strip, metres (the terraform brush's radius).</summary>
        public const float MinHalfWidth = 4f, MaxHalfWidth = 400f;

        /// <summary>Longest piece the line is cut into, metres, so grading walks the strip rather than the line's whole bounding box.</summary>
        public const float PieceLength = 32f;

        /// <summary>The pieces a line of <paramref name="length"/> metres is cut into: at least one.</summary>
        public static int Pieces(float length) => Math.Max(1, (int)Math.Ceiling(length / PieceLength));

        /// <summary>The height at <paramref name="t"/> (0 to 1) along an even slope.</summary>
        public static float Height(float from, float to, float t) => from + (to - from) * Math.Max(0f, Math.Min(1f, t));

        /// <summary>The grade in percent, signed: +5 climbs 5 m in every 100 m along the map. 0 for no run.</summary>
        public static double Percent(double rise, double run) => run > 0 ? rise / run * 100.0 : 0.0;
    }
}
