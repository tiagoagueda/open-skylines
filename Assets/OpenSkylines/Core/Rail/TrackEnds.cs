using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Rail
{
    /// <summary>
    /// Where railway track ends with nothing beyond it (#417): the end of a
    /// siding, a terminus, a line built only so far. No signal stands there
    /// (nothing comes up to it), and a buffer stop closes the track, one per
    /// track end however many lanes (one each way) meet there. Track that
    /// leaves the map is not an end: the line goes on beyond it
    /// (<see cref="MapEdgeMargin"/>, the same margin as the roads' links to
    /// the outside world). Pure geometry over the lanes' ends, so the views
    /// and the tests share it; the game reads the lanes from the traffic
    /// network (<c>RailSignalPresenter</c>).
    ///
    /// <para>The end piece drawn is chosen by the kind of railway
    /// (<see cref="EndPieceFor"/>): the mainline friction buffer stop
    /// (core.europe-railways/buffer-stop) for every kind by default; a
    /// package or a ruleset may set its own, or none
    /// (<see cref="SetEndPiece"/>). Tram track on the street and monorail
    /// beams are not <c>LaneKind.Rail</c> and get no buffer stop. Moving
    /// the choice into the track types' content is part of #434.</para>
    /// </summary>
    public static class TrackEnds
    {
        /// <summary>The default end piece for heavy rail, and for every kind unless set otherwise.</summary>
        public const string BufferStop = "core.europe-railways/buffer-stop";

        /// <summary>Metres between the end of the track and the face of the buffer stop's buffers.</summary>
        public const double Clearance = 1.0;

        /// <summary>Lane ends this close (metres, across the ground) are the same track's end: the lane in and the lane out of a track end.</summary>
        public const double SameEnd = 1.5;

        /// <summary>A track end this close to the map's edge (metres) leaves the map rather than ending (<c>RoadEdgeConnections.EdgeMargin</c>).</summary>
        public const double MapEdgeMargin = 40.0;

        /// <summary>One end of a railway lane, as the traffic network has it.</summary>
        public struct LaneEnd
        {
            /// <summary>The lane's id.</summary>
            public int Lane;

            /// <summary>The lane's start (trains leave the end here), else its end (trains come up to it).</summary>
            public bool AtStart;

            /// <summary>Where the lane starts or ends, map metres.</summary>
            public double X, Y, Z;

            /// <summary>The track's direction there, across the ground, pointing out of the track towards its end (for a lane's start, against the lane).</summary>
            public double OutX, OutZ;

            /// <summary>Whether a railway turn joins this end to another lane (a turn into the lane at its start, or out of it at its end).</summary>
            public bool Joined;

            /// <summary>The lane's kind of railway (<see cref="RailKind"/> + 1, 0 when unknown), as <c>Lane.RailKind</c>.</summary>
            public byte RailKind;
        }

        /// <summary>A buffer stop: where the track ends and which way it points there.</summary>
        public struct Stop
        {
            /// <summary>The end of the track, map metres.</summary>
            public double X, Y, Z;

            /// <summary>The track's direction at its end, across the ground, unit length, pointing out of the track (the way a train runs into the buffers).</summary>
            public double OutX, OutZ;

            /// <summary>The lowest lane id ending or starting there, a stable key.</summary>
            public int Lane;

            /// <summary>The kind of railway, as <see cref="LaneEnd.RailKind"/>.</summary>
            public byte RailKind;
        }

        /// <summary>
        /// The open track ends among <paramref name="ends"/>: lane ends no
        /// railway turn joins, grouped by place (<see cref="SameEnd"/>) so
        /// the two directions of one track give one stop, leaving out those
        /// within <see cref="MapEdgeMargin"/> of the edge of a map
        /// <paramref name="halfWidth"/> by <paramref name="halfLength"/>
        /// either side of its centre (0 or less: no edge). Ordered by lane id,
        /// the same on every run. A track end where any lane is joined (one
        /// direction runs on, the other ends) is not open: trains pass there.
        /// </summary>
        public static List<Stop> Find(IReadOnlyList<LaneEnd> ends, double halfWidth = 0, double halfLength = 0)
        {
            var stops = new List<Stop>();
            if (ends == null) return stops;
            var order = new List<int>(ends.Count);
            for (int i = 0; i < ends.Count; i++) order.Add(i);
            order.Sort((a, b) => ends[a].Lane != ends[b].Lane ? ends[a].Lane.CompareTo(ends[b].Lane) : ends[a].AtStart.CompareTo(ends[b].AtStart));
            var taken = new bool[ends.Count];
            foreach (int i in order)
            {
                if (taken[i]) continue;
                taken[i] = true;
                LaneEnd e = ends[i];
                bool joined = e.Joined;
                double outX = e.OutX, outZ = e.OutZ;
                int lane = e.Lane;
                // The other lanes ending or starting at this same track end.
                foreach (int j in order)
                {
                    if (taken[j]) continue;
                    LaneEnd o = ends[j];
                    double dx = o.X - e.X, dz = o.Z - e.Z;
                    if (dx * dx + dz * dz > SameEnd * SameEnd || Math.Abs(o.Y - e.Y) > SameEnd) continue;
                    // The same track runs the same way out of the end: a lane crossing here at an angle is another track.
                    if (o.OutX * e.OutX + o.OutZ * e.OutZ < 0.7 * Length(o.OutX, o.OutZ) * Length(e.OutX, e.OutZ)) continue;
                    taken[j] = true;
                    joined |= o.Joined;
                    lane = Math.Min(lane, o.Lane);
                }

                if (joined || LeavesMap(e.X, e.Z, halfWidth, halfLength)) continue;
                double length = Length(outX, outZ);
                if (length < 1e-9) continue;
                stops.Add(new Stop { X = e.X, Y = e.Y, Z = e.Z, OutX = outX / length, OutZ = outZ / length, Lane = lane, RailKind = e.RailKind });
            }

            stops.Sort((a, b) => a.Lane.CompareTo(b.Lane));
            return stops;
        }

        /// <summary>
        /// Whether a railway lane's entrance gets a main signal: only where a
        /// railway turn leads into it (after a junction, at a block boundary).
        /// The lane leaving an open end has none: nothing comes up to it. A
        /// terminus's starting signal is not drawn either (decided for #417:
        /// the views do not know which ends are station tracks).
        /// </summary>
        public static bool SignalAtEntrance(bool railTurnIn) => railTurnIn;

        /// <summary>
        /// Whether a railway lane's exit gets a ground shunting signal (#436):
        /// a short lane (a siding, <see cref="SidingMetres"/> or less) leaving an open end
        /// for the network, so moves out of the siding are signalled at the points.
        /// </summary>
        public static bool ShuntingSignalAtExit(bool railTurnIn, bool railTurnOut, double laneMetres) =>
            !railTurnIn && railTurnOut && laneMetres <= SidingMetres;

        /// <summary>The longest dead-end track counted as a siding for its shunting signal, metres.</summary>
        public const double SidingMetres = 1000.0;

        /// <summary>Whether a point lies within <see cref="MapEdgeMargin"/> of the edge of a map that size (0 or less: no edge).</summary>
        public static bool LeavesMap(double x, double z, double halfWidth, double halfLength)
        {
            if (halfWidth <= 0 || halfLength <= 0) return false;
            return halfWidth - Math.Abs(x) <= MapEdgeMargin || halfLength - Math.Abs(z) <= MapEdgeMargin;
        }

        static double Length(double x, double z) => Math.Sqrt(x * x + z * z);

        // ------------------------------------------------------------ signal boxes

        /// <summary>The asset drawn as the signal box of a junction area (#436).</summary>
        public const string SignalBox = "core.europe-railways/signal-box";

        /// <summary>Junctions this close (metres) are one junction area, worked from one signal box.</summary>
        public const double JunctionAreaMetres = 600.0;

        /// <summary>
        /// The junction areas among railway junctions (where points split the
        /// track, by intersection id and place): taken in id order, each
        /// junction not yet within <see cref="JunctionAreaMetres"/> of an
        /// area's first junction starts a new area. Returns each area's first
        /// junction, the one its signal box stands by, in id order; the same on
        /// every run.
        /// </summary>
        public static List<int> JunctionAreas(IReadOnlyList<(int id, double x, double z)> junctions, double radius = JunctionAreaMetres)
        {
            var areas = new List<(int id, double x, double z)>();
            if (junctions == null) return new List<int>();
            var order = new List<(int id, double x, double z)>(junctions);
            order.Sort((a, b) => a.id.CompareTo(b.id));
            foreach (var j in order)
            {
                bool near = false;
                foreach (var a in areas)
                {
                    double dx = j.x - a.x, dz = j.z - a.z;
                    if (dx * dx + dz * dz <= radius * radius)
                    {
                        near = true;
                        break;
                    }
                }

                if (!near && (areas.Count == 0 || areas[areas.Count - 1].id != j.id)) areas.Add(j);
            }

            return areas.ConvertAll(a => a.id);
        }

        // ------------------------------------------------------------ end pieces

        static readonly Dictionary<RailKind, string> s_EndPieces = new Dictionary<RailKind, string>();
        static readonly HashSet<RailKind> s_Set = new HashSet<RailKind>();

        /// <summary>
        /// The asset drawn at an open end of track of this kind (<see cref="LaneEnd.RailKind"/>,
        /// the kind + 1): <see cref="BufferStop"/> unless set otherwise; null for none.
        /// </summary>
        public static string EndPieceFor(byte laneRailKind)
        {
            if (laneRailKind == 0) return BufferStop;
            var kind = (RailKind)(laneRailKind - 1);
            return s_Set.Contains(kind) ? s_EndPieces[kind] : BufferStop;
        }

        /// <summary>Sets the end piece for a kind of railway: an asset's full id, or null for none (a beam system's end, say).</summary>
        public static void SetEndPiece(RailKind kind, string assetId)
        {
            s_Set.Add(kind);
            s_EndPieces[kind] = string.IsNullOrWhiteSpace(assetId) ? null : assetId.Trim();
        }

        /// <summary>Every kind back to <see cref="BufferStop"/> (a new game, tests).</summary>
        public static void ResetEndPieces()
        {
            s_Set.Clear();
            s_EndPieces.Clear();
        }
    }
}
