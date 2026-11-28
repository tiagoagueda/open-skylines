using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Xml;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads.Osm
{
    /// <summary>One curve of an imported street between two nodes the game will make, in map metres (X east, Z north as Y).</summary>
    public sealed class OsmStreetPiece
    {
        /// <summary>OSM way it comes from; the street between two junctions it belongs to; its place along it.</summary>
        public long WayId;
        public int Edge;
        public int Index;

        public OsmStreetProfile Profile;

        /// <summary>A cubic Bézier: A and D on the street, B and C its handles.</summary>
        public Vector2 A, B, C, D;

        /// <summary>The OSM line it follows (A first, D last): straight pieces to fall back on when the curve is refused.</summary>
        public Vector2[] Points;

        /// <summary>
        /// Height level of its ends: 0 on the ground, above 0 lifted over the
        /// streets it crosses (bridges), below 0 sunk under them (tunnels).
        /// </summary>
        public int StartLevel, EndLevel;

        /// <summary>
        /// Its street is a bridge (built as a viaduct) or a tunnel (dug): one
        /// constant slope between its ends rather than following the ground.
        /// </summary>
        public bool Bridge, Tunnel;

        /// <summary>Its street crosses streets on another level, so its points are lifted over them or sunk under them.</summary>
        public bool Lifted;

        /// <summary>
        /// Where its street's ends are and how far along it this piece runs, so
        /// a bridge or tunnel split into pieces keeps one even grade end to end.
        /// </summary>
        public Vector2 EdgeStart, EdgeEnd;
        public int EdgeStartLevel, EdgeEndLevel;
        public float EdgeLength, StartAlong, EndAlong;

        public float ChordLength => Vector2.Distance(A, D);

        /// <summary>
        /// What OSM says at its start and end (issue #566): signals at that
        /// junction, a crossing over this street there. Only a street's first
        /// piece has a start control and its last an end control.
        /// </summary>
        public OsmStreetControl StartControl, EndControl;
    }

    /// <summary>
    /// Streets from OpenStreetMap, ready to build: ways split where they meet
    /// (OSM's shared nodes are the junctions), clipped to the map, junctions
    /// closer than a road segment can be merged (as osm2streets collapses short
    /// roads), lines simplified and fitted with smooth curves, and bridges and
    /// tunnels that cross other streets lifted over or sunk under them. Each
    /// street keeps its lanes from <see cref="OsmStreetTags"/>. Free of Unity,
    /// so it is tested in plain .NET; <c>ImportStreetsCommand</c> builds it.
    /// </summary>
    public sealed partial class OsmStreetNetwork
    {
        public const string Attribution = "Streets: (c) OpenStreetMap contributors, ODbL 1.0.";

        /// <summary>The streets of a map, kept in its folder beside map.json.</summary>
        public const string FileName = "streets.osm";

        /// <summary>Same as <c>GeoElevationSource.MetresPerDegree</c>: the projection water and land use use.</summary>
        public const double MetresPerDegree = 111_320.0;

        /// <summary>Shortest piece built: a little over the game's least segment (<c>RoadSpec.MinSegmentLength</c>, 8 m).</summary>
        public const float MinPiece = 9f;

        /// <summary>How far a simplified line or a fitted curve may stray from the OSM line, metres.</summary>
        public const float Tolerance = 1f;

        /// <summary>Longest single curve, metres.</summary>
        public const float MaxPiece = 400f;

        public readonly List<OsmStreetPiece> Pieces = new List<OsmStreetPiece>();

        /// <summary>Ways read as streets, and ways left out (not streets, or outside the map).</summary>
        public int Ways;
        public int SkippedWays;

        /// <summary>Junctions merged because they were closer than <see cref="MinPiece"/>.</summary>
        public int MergedJunctions;

        /// <summary>
        /// How many pieces from <paramref name="start"/> to build in one go when a
        /// big import is spread over several ticks (issue #151): about
        /// <paramref name="maxPieces"/>, but never splitting a street between
        /// two junctions (its pieces share one grade from end to end), so a
        /// batch can run over for a long street. 0 when nothing is left.
        /// </summary>
        public static int NextBatch(IReadOnlyList<OsmStreetPiece> pieces, int start, int maxPieces)
        {
            if (pieces == null || start < 0 || start >= pieces.Count) return 0;
            int end = Math.Min(pieces.Count, start + Math.Max(1, maxPieces));
            while (end < pieces.Count && pieces[end].Edge == pieces[end - 1].Edge) end++;
            return end - start;
        }

        /// <summary>
        /// The Overpass query for every way this reads, inside a rectangle (west, south, east, north).
        /// Paths and cycleways are included, so one download serves every <see cref="OsmStreetOptions"/>.
        /// </summary>
        public static string OverpassQuery(double west, double south, double east, double north)
        {
            string box = string.Format(CultureInfo.InvariantCulture, "({0:0.#####},{1:0.#####},{2:0.#####},{3:0.#####})", south, west, north, east);
            return "[timeout:300];(" +
                   "way[\"highway\"~\"^(motorway|trunk|primary|secondary|tertiary|unclassified|residential|living_street|service|road|track|busway|" +
                   "pedestrian|footway|path|cycleway|bridleway|motorway_link|trunk_link|primary_link|secondary_link|tertiary_link)$\"]" + box + ";" +
                   // Signals and crossings, and tram ways the streets carry (issue #566).
                   "node[\"highway\"~\"^(traffic_signals|crossing)$\"]" + box + ";way[\"railway\"=\"tram\"]" + box + ";" +
                   ");out geom;";
        }

        /// <summary>Side of the squares streets are downloaded in, degrees (about 5.5 km north to south): a city at once is too much for Overpass.</summary>
        public const double TileDegrees = 0.05;

        /// <summary>The squares (west, south, east, north), on a fixed grid so caches are shared between maps, that cover a rectangle.</summary>
        public static List<(double west, double south, double east, double north)> Tiles(double west, double south, double east, double north)
        {
            var tiles = new List<(double, double, double, double)>();
            int x0 = (int)Math.Floor(west / TileDegrees), x1 = (int)Math.Floor(east / TileDegrees);
            int y0 = (int)Math.Floor(south / TileDegrees), y1 = (int)Math.Floor(north / TileDegrees);
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    tiles.Add((x * TileDegrees, y * TileDegrees, (x + 1) * TileDegrees, (y + 1) * TileDegrees));
                }
            }

            return tiles;
        }

        /// <summary>Cache file of the square whose south-west corner is given.</summary>
        public static string TileFileName(double west, double south) =>
            string.Format(CultureInfo.InvariantCulture, "streets_{0:0.000}_{1:0.000}_{2:0.###}.osm", west, south, TileDegrees);

        /// <summary>
        /// Writes the ways (and any nodes) of several OSM files into one, each
        /// once: a way that runs across squares is in each of their downloads.
        /// Returns how many ways it wrote.
        /// </summary>
        public static int Merge(IEnumerable<string> inputs, string output)
        {
            var ways = new HashSet<string>();
            var nodes = new HashSet<string>();
            string partial = output + ".part";
            using (XmlWriter writer = XmlWriter.Create(partial, new XmlWriterSettings { Indent = false }))
            {
                writer.WriteStartElement("osm");
                writer.WriteAttributeString("version", "0.6");
                writer.WriteAttributeString("generator", "OpenSkylines");
                writer.WriteStartElement("note");
                writer.WriteString(Attribution);
                writer.WriteEndElement();
                foreach (string input in inputs)
                {
                    using XmlReader reader = XmlReader.Create(input, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
                    reader.MoveToContent();
                    reader.Read();
                    while (!reader.EOF)
                    {
                        if (reader.NodeType == XmlNodeType.Element && (reader.Name == "way" || reader.Name == "node"))
                        {
                            string id = reader.GetAttribute("id") ?? string.Empty;
                            if ((reader.Name == "way" ? ways : nodes).Add(id)) writer.WriteNode(reader, true);
                            else reader.Skip();
                        }
                        else if (reader.NodeType == XmlNodeType.Element)
                        {
                            reader.Skip();
                        }
                        else
                        {
                            reader.Read();
                        }
                    }
                }

                writer.WriteEndElement();
            }

            if (File.Exists(output)) File.Delete(output);
            File.Move(partial, output);
            return ways.Count;
        }

        /// <summary>Map coordinates of a longitude and latitude, as water and land use are projected.</summary>
        public static Vector2 Project(double centreLatitude, double centreLongitude, double longitude, double latitude)
        {
            double z = (latitude - centreLatitude) * MetresPerDegree;
            double x = (longitude - centreLongitude) * MetresPerDegree * Math.Cos(latitude * Math.PI / 180.0);
            return new Vector2((float)x, (float)z);
        }

        // ---------------------------------------------------------------- reading

        sealed class Way
        {
            public long Id;
            public OsmStreetProfile Profile;
            public readonly List<long> Nodes = new List<long>();
        }

        /// <summary>
        /// Reads an OSM XML file (Overpass "out geom", or a plain extract with
        /// its nodes) for a map centred on a latitude and longitude, keeping
        /// what lies inside the rectangle min..max (map metres, X and Z).
        /// </summary>
        public static OsmStreetNetwork Load(string path, double centreLatitude, double centreLongitude, Vector2 min, Vector2 max,
            bool leftHandTraffic, OsmStreetOptions options = null)
        {
            using FileStream stream = File.OpenRead(path);
            return Read(stream, centreLatitude, centreLongitude, min, max, leftHandTraffic, options);
        }

        public static OsmStreetNetwork Read(Stream stream, double centreLatitude, double centreLongitude, Vector2 min, Vector2 max,
            bool leftHandTraffic, OsmStreetOptions options = null)
        {
            var network = new OsmStreetNetwork { m_RailRules = options?.RailRules };
            var ways = new List<Way>();
            var positions = new Dictionary<long, Vector2>();
            using XmlReader xml = XmlReader.Create(stream, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
            var tags = new Dictionary<string, string>();
            var nodeTags = new Dictionary<string, string>();
            var controls = new Dictionary<long, OsmStreetControl>();
            var trams = new List<List<long>>();
            long tagged = 0; // the node whose tags are being read
            Way current = null;
            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element)
                {
                    switch (xml.Name)
                    {
                        case "node":
                            if (TryLong(xml.GetAttribute("id"), out long nodeId) && TryLonLat(xml, out double lon, out double lat))
                            {
                                positions[nodeId] = Project(centreLatitude, centreLongitude, lon, lat);
                                if (!xml.IsEmptyElement)
                                {
                                    tagged = nodeId;
                                    nodeTags.Clear();
                                }
                            }

                            break;
                        case "way":
                            tags.Clear();
                            current = new Way();
                            TryLong(xml.GetAttribute("id"), out current.Id);
                            if (xml.IsEmptyElement) current = null;
                            break;
                        case "nd" when current != null:
                            if (TryLong(xml.GetAttribute("ref"), out long nd))
                            {
                                current.Nodes.Add(nd);
                                if (TryLonLat(xml, out double ndLon, out double ndLat))
                                {
                                    positions[nd] = Project(centreLatitude, centreLongitude, ndLon, ndLat);
                                }
                            }

                            break;
                        case "tag" when current != null:
                            string k = xml.GetAttribute("k");
                            if (k != null) tags[k] = xml.GetAttribute("v");
                            break;
                        case "tag" when tagged != 0:
                            string nk = xml.GetAttribute("k");
                            if (nk != null && nodeTags.Count < 64) nodeTags[nk] = xml.GetAttribute("v");
                            break;
                    }
                }
                else if (xml.NodeType == XmlNodeType.EndElement && xml.Name == "node" && tagged != 0)
                {
                    OsmStreetControl control = ControlOf(nodeTags);
                    if (control != OsmStreetControl.None) controls[tagged] = control;
                    tagged = 0;
                }
                else if (xml.NodeType == XmlNodeType.EndElement && xml.Name == "way" && current != null)
                {
                    current.Profile = OsmStreetTags.Read(tags, leftHandTraffic, options) ?? RailProfile(tags, options);
                    if (current.Profile != null && current.Nodes.Count >= 2) ways.Add(current);
                    else
                    {
                        // A tram way is no street of its own: the street it runs along carries it (issue #566).
                        if (tags.TryGetValue("railway", out string railway) && railway == "tram" && current.Nodes.Count >= 2) trams.Add(new List<long>(current.Nodes));
                        network.SkippedWays++;
                    }

                    current = null;
                }
            }

            network.Build(ways, positions, min, max, null, controls, trams);
            return network;
        }

        /// <summary>
        /// The junction (a node other ways use, or the way's end) nearest the
        /// way's node <paramref name="index"/> along it, within
        /// <see cref="ControlReach"/>; 0 for none. <paramref name="side"/> is +1
        /// when the node lies after the junction in the way's order, -1 before.
        /// </summary>
        static long NearestJunction(Way way, int index, Dictionary<long, int> uses, Dictionary<long, Vector2> positions, out int side)
        {
            side = 0;
            long best = 0;
            float bestAlong = ControlReach;
            for (int dir = -1; dir <= 1; dir += 2)
            {
                float along = 0f;
                for (int k = index + dir; k >= 0 && k < way.Nodes.Count; k += dir)
                {
                    along += Vector2.Distance(positions[way.Nodes[k - dir]], positions[way.Nodes[k]]);
                    if (along > bestAlong) break;
                    if (uses[way.Nodes[k]] >= 2)
                    {
                        // Ties go to the junction before it, so the choice does not depend on anything but the way.
                        if (along < bestAlong || best == 0)
                        {
                            bestAlong = along;
                            best = way.Nodes[k];
                            side = -dir;
                        }

                        break;
                    }
                }
            }

            return best;
        }

        static bool TryLong(string text, out long value) =>
            long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

        static bool TryLonLat(XmlReader xml, out double lon, out double lat)
        {
            lat = lon = 0;
            return double.TryParse(xml.GetAttribute("lat"), NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
                   double.TryParse(xml.GetAttribute("lon"), NumberStyles.Float, CultureInfo.InvariantCulture, out lon);
        }

        // ---------------------------------------------------------------- the graph

        sealed class Edge
        {
            public Way Way;
            public readonly List<long> Nodes = new List<long>();
            public Vector2[] Line;
            public int Level;
            public bool Lifts;
            public OsmStreetControl StartControl, EndControl;
        }

        /// <summary>For tests: builds the network from ways given in code (node ids and positions in map metres).</summary>
        public static OsmStreetNetwork FromWays(IEnumerable<(long id, OsmStreetProfile profile, long[] nodes)> ways, IReadOnlyDictionary<long, Vector2> positions,
            Vector2 min, Vector2 max, IReadOnlyDictionary<long, OsmStreetControl> controls = null, IEnumerable<long[]> trams = null)
        {
            var network = new OsmStreetNetwork();
            var list = new List<Way>();
            foreach ((long id, OsmStreetProfile profile, long[] nodes) in ways)
            {
                var way = new Way { Id = id, Profile = profile };
                way.Nodes.AddRange(nodes);
                list.Add(way);
            }

            var tramLines = new List<List<long>>();
            if (trams != null) foreach (long[] t in trams) tramLines.Add(new List<long>(t));
            network.Build(list, new Dictionary<long, Vector2>(positions.Count), min, max, positions,
                controls != null ? new Dictionary<long, OsmStreetControl>(controls) : null, tramLines);
            return network;
        }

        void Build(List<Way> ways, Dictionary<long, Vector2> positions, Vector2 min, Vector2 max, IReadOnlyDictionary<long, Vector2> given = null,
            Dictionary<long, OsmStreetControl> controls = null, List<List<long>> trams = null)
        {
            controls ??= new Dictionary<long, OsmStreetControl>();
            // A way with no profile (tags that are neither a street nor a railway) builds nothing.
            SkippedWays += ways.RemoveAll(w => w == null || w.Profile == null || w.Nodes == null);
            if (given != null)
            {
                foreach (KeyValuePair<long, Vector2> pair in given) positions[pair.Key] = pair.Value;
            }

            // OSM draws each track of a railway as its own way: lay them as one line of several tracks.
            MergeParallelTracks(ways, positions);

            // Dual carriageways into one divided street, and the streets trams run along (issue #566).
            MergeDualCarriageways(ways, positions);
            MarkTrams(ways, trams, positions);

            // Keep a metre inside the map: the road editor refuses anything that touches its edge.
            min += Vector2.One;
            max -= Vector2.One;

            // Junctions: ends of ways and nodes ways share (or a way passes twice).
            var uses = new Dictionary<long, int>();
            foreach (Way way in ways)
            {
                way.Nodes.RemoveAll(n => !positions.ContainsKey(n));
                for (int i = 0; i < way.Nodes.Count; i++)
                {
                    uses.TryGetValue(way.Nodes[i], out int n);
                    uses[way.Nodes[i]] = n + (i == 0 || i == way.Nodes.Count - 1 ? 2 : 1);
                }
            }

            // Signals and crossings (issue #566): near a junction they are the junction's; elsewhere the game puts a node there.
            var junctionSignals = new HashSet<long>();
            var endCrossings = new Dictionary<(long way, long node, int side), OsmStreetControl>();
            if (controls.Count > 0)
            {
                var forced = new List<long>();
                foreach (Way way in ways)
                {
                    if (way.Profile.Rail != null) continue;
                    for (int i = 1; i < way.Nodes.Count - 1; i++)
                    {
                        if (!controls.TryGetValue(way.Nodes[i], out OsmStreetControl control) || uses[way.Nodes[i]] >= 2) continue;
                        long junction = NearestJunction(way, i, uses, positions, out int side);
                        if (junction == 0)
                        {
                            forced.Add(way.Nodes[i]);
                            continue;
                        }

                        if ((control & OsmStreetControl.Signals) != 0) junctionSignals.Add(junction);
                        OsmStreetControl crossing = control & ~OsmStreetControl.Signals;
                        if (crossing != OsmStreetControl.None)
                        {
                            endCrossings.TryGetValue((way.Id, junction, side), out OsmStreetControl had);
                            endCrossings[(way.Id, junction, side)] = had | crossing;
                        }
                    }
                }

                foreach (long n in forced) uses[n] += 2;
            }

            // Split ways at junctions, then clip to the map (a cut at the edge is a dead end).
            long nextSynthetic = -1;
            var edges = new List<Edge>();
            foreach (Way way in ways)
            {
                if (way.Nodes.Count < 2)
                {
                    SkippedWays++;
                    continue;
                }

                int before = edges.Count;
                var run = new List<long> { way.Nodes[0] };
                for (int i = 1; i < way.Nodes.Count; i++)
                {
                    long node = way.Nodes[i];
                    if (node == run[run.Count - 1]) continue;
                    run.Add(node);
                    if (uses[node] >= 2 || i == way.Nodes.Count - 1)
                    {
                        Clip(way, run, positions, min, max, edges, ref nextSynthetic);
                        run = new List<long> { node };
                    }
                }

                if (edges.Count > before) Ways++;
                else SkippedWays++;
            }

            // Merge junctions closer than a segment can be, until none is left (each merge moves a junction).
            var parent = new Dictionary<long, long>();
            long Root(long n)
            {
                while (parent.TryGetValue(n, out long p) && p != n) n = p;
                return n;
            }

            Dictionary<long, Vector2> merged = positions;
            var alive = new List<Edge>(edges);
            for (int pass = 0; pass < 8; pass++)
            {
                merged = MergedPositions(positions, parent, Root);
                bool changed = false;
                var keep = new List<Edge>(alive.Count);
                foreach (Edge edge in alive)
                {
                    long a = Root(edge.Nodes[0]), b = Root(edge.Nodes[edge.Nodes.Count - 1]);
                    if (a != b && LineLength(edge, merged, Root) < MinPiece)
                    {
                        // The lower id is the root, so the result does not depend on the order of ways.
                        long lo = Math.Min(a, b), hi = Math.Max(a, b);
                        parent[hi] = lo;
                        if (!parent.ContainsKey(lo)) parent[lo] = lo;
                        MergedJunctions++;
                        changed = true;
                        continue;
                    }

                    keep.Add(edge);
                }

                alive = keep;
                if (!changed) break;
            }

            merged = MergedPositions(positions, parent, Root);

            // Signals belong to the junction they were merged into; a crossing to the street it is on, at that end.
            var signals = new HashSet<long>();
            foreach (KeyValuePair<long, OsmStreetControl> c in controls)
            {
                if ((c.Value & OsmStreetControl.Signals) != 0 && positions.ContainsKey(c.Key)) signals.Add(Root(c.Key));
            }

            foreach (long j in junctionSignals) signals.Add(Root(j));

            var final = new List<Edge>();
            foreach (Edge edge in alive)
            {
                controls.TryGetValue(edge.Nodes[0], out OsmStreetControl startControl);
                controls.TryGetValue(edge.Nodes[edge.Nodes.Count - 1], out OsmStreetControl endControl);
                if (endCrossings.TryGetValue((edge.Way.Id, edge.Nodes[0], 1), out OsmStreetControl nearStart)) startControl |= nearStart;
                if (endCrossings.TryGetValue((edge.Way.Id, edge.Nodes[edge.Nodes.Count - 1], -1), out OsmStreetControl nearEnd)) endControl |= nearEnd;
                edge.StartControl = startControl & ~OsmStreetControl.Signals;
                edge.EndControl = endControl & ~OsmStreetControl.Signals;
                edge.Nodes[0] = Root(edge.Nodes[0]);
                edge.Nodes[edge.Nodes.Count - 1] = Root(edge.Nodes[edge.Nodes.Count - 1]);
                var line = new List<Vector2>();
                foreach (long n in edge.Nodes) line.Add(merged[n]);
                if (edge.Nodes[0] == edge.Nodes[edge.Nodes.Count - 1])
                {
                    // A loop (a cul-de-sac turning circle): two streets, split half way round.
                    if (edge.Nodes.Count < 3 || Length(line) < 3f * MinPiece) continue;
                    int middle = MiddleIndex(line);
                    long split = nextSynthetic--;
                    merged[split] = line[middle];
                    final.Add(SubEdge(edge, 0, middle, split, true));
                    final.Add(SubEdge(edge, middle, edge.Nodes.Count - 1, split, false));
                    continue;
                }

                final.Add(edge);
            }

            foreach (Edge edge in final)
            {
                var line = new List<Vector2>();
                foreach (long n in edge.Nodes) line.Add(merged[n]);
                edge.Line = Offset(Spaced(Simplify(line, Tolerance), MinPiece), edge.Way.Profile.PlacementOffset);
                if (signals.Contains(edge.Nodes[0])) edge.StartControl |= OsmStreetControl.Signals;
                if (signals.Contains(edge.Nodes[edge.Nodes.Count - 1])) edge.EndControl |= OsmStreetControl.Signals;
                edge.Level = edge.Way.Profile.Level;
            }

            final.RemoveAll(e => e.Line.Length < 2 || Length(e.Line) < MinPiece);
            Levels(final, out Dictionary<long, int> nodeLevels);
            for (int e = 0; e < final.Count; e++)
            {
                Fit(final[e], e, nodeLevels);
            }

            // Lifted and sunk streets first, so the streets crossing them pass under or over; then
            // the other bridges and tunnels, then the rest by kind, main roads first.
            Pieces.Sort((x, y) =>
            {
                int c = Rank(x).CompareTo(Rank(y));
                if (c != 0) return c;
                c = x.Edge.CompareTo(y.Edge);
                return c != 0 ? c : x.Index.CompareTo(y.Index);
            });
        }

        static int Rank(OsmStreetPiece p)
        {
            if (p.Lifted) return 0;
            if (p.Bridge || p.Tunnel) return 1;
            if (p.Profile.Rail != null) return 2;   // railways with the motorways: streets cross them, not the reverse
            return 2 + p.Profile.Class switch
            {
                RoadClass.Motorway => 0,
                RoadClass.Trunk => 1,
                RoadClass.Arterial => 2,
                RoadClass.Collector => 3,
                RoadClass.Local => 4,
                RoadClass.Rural => 5,
                _ => 6,
            };
        }

        static Edge SubEdge(Edge edge, int from, int to, long split, bool splitAtEnd)
        {
            var sub = new Edge { Way = edge.Way };
            for (int i = from; i <= to; i++) sub.Nodes.Add(edge.Nodes[i]);
            if (splitAtEnd) sub.Nodes[sub.Nodes.Count - 1] = split;
            else sub.Nodes[0] = split;
            return sub;
        }

        static int MiddleIndex(List<Vector2> line)
        {
            float half = Length(line) * 0.5f, run = 0f;
            for (int i = 1; i < line.Count - 1; i++)
            {
                run += Vector2.Distance(line[i - 1], line[i]);
                if (run >= half) return i;
            }

            return line.Count / 2;
        }

        static Dictionary<long, Vector2> MergedPositions(Dictionary<long, Vector2> positions, Dictionary<long, long> parent, Func<long, long> root)
        {
            var result = new Dictionary<long, Vector2>(positions);
            var groups = new SortedDictionary<long, List<long>>();
            foreach (long n in parent.Keys)
            {
                long r = root(n);
                if (!groups.TryGetValue(r, out List<long> members)) groups[r] = members = new List<long>();
                members.Add(n);
            }

            foreach (KeyValuePair<long, List<long>> group in groups)
            {
                group.Value.Sort();
                Vector2 sum = Vector2.Zero;
                foreach (long n in group.Value) sum += positions[n];
                result[group.Key] = sum / group.Value.Count;
            }

            return result;
        }

        static float LineLength(Edge edge, Dictionary<long, Vector2> positions, Func<long, long> root)
        {
            float length = 0f;
            for (int i = 1; i < edge.Nodes.Count; i++)
            {
                long a = i == 1 ? root(edge.Nodes[0]) : edge.Nodes[i - 1];
                long b = i == edge.Nodes.Count - 1 ? root(edge.Nodes[i]) : edge.Nodes[i];
                length += Vector2.Distance(positions[a], positions[b]);
            }

            return length;
        }

        /// <summary>Adds the parts of a run of nodes inside the rectangle as edges; a cut at the edge gets a node of its own.</summary>
        static void Clip(Way way, List<long> run, Dictionary<long, Vector2> positions, Vector2 min, Vector2 max, List<Edge> edges, ref long synthetic)
        {
            Edge edge = null;
            for (int i = 0; i < run.Count; i++)
            {
                Vector2 p = positions[run[i]];
                bool inside = Inside(p, min, max);
                if (i > 0)
                {
                    Vector2 q = positions[run[i - 1]];
                    bool wasInside = Inside(q, min, max);
                    if (wasInside != inside || (!inside && !wasInside))
                    {
                        if (ClipSegment(q, p, min, max, out float t0, out float t1))
                        {
                            if (!wasInside)
                            {
                                // Coming in: a new edge starts at the boundary.
                                long cut = synthetic--;
                                positions[cut] = Vector2.Lerp(q, p, t0);
                                edge = new Edge { Way = way };
                                edge.Nodes.Add(cut);
                            }

                            if (!inside)
                            {
                                long cut = synthetic--;
                                positions[cut] = Vector2.Lerp(q, p, t1);
                                edge.Nodes.Add(cut);
                                if (edge.Nodes.Count >= 2) edges.Add(edge);
                                edge = null;
                            }
                        }
                    }
                }

                if (inside)
                {
                    if (edge == null)
                    {
                        edge = new Edge { Way = way };
                    }

                    edge.Nodes.Add(run[i]);
                }
            }

            if (edge != null && edge.Nodes.Count >= 2) edges.Add(edge);
        }

        static bool Inside(Vector2 p, Vector2 min, Vector2 max) => p.X >= min.X && p.Y >= min.Y && p.X <= max.X && p.Y <= max.Y;

        /// <summary>Liang–Barsky: the part of q..p inside the rectangle, as fractions along it.</summary>
        static bool ClipSegment(Vector2 q, Vector2 p, Vector2 min, Vector2 max, out float t0, out float t1)
        {
            t0 = 0f;
            t1 = 1f;
            Vector2 d = p - q;
            float[] pp = { -d.X, d.X, -d.Y, d.Y };
            float[] qq = { q.X - min.X, max.X - q.X, q.Y - min.Y, max.Y - q.Y };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(pp[i]) < 1e-9f)
                {
                    if (qq[i] < 0f) return false;
                    continue;
                }

                float r = qq[i] / pp[i];
                if (pp[i] < 0f) t0 = Math.Max(t0, r);
                else t1 = Math.Min(t1, r);
                if (t0 > t1) return false;
            }

            return true;
        }

        // ---------------------------------------------------------------- lines

        static float Length(IReadOnlyList<Vector2> line)
        {
            float length = 0f;
            for (int i = 1; i < line.Count; i++) length += Vector2.Distance(line[i - 1], line[i]);
            return length;
        }

        /// <summary>Douglas–Peucker: drops points that stray less than the tolerance from the line.</summary>
        public static List<Vector2> Simplify(List<Vector2> line, float tolerance)
        {
            if (line.Count <= 2) return new List<Vector2>(line);
            var keep = new bool[line.Count];
            keep[0] = keep[line.Count - 1] = true;
            var stack = new Stack<(int, int)>();
            stack.Push((0, line.Count - 1));
            while (stack.Count > 0)
            {
                (int a, int b) = stack.Pop();
                float worst = 0f;
                int index = -1;
                for (int i = a + 1; i < b; i++)
                {
                    float d = DistanceToSegment(line[i], line[a], line[b]);
                    if (d > worst)
                    {
                        worst = d;
                        index = i;
                    }
                }

                if (index >= 0 && worst > tolerance)
                {
                    keep[index] = true;
                    stack.Push((a, index));
                    stack.Push((index, b));
                }
            }

            var result = new List<Vector2>();
            for (int i = 0; i < line.Count; i++)
            {
                if (keep[i]) result.Add(line[i]);
            }

            return result;
        }

        /// <summary>Drops inner points so no stretch is shorter than <paramref name="spacing"/>; the ends stay.</summary>
        public static Vector2[] Spaced(List<Vector2> line, float spacing)
        {
            var result = new List<Vector2> { line[0] };
            for (int i = 1; i < line.Count - 1; i++)
            {
                if (Vector2.Distance(result[result.Count - 1], line[i]) >= spacing) result.Add(line[i]);
            }

            Vector2 end = line[line.Count - 1];
            while (result.Count > 1 && Vector2.Distance(result[result.Count - 1], end) < spacing) result.RemoveAt(result.Count - 1);
            result.Add(end);
            return result.ToArray();
        }

        public static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lengthSq = ab.LengthSquared();
            float t = lengthSq < 1e-9f ? 0f : Math.Max(0f, Math.Min(1f, Vector2.Dot(p - a, ab) / lengthSq));
            return Vector2.Distance(p, a + ab * t);
        }

        // ---------------------------------------------------------------- levels

        /// <summary>
        /// A bridge that crosses a street on a lower level (without meeting it)
        /// is lifted over it, a tunnel that crosses one on a higher level sunk
        /// under it: its points take its level, and so do its end nodes, which
        /// the ramps leading to it then climb or descend to. Bridges over water
        /// alone, and tunnels through hills alone, stay at 0 and the road editor
        /// lays them as it would for the player.
        /// </summary>
        static void Levels(List<Edge> edges, out Dictionary<long, int> nodeLevels)
        {
            const float cell = 64f;
            var grid = new Dictionary<(int, int), List<(int edge, int segment)>>();
            for (int e = 0; e < edges.Count; e++)
            {
                Vector2[] line = edges[e].Line;
                for (int s = 1; s < line.Length; s++)
                {
                    Vector2 lo = Vector2.Min(line[s - 1], line[s]), hi = Vector2.Max(line[s - 1], line[s]);
                    for (int x = (int)Math.Floor(lo.X / cell); x <= (int)Math.Floor(hi.X / cell); x++)
                    for (int z = (int)Math.Floor(lo.Y / cell); z <= (int)Math.Floor(hi.Y / cell); z++)
                    {
                        if (!grid.TryGetValue((x, z), out List<(int, int)> list)) grid[(x, z)] = list = new List<(int, int)>();
                        list.Add((e, s));
                    }
                }
            }

            for (int e = 0; e < edges.Count; e++)
            {
                Edge edge = edges[e];
                if (edge.Level == 0) continue;
                Vector2[] line = edge.Line;
                for (int s = 1; s < line.Length && !edge.Lifts; s++)
                {
                    Vector2 lo = Vector2.Min(line[s - 1], line[s]), hi = Vector2.Max(line[s - 1], line[s]);
                    for (int x = (int)Math.Floor(lo.X / cell); x <= (int)Math.Floor(hi.X / cell) && !edge.Lifts; x++)
                    for (int z = (int)Math.Floor(lo.Y / cell); z <= (int)Math.Floor(hi.Y / cell) && !edge.Lifts; z++)
                    {
                        if (!grid.TryGetValue((x, z), out List<(int edge, int segment)> list)) continue;
                        foreach ((int other, int segment) in list)
                        {
                            Edge o = edges[other];
                            if (other == e || SharesNode(edge, o)) continue;
                            bool differs = edge.Level > 0 ? o.Level < edge.Level : o.Level > edge.Level;
                            if (!differs) continue;
                            if (Crosses(line[s - 1], line[s], o.Line[segment - 1], o.Line[segment]))
                            {
                                edge.Lifts = true;
                                break;
                            }
                        }
                    }
                }
            }

            nodeLevels = new Dictionary<long, int>();
            foreach (Edge edge in edges)
            {
                if (!edge.Lifts) continue;
                foreach (long n in new[] { edge.Nodes[0], edge.Nodes[edge.Nodes.Count - 1] })
                {
                    nodeLevels.TryGetValue(n, out int old);
                    int level = edge.Level;
                    // Up wins over level ground, the highest over lower; a node both up and down stays level.
                    if (old == 0) nodeLevels[n] = level;
                    else if (Math.Sign(old) != Math.Sign(level)) nodeLevels[n] = 0;
                    else nodeLevels[n] = Math.Abs(level) > Math.Abs(old) ? level : old;
                }
            }
        }

        static bool SharesNode(Edge a, Edge b)
        {
            long a0 = a.Nodes[0], a1 = a.Nodes[a.Nodes.Count - 1], b0 = b.Nodes[0], b1 = b.Nodes[b.Nodes.Count - 1];
            return a0 == b0 || a0 == b1 || a1 == b0 || a1 == b1;
        }

        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

        /// <summary>Whether two segments cross away from their ends.</summary>
        public static bool Crosses(Vector2 p, Vector2 p2, Vector2 q, Vector2 q2)
        {
            Vector2 r = p2 - p, s = q2 - q;
            float denominator = Cross(r, s);
            if (Math.Abs(denominator) < 1e-9f) return false;
            float t = Cross(q - p, s) / denominator, u = Cross(q - p, r) / denominator;
            const float margin = 1e-3f;
            return t > margin && t < 1f - margin && u > margin && u < 1f - margin;
        }

        // ---------------------------------------------------------------- curves

        /// <summary>
        /// Fits the edge's line with as few cubic curves as stay within the
        /// tolerance, each with the line's direction at its ends, so the street
        /// runs on smoothly from one curve to the next.
        /// </summary>
        void Fit(Edge edge, int index, Dictionary<long, int> nodeLevels)
        {
            Vector2[] line = edge.Line;
            int n = line.Length;
            var tangents = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                Vector2 d = i == 0 ? line[1] - line[0] : i == n - 1 ? line[n - 1] - line[n - 2] : line[i + 1] - line[i - 1];
                tangents[i] = d.LengthSquared() > 1e-9f ? Vector2.Normalize(d) : Vector2.UnitX;
            }

            var along = new float[n];
            for (int i = 1; i < n; i++) along[i] = along[i - 1] + Vector2.Distance(line[i - 1], line[i]);

            nodeLevels.TryGetValue(edge.Nodes[0], out int startLevel);
            nodeLevels.TryGetValue(edge.Nodes[edge.Nodes.Count - 1], out int endLevel);
            int inner = edge.Lifts ? edge.Level : 0;
            int start = 0, piece = 0;
            while (start < n - 1)
            {
                int end = start + 1;
                while (end + 1 < n && Fits(line, tangents, start, end + 1)) end++;
                Vector2 a = line[start], d = line[end];
                float third = Vector2.Distance(a, d) / 3f;
                var points = new Vector2[end - start + 1];
                Array.Copy(line, start, points, 0, points.Length);
                Pieces.Add(new OsmStreetPiece
                {
                    WayId = edge.Way.Id,
                    Edge = index,
                    Index = piece++,
                    Profile = edge.Way.Profile,
                    A = a,
                    B = a + tangents[start] * third,
                    C = d - tangents[end] * third,
                    D = d,
                    Points = points,
                    StartLevel = start == 0 ? startLevel : inner,
                    EndLevel = end == n - 1 ? endLevel : inner,
                    Bridge = edge.Way.Profile.Bridge,
                    Tunnel = edge.Way.Profile.Tunnel,
                    Lifted = edge.Lifts,
                    EdgeStart = line[0],
                    EdgeStartLevel = startLevel,
                    EdgeEndLevel = endLevel,
                    EdgeEnd = line[n - 1],
                    EdgeLength = along[n - 1],
                    StartAlong = along[start],
                    EndAlong = along[end],
                    StartControl = start == 0 ? edge.StartControl : OsmStreetControl.None,
                    EndControl = end == n - 1 ? edge.EndControl : OsmStreetControl.None,
                });
                start = end;
            }
        }

        static bool Fits(Vector2[] line, Vector2[] tangents, int start, int end)
        {
            Vector2 a = line[start], d = line[end];
            float chord = Vector2.Distance(a, d);
            if (chord > MaxPiece) return false;
            // At most 45 degrees of turn per curve.
            if (Vector2.Dot(tangents[start], tangents[end]) < 0.7071f) return false;
            Vector2 b = a + tangents[start] * chord / 3f, c = d - tangents[end] * chord / 3f;
            const int samples = 24;
            var curve = new Vector2[samples + 1];
            for (int i = 0; i <= samples; i++) curve[i] = Bezier(a, b, c, d, i / (float)samples);

            // Every point of the line near the curve, and the curve near the line.
            for (int i = start + 1; i < end; i++)
            {
                if (DistanceToPolyline(line[i], curve, 0, samples) > Tolerance) return false;
            }

            for (int i = 1; i < samples; i++)
            {
                if (DistanceToPolyline(curve[i], line, start, end) > Tolerance) return false;
            }

            return true;
        }

        static float DistanceToPolyline(Vector2 p, Vector2[] line, int from, int to)
        {
            float best = float.MaxValue;
            for (int i = from + 1; i <= to; i++) best = Math.Min(best, DistanceToSegment(p, line[i - 1], line[i]));
            return best;
        }

        public static Vector2 Bezier(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
        {
            float u = 1f - t;
            return u * u * u * a + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * d;
        }
    }
}
