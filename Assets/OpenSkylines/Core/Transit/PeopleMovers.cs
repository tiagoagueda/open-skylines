using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Fixed-route people movers: cable cars (issue #196), funiculars (#197)
    /// and street lifts (#198), and ferry lines (#215, over the water until
    /// boats are agents of their own). They run on a guideway of their own, not in
    /// traffic, so the bus service does not drive them; the system that owns
    /// one implements <see cref="IPeopleMover"/> and the journey planner sees
    /// its lines beside the buses, trams and trains (see
    /// <c>TransitDemandSystem</c>, which merges every mover's
    /// <see cref="IPeopleMover.Graph"/>). Part of the save format (kinds).
    /// </summary>
    public enum PeopleMoverKind : byte
    {
        CableCar = 1,
        Funicular = 2,
        StreetLift = 3,

        /// <summary>Ferry lines between piers (issue #215, <see cref="FerryService"/>).</summary>
        Ferry = 4,

        /// <summary>Monorails: trains on a beam held up on piers (issue #199, <see cref="Monorails"/>).</summary>
        Monorail = 5,
    }

    /// <summary>
    /// A system running fixed-route people movers. Riders on its lines are not
    /// simulated vehicle by vehicle: a journey that uses one reports back at
    /// once with its planned time (cabins every few seconds are never the
    /// bottleneck the buses are).
    /// </summary>
    public interface IPeopleMover
    {
        PeopleMoverKind Kind { get; }

        /// <summary>
        /// Its lines and stations as passengers see them; line ids from
        /// <see cref="PeopleMovers.LineId"/>, stop keys from
        /// <see cref="PeopleMovers.StationKey"/>. A new object whenever the
        /// lines change; headways are kept current in place.
        /// </summary>
        TransitGraph Graph { get; }

        /// <summary>Whether a graph line id is one of its lines.</summary>
        bool Runs(int lineId);

        /// <summary>The fare of a journey whose first ride is on one of its lines, cents (already multiplied by the trip's weight).</summary>
        void ChargeFare(int lineId, long cents);

        /// <summary>People who rode one of its lines (a trip's weight).</summary>
        void CountRiders(int lineId, int riders);
    }

    /// <summary>Ids and the merged network of the people movers.</summary>
    public static class PeopleMovers
    {
        /// <summary>Graph line ids of movers start here, far above bus, tram and train line numbers.</summary>
        public const int LineIdBase = 1_000_000;

        /// <summary>Line ids each kind has.</summary>
        public const int LineIdsPerKind = 100_000;

        /// <summary>A mover's line in the journey planner's graph.</summary>
        public static int LineId(PeopleMoverKind kind, int number) => LineIdBase + (int)kind * LineIdsPerKind + number;

        /// <summary>Which kind a graph line id belongs to, or null for a bus, tram or train line.</summary>
        public static PeopleMoverKind? KindOf(int lineId) =>
            lineId < LineIdBase + LineIdsPerKind ? (PeopleMoverKind?)null : (PeopleMoverKind)((lineId - LineIdBase) / LineIdsPerKind);

        /// <summary>The number of a mover's line from its graph line id.</summary>
        public static int NumberOf(int lineId) => (lineId - LineIdBase) % LineIdsPerKind;

        /// <summary>
        /// The stop key of a mover's station (<paramref name="station"/> from 0
        /// along the line): negative, so never a persistent id of a bus stop or
        /// rail station.
        /// </summary>
        public static long StationKey(PeopleMoverKind kind, int number, int station) =>
            -(((long)kind << 40) | ((long)number << 8) | (long)(station + 1));

        /// <summary>
        /// One network of the bus service's graph and the movers' (in the order
        /// given, which the caller keeps stable): the lines are shared, so
        /// headways changed in place show in both.
        /// </summary>
        public static TransitGraph Merge(TransitGraph first, IEnumerable<TransitGraph> more)
        {
            var g = new TransitGraph();
            void Add(TransitGraph from)
            {
                if (from == null)
                {
                    return;
                }

                foreach (TransitGraph.Stop s in from.Stops)
                {
                    g.AddStop(s.Key, s.X, s.Z);
                    if (s.Entrances.Count > 0) g.SetEntrances(s.Key, s.Entrances);
                }

                foreach (TransitGraph.Line l in from.Lines)
                {
                    g.AddLine(l);
                }
            }

            Add(first);
            if (more != null)
            {
                foreach (TransitGraph m in more)
                {
                    Add(m);
                }
            }

            return g;
        }

        /// <summary>The mover running a graph line, or null (a bus, tram or train line).</summary>
        public static IPeopleMover OwnerOf(IReadOnlyList<IPeopleMover> movers, int lineId)
        {
            if (movers == null || lineId < LineIdBase)
            {
                return null;
            }

            foreach (IPeopleMover m in movers)
            {
                if (m.Runs(lineId))
                {
                    return m;
                }
            }

            return null;
        }

        /// <summary>Whether a journey rides any mover's line.</summary>
        public static bool Uses(IReadOnlyList<IPeopleMover> movers, Journey journey)
        {
            if (journey == null)
            {
                return false;
            }

            foreach (TransitLeg leg in journey.Legs)
            {
                if (OwnerOf(movers, leg.Line) != null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Counts a journey's riders on every mover line it rides.</summary>
        public static void CountRiders(IReadOnlyList<IPeopleMover> movers, Journey journey, int riders)
        {
            if (journey == null)
            {
                return;
            }

            foreach (TransitLeg leg in journey.Legs)
            {
                OwnerOf(movers, leg.Line)?.CountRiders(leg.Line, riders);
            }
        }
    }
}
