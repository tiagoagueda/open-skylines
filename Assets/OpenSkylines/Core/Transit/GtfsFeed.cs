using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Reads a GTFS feed (a zip of <c>stops.txt</c>, <c>routes.txt</c>,
    /// <c>trips.txt</c>, <c>stop_times.txt</c> and, when there, <c>shapes.txt</c>)
    /// into real lines (issue #186). Each route becomes one line: the stops of
    /// its most common trip in its busier direction (the game runs back
    /// through them), a loop when that trip ends where it began, its number,
    /// colour and mode from <c>route_type</c>, and its headways from how many
    /// trips of its busiest service leave in the morning peak (7:00 to 9:00)
    /// and off-peak (10:00 to 16:00). Rail lines call at a station once
    /// however many platforms it has (<c>parent_station</c>). Free of Unity.
    /// </summary>
    public static class GtfsFeed
    {
        /// <summary>The lines of every feed (<c>*.zip</c>) in a folder, feeds in name order; none when the folder is not there.</summary>
        public static List<RealLine> LoadFolder(string folder)
        {
            var lines = new List<RealLine>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return lines;
            string[] files = Directory.GetFiles(folder, "*.zip");
            Array.Sort(files, StringComparer.Ordinal);
            foreach (string file in files) lines.AddRange(Load(file));
            return lines;
        }

        public static List<RealLine> Load(string path)
        {
            using FileStream stream = File.OpenRead(path);
            return Read(stream);
        }

        /// <summary>The lines of a zipped feed. Its files may be in a folder inside the zip.</summary>
        public static List<RealLine> Read(Stream zipStream)
        {
            using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
            return Read(name =>
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return new StreamReader(entry.Open(), Encoding.UTF8, true);
                    }
                }

                return null;
            });
        }

        /// <summary>The lines of a feed given file by file (name, text): for tests and unzipped feeds.</summary>
        public static List<RealLine> Read(IReadOnlyDictionary<string, string> files) =>
            Read(name => files.TryGetValue(name, out string text) ? new StringReader(text) : null);

        sealed class Stop
        {
            public string Id, Name, Parent;
            public double Lat, Lon;
        }

        sealed class Trip
        {
            public string Route, Service, Shape;
            public int Direction;
            public List<(int seq, string stop, int seconds)> Calls = new List<(int, string, int)>();
            public int Departure = -1;
            public string Signature;
        }

        /// <summary>The lines of a feed whose files <paramref name="open"/> opens by name (null when missing).</summary>
        public static List<RealLine> Read(Func<string, TextReader> open)
        {
            var stops = new Dictionary<string, Stop>(StringComparer.Ordinal);
            ForEachRow(open, "stops.txt", row =>
            {
                string id = row("stop_id");
                if (string.IsNullOrEmpty(id)) return;
                if (!TryDouble(row("stop_lat"), out double lat) || !TryDouble(row("stop_lon"), out double lon)) return;
                stops[id] = new Stop { Id = id, Name = row("stop_name"), Parent = row("parent_station"), Lat = lat, Lon = lon };
            });

            var routes = new List<(string id, RealLine line)>();
            ForEachRow(open, "routes.txt", row =>
            {
                string id = row("route_id");
                if (string.IsNullOrEmpty(id) || !int.TryParse(row("route_type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int type)) return;
                TransitMode? mode = RealLines.ModeOfGtfs(type);
                if (mode == null) return;
                string label = row("route_short_name");
                string name = row("route_long_name");
                routes.Add((id, new RealLine
                {
                    Source = "gtfs",
                    Id = id,
                    Label = string.IsNullOrEmpty(label) ? name : label,
                    Name = name,
                    Mode = mode.Value,
                    Colour = RealLines.ParseColour(row("route_color")),
                }));
            });

            var routeIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (id, _) in routes) routeIds.Add(id);
            var trips = new Dictionary<string, Trip>(StringComparer.Ordinal);
            ForEachRow(open, "trips.txt", row =>
            {
                string route = row("route_id"), id = row("trip_id");
                if (string.IsNullOrEmpty(id) || !routeIds.Contains(route)) return;
                int.TryParse(row("direction_id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int direction);
                trips[id] = new Trip { Route = route, Service = row("service_id") ?? string.Empty, Shape = row("shape_id"), Direction = direction };
            });

            ForEachRow(open, "stop_times.txt", row =>
            {
                if (!trips.TryGetValue(row("trip_id") ?? string.Empty, out Trip trip)) return;
                if (!int.TryParse(row("stop_sequence"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seq)) return;
                string stop = row("stop_id");
                if (stop == null || !stops.ContainsKey(stop)) return;
                int seconds = ParseTime(row("departure_time"));
                if (seconds < 0) seconds = ParseTime(row("arrival_time"));
                trip.Calls.Add((seq, stop, seconds));
            });

            // Each trip's calls in order, its departure and the stops it calls at as one key.
            var byRoute = new Dictionary<string, List<Trip>>(StringComparer.Ordinal);
            var tripIds = new List<string>(trips.Keys);
            tripIds.Sort(StringComparer.Ordinal);
            foreach (string id in tripIds)
            {
                Trip trip = trips[id];
                if (trip.Calls.Count < 2) continue;
                trip.Calls.Sort((a, b) => a.seq.CompareTo(b.seq));
                trip.Departure = trip.Calls[0].seconds;
                var sb = new StringBuilder();
                foreach (var (_, stop, _) in trip.Calls) sb.Append(stop).Append('\u001f');
                trip.Signature = sb.ToString();
                if (!byRoute.TryGetValue(trip.Route, out List<Trip> list)) byRoute[trip.Route] = list = new List<Trip>();
                list.Add(trip);
            }

            var neededShapes = new Dictionary<string, RealLine>(StringComparer.Ordinal);
            var lines = new List<RealLine>();
            foreach ((string id, RealLine line) in routes)
            {
                if (!byRoute.TryGetValue(id, out List<Trip> list)) continue;
                Trip pattern = Representative(list);
                bool rail = TrainRoutes.KindOf(line.Mode) != null;
                foreach (var (_, stopId, _) in pattern.Calls)
                {
                    Stop s = stops[stopId];
                    // Trains call at the station, whichever platform.
                    if (rail && !string.IsNullOrEmpty(s.Parent) && stops.TryGetValue(s.Parent, out Stop parent)) s = parent;
                    if (line.Stops.Count > 0 && line.Stops[line.Stops.Count - 1].Id == s.Id) continue;
                    line.Stops.Add(new RealStop { Id = s.Id, Name = s.Name, Latitude = s.Lat, Longitude = s.Lon });
                }

                if (line.Stops.Count > 2 && line.Stops[0].Id == line.Stops[line.Stops.Count - 1].Id)
                {
                    line.Stops.RemoveAt(line.Stops.Count - 1);
                    line.Shape = LineShape.Loop;
                }

                (line.PeakMinutes, line.OffPeakMinutes) = Headways(list, pattern.Direction);
                if (!string.IsNullOrEmpty(pattern.Shape) && !neededShapes.ContainsKey(pattern.Shape)) neededShapes[pattern.Shape] = line;
                if (line.Stops.Count >= 2) lines.Add(line);
            }

            ReadShapes(open, neededShapes);
            return lines;
        }

        /// <summary>The most common stop pattern in the direction with more trips (ties: direction 0; then the longer pattern; then the first in id order).</summary>
        static Trip Representative(List<Trip> trips)
        {
            var perDirection = new SortedDictionary<int, int>();
            foreach (Trip t in trips) perDirection[t.Direction] = perDirection.TryGetValue(t.Direction, out int n) ? n + 1 : 1;
            int direction = 0, most = -1;
            foreach (KeyValuePair<int, int> pair in perDirection)
            {
                if (pair.Value > most)
                {
                    direction = pair.Key;
                    most = pair.Value;
                }
            }

            var counts = new Dictionary<string, (int count, Trip first)>(StringComparer.Ordinal);
            foreach (Trip t in trips)
            {
                if (t.Direction != direction) continue;
                counts[t.Signature] = counts.TryGetValue(t.Signature, out var c) ? (c.count + 1, c.first) : (1, t);
            }

            Trip best = null;
            int bestCount = 0;
            foreach (Trip t in trips)
            {
                if (t.Direction != direction || counts[t.Signature].first != t) continue;
                int count = counts[t.Signature].count;
                if (best == null || count > bestCount || (count == bestCount && t.Calls.Count > best.Calls.Count))
                {
                    best = t;
                    bestCount = count;
                }
            }

            return best;
        }

        /// <summary>Peak and off-peak minutes between departures in one direction on the route's busiest service; 0 when it has none then.</summary>
        static (int peak, int offPeak) Headways(List<Trip> trips, int direction)
        {
            var perService = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (Trip t in trips) perService[t.Service] = perService.TryGetValue(t.Service, out int n) ? n + 1 : 1;
            string service = null;
            int most = -1;
            foreach (KeyValuePair<string, int> pair in perService)
            {
                if (pair.Value > most)
                {
                    service = pair.Key;
                    most = pair.Value;
                }
            }

            int peak = 0, offPeak = 0;
            foreach (Trip t in trips)
            {
                if (t.Service != service || t.Direction != direction || t.Departure < 0) continue;
                int at = t.Departure % (24 * 3600);
                if (at >= 7 * 3600 && at < 9 * 3600) peak++;
                else if (at >= 10 * 3600 && at < 16 * 3600) offPeak++;
            }

            return (Minutes(120, peak), Minutes(360, offPeak));
        }

        static int Minutes(int window, int departures) => departures <= 0 ? 0 : Math.Max(1, Math.Min(240, (int)Math.Round(window / (double)departures)));

        /// <summary>Lengths of the shapes the chosen trips follow, metres.</summary>
        static void ReadShapes(Func<string, TextReader> open, Dictionary<string, RealLine> needed)
        {
            if (needed.Count == 0) return;
            var points = new Dictionary<string, List<(int seq, double lat, double lon)>>(StringComparer.Ordinal);
            ForEachRow(open, "shapes.txt", row =>
            {
                string id = row("shape_id");
                if (id == null || !needed.ContainsKey(id)) return;
                if (!TryDouble(row("shape_pt_lat"), out double lat) || !TryDouble(row("shape_pt_lon"), out double lon)) return;
                if (!int.TryParse(row("shape_pt_sequence"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seq)) return;
                if (!points.TryGetValue(id, out var list)) points[id] = list = new List<(int, double, double)>();
                list.Add((seq, lat, lon));
            });

            foreach (KeyValuePair<string, List<(int seq, double lat, double lon)>> pair in points)
            {
                List<(int seq, double lat, double lon)> list = pair.Value;
                list.Sort((a, b) => a.seq.CompareTo(b.seq));
                double metres = 0;
                for (int i = 1; i < list.Count; i++)
                {
                    double dz = (list[i].lat - list[i - 1].lat) * Roads.Osm.OsmStreetNetwork.MetresPerDegree;
                    double dx = (list[i].lon - list[i - 1].lon) * Roads.Osm.OsmStreetNetwork.MetresPerDegree * Math.Cos(list[i].lat * Math.PI / 180.0);
                    metres += Math.Sqrt(dx * dx + dz * dz);
                }

                needed[pair.Key].PathMetres = (float)metres;
            }
        }

        /// <summary>Seconds after the service day's midnight of "HH:MM:SS" (hours may pass 24); -1 when empty or unreadable.</summary>
        public static int ParseTime(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return -1;
            string[] parts = text.Trim().Split(':');
            if (parts.Length != 3) return -1;
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int m) ||
                !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int s)) return -1;
            return h * 3600 + m * 60 + s;
        }

        static bool TryDouble(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        // ---------------------------------------------------------------- CSV

        /// <summary>Calls <paramref name="each"/> for each row of a file, with a lookup by column name (null for a missing column).</summary>
        static void ForEachRow(Func<string, TextReader> open, string file, Action<Func<string, string>> each)
        {
            TextReader reader = open(file);
            if (reader == null) return;
            using (reader)
            {
                List<string> header = ReadRecord(reader);
                if (header == null) return;
                var columns = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < header.Count; i++)
                {
                    string name = header[i].Trim().TrimStart('﻿');
                    if (!columns.ContainsKey(name)) columns[name] = i;
                }

                List<string> record = null;
                string Get(string name) => columns.TryGetValue(name, out int i) && i < record.Count ? record[i].Trim() : null;
                while ((record = ReadRecord(reader)) != null)
                {
                    if (record.Count == 1 && record[0].Length == 0) continue; // blank line
                    each(Get);
                }
            }
        }

        /// <summary>One CSV record (RFC 4180: quoted fields may hold commas, doubled quotes and line breaks); null at the end.</summary>
        internal static List<string> ReadRecord(TextReader reader)
        {
            int c = reader.Read();
            if (c < 0) return null;
            var fields = new List<string>();
            var field = new StringBuilder();
            bool quoted = false;
            while (true)
            {
                if (quoted)
                {
                    if (c < 0) break;
                    if (c == '"')
                    {
                        if (reader.Peek() == '"')
                        {
                            field.Append('"');
                            reader.Read();
                        }
                        else
                        {
                            quoted = false;
                        }
                    }
                    else
                    {
                        field.Append((char)c);
                    }
                }
                else if (c < 0 || c == '\n')
                {
                    break;
                }
                else if (c == '\r')
                {
                    if (reader.Peek() == '\n') reader.Read();
                    break;
                }
                else if (c == ',')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '"' && field.Length == 0)
                {
                    quoted = true;
                }
                else
                {
                    field.Append((char)c);
                }

                c = reader.Read();
            }

            fields.Add(field.ToString());
            return fields;
        }
    }
}
