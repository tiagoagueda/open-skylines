using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Geology;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>
    /// A geological map that can be downloaded per area as GeoJSON polygons
    /// of geological units (docs/GEOLOGY.md "Real maps"). <see cref="UrlTemplate"/>
    /// takes {west} {south} {east} {north} (degrees), {start} (0-based),
    /// {start1} (1-based) and {limit}; the answer is a GeoJSON FeatureCollection
    /// in longitude and latitude (axis order is checked per feature).
    /// </summary>
    public sealed class LithologySource
    {
        public string Id;
        public string Name;

        /// <summary>The attribution its licence asks for, recorded in the map's geology layer.</summary>
        public string Attribution;

        /// <summary>Where it covers, roughly: (west, south, east, north) degrees.</summary>
        public double West, South, East, North;

        public string UrlTemplate;

        /// <summary>Side of the squares it is downloaded in, degrees.</summary>
        public double TileDegrees = 0.25;

        /// <summary>Features per page; a page with fewer is the last.</summary>
        public int PageSize = 500;

        /// <summary>Most pages per square.</summary>
        public int MaxPages = 20;

        /// <summary>Feature properties naming the rock, most telling first (matched without case or accents).</summary>
        public string[] LithologyProperties = Array.Empty<string>();

        /// <summary>Feature properties giving the age (matched without case or accents).</summary>
        public string[] AgeProperties = Array.Empty<string>();

        /// <summary>A national map: painted over the pan-European one where both have something.</summary>
        public bool National;

        public bool Covers(double longitude, double latitude) =>
            longitude >= West && longitude <= East && latitude >= South && latitude <= North;

        /// <summary>Whether it covers any of a rectangle.</summary>
        public bool Overlaps(double west, double south, double east, double north) =>
            west <= East && east >= West && south <= North && north >= South;

        /// <summary>The URL of one page of one square.</summary>
        public string Url(double west, double south, double east, double north, int page)
        {
            string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
            string I(int v) => v.ToString(CultureInfo.InvariantCulture);
            return UrlTemplate.Replace("{west}", F(west)).Replace("{south}", F(south)).Replace("{east}", F(east)).Replace("{north}", F(north))
                .Replace("{start1}", I(page * PageSize + 1))
                .Replace("{start}", I(page * PageSize))
                .Replace("{limit}", I(PageSize));
        }
    }

    /// <summary>One polygon of a geological unit, in map metres: its outer ring and holes, each as x, z pairs.</summary>
    public sealed class LithologyArea
    {
        public GeologyUnit Unit;
        public List<float[]> Rings = new List<float[]>();
        public float MinX, MinZ, MaxX, MaxZ;
        public float Size => (MaxX - MinX) * (MaxZ - MinZ);
    }

    /// <summary>A real place's geological map, ready to paint: its units in painting order and the credits their licences ask for.</summary>
    public sealed class SurveyedGeology
    {
        public readonly List<LithologyArea> Areas = new List<LithologyArea>();
        public readonly List<string> Attributions = new List<string>();
    }

    /// <summary>
    /// The bedrock and surface deposits of a real place from a geological
    /// survey's map (issue #131): the pan-European EGDI 1:1 million surface
    /// geology everywhere in Europe and, where one is known, a more detailed
    /// national map over it (Portugal's 1:500 000 from LNEG). Each unit's
    /// rock is read by <see cref="Lithology.Classify"/>. The import paints
    /// these as the map's geology layer under OpenStreetMap's hints; what no
    /// map covers is invented as before.
    /// </summary>
    public static class LithologyMap
    {
        /// <summary>
        /// The geological maps known to the importer, pan-European first. The
        /// URLs are those services' public endpoints as checked in November
        /// 2026; if one moves, its squares fail to download and the game's
        /// invented geology is used instead.
        /// </summary>
        public static readonly LithologySource[] Sources =
        {
            new LithologySource
            {
                Id = "egdi-1m",
                Name = "EGDI 1:1 million pan-European surface geology (EuroGeoSurveys)",
                Attribution = "Geology: EGDI 1:1 Million pan-European Surface Geology, (c) EuroGeoSurveys and the national geological surveys, CC BY 4.0.",
                West = -32.0, South = 27.0, East = 45.0, North = 72.0,
                // MapServer's WFS 1.1: bbox latitude first in EPSG:4326, startIndex counts from 1; the GeoJSON is longitude first.
                UrlTemplate = "https://maps.europe-geology.eu/wfs/?service=WFS&version=1.1.0&request=GetFeature&typeName=ms:geologicunitview" +
                              "&bbox={south},{west},{north},{east},EPSG:4326&outputFormat=geojson&maxFeatures={limit}&startIndex={start1}",
                TileDegrees = 0.25,
                PageSize = 500,
                LithologyProperties = new[] { "representativelithology_title", "representativelithology_uri" },
                AgeProperties = new[] { "representativeage_title", "representativeage_uri" },
            },
            new LithologySource
            {
                Id = "pt-lneg-500k",
                Name = "Carta Geológica de Portugal 1:500 000 (LNEG)",
                Attribution = "Geology: Carta Geológica de Portugal 1:500 000, (c) LNEG - Laboratório Nacional de Energia e Geologia, CC BY 4.0.",
                West = -9.6, South = 36.9, East = -6.1, North = 42.2,
                // ArcGIS REST: whole units come back (one unit can span the country), simplified to about 20 m.
                UrlTemplate = "https://sig.lneg.pt/server/rest/services/CGP500k/MapServer/2/query?where=1%3D1" +
                              "&geometry={west},{south},{east},{north}&geometryType=esriGeometryEnvelope&inSR=4326" +
                              "&spatialRel=esriSpatialRelIntersects&outFields=*&returnGeometry=true&outSR=4326" +
                              "&geometryPrecision=5&maxAllowableOffset=0.0002&orderByFields=OBJECTID" +
                              "&resultOffset={start}&resultRecordCount={limit}&f=geojson",
                TileDegrees = 0.5,
                PageSize = 1000,
                National = true,
                LithologyProperties = new[] { "descricao", "descricao1", "codigo" },
                AgeProperties = new[] { "serie", "sistema", "eratema" },
            },
        };

        /// <summary>The maps covering any of a rectangle, pan-European first.</summary>
        public static List<LithologySource> SourcesFor(double west, double south, double east, double north)
        {
            var list = new List<LithologySource>();
            foreach (LithologySource s in Sources)
            {
                if (s.Overlaps(west, south, east, north)) list.Add(s);
            }

            list.Sort((a, b) => a.National.CompareTo(b.National));
            return list;
        }

        /// <summary>The cache file name of one page of one square of a map.</summary>
        public static string FileName(LithologySource source, (double west, double south, double east, double north) tile, int page) =>
            string.Format(CultureInfo.InvariantCulture, "{0}_{1:0.000}_{2:0.000}_p{3}.json", source.Id, tile.south, tile.west, page);

        /// <summary>How many features a GeoJSON page holds (0 when it cannot be read), to know when paging ends.</summary>
        public static int FeatureCount(string geoJson) => RealPlots.FeatureCount(geoJson);

        /// <summary>
        /// Reads the units of a GeoJSON FeatureCollection (Polygon and
        /// MultiPolygon, holes kept) into areas in map metres around a centre,
        /// leaving out polygons outside the rectangle and units whose rock
        /// says nothing to us. <paramref name="seen"/> holds the feature ids
        /// already read from this source (pages and squares overlap).
        /// </summary>
        public static void ReadGeoJson(string text, LithologySource source, double centreLatitude, double centreLongitude,
            float minX, float minZ, float maxX, float maxZ, List<LithologyArea> found, HashSet<string> seen)
        {
            List<object> features;
            try
            {
                features = JsonLite.Arr(JsonLite.Parse(text), "features");
            }
            catch (JsonLite.ParseException)
            {
                return;
            }

            if (features == null) return;
            foreach (object feature in features)
            {
                Dictionary<string, object> properties = JsonLite.Obj(feature, "properties");
                string id = IdOf(feature as Dictionary<string, object>, properties);
                if (id != null && seen != null && !seen.Add(id)) continue;

                GeologyUnit? unit = Lithology.Classify(Join(properties, source.LithologyProperties), Join(properties, source.AgeProperties));
                if (!unit.HasValue) continue;

                Dictionary<string, object> geometry = JsonLite.Obj(feature, "geometry");
                List<object> coordinates = JsonLite.Arr(geometry, "coordinates");
                if (coordinates == null) continue;
                switch (JsonLite.Str(geometry, "type"))
                {
                    case "Polygon":
                        AddPolygon(coordinates, unit.Value, centreLatitude, centreLongitude, minX, minZ, maxX, maxZ, found);
                        break;
                    case "MultiPolygon":
                        foreach (object polygon in coordinates)
                        {
                            if (polygon is List<object> rings) AddPolygon(rings, unit.Value, centreLatitude, centreLongitude, minX, minZ, maxX, maxZ, found);
                        }

                        break;
                }
            }
        }

        /// <summary>
        /// Reads downloaded pages into a map's geology: each source's units
        /// big ones first, the sources in the order given (pan-European first,
        /// so national maps are painted over it), with the attribution of every
        /// source that gave something. Pages that cannot be read are skipped.
        /// </summary>
        public static SurveyedGeology Read(IEnumerable<(LithologySource source, string text)> pages, double centreLatitude, double centreLongitude,
            float minX, float minZ, float maxX, float maxZ)
        {
            var result = new SurveyedGeology();
            var order = new List<LithologySource>();
            var bySource = new Dictionary<LithologySource, (List<LithologyArea> areas, HashSet<string> seen)>();
            foreach ((LithologySource source, string text) in pages)
            {
                if (!bySource.TryGetValue(source, out var entry))
                {
                    entry = (new List<LithologyArea>(), new HashSet<string>());
                    bySource[source] = entry;
                    order.Add(source);
                }

                ReadGeoJson(text, source, centreLatitude, centreLongitude, minX, minZ, maxX, maxZ, entry.areas, entry.seen);
            }

            foreach (LithologySource source in order)
            {
                List<LithologyArea> areas = bySource[source].areas;
                if (areas.Count == 0) continue;
                SortForPainting(areas);
                result.Areas.AddRange(areas);
                result.Attributions.Add(source.Attribution);
            }

            return result;
        }

        /// <summary>The areas of a source in painting order: big ones first, so smaller ones inside them win.</summary>
        public static void SortForPainting(List<LithologyArea> areas) => areas.Sort((a, b) => b.Size.CompareTo(a.Size));

        static void AddPolygon(List<object> rings, GeologyUnit unit, double lat0, double lon0,
            float minX, float minZ, float maxX, float maxZ, List<LithologyArea> found)
        {
            var area = new LithologyArea { Unit = unit, MinX = float.MaxValue, MinZ = float.MaxValue, MaxX = float.MinValue, MaxZ = float.MinValue };
            foreach (object r in rings)
            {
                if (!(r is List<object> ring) || ring.Count < 4) continue;
                var points = new List<(double lon, double lat)>(ring.Count);
                foreach (object point in ring)
                {
                    if (point is List<object> xy && xy.Count >= 2 && xy[0] is double x && xy[1] is double y) points.Add((x, y));
                }

                if (points.Count < 4) continue;
                // GeoJSON is longitude first; some WFS servers answer latitude first in EPSG:4326.
                (double a, double b) = points[0];
                bool swapped = Math.Abs(a - lat0) + Math.Abs(b - lon0) < Math.Abs(a - lon0) + Math.Abs(b - lat0);
                var xz = new float[points.Count * 2];
                for (int i = 0; i < points.Count; i++)
                {
                    (double lon, double lat) = swapped ? (points[i].lat, points[i].lon) : points[i];
                    float px = (float)((lon - lon0) * OsmBuildings.MetresPerDegree * Math.Cos(lat * Math.PI / 180.0));
                    float pz = (float)((lat - lat0) * OsmBuildings.MetresPerDegree);
                    xz[2 * i] = px;
                    xz[2 * i + 1] = pz;
                    if (area.Rings.Count == 0)
                    {
                        // The outer ring bounds the polygon.
                        area.MinX = Math.Min(area.MinX, px);
                        area.MaxX = Math.Max(area.MaxX, px);
                        area.MinZ = Math.Min(area.MinZ, pz);
                        area.MaxZ = Math.Max(area.MaxZ, pz);
                    }
                }

                area.Rings.Add(xz);
            }

            if (area.Rings.Count == 0) return;
            if (area.MaxX < minX || area.MinX > maxX || area.MaxZ < minZ || area.MinZ > maxZ) return;
            found.Add(area);
        }

        static string IdOf(Dictionary<string, object> feature, Dictionary<string, object> properties)
        {
            foreach ((Dictionary<string, object> o, string key) in new[] { (feature, "id"), (properties, "ogc_fid"), (properties, "OBJECTID"), (properties, "id") })
            {
                if (o == null || !o.TryGetValue(key, out object v) || v == null) continue;
                if (v is string s && s.Length > 0) return s;
                if (v is double d) return d.ToString("R", CultureInfo.InvariantCulture);
            }

            return null;
        }

        /// <summary>The values of some properties (names matched without case or accents), joined with "; ".</summary>
        static string Join(Dictionary<string, object> properties, string[] keys)
        {
            if (properties == null || keys.Length == 0) return null;
            var sb = new StringBuilder();
            foreach (string key in keys)
            {
                foreach (KeyValuePair<string, object> kv in properties)
                {
                    if (!(kv.Value is string value) || value.Length == 0) continue;
                    if (Lithology.Normalise(kv.Key).Replace(" ", "") != key.Replace("_", "")) continue;
                    if (sb.Length > 0) sb.Append("; ");
                    // A code-list URI's last segment is the term ("…/LithologyValue/sand").
                    int slash = value.LastIndexOf('/');
                    sb.Append(value.StartsWith("http", StringComparison.Ordinal) && slash >= 0 ? value.Substring(slash + 1) : value);
                }
            }

            return sb.Length > 0 ? sb.ToString() : null;
        }
    }
}
