using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads.Osm
{
    /// <summary>What an OSM node says the street does there (issue #566): traffic signals, a pedestrian crossing.</summary>
    [Flags]
    public enum OsmStreetControl : byte
    {
        None = 0,

        /// <summary>Traffic signals (<c>highway=traffic_signals</c>, or a crossing with <c>crossing=traffic_signals</c>).</summary>
        Signals = 1,

        /// <summary>A marked crossing (a zebra): drivers give way to people on it.</summary>
        MarkedCrossing = 2,

        /// <summary>An unmarked crossing: people may cross, with no priority.</summary>
        UnmarkedCrossing = 4,
    }

    /// <summary>
    /// The importer's street rules beyond one way's tags (issue #566): the
    /// signals and crossings on OSM nodes, tram ways running along streets,
    /// a way's <c>placement</c>, and dual carriageways drawn as two one-way
    /// ways merged into one divided street.
    /// </summary>
    public sealed partial class OsmStreetNetwork
    {
        /// <summary>A crossing or signals this close to a junction (metres along the street) belong to it.</summary>
        public const float ControlReach = 25f;

        /// <summary>A tram way within this of a street's line for most of its length runs in that street, metres.</summary>
        public const float TramReach = 4f;

        /// <summary>The most two one-way carriageways' lines may lie apart to be merged into one street, metres.</summary>
        public const float DualCarriagewayGap = 30f;

        /// <summary>Share of each carriageway's nodes that must lie beside the other for a merge.</summary>
        public const float DualCarriagewayShare = 0.8f;

        /// <summary>One-way pairs merged into divided streets (issue #566).</summary>
        public int MergedCarriageways;

        /// <summary>Streets found to carry a tram way (issue #566).</summary>
        public int TramStreets;

        /// <summary>The control a node's tags give, <see cref="OsmStreetControl.None"/> for none.</summary>
        public static OsmStreetControl ControlOf(IReadOnlyDictionary<string, string> tags)
        {
            if (tags == null || !tags.TryGetValue("highway", out string highway)) return OsmStreetControl.None;
            tags.TryGetValue("crossing", out string crossing);
            tags.TryGetValue("crossing:markings", out string markings);
            if (highway == "traffic_signals") return OsmStreetControl.Signals;
            if (highway != "crossing") return OsmStreetControl.None;
            if (crossing == "traffic_signals") return OsmStreetControl.Signals;
            if (crossing == "unmarked" || markings == "no") return OsmStreetControl.UnmarkedCrossing;
            if (crossing == "no") return OsmStreetControl.None;
            return OsmStreetControl.MarkedCrossing; // zebra, marked, uncontrolled, or just highway=crossing
        }

        // ---------------------------------------------------------------- trams

        /// <summary>Marks the streets a tram way runs along (most of the street's nodes within <see cref="TramReach"/> of it).</summary>
        void MarkTrams(List<Way> ways, List<List<long>> trams, Dictionary<long, Vector2> positions)
        {
            if (trams == null || trams.Count == 0) return;
            var lines = new List<Vector2[]>();
            foreach (List<long> tram in trams)
            {
                var line = new List<Vector2>();
                foreach (long n in tram)
                {
                    if (positions.TryGetValue(n, out Vector2 p)) line.Add(p);
                }

                if (line.Count >= 2) lines.Add(line.ToArray());
            }

            foreach (Way way in ways)
            {
                if (way.Profile.Rail != null || way.Profile.Class == RoadClass.Footway || way.Profile.Class == RoadClass.Motorway || way.Profile.Tram) continue;
                List<Vector2> points = Points(way, positions);
                if (points.Count < 2) continue;
                foreach (Vector2[] line in lines)
                {
                    if (!BoxesMeet(points, line, TramReach)) continue;
                    int near = 0;
                    foreach (Vector2 p in points)
                    {
                        if (DistanceToPolyline(p, line, 0, line.Length - 1) <= TramReach) near++;
                    }

                    if (near >= points.Count * 0.6f)
                    {
                        way.Profile = Copy(way.Profile);
                        way.Profile.Tram = true;
                        TramStreets++;
                        break;
                    }
                }
            }
        }

        // ---------------------------------------------------------------- dual carriageways

        /// <summary>
        /// Merges dual carriageways (issue #566): two one-way ways of the same
        /// class (and name, when they have one) running opposite ways side by
        /// side, at most <see cref="DualCarriagewayGap"/> apart for most of their
        /// length, become one two-way street along their middle line with a
        /// median between its directions, as osm2streets does. Other ways that
        /// met the dropped carriageway meet the merged street at the same place
        /// along it (<see cref="JoinOnMerged"/>).
        /// Pairs are taken by way id, so the result does not depend on the order of ways.
        /// </summary>
        void MergeDualCarriageways(List<Way> ways, Dictionary<long, Vector2> positions)
        {
            var oneWays = new List<Way>();
            foreach (Way w in ways)
            {
                if (IsOneWayStreet(w.Profile) && Points(w, positions).Count >= 2) oneWays.Add(w);
            }

            if (oneWays.Count < 2) return;
            oneWays.Sort((a, b) => a.Id.CompareTo(b.Id));

            // A grid of the ways' boxes (grown by the gap), so each way is compared only with those near it.
            const float cell = 200f;
            var points = new List<Vector2>[oneWays.Count];
            var grid = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < oneWays.Count; i++)
            {
                points[i] = Points(oneWays[i], positions);
                Box(points[i], out Vector2 min, out Vector2 max);
                int x0 = (int)Math.Floor((min.X - DualCarriagewayGap) / cell), x1 = (int)Math.Floor((max.X + DualCarriagewayGap) / cell);
                int y0 = (int)Math.Floor((min.Y - DualCarriagewayGap) / cell), y1 = (int)Math.Floor((max.Y + DualCarriagewayGap) / cell);
                if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 4096) continue; // a way kilometres long is no carriageway to pair
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        if (!grid.TryGetValue((x, y), out List<int> list)) grid[(x, y)] = list = new List<int>();
                        list.Add(i);
                    }
            }

            var near = new Dictionary<int, SortedSet<int>>();
            foreach (List<int> list in grid.Values)
            {
                foreach (int i in list)
                {
                    if (!near.TryGetValue(i, out SortedSet<int> set)) near[i] = set = new SortedSet<int>();
                    foreach (int j in list) if (j > i) set.Add(j);
                }
            }

            // The ways at each node, so streets that met a dropped carriageway still join the merged one.
            var waysAt = new Dictionary<long, List<Way>>();
            foreach (Way w in ways)
            {
                foreach (long n in w.Nodes)
                {
                    if (!waysAt.TryGetValue(n, out List<Way> list)) waysAt[n] = list = new List<Way>();
                    if (!list.Contains(w)) list.Add(w);
                }
            }

            var used = new HashSet<long>();
            var remap = new Dictionary<long, long>();
            var dropped = new HashSet<Way>();
            for (int i = 0; i < oneWays.Count; i++)
            {
                Way a = oneWays[i];
                if (used.Contains(a.Id) || !near.TryGetValue(i, out SortedSet<int> candidates)) continue;
                List<Vector2> pa = points[i];
                foreach (int j in candidates)
                {
                    Way b = oneWays[j];
                    if (used.Contains(b.Id) || !Pairable(a.Profile, b.Profile)) continue;
                    List<Vector2> pb = points[j];
                    if (!BoxesMeet(pa, pb.ToArray(), DualCarriagewayGap)) continue;
                    if (!SideBySide(pa, pb, out bool bOnLeft, out float gap)) continue;
                    Merge(a, b, pa, pb, bOnLeft, gap, positions, remap, waysAt);
                    used.Add(a.Id);
                    used.Add(b.Id);
                    dropped.Add(b);
                    MergedCarriageways++;
                    break;
                }
            }

            if (dropped.Count == 0) return;
            ways.RemoveAll(dropped.Contains);
            foreach (Way w in ways)
            {
                for (int k = 0; k < w.Nodes.Count; k++)
                {
                    if (remap.TryGetValue(w.Nodes[k], out long to)) w.Nodes[k] = to;
                }

                // A way moved onto the same node twice in a row keeps it once.
                for (int k = w.Nodes.Count - 1; k > 0; k--)
                {
                    if (w.Nodes[k] == w.Nodes[k - 1]) w.Nodes.RemoveAt(k);
                }
            }
        }

        static bool IsOneWayStreet(OsmStreetProfile p)
        {
            if (p == null || p.Rail != null || p.Class == RoadClass.Footway || p.Highway == null || p.Highway.EndsWith("_link", StringComparison.Ordinal)) return false;
            int forward = 0, backward = 0;
            foreach (OsmLane lane in p.Lanes)
            {
                if (lane.Type != LaneType.Driving && lane.Type != LaneType.Bus) continue;
                if (lane.Direction == LaneDirection.Forward) forward++;
                else if (lane.Direction == LaneDirection.Backward) backward++;
            }

            return forward > 0 && backward == 0;
        }

        static bool Pairable(OsmStreetProfile a, OsmStreetProfile b) =>
            a.Class == b.Class && a.Level == b.Level && a.Bridge == b.Bridge && a.Tunnel == b.Tunnel &&
            string.Equals(a.Name ?? string.Empty, b.Name ?? string.Empty, StringComparison.Ordinal);

        /// <summary>
        /// Whether two one-way lines run opposite ways side by side: most of
        /// each one's points within the gap of the other, between 2 m and
        /// <see cref="DualCarriagewayGap"/> apart. Says on which side of
        /// <paramref name="a"/> (looking along it) <paramref name="b"/> lies,
        /// and their usual distance apart.
        /// </summary>
        static bool SideBySide(List<Vector2> a, List<Vector2> b, out bool bOnLeft, out float gap)
        {
            bOnLeft = false;
            gap = 0f;
            Vector2 da = a[a.Count - 1] - a[0], db = b[b.Count - 1] - b[0];
            if (da.LengthSquared() < 1f || db.LengthSquared() < 1f) return false;
            if (Vector2.Dot(Vector2.Normalize(da), Vector2.Normalize(db)) > -0.8f) return false; // not opposite ways
            Vector2[] la = a.ToArray(), lb = b.ToArray();
            if (Share(a, lb, out float gapA) < DualCarriagewayShare || Share(b, la, out float gapB) < DualCarriagewayShare) return false;
            gap = (gapA + gapB) * 0.5f;
            if (gap < 2f) return false;
            Vector2 ma = Mid(a), mb = Mid(b);
            bOnLeft = da.X * (mb.Y - ma.Y) - da.Y * (mb.X - ma.X) > 0f;
            return true;
        }

        /// <summary>The share of points within the gap of a line, and their mean distance to it.</summary>
        static float Share(List<Vector2> points, Vector2[] line, out float meanGap)
        {
            int near = 0;
            float sum = 0f;
            foreach (Vector2 p in points)
            {
                float d = DistanceToPolyline(p, line, 0, line.Length - 1);
                if (d > DualCarriagewayGap) continue;
                near++;
                sum += d;
            }

            meanGap = near > 0 ? sum / near : 0f;
            return near / (float)points.Count;
        }

        void Merge(Way a, Way b, List<Vector2> pa, List<Vector2> pb, bool bOnLeft, float gap, Dictionary<long, Vector2> positions, Dictionary<long, long> remap,
            Dictionary<long, List<Way>> waysAt)
        {
            OsmStreetProfile pA = a.Profile, pB = b.Profile;
            var merged = Copy(pA);
            merged.Lanes.Clear();
            float median = Math.Max(0.8f, Math.Min(20f, gap - (pA.TotalWidth + pB.TotalWidth) * 0.5f));
            // b's lanes seen along a: in the opposite order, running backward.
            var reversed = new List<OsmLane>();
            for (int k = pB.Lanes.Count - 1; k >= 0; k--)
            {
                OsmLane l = pB.Lanes[k];
                l.Direction = l.Direction == LaneDirection.Forward ? LaneDirection.Backward : l.Direction == LaneDirection.Backward ? LaneDirection.Forward : l.Direction;
                reversed.Add(l);
            }

            var middle = new OsmLane(LaneType.Median, LaneDirection.Both, median, median >= 2f ? Surface.Grass : Surface.Concrete);
            if (bOnLeft)
            {
                merged.Lanes.AddRange(reversed);
                merged.Lanes.Add(middle);
                merged.Lanes.AddRange(pA.Lanes);
            }
            else
            {
                merged.Lanes.AddRange(pA.Lanes);
                merged.Lanes.Add(middle);
                merged.Lanes.AddRange(reversed);
            }

            merged.SpeedLimit = Math.Max(pA.SpeedLimit, pB.SpeedLimit);
            merged.Tram = pA.Tram || pB.Tram;
            merged.PlacementOffset = 0f;
            a.Profile = merged;

            // The middle line: each of a's nodes moves half way to b.
            Vector2[] lb = pb.ToArray();
            var moved = new Dictionary<long, Vector2>();
            foreach (long n in a.Nodes)
            {
                if (moved.ContainsKey(n) || !positions.TryGetValue(n, out Vector2 p)) continue;
                moved[n] = (p + ClosestOnPolyline(p, lb)) * 0.5f;
            }

            foreach (KeyValuePair<long, Vector2> m in moved) positions[m.Key] = m.Value;

            // Where other streets met b, they meet the merged street at the same place along it.
            foreach (long n in b.Nodes)
            {
                if (remap.ContainsKey(n) || a.Nodes.Contains(n) || !positions.TryGetValue(n, out Vector2 p)) continue;
                if (!waysAt.TryGetValue(n, out List<Way> at) || at.Count < 2) continue; // only b: nothing to join
                long to = JoinOnMerged(n, p, a, b, at, positions, waysAt);
                if (to != n) remap[n] = to;
            }
        }

        /// <summary>The most a node of b may lie from a node of the merged street along it and join it, metres.</summary>
        const float JoinAlong = 2f;

        /// <summary>
        /// Where a street that met the dropped carriageway <paramref name="b"/> at
        /// node <paramref name="n"/> meets the merged street <paramref name="a"/>
        /// (issue #566): a street crossing both carriageways at its junction on
        /// a; else the merged street's node at the same place along it (within
        /// <see cref="JoinAlong"/>, or a junction or an end within
        /// <see cref="MinPiece"/>, which would be merged anyway); else n itself,
        /// moved onto the merged line and made one of its nodes. Ties go to the
        /// lower node id, so the result depends only on the data.
        /// </summary>
        static long JoinOnMerged(long n, Vector2 p, Way a, Way b, List<Way> at, Dictionary<long, Vector2> positions, Dictionary<long, List<Way>> waysAt)
        {
            // A street crossing both carriageways: from its junction on a straight to n.
            long crossing = 0;
            float crossingSq = (DualCarriagewayGap + MinPiece) * (DualCarriagewayGap + MinPiece);
            foreach (Way w in at)
            {
                if (w == a || w == b) continue;
                for (int k = 0; k < w.Nodes.Count; k++)
                {
                    if (w.Nodes[k] != n) continue;
                    for (int s = -1; s <= 1; s += 2)
                    {
                        int j = k + s;
                        if (j < 0 || j >= w.Nodes.Count || !a.Nodes.Contains(w.Nodes[j]) || !positions.TryGetValue(w.Nodes[j], out Vector2 q)) continue;
                        float d = Vector2.DistanceSquared(p, q);
                        if (d < crossingSq || (d == crossingSq && w.Nodes[j] < crossing))
                        {
                            crossingSq = d;
                            crossing = w.Nodes[j];
                        }
                    }
                }
            }

            if (crossing != 0) return crossing;

            // The nearest point of the merged line (ties: the earlier piece of it).
            int piece = -1;
            float t = 0f, bestSq = float.MaxValue;
            Vector2 onLine = p;
            for (int i = 1; i < a.Nodes.Count; i++)
            {
                if (!positions.TryGetValue(a.Nodes[i - 1], out Vector2 s0) || !positions.TryGetValue(a.Nodes[i], out Vector2 s1)) continue;
                Vector2 ab = s1 - s0;
                float u = ab.LengthSquared() > 1e-9f ? Math.Max(0f, Math.Min(1f, Vector2.Dot(p - s0, ab) / ab.LengthSquared())) : 0f;
                Vector2 q = s0 + ab * u;
                float d = Vector2.DistanceSquared(p, q);
                if (d < bestSq)
                {
                    bestSq = d;
                    piece = i;
                    t = u;
                    onLine = q;
                }
            }

            if (piece < 0) return n;
            long before = a.Nodes[piece - 1], after = a.Nodes[piece];
            if (piece == 1 && t <= 0f) return before;                      // beyond its start: its end
            if (piece == a.Nodes.Count - 1 && t >= 1f) return after;       // beyond its end
            long near = 0;
            float nearSq = float.MaxValue;
            foreach (long m in new[] { before, after })
            {
                float d = Vector2.DistanceSquared(positions[m], onLine);
                if (d < nearSq || (d == nearSq && m < near))
                {
                    nearSq = d;
                    near = m;
                }
            }

            bool junction = near == a.Nodes[0] || near == a.Nodes[a.Nodes.Count - 1] || (waysAt.TryGetValue(near, out List<Way> there) && there.Count >= 2);
            float reach = junction ? MinPiece : JoinAlong;
            if (nearSq <= reach * reach) return near;

            // A junction of its own on the merged street, where the street met b.
            a.Nodes.Insert(piece, n);
            positions[n] = onLine;
            at.Add(a);
            return n;
        }

        static Vector2 ClosestOnPolyline(Vector2 p, Vector2[] line)
        {
            Vector2 best = line[0];
            float bestSq = float.MaxValue;
            for (int i = 1; i < line.Length; i++)
            {
                Vector2 a = line[i - 1], ab = line[i] - a;
                float t = ab.LengthSquared() > 1e-9f ? Math.Max(0f, Math.Min(1f, Vector2.Dot(p - a, ab) / ab.LengthSquared())) : 0f;
                Vector2 q = a + ab * t;
                float d = Vector2.DistanceSquared(p, q);
                if (d < bestSq)
                {
                    bestSq = d;
                    best = q;
                }
            }

            return best;
        }

        // ---------------------------------------------------------------- placement

        /// <summary>
        /// A street's line moved <paramref name="offset"/> metres to its right
        /// (<see cref="OsmStreetProfile.PlacementOffset"/>), its two ends left
        /// where they are so it still meets the streets at its junctions.
        /// </summary>
        public static Vector2[] Offset(Vector2[] line, float offset)
        {
            if (line == null || line.Length < 3 || Math.Abs(offset) < 0.05f) return line;
            var moved = (Vector2[])line.Clone();
            for (int i = 1; i < line.Length - 1; i++)
            {
                Vector2 d = line[i + 1] - line[i - 1];
                if (d.LengthSquared() < 1e-9f) continue;
                d = Vector2.Normalize(d);
                moved[i] = line[i] + new Vector2(d.Y, -d.X) * offset;
            }

            return moved;
        }

        // ---------------------------------------------------------------- helpers

        static List<Vector2> Points(Way way, Dictionary<long, Vector2> positions)
        {
            var points = new List<Vector2>(way.Nodes.Count);
            foreach (long n in way.Nodes)
            {
                if (positions.TryGetValue(n, out Vector2 p)) points.Add(p);
            }

            return points;
        }

        static Vector2 Mid(List<Vector2> points)
        {
            Vector2 sum = Vector2.Zero;
            foreach (Vector2 p in points) sum += p;
            return sum / points.Count;
        }

        static bool BoxesMeet(List<Vector2> a, Vector2[] b, float reach)
        {
            Box(a, out Vector2 amin, out Vector2 amax);
            Box(b, out Vector2 bmin, out Vector2 bmax);
            return amin.X - reach <= bmax.X && bmin.X - reach <= amax.X && amin.Y - reach <= bmax.Y && bmin.Y - reach <= amax.Y;
        }

        static void Box(IEnumerable<Vector2> points, out Vector2 min, out Vector2 max)
        {
            min = new Vector2(float.MaxValue);
            max = new Vector2(float.MinValue);
            foreach (Vector2 p in points)
            {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
        }

        static OsmStreetProfile Copy(OsmStreetProfile p)
        {
            var c = new OsmStreetProfile
            {
                Highway = p.Highway, Class = p.Class, SpeedLimit = p.SpeedLimit, Bridge = p.Bridge, Tunnel = p.Tunnel, Movable = p.Movable,
                Layer = p.Layer, Name = p.Name, LeftHandTraffic = p.LeftHandTraffic, Rail = p.Rail, Tram = p.Tram, PlacementOffset = p.PlacementOffset,
            };
            c.Lanes.AddRange(p.Lanes);
            return c;
        }
    }
}
