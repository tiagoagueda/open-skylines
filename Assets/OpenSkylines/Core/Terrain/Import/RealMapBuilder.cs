using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>
    /// Makes a map of a real place in one step: works out which Copernicus
    /// GLO-30 tiles and which OpenStreetMap water, land use and municipal
    /// boundaries the rectangle needs, downloads what is not cached yet, and imports it.
    ///
    /// Downloads are cached (by default under the game's data folder), so a
    /// second map of the same area needs no network. Blocks until done and
    /// should be called from the main thread (the UnityWebRequest fallback needs
    /// it); the main menu will run it behind a loading screen.
    /// </summary>
    public sealed class RealMapBuilder
    {
        public const string CopernicusUrl = "https://copernicus-dem-30m.s3.amazonaws.com/{0}/{0}.tif";

        public static readonly string[] OverpassUrls =
        {
            "https://overpass-api.de/api/interpreter",
            "https://overpass.kumi.systems/api/interpreter",
            "https://overpass.private.coffee/api/interpreter",
        };

        public readonly string CacheFolder;

        /// <summary>Progress messages, for a log or a loading screen.</summary>
        public event Action<string> Status;

        public RealMapBuilder(string cacheFolder) => CacheFolder = cacheFolder;

        /// <summary>The longitude/latitude rectangle a map covers, with a small margin: (west, south, east, north).</summary>
        public static double4 GeographicBounds(in MapDefinition map, double marginDegrees = 0.01)
        {
            double west = double.MaxValue, south = double.MaxValue, east = double.MinValue, north = double.MinValue;
            for (int i = 0; i <= 4; i++)
            {
                for (int j = 0; j <= 4; j++)
                {
                    float2 p = map.Min + (map.Max - map.Min) * new float2(i / 4f, j / 4f);
                    double2 g = GeoElevationSource.ToGeographic(map, p);
                    west = Math.Min(west, g.x);
                    east = Math.Max(east, g.x);
                    south = Math.Min(south, g.y);
                    north = Math.Max(north, g.y);
                }
            }

            return new double4(west - marginDegrees, south - marginDegrees, east + marginDegrees, north + marginDegrees);
        }

        /// <summary>Names of the Copernicus GLO-30 tiles (1 x 1 degree, named by their south-west corner) covering a rectangle.</summary>
        public static List<string> CopernicusTiles(double4 bounds)
        {
            var names = new List<string>();
            for (int lat = (int)Math.Floor(bounds.y); lat <= (int)Math.Floor(bounds.w); lat++)
            {
                for (int lon = (int)Math.Floor(bounds.x); lon <= (int)Math.Floor(bounds.z); lon++)
                {
                    string ns = lat >= 0 ? $"N{lat:00}" : $"S{-lat:00}";
                    string ew = lon >= 0 ? $"E{lon:000}" : $"W{-lon:000}";
                    names.Add($"Copernicus_DSM_COG_10_{ns}_00_{ew}_00_DEM");
                }
            }

            return names;
        }

        /// <summary>The Overpass query for every kind of water the importer understands, inside a rectangle.</summary>
        public static string OverpassWaterQuery(double4 b)
        {
            string box = string.Format(CultureInfo.InvariantCulture, "({0:0.#####},{1:0.#####},{2:0.#####},{3:0.#####})", b.y, b.x, b.w, b.z);
            return "[timeout:300];(" +
                   $"way[\"natural\"=\"water\"]{box};relation[\"natural\"=\"water\"]{box};" +
                   $"way[\"waterway\"~\"^(river|riverbank|canal|stream|ditch|drain)$\"]{box};relation[\"waterway\"=\"riverbank\"]{box};" +
                   $"way[\"landuse\"~\"^(reservoir|basin)$\"]{box};way[\"natural\"=\"coastline\"]{box};" +
                   // Dams, weirs and dykes, and the hydro plants beside them (issue #400, OsmDams).
                   $"way[\"waterway\"~\"^(dam|weir)$\"]{box};way[\"man_made\"=\"dyke\"]{box};" +
                   $"nwr[\"power\"=\"plant\"][\"plant:source\"=\"hydro\"]{box};node[\"power\"=\"generator\"][\"generator:source\"=\"hydro\"]{box};" +
                   ");out geom;";
        }

        /// <summary>
        /// Downloads what is missing and imports the map into outputFolder.
        /// Elevation tiles that do not exist (open ocean) are skipped; the sea fills them.
        /// </summary>
        public string Build(string name, double latitude, double longitude, float width, float length,
            string outputFolder, float cellSize = GridSpacing.Default, bool includeWater = true, bool includeLandUse = true, Action<float> progress = null, float? tideRange = null,
            CancellationToken cancel = default, bool includeBoundary = true, bool includeBuildings = true, bool includeStreets = true, bool includePlots = true,
            bool includeGeology = true)
        {
            // Any positive spacing works downstream (map.json records it; layers scale with it),
            // but the sample count is bounded: see GridSpacing.
            if (!GridSpacing.Fits(width, length, cellSize))
            {
                throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                    "A {0:0.#} by {1:0.#} km map is too large for a {2} m grid; choose a coarser grid or a smaller area.",
                    width / 1000f, length / 1000f, cellSize), nameof(cellSize));
            }

            MapDefinition definition = MapDefinition.Create(width, length, cellSize);
            definition.CentreLatitude = latitude;
            definition.CentreLongitude = longitude;
            double4 bounds = GeographicBounds(definition);

            string demFolder = Path.Combine(CacheFolder, "copernicus");
            Directory.CreateDirectory(demFolder);
            var files = new List<string>();
            foreach (string tile in CopernicusTiles(bounds))
            {
                string path = Path.Combine(demFolder, tile + ".tif");
                string missing = path + ".missing";
                if (!File.Exists(path) && !File.Exists(missing))
                {
                    Status?.Invoke($"Downloading elevation {tile}");
                    if (!Download(string.Format(CopernicusUrl, tile), null, path, cancel))
                    {
                        // Tiles over open sea do not exist; remember that.
                        File.WriteAllText(missing, "");
                    }
                }

                if (File.Exists(path))
                {
                    files.Add(path);
                }
            }

            if (files.Count == 0)
            {
                throw new InvalidOperationException("There is no elevation data for this place (open sea?).");
            }

            string osm = null;
            if (includeWater)
            {
                string waterFolder = Path.Combine(CacheFolder, "osm");
                Directory.CreateDirectory(waterFolder);
                string key = string.Format(CultureInfo.InvariantCulture, "water3_{0:0.0000}_{1:0.0000}_{2:0.0000}_{3:0.0000}.osm",
                    bounds.x, bounds.y, bounds.z, bounds.w);
                osm = Path.Combine(waterFolder, key);
                if (!File.Exists(osm))
                {
                    Status?.Invoke("Downloading water from OpenStreetMap");
                    DownloadOverpass(OverpassWaterQuery(bounds), osm, cancel);
                }
            }

            string landUse = null;
            if (includeLandUse)
            {
                string folder = Path.Combine(CacheFolder, "osm");
                Directory.CreateDirectory(folder);
                landUse = Path.Combine(folder, string.Format(CultureInfo.InvariantCulture,
                    "landuse_{0:0.0000}_{1:0.0000}_{2:0.0000}_{3:0.0000}.osm", bounds.x, bounds.y, bounds.z, bounds.w));
                if (!File.Exists(landUse))
                {
                    Status?.Invoke("Downloading land use from OpenStreetMap");
                    DownloadOverpass(LandUseFeatures.OverpassQuery(bounds), landUse, cancel);
                }
            }

            string boundary = null;
            if (includeBoundary)
            {
                string folder = Path.Combine(CacheFolder, "osm");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, string.Format(CultureInfo.InvariantCulture,
                    "boundaries_{0:0.0000}_{1:0.0000}_{2:0.0000}_{3:0.0000}_{4:0.0000}_{5:0.0000}.osm", bounds.x, bounds.y, bounds.z, bounds.w, latitude, longitude));
                if (!File.Exists(path))
                {
                    Status?.Invoke("Downloading municipal boundaries from OpenStreetMap");
                    try
                    {
                        DownloadOverpass(Territory.AdminBoundaries.OverpassQuery(bounds.x, bounds.y, bounds.z, bounds.w, latitude, longitude), path, cancel);
                    }
                    catch (IOException e)
                    {
                        // Not worth failing the map over: without boundaries the whole map is governed.
                        Status?.Invoke($"No municipal boundaries ({e.GetBaseException().Message}); the whole map is governed");
                    }
                }

                if (File.Exists(path)) boundary = path;
            }

            SurveyedGeology geology = includeGeology ? DownloadGeology(bounds, definition, latitude, longitude, cancel) : null;

            Status?.Invoke($"Building {name}");
            MapImporter.Import(files, outputFolder, name, latitude, longitude, width, length, cellSize, progress, osm, landUse, tideRange, boundary, geology);
            if (includeBuildings)
            {
                ImportBuildings(bounds, definition, latitude, longitude, outputFolder, cancel);
            }

            if (includeStreets)
            {
                ImportStreets(bounds, outputFolder, cancel);
                ImportTransitRoutes(bounds, outputFolder, cancel);
            }

            if (includePlots)
            {
                ImportPlots(bounds, definition, latitude, longitude, outputFolder, cancel);
            }

            Status?.Invoke($"{name} is ready");
            return outputFolder;
        }

        /// <summary>
        /// Downloads the geological maps covering the place (issue #131,
        /// <see cref="LithologyMap.Sources"/>: EGDI's pan-European 1:1 million
        /// and national maps such as LNEG's 1:500 000 of Portugal) page by page
        /// in squares, each page cached on its own under <c>Cache/geology/</c>
        /// so a second map of the area needs no network, and reads them. A map
        /// that cannot be downloaded is skipped: the game invents the geology
        /// it would have given.
        /// </summary>
        SurveyedGeology DownloadGeology(double4 bounds, in MapDefinition definition, double latitude, double longitude, CancellationToken cancel)
        {
            string folder = Path.Combine(CacheFolder, "geology");
            Directory.CreateDirectory(folder);
            var pages = new List<(LithologySource, string)>();
            foreach (LithologySource source in LithologyMap.SourcesFor(bounds.x, bounds.y, bounds.z, bounds.w))
            {
                var squares = RealPlots.Tiles(bounds.x, bounds.y, bounds.z, bounds.w, source.TileDegrees);
                bool failed = false;
                for (int i = 0; i < squares.Count && !failed; i++)
                {
                    (double west, double south, double east, double north) = squares[i];
                    if (!source.Overlaps(west, south, east, north)) continue;
                    for (int page = 0; page < source.MaxPages; page++)
                    {
                        string path = Path.Combine(folder, LithologyMap.FileName(source, squares[i], page));
                        if (!File.Exists(path))
                        {
                            Status?.Invoke($"Downloading the geological map ({source.Name}, {i + 1} of {squares.Count})");
                            try
                            {
                                if (!Download(source.Url(west, south, east, north, page), null, path, cancel, 180)) break;
                            }
                            catch (IOException e)
                            {
                                // The service is down or has moved: the other maps and invented geology will do.
                                Status?.Invoke($"No geological map from {source.Name} ({e.GetBaseException().Message})");
                                failed = true;
                                break;
                            }
                        }

                        if (!File.Exists(path)) break;
                        string text = File.ReadAllText(path);
                        int count = LithologyMap.FeatureCount(text);
                        if (count == 0 && !text.Contains("\"features\""))
                        {
                            // An error page, not an empty answer: do not keep it, try again next time.
                            File.Delete(path);
                            break;
                        }

                        pages.Add((source, text));
                        if (count < source.PageSize) break;
                    }
                }
            }

            return LithologyMap.Read(pages, latitude, longitude, definition.Min.x, definition.Min.y, definition.Max.x, definition.Max.y);
        }

        /// <summary>
        /// Downloads the place's building footprints from OpenStreetMap in
        /// squares of <see cref="OsmBuildings.TileDegrees"/> (a whole city in
        /// one query is too much for Overpass), each cached on its own, and
        /// stores those on the map in its folder (<see cref="OsmBuildings.FileName"/>).
        /// A square that cannot be downloaded is skipped: the map is still
        /// worth having with fewer buildings.
        /// </summary>
        void ImportBuildings(double4 bounds, in MapDefinition definition, double latitude, double longitude, string outputFolder, CancellationToken cancel)
        {
            string folder = Path.Combine(CacheFolder, "osm");
            Directory.CreateDirectory(folder);
            var files = new List<string>();
            var tiles = OsmBuildings.Tiles(bounds.x, bounds.y, bounds.z, bounds.w);
            for (int i = 0; i < tiles.Count; i++)
            {
                string path = Path.Combine(folder, OsmBuildings.TileFileName(tiles[i]));
                if (!File.Exists(path))
                {
                    Status?.Invoke($"Downloading buildings from OpenStreetMap ({i + 1} of {tiles.Count})");
                    try
                    {
                        (double west, double south, double east, double north) = tiles[i];
                        DownloadOverpass(OsmBuildings.OverpassQuery(west, south, east, north), path, cancel);
                    }
                    catch (IOException e)
                    {
                        Status?.Invoke($"Some buildings are missing ({e.GetBaseException().Message})");
                    }
                }

                if (File.Exists(path)) files.Add(path);
            }

            Status?.Invoke("Placing buildings");
            int count = OsmBuildings.Convert(files, outputFolder, latitude, longitude, definition.Min.x, definition.Min.y, definition.Max.x, definition.Max.y);
            Status?.Invoke($"{count} buildings");
        }

        /// <summary>
        /// Downloads the place's streets from OpenStreetMap in squares of
        /// <see cref="Roads.Osm.OsmStreetNetwork.TileDegrees"/>, each cached on
        /// its own, and stores them on the map in its folder
        /// (<see cref="Roads.Osm.OsmStreetNetwork.FileName"/>), which a new game
        /// that imports the existing city builds (<c>ImportStreetsCommand</c>),
        /// with the railways of the same squares (issue #206) in the same file.
        /// A square that cannot be downloaded is skipped.
        /// </summary>
        void ImportStreets(double4 bounds, string outputFolder, CancellationToken cancel)
        {
            string folder = Path.Combine(CacheFolder, "osm");
            Directory.CreateDirectory(folder);
            var files = new List<string>();
            var tiles = Roads.Osm.OsmStreetNetwork.Tiles(bounds.x, bounds.y, bounds.z, bounds.w);
            for (int i = 0; i < tiles.Count; i++)
            {
                (double west, double south, double east, double north) = tiles[i];
                string path = Path.Combine(folder, Roads.Osm.OsmStreetNetwork.TileFileName(west, south));
                if (!File.Exists(path))
                {
                    Status?.Invoke($"Downloading streets from OpenStreetMap ({i + 1} of {tiles.Count})");
                    try
                    {
                        DownloadOverpass(Roads.Osm.OsmStreetNetwork.OverpassQuery(west, south, east, north), path, cancel);
                    }
                    catch (IOException e)
                    {
                        Status?.Invoke($"Some streets are missing ({e.GetBaseException().Message})");
                    }
                }

                if (File.Exists(path)) files.Add(path);

                // Its railways (issue #206), cached apart so street caches made before them stay good.
                string rails = Path.Combine(folder, Roads.Osm.OsmStreetNetwork.RailTileFileName(west, south));
                if (!File.Exists(rails))
                {
                    Status?.Invoke($"Downloading railways from OpenStreetMap ({i + 1} of {tiles.Count})");
                    try
                    {
                        DownloadOverpass(Roads.Osm.OsmStreetNetwork.RailOverpassQuery(west, south, east, north), rails, cancel);
                    }
                    catch (IOException e)
                    {
                        Status?.Invoke($"Some railways are missing ({e.GetBaseException().Message})");
                    }
                }

                if (File.Exists(rails)) files.Add(rails);
            }

            int ways = Roads.Osm.OsmStreetNetwork.Merge(files, Path.Combine(outputFolder, Roads.Osm.OsmStreetNetwork.FileName));
            Status?.Invoke($"{ways} streets");
        }

        /// <summary>
        /// Downloads the public transport routes that run through the place
        /// from OpenStreetMap (issue #186, <see cref="Transit.OsmTransitRoutes.OverpassQuery"/>),
        /// cached under <c>Cache/osm/</c>, and stores them on the map in its
        /// folder (<see cref="Transit.OsmTransitRoutes.FileName"/>), whose lines
        /// a new game that imports the existing city opens. Skipped when they
        /// cannot be downloaded: GTFS feeds in the map's <c>gtfs</c> folder still serve.
        /// </summary>
        void ImportTransitRoutes(double4 bounds, string outputFolder, CancellationToken cancel)
        {
            string folder = Path.Combine(CacheFolder, "osm");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, Transit.OsmTransitRoutes.CacheFileName(bounds.x, bounds.y, bounds.z, bounds.w));
            if (!File.Exists(path))
            {
                Status?.Invoke("Downloading public transport routes from OpenStreetMap");
                try
                {
                    DownloadOverpass(Transit.OsmTransitRoutes.OverpassQuery(bounds.x, bounds.y, bounds.z, bounds.w), path, cancel);
                }
                catch (IOException e)
                {
                    Status?.Invoke($"No public transport routes ({e.GetBaseException().Message})");
                }
            }

            if (File.Exists(path)) File.Copy(path, Path.Combine(outputFolder, Transit.OsmTransitRoutes.FileName), true);
        }

        /// <summary>
        /// Downloads the place's land parcels (issue #261): OpenStreetMap's in
        /// the same squares as buildings (<c>Cache/osm/plots1_*.osm</c>) and,
        /// where a known cadastre covers the place (<see cref="RealPlots.Cadastres"/>),
        /// its parcels page by page in smaller squares (<c>Cache/cadastre/</c>),
        /// each page cached on its own so a second map of the area needs no
        /// network. Stores those on the map in its folder (<see cref="RealPlots.FileName"/>)
        /// with the attributions the sources' licences ask for. What cannot be
        /// downloaded is skipped: generated plots cover the rest.
        /// </summary>
        void ImportPlots(double4 bounds, in MapDefinition definition, double latitude, double longitude, string outputFolder, CancellationToken cancel)
        {
            var files = new List<string>();
            string osmFolder = Path.Combine(CacheFolder, "osm");
            Directory.CreateDirectory(osmFolder);
            var tiles = RealPlots.Tiles(bounds.x, bounds.y, bounds.z, bounds.w, RealPlots.TileDegrees);
            for (int i = 0; i < tiles.Count; i++)
            {
                string path = Path.Combine(osmFolder, RealPlots.TileFileName(tiles[i]));
                if (!File.Exists(path))
                {
                    Status?.Invoke($"Downloading plots from OpenStreetMap ({i + 1} of {tiles.Count})");
                    try
                    {
                        (double west, double south, double east, double north) = tiles[i];
                        DownloadOverpass(RealPlots.OverpassQuery(west, south, east, north), path, cancel);
                    }
                    catch (IOException e)
                    {
                        Status?.Invoke($"Some plots are missing ({e.GetBaseException().Message})");
                    }
                }

                if (File.Exists(path)) files.Add(path);
            }

            var attributions = new List<string>();
            foreach (CadastreSource source in RealPlots.CadastresFor(latitude, longitude))
            {
                string folder = Path.Combine(CacheFolder, "cadastre");
                Directory.CreateDirectory(folder);
                var squares = RealPlots.Tiles(bounds.x, bounds.y, bounds.z, bounds.w, source.TileDegrees);
                bool any = false, failed = false;
                for (int i = 0; i < squares.Count && !failed; i++)
                {
                    for (int page = 0; page < source.MaxPages; page++)
                    {
                        string path = Path.Combine(folder, RealPlots.CadastreFileName(source, squares[i], page));
                        if (!File.Exists(path))
                        {
                            Status?.Invoke($"Downloading cadastral plots ({source.Name}, {i + 1} of {squares.Count})");
                            try
                            {
                                (double west, double south, double east, double north) = squares[i];
                                if (!Download(source.Url(west, south, east, north, page), null, path, cancel, 120)) break;
                            }
                            catch (IOException e)
                            {
                                // The service is down or has moved: OSM plots and generated ones will do.
                                Status?.Invoke($"No cadastral plots ({e.GetBaseException().Message})");
                                failed = true;
                                break;
                            }
                        }

                        if (!File.Exists(path)) break;
                        int count = RealPlots.FeatureCount(File.ReadAllText(path));
                        if (count > 0)
                        {
                            files.Add(path);
                            any = true;
                        }

                        if (count < source.PageSize) break;
                    }
                }

                if (any) attributions.Add(source.Attribution);
            }

            Status?.Invoke("Laying plots");
            int plots = RealPlots.Convert(files, outputFolder, latitude, longitude, definition.Min.x, definition.Min.y, definition.Max.x, definition.Max.y, attributions);
            Status?.Invoke($"{plots} plots");
        }

        /// <summary>
        /// Fetches a URL into a file, with the system's curl when there is one
        /// (Windows 10 and later, macOS and Linux ship it), else UnityWebRequest.
        /// Returns false for 403/404, which is how S3 says a tile does not exist.
        /// </summary>
        static bool Download(string url, string postData, string path, CancellationToken cancel, int timeoutSeconds = 300)
        {
            // Prefer the system's curl: some servers (overpass-api.de among them)
            // only speak TLS 1.3, which Unity's own TLS stack does not.
            bool? viaCurl = TryCurl(url, postData, path, cancel, timeoutSeconds);
            if (viaCurl.HasValue)
            {
                return viaCurl.Value;
            }

            return DownloadWithUnity(url, postData, path, cancel, timeoutSeconds);
        }

        static bool s_NoCurl;

        /// <summary>Null when curl is not installed; otherwise false for 403/404, true when downloaded.</summary>
        static bool? TryCurl(string url, string postData, string path, CancellationToken cancel, int timeoutSeconds)
        {
            if (s_NoCurl)
            {
                return null;
            }

            string partial = path + ".part";
            string query = null;
            var arguments = new System.Text.StringBuilder();
            arguments.Append($"-sS -L --max-time {timeoutSeconds} -A \"OpenSkylines-map-builder/0.1\" -w \"%{{http_code}}\" -o \"{partial}\" ");
            if (postData != null)
            {
                query = Path.GetTempFileName();
                File.WriteAllText(query, postData);
                arguments.Append($"--data-urlencode \"data@{query}\" ");
            }

            arguments.Append($"\"{url}\"");
            var start = new System.Diagnostics.ProcessStartInfo("curl", arguments.ToString())
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            try
            {
                using System.Diagnostics.Process process = System.Diagnostics.Process.Start(start);
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                while (!process.WaitForExit(100))
                {
                    if (cancel.IsCancellationRequested)
                    {
                        process.Kill();
                        cancel.ThrowIfCancellationRequested();
                    }
                }

                int.TryParse(output.Trim(), out int status);
                if (status == 403 || status == 404)
                {
                    if (File.Exists(partial)) File.Delete(partial);
                    return false;
                }

                if (process.ExitCode != 0 || status < 200 || status >= 300)
                {
                    if (File.Exists(partial)) File.Delete(partial);
                    throw new IOException($"{url}: HTTP {status} {error.Trim()}");
                }

                if (File.Exists(path)) File.Delete(path);
                File.Move(partial, path);
                return true;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                s_NoCurl = true; // not installed
                return null;
            }
            finally
            {
                if (query != null) File.Delete(query);
            }
        }

        static bool DownloadWithUnity(string url, string postData, string path, CancellationToken cancel, int timeoutSeconds)
        {
            using UnityEngine.Networking.UnityWebRequest request = postData == null
                ? UnityEngine.Networking.UnityWebRequest.Get(url)
                : UnityEngine.Networking.UnityWebRequest.Post(url, new Dictionary<string, string> { { "data", postData } });
            string partial = path + ".part";
            request.downloadHandler = new UnityEngine.Networking.DownloadHandlerFile(partial) { removeFileOnAbort = true };
            request.timeout = timeoutSeconds;
            request.SetRequestHeader("User-Agent", "OpenSkylines-map-builder/0.1");
            UnityEngine.Networking.UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                if (cancel.IsCancellationRequested)
                {
                    request.Abort();
                    cancel.ThrowIfCancellationRequested();
                }

                Thread.Sleep(50);
            }

            if (request.responseCode == 403 || request.responseCode == 404)
            {
                File.Delete(partial);
                return false;
            }

            if (request.result != UnityEngine.Networking.UnityWebRequest.Result.Success)
            {
                File.Delete(partial);
                throw new IOException($"{url}: {request.error}");
            }

            if (File.Exists(path)) File.Delete(path);
            File.Move(partial, path);
            return true;
        }

        void DownloadOverpass(string query, string path, CancellationToken cancel)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                string url = OverpassUrls[attempt % OverpassUrls.Length];
                try
                {
                    Download(url, query, path, cancel);
                    return;
                }
                catch (Exception e) when (!cancel.IsCancellationRequested)
                {
                    // Public Overpass servers are often busy or slow; wait and try the next one.
                    last = e;
                    Status?.Invoke($"OpenStreetMap server failed ({e.GetBaseException().Message}); retrying");
                    Thread.Sleep(TimeSpan.FromSeconds(5 * (attempt + 1)));
                }
            }

            throw new IOException("Could not download from OpenStreetMap.", last);
        }
    }
}
