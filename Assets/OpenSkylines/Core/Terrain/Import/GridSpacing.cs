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

        /// <summary>The name a place gets when it has none fit for a folder.</summary>
        public const string FallbackPlaceName = "Real place";

        /// <summary>Longest folder name made from a place name, in characters.</summary>
        public const int MaxPlaceNameLength = 100;

        /// <summary>
        /// A place name (from a search, so untrusted) made safe as one folder
        /// name on every system: the characters Windows forbids and control
        /// characters become '_', leading and trailing spaces and trailing dots
        /// go (Windows drops them), a name of only dots or nothing becomes
        /// <see cref="FallbackPlaceName"/>, a reserved device name (CON, NUL,
        /// COM1, ...) gets a leading '_', and it is cut to
        /// <see cref="MaxPlaceNameLength"/> characters. The same on every
        /// system, unlike <c>Path.GetInvalidFileNameChars</c>.
        /// </summary>
        public static string SafeFolderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return FallbackPlaceName;
            }

            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c < 32 || c == 127 || c == '<' || c == '>' || c == ':' || c == '"' || c == '/' || c == '\\' ||
                    c == '|' || c == '?' || c == '*')
                {
                    chars[i] = '_';
                }
            }

            string safe = new string(chars);
            if (safe.Length > MaxPlaceNameLength)
            {
                safe = safe.Substring(0, MaxPlaceNameLength);
                // Do not cut a surrogate pair in two.
                if (char.IsHighSurrogate(safe[safe.Length - 1])) safe = safe.Substring(0, safe.Length - 1);
            }

            safe = safe.Trim().TrimEnd('.', ' ');
            if (safe.Length == 0)
            {
                return FallbackPlaceName;
            }

            return IsReservedDeviceName(safe) ? "_" + safe : safe;
        }

        static readonly string[] s_DeviceNames = { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" };

        /// <summary>Whether Windows treats a file name as a device (CON, NUL, COM1, LPT9, "con.txt", "nul .x" ...).</summary>
        public static bool IsReservedDeviceName(string name)
        {
            int dot = name.IndexOf('.');
            string stem = (dot >= 0 ? name.Substring(0, dot) : name).TrimEnd(' ').ToUpperInvariant();
            if (Array.IndexOf(s_DeviceNames, stem) >= 0)
            {
                return true;
            }

            // COM0-9 and LPT0-9, also with the superscript digits Windows accepts.
            return stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                   (char.IsDigit(stem[3]) || stem[3] == '¹' || stem[3] == '²' || stem[3] == '³');
        }

        /// <summary>Whether <paramref name="folderName"/>, put in <paramref name="root"/>, stays inside it as a direct child.</summary>
        public static bool StaysInside(string root, string folderName)
        {
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, folderName));
            string parent = System.IO.Path.GetDirectoryName(full.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
            string rootFull = System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            return parent != null && string.Equals(parent, rootFull, StringComparison.OrdinalIgnoreCase);
        }
    }
}
