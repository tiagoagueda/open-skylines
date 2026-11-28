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
    /// second map of the same area needs no network. Blocks until done; may
    /// run on a worker thread (the main menu does, behind a loading screen)
    /// as long as the builder is made on the main thread, which reads the
    /// shipped tide table (issue #529). Answers that are errors, not data,
    /// are never cached (issue #527), and the map is written to a staging
    /// folder and moved into place only when complete (issue #530).
    /// </summary>
    public sealed class RealMapBuilder
    {
        const string UserAgent = "OpenSkylines-map-builder/0.1";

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

        /// <summary>The tide table the build reads, taken on the thread that made the builder (Resources.Load is main-thread only).</summary>
        public readonly TideTable Tides;

        /// <summary>Make it on the main thread: it reads the shipped tide table (<see cref="TideTable.Shipped"/>).</summary>
        public RealMapBuilder(string cacheFolder) : this(cacheFolder, MapImporter.ShippedTides())
        {
        }

        public RealMapBuilder(string cacheFolder, TideTable tides)
        {
            CacheFolder = cacheFolder;
            Tides = tides;
        }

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
        public static List<string> CopernicusTiles(double4 bounds) =>
            // Longitudes wrapped tile by tile (issue #531): 351 degrees is W009, and a map across 180 degrees takes E179 and W180.
            CopernicusTileNames.Covering(bounds.x, bounds.y, bounds.z, bounds.w);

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

            // A longitude from a picker panned round the globe (issue #531).
            longitude = Longitudes.Wrap(longitude);
            MapDefinition definition = MapDefinition.Create(width, length, cellSize);
            definition.CentreLatitude = latitude;
            definition.CentreLongitude = longitude;
            double4 bounds = GeographicBounds(definition);

            string demFolder = Path.Combine(CacheFolder, "copernicus");
            Directory.CreateDirectory(demFolder);
            var files = new List<string>();
            foreach (string tile in CopernicusTiles(bounds))
            {
                cancel.ThrowIfCancellationRequested();
                string path = Path.Combine(demFolder, tile + ".tif");
                string missing = path + ".missing";
                if (File.Exists(path) && !DownloadChecks.IsTiffFile(path))
                {
                    // An error page cached as a tile by an older build (issue #527).
                    File.Delete(path);
                }

                if (File.Exists(missing) && DownloadChecks.MissingMarkerExpired(File.GetLastWriteTimeUtc(missing), DateTime.UtcNow))
                {
                    File.Delete(missing);
                }

                if (!File.Exists(path) && !File.Exists(missing))
                {
                    Status?.Invoke($"Downloading elevation {tile}");
                    if (!Download(string.Format(CopernicusUrl, tile), null, path, cancel,
                            isMissing: DownloadChecks.IsS3Missing,
                            check: p => DownloadChecks.IsTiffFile(p) ? null : "not a GeoTIFF"))
                    {
                        // S3 itself says the tile does not exist: open sea. Remember that, for a while.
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
                if (!HaveOverpass(osm))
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
                if (!HaveOverpass(landUse))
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
                if (!HaveOverpass(path))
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

            cancel.ThrowIfCancellationRequested();
            Status?.Invoke($"Building {name}");
            // Into a staging folder (issue #530): map.json in the map folder means "built",
            // so it appears there only once buildings, streets and plots are written too.
            string staging = MapBuildFolder.Begin(outputFolder);
            try
            {
                MapImporter.Import(files, staging, name, latitude, longitude, width, length, cellSize, progress, osm, landUse, tideRange, boundary, geology,
                    Tides, cancel);
                if (includeBuildings)
                {
                    ImportBuildings(bounds, definition, latitude, longitude, staging, cancel);
                }

                if (includeStreets)
                {
                    ImportStreets(bounds, staging, cancel);
                    ImportTransitRoutes(bounds, staging, cancel);
                }

                if (includePlots)
                {
                    ImportPlots(bounds, definition, latitude, longitude, staging, cancel);
                }

                cancel.ThrowIfCancellationRequested();
                MapBuildFolder.Commit(staging, outputFolder);
            }
            catch
            {
                MapBuildFolder.Abandon(staging);
                throw;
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
                        cancel.ThrowIfCancellationRequested();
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
                cancel.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, OsmBuildings.TileFileName(tiles[i]));
                if (!HaveOverpass(path))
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
                cancel.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, Roads.Osm.OsmStreetNetwork.TileFileName(west, south));
                if (!HaveOverpass(path))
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
                if (!HaveOverpass(rails))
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
            if (!HaveOverpass(path))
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
                cancel.ThrowIfCancellationRequested();
                string path = Path.Combine(osmFolder, RealPlots.TileFileName(tiles[i]));
                if (!HaveOverpass(path))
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
                        cancel.ThrowIfCancellationRequested();
                        string path = Path.Combine(folder, RealPlots.CadastreFileName(source, squares[i], page));
                        if (!File.Exists(path))
                        {
                            Status?.Invoke($"Downloading cadastral plots ({source.Name}, {i + 1} of {squares.Count})");
                            try
                            {
                                (double west, double south, double east, double north) = squares[i];
                                // An error page answered with 200 is refused, not cached (issue #527).
                                if (!Download(source.Url(west, south, east, north, page), null, path, cancel, 120,
                                        check: p => DownloadChecks.IsFeatureCollection(File.ReadAllText(p)) ? null : "not a feature collection")) break;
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
                        string text = File.ReadAllText(path);
                        int count = RealPlots.FeatureCount(text);
                        if (count == 0 && !DownloadChecks.IsFeatureCollection(text))
                        {
                            // An error page an older build kept: do not keep it, try again next time (as geology does).
                            File.Delete(path);
                            break;
                        }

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
        /// (Windows 10 and later, macOS and Linux ship it), else HttpClient
        /// (both work on any thread; issue #529). Returns false for a 403 or
        /// 404 that <paramref name="isMissing"/> takes for "there is no such
        /// file" (by default any 403 or 404); any other 403 or 404, another
        /// failure, or an answer <paramref name="check"/> finds fault with
        /// (it gets the downloaded file and returns why it is wrong, or null)
        /// throws an IOException and leaves nothing behind (issue #527).
        /// Cancelling stops the transfer at once (issue #526).
        /// </summary>
        static bool Download(string url, string postData, string path, CancellationToken cancel, int timeoutSeconds = 300,
            Func<int, string, bool> isMissing = null, Func<string, string> check = null)
        {
            cancel.ThrowIfCancellationRequested();
            // Prefer the system's curl: some servers (overpass-api.de among them)
            // only speak TLS 1.3, which Unity's own TLS stack does not.
            bool? viaCurl = TryCurl(url, postData, path, cancel, timeoutSeconds, isMissing, check);
            if (viaCurl.HasValue)
            {
                return viaCurl.Value;
            }

            return DownloadWithHttpClient(url, postData, path, cancel, timeoutSeconds, isMissing, check);
        }

        static volatile bool s_NoCurl;

        /// <summary>Null when curl is not installed; otherwise as <see cref="Download"/>.</summary>
        static bool? TryCurl(string url, string postData, string path, CancellationToken cancel, int timeoutSeconds,
            Func<int, string, bool> isMissing, Func<string, string> check)
        {
            if (s_NoCurl)
            {
                return null;
            }

            string partial = path + ".part";
            string query = null;
            var arguments = new System.Text.StringBuilder();
            arguments.Append($"-sS -L --max-time {timeoutSeconds} -A \"{UserAgent}\" -w \"%{{http_code}}\" -o \"{partial}\" ");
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
                System.Diagnostics.Process started;
                try
                {
                    started = System.Diagnostics.Process.Start(start);
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    s_NoCurl = true; // not installed
                    return null;
                }

                using System.Diagnostics.Process process = started;
                // Read both streams in the background, so the wait below can watch the token (issue #526).
                System.Threading.Tasks.Task<string> output = process.StandardOutput.ReadToEndAsync();
                System.Threading.Tasks.Task<string> error = process.StandardError.ReadToEndAsync();
                while (!process.WaitForExit(100))
                {
                    if (cancel.IsCancellationRequested)
                    {
                        try
                        {
                            process.Kill();
                            process.WaitForExit(2000);
                        }
                        catch (InvalidOperationException)
                        {
                            // It had just finished.
                        }
                        catch (System.ComponentModel.Win32Exception)
                        {
                        }

                        DeleteQuietly(partial);
                        cancel.ThrowIfCancellationRequested();
                    }
                }

                process.WaitForExit(); // let the stream reads finish
                int.TryParse(output.Result.Trim(), out int status);
                return Finish(url, status, process.ExitCode == 0, error.Result.Trim(), partial, path, isMissing, check);
            }
            finally
            {
                if (query != null) DeleteQuietly(query);
            }
        }

        static readonly System.Net.Http.HttpClient s_Http = new System.Net.Http.HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>The fallback without curl: HttpClient, which unlike UnityWebRequest works off the main thread (issue #529).</summary>
        static bool DownloadWithHttpClient(string url, string postData, string path, CancellationToken cancel, int timeoutSeconds,
            Func<int, string, bool> isMissing, Func<string, string> check)
        {
            string partial = path + ".part";
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            using var request = new System.Net.Http.HttpRequestMessage(postData == null ? System.Net.Http.HttpMethod.Get : System.Net.Http.HttpMethod.Post, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            if (postData != null)
            {
                request.Content = new System.Net.Http.StringContent("data=" + Uri.EscapeDataString(postData), System.Text.Encoding.UTF8,
                    "application/x-www-form-urlencoded");
            }

            int status;
            try
            {
                using System.Net.Http.HttpResponseMessage response = s_Http
                    .SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, limit.Token).GetAwaiter().GetResult();
                status = (int)response.StatusCode;
                using Stream body = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
                using FileStream file = File.Create(partial);
                body.CopyToAsync(file, 81920, limit.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                DeleteQuietly(partial);
                throw new IOException($"{url}: no answer within {timeoutSeconds} s");
            }
            catch (System.Net.Http.HttpRequestException e)
            {
                DeleteQuietly(partial);
                throw new IOException($"{url}: {e.GetBaseException().Message}", e);
            }
            catch (OperationCanceledException)
            {
                DeleteQuietly(partial);
                throw;
            }

            return Finish(url, status, true, null, partial, path, isMissing, check);
        }

        /// <summary>Keeps a finished download, or explains why not: what both ways of downloading share.</summary>
        static bool Finish(string url, int status, bool transferred, string detail, string partial, string path,
            Func<int, string, bool> isMissing, Func<string, string> check)
        {
            if (status == 403 || status == 404)
            {
                string body = File.Exists(partial) ? DownloadChecks.ReadTail(partial, 4096) : string.Empty;
                DeleteQuietly(partial);
                if (isMissing == null || isMissing(status, body))
                {
                    return false;
                }

                // A proxy, a captive portal or a firewall, not the server: nothing is remembered as missing.
                throw new IOException($"{url}: HTTP {status}, not the server's own answer that there is no such file");
            }

            if (!transferred || status < 200 || status >= 300 || !File.Exists(partial))
            {
                DeleteQuietly(partial);
                throw new IOException($"{url}: HTTP {status} {detail}".TrimEnd());
            }

            string problem = check?.Invoke(partial);
            if (problem != null)
            {
                DeleteQuietly(partial);
                throw new IOException($"{url}: {problem}");
            }

            if (File.Exists(path)) File.Delete(path);
            File.Move(partial, path);
            return true;
        }

        static void DeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /// <summary>
        /// Whether a cached Overpass answer is there and whole. One an older
        /// build kept although it was cut short or ended in a runtime error
        /// (issue #527) is deleted, to be downloaded again.
        /// </summary>
        static bool HaveOverpass(string path)
        {
            if (!File.Exists(path)) return false;
            if (DownloadChecks.OverpassFileProblem(path) == null) return true;
            DeleteQuietly(path);
            return false;
        }

        void DownloadOverpass(string query, string path, CancellationToken cancel)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                string url = OverpassUrls[attempt % OverpassUrls.Length];
                try
                {
                    // A runtime error or a cut-short answer is refused here, so another server is tried.
                    if (!Download(url, query, path, cancel, check: DownloadChecks.OverpassFileProblem))
                    {
                        throw new IOException($"{url}: not found");
                    }

                    return;
                }
                catch (Exception e) when (!cancel.IsCancellationRequested)
                {
                    // Public Overpass servers are often busy or slow; wait and try the next one.
                    last = e;
                    Status?.Invoke($"OpenStreetMap server failed ({e.GetBaseException().Message}); retrying");
                    if (cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(5 * (attempt + 1))))
                    {
                        cancel.ThrowIfCancellationRequested();
                    }
                }
            }

            throw new IOException("Could not download from OpenStreetMap.", last);
        }
    }
}
