using System;
using System.Globalization;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>
    /// The grid spacings (metres between height samples, <c>MapDefinition.CellSize</c>)
    /// a map of a real place can be built with, and what each costs.
    ///
    /// Copernicus GLO-30 has a sample about every 30 m, so 16 m still keeps all
    /// of it, while 32 m would throw some away; 4 m holds no more real detail
    /// than 8 m (heights between data samples are a smooth spline) but gives
    /// finer terraforming, road grading, zoning and water edges. Every halving
    /// of the spacing has four times the samples, so the finest spacings are
    /// limited to smaller maps. Unity-free.
    /// </summary>
    public static class GridSpacing
    {
        /// <summary>The spacing used when nothing else is chosen.</summary>
        public const float Default = 8f;

        /// <summary>The spacings offered for a real place, finest first.</summary>
        public static readonly float[] RealPlaceChoices = { 4f, 8f, 16f };

        /// <summary>
        /// Most height samples a map may have: a 200 km square at the default
        /// 8 m, the largest map the game supports.
        /// </summary>
        public const long MaxSamples = 640_000_000L;

        /// <summary>Rough size on disk of one height sample with its water, in bytes (Lisbon: 19 MB for 19 million samples).</summary>
        public const double BytesPerSample = 1.0;

        /// <summary>Whether a spacing is one offered for real places.</summary>
        public static bool IsRealPlaceChoice(float cellSize) => Array.IndexOf(RealPlaceChoices, cellSize) >= 0;

        /// <summary>Height samples of a width by length map at a spacing (as <c>MapDefinition</c> rounds it).</summary>
        public static long Samples(float width, float length, float cellSize)
        {
            if (cellSize <= 0f) throw new ArgumentOutOfRangeException(nameof(cellSize));
            long x = (long)Math.Round(Math.Max(width, cellSize * 2f) / cellSize) + 1;
            long z = (long)Math.Round(Math.Max(length, cellSize * 2f) / cellSize) + 1;
            return x * z;
        }

        /// <summary>Whether a map of this size may be built at this spacing.</summary>
        public static bool Fits(float width, float length, float cellSize) => Samples(width, length, cellSize) <= MaxSamples;

        /// <summary>
        /// The spacing to build with: the one asked for when it is a real-place
        /// choice and the map fits at it, else the nearest coarser choice that fits.
        /// </summary>
        public static float ForRealPlace(float wanted, float width, float length)
        {
            if (!IsRealPlaceChoice(wanted)) wanted = Default;
            foreach (float s in RealPlaceChoices)
            {
                if (s >= wanted && Fits(width, length, s)) return s;
            }

            return RealPlaceChoices[RealPlaceChoices.Length - 1];
        }

        /// <summary>Rough size on disk of the map's terrain and water, in megabytes.</summary>
        public static double EstimatedMegabytes(float width, float length, float cellSize) =>
            Samples(width, length, cellSize) * BytesPerSample / (1024.0 * 1024.0);

        /// <summary>
        /// The map folder name for a place at a spacing: the plain name at the
        /// default spacing, otherwise the name with the spacing ("Lisboa 4 m"),
        /// so maps of one place at different spacings do not replace or reuse each other.
        /// </summary>
        public static string FolderName(string name, float cellSize) =>
            cellSize == Default ? name : name + " " + cellSize.ToString("0.##", CultureInfo.InvariantCulture) + " m";
    }
}
