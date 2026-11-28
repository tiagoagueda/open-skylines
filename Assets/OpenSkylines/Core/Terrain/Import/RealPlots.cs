using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>Where a real plot's outline comes from.</summary>
    public enum RealPlotSource : byte
    {
        OpenStreetMap = 0,
        Cadastre = 1,
    }

    /// <summary>
    /// A real land parcel on an imported map: its outline and an oriented
    /// rectangle of the same area, lined up with its smallest bounding
    /// rectangle (plots are rectangles until #263). Metres in map space.
    /// </summary>
    public sealed class RealPlot
    {
        /// <summary>The OSM way id, or for a cadastral parcel a stable hash of its reference (under 2^55).</summary>
        public long Id;

        public RealPlotSource Source;

        /// <summary>Area of the outline, m².</summary>
        public float Area;

        /// <summary>The rectangle: middle, unit direction of its shorter side, half its longer and shorter sides.</summary>
        public float CentreX, CentreZ, ForwardX, ForwardZ, HalfWidth, HalfDepth;

        /// <summary>The outer ring as x, z pairs (closed: the last point repeats the first).</summary>
        public float[] Ring = Array.Empty<float>();

        /// <summary>The plot key a plot laid on this parcel gets (<see cref="RealPlots.PlotKeyOf"/>).</summary>
        public ulong PlotKey => RealPlots.PlotKeyOf(Source, Id);
    }

    /// <summary>
    /// A cadastre that can be downloaded per area (docs/MAPS.md "Plots").
    /// <see cref="UrlTemplate"/> takes {west} {south} {east} {north} (degrees),
    /// {geometry} (the square as a GeoJSON polygon, URL-encoded), {start} and
    /// {limit}; it must answer a GeoJSON FeatureCollection in longitude and
    /// latitude (axis order is checked per feature).
    /// </summary>
    public sealed class CadastreSource
    {
        public string Id;
        public string Name;

        /// <summary>The attribution its licence asks for, recorded in the map's plots file.</summary>
        public string Attribution;

        /// <summary>Where it covers, roughly: (west, south, east, north) degrees.</summary>
        public double West, South, East, North;

        public string UrlTemplate;

        /// <summary>Side of the squares it is downloaded in, degrees.</summary>
        public double TileDegrees = 0.01;

        /// <summary>Features per page; a page with fewer is the last.</summary>
        public int PageSize = 1000;

        /// <summary>Most pages per square.</summary>
        public int MaxPages = 20;

        /// <summary>Feature properties that hold the parcel's reference, first found wins (else the feature's id).</summary>
        public string[] IdProperties = Array.Empty<string>();

        public bool Covers(double longitude, double latitude) =>
            longitude >= West && longitude <= East && latitude >= South && latitude <= North;

        /// <summary>The URL of one page of one square.</summary>
        public string Url(double west, double south, double east, double north, int page)
        {
            string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
            string geometry = "{\"type\":\"Polygon\",\"coordinates\":[[[" + F(west) + "," + F(south) + "],[" + F(east) + "," + F(south) + "],[" +
                              F(east) + "," + F(north) + "],[" + F(west) + "," + F(north) + "],[" + F(west) + "," + F(south) + "]]]}";
            return UrlTemplate.Replace("{west}", F(west)).Replace("{south}", F(south)).Replace("{east}", F(east)).Replace("{north}", F(north))
                .Replace("{geometry}", Uri.EscapeDataString(geometry))
                .Replace("{start}", (page * PageSize).ToString(CultureInfo.InvariantCulture))
                .Replace("{limit}", PageSize.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Real plots for imported maps (issue #261): land parcels from
    /// OpenStreetMap (sparse: <c>place=plot</c>, <c>boundary=lot</c>,
    /// <c>boundary=cadastral</c>) and from national cadastres where one can be
    /// downloaded per area (France's PCI through IGN's API Carto, Portugal's
    /// DGT INSPIRE cadastral parcels), or from local GeoJSON files. Stored in
    /// the map's folder (<see cref="FileName"/>); the plot layout lays zoned
    /// plots on them where the zone allows, and generated plots elsewhere.
    /// </summary>
    public static class RealPlots
    {
        public const string FileName = "plots.bin";
        public const string OsmAttribution = "Plots: (c) OpenStreetMap contributors, ODbL 1.0.";

        /// <summary>Parcels under this area are left out, m².</summary>
        public const float MinArea = 20f;

        /// <summary>Parcels over this area (fields, whole blocks) are left out: generated plots cut them, m².</summary>
        public const float MaxArea = 20000f;

        /// <summary>Parcels narrower than this are left out, metres.</summary>
        public const float MinSide = 3f;

        /// <summary>The OSM parcels are downloaded in the same squares as buildings.</summary>
        public const double TileDegrees = OsmBuildings.TileDegrees;

        const int FileVersion = 1;
        const uint Magic = 0x4C50534Fu; // "OSPL"

        const ulong KeyMarker = 0xA6UL << 56;
        const ulong KeyMarkerMask = 0xFEUL << 56;
        const ulong CadastreBit = 1UL << 56;
        const ulong IdMask = (1UL << 55) - 1;

        /// <summary>
        /// The cadastres known to the importer. The URLs are those services'
        /// public endpoints as documented when this was written; if one moves,
        /// its squares fail to download and only OSM plots are used.
        /// </summary>
        public static readonly CadastreSource[] Cadastres =
        {
            new CadastreSource
            {
                Id = "fr-pci",
                Name = "France, plan cadastral informatisé (DGFiP, via IGN API Carto)",
                Attribution = "Plots: cadastre (c) DGFiP, Licence Ouverte / Etalab 2.0.",
                West = -5.3, South = 41.3, East = 9.6, North = 51.2,
                UrlTemplate = "https://apicarto.ign.fr/api/cadastre/parcelle?geom={geometry}&_start={start}&_limit={limit}",
                IdProperties = new[] { "idu", "id" },
            },
            new CadastreSource
            {
                Id = "pt-dgt",
                Name = "Portugal, Carta Cadastral Digital (DGT, SNIC, INSPIRE cadastral parcels)",
                // The wording the service's own description asks for (WFS capabilities, checked 28 November 2026, issue #588).
                Attribution = "Plots: Carta Cadastral Digital – Sistema Nacional de Informação Cadastral – Direção-Geral do Território, CC BY 4.0.",
                West = -9.7, South = 36.9, East = -6.0, North = 42.2,
                // The WFS is on snicws (snic answers 403); the layer is inspire:cadastralparcel, its
                // properties lower case (nationalcadastralreference, inspireid). Tried on 28 November 2026.
                UrlTemplate = "https://snicws.dgterritorio.gov.pt/geoserver/inspire/ows?service=WFS&version=2.0.0&request=GetFeature" +
                              "&typeNames=inspire:cadastralparcel&outputFormat=application/json&srsName=CRS:84" +
                              "&bbox={west},{south},{east},{north},CRS:84&startIndex={start}&count={limit}",
                IdProperties = new[] { "nationalcadastralreference", "inspireid", "nationalCadastralReference", "inspireId", "localId", "id" },
            },
        };

        /// <summary>The cadastres covering a place.</summary>
        public static List<CadastreSource> CadastresFor(double latitude, double longitude)
        {
            var list = new List<CadastreSource>();
            foreach (CadastreSource s in Cadastres)
            {
                if (s.Covers(longitude, latitude)) list.Add(s);
            }

            return list;
        }

        /// <summary>The key of a plot laid on a real parcel: names its source and id, apart from zoned plots' road-hash keys and OSM buildings' keys.</summary>
        public static ulong PlotKeyOf(RealPlotSource source, long id) =>
            KeyMarker | (source == RealPlotSource.Cadastre ? CadastreBit : 0UL) | ((ulong)Math.Abs(id) & IdMask);

        /// <summary>The parcel a plot key names, or false for any other key.</summary>
        public static bool TryParseKey(ulong plotKey, out RealPlotSource source, out long id)
        {
            source = RealPlotSource.OpenStreetMap;
            id = 0;
            if ((plotKey & KeyMarkerMask) != KeyMarker) return false;
            source = (plotKey & CadastreBit) != 0 ? RealPlotSource.Cadastre : RealPlotSource.OpenStreetMap;
            id = (long)(plotKey & IdMask);
            return true;
        }

        /// <summary>A stable id for a cadastral reference (FNV-1a, 55 bits).</summary>
        public static long IdOf(string reference)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(reference ?? string.Empty))
            {
                h ^= b;
                h *= 1099511628211UL;
            }

            return (long)(h & IdMask);
        }

        /// <summary>The Overpass query for OSM parcels inside a rectangle, with geometry.</summary>
        public static string OverpassQuery(double west, double south, double east, double north)
        {
            string box = string.Format(CultureInfo.InvariantCulture, "({0:0.#####},{1:0.#####},{2:0.#####},{3:0.#####})", south, west, north, east);
            return "[timeout:300];(" +
                   $"way[\"place\"=\"plot\"]{box};way[\"boundary\"~\"^(lot|cadastral)$\"]{box};" +
                   ");out geom;";
        }

        /// <summary>The cache file name of an OSM parcel square.</summary>
        public static string TileFileName((double west, double south, double east, double north) tile) =>
            string.Format(CultureInfo.InvariantCulture, "plots1_{0:0.000}_{1:0.000}.osm", tile.south, tile.west);

        /// <summary>The cache file name of one page of a cadastre square.</summary>
        public static string CadastreFileName(CadastreSource source, (double west, double south, double east, double north) tile, int page) =>
            string.Format(CultureInfo.InvariantCulture, "{0}_{1:0.000}_{2:0.000}_p{3}.json", source.Id, tile.south, tile.west, page);

        /// <summary>The squares of a <paramref name="degrees"/> grid covering a rectangle.</summary>
        public static List<(double west, double south, double east, double north)> Tiles(double west, double south, double east, double north, double degrees)
        {
            var tiles = new List<(double, double, double, double)>();
            long x0 = (long)Math.Floor(west / degrees), x1 = (long)Math.Floor(east / degrees);
            long y0 = (long)Math.Floor(south / degrees), y1 = (long)Math.Floor(north / degrees);
            for (long y = y0; y <= y1; y++)
            {
                for (long x = x0; x <= x1; x++)
                {
                    tiles.Add((x * degrees, y * degrees, (x + 1) * degrees, (y + 1) * degrees));
                }
            }

            return tiles;
        }

        /// <summary>How many features a GeoJSON page holds (0 when it cannot be read), to know when paging ends.</summary>
        public static int FeatureCount(string geoJson)
        {
            try
            {
                return JsonLite.Arr(JsonLite.Parse(geoJson), "features")?.Count ?? 0;
            }
            catch (JsonLite.ParseException)
            {
                return 0;
            }
        }

        /// <summary>
        /// Reads OSM files (Overpass XML) and cadastre files (GeoJSON; any
        /// file not ending in .osm), keeps the parcels whose middle lies on the
        /// map, and writes them to the map's folder with the attributions of
        /// the sources used. An OSM parcel whose middle falls in a cadastral
        /// one is left out. Returns how many were written.
        /// </summary>
        public static int Convert(IEnumerable<string> files, string mapFolder, double centreLatitude, double centreLongitude,
            float minX, float minZ, float maxX, float maxZ, IEnumerable<string> cadastreAttributions = null)
        {
            var osm = new Dictionary<long, RealPlot>();
            var cadastre = new Dictionary<long, RealPlot>();
            foreach (string file in files)
            {
                if (file.EndsWith(".osm", StringComparison.OrdinalIgnoreCase))
                {
                    using FileStream stream = File.OpenRead(file);
                    ReadOsm(stream, centreLatitude, centreLongitude, minX, minZ, maxX, maxZ, osm);
                }
                else
                {
                    ReadGeoJson(File.ReadAllText(file), centreLatitude, centreLongitude, minX, minZ, maxX, maxZ, cadastre);
                }
            }

            List<RealPlot> list = Combine(osm.Values, cadastre.Values);
            var attributions = new List<string>();
            bool anyOsm = false, anyCadastre = false;
            foreach (RealPlot p in list)
            {
                anyOsm |= p.Source == RealPlotSource.OpenStreetMap;
                anyCadastre |= p.Source == RealPlotSource.Cadastre;
            }

            if (anyOsm) attributions.Add(OsmAttribution);
            if (anyCadastre)
            {
                if (cadastreAttributions != null) attributions.AddRange(cadastreAttributions);
                else attributions.Add("Plots: cadastral parcels from local files.");
            }

            Write(Path.Combine(mapFolder, FileName), list, attributions);
            return list.Count;
        }

        /// <summary>
        /// Cadastral parcels, and OSM parcels whose middle is in none of them,
        /// in key order.
        /// </summary>
        public static List<RealPlot> Combine(IEnumerable<RealPlot> osm, IEnumerable<RealPlot> cadastre)
        {
            const float cell = 64f;
            var list = new List<RealPlot>(cadastre);
            var grid = new Dictionary<(long, long), List<RealPlot>>();
            foreach (RealPlot c in list)
            {
                float r = c.HalfWidth + c.HalfDepth;
                for (long j = (long)Math.Floor((c.CentreZ - r) / cell); j <= (long)Math.Floor((c.CentreZ + r) / cell); j++)
                {
                    for (long i = (long)Math.Floor((c.CentreX - r) / cell); i <= (long)Math.Floor((c.CentreX + r) / cell); i++)
                    {
                        if (!grid.TryGetValue((i, j), out List<RealPlot> l)) grid[(i, j)] = l = new List<RealPlot>();
                        l.Add(c);
                    }
                }
            }

            foreach (RealPlot o in osm)
            {
                bool covered = false;
                if (grid.TryGetValue(((long)Math.Floor(o.CentreX / cell), (long)Math.Floor(o.CentreZ / cell)), out List<RealPlot> near))
                {
                    foreach (RealPlot c in near)
                    {
                        if (Contains(c, o.CentreX, o.CentreZ)) { covered = true; break; }
                    }
                }

                if (!covered) list.Add(o);
            }

            list.Sort((a, b) => a.PlotKey.CompareTo(b.PlotKey));
            return list;
        }

        /// <summary>Whether a point is in a parcel's rectangle.</summary>
        public static bool Contains(RealPlot p, float x, float z)
        {
            float dx = x - p.CentreX, dz = z - p.CentreZ;
            float along = dx * p.ForwardX + dz * p.ForwardZ;
            float across = dx * -p.ForwardZ + dz * p.ForwardX;
            return Math.Abs(along) <= p.HalfDepth && Math.Abs(across) <= p.HalfWidth;
        }

        /// <summary>Reads the parcels of one Overpass XML file into <paramref name="found"/>, by way id.</summary>
        public static void ReadOsm(Stream xmlStream, double centreLatitude, double centreLongitude,
            float minX, float minZ, float maxX, float maxZ, Dictionary<long, RealPlot> found)
        {
            using XmlReader xml = XmlReader.Create(xmlStream, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
            var tags = new Dictionary<string, string>();
            var nodes = new List<(double lon, double lat)>();
            bool inWay = false;
            long id = 0;
            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element)
                {
                    switch (xml.Name)
                    {
                        case "way" when !inWay:
                            id = long.Parse(xml.GetAttribute("id") ?? "0", CultureInfo.InvariantCulture);
                            tags.Clear();
                            nodes.Clear();
                            inWay = !xml.IsEmptyElement;
                            break;
                        case "nd" when inWay:
                            string lat = xml.GetAttribute("lat"), lon = xml.GetAttribute("lon");
                            if (lat != null && lon != null)
                                nodes.Add((double.Parse(lon, CultureInfo.InvariantCulture), double.Parse(lat, CultureInfo.InvariantCulture)));
                            break;
                        case "tag" when inWay:
                            tags[xml.GetAttribute("k")] = xml.GetAttribute("v");
                            break;
                    }
                }
                else if (xml.NodeType == XmlNodeType.EndElement && xml.Name == "way" && inWay)
                {
                    inWay = false;
                    if (found.ContainsKey(id) || !IsParcel(tags) || nodes.Count < 4 || !nodes[0].Equals(nodes[nodes.Count - 1])) continue;
                    RealPlot p = Build(id, RealPlotSource.OpenStreetMap, nodes, centreLatitude, centreLongitude);
                    if (p != null && On(p, minX, minZ, maxX, maxZ)) found[id] = p;
                }
            }
        }

        /// <summary>Whether OSM tags describe a land parcel.</summary>
        public static bool IsParcel(IReadOnlyDictionary<string, string> tags) =>
            (tags.TryGetValue("place", out string place) && place == "plot") ||
            (tags.TryGetValue("boundary", out string boundary) && (boundary == "lot" || boundary == "cadastral"));

        /// <summary>
        /// Reads the parcels of a GeoJSON FeatureCollection (Polygon or
        /// MultiPolygon features in longitude and latitude; a feature whose
        /// coordinates come latitude first is read the right way round) into
        /// <paramref name="found"/>, by id. A MultiPolygon gives its largest part.
        /// </summary>
        public static void ReadGeoJson(string text, double centreLatitude, double centreLongitude,
            float minX, float minZ, float maxX, float maxZ, Dictionary<long, RealPlot> found, string[] idProperties = null)
        {
            List<object> features = JsonLite.Arr(JsonLite.Parse(text), "features");
            if (features == null) return;
            idProperties ??= DefaultIdProperties;
            foreach (object feature in features)
            {
                Dictionary<string, object> geometry = JsonLite.Obj(feature, "geometry");
                List<object> coordinates = JsonLite.Arr(geometry, "coordinates");
                if (coordinates == null) continue;
                List<object> outer = null;
                switch (JsonLite.Str(geometry, "type"))
                {
                    case "Polygon":
                        outer = coordinates.Count > 0 ? coordinates[0] as List<object> : null;
                        break;
                    case "MultiPolygon":
                        double best = -1;
                        foreach (object polygon in coordinates)
                        {
                            if (!(polygon is List<object> rings) || rings.Count == 0 || !(rings[0] is List<object> ring)) continue;
                            double a = Math.Abs(LonLatArea(ring));
                            if (a > best) { best = a; outer = ring; }
                        }

                        break;
                }

                if (outer == null) continue;
                var nodes = new List<(double lon, double lat)>(outer.Count);
                foreach (object point in outer)
                {
                    if (point is List<object> xy && xy.Count >= 2 && xy[0] is double x && xy[1] is double y) nodes.Add((x, y));
                }

                if (nodes.Count < 4) continue;
                // GeoJSON is longitude first; some WFS servers answer latitude first in EPSG:4326.
                (double lon0, double lat0) = nodes[0];
                if (Math.Abs(lon0 - centreLatitude) + Math.Abs(lat0 - centreLongitude) < Math.Abs(lon0 - centreLongitude) + Math.Abs(lat0 - centreLatitude))
                {
                    for (int i = 0; i < nodes.Count; i++) nodes[i] = (nodes[i].lat, nodes[i].lon);
                }

                if (!nodes[0].Equals(nodes[nodes.Count - 1])) nodes.Add(nodes[0]);
                string reference = null;
                Dictionary<string, object> properties = JsonLite.Obj(feature, "properties");
                foreach (string key in idProperties)
                {
                    reference = ReferenceOf(properties, key);
                    if (reference != null) break;
                }

                reference ??= ReferenceOf(feature as Dictionary<string, object>, "id");
                if (reference == null) continue;
                long id = IdOf(reference);
                if (found.ContainsKey(id)) continue;
                RealPlot p = Build(id, RealPlotSource.Cadastre, nodes, centreLatitude, centreLongitude);
                if (p != null && On(p, minX, minZ, maxX, maxZ)) found[id] = p;
            }
        }

        static readonly string[] DefaultIdProperties = { "idu", "nationalCadastralReference", "inspireId", "localId", "id" };

        static string ReferenceOf(Dictionary<string, object> o, string key)
        {
            if (o == null || !o.TryGetValue(key, out object v) || v == null) return null;
            return v switch
            {
                string s when s.Length > 0 => s,
                double d => d.ToString("R", CultureInfo.InvariantCulture),
                Dictionary<string, object> nested => JsonLite.Str(nested, "localId") is string l ? (JsonLite.Str(nested, "namespace") ?? "") + l : null,
                _ => null,
            };
        }

        static double LonLatArea(List<object> ring)
        {
            double sum = 0;
            for (int i = 0; i + 1 < ring.Count; i++)
            {
                if (ring[i] is List<object> a && ring[i + 1] is List<object> b && a.Count >= 2 && b.Count >= 2 &&
                    a[0] is double ax && a[1] is double ay && b[0] is double bx && b[1] is double by)
                {
                    sum += ax * by - bx * ay;
                }
            }

            return sum * 0.5;
        }

        static bool On(RealPlot p, float minX, float minZ, float maxX, float maxZ) =>
            p.CentreX >= minX && p.CentreX <= maxX && p.CentreZ >= minZ && p.CentreZ <= maxZ;

        /// <summary>A parcel from a closed ring of longitude/latitude points, or null when too small, too big or too thin.</summary>
        public static RealPlot Build(long id, RealPlotSource source, List<(double lon, double lat)> ring, double lat0, double lon0)
        {
            var r = new float[ring.Count * 2];
            var points = new List<(double x, double z)>(ring.Count);
            for (int i = 0; i < ring.Count; i++)
            {
                (double lon, double lat) = ring[i];
                r[2 * i] = (float)((lon - lon0) * OsmBuildings.MetresPerDegree * Math.Cos(lat * Math.PI / 180.0));
                r[2 * i + 1] = (float)((lat - lat0) * OsmBuildings.MetresPerDegree);
                points.Add((r[2 * i], r[2 * i + 1]));
            }

            double area = Math.Abs(OsmBuildings.RingArea(r));
            if (area < MinArea || area > MaxArea) return null;
            if (!OsmBuildings.MinAreaRectangle(points, out double cx, out double cz, out double fx, out double fz, out double halfWidth, out double halfDepth)) return null;

            // The same area as the outline, so a plot is no bigger than its parcel.
            double scale = Math.Sqrt(area / Math.Max(1e-6, 4 * halfWidth * halfDepth));
            if (scale < 1) { halfWidth *= scale; halfDepth *= scale; }
            if (halfDepth * 2 < MinSide) return null;
            return new RealPlot
            {
                Id = id,
                Source = source,
                Area = (float)area,
                CentreX = (float)cx,
                CentreZ = (float)cz,
                ForwardX = (float)fx,
                ForwardZ = (float)fz,
                HalfWidth = (float)halfWidth,
                HalfDepth = (float)halfDepth,
                Ring = r,
            };
        }

        /// <summary>Writes parcels to a file (deflated), with the attributions of their sources.</summary>
        public static void Write(string path, IReadOnlyList<RealPlot> plots, IReadOnlyList<string> attributions)
        {
            using FileStream file = File.Create(path);
            using var deflate = new DeflateStream(file, CompressionLevel.Optimal);
            using var o = new BinaryWriter(deflate);
            o.Write(Magic);
            o.Write(FileVersion);
            o.Write(attributions.Count);
            foreach (string a in attributions) o.Write(a);
            o.Write(plots.Count);
            foreach (RealPlot p in plots)
            {
                o.Write(p.Id);
                o.Write((byte)p.Source);
                o.Write(p.Area);
                o.Write(p.CentreX);
                o.Write(p.CentreZ);
                o.Write(p.ForwardX);
                o.Write(p.ForwardZ);
                o.Write(p.HalfWidth);
                o.Write(p.HalfDepth);
                o.Write(p.Ring.Length / 2);
                foreach (float v in p.Ring) o.Write(v);
            }
        }

        /// <summary>The parcels of a map folder, in plot-key order; empty when it has none.</summary>
        public static List<RealPlot> Load(string mapFolder) => Load(mapFolder, out _);

        /// <summary>The parcels of a map folder and the attributions their licences ask for.</summary>
        public static List<RealPlot> Load(string mapFolder, out List<string> attributions)
        {
            var list = new List<RealPlot>();
            attributions = new List<string>();
            string path = string.IsNullOrEmpty(mapFolder) ? null : Path.Combine(mapFolder, FileName);
            if (path == null || !File.Exists(path)) return list;
            using FileStream file = File.OpenRead(path);
            using var deflate = new DeflateStream(file, CompressionMode.Decompress);
            using var r = new BinaryReader(deflate);
            if (r.ReadUInt32() != Magic) throw new InvalidDataException($"{path} is not a plots file");
            int version = r.ReadInt32();
            if (version > FileVersion) throw new InvalidDataException($"{path} is from a newer game (version {version})");
            int notes = r.ReadInt32();
            for (int i = 0; i < notes; i++) attributions.Add(r.ReadString());
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var p = new RealPlot
                {
                    Id = r.ReadInt64(),
                    Source = (RealPlotSource)r.ReadByte(),
                    Area = r.ReadSingle(),
                    CentreX = r.ReadSingle(),
                    CentreZ = r.ReadSingle(),
                    ForwardX = r.ReadSingle(),
                    ForwardZ = r.ReadSingle(),
                    HalfWidth = r.ReadSingle(),
                    HalfDepth = r.ReadSingle(),
                };
                p.Ring = new float[r.ReadInt32() * 2];
                for (int k = 0; k < p.Ring.Length; k++) p.Ring[k] = r.ReadSingle();
                list.Add(p);
            }

            return list;
        }
    }
}
