using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// The public transport network as passengers see it: stops where they
    /// are, and lines with their stops over a round, the seconds between them
    /// and how often they run now. Built from the lines in play whenever they
    /// or their headways change; any mode.
    /// </summary>
    public sealed class TransitGraph
    {
        public sealed class Stop
        {
            public long Key;
            public float X;
            public float Z;

            /// <summary>The multimodal hub it is in (<see cref="TransitHub.Id"/>, set by <see cref="TransitHubs.ApplyTo"/>; issue #195); 0 for none.</summary>
            public int Hub;

            /// <summary>The height of a stop on a deck or in a tunnel (issue #824): it is walked to along walkways at its level. NaN on the ground.</summary>
            public float Height = float.NaN;

            /// <summary>
            /// The ways in from the street of an underground station (issue #203):
            /// people walk the streets to one of them, then down to the platform.
            /// Empty for a stop on the street, reached at <see cref="X"/>, <see cref="Z"/>.
            /// </summary>
            public readonly List<StopEntrance> Entrances = new List<StopEntrance>();

            /// <summary>
            /// Seconds on foot from (x, z) to the platform: the streets to the
            /// stop, or to the way in that is quickest overall and then inside to
            /// the platform. <paramref name="metres"/> is the walk on the streets
            /// (straight line), what the stop's reach is measured by. The same back.
            /// </summary>
            public float AccessSeconds(float x, float z, out float metres)
            {
                if (Entrances.Count == 0)
                {
                    metres = Distance(x, z, X, Z);
                    return JourneyPlanner.WalkSeconds(metres);
                }

                float best = float.PositiveInfinity;
                metres = 0f;
                foreach (StopEntrance e in Entrances)
                {
                    float d = Distance(x, z, e.X, e.Z);
                    float seconds = JourneyPlanner.WalkSeconds(d) + e.InsideSeconds;
                    if (seconds < best)
                    {
                        best = seconds;
                        metres = d;
                    }
                }

                return best;
            }

            /// <summary>Seconds from the street to the platform by the quickest way in; 0 for a stop on the street.</summary>
            public float InsideSeconds
            {
                get
                {
                    if (Entrances.Count == 0) return 0f;
                    float best = float.PositiveInfinity;
                    foreach (StopEntrance e in Entrances) best = Math.Min(best, e.InsideSeconds);
                    return best;
                }
            }

            static float Distance(float ax, float az, float bx, float bz)
            {
                float dx = ax - bx, dz = az - bz;
                return (float)Math.Sqrt(dx * dx + dz * dz);
            }
        }

        /// <summary>A way in to an underground stop at street level, and the seconds from it down to the platform (stairs, escalators, gates).</summary>
        public readonly struct StopEntrance
        {
            public readonly float X;
            public readonly float Z;
            public readonly float InsideSeconds;

            public StopEntrance(float x, float z, float insideSeconds)
            {
                X = x;
                Z = z;
                InsideSeconds = insideSeconds;
            }
        }

        public sealed class Line
        {
            public int Id;
            public TransitMode Mode;
            public LineShape Shape;

            /// <summary>Stop keys over one round (see <see cref="TransitLine.RoundStops"/>).</summary>
            public readonly List<long> Round = new List<long>();

            /// <summary>Seconds and metres from each place of the round to the next (the last to the first included).</summary>
            public readonly List<float> LegSeconds = new List<float>();
            public readonly List<float> LegMetres = new List<float>();

            /// <summary>For each place of the round, the furthest place a rider boarding there may ride to (see <see cref="TransitLine.SegmentEnds"/>); empty: all the way round but one.</summary>
            public readonly List<int> SegmentEnds = new List<int>();

            /// <summary>Current seconds between vehicles; 0 when it is not running now.</summary>
            public int HeadwaySeconds;

            public int SegmentEnd(int board) => board < SegmentEnds.Count ? SegmentEnds[board] : board + Round.Count - 1;

            /// <summary>The graph's line for a line definition: its round, ends and legs.</summary>
            public static Line Of(TransitLine def, IReadOnlyList<float> legSeconds, IReadOnlyList<float> legMetres, int headwaySeconds)
            {
                var line = new Line { Id = def.Id, Mode = def.Mode, Shape = def.Shape, HeadwaySeconds = headwaySeconds };
                line.Round.AddRange(def.RoundStops());
                line.SegmentEnds.AddRange(def.SegmentEnds());
                line.LegSeconds.AddRange(legSeconds);
                line.LegMetres.AddRange(legMetres);
                return line;
            }
        }

        readonly Dictionary<long, Stop> m_Stops = new Dictionary<long, Stop>();
        readonly List<Stop> m_StopList = new List<Stop>();
        readonly List<Line> m_Lines = new List<Line>();

        // stop key -> (line index, place in its round), built on first use
        Dictionary<long, List<(int line, int index)>> m_Calls;

        public IReadOnlyList<Stop> Stops => m_StopList;
        public IReadOnlyList<Line> Lines => m_Lines;

        /// <param name="height">The height of a stop on a deck or in a tunnel, so the walk to it keeps to walkways at its level (issue #824); NaN on the ground.</param>
        public void AddStop(long key, float x, float z, float height = float.NaN)
        {
            if (m_Stops.ContainsKey(key))
            {
                return;
            }

            var s = new Stop { Key = key, X = x, Z = z, Height = height };
            m_Stops[key] = s;
            m_StopList.Add(s);
            m_Calls = null;
        }

        public Stop StopOf(long key) => m_Stops.TryGetValue(key, out Stop s) ? s : null;

        /// <summary>Sets the ways in of an underground stop (see <see cref="Stop.Entrances"/>); nothing when the graph has no such stop.</summary>
        public void SetEntrances(long key, IEnumerable<StopEntrance> entrances)
        {
            if (!m_Stops.TryGetValue(key, out Stop s))
            {
                return;
            }

            s.Entrances.Clear();
            if (entrances != null)
            {
                s.Entrances.AddRange(entrances);
            }
        }

        public void AddLine(Line line)
        {
            m_Lines.Add(line);
            m_Calls = null;
        }

        public Line LineById(int id)
        {
            foreach (Line l in m_Lines)
            {
                if (l.Id == id)
                {
                    return l;
                }
            }

            return null;
        }

        internal Dictionary<long, List<(int line, int index)>> Calls
        {
            get
            {
                if (m_Calls != null)
                {
                    return m_Calls;
                }

                m_Calls = new Dictionary<long, List<(int, int)>>();
                for (int l = 0; l < m_Lines.Count; l++)
                {
                    List<long> round = m_Lines[l].Round;
                    for (int i = 0; i < round.Count; i++)
                    {
                        if (!m_Calls.TryGetValue(round[i], out List<(int, int)> list))
                        {
                            m_Calls[round[i]] = list = new List<(int, int)>();
                        }

                        list.Add((l, i));
                    }
                }

                return m_Calls;
            }
        }
    }

    /// <summary>A way by public transport from door to door.</summary>
    public sealed class Journey
    {
        public readonly List<TransitLeg> Legs = new List<TransitLeg>();

        /// <summary>Stop keys where each leg starts and ends.</summary>
        public readonly List<long> BoardStops = new List<long>();
        public readonly List<long> AlightStops = new List<long>();

        public float AccessSeconds;
        public float WaitSeconds;
        public float InVehicleSeconds;
        public float TransferWalkSeconds;
        public float EgressSeconds;

        /// <summary>Metres on vehicles, for fares by distance.</summary>
        public float InVehicleMetres;

        public int Transfers => Math.Max(0, Legs.Count - 1);

        /// <summary>Expected door-to-door seconds.</summary>
        public float TotalSeconds => AccessSeconds + WaitSeconds + InVehicleSeconds + TransferWalkSeconds + EgressSeconds;

        /// <summary>Seconds as people feel them (walking and waiting weigh double, each change costs more): what the planner minimises and mode choice compares.</summary>
        public float GeneralisedSeconds;
    }

    /// <summary>
    /// Finds the best public transport journey between two points: walk to a
    /// stop, wait, ride, perhaps change (walking between nearby stops), ride,
    /// walk to the door. Minimises generalised time with the weights transport
    /// planners use (UK WebTAG, TCRP): walking and waiting count double, each
    /// change adds five minutes. Expected waits are half the headway.
    /// Deterministic: ties go to the lower stop key and line.
    /// </summary>
    public sealed class JourneyPlanner
    {
        /// <summary>Walking speed and the detour of streets over the straight line.</summary>
        public const float WalkSpeed = 1.3f;
        public const float WalkDetour = 1.3f;

        public const float WalkWeight = 2f;
        public const float WaitWeight = 2f;
        public const float TransferPenaltySeconds = 300f;

        /// <summary>Longest walk between stops to change lines, metres (straight line).</summary>
        public const float TransferWalkMetres = 250f;

        /// <summary>At most this many changes.</summary>
        public const int MaxTransfers = 3;

        readonly TransitGraph m_Graph;

        public JourneyPlanner(TransitGraph graph)
        {
            m_Graph = graph;
        }

        public static float WalkSeconds(float metres) => metres * WalkDetour / WalkSpeed;

        static float Distance(float ax, float az, float bx, float bz)
        {
            float dx = ax - bx, dz = az - bz;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        struct Label
        {
            public float Cost;
            public int Rides;
            public int FromStop;   // index into m_Nodes, -1 for the origin
            public int Line;       // -1 for a walk
            public int Board;
            public int Alight;
            public float Wait;
            public float Ride;
            public float Metres;
            public float Walk;
        }

        /// <summary>The best journey, or null when no stop is in reach or nothing connects.</summary>
        public Journey Plan(float fromX, float fromZ, float toX, float toZ)
        {
            IReadOnlyList<TransitGraph.Stop> stops = m_Graph.Stops;
            if (stops.Count == 0 || m_Graph.Lines.Count == 0)
            {
                return null;
            }

            var index = new Dictionary<long, int>();
            for (int i = 0; i < stops.Count; i++)
            {
                index[stops[i].Key] = i;
            }

            Dictionary<long, List<(int line, int index)>> calls = m_Graph.Calls;
            float reachOf(long key)
            {
                float best = 0f;
                if (calls.TryGetValue(key, out List<(int line, int index)> list))
                {
                    foreach ((int line, int _) in list)
                    {
                        best = Math.Max(best, TransitModes.WalkReachMetres(m_Graph.Lines[line].Mode));
                    }
                }

                return best;
            }

            var labels = new Label[stops.Count];
            var done = new bool[stops.Count];
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i].Cost = float.PositiveInfinity;
            }

            var heap = new SortedSet<(float cost, int stop)>();
            for (int i = 0; i < stops.Count; i++)
            {
                float walk = stops[i].AccessSeconds(fromX, fromZ, out float d);
                if (d <= reachOf(stops[i].Key))
                {
                    labels[i] = new Label { Cost = walk * WalkWeight, FromStop = -1, Line = -1, Walk = walk };
                    heap.Add((labels[i].Cost, i));
                }
            }

            while (heap.Count > 0)
            {
                (float cost, int s) = heap.Min;
                heap.Remove(heap.Min);
                if (done[s])
                {
                    continue;
                }

                done[s] = true;
                Label here = labels[s];
                TransitGraph.Stop stop = stops[s];

                // Ride every line that calls here, to every later stop of the segment.
                if (here.Rides <= MaxTransfers && calls.TryGetValue(stop.Key, out List<(int line, int index)> list))
                {
                    foreach ((int l, int board) in list)
                    {
                        TransitGraph.Line line = m_Graph.Lines[l];
                        if (line.HeadwaySeconds <= 0 || (here.Line == l && here.Rides > 0))
                        {
                            continue;
                        }

                        float wait = line.HeadwaySeconds * 0.5f;
                        float ride = 0f, metres = 0f;
                        int n = line.Round.Count;
                        int end = line.SegmentEnd(board);
                        for (int j = board + 1; j <= end; j++)
                        {
                            ride += line.LegSeconds[(j - 1) % n];
                            metres += line.LegMetres[(j - 1) % n];
                            int at = j % n;
                            if (!index.TryGetValue(line.Round[at], out int t) || done[t])
                            {
                                continue;
                            }

                            float c = cost + wait * WaitWeight + ride + (here.Rides > 0 ? TransferPenaltySeconds : 0f);
                            if (c < labels[t].Cost)
                            {
                                if (!float.IsPositiveInfinity(labels[t].Cost))
                                {
                                    heap.Remove((labels[t].Cost, t));
                                }

                                labels[t] = new Label { Cost = c, Rides = here.Rides + 1, FromStop = s, Line = l, Board = board, Alight = at, Wait = wait, Ride = ride, Metres = metres };
                                heap.Add((c, t));
                            }
                        }
                    }
                }

                // Walk to a nearby stop to change (not straight after walking).
                if (here.Line >= 0)
                {
                    for (int t = 0; t < stops.Count; t++)
                    {
                        if (t == s || done[t])
                        {
                            continue;
                        }

                        float d = Distance(stop.X, stop.Z, stops[t].X, stops[t].Z);
                        if (d > TransferWalkMetres)
                        {
                            continue;
                        }

                        // Up from one platform and down to the other where either is underground.
                        float walk = WalkSeconds(d) + stop.InsideSeconds + stops[t].InsideSeconds;
                        float c = cost + walk * WalkWeight;
                        if (c < labels[t].Cost)
                        {
                            if (!float.IsPositiveInfinity(labels[t].Cost))
                            {
                                heap.Remove((labels[t].Cost, t));
                            }

                            labels[t] = new Label { Cost = c, Rides = here.Rides, FromStop = s, Line = -1, Walk = walk };
                            heap.Add((c, t));
                        }
                    }
                }
            }

            // Best stop to get off at, with the walk to the door.
            int bestStop = -1;
            float bestCost = float.PositiveInfinity, bestEgress = 0f;
            for (int i = 0; i < stops.Count; i++)
            {
                if (labels[i].Rides == 0 || labels[i].Line < 0 || float.IsPositiveInfinity(labels[i].Cost))
                {
                    continue;
                }

                float egress = stops[i].AccessSeconds(toX, toZ, out float d);
                if (d > reachOf(stops[i].Key))
                {
                    continue;
                }

                float c = labels[i].Cost + egress * WalkWeight;
                if (c < bestCost)
                {
                    bestCost = c;
                    bestStop = i;
                    bestEgress = egress;
                }
            }

            if (bestStop < 0)
            {
                return null;
            }

            // Walk back through the labels.
            var journey = new Journey { EgressSeconds = bestEgress, GeneralisedSeconds = bestCost };
            var legs = new List<(Label label, int at)>();
            for (int at = bestStop; at >= 0; at = labels[at].FromStop)
            {
                legs.Add((labels[at], at));
            }

            legs.Reverse();
            foreach ((Label label, int at) in legs)
            {
                if (label.FromStop < 0)
                {
                    journey.AccessSeconds = label.Walk;
                }
                else if (label.Line < 0)
                {
                    journey.TransferWalkSeconds += label.Walk;
                }
                else
                {
                    TransitGraph.Line line = m_Graph.Lines[label.Line];
                    journey.Legs.Add(new TransitLeg(line.Id, label.Board, label.Alight));
                    journey.BoardStops.Add(stops[label.FromStop].Key);
                    journey.AlightStops.Add(stops[at].Key);
                    journey.WaitSeconds += label.Wait;
                    journey.InVehicleSeconds += label.Ride;
                    journey.InVehicleMetres += label.Metres;
                }
            }

            return journey;
        }
    }
}
