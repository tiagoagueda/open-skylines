using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using OpenSkylines.Core.Roads.Osm;

namespace OpenSkylines.Core.Transit
{
    /// <summary>A stop of a real line, as its source gives it.</summary>
    public sealed class RealStop
    {
        /// <summary>The source's own id (GTFS <c>stop_id</c>, OSM node id).</summary>
        public string Id;

        public string Name;
        public double Latitude, Longitude;

        /// <summary>Where it is on the map, metres (X east, Y north), once projected.</summary>
        public Vector2 Position;

        public RealStop Clone() => (RealStop)MemberwiseClone();
    }

    /// <summary>
    /// A real public transport line read from GTFS (<see cref="GtfsFeed"/>) or
    /// from an OpenStreetMap route relation (<see cref="OsmTransitRoutes"/>):
    /// its stops in one direction (the game runs the other direction back
    /// through them), its mode, number, colour and how often it runs. Plain
    /// data; <see cref="RealLines.Plan"/> fits it to a map.
    /// </summary>
    public sealed class RealLine
    {
        /// <summary>"gtfs" or "osm".</summary>
        public string Source;

        /// <summary>The source's id (GTFS <c>route_id</c>, OSM relation id).</summary>
        public string Id;

        /// <summary>What passengers see ("28", "M2"), and its long name.</summary>
        public string Label;
        public string Name;

        public TransitMode Mode;
        public LineShape Shape = LineShape.TwoWay;

        /// <summary>0xRRGGBB, or -1 when the source gives none.</summary>
        public int Colour = -1;

        /// <summary>Minutes between departures at the morning peak and off-peak; 0 when unknown.</summary>
        public int PeakMinutes, OffPeakMinutes;

        /// <summary>Length of its path in one direction, metres, when the source draws it (GTFS shapes); 0 when not.</summary>
        public float PathMetres;

        public readonly List<RealStop> Stops = new List<RealStop>();

        public override string ToString() => $"{Mode} {Label}: {Stops.Count} stops";
    }

    /// <summary>A real line fitted to a map: the points where its stops go, and how many vehicles it starts with.</summary>
    public sealed class PlannedLine
    {
        public RealLine Line;

        /// <summary>Its stops on the map, snapped to a road or track, shared with the other lines that call there.</summary>
        public readonly List<Vector2> Stops = new List<Vector2>();

        public int Vehicles;

        /// <summary>Stops left out: off the map, or with no road or track near.</summary>
        public int DroppedStops;
    }

    /// <summary>What <see cref="RealLines.Plan"/> made of a set of lines.</summary>
    public sealed class RealLinePlan
    {
        public readonly List<PlannedLine> Lines = new List<PlannedLine>();

        /// <summary>Lines left out: a mode the game does not run, fewer than two stops on the map, or the same line again.</summary>
        public int Unsupported, OffMap, Duplicates;
    }

    /// <summary>
    /// Real lines and stops (issue #186): what GTFS and OpenStreetMap modes
    /// mean in the game, and fitting lines to a map (projected, clipped,
    /// stops snapped to the game's roads and tracks and shared between lines)
    /// for <c>ImportTransitLinesCommand</c> to place. Free of Unity.
    /// </summary>
    public static class RealLines
    {
        public const string GtfsAttribution = "Lines and stops: from the GTFS feeds in the map's gtfs folder, under their publishers' licences.";

        /// <summary>The map's folder of GTFS feeds (zip files) the player adds.</summary>
        public const string GtfsFolder = "gtfs";

        /// <summary>Stops of one line closer than this are one stop, metres.</summary>
        public const float MinStopSpacing = 40f;

        /// <summary>
        /// How close stops of different lines must be to be one: a bus stop
        /// serves both lines within a short walk; a station takes in all its
        /// platforms.
        /// </summary>
        public static float ShareRadius(TransitMode mode) => TrainRoutes.KindOf(mode) != null ? 250f : 30f;

        /// <summary>
        /// Whether the game runs lines of a mode: road modes from bus depots,
        /// trams from tram depots and rail modes from train depots. Ferries and
        /// cable cars have no depots yet.
        /// </summary>
        public static bool Supported(TransitMode mode) =>
            TransitModes.GuidewayOf(mode) == Guideway.Road || mode == TransitMode.Tram || TrainRoutes.KindOf(mode) != null;

