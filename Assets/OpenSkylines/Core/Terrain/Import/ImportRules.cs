using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>Longitudes in [-180, 180) (issue #531): panning round the globe must not give Lisbon 351 degrees.</summary>
    public static class Longitudes
    {
        /// <summary>The same meridian in [-180, 180).</summary>
        public static double Wrap(double longitude)
        {
            if (double.IsNaN(longitude) || double.IsInfinity(longitude)) return longitude;
            double w = (longitude + 180.0) % 360.0;
            if (w < 0.0) w += 360.0;
            return w - 180.0;
        }

        /// <summary>The shortest signed turn east from one longitude to another, in [-180, 180).</summary>
        public static double Difference(double from, double to) => Wrap(to - from);
    }

    /// <summary>The names of the Copernicus GLO-30 tiles (1 x 1 degree, named by their south-west corner).</summary>
    public static class CopernicusTileNames
    {
        /// <summary>The tile whose south-west corner is at this whole latitude and longitude (any longitude: it is wrapped).</summary>
        public static string Name(int latitude, int longitude)
        {
            int lon = (int)Math.Round(Longitudes.Wrap(longitude));
            string ns = latitude >= 0 ? $"N{latitude:00}" : $"S{-latitude:00}";
            string ew = lon >= 0 ? $"E{lon:000}" : $"W{-lon:000}";
            return $"Copernicus_DSM_COG_10_{ns}_00_{ew}_00_DEM";
        }

        /// <summary>
        /// The tiles covering a rectangle, west to east. The rectangle may run
        /// past 180 degrees (west 179.5, east 180.5 is the antimeridian, not the
        /// whole world); its longitudes are wrapped tile by tile.
        /// </summary>
        public static List<string> Covering(double west, double south, double east, double north)
        {
            var names = new List<string>();
            if (east < west) east += 360.0; // given already wrapped across the antimeridian
            int lat0 = Math.Max(-90, (int)Math.Floor(south)), lat1 = Math.Min(89, (int)Math.Floor(north));
            int lon0 = (int)Math.Floor(west), lon1 = Math.Min((int)Math.Floor(east), lon0 + 359);
            for (int lat = lat0; lat <= lat1; lat++)
            {
                for (int lon = lon0; lon <= lon1; lon++)
                {
                    names.Add(Name(lat, lon));
                }
            }

            return names;
        }
    }

    /// <summary>
    /// What the data servers answer that must not be cached as data (issue
    /// #527): an Overpass answer cut short or ending in a runtime error, a
    /// cadastre error page, a proxy's 403 or 404 taken for a missing tile, a
    /// page that is not a TIFF.
    /// </summary>
    public static class DownloadChecks
    {
        /// <summary>A tile S3 said does not exist is asked for again after this long (the sea does not move, but proxies and outages do).</summary>
        public const double MissingMarkerDays = 30.0;

        /// <summary>Why an Overpass XML answer is not complete, judged from its end; null when it is.</summary>
        public static string OverpassProblem(string tail)
        {
            if (string.IsNullOrEmpty(tail)) return "an empty answer";
            int remark = tail.IndexOf("<remark>", StringComparison.Ordinal);
            if (remark >= 0)
            {
                int end = tail.IndexOf("</remark>", remark, StringComparison.Ordinal);
                string text = end > remark ? tail.Substring(remark + 8, end - remark - 8).Trim() : tail.Substring(remark + 8).Trim();
                if (text.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return text.Length > 200 ? text.Substring(0, 200) : text;
                }
            }

            if (tail.IndexOf("</osm>", StringComparison.Ordinal) < 0) return "an answer cut short (no </osm>)";
            return null;
        }

        /// <summary><see cref="OverpassProblem(string)"/> of a file, reading only its last few kilobytes (the remarks come last).</summary>
        public static string OverpassFileProblem(string path) => OverpassProblem(ReadTail(path, 16 * 1024));

        /// <summary>The last bytes of a file as text.</summary>
        public static string ReadTail(string path, int bytes)
        {
            using FileStream stream = File.OpenRead(path);
            long start = Math.Max(0, stream.Length - bytes);
            stream.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[stream.Length - start];
            int read = 0;
            while (read < buffer.Length)
            {
                int n = stream.Read(buffer, read, buffer.Length - read);
                if (n <= 0) break;
                read += n;
            }

            return Encoding.UTF8.GetString(buffer, 0, read);
        }

        /// <summary>Whether these first bytes start a TIFF or BigTIFF file.</summary>
        public static bool IsTiff(byte[] head, int count)
        {
            if (head == null || count < 4) return false;
            bool little = head[0] == (byte)'I' && head[1] == (byte)'I' && (head[2] == 42 || head[2] == 43) && head[3] == 0;
            bool big = head[0] == (byte)'M' && head[1] == (byte)'M' && head[2] == 0 && (head[3] == 42 || head[3] == 43);
            return little || big;
        }

        public static bool IsTiffFile(string path)
        {
            if (!File.Exists(path)) return false;
            var head = new byte[4];
            using FileStream stream = File.OpenRead(path);
            int n = stream.Read(head, 0, 4);
            return IsTiff(head, n);
        }

        /// <summary>
        /// Whether a 403 or 404 is S3 itself saying the object does not exist
        /// (its XML error with code NoSuchKey, or AccessDenied, which a public
        /// bucket answers for a missing key), not a proxy or a captive portal.
        /// </summary>
        public static bool IsS3Missing(int status, string body)
        {
            if (status != 403 && status != 404 || string.IsNullOrEmpty(body)) return false;
            return body.IndexOf("<Code>NoSuchKey</Code>", StringComparison.Ordinal) >= 0 ||
                   body.IndexOf("<Code>AccessDenied</Code>", StringComparison.Ordinal) >= 0;
        }

        /// <summary>Whether a "this tile does not exist" marker written at that time should be checked again.</summary>
        public static bool MissingMarkerExpired(DateTime writtenUtc, DateTime nowUtc) =>
            (nowUtc - writtenUtc).TotalDays > MissingMarkerDays || writtenUtc > nowUtc.AddDays(1);

        /// <summary>Whether a GeoJSON answer is a feature collection (possibly empty), not an error page.</summary>
        public static bool IsFeatureCollection(string text)
        {
            try
            {
                return JsonLite.Arr(JsonLite.Parse(text), "features") != null;
            }
            catch (JsonLite.ParseException)
            {
                return false;
            }
            catch (InvalidCastException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Where a map is built (issue #530): in a staging folder beside the maps,
    /// moved into place only when every part is written, so a build that fails
    /// half-way never leaves a folder with a <c>map.json</c> that looks finished.
    /// </summary>
    public static class MapBuildFolder
    {
        /// <summary>The same as <c>MapStorage.MapFileName</c> (which is not Unity-free).</summary>
        public const string MapFileName = "map.json";

        /// <summary>The folder (beside the map folders, so never listed as a map) a build of this map writes to.</summary>
        public static string Staging(string outputFolder)
        {
            string full = Path.GetFullPath(outputFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string parent = Path.GetDirectoryName(full) ?? full;
            string leaf = Path.GetFileName(full);
            // A map called ".building" must not be staged inside itself.
            string stagingRoot = string.Equals(leaf, ".building", StringComparison.OrdinalIgnoreCase) ? ".building~" : ".building";
            return Path.Combine(parent, stagingRoot, leaf);
        }

        /// <summary>A clean, empty staging folder for a new build.</summary>
        public static string Begin(string outputFolder)
        {
            string staging = Staging(outputFolder);
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(staging);
            return staging;
        }

        /// <summary>
        /// Moves a finished build into place. A new map folder is moved whole;
        /// into an existing one (a rebuild, or a folder with the player's own
        /// files such as GTFS feeds) the built files replace their old copies
        /// one by one and the map file goes last, so the map counts as built
        /// only once everything else is there.
        /// </summary>
        public static void Commit(string stagingFolder, string outputFolder, string mapFileName = MapFileName)
        {
            if (!Directory.Exists(outputFolder))
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(outputFolder));
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                Directory.Move(stagingFolder, outputFolder);
                return;
            }

            // An old map file goes first: until the new one lands the folder is not a built map.
            string mapFile = Path.Combine(outputFolder, mapFileName);
            if (File.Exists(mapFile)) File.Delete(mapFile);
            MoveContents(stagingFolder, outputFolder, mapFileName);
            string builtMap = Path.Combine(stagingFolder, mapFileName);
            if (File.Exists(builtMap)) File.Move(builtMap, mapFile);
            Directory.Delete(stagingFolder, recursive: true);
        }

        /// <summary>Removes what a failed or cancelled build left behind.</summary>
        public static void Abandon(string stagingFolder)
        {
            try
            {
                if (Directory.Exists(stagingFolder)) Directory.Delete(stagingFolder, recursive: true);
            }
            catch (IOException)
            {
                // Still open somewhere; the next build of the map clears it.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        static void MoveContents(string from, string to, string skip)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from))
            {
                string name = Path.GetFileName(file);
                if (skip != null && string.Equals(name, skip, StringComparison.OrdinalIgnoreCase)) continue;
                string target = Path.Combine(to, name);
                if (File.Exists(target)) File.Delete(target);
                File.Move(file, target);
            }

            foreach (string folder in Directory.GetDirectories(from))
            {
                string target = Path.Combine(to, Path.GetFileName(folder));
                if (!Directory.Exists(target))
                {
                    Directory.Move(folder, target);
                }
                else
                {
                    MoveContents(folder, target, null);
                }
            }
        }
    }

    /// <summary>
    /// Which elevation samples are the sea (issue #528). Elevation data gives
    /// the open sea as a flat 0 m, or no data at all; land can be lower than
    /// that (polders, the Dead Sea shore, Death Valley) and must stay land. So
    /// the sea is what has no data, and the flat 0 m ground connected to it or
    /// to the map's edge: a flood fill through near-zero samples, on a coarse grid.
    /// </summary>
    public static class SeaRule
    {
        /// <summary>
        /// Which cells of a grid of raw samples (metres; NaN where there is
        /// no data) are the sea: those without data, and the samples within
        /// <paramref name="flatWithin"/> of 0 m that are joined, through other
        /// such samples, to a cell without data or to the edge of the grid.
        /// </summary>
        public static bool[] Flood(float[] ground, int width, int height, float flatWithin)
        {
            var sea = new bool[width * height];
            var queue = new Queue<int>();
            bool Water(float h) => float.IsNaN(h) || Math.Abs(h) <= flatWithin;
            for (int j = 0; j < height; j++)
            {
                for (int i = 0; i < width; i++)
                {
                    int k = j * width + i;
                    float h = ground[k];
                    bool edge = i == 0 || j == 0 || i == width - 1 || j == height - 1;
                    if (float.IsNaN(h) || (edge && Water(h)))
                    {
                        sea[k] = true;
                        queue.Enqueue(k);
                    }
                }
            }

            while (queue.Count > 0)
            {
                int k = queue.Dequeue();
                int i = k % width, j = k / width;
                for (int d = 0; d < 4; d++)
                {
                    int ni = i + (d == 0 ? 1 : d == 1 ? -1 : 0), nj = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (ni < 0 || nj < 0 || ni >= width || nj >= height) continue;
                    int n = nj * width + ni;
                    if (sea[n] || !Water(ground[n])) continue;
                    sea[n] = true;
                    queue.Enqueue(n);
                }
            }

            return sea;
        }

        /// <summary>
        /// Whether a point at grid coordinates (gx, gy) touches the sea: any of
        /// the four cells around it. A sample at or below 0 m beside such a
        /// cell is sea; one further away is low land.
        /// </summary>
        public static bool Reaches(bool[] sea, int width, int height, double gx, double gy)
        {
            int i0 = (int)Math.Floor(gx), j0 = (int)Math.Floor(gy);
            for (int j = j0; j <= j0 + 1; j++)
                for (int i = i0; i <= i0 + 1; i++)
                    if (i >= 0 && j >= 0 && i < width && j < height && sea[j * width + i]) return true;
            return false;
        }
    }
}
