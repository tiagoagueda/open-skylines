using System.Collections.Generic;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Routing
{
    /// <summary>
    /// Keeps a <see cref="RouteGraph"/> and its <see cref="RouteSearch"/> up to
    /// date for an owner that routes trips: <see cref="Update"/> each time
    /// before searching rebuilds the graph only when a layer changes (a new
    /// travel graph object, or lines whose stops, rounds or running times
    /// changed; the lines may be a new object each time) and otherwise just copies the lines' current headways in.
    /// Not thread-safe: one per owner.
    /// </summary>
    public sealed class RouteNetwork
    {
        TravelGraph m_Walk, m_Bike, m_Car;
        bool m_NoLines;
        ulong m_LinesShape;
        RouteGraph m_Graph;
        RouteSearch m_Search;
        readonly RouteGraphOptions m_Options;

        public RouteNetwork(RouteGraphOptions options = null)
        {
            m_Options = options;
        }

        /// <summary>The current graph (null before the first <see cref="Update"/>).</summary>
        public RouteGraph Graph => m_Graph;

        /// <summary>How many times the graph was rebuilt (for tests and statistics).</summary>
        public int Builds { get; private set; }

        /// <summary>Brings the graph up to date with these layers (any may be null). Returns whether it was rebuilt.</summary>
        public bool Update(TravelGraph walk, TravelGraph bike, TravelGraph car, TransitGraph lines)
        {
            ulong shape = RouteGraphBuilder.ShapeFingerprint(lines);
            if (m_Graph == null || walk != m_Walk || bike != m_Bike || car != m_Car || (lines == null) != m_NoLines || shape != m_LinesShape || m_TollsChanged)
            {
                m_TollsChanged = false;
                m_Walk = walk;
                m_Bike = bike;
                m_Car = car;
                m_NoLines = lines == null;
                m_LinesShape = shape;
                m_Graph = RouteGraphBuilder.Build(walk, bike, car, lines, m_Options, m_CarTolls);
                m_Search = new RouteSearch(m_Graph);
                Builds++;
                return true;
            }

            // Same lines: only their headways may have changed (they are read at search time).
            if (lines != null)
            {
                int l = 0;
                foreach (TransitGraph.Line line in lines.Lines)
                {
                    if (line.Round.Count < 2 || line.LegSeconds.Count < line.Round.Count)
                    {
                        continue;
                    }

                    m_Graph.SetHeadway(l++, line.HeadwaySeconds);
                }
            }

            return false;
        }

        float[] m_CarTolls;
        bool m_TollsChanged;

        /// <summary>
        /// The tolls on the car layer (issue #176): cents a car pays on arriving
        /// at each node of the driving travel graph (null: none). The next
        /// <see cref="Update"/> rebuilds the graph when they differ from the last.
        /// </summary>
        public void SetCarTolls(IReadOnlyList<float> tolls)
        {
            int n = tolls?.Count ?? 0;
            bool same = n == (m_CarTolls?.Length ?? 0);
            for (int i = 0; same && i < n; i++)
            {
                same = tolls[i] == m_CarTolls[i];
            }

            if (same)
            {
                return;
            }

            m_CarTolls = n == 0 ? null : new float[n];
            for (int i = 0; i < n; i++)
            {
                m_CarTolls[i] = tolls[i];
            }

            m_TollsChanged = true;
        }

        /// <summary>The best trip on the current graph; null when there is none (or no graph).</summary>
        public RouteResult Find(in RouteQuery q, RouteCosts costs) => m_Search?.Find(q, costs);

        /// <summary>Nodes the last search settled.</summary>
        public int LastSettled => m_Search?.LastSettled ?? 0;
    }
}