        /// <summary>The mode of a GTFS <c>route_type</c>, basic or extended; null for those the game has no mode for (funiculars, monorails...).</summary>
        public static TransitMode? ModeOfGtfs(int routeType)
        {
            switch (routeType)
            {
                case 0: return TransitMode.Tram;
                case 1: return TransitMode.Metro;
                case 2: return TransitMode.CommuterRail;
                case 3: return TransitMode.Bus;
                case 4: return TransitMode.Ferry;
                case 5: return TransitMode.Tram; // cable tram
                case 6: return TransitMode.CableCar;
                case 11: return TransitMode.Trolleybus;
                case 101: return TransitMode.HighSpeedRail;
                case 102: case 103: case 104: case 105: return TransitMode.HeavyRail;
                case 800: return TransitMode.Trolleybus;
                case 1300: return TransitMode.CableCar;
            }

            if (routeType >= 100 && routeType < 200) return TransitMode.CommuterRail;
            if (routeType >= 200 && routeType < 300) return TransitMode.Coach;
            if (routeType >= 400 && routeType < 500) return routeType == 403 || routeType == 405 ? TransitMode.LightRail : TransitMode.Metro;
            if (routeType >= 700 && routeType < 800) return TransitMode.Bus;
            if (routeType >= 900 && routeType < 1000) return TransitMode.Tram;
            if (routeType >= 1000 && routeType < 1300) return TransitMode.Ferry;
            return null;
        }

        /// <summary>
        /// The mode of an OSM route relation from its <c>route</c> and
        /// <c>service</c> tags; null for routes that are not public transport
        /// lines the game knows (hiking, roads, funiculars, monorails...).
        /// </summary>
        public static TransitMode? ModeOfOsm(string route, string service = null, string highspeed = null) => route switch
        {
            "bus" => TransitMode.Bus,
            "trolleybus" => TransitMode.Trolleybus,
            "coach" => TransitMode.Coach,
            "tram" => TransitMode.Tram,
            "light_rail" => TransitMode.LightRail,
            "subway" => TransitMode.Metro,
            "train" or "railway" => highspeed == "yes" || service == "high_speed" ? TransitMode.HighSpeedRail
                : service == "long_distance" || service == "night" ? TransitMode.HeavyRail
                : TransitMode.CommuterRail,
            "ferry" => TransitMode.Ferry,
            "aerialway" => TransitMode.CableCar,
            _ => (TransitMode?)null,
        };

