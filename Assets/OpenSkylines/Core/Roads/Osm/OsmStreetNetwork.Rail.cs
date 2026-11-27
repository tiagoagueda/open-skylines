using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads.Osm
{
    /// <summary>
    /// Railways from OpenStreetMap (issue #206), read and laid with the streets
    /// so bridges, tunnels and level crossings between them work out as they
    /// do between streets: each railway way becomes a piece whose profile
    /// carries its formation from <see cref="OsmRail"/> (kind, gauge, power,
    /// speed). OSM draws each track as its own way, so ways of the same line
    /// running side by side are laid as one line of several tracks.
    /// </summary>
    public sealed partial class OsmStreetNetwork
    {
        /// <summary>The railways of a map, downloaded beside its streets and merged into <see cref="FileName"/>.</summary>
        public static string RailOverpassQuery(double west, double south, double east, double north)
        {
            string box = string.Format(CultureInfo.InvariantCulture, "({0:0.#####},{1:0.#####},{2:0.#####},{3:0.#####})", south, west, north, east);
            return "[timeout:300];(way[\"railway\"~\"^(rail|light_rail|subway|narrow_gauge)$\"]" + box + ";);out geom;";
        }

        /// <summary>Cache file of the railways of the square whose south-west corner is given (same grid as streets).</summary>
        public static string RailTileFileName(double west, double south) =>
            string.Format(CultureInfo.InvariantCulture, "railways_{0:0.000}_{1:0.000}_{2:0.###}.osm", west, south, TileDegrees);

        /// <summary>Railway ways read as railways, and parallel tracks folded into another way's line.</summary>
        public int RailWays;
        public int MergedTracks;

        /// <summary>Rules railways are composed by: null for the rules in force.</summary>
        RailRules m_RailRules;

        RailRules RailRulesInUse => m_RailRules ?? RailRules.Current;

        /// <summary>
        /// The profile of a railway way, or null when it is not one this game
        /// lays (see <see cref="OsmRail.Section"/>), when railways are not
        /// wanted, or for crossovers and yards: the tracks of a line are laid
        /// as one formation, and a yard's fan of sidings is too dense for it.
        /// </summary>
        public static OsmStreetProfile RailProfile(IReadOnlyDictionary<string, string> tags, OsmStreetOptions options = null)
        {
            if (options != null && !options.Railways) return null;
            if (tags.TryGetValue("service", out string service) && (service == "crossover" || service == "yard")) return null;
            if (tags.TryGetValue("area", out string area) && area == "yes") return null;
            RailCrossSection rail = OsmRail.Section(tags, options?.RailRules ?? RailRules.Current);
            if (rail == null) return null;
            tags.TryGetValue("bridge", out string bridge);
            tags.TryGetValue("tunnel", out string tunnel);
            tags.TryGetValue("name", out string name);
            var profile = new OsmStreetProfile
            {
                Highway = "railway",
                Class = RoadClass.Rural,
                SpeedLimit = rail.SpeedLimit,
                Name = name,
                Bridge = IsOn(bridge),
                Tunnel = IsOn(tunnel),
                Rail = rail,
            };
            if (tags.TryGetValue("layer", out string layerText) &&
                int.TryParse(layerText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int layer))
            {
                profile.Layer = Math.Max(-5, Math.Min(5, layer));
            }

            return profile;
        }

        static bool IsOn(string value) => value != null && value != "no" && value != "false";

        /// <summary>A railway profile with another number of tracks, keeping its kind, gauge, power and speed.</summary>
        static OsmStreetProfile WithTracks(OsmStreetProfile profile, int tracks, RailRules rules)
        {
            RailCrossSection r = profile.Rail;
            RailCrossSection rail = RailPresets.Compose(r.Kind, Math.Max(1, Math.Min(4, tracks)), r.Electrification, rules, r.GaugeMm, r.SecondGaugeMm, r.Power);
            rail.SpeedLimit = r.SpeedLimit;
            return new OsmStreetProfile
            {
                Highway = profile.Highway,
                Class = profile.Class,
                SpeedLimit = profile.SpeedLimit,
                Name = profile.Name,
                Bridge = profile.Bridge,
                Tunnel = profile.Tunnel,
                Layer = profile.Layer,
                LeftHandTraffic = profile.LeftHandTraffic,
                Rail = rail,
            };
        }

        /// <summary>Whether two railways may be laid as tracks of one formation.</summary>
        static bool SameLine(OsmStreetProfile a, OsmStreetProfile b)
        {
            RailCrossSection x = a.Rail, y = b.Rail;
            return x.Kind == y.Kind && x.Electrification == y.Electrification && x.Power == y.Power &&
                   x.GaugeMm == y.GaugeMm && x.SecondGaugeMm == y.SecondGaugeMm && a.Level == b.Level;
        }

        static float TrackSpacing(RailCrossSection rail)
        {
            foreach (RailStrip strip in rail.Strips)
            {
                if (strip.IsTrack) return strip.Width;
            }

            return 4.5f;
        }

        /// <summary>Most a track may stray from its neighbour's line, in track spacings, to be laid as part of it.</summary>
        const float AlongsideSpacings = 1.6f;

        /// <summary>Share of a way that must run beside another for it to be one of its tracks.</summary>
        const float AlongsideShare = 0.8f;

        /// <summary>How far apart the points tested along a track are, metres.</summary>
        const float SampleStep = 10f;

        sealed class Track
        {
            public Way Way;
            public Vector2[] Line;
            public float Length;
            public Vector2 Min, Max;
            public bool Done;
        }

        /// <summary>
        /// Folds railway ways that run beside a longer one of the same line
        /// (kind, gauge, power, level) into it. Taking the longest first, each
        /// way that lies along it for most of its length is absorbed: when the
        /// longer one in turn lies along the absorbed ones for most of its own,
        /// they are its other tracks (its track count grows to at most four,
        /// and its line moves to the middle of them); otherwise the shorter way
        /// is a loop, siding or crossover beside it and is left out. Nodes other
        /// ways use on an absorbed way (a branch, a level crossing) are moved
        /// onto the line it joins, so they stay joined.
        /// </summary>
        void MergeParallelTracks(List<Way> ways, Dictionary<long, Vector2> positions)
        {
            var tracks = new List<Track>();
            foreach (Way way in ways)
            {
                if (way.Profile?.Rail == null) continue;
                var line = new List<Vector2>();
                foreach (long n in way.Nodes)
                {
                    if (positions.TryGetValue(n, out Vector2 p)) line.Add(p);
                }

                if (line.Count < 2) continue;
                RailWays++;
                Vector2[] points = line.ToArray();
                var track = new Track { Way = way, Line = points, Length = Length(points), Min = points[0], Max = points[0] };
                foreach (Vector2 p in points)
                {
                    track.Min = Vector2.Min(track.Min, p);
                    track.Max = Vector2.Max(track.Max, p);
                }

                tracks.Add(track);
            }

            if (tracks.Count < 2) return;

            // Longest first; equal lengths by id, so the result does not depend on the order of ways.
            tracks.Sort((x, y) =>
            {
                int c = y.Length.CompareTo(x.Length);
                return c != 0 ? c : x.Way.Id.CompareTo(y.Way.Id);
            });

            // The ways each railway node is on, to tell which nodes of an absorbed way others need.
            var users = new Dictionary<long, List<Way>>();
            foreach (Track track in tracks)
            {
                foreach (long n in track.Way.Nodes) users[n] = null;
            }

            foreach (Way way in ways)
            {
                foreach (long n in way.Nodes)
                {
                    if (!users.TryGetValue(n, out List<Way> list)) continue;
                    if (list == null) users[n] = list = new List<Way>();
                    if (!list.Contains(way)) list.Add(way);
                }
            }

            var dropped = new HashSet<Way>();
            var remap = new Dictionary<long, long>();
            foreach (Track main in tracks)
            {
                if (main.Done) continue;
                main.Done = true;
                float reach = AlongsideSpacings * TrackSpacing(main.Way.Profile.Rail);
                var partners = new List<Track>();
                foreach (Track other in tracks)
                {
                    if (other.Done || !SameLine(main.Way.Profile, other.Way.Profile)) continue;
                    if (other.Min.X > main.Max.X + reach || other.Max.X < main.Min.X - reach ||
                        other.Min.Y > main.Max.Y + reach || other.Max.Y < main.Min.Y - reach) continue;
                    if (ShareAlongside(other.Line, main.Line, reach) < AlongsideShare) continue;
                    partners.Add(other);
                }

                if (partners.Count == 0) continue;

                // How many tracks lie beside the main one, at each point along it: the most usual count is added.
                var counts = new Dictionary<int, int>();
                foreach (Vector2 p in Samples(main.Line))
                {
                    int beside = 0;
                    foreach (Track partner in partners)
                    {
                        if (Beside(p, Direction(main.Line, p), partner.Line, reach, out _)) beside += partner.Way.Profile.Rail.TrackCount;
                    }

                    counts.TryGetValue(beside, out int seen);
                    counts[beside] = seen + 1;
                }

                int extra = 0, best = -1;
                foreach (KeyValuePair<int, int> pair in counts)
                {
                    if (pair.Value > best || (pair.Value == best && pair.Key < extra))
                    {
                        best = pair.Value;
                        extra = pair.Key;
                    }
                }

                int own = main.Way.Profile.Rail.TrackCount;
                if (extra > 0)
                {
                    // Its line to the middle of the tracks beside it, each track weighing the same.
                    var moved = new Dictionary<long, Vector2>();
                    foreach (long n in main.Way.Nodes)
                    {
                        if (moved.ContainsKey(n) || !positions.TryGetValue(n, out Vector2 p)) continue;
                        Vector2 sum = p * own;
                        int weight = own;
                        Vector2 direction = Direction(main.Line, p);
                        foreach (Track partner in partners)
                        {
                            if (!Beside(p, direction, partner.Line, reach, out Vector2 near)) continue;
                            int t = partner.Way.Profile.Rail.TrackCount;
                            sum += near * t;
                            weight += t;
                        }

                        moved[n] = sum / weight;
                    }

                    foreach (KeyValuePair<long, Vector2> pair in moved) positions[pair.Key] = pair.Value;
                    main.Way.Profile = WithTracks(main.Way.Profile, own + extra, RailRulesInUse);
                }

                foreach (Track partner in partners)
                {
                    partner.Done = true;
                    dropped.Add(partner.Way);
                    MergedTracks++;
                }

                // Nodes of absorbed ways that other ways use join the main line where they come closest to it.
                var mainNodes = new HashSet<long>(main.Way.Nodes);
                foreach (Track partner in partners)
                {
                    foreach (long n in partner.Way.Nodes)
                    {
                        if (mainNodes.Contains(n) || remap.ContainsKey(n) || !UsedElsewhere(users[n], dropped)) continue;
                        if (!positions.TryGetValue(n, out Vector2 p)) continue;
                        if (!Nearest(main.Way.Nodes, positions, p, out int segment, out Vector2 q) || Vector2.Distance(p, q) > reach) continue;
                        long a = main.Way.Nodes[segment], b = main.Way.Nodes[segment + 1];
                        if (Vector2.Distance(q, positions[a]) < 0.5f) remap[n] = a;
                        else if (Vector2.Distance(q, positions[b]) < 0.5f) remap[n] = b;
                        else
                        {
                            main.Way.Nodes.Insert(segment + 1, n);
                            positions[n] = q;
                        }

                        mainNodes.Add(n);
                    }
                }
            }

            if (dropped.Count == 0) return;
            ways.RemoveAll(w => dropped.Contains(w));
            if (remap.Count == 0) return;
            foreach (Way way in ways)
            {
                for (int i = 0; i < way.Nodes.Count; i++)
                {
                    if (remap.TryGetValue(way.Nodes[i], out long to)) way.Nodes[i] = to;
                }
            }
        }

        static bool UsedElsewhere(List<Way> users, HashSet<Way> dropped)
        {
            foreach (Way way in users)
            {
                if (!dropped.Contains(way)) return true;
            }

            return false;
        }

        /// <summary>Points along a line, at its corners and about every <see cref="SampleStep"/> metres between.</summary>
        static IEnumerable<Vector2> Samples(Vector2[] line)
        {
            yield return line[0];
            for (int i = 1; i < line.Length; i++)
            {
                float length = Vector2.Distance(line[i - 1], line[i]);
                int steps = Math.Max(1, (int)Math.Ceiling(length / SampleStep));
                for (int s = 1; s <= steps; s++) yield return Vector2.Lerp(line[i - 1], line[i], s / (float)steps);
            }
        }

        /// <summary>Share of a line's points that have another line beside them, running the same way (either direction).</summary>
        static float ShareAlongside(Vector2[] line, Vector2[] other, float reach)
        {
            int total = 0, beside = 0;
            foreach (Vector2 p in Samples(line))
            {
                total++;
                if (Beside(p, Direction(line, p), other, reach, out _)) beside++;
            }

            return total == 0 ? 0f : beside / (float)total;
        }

        /// <summary>Whether a line passes within reach of a point, running within about 20 degrees of a direction; and its nearest point.</summary>
        static bool Beside(Vector2 p, Vector2 direction, Vector2[] line, float reach, out Vector2 nearest)
        {
            nearest = p;
            float best = float.MaxValue;
            int segment = -1;
            for (int i = 1; i < line.Length; i++)
            {
                Vector2 q = Closest(p, line[i - 1], line[i]);
                float d = Vector2.Distance(p, q);
                if (d < best)
                {
                    best = d;
                    nearest = q;
                    segment = i;
                }
            }

            if (segment < 0 || best > reach) return false;
            Vector2 run = line[segment] - line[segment - 1];
            if (run.LengthSquared() < 1e-9f) return true;
            return Math.Abs(Vector2.Dot(Vector2.Normalize(run), direction)) >= 0.94f;
        }

        /// <summary>The direction of a line at the segment nearest a point.</summary>
        static Vector2 Direction(Vector2[] line, Vector2 p)
        {
            float best = float.MaxValue;
            Vector2 direction = Vector2.UnitX;
            for (int i = 1; i < line.Length; i++)
            {
                float d = DistanceToSegment(p, line[i - 1], line[i]);
                Vector2 run = line[i] - line[i - 1];
                if (d < best && run.LengthSquared() > 1e-9f)
                {
                    best = d;
                    direction = Vector2.Normalize(run);
                }
            }

            return direction;
        }

        static bool Nearest(List<long> nodes, Dictionary<long, Vector2> positions, Vector2 p, out int segment, out Vector2 nearest)
        {
            segment = -1;
            nearest = p;
            float best = float.MaxValue;
            for (int i = 1; i < nodes.Count; i++)
            {
                if (!positions.TryGetValue(nodes[i - 1], out Vector2 a) || !positions.TryGetValue(nodes[i], out Vector2 b)) continue;
                Vector2 q = Closest(p, a, b);
                float d = Vector2.Distance(p, q);
                if (d < best)
                {
                    best = d;
                    nearest = q;
                    segment = i - 1;
                }
            }

            return segment >= 0;
        }

        static Vector2 Closest(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lengthSq = ab.LengthSquared();
            float t = lengthSq < 1e-9f ? 0f : Math.Max(0f, Math.Min(1f, Vector2.Dot(p - a, ab) / lengthSq));
            return a + ab * t;
        }
    }
}
