using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>
    /// The first land-use plan of a real place, from OpenStreetMap land use,
    /// natural cover, leisure areas and protected areas. Larger areas are
    /// painted first so smaller ones inside them win; protected areas are
    /// painted last and win over everything.
    /// </summary>
    public sealed class LandUseFeatures : ICategorySource
    {
        public const string Attribution = "Land use: (c) OpenStreetMap contributors, ODbL 1.0.";

        sealed class Area
        {
            public byte Value;
            public bool PaintLast;
            public List<float2[]> Rings = new List<float2[]>();
            public float4 Bounds;
            public float Size;
        }

        readonly List<Area> m_Areas = new List<Area>();

        /// <summary>The value of cells no area covers.</summary>
        byte m_Empty = (byte)LandUse.Unplanned;

        public int AreaCount => m_Areas.Count;

        /// <summary>The land-use class an OSM element's tags describe, or null when it is not land use.</summary>
        public static LandUse? Classify(IReadOnlyDictionary<string, string> tags)
        {
            string Tag(string k) => tags.TryGetValue(k, out string v) ? v : null;

            if (Tag("boundary") == "protected_area" || Tag("boundary") == "national_park" || Tag("leisure") == "nature_reserve")
                return LandUse.Protected;

            switch (Tag("landuse"))
            {
                case "residential": return LandUse.Residential;
                case "commercial": case "retail": return LandUse.Commercial;
                case "industrial": return LandUse.IndustrialLight;
                case "quarry": case "landfill": return LandUse.IndustrialHeavy;
                case "farmland": case "farmyard": case "orchard": case "vineyard": case "meadow":
                case "greenhouse_horticulture": case "allotments": case "plant_nursery":
                    return LandUse.Agricultural;
                case "forest": case "grass": case "village_green":
                    return Tag("landuse") == "forest" ? LandUse.Natural : LandUse.Park;
                case "cemetery": case "recreation_ground": return LandUse.Park;
                case "railway": case "port": case "harbour": return LandUse.Transport;
            }

            switch (Tag("natural"))
            {
                case "wood": case "scrub": case "heath": case "grassland": case "wetland":
                case "bare_rock": case "beach": case "sand": case "scree":
                    return LandUse.Natural;
            }

            switch (Tag("leisure"))
            {
                case "park": case "garden": case "pitch": case "golf_course": case "sports_centre": case "playground":
                    return LandUse.Park;
            }

            if (Tag("aeroway") == "aerodrome") return LandUse.Transport;
            if (Tag("industrial") != null || Tag("man_made") == "works") return LandUse.IndustrialHeavy;
            return null;
        }

        /// <summary>The Overpass query for every kind of land use this reads, inside a rectangle (west, south, east, north).</summary>
        public static string OverpassQuery(double4 b)
        {
            string box = string.Format(CultureInfo.InvariantCulture, "({0:0.#####},{1:0.#####},{2:0.#####},{3:0.#####})", b.y, b.x, b.w, b.z);
            return "[timeout:300];(" +
                   $"way[\"landuse\"]{box};relation[\"landuse\"]{box};" +
                   $"way[\"natural\"~\"^(wood|scrub|heath|grassland|wetland|bare_rock|beach|sand|dune|scree)$\"]{box};" +
                   $"relation[\"natural\"~\"^(wood|scrub|heath|grassland|wetland)$\"]{box};" +
                   $"way[\"leisure\"~\"^(park|garden|pitch|golf_course|sports_centre|nature_reserve)$\"]{box};" +
                   $"relation[\"leisure\"~\"^(park|nature_reserve)$\"]{box};" +
                   $"relation[\"boundary\"~\"^(protected_area|national_park)$\"]{box};way[\"boundary\"=\"protected_area\"]{box};" +
                   $"way[\"heritage\"]{box};relation[\"heritage\"]{box};" +
                   $"way[\"flood_prone\"=\"yes\"]{box};relation[\"flood_prone\"=\"yes\"]{box};way[\"hazard\"~\"flood\"]{box};relation[\"hazard\"~\"flood\"]{box};" +
                   $"way[\"aeroway\"=\"aerodrome\"]{box};" +
                   ");out geom;";
        }

        public static LandUseFeatures LoadOsm(string path, in MapDefinition map) =>
            Load(path, map, tags => Classify(tags) is LandUse use ? (((byte)use, 0f, use == LandUse.Protected)) : ((byte, float, bool)?)null, (byte)LandUse.Unplanned);

        public const string ProtectedAttribution = "Protected areas: (c) OpenStreetMap contributors, ODbL 1.0.";

        /// <summary>
        /// The same OSM file read as the protected-areas layer (issue #118;
        /// <see cref="ProtectedAreaRules.Classify"/>): nature reserves and
        /// parks, heritage, flood zones. Kinds are bits, so where areas
        /// overlap a cell keeps every kind; cells no area covers stay 0.
        /// </summary>
        public static LandUseFeatures LoadProtectedAreas(string path, in MapDefinition map)
        {
            LandUseFeatures features = Load(path, map, tags => ProtectedAreaRules.Classify(tags) is ProtectedKind kinds && kinds != ProtectedKind.None
                ? (((byte)kinds, 0f, false)) : ((byte, float, bool)?)null, 0);
            features.m_Combine = true;
            return features;
        }

        /// <summary>Areas add their bits to a cell instead of replacing its value (the protected-areas layer).</summary>
        bool m_Combine;

        public const string GeologyAttribution = "Geology hints: (c) OpenStreetMap contributors, ODbL 1.0.";

        /// <summary>
        /// The same OSM file read as hints for the geology layer (see
        /// <see cref="Geology.GeologyHints"/>): wetlands, dunes, quarries and
        /// outcrops. Cells with no hint stay 0 (unknown), which the game fills
        /// with invented geology.
        /// </summary>
        public static LandUseFeatures LoadGeologyHints(string path, in MapDefinition map) =>
            Load(path, map, tags => Geology.GeologyHints.Classify(tags) is (Geology.GeologyUnit unit, float halo) ? (((byte)unit, halo, false)) : ((byte, float, bool)?)null, 0);

        /// <summary>
        /// The geology layer of a real map (issue #131): the units of a
        /// geological survey's map, painted in the order given (see
        /// <see cref="LithologyMap.SortForPainting"/>), then OpenStreetMap's
        /// hints over them (either may be null). Cells neither covers stay 0
        /// (unknown), which the game fills with invented geology.
        /// </summary>
        public static LandUseFeatures GeologyLayer(IReadOnlyList<LithologyArea> lithology, LandUseFeatures hints, in MapDefinition map)
        {
            var features = new LandUseFeatures { m_Empty = 0 };
            if (lithology != null)
            {
                foreach (LithologyArea source in lithology)
                {
                    var area = new Area { Value = (byte)source.Unit };
                    foreach (float[] ring in source.Rings)
                    {
                        var points = new float2[ring.Length / 2];
                        for (int i = 0; i < points.Length; i++) points[i] = new float2(ring[2 * i], ring[2 * i + 1]);
                        area.Rings.Add(points);
                    }

                    if (area.Rings.Count > 0) features.Add(area, map);
                }
            }

            if (hints != null) features.m_Areas.AddRange(hints.m_Areas);
            return features;
        }

        /// <summary>
        /// Reads the areas of an Overpass XML file (with geometry) that classify
        /// says something about: a cell value, a halo around the area to paint
        /// as well (a circle around its middle, 0 for none), and whether it is
        /// painted after every other area.
        /// </summary>
        static LandUseFeatures Load(string path, in MapDefinition map, Func<IReadOnlyDictionary<string, string>, (byte value, float halo, bool last)?> classify, byte empty)
        {
            var features = new LandUseFeatures { m_Empty = empty };
            using var stream = File.OpenRead(path);
            using XmlReader xml = XmlReader.Create(stream, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });

            var tags = new Dictionary<string, string>();
            var current = new List<double2>();
            var members = new List<(string role, List<double2> nodes)>();
            string element = null;
            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element)
                {
                    switch (xml.Name)
                    {
                        case "way" when element == null:
                        case "relation" when element == null:
                            element = xml.Name;
                            tags.Clear();
                            current = new List<double2>();
                            members.Clear();
                            if (xml.IsEmptyElement) element = null;
                            break;
                        case "member":
                            current = new List<double2>();
                            if (xml.GetAttribute("type") == "way") members.Add((xml.GetAttribute("role"), current));
                            break;
                        case "nd":
                            string lat = xml.GetAttribute("lat"), lon = xml.GetAttribute("lon");
                            if (lat != null && lon != null)
                                current.Add(new double2(double.Parse(lon, CultureInfo.InvariantCulture), double.Parse(lat, CultureInfo.InvariantCulture)));
                            break;
                        case "tag":
                            tags[xml.GetAttribute("k")] = xml.GetAttribute("v");
                            break;
                    }
                }
                else if (xml.NodeType == XmlNodeType.EndElement && xml.Name == element)
                {
                    (byte value, float halo, bool last)? hit = classify(tags);
                    if (hit.HasValue)
                    {
                        var area = new Area { Value = hit.Value.value, PaintLast = hit.Value.last };
                        if (element == "way")
                        {
                            if (current.Count > 3 && current[0].Equals(current[current.Count - 1])) area.Rings.Add(Project(map, current));
                        }
                        else
                        {
                            var ways = new List<List<double2>>();
                            foreach (var m in members) ways.Add(m.nodes);
                            foreach (List<double2> ring in WaterFeatures.JoinRingsPublic(ways)) area.Rings.Add(Project(map, ring));
                        }

                        if (area.Rings.Count > 0 && hit.Value.halo > 0f) area.Rings = new List<float2[]> { Halo(area.Rings, hit.Value.halo) };
                        if (area.Rings.Count > 0) features.Add(area, map);
                    }

                    element = null;
                    current = new List<double2>();
                }
            }

            // Big areas first, so the smaller ones inside them are painted over them;
            // protected areas last, so nothing overrides them.
            features.m_Areas.Sort((a, b) =>
            {
                bool pa = a.PaintLast, pb = b.PaintLast;
                if (pa != pb) return pa ? 1 : -1;
                return b.Size.CompareTo(a.Size);
            });
            return features;
        }

        /// <summary>A 24-sided circle around the middle of some rings, at least the halo wide and as big as the rings.</summary>
        static float2[] Halo(List<float2[]> rings, float halo)
        {
            float2 min = new float2(float.MaxValue), max = new float2(float.MinValue);
            foreach (float2[] ring in rings)
                foreach (float2 p in ring) { min = math.min(min, p); max = math.max(max, p); }
            float2 centre = (min + max) * 0.5f;
            float radius = math.max(halo, math.cmax(max - min) * 0.5f + halo * 0.5f);
            var circle = new float2[25];
            for (int i = 0; i < 24; i++)
            {
                float a = i * (math.PI * 2f / 24f);
                circle[i] = centre + radius * new float2(math.cos(a), math.sin(a));
            }

            circle[24] = circle[0];
            return circle;
        }

        static float2[] Project(in MapDefinition map, List<double2> nodes)
        {
            var points = new float2[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
            {
                double2 n = nodes[i];
                double z = (n.y - map.CentreLatitude) * GeoElevationSource.MetresPerDegree;
                double x = (n.x - map.CentreLongitude) * GeoElevationSource.MetresPerDegree * Math.Cos(n.y * Math.PI / 180.0);
                points[i] = new float2((float)x, (float)z);
            }

            return points;
        }

        void Add(Area area, in MapDefinition map)
        {
            float2 min = new float2(float.MaxValue), max = new float2(float.MinValue);
            foreach (float2[] ring in area.Rings)
                foreach (float2 p in ring) { min = math.min(min, p); max = math.max(max, p); }
            area.Bounds = new float4(min, max);
            if (max.x < map.Min.x || min.x > map.Max.x || max.y < map.Min.y || min.y > map.Max.y) return;
            area.Size = (max.x - min.x) * (max.y - min.y);
            m_Areas.Add(area);
        }

        public void FillTile(CategoryLayer layer, TileKey key, byte[] cells)
        {
            Array.Fill(cells, m_Empty);
            int step = 1 << key.Level;
            int size = CategoryLayer.Size;
            float spacing = layer.CellSize * step;
            float2 origin = layer.Map.Min + new float2(key.X, key.Z) * size * spacing;
            float4 rect = new float4(origin, origin + size * spacing);

            var crossings = new List<float>();
            foreach (Area area in m_Areas)
            {
                if (area.Bounds.x > rect.z || area.Bounds.z < rect.x || area.Bounds.y > rect.w || area.Bounds.w < rect.y) continue;
                for (int j = 0; j < size; j++)
                {
                    float z = layer.CellPosition(key.Level, key.X * size, key.Z * size + j).y;
                    if (z < area.Bounds.y || z > area.Bounds.w) continue;
                    crossings.Clear();
                    foreach (float2[] ring in area.Rings)
                    {
                        for (int a = 0, c = ring.Length - 1; a < ring.Length; c = a++)
                        {
                            float2 p0 = ring[a], p1 = ring[c];
                            if ((p0.y > z) != (p1.y > z)) crossings.Add((p1.x - p0.x) * (z - p0.y) / (p1.y - p0.y) + p0.x);
                        }
                    }

                    if (crossings.Count < 2) continue;
                    crossings.Sort();
                    for (int k = 0; k + 1 < crossings.Count; k += 2)
                    {
                        int i0 = math.max(0, (int)math.ceil((crossings[k] - origin.x) / spacing));
                        int i1 = math.min(size - 1, (int)math.floor((crossings[k + 1] - origin.x) / spacing));
                        for (int i = i0; i <= i1; i++) cells[j * size + i] = m_Combine ? (byte)(cells[j * size + i] | area.Value) : area.Value;
                    }
                }
            }
        }

        public void Dispose() { }
    }
}
