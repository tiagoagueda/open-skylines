using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Routing
{
    /// <summary>
    /// Route costs for a commute (issue #179): as <see cref="RouteCosts"/>, but a
    /// boarding waits half the line's headway at the morning peak
    /// (<see cref="CommuteHeadway"/>) rather than now, so a line that does not run
    /// at night still counts for a job taken at midnight. Lines it gives no
    /// headway for (0) wait as now.
    /// </summary>
    public sealed class CommuteRouteCosts : RouteCosts
    {
        /// <summary>Seconds between vehicles of a line at the commute peak; 0: as now. Null: every line as now.</summary>
        public Func<RouteLine, int> CommuteHeadway;

        /// <summary>The commute costs of a country's travellers, from its mode choice table.</summary>
        public static CommuteRouteCosts From(Transit.ModeChoiceParams p, Func<RouteLine, int> commuteHeadway)
        {
            RouteCosts basis = RouteCosts.From(p);
            return new CommuteRouteCosts
            {
                ValueOfTimeCentsPerHour = basis.ValueOfTimeCentsPerHour,
                CarCentsPerKm = basis.CarCentsPerKm,
                UnparkSeconds = basis.UnparkSeconds,
                ParkSeconds = basis.ParkSeconds,
                CommuteHeadway = commuteHeadway,
            };
        }

        /// <summary>The headway a boarding waits for: the peak's when known, else the current one.</summary>
        public int HeadwayOf(RouteLine line)
        {
            int peak = CommuteHeadway?.Invoke(line) ?? 0;
            return peak > 0 ? peak : line.HeadwaySeconds;
        }

        public override float Seconds(in RouteEdge e, RouteGraph graph)
        {
            if (e.Kind == RouteEdgeKind.Board)
            {
                int headway = HeadwayOf(graph.Lines[e.Line]);
                return headway > 0 ? e.Seconds + headway * 0.5f : float.PositiveInfinity;
            }

            return base.Seconds(e, graph);
        }
    }

    /// <summary>
    /// Door-to-door public transport commute times (issue #179), cached per pair
    /// of <see cref="CellMetres"/> squares: each is searched once, walking and
    /// public transport (<c>Walk | Transit</c>), between the squares' centres, so
    /// a time depends only on the squares and on the network and its peak
    /// headways, never on which query came first (a loaded game gets the same
    /// times). The cache starts again when the graph or a headway changes, or
    /// past <see cref="MaxCached"/> pairs. A trip that walks all the way counts:
    /// walking is a way to work too.
    /// </summary>
    public sealed class TransitCommuteTable
    {
        /// <summary>Side of the squares times are cached for, metres.</summary>
        public const float CellMetres = 200f;

        /// <summary>Pairs kept at most.</summary>
        public const int MaxCached = 100_000;

        readonly Dictionary<(int, int, int, int), int> m_Cache = new Dictionary<(int, int, int, int), int>();
        RouteGraph m_Graph;
        ulong m_Stamp;

        /// <summary>Searches made so far (for tests and profiling).</summary>
        public int Searches { get; private set; }

        /// <summary>Pairs cached now.</summary>
        public int Cached => m_Cache.Count;

        /// <summary>The square a coordinate falls in.</summary>
        public static int CellOf(float metres) => (int)Math.Floor(metres / CellMetres);

        /// <summary>The centre of a square, as a coordinate.</summary>
        public static float CentreOf(int cell) => (cell + 0.5f) * CellMetres;

        /// <summary>
        /// Seconds from (<paramref name="fromX"/>, <paramref name="fromZ"/>) to
        /// (<paramref name="toX"/>, <paramref name="toZ"/>) on <paramref name="routes"/>'
        /// current graph with <paramref name="costs"/>; -1 without a graph or a way.
        /// </summary>
        public int Seconds(RouteNetwork routes, CommuteRouteCosts costs, float fromX, float fromZ, float toX, float toZ)
        {
            Refresh(routes, costs);
            return Lookup(fromX, fromZ, toX, toZ);
        }

        RouteNetwork m_Routes;
        CommuteRouteCosts m_Costs;

        /// <summary>Times the network was checked for changes (<see cref="Refresh"/>; for tests and profiling).</summary>
        public int Refreshes { get; private set; }

        /// <summary>
        /// Checks <paramref name="routes"/>' graph and the peak headways of
        /// <paramref name="costs"/> against the cached times (a walk over every
        /// line) and starts the cache again when they changed; the next
        /// <see cref="Lookup"/>s use them. An owner asking many times while
        /// nothing can change (one simulation tick, issue #551) refreshes once
        /// and then only looks up.
        /// </summary>
        public void Refresh(RouteNetwork routes, CommuteRouteCosts costs)
        {
            Refreshes++;
            m_Routes = routes;
            m_Costs = costs;
            RouteGraph graph = routes?.Graph;
            if (graph == null || costs == null)
            {
                return;
            }

            ulong stamp = Stamp(graph, costs);
            if (graph != m_Graph || stamp != m_Stamp)
            {
                m_Graph = graph;
                m_Stamp = stamp;
                m_Cache.Clear();
            }
        }

        /// <summary>
        /// Seconds between two places on the network and costs of the last
        /// <see cref="Refresh"/>, without checking them again; -1 without a
        /// graph or a way.
        /// </summary>
        public int Lookup(float fromX, float fromZ, float toX, float toZ)
        {
            RouteNetwork routes = m_Routes;
            CommuteRouteCosts costs = m_Costs;
            RouteGraph graph = routes?.Graph;
            if (graph == null || costs == null)
            {
                return -1;
            }

            if (graph != m_Graph)
            {
                // Rebuilt since (a new graph object): never answer from another graph's times.
                Refresh(routes, costs);
            }

            if (m_Cache.Count >= MaxCached)
            {
                m_Cache.Clear();
            }

            var key = (CellOf(fromX), CellOf(fromZ), CellOf(toX), CellOf(toZ));
            if (m_Cache.TryGetValue(key, out int seconds))
            {
                return seconds;
            }

            Searches++;
            var q = new RouteQuery(CentreOf(key.Item1), CentreOf(key.Item2), CentreOf(key.Item3), CentreOf(key.Item4), RouteModes.Walk | RouteModes.Transit);
            RouteResult result = routes.Find(q, costs);
            seconds = result == null || float.IsInfinity(result.Seconds) || float.IsNaN(result.Seconds) ? -1 : (int)Math.Ceiling(result.Seconds);
            m_Cache[key] = seconds;
            return seconds;
        }

        /// <summary>A fingerprint of the headways a commute waits for, line by line.</summary>
        static ulong Stamp(RouteGraph graph, CommuteRouteCosts costs)
        {
            ulong h = 14695981039346656037UL;
            foreach (RouteLine line in graph.Lines)
            {
                h = (h ^ (uint)line.Id) * 1099511628211UL;
                h = (h ^ (uint)costs.HeadwayOf(line)) * 1099511628211UL;
            }

            return h;
        }
    }
}
