using System.Collections.Generic;
using OpenSquare.Core.Accessibility;
using OpenSquare.Core.Services;

namespace OpenSquare.Core.Transit
{
    /// <summary>
    /// Who lives within a walk of the stops of a line being drawn (issue #724):
    /// what the line tool shows before the line is opened. With the streets
    /// (<see cref="StopWalks"/>, issue #829) a home is in a stop's catchment
    /// when the walk along the streets and paths from the stop, then straight
    /// to the door, takes no longer than the journey planner allows for the
    /// line's mode (<see cref="TransitModes.WalkReachMetres"/>): a home across
    /// a river is out when the bridge is far. Without them (no street near the
    /// stop or near the home, or no graph at all) the straight-line reach
    /// stands. A home is <em>new</em> when no stop of a line already open
    /// reaches it the same way. It only reads; nothing of it is saved.
    /// </summary>
    public sealed class StopCatchment
    {
        /// <summary>Street pieces kept for drawing at most.</summary>
        public const int MaxStreets = 4000;

        /// <summary>A stop of a line already open, with how far people walk to it.</summary>
        public struct Served
        {
            public float X;
            public float Z;
            public float Reach;

            public Served(float x, float z, float reach)
            {
                X = x;
                Z = z;
                Reach = reach;
            }
        }

        /// <summary>The homes in a catchment that no open line's stop reaches.</summary>
        public readonly List<ServiceSite> Newly = new List<ServiceSite>();

        /// <summary>The pieces of street walked from the stops (both ends reached), for drawing; empty without streets.</summary>
        public readonly List<(float x0, float z0, float x1, float z1)> Streets = new List<(float x0, float z0, float x1, float z1)>();

        /// <summary>Households within reach of the stops; a home near several counts once.</summary>
        public int Households { get; private set; }

        /// <summary>Residents of <see cref="Households"/>.</summary>
        public long Residents { get; private set; }

        /// <summary>Of <see cref="Households"/>, those no open line reaches yet.</summary>
        public int NewHouseholds { get; private set; }

        /// <summary>Of <see cref="Residents"/>, those no open line reaches yet.</summary>
        public long NewResidents { get; private set; }

        // The walks of the last count, one per stop (null: straight line), and the most walk left at each street node.
        readonly List<StopWalks.Walk> m_Walks = new List<StopWalks.Walk>();
        readonly List<StopWalks.Walk> m_ServedWalks = new List<StopWalks.Walk>();
        readonly List<int> m_Touched = new List<int>();
        readonly List<int> m_ServedTouched = new List<int>();
        float[] m_Slack, m_ServedSlack;
        TravelGraph m_Graph;

        /// <summary>Whether the last count walked the streets from stop <paramref name="stop"/> (else it used the straight line).</summary>
        public bool AlongStreets(int stop) => stop >= 0 && stop < m_Walks.Count && m_Walks[stop] != null;

        /// <summary>Counts the homes within <paramref name="reach"/> straight metres of <paramref name="stops"/>.</summary>
        public void Count(IReadOnlyList<(float x, float z)> stops, float reach, IReadOnlyList<Served> served, IReadOnlyList<ServiceSite> sites) =>
            Count(stops, reach, served, sites, null);

