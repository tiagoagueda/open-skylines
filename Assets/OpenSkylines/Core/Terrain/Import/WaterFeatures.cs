using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>Real elevation, before any water is carved into it.</summary>
    public interface IElevation
    {
        float HeightAt(in MapDefinition map, float2 xz);
    }

    /// <summary>A river, canal, stream or ditch: a centre line with a real width, flowing from its first point to its last.</summary>
    public sealed class WaterLine
    {
        public string Kind;
        public float2[] Points;
        public float Width;
        public float Depth;

        /// <summary>Water surface height at each point; never rises downstream.</summary>
        public float[] Surface;

        public float4 Bounds;

        /// <summary>Its name in OpenStreetMap, or null (issue #581).</summary>
        public string Name;

        /// <summary>Its mean flow as tagged in OpenStreetMap (<see cref="RiverMap.MeanFromTags"/>), m³/s; NaN when untagged.</summary>
        public double MeanFlowM3s = double.NaN;
    }

    /// <summary>A lake, reservoir, pond or river area: rings filled even-odd, so islands are holes.</summary>
    public sealed class WaterArea
    {
        public string Kind;
        public List<float2[]> Rings = new List<float2[]>();
        public bool Flowing;
        public float Surface;
        public float4 Bounds;
    }

    /// <summary>
    /// Water from OpenStreetMap, in map coordinates, with water levels worked
    /// out from the elevation data. Everything keeps its real size: a river
    /// tagged 30 m wide is carved 30 m wide.
    /// </summary>
    public sealed class WaterFeatures
    {
        public const string Attribution = "Water: (c) OpenStreetMap contributors, ODbL 1.0.";

        public readonly List<WaterLine> Lines = new List<WaterLine>();
        public readonly List<WaterArea> Areas = new List<WaterArea>();

        /// <summary>
        /// OSM coastlines: the high-water line, land on the left of each way's
        /// direction, sea on the right. Used to sharpen the shore that the
        /// elevation data only knows to about 30 m.
        /// </summary>
        public readonly List<float2[]> Coastlines = new List<float2[]>();

        /// <summary>Mean sea level and the highest tide above it, set before filling tiles.</summary>
        public float SeaLevel;
        public float TideRise = -1f;

        /// <summary>How far either side of a coastline it reshapes the ground, in metres.</summary>
        public const float CoastReach = 40f;

        /// <summary>
        /// Lines narrower than this are drawn as ribbons at their true width
        /// rather than as wet samples, because a 3 m stream falls between the
        /// samples of an 8 m grid.
        /// </summary>
        public static float RibbonBelowWidth(float cellSize) => cellSize * 2f;

        /// <summary>How far from its centre line a line can change the ground (carving plus bank), for cells up to 10 m.</summary>
        static float Reach(WaterLine line) => math.max(line.Width * 0.5f, 7.5f) + BankWidth;

        /// <summary>
        /// Shared rule for one line at one sample, given the distance to its
        /// centre and the water level there. Narrow lines are carved at least a
        /// little wider than a cell so the ground dips under their ribbon.
        /// </summary>
        static void ApplyLine(WaterLine line, float distance, float level, float cellSize,
            ref float ground, ref float surface, ref float nearestWet)
        {
            float half = line.Width * 0.5f;
            float carve = math.max(half, cellSize * 0.75f);
            if (distance > carve + BankWidth)
            {
                return;
            }

            if (distance <= carve)
            {
                // U-shaped bed, deepest in the middle.
                float u = distance / carve;
                ground = math.min(ground, level - line.Depth * (1f - u * u) - 0.1f);
            }
            else
            {
                // Bank: never higher than a gentle slope up from the water.
                ground = math.min(ground, level + 0.3f + (distance - carve) * BankSlope);
            }

            if (distance <= half && line.Width >= RibbonBelowWidth(cellSize) && distance < nearestWet)
            {
                nearestWet = distance;
                surface = level;
            }
        }

        /// <summary>Width of a bank sloping down to the water on each side of a line, in metres.</summary>
        public const float BankWidth = 10f;
        const float BankSlope = 0.35f;
        const float AreaDepth = 2f;

        // Defaults where OSM gives no width: typical real widths in metres.
        static readonly Dictionary<string, (float width, float depth)> s_LineDefaults = new Dictionary<string, (float, float)>
        {
            { "river", (25f, 3f) },
            { "canal", (8f, 2f) },
            { "stream", (3f, 0.6f) },
            { "ditch", (1.5f, 0.4f) },
            { "drain", (1.5f, 0.4f) },
        };

        // Water that belongs to buildings and parks, not to the land.
        static readonly HashSet<string> s_SkippedWater = new HashSet<string> { "fountain", "reflecting_pool", "swimming_pool" };

        // ------------------------------------------------------------------ OSM

        /// <summary>Reads an OSM XML file with geometry (Overpass "out geom").</summary>
        public static WaterFeatures LoadOsm(string path, in MapDefinition map)
        {
            var features = new WaterFeatures();
            using var stream = File.OpenRead(path);
            using XmlReader xml = XmlReader.Create(stream, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });

            var tags = new Dictionary<string, string>();
            var current = new List<double2>();
            var members = new List<List<double2>>();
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
                            current.Clear();
                            members.Clear();
                            if (xml.IsEmptyElement) element = null;
                            break;
                        case "member":
                            current = new List<double2>();
                            if (xml.GetAttribute("type") == "way") members.Add(current);
                            break;
                        case "nd":
                            string lat = xml.GetAttribute("lat"), lon = xml.GetAttribute("lon");
                            if (lat != null && lon != null)
                            {
                                current.Add(new double2(
                                    double.Parse(lon, CultureInfo.InvariantCulture),
                                    double.Parse(lat, CultureInfo.InvariantCulture)));
                            }

                            break;
                        case "tag":
                            tags[xml.GetAttribute("k")] = xml.GetAttribute("v");
                            break;
                    }
                }
                else if (xml.NodeType == XmlNodeType.EndElement && xml.Name == element)
                {
                    if (element == "way")
                    {
                        features.AddWay(map, tags, current);
                    }
                    else
                    {
                        features.AddRelation(map, tags, members);
                    }

                    element = null;
                    current = new List<double2>();
                }
            }

            return features;
        }

        static float2 Project(in MapDefinition map, double2 lonLat)
        {
            double z = (lonLat.y - map.CentreLatitude) * GeoElevationSource.MetresPerDegree;
            double x = (lonLat.x - map.CentreLongitude) * GeoElevationSource.MetresPerDegree * Math.Cos(lonLat.y * Math.PI / 180.0);
            return new float2((float)x, (float)z);
        }

        static bool Underground(Dictionary<string, string> tags) =>
            (tags.TryGetValue("tunnel", out string tunnel) && tunnel != "no") ||
            (tags.TryGetValue("covered", out string covered) && covered == "yes") ||
            (tags.TryGetValue("location", out string location) && location == "underground");

        static bool IsAreaTag(Dictionary<string, string> tags, out bool flowing)
        {
            tags.TryGetValue("water", out string water);
            flowing = water == "river" || water == "canal" || water == "stream" ||
                      (tags.TryGetValue("waterway", out string ww) && ww == "riverbank");
            if (water != null && s_SkippedWater.Contains(water))
            {
                return false;
            }

            return (tags.TryGetValue("natural", out string natural) && natural == "water") ||
                   (tags.TryGetValue("waterway", out string waterway) && waterway == "riverbank") ||
                   (tags.TryGetValue("landuse", out string landuse) && (landuse == "reservoir" || landuse == "basin"));
        }

        void AddWay(in MapDefinition map, Dictionary<string, string> tags, List<double2> nodes)
        {
            if (nodes.Count < 2 || Underground(tags))
            {
                return;
            }

            bool closed = nodes.Count > 3 && nodes[0].Equals(nodes[nodes.Count - 1]);
            if (closed && IsAreaTag(tags, out bool flowing))
            {
                var area = new WaterArea { Kind = tags.TryGetValue("water", out string w) ? w : "water", Flowing = flowing };
                area.Rings.Add(ProjectAll(map, nodes));
                AddArea(area);
                return;
            }

            if (tags.TryGetValue("natural", out string coast) && coast == "coastline")
            {
                Coastlines.Add(ProjectAll(map, nodes));
                return;
            }

            if (tags.TryGetValue("waterway", out string kind) && s_LineDefaults.TryGetValue(kind, out var defaults))
            {
                float width = ParseWidth(tags) ?? defaults.width;
                var line = new WaterLine
                {
                    Kind = kind,
                    Points = ProjectAll(map, nodes),
                    Width = math.max(width, 0.5f),
                    Depth = defaults.depth * math.clamp(width / defaults.width, 0.5f, 2f),
                    Name = tags.TryGetValue("name", out string name) ? name : null,
                    MeanFlowM3s = RiverMap.MeanFromTags(tags),   // a real mean flow where it is tagged (#581)
                };
                line.Bounds = BoundsOf(line.Points, Reach(line));
                if (Overlaps(line.Bounds, map))
                {
                    Lines.Add(line);
                }
            }
        }

        void AddRelation(in MapDefinition map, Dictionary<string, string> tags, List<List<double2>> members)
        {
            if (Underground(tags) || !IsAreaTag(tags, out bool flowing))
            {
                return;
            }

            var area = new WaterArea { Kind = tags.TryGetValue("water", out string w) ? w : "water", Flowing = flowing };
            foreach (List<double2> ring in JoinRings(members))
            {
                area.Rings.Add(ProjectAll(map, ring));
            }

            if (area.Rings.Count > 0)
            {
                AddArea(area);
            }
        }

        void AddArea(WaterArea area)
        {
            var points = new List<float2>();
            foreach (float2[] ring in area.Rings) points.AddRange(ring);
            area.Bounds = BoundsOf(points.ToArray(), 0f);
            Areas.Add(area);
        }

        /// <summary>Joins multipolygon member ways that share end points into closed rings.</summary>
        internal static List<List<double2>> JoinRingsPublic(List<List<double2>> ways) => JoinRings(ways);

        static List<List<double2>> JoinRings(List<List<double2>> ways)
        {
            var open = new List<List<double2>>();
            foreach (List<double2> way in ways)
            {
                if (way.Count >= 2) open.Add(new List<double2>(way));
            }

            var rings = new List<List<double2>>();
            while (open.Count > 0)
            {
                List<double2> ring = open[open.Count - 1];
                open.RemoveAt(open.Count - 1);
                bool grew = true;
                while (!ring[0].Equals(ring[ring.Count - 1]) && grew)
                {
                    grew = false;
                    for (int i = 0; i < open.Count; i++)
                    {
                        List<double2> next = open[i];
                        if (next[0].Equals(ring[ring.Count - 1])) { ring.AddRange(next.GetRange(1, next.Count - 1)); }
                        else if (next[next.Count - 1].Equals(ring[ring.Count - 1])) { next.Reverse(); ring.AddRange(next.GetRange(1, next.Count - 1)); }
                        else continue;
                        open.RemoveAt(i);
                        grew = true;
                        break;
                    }
                }

                if (ring.Count >= 3) rings.Add(ring); // an unclosed ring is closed implicitly by the fill rule
            }

            return rings;
        }

        static float2[] ProjectAll(in MapDefinition map, List<double2> nodes)
        {
            var points = new float2[nodes.Count];
            for (int i = 0; i < nodes.Count; i++) points[i] = Project(map, nodes[i]);
            return points;
        }

        static float? ParseWidth(Dictionary<string, string> tags)
        {
            if (!tags.TryGetValue("width", out string text)) return null;
            text = text.Replace("m", "").Replace(",", ".").Trim();
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float w) && w > 0f && w < 2000f ? w : (float?)null;
        }

        static float4 BoundsOf(float2[] points, float margin)
        {
            float2 min = new float2(float.MaxValue), max = new float2(float.MinValue);
            foreach (float2 p in points) { min = math.min(min, p); max = math.max(max, p); }
            return new float4(min - margin, max + margin);
        }

        static bool Overlaps(float4 b, in MapDefinition map) =>
            b.x <= map.Max.x && b.z >= map.Min.x && b.y <= map.Max.y && b.w >= map.Min.y;

        // ------------------------------------------------------------------ water levels

        /// <summary>
        /// Works out water levels from the elevation: each line's surface follows
        /// the lowest ground along it and never rises downstream; each area sits
        /// at a low percentile of the ground inside it, or follows a river through it.
        /// </summary>
        public void ComputeLevels(IElevation elevation, in MapDefinition map)
        {
            float sea = map.SeaLevel;
            foreach (WaterLine line in Lines)
            {
                Densify(line, 12f);
                int n = line.Points.Length;
                var ground = new float[n];
                for (int i = 0; i < n; i++) ground[i] = elevation.HeightAt(map, line.Points[i]);

                // Lowest ground within about 50 m either way: trees and bridges in a
                // surface model sit above the water, the low points are the water.
                line.Surface = new float[n];
                for (int i = 0; i < n; i++)
                {
                    float low = ground[i];
                    for (int k = math.max(0, i - 4); k <= math.min(n - 1, i + 4); k++) low = math.min(low, ground[k]);
                    line.Surface[i] = low;
                }

                // Water flows from the first point to the last.
                for (int i = 1; i < n; i++) line.Surface[i] = math.min(line.Surface[i], line.Surface[i - 1]);
                for (int i = 0; i < n; i++) line.Surface[i] = math.max(sea, line.Surface[i] - line.Depth * 0.25f);
            }

            foreach (WaterArea area in Areas)
            {
                area.Surface = math.max(sea, Percentile(elevation, map, area, 0.2f));
            }
        }

        static void Densify(WaterLine line, float step)
        {
            var points = new List<float2> { line.Points[0] };
            for (int i = 1; i < line.Points.Length; i++)
            {
                float2 a = line.Points[i - 1], b = line.Points[i];
                int pieces = math.max(1, (int)math.ceil(math.distance(a, b) / step));
                for (int k = 1; k <= pieces; k++) points.Add(math.lerp(a, b, k / (float)pieces));
            }

            line.Points = points.ToArray();
        }

        static float Percentile(IElevation elevation, in MapDefinition map, WaterArea area, float fraction)
        {
            float4 b = area.Bounds;
            float extent = math.max(b.z - b.x, b.w - b.y);
            float step = math.max(map.CellSize, extent / 80f);
            var values = new List<float>();
            for (float z = b.y; z <= b.w; z += step)
            {
                for (float x = b.x; x <= b.z; x += step)
                {
                    var p = new float2(x, z);
                    if (Inside(area, p)) values.Add(elevation.HeightAt(map, p));
                }
            }

            if (values.Count == 0)
            {
                // Smaller than the sample grid: use its first point.
                return elevation.HeightAt(map, area.Rings[0][0]);
            }

            values.Sort();
            return values[(int)((values.Count - 1) * fraction)];
        }

        public static bool Inside(WaterArea area, float2 p)
        {
            if (p.x < area.Bounds.x || p.x > area.Bounds.z || p.y < area.Bounds.y || p.y > area.Bounds.w) return false;
            bool inside = false;
            foreach (float2[] ring in area.Rings)
            {
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                {
                    float2 a = ring[i], c = ring[j];
                    if ((a.y > p.y) != (c.y > p.y) && p.x < (c.x - a.x) * (p.y - a.y) / (c.y - a.y) + a.x)
                    {
                        inside = !inside;
                    }
                }
            }

            return inside;
        }

        // ------------------------------------------------------------------ per sample

        /// <summary>The features that can touch a rectangle, for evaluating one tile quickly.</summary>
        public void Gather(float4 rect, List<WaterLine> lines, List<WaterArea> areas)
        {
            lines.Clear();
            areas.Clear();
            foreach (WaterLine line in Lines)
                if (line.Bounds.x <= rect.z && line.Bounds.z >= rect.x && line.Bounds.y <= rect.w && line.Bounds.w >= rect.y) lines.Add(line);
            foreach (WaterArea area in Areas)
                if (area.Bounds.x <= rect.z && area.Bounds.z >= rect.x && area.Bounds.y <= rect.w && area.Bounds.w >= rect.y) areas.Add(area);
        }

        /// <summary>
        /// Carves the ground at a point and says where the water surface is (NaN
        /// for dry). Ground is only ever lowered: river beds, banks and lake beds.
        /// </summary>
        public static void Evaluate(float2 p, ref float ground, out float surface, List<WaterLine> lines, List<WaterArea> areas, float cellSize = 8f)
        {
            surface = float.NaN;
            float nearestWet = float.MaxValue;

            foreach (WaterLine line in lines)
            {
                if (p.x < line.Bounds.x || p.x > line.Bounds.z || p.y < line.Bounds.y || p.y > line.Bounds.w) continue;

                float best = float.MaxValue, level = 0f;
                for (int i = 1; i < line.Points.Length; i++)
                {
                    float2 a = line.Points[i - 1], b = line.Points[i];
                    float2 ab = b - a;
                    float t = math.saturate(math.dot(p - a, ab) / math.max(math.dot(ab, ab), 1e-6f));
                    float d = math.distance(p, a + ab * t);
                    if (d < best)
                    {
                        best = d;
                        level = math.lerp(line.Surface[i - 1], line.Surface[i], t);
                    }
                }

                ApplyLine(line, best, level, cellSize, ref ground, ref surface, ref nearestWet);
            }

            foreach (WaterArea area in areas)
            {
                if (!Inside(area, p)) continue;
                float level = area.Surface;
                if (area.Flowing && !float.IsNaN(surface)) level = surface; // a river through its own area keeps its slope
                ground = math.min(ground, level - AreaDepth);
                if (float.IsNaN(surface) || level > surface) surface = level;
            }
        }

        // ------------------------------------------------------------------ per tile

        /// <summary>
        /// Fills a whole tile of samples at once: the same result as calling
        /// <see cref="Evaluate"/> for every sample, but with river segments
        /// binned across the tile and water areas filled row by row, so large
        /// maps with thousands of streams import in minutes, not hours.
        /// </summary>
        public void FillTile(float2 origin, float spacing, int size, float[] ground, float[] surface, Func<int, int, float2> position, float cellSize)
        {
            float extent = spacing * size;
            var rect = new float4(origin, origin + extent);
            var lines = new List<WaterLine>();
            var areas = new List<WaterArea>();
            Gather(rect, lines, areas);

            for (int k = 0; k < surface.Length; k++) surface[k] = float.NaN;
            var nearestWet = new float[surface.Length];
            for (int k = 0; k < nearestWet.Length; k++) nearestWet[k] = float.MaxValue;

            // Lines: bin segments into 16x16 bins over the tile.
            const int Bins = 16;
            float binSize = extent / Bins;
            var bins = new List<int>[Bins * Bins];
            var segA = new List<float2>();
            var segB = new List<float2>();
            var segLevel = new List<float2>();
            var segLine = new List<int>();
            for (int l = 0; l < lines.Count; l++)
            {
                WaterLine line = lines[l];
                float reach = Reach(line);
                for (int k = 1; k < line.Points.Length; k++)
                {
                    float2 a = line.Points[k - 1], b = line.Points[k];
                    float2 min = math.min(a, b) - reach, max = math.max(a, b) + reach;
                    if (max.x < rect.x || min.x > rect.z || max.y < rect.y || min.y > rect.w) continue;
                    int index = segA.Count;
                    segA.Add(a); segB.Add(b); segLine.Add(l);
                    segLevel.Add(new float2(line.Surface[k - 1], line.Surface[k]));
                    int2 b0 = math.clamp((int2)math.floor((min - origin) / binSize), 0, Bins - 1);
                    int2 b1 = math.clamp((int2)math.floor((max - origin) / binSize), 0, Bins - 1);
                    for (int bz = b0.y; bz <= b1.y; bz++)
                    for (int bx = b0.x; bx <= b1.x; bx++)
                        (bins[bz * Bins + bx] ??= new List<int>()).Add(index);
                }
            }

            var bestD = new float[lines.Count];
            var bestLevel = new float[lines.Count];
            var touched = new List<int>();
            for (int j = 0; j < size; j++)
            {
                for (int i = 0; i < size; i++)
                {
                    float2 p = position(i, j);
                    int2 bin = math.clamp((int2)math.floor((p - origin) / binSize), 0, Bins - 1);
                    List<int> list = bins[bin.y * Bins + bin.x];
                    if (list == null) continue;

                    touched.Clear();
                    foreach (int sIndex in list)
                    {
                        int l = segLine[sIndex];
                        float2 a = segA[sIndex], ab = segB[sIndex] - a;
                        float t = math.saturate(math.dot(p - a, ab) / math.max(math.dot(ab, ab), 1e-6f));
                        float d = math.distance(p, a + ab * t);
                        if (!touched.Contains(l)) { touched.Add(l); bestD[l] = float.MaxValue; }
                        if (d < bestD[l]) { bestD[l] = d; bestLevel[l] = math.lerp(segLevel[sIndex].x, segLevel[sIndex].y, t); }
                    }

                    int cell = (j * size) + i;
                    foreach (int l in touched)
                    {
                        float wetSurface = surface[cell], wetDistance = nearestWet[cell];
                        ApplyLine(lines[l], bestD[l], bestLevel[l], cellSize, ref ground[cell], ref wetSurface, ref wetDistance);
                        surface[cell] = wetSurface;
                        nearestWet[cell] = wetDistance;
                    }
                }
            }

            // Coastlines: the sea side may be no higher than just under high
            // water, the land side no lower than just above it, so the shore lies
            // where OSM draws it rather than on the elevation data's 30 m steps.
            if (Coastlines.Count > 0 && TideRise >= 0f)
            {
                float high = SeaLevel + TideRise;
                var coastSegments = new List<(float2 a, float2 b)>();
                foreach (float2[] coast in Coastlines)
                {
                    for (int k = 1; k < coast.Length; k++)
                    {
                        float2 a = coast[k - 1], b = coast[k];
                        float2 min = math.min(a, b) - CoastReach, max = math.max(a, b) + CoastReach;
                        if (max.x < rect.x || min.x > rect.z || max.y < rect.y || min.y > rect.w) continue;
                        coastSegments.Add((a, b));
                    }
                }

                if (coastSegments.Count > 0)
                {
                    var coastBins = new List<int>[Bins * Bins];
                    for (int c = 0; c < coastSegments.Count; c++)
                    {
                        (float2 a, float2 b) = coastSegments[c];
                        int2 b0 = math.clamp((int2)math.floor((math.min(a, b) - CoastReach - origin) / binSize), 0, Bins - 1);
                        int2 b1 = math.clamp((int2)math.floor((math.max(a, b) + CoastReach - origin) / binSize), 0, Bins - 1);
                        for (int bz = b0.y; bz <= b1.y; bz++)
                        for (int bx = b0.x; bx <= b1.x; bx++)
                            (coastBins[bz * Bins + bx] ??= new List<int>()).Add(c);
                    }

                    for (int j = 0; j < size; j++)
                    {
                        for (int i = 0; i < size; i++)
                        {
                            float2 p = position(i, j);
                            int2 bin = math.clamp((int2)math.floor((p - origin) / binSize), 0, Bins - 1);
                            List<int> list = coastBins[bin.y * Bins + bin.x];
                            if (list == null) continue;
                            float best = float.MaxValue, side = 0f;
                            foreach (int c in list)
                            {
                                (float2 a, float2 b) = coastSegments[c];
                                float2 ab = b - a;
                                float t = math.saturate(math.dot(p - a, ab) / math.max(math.dot(ab, ab), 1e-6f));
                                float d = math.distance(p, a + ab * t);
                                if (d < best)
                                {
                                    best = d;
                                    side = ab.x * (p.y - a.y) - ab.y * (p.x - a.x); // > 0: left, land
                                }
                            }

                            if (best > CoastReach) continue;
                            int cell = j * size + i;
                            if (side < 0f)
                            {
                                ground[cell] = math.min(ground[cell], high - 0.3f - best * 0.05f);
                            }
                            else if (ground[cell] < high + 0.3f)
                            {
                                ground[cell] = high + 0.3f + best * 0.02f;
                            }
                        }
                    }
                }
            }

            // Areas: even-odd fill, one row of samples at a time.
            var crossings = new List<float>();
            foreach (WaterArea area in areas)
            {
                for (int j = 0; j < size; j++)
                {
                    float z = position(0, j).y;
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
                        // Samples strictly inside the span, as the point test counts them.
                        for (int i = 0; i < size; i++)
                        {
                            float x = position(i, j).x;
                            if (x <= crossings[k] || x >= crossings[k + 1]) continue;
                            int cell = j * size + i;
                            float level = area.Surface;
                            if (area.Flowing && !float.IsNaN(surface[cell])) level = surface[cell];
                            ground[cell] = math.min(ground[cell], level - AreaDepth);
                            if (float.IsNaN(surface[cell]) || level > surface[cell]) surface[cell] = level;
                        }
                    }
                }
            }
        }
    }
}
