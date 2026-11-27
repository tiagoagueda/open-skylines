using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

namespace OpenSkylines.Core.Territory
{
    /// <summary>
    /// Municipal boundaries from OpenStreetMap: the Overpass query a real
    /// map's import downloads (and caches), and reading its answer into a
    /// <see cref="TerritorySet"/>. Municipalities are administrative
    /// boundaries (<c>boundary=administrative</c> relations) at the
    /// admin_level the country uses for them: 7 for Portugal's concelhos
    /// (8 are its freguesias), 8 for French communes and most of Europe.
    /// The governed municipality is the one around the map's centre; those
    /// of the same level that reach into the map are its neighbours.
    /// </summary>
    public static class AdminBoundaries
    {
        public const string Attribution = "Municipal boundaries: (c) OpenStreetMap contributors, ODbL 1.0.";

        /// <summary>The level used where the country's is not in the table, and when the country is not known.</summary>
        public const int DefaultLevel = 8;

        /// <summary>The levels the query asks for; a country's level must be one of them.</summary>
        public static readonly int[] QueriedLevels = { 7, 8 };

        // Countries whose municipalities are not at level 8 (https://wiki.openstreetmap.org/wiki/Tag:boundary=administrative).
        static readonly Dictionary<string, int> s_Levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "PT", 7 }, // concelhos (municípios); 8 is freguesias
            { "JP", 7 }, // shi, machi, mura
            { "FR", 8 }, // communes; 7 is arrondissements
            { "ES", 8 }, // municipios
            { "IT", 8 }, // comuni
            { "DE", 8 }, // Gemeinden
            { "BE", 8 }, // communes, gemeenten
            { "NL", 8 }, // gemeenten
            { "CH", 8 }, // Gemeinden, communes
            { "AT", 8 }, // Gemeinden
            { "LU", 8 }, // communes
            { "BR", 8 }, // municípios
        };

        /// <summary>The admin_level of a country's municipalities (ISO 3166-1 alpha-2 code), <see cref="DefaultLevel"/> when unknown.</summary>
        public static int MunicipalityLevel(string country) =>
            !string.IsNullOrEmpty(country) && s_Levels.TryGetValue(country, out int level) ? level : DefaultLevel;

        /// <summary>
        /// The Overpass query: the country around the centre (tags only, to
        /// know its municipality level) and every administrative boundary of
        /// the queried levels touching the rectangle (west, south, east,
        /// north), with geometry. The whole outline comes even where it
        /// leaves the rectangle.
        /// </summary>
        public static string OverpassQuery(double west, double south, double east, double north, double latitude, double longitude)
        {
            var inv = CultureInfo.InvariantCulture;
            string box = string.Format(inv, "({0:0.#####},{1:0.#####},{2:0.#####},{3:0.#####})", south, west, north, east);
            string levels = string.Join("|", Array.ConvertAll(QueriedLevels, l => l.ToString(inv)));
            return "[timeout:300];" +
                   string.Format(inv, "is_in({0:0.######},{1:0.######})->.here;", latitude, longitude) +
                   "rel(pivot.here)[\"boundary\"=\"administrative\"][\"admin_level\"=\"2\"];out tags;" +
                   $"rel[\"boundary\"=\"administrative\"][\"admin_level\"~\"^({levels})$\"]{box};out geom;";
        }

        /// <summary>One administrative boundary as read: tags and its member ways, in longitude/latitude.</summary>
        public sealed class Boundary
        {
            public long Id;
            public string Name = string.Empty;
            public int AdminLevel;

            /// <summary>The ISO 3166-1 code a country's relation carries, empty otherwise.</summary>
            public string Country = string.Empty;

            /// <summary>Its outer and inner member ways (longitude, latitude), in file order.</summary>
            public readonly List<List<(double lon, double lat)>> Ways = new List<List<(double, double)>>();
        }

        /// <summary>Reads every administrative boundary relation in an Overpass XML answer (with or without geometry).</summary>
        public static List<Boundary> Read(Stream stream)
        {
            var result = new List<Boundary>();
            using XmlReader xml = XmlReader.Create(stream, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
            Boundary current = null;
            List<(double, double)> way = null;
            var tags = new Dictionary<string, string>();
            int depth = 0;
            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element)
                {
                    if (current == null)
                    {
                        if (xml.Name == "relation")
                        {
                            current = new Boundary { Id = long.TryParse(xml.GetAttribute("id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ? id : 0 };
                            tags.Clear();
                            way = null;
                            depth = xml.Depth;
                            if (xml.IsEmptyElement) current = null;
                        }

                        continue;
                    }

                    switch (xml.Name)
                    {
                        case "member":
                            way = null;
                            if (xml.GetAttribute("type") == "way")
                            {
                                string role = xml.GetAttribute("role");
                                if (role == "outer" || role == "inner" || string.IsNullOrEmpty(role))
                                {
                                    way = new List<(double, double)>();
                                    current.Ways.Add(way);
                                }
                            }

                            break;
                        case "nd":
                            string lat = xml.GetAttribute("lat"), lon = xml.GetAttribute("lon");
                            if (way != null && lat != null && lon != null &&
                                double.TryParse(lon, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                                double.TryParse(lat, NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
                            {
                                way.Add((x, y));
                            }

                            break;
                        case "tag":
                            string k = xml.GetAttribute("k");
                            if (k != null) tags[k] = xml.GetAttribute("v") ?? string.Empty;
                            break;
                    }
                }
                else if (xml.NodeType == XmlNodeType.EndElement && current != null && xml.Name == "relation" && xml.Depth == depth)
                {
                    if (tags.TryGetValue("boundary", out string b) && b == "administrative" &&
                        tags.TryGetValue("admin_level", out string level) && int.TryParse(level, NumberStyles.Integer, CultureInfo.InvariantCulture, out int l))
                    {
                        current.AdminLevel = l;
                        current.Name = tags.TryGetValue("name", out string name) ? name : string.Empty;
                        if (tags.TryGetValue("ISO3166-1:alpha2", out string iso) || tags.TryGetValue("ISO3166-1", out iso)) current.Country = iso;
                        current.Ways.RemoveAll(w => w.Count < 2);
                        result.Add(current);
                    }

                    current = null;
                }
            }

            return result;
        }

        /// <summary>
        /// Joins ways end to end into closed rings. A way may run either way
        /// round; a chain that cannot be closed is closed straight.
        /// </summary>
        public static List<List<(double lon, double lat)>> JoinRings(IReadOnlyList<List<(double lon, double lat)>> ways)
        {
            var rings = new List<List<(double, double)>>();
            var left = new List<List<(double, double)>>();
            foreach (List<(double, double)> w in ways)
            {
                if (w.Count >= 2) left.Add(w);
            }

            while (left.Count > 0)
            {
                var ring = new List<(double, double)>(left[0]);
                left.RemoveAt(0);
                bool grew = true;
                while (!ring[0].Equals(ring[ring.Count - 1]) && grew)
                {
                    grew = false;
                    (double, double) end = ring[ring.Count - 1];
                    for (int i = 0; i < left.Count; i++)
                    {
                        List<(double, double)> w = left[i];
                        if (w[0].Equals(end))
                        {
                            for (int k = 1; k < w.Count; k++) ring.Add(w[k]);
                        }
                        else if (w[w.Count - 1].Equals(end))
                        {
                            for (int k = w.Count - 2; k >= 0; k--) ring.Add(w[k]);
                        }
                        else
                        {
                            continue;
                        }

                        left.RemoveAt(i);
                        grew = true;
                        break;
                    }
                }

                if (ring.Count >= 3) rings.Add(ring);
            }

            return rings;
        }

        /// <summary>
        /// The territory of a map from an Overpass answer. <paramref name="project"/>
        /// turns longitude and latitude into map metres (the map's centre is
        /// the origin); the map spans ±halfWidth in X and ±halfLength in Z.
        /// The level is <paramref name="level"/> when given, else the
        /// country's; when no municipality of that level is around the
        /// centre, another queried level that has one is used, and failing
        /// that the municipality nearest the centre. Null when the answer has
        /// no municipalities.
        /// </summary>
        public static TerritorySet FromOsm(Stream stream, Func<double, double, BoundaryPoint> project, double halfWidth, double halfLength, int? level = null) =>
            FromBoundaries(Read(stream), project, halfWidth, halfLength, level);

        public static TerritorySet FromBoundaries(IReadOnlyList<Boundary> boundaries, Func<double, double, BoundaryPoint> project, double halfWidth, double halfLength, int? level = null)
        {
            string country = string.Empty;
            foreach (Boundary b in boundaries)
            {
                if (b.AdminLevel == 2 && !string.IsNullOrEmpty(b.Country))
                {
                    country = b.Country.ToUpperInvariant();
                    break;
                }
            }

            // Every candidate with an outline, by level.
            var byLevel = new SortedDictionary<int, List<Municipality>>();
            foreach (Boundary b in boundaries)
            {
                if (b.AdminLevel == 2) continue;
                var m = new Municipality { Name = b.Name, OsmId = b.Id, AdminLevel = b.AdminLevel };
                foreach (List<(double lon, double lat)> ring in JoinRings(b.Ways))
                {
                    var points = new BoundaryPoint[ring.Count];
                    for (int i = 0; i < ring.Count; i++) points[i] = project(ring[i].lon, ring[i].lat);
                    m.AddRing(points);
                }

                if (!m.HasShape) continue;
                if (!byLevel.TryGetValue(b.AdminLevel, out List<Municipality> list)) byLevel[b.AdminLevel] = list = new List<Municipality>();
                list.Add(m);
            }

            if (byLevel.Count == 0) return null;

            int wanted = level ?? MunicipalityLevel(country);
            var tryLevels = new List<int> { wanted };
            foreach (int l in new[] { DefaultLevel, 7, 9, 6 })
            {
                if (!tryLevels.Contains(l)) tryLevels.Add(l);
            }

            int chosen = -1;
            Municipality governed = null;
            foreach (int l in tryLevels)
            {
                if (!byLevel.TryGetValue(l, out List<Municipality> list)) continue;
                foreach (Municipality m in list)
                {
                    if (m.Contains(0, 0) && (governed == null || m.OsmId < governed.OsmId))
                    {
                        governed = m;
                    }
                }

                if (governed != null)
                {
                    chosen = l;
                    break;
                }
            }

            if (governed == null)
            {
                // The centre is in none (out at sea, or on a gap): the nearest of the wanted level, or of any.
                chosen = byLevel.ContainsKey(wanted) ? wanted : FirstKey(byLevel);
                double best = double.MaxValue;
                foreach (Municipality m in byLevel[chosen])
                {
                    double d = m.DistanceTo(0, 0);
                    if (governed == null || d < best || (d == best && m.OsmId < governed.OsmId))
                    {
                        best = d;
                        governed = m;
                    }
                }
            }

            var set = new TerritorySet { Kind = TerritoryKind.Imported, Country = country, AdminLevel = chosen, Attribution = Attribution };
            governed.Number = TerritorySet.Governed;
            set.Add(governed);

            var neighbours = new List<Municipality>();
            foreach (Municipality m in byLevel[chosen])
            {
                if (m == governed || m.OsmId == governed.OsmId) continue;
                if (m.MaxX < -halfWidth || m.MinX > halfWidth || m.MaxZ < -halfLength || m.MinZ > halfLength) continue;
                neighbours.Add(m);
            }

            neighbours.Sort((a, b) => a.OsmId.CompareTo(b.OsmId));
            int number = TerritorySet.Governed + 1;
            foreach (Municipality m in neighbours)
            {
                if (number > TerritorySet.LastNeighbour) break;
                m.Number = (byte)number++;
                set.Add(m);
            }

            return set;
        }

        static int FirstKey(SortedDictionary<int, List<Municipality>> d)
        {
            foreach (int k in d.Keys) return k;
            return DefaultLevel;
        }
    }
}
