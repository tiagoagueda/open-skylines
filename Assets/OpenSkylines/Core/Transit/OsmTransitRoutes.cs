using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Reads OpenStreetMap public transport route relations (issue #186) into
    /// real lines: each <c>type=route</c> relation of a mode the game knows
    /// (<see cref="RealLines.ModeOfOsm"/>) with its stops in order, the
    /// members with a stop role (<c>stop</c>, <c>stop_entry_only</c>...), else
    /// its platforms, else (old-style routes) the member nodes tagged as stops;
    /// its number (<c>ref</c>), name, colour and <c>interval</c>, taken from
    /// its <c>route_master</c> when it has none of its own; a loop when it is
    /// a <c>roundtrip</c> or ends where it began. OSM draws a relation per
    /// direction: <see cref="RealLines.Plan"/> keeps one of each line, the one
    /// with the most stops, as they are read in that order. Reads Overpass
    /// "out body" (member nodes listed after) and "out geom" (positions on the
    /// members). Free of Unity.
    /// </summary>
    public static class OsmTransitRoutes
    {
        public const string Attribution = "Lines and stops: (c) OpenStreetMap contributors, ODbL 1.0.";

        /// <summary>The routes of a map, kept in its folder beside map.json.</summary>
        public const string FileName = "transit.osm";

        /// <summary>
        /// The Overpass query for the route relations that run through a
        /// rectangle (west, south, east, north), their route masters and their
        /// member nodes (stops and platforms, with their tags).
        /// </summary>
        public static string OverpassQuery(double west, double south, double east, double north)
        {
            string box = string.Format(CultureInfo.InvariantCulture, "({0:0.#####},{1:0.#####},{2:0.#####},{3:0.#####})", south, west, north, east);
            return "[timeout:300];" +
                   "relation[\"type\"=\"route\"][\"route\"~\"^(bus|trolleybus|coach|tram|light_rail|subway|train|ferry)$\"]" + box + "->.r;" +
                   ".r out body;rel(br.r)[\"type\"=\"route_master\"];out body;node(r.r);out;";
        }

        /// <summary>Cache file name of the routes of a rectangle.</summary>
        public static string CacheFileName(double west, double south, double east, double north) =>
            string.Format(CultureInfo.InvariantCulture, "transit_{0:0.0000}_{1:0.0000}_{2:0.0000}_{3:0.0000}.osm", west, south, east, north);

        public static List<RealLine> Load(string path)
        {
            using FileStream stream = File.OpenRead(path);
            return Read(stream);
        }

        sealed class Member
        {
            public string Type, Role;
            public long Ref;
            public double Lat = double.NaN, Lon = double.NaN;
        }

        sealed class Relation
        {
            public long Id;
            public readonly Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly List<Member> Members = new List<Member>();
        }

        sealed class Node
        {
            public double Lat, Lon;
            public Dictionary<string, string> Tags;
        }

        public static List<RealLine> Read(Stream stream)
        {
            var relations = new List<Relation>();
            var nodes = new Dictionary<long, Node>();
            using (XmlReader xml = XmlReader.Create(stream, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore }))
            {
                Relation relation = null;
                Node node = null;
                while (xml.Read())
                {
                    if (xml.NodeType == XmlNodeType.Element)
                    {
                        switch (xml.Name)
                        {
                            case "node":
                                node = null;
                                if (TryLong(xml.GetAttribute("id"), out long nodeId) && TryLonLat(xml, out double lon, out double lat))
                                {
                                    nodes[nodeId] = node = new Node { Lat = lat, Lon = lon };
                                    if (xml.IsEmptyElement) node = null;
                                }

                                break;
                            case "relation":
                                relation = new Relation();
                                TryLong(xml.GetAttribute("id"), out relation.Id);
                                relations.Add(relation);
                                if (xml.IsEmptyElement) relation = null;
                                break;
                            case "member" when relation != null:
                                var member = new Member { Type = xml.GetAttribute("type"), Role = xml.GetAttribute("role") ?? string.Empty };
                                TryLong(xml.GetAttribute("ref"), out member.Ref);
                                if (TryLonLat(xml, out double mLon, out double mLat))
                                {
                                    member.Lat = mLat;
                                    member.Lon = mLon;
                                }

                                relation.Members.Add(member);
                                break;
                            case "tag":
                                string k = xml.GetAttribute("k");
                                if (k == null) break;
                                if (relation != null) relation.Tags[k] = xml.GetAttribute("v") ?? string.Empty;
                                else if (node != null) (node.Tags ??= new Dictionary<string, string>(StringComparer.Ordinal))[k] = xml.GetAttribute("v") ?? string.Empty;
                                break;
                        }
                    }
                    else if (xml.NodeType == XmlNodeType.EndElement)
                    {
                        if (xml.Name == "relation") relation = null;
                        else if (xml.Name == "node") node = null;
                    }
                }
            }

            // Route masters: what their routes leave out.
            var masters = new Dictionary<long, Relation>();
            foreach (Relation r in relations)
            {
                if (Tag(r.Tags, "type") != "route_master") continue;
                foreach (Member m in r.Members)
                {
                    if (m.Type == "relation" && !masters.ContainsKey(m.Ref)) masters[m.Ref] = r;
                }
            }

            var lines = new List<(RealLine line, long id)>();
            var seen = new HashSet<long>();
            foreach (Relation r in relations)
            {
                if (Tag(r.Tags, "type") != "route" || !seen.Add(r.Id)) continue;
                masters.TryGetValue(r.Id, out Relation master);
                string Get(string key) => Tag(r.Tags, key) ?? (master != null ? Tag(master.Tags, key) : null);
                TransitMode? mode = RealLines.ModeOfOsm(Tag(r.Tags, "route"), Get("service"), Get("highspeed"));
                if (mode == null) continue;
                var line = new RealLine
                {
                    Source = "osm",
                    Id = r.Id.ToString(CultureInfo.InvariantCulture),
                    Label = Get("ref") ?? Get("name"),
                    Name = Get("name"),
                    Mode = mode.Value,
                    Colour = RealLines.ParseColour(Get("colour")),
                };
                int interval = RealLines.ParseInterval(Get("interval"));
                line.PeakMinutes = line.OffPeakMinutes = interval;
                AddStops(line, r, nodes);
                if (line.Stops.Count > 2 && line.Stops[0].Id == line.Stops[line.Stops.Count - 1].Id)
                {
                    line.Stops.RemoveAt(line.Stops.Count - 1);
                    line.Shape = LineShape.Loop;
                }
                else if (Get("roundtrip") == "yes")
                {
                    line.Shape = LineShape.Loop;
                }

                if (line.Stops.Count >= 2) lines.Add((line, r.Id));
            }

            // Each line's direction with the most stops first, so it is the one kept.
            lines.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(a.line.Label ?? string.Empty, b.line.Label ?? string.Empty);
                if (c == 0) c = a.line.Mode.CompareTo(b.line.Mode);
                if (c == 0) c = b.line.Stops.Count.CompareTo(a.line.Stops.Count);
                return c != 0 ? c : a.id.CompareTo(b.id);
            });
            var result = new List<RealLine>(lines.Count);
            foreach (var (line, _) in lines) result.Add(line);
            return result;
        }

        static void AddStops(RealLine line, Relation r, Dictionary<long, Node> nodes)
        {
            // Stop positions first, else platforms, else (old-style routes) member nodes tagged as stops.
            for (int pass = 0; pass < 3 && line.Stops.Count == 0; pass++)
            {
                foreach (Member m in r.Members)
                {
                    if (m.Type != "node") continue;
                    nodes.TryGetValue(m.Ref, out Node node);
                    bool take = pass switch
                    {
                        0 => IsStopRole(m.Role),
                        1 => m.Role.StartsWith("platform", StringComparison.Ordinal),
                        _ => node?.Tags != null && IsStopNode(node.Tags),
                    };
                    if (!take) continue;
                    double lat = node?.Lat ?? m.Lat, lon = node?.Lon ?? m.Lon;
                    if (double.IsNaN(lat) || double.IsNaN(lon)) continue;
                    string id = m.Ref.ToString(CultureInfo.InvariantCulture);
                    if (line.Stops.Count > 0 && line.Stops[line.Stops.Count - 1].Id == id) continue;
                    line.Stops.Add(new RealStop { Id = id, Name = node?.Tags != null ? Tag(node.Tags, "name") : null, Latitude = lat, Longitude = lon });
                }
            }
        }

        static bool IsStopRole(string role) =>
            role.StartsWith("stop", StringComparison.Ordinal) || role.EndsWith("_stop", StringComparison.Ordinal);

        static bool IsStopNode(Dictionary<string, string> tags) =>
            Tag(tags, "public_transport") is "stop_position" or "platform" ||
            Tag(tags, "highway") == "bus_stop" ||
            Tag(tags, "railway") is "station" or "halt" or "tram_stop" or "stop";

        static string Tag(Dictionary<string, string> tags, string key) =>
            tags.TryGetValue(key, out string v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        static bool TryLong(string text, out long value) =>
            long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

        static bool TryLonLat(XmlReader xml, out double lon, out double lat)
        {
            lat = lon = 0;
            return double.TryParse(xml.GetAttribute("lat"), NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
                   double.TryParse(xml.GetAttribute("lon"), NumberStyles.Float, CultureInfo.InvariantCulture, out lon);
        }
    }
}