        /// <summary>
        /// Counts the homes within a walk of <paramref name="stops"/>: along the
        /// streets of <paramref name="walks"/> where there are any, else within
        /// <paramref name="reach"/> straight metres.
        /// </summary>
        public void Count(IReadOnlyList<(float x, float z)> stops, float reach, IReadOnlyList<Served> served, IReadOnlyList<ServiceSite> sites, StopWalks walks)
        {
            Newly.Clear();
            Streets.Clear();
            m_Walks.Clear();
            m_ServedWalks.Clear();
            Households = NewHouseholds = 0;
            Residents = NewResidents = 0;
            Prepare(walks);
            if (stops == null || stops.Count == 0 || sites == null || !(reach > 0f)) return;

            for (int i = 0; i < stops.Count; i++)
            {
                StopWalks.Walk w = walks?.From(stops[i].x, stops[i].z, reach);
                m_Walks.Add(w);
                Spread(w, m_Slack, m_Touched);
            }

            for (int i = 0; served != null && i < served.Count; i++)
            {
                StopWalks.Walk w = walks?.From(served[i].X, served[i].Z, served[i].Reach);
                m_ServedWalks.Add(w);
                Spread(w, m_ServedSlack, m_ServedTouched);
            }

            var noDoors = new StopWalks.Doors { A = -1, B = -1 };
            foreach (ServiceSite site in sites)
            {
                StopWalks.Doors doors = walks != null ? walks.DoorsOf(site.Key, site.X, site.Z) : noDoors;
                bool near = OnStreet(doors, m_Slack);
                for (int i = 0; i < stops.Count && !near; i++)
                {
                    // The straight line where this stop has no walk, or the home no street.
                    if (m_Walks[i] == null || !doors.Any) near = Within(stops[i].x - site.X, stops[i].z - site.Z, reach);
                }

                if (!near) continue;
                Households += site.Households;
                Residents += site.Residents;

                bool already = OnStreet(doors, m_ServedSlack);
                for (int i = 0; served != null && i < served.Count && !already; i++)
                {
                    if (m_ServedWalks[i] == null || !doors.Any) already = Within(served[i].X - site.X, served[i].Z - site.Z, served[i].Reach);
                }

                if (already) continue;
                NewHouseholds += site.Households;
                NewResidents += site.Residents;
                Newly.Add(site);
            }

            CollectStreets();
        }

        /// <summary>Sizes the per-node arrays to the graph and forgets the last count's walks.</summary>
        void Prepare(StopWalks walks)
        {
            TravelGraph graph = walks?.Streets;
            if (graph != m_Graph)
            {
                m_Graph = graph;
                m_Slack = graph == null ? null : new float[graph.NodeCount];
                m_ServedSlack = graph == null ? null : new float[graph.NodeCount];
                m_Touched.Clear();
                m_ServedTouched.Clear();
                Fill(m_Slack);
                Fill(m_ServedSlack);
                return;
            }

            if (m_Slack == null) return;
            foreach (int n in m_Touched) m_Slack[n] = float.NegativeInfinity;
            foreach (int n in m_ServedTouched) m_ServedSlack[n] = float.NegativeInfinity;
            m_Touched.Clear();
            m_ServedTouched.Clear();
        }

        static void Fill(float[] slack)
        {
            for (int i = 0; slack != null && i < slack.Length; i++) slack[i] = float.NegativeInfinity;
        }

        /// <summary>Keeps the most walk left at each node a walk reached.</summary>
        static void Spread(StopWalks.Walk w, float[] slack, List<int> touched)
        {
            if (w == null || slack == null) return;
            for (int i = 0; i < w.Nodes.Length; i++)
            {
                int n = w.Nodes[i];
                if (float.IsNegativeInfinity(slack[n])) touched.Add(n);
                if (w.Slack[i] > slack[n]) slack[n] = w.Slack[i];
            }
        }

        /// <summary>Whether a walk reaches a door of the home with time to spare.</summary>
        static bool OnStreet(StopWalks.Doors doors, float[] slack)
        {
            if (slack == null || !doors.Any) return false;
            if (slack[doors.A] >= doors.SecondsA) return true;
            return doors.B >= 0 && slack[doors.B] >= doors.SecondsB;
        }

        /// <summary>The street pieces with both ends reached by the stops' walks, each once.</summary>
        void CollectStreets()
        {
            if (m_Graph == null) return;
            foreach (int n in m_Touched)
            {
                m_Graph.EdgesFrom(n, out int start, out int end);
                for (int e = start; e < end; e++)
                {
                    int to = m_Graph.EdgeTo(e);
                    if (to <= n || float.IsNegativeInfinity(m_Slack[to])) continue;
                    Streets.Add((m_Graph.X(n), m_Graph.Z(n), m_Graph.X(to), m_Graph.Z(to)));
                    if (Streets.Count >= MaxStreets) return;
                }
            }
        }

        static bool Within(float dx, float dz, float reach) => dx * dx + dz * dz <= reach * reach;
    }
}