        /// <summary>A colour as GTFS ("FF8800") or OSM ("#ff8800", "#f80") write it; -1 when it is none of those (OSM colour names included).</summary>
        public static int ParseColour(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return -1;
            string s = text.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.Length == 3) s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            return s.Length == 6 && int.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int c) ? c : -1;
        }

        /// <summary>
        /// Minutes in an OSM <c>interval</c> ("10", "00:10", "1:30", "00:10:00");
        /// 0 when unreadable.
        /// </summary>
        public static int ParseInterval(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            string[] parts = text.Trim().Split(';')[0].Trim().Split(':');
            var n = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return 0;
            }

            int minutes = parts.Length switch
            {
                1 => n[0],
                2 => n[0] * 60 + n[1],
                3 => n[0] * 60 + n[1] + (n[2] >= 30 ? 1 : 0),
                _ => 0,
            };
            return minutes is > 0 and <= 240 ? minutes : 0;
        }

        /// <summary>Minutes between departures when the source does not say: about what such lines run at in a European city.</summary>
        public static int DefaultHeadwayMinutes(TransitMode mode) => mode switch
        {
            TransitMode.Metro or TransitMode.LightRail => 6,
            TransitMode.Tram => 10,
            TransitMode.Bus or TransitMode.Trolleybus => 15,
            TransitMode.CommuterRail => 20,
            _ => 60,
        };

        /// <summary>Average speed over a whole run with its stops, metres per second, to size a fleet.</summary>
        public static float AverageSpeed(TransitMode mode) => mode switch
        {
            TransitMode.Bus or TransitMode.Trolleybus => 4.5f,
            TransitMode.Tram => 5f,
            TransitMode.Coach => 10f,
            TransitMode.LightRail => 7f,
            TransitMode.Metro => 9f,
            TransitMode.CommuterRail => 12f,
            TransitMode.HighSpeedRail => 35f,
            _ => 15f,
        };

        /// <summary>Most vehicles an imported line starts with; the player adds more.</summary>
        public const int MaxVehicles = 20;

        /// <summary>
        /// Vehicles a line needs for its peak headway (its own, or the mode's
        /// usual one) over the stops it keeps on the map: the round at the
        /// mode's average speed, streets winding a third longer than the
        /// straight line between stops, with the mode's rest at each end.
        /// </summary>
        public static int Vehicles(RealLine line, IReadOnlyList<Vector2> stops)
        {
            float metres = 0f;
            for (int i = 1; i < stops.Count; i++) metres += Vector2.Distance(stops[i - 1], stops[i]) * 1.3f;
            if (line.Shape == LineShape.Loop && stops.Count > 2) metres += Vector2.Distance(stops[stops.Count - 1], stops[0]) * 1.3f;
            else metres *= 2f;
            int headway = (line.PeakMinutes > 0 ? line.PeakMinutes : DefaultHeadwayMinutes(line.Mode)) * 60;
            var plan = new ServicePlan(line.Mode, metres / AverageSpeed(line.Mode), line.Shape == LineShape.Loop ? 1 : 2);
            return Math.Max(1, Math.Min(MaxVehicles, plan.VehiclesFor(headway)));
        }

        /// <summary>
        /// The real lines of a map's folder, projected onto it: those of the
        /// GTFS feeds in its <see cref="GtfsFolder"/> first, then the
        /// OpenStreetMap routes (<see cref="OsmTransitRoutes.FileName"/>) of
        /// lines the feeds do not have (<see cref="Distinct"/>). Empty when it
        /// has neither.
        /// </summary>
        public static List<RealLine> LoadFolder(string folder, double centreLatitude, double centreLongitude)
        {
            var lines = new List<RealLine>();
            if (string.IsNullOrEmpty(folder)) return lines;
            lines.AddRange(GtfsFeed.LoadFolder(System.IO.Path.Combine(folder, GtfsFolder)));
            string osm = System.IO.Path.Combine(folder, OsmTransitRoutes.FileName);
            if (System.IO.File.Exists(osm)) lines.AddRange(OsmTransitRoutes.Load(osm));
            lines = Distinct(lines);
            Project(lines, centreLatitude, centreLongitude);
            return lines;
        }

        /// <summary>The lines with the first of each mode and label (lines without a label all kept), in order.</summary>
        public static List<RealLine> Distinct(IEnumerable<RealLine> lines)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<RealLine>();
            foreach (RealLine line in lines)
            {
                if (string.IsNullOrEmpty(line.Label) || seen.Add(line.Mode + "|" + line.Label)) list.Add(line);
            }

            return list;
        }

        /// <summary>Gives each stop its place on a map centred on a latitude and longitude, projected as the map's streets are.</summary>
        public static void Project(IEnumerable<RealLine> lines, double centreLatitude, double centreLongitude)
        {
            foreach (RealLine line in lines)
            {
                foreach (RealStop s in line.Stops) s.Position = OsmStreetNetwork.Project(centreLatitude, centreLongitude, s.Longitude, s.Latitude);
            }
        }

        /// <summary>
        /// Fits projected lines to a map (min..max, metres): each keeps its
        /// longest run of stops on the map; each stop goes where
        /// <paramref name="snap"/> puts it on a road (road modes, trams) or
        /// track (rail modes), or is left out when it returns null; stops of
        /// one line closer than <see cref="MinStopSpacing"/> become one; stops
        /// of different lines of the same guideway within
        /// <see cref="ShareRadius"/> become one; lines of modes the game does
        /// not run, lines with fewer than two stops left, and a line already
        /// planned (same mode and label, or the same stops) are left out.
        /// Deterministic: lines in the order given.
        /// </summary>
        public static RealLinePlan Plan(IReadOnlyList<RealLine> lines, Vector2 min, Vector2 max, Func<Vector2, TransitMode, Vector2?> snap)
        {
            var plan = new RealLinePlan();
            var shared = new List<(Vector2 at, bool rail, bool tram)>();
            var seen = new HashSet<string>();
            foreach (RealLine line in lines)
            {
                if (!Supported(line.Mode))
                {
                    plan.Unsupported++;
                    continue;
                }

                string key = line.Mode + "|" + (line.Label ?? string.Empty);
                if (!string.IsNullOrEmpty(line.Label) && seen.Contains(key))
                {
                    plan.Duplicates++;
                    continue;
                }

                var planned = new PlannedLine { Line = line };
                List<RealStop> run = LongestRunInside(line.Stops, min, max);
                planned.DroppedStops = line.Stops.Count - run.Count;
                bool rail = TrainRoutes.KindOf(line.Mode) != null;
                bool tram = line.Mode == TransitMode.Tram;
                float radius = ShareRadius(line.Mode);
                foreach (RealStop stop in run)
                {
                    Vector2? snapped = snap != null ? snap(stop.Position, line.Mode) : stop.Position;
                    if (snapped == null)
                    {
                        planned.DroppedStops++;
                        continue;
                    }

                    Vector2 at = Share(shared, snapped.Value, rail, tram, radius);
                    if (planned.Stops.Count > 0 && Vector2.Distance(planned.Stops[planned.Stops.Count - 1], at) < MinStopSpacing)
                    {
                        planned.DroppedStops++;
                        continue;
                    }

                    planned.Stops.Add(at);
                }

                // A loop's last stop is its first again: the game goes round from the last to the first by itself.
                if (planned.Stops.Count > 2 && Vector2.Distance(planned.Stops[0], planned.Stops[planned.Stops.Count - 1]) < MinStopSpacing)
                {
                    planned.Stops.RemoveAt(planned.Stops.Count - 1);
                    line.Shape = LineShape.Loop;
                }

                if (planned.Stops.Count < 2)
                {
                    plan.OffMap++;
                    continue;
                }

                string stopsKey = line.Mode + "@" + StopsKey(planned.Stops);
                if (!seen.Add(stopsKey))
                {
                    plan.Duplicates++;
                    continue;
                }

                if (!string.IsNullOrEmpty(line.Label)) seen.Add(key);
                planned.Vehicles = Vehicles(line, planned.Stops);
                plan.Lines.Add(planned);
            }

            return plan;
        }

        /// <summary>The stop already planned for another line of the same guideway within the radius, else this one (now planned).</summary>
        static Vector2 Share(List<(Vector2 at, bool rail, bool tram)> shared, Vector2 p, bool rail, bool tram, float radius)
        {
            int best = -1;
            float bestDistance = radius;
            for (int i = 0; i < shared.Count; i++)
            {
                // Trams call at bus stops beside their track; buses at any bus stop. Stations are for trains.
                if (shared[i].rail != rail || (tram && !shared[i].tram)) continue;
                float d = Vector2.Distance(shared[i].at, p);
                if (d <= bestDistance)
                {
                    best = i;
                    bestDistance = d;
                }
            }

            if (best >= 0) return shared[best].at;
            shared.Add((p, rail, tram));
            return p;
        }

        static string StopsKey(List<Vector2> stops)
        {
            var parts = new List<string>(stops.Count);
            foreach (Vector2 s in stops) parts.Add(string.Format(CultureInfo.InvariantCulture, "{0:0},{1:0}", s.X, s.Y));
            var forward = string.Join(";", parts);
            parts.Reverse();
            var backward = string.Join(";", parts);
            return string.CompareOrdinal(forward, backward) <= 0 ? forward : backward;
        }

        /// <summary>The longest unbroken run of stops inside the rectangle (a line that leaves the map and comes back keeps its longer part).</summary>
        static List<RealStop> LongestRunInside(List<RealStop> stops, Vector2 min, Vector2 max)
        {
            int bestStart = 0, bestLength = 0, start = 0;
            for (int i = 0; i <= stops.Count; i++)
            {
                bool inside = i < stops.Count && Inside(stops[i].Position, min, max);
                if (inside) continue;
                if (i - start > bestLength)
                {
                    bestStart = start;
                    bestLength = i - start;
                }

                start = i + 1;
            }

            return stops.GetRange(bestStart, bestLength);
        }

        static bool Inside(Vector2 p, Vector2 min, Vector2 max) => p.X > min.X && p.Y > min.Y && p.X < max.X && p.Y < max.Y;
    }
}
