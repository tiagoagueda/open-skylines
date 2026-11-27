using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Accessibility
{
    /// <summary>The ways of getting about that accessibility is measured for.</summary>
    public enum AccessMode : byte
    {
        Walk = 0,
        Bike = 1,

        /// <summary>Public transport, walking to, between and from the stops.</summary>
        Transit = 2,
        Car = 3,
    }

    /// <summary>The everyday needs a place can meet, for walkability (the "15-minute city").</summary>
    [Flags]
    public enum NeedKinds : byte
    {
        None = 0,
        Work = 1,
        Shops = 2,
        School = 4,
        Health = 8,
        Leisure = 16,
        All = Work | Shops | School | Health | Leisure,
    }

    /// <summary>Something people travel to: a workplace, a shop, a school, with the jobs there.</summary>
    public struct Opportunity
    {
        public float X;
        public float Z;
        public int Jobs;
        public NeedKinds Needs;
    }

    /// <summary>How one mode is measured: its layer, its cells and how a trip gets onto its network.</summary>
    public sealed class AccessModeSettings
    {
        public AccessMode Mode;

        /// <summary>The number layer of jobs within <see cref="AccessibilityLayers.LimitSeconds"/>.</summary>
        public string LayerName;

        public float CellMetres;

        /// <summary>Cells worked out per step of the sweep (the bound on its cost).</summary>
        public int CellsPerStep;

        /// <summary>From a cell's centre onto the network.</summary>
        public AccessRule Access;
    }

    /// <summary>
    /// The accessibility layers (issue #117; docs/design/LAYERS.md,
    /// "Accessibility"), for whoever reads them (land value #109, the map
    /// modes): number layers on the map's <see cref="NumberLayerSet"/>.
    /// <list type="bullet">
    /// <item><c>access-walk</c>, <c>access-bike</c>, <c>access-transit</c>,
    /// <c>access-car</c>: jobs reachable within 30 minutes door to door from
    /// each cell by that mode (a count of jobs; 0 where the network is out of reach).</item>
    /// <item><c>walkability</c>: the share of the five everyday needs
    /// (<see cref="NeedKinds"/>: work, shops, school, health, leisure) within a
    /// 15-minute walk, 0 to 1.</item>
    /// </list>
    /// All are <see cref="NumberLayerKind.Saved"/>: the sweep that fills them
    /// runs a few cells at a time, so what they hold depends on when each cell
    /// was last done, and is saved to replay the same after a load.
    /// </summary>
    public static class AccessibilityLayers
    {
        public const string Walk = "access-walk";
        public const string Bike = "access-bike";
        public const string Transit = "access-transit";
        public const string Car = "access-car";
        public const string Walkability = "walkability";

        /// <summary>Half an hour: the jobs layers count what is reachable within it.</summary>
        public const float LimitSeconds = 30f * 60f;

        /// <summary>A quarter of an hour on foot: walkability counts the needs within it.</summary>
        public const float WalkabilitySeconds = 15f * 60f;

        /// <summary>Cell size of the walking and walkability layers, metres.</summary>
        public const float WalkCellMetres = 32f;

        /// <summary>The modes and their settings, by <see cref="AccessMode"/>.</summary>
        public static readonly AccessModeSettings[] Modes =
        {
            new AccessModeSettings { Mode = AccessMode.Walk, LayerName = Walk, CellMetres = WalkCellMetres, CellsPerStep = 64, Access = AccessRule.Walking(250f) },
            // A minute to get the bike out and lock it at the end.
            new AccessModeSettings { Mode = AccessMode.Bike, LayerName = Bike, CellMetres = 64f, CellsPerStep = 16, Access = AccessRule.Walking(250f, startSeconds: 60f) },
            new AccessModeSettings { Mode = AccessMode.Transit, LayerName = Transit, CellMetres = 64f, CellsPerStep = 16, Access = AccessRule.Walking(250f) },
            // Getting to the car, and parking and walking from it at the end: four minutes.
            new AccessModeSettings { Mode = AccessMode.Car, LayerName = Car, CellMetres = 128f, CellsPerStep = 4, Access = AccessRule.Walking(400f, startSeconds: 240f) },
        };

        public static AccessModeSettings Settings(AccessMode mode) => Modes[(int)mode];

        /// <summary>The jobs layer of a mode (made empty when there is none yet).</summary>
        public static NumberLayer Jobs(NumberLayerSet layers, AccessMode mode)
        {
            AccessModeSettings s = Settings(mode);
            return layers.GetOrCreateMetres(s.LayerName, NumberLayerKind.Saved, s.CellMetres, baseline: 0f, min: 0f, negligible: 0.5f);
        }

        /// <summary>The walkability layer (same cells as the walking one).</summary>
        public static NumberLayer WalkabilityLayer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(Walkability, NumberLayerKind.Saved, WalkCellMetres, baseline: 0f, min: 0f, max: 1f);

        /// <summary>Walkability of the needs met: the share of the five kinds, 0 to 1.</summary>
        public static float WalkabilityOf(NeedKinds needs)
        {
            int n = 0;
            for (int b = (int)needs & (int)NeedKinds.All; b != 0; b &= b - 1)
            {
                n++;
            }

            return n / 5f;
        }
    }

    /// <summary>
    /// Works out accessibility (issue #117): from every cell of each mode's
    /// layer, a <see cref="TravelSearch"/> over that mode's network to half an
    /// hour, counting the jobs at the places reached (each place hangs off its
    /// nearest network node, with the walk from it); from the walking search
    /// also the needs within a quarter of an hour (walkability). Cells are
    /// done a fixed number per <see cref="Step"/>, in a fixed order that
    /// wraps round the map, the place in it given by the step number, so the
    /// cost of a step is bounded and the sweep needs no state of its own: the
    /// layers move towards today's networks and places a few cells at a time.
    /// The owner hands it the graphs (<see cref="SetGraph"/>) and the places
    /// (<see cref="SetOpportunities"/>) when they change. Pure and
    /// deterministic: same graphs, places and steps, same layers.
    /// </summary>
    public sealed class AccessibilityModel
    {
        /// <summary>A place hangs off a node within this many metres (its walk counts).</summary>
        public static readonly AccessRule Egress = AccessRule.Walking(300f, maxNodes: 1);

        sealed class ModeState
        {
            public TravelGraph Graph;
            public TravelSearch Search;

            // Places by node (compressed rows): [First[n], First[n + 1]) of Place and EgressSeconds.
            public int[] First;
            public int[] Place;
            public float[] EgressSeconds;
        }

        readonly ModeState[] m_Modes = new ModeState[AccessibilityLayers.Modes.Length];
        readonly List<Opportunity> m_Places = new List<Opportunity>();
        readonly List<NodeDistance> m_Near = new List<NodeDistance>();

        public AccessibilityModel()
        {
            for (int i = 0; i < m_Modes.Length; i++)
            {
                m_Modes[i] = new ModeState();
            }
        }

        public IReadOnlyList<Opportunity> Places => m_Places;

        public TravelGraph GraphOf(AccessMode mode) => m_Modes[(int)mode].Graph;

        /// <summary>A mode's network (null: none, its layer empties).</summary>
        public void SetGraph(AccessMode mode, TravelGraph graph)
        {
            ModeState m = m_Modes[(int)mode];
            m.Graph = graph != null && graph.NodeCount > 0 ? graph : null;
            m.Search = m.Graph != null ? new TravelSearch(m.Graph) : null;
            m.First = null;
        }

        /// <summary>The places people travel to, in a fixed order (by persistent id).</summary>
        public void SetOpportunities(IEnumerable<Opportunity> places)
        {
            m_Places.Clear();
            if (places != null)
            {
                foreach (Opportunity p in places)
                {
                    if (p.Jobs > 0 || p.Needs != NeedKinds.None)
                    {
                        m_Places.Add(p);
                    }
                }
            }

            foreach (ModeState m in m_Modes)
            {
                m.First = null;
            }
        }

        void Index(ModeState m)
        {
            if (m.First != null || m.Graph == null)
            {
                return;
            }

            int nodes = m.Graph.NodeCount;
            var nodeOf = new int[m_Places.Count];
            var egress = new float[m_Places.Count];
            var first = new int[nodes + 1];
            for (int p = 0; p < m_Places.Count; p++)
            {
                nodeOf[p] = -1;
                if (m.Graph.Nearest(m_Places[p].X, m_Places[p].Z, Egress.RadiusMetres, 1, m_Near) > 0)
                {
                    nodeOf[p] = m_Near[0].Node;
                    egress[p] = m_Near[0].Metres * Egress.SecondsPerMetre;
                    first[nodeOf[p] + 1]++;
                }
            }

            for (int n = 0; n < nodes; n++)
            {
                first[n + 1] += first[n];
            }

            var fill = new int[nodes];
            var place = new int[first[nodes]];
            var seconds = new float[first[nodes]];
            for (int p = 0; p < m_Places.Count; p++)
            {
                int n = nodeOf[p];
                if (n < 0)
                {
                    continue;
                }

                int at = first[n] + fill[n]++;
                place[at] = p;
                seconds[at] = egress[p];
            }

            m.Place = place;
            m.EgressSeconds = seconds;
            m.First = first;
        }

        /// <summary>
        /// Jobs reachable from (x, z) by <paramref name="mode"/> within
        /// <paramref name="limitSeconds"/>, and the needs met within
        /// <paramref name="needsSeconds"/> (0: none counted). False, with
        /// nothing, when the mode's network is out of reach.
        /// </summary>
        public bool Measure(AccessMode mode, float x, float z, float limitSeconds, float needsSeconds, out float jobs, out NeedKinds needs)
        {
            jobs = 0f;
            needs = NeedKinds.None;
            ModeState m = m_Modes[(int)mode];
            if (m.Graph == null)
            {
                return false;
            }

            Index(m);
            TravelSearch search = m.Search;
            if (!search.From(x, z, AccessibilityLayers.Settings(mode).Access, limitSeconds))
            {
                return false;
            }

            double sum = 0.0;
            IReadOnlyList<int> settled = search.Settled;
            for (int s = 0; s < settled.Count; s++)
            {
                int node = settled[s];
                float t = search.SecondsTo(node);
                for (int k = m.First[node]; k < m.First[node + 1]; k++)
                {
                    float arrive = t + m.EgressSeconds[k];
                    if (arrive > limitSeconds)
                    {
                        continue;
                    }

                    Opportunity p = m_Places[m.Place[k]];
                    sum += p.Jobs;
                    if (arrive <= needsSeconds)
                    {
                        needs |= p.Needs;
                    }
                }
            }

            jobs = (float)sum;
            return true;
        }

        /// <summary>
        /// One step of the sweep: for each mode, the next
        /// <see cref="AccessModeSettings.CellsPerStep"/> cells of its layer
        /// (where they are in the sweep comes from <paramref name="step"/>).
        /// Returns the nodes settled (the work done).
        /// </summary>
        public int Step(NumberLayerSet layers, long step)
        {
            int work = 0;
            foreach (AccessModeSettings s in AccessibilityLayers.Modes)
            {
                work += StepMode(layers, s, step, s.CellsPerStep);
            }

            return work;
        }

        /// <summary>Every cell of every layer at once (tests, tools, a new map's first look).</summary>
        public int SweepAll(NumberLayerSet layers)
        {
            int work = 0;
            foreach (AccessModeSettings s in AccessibilityLayers.Modes)
            {
                NumberLayer layer = AccessibilityLayers.Jobs(layers, s.Mode);
                work += StepMode(layers, s, 0, layer.CellsX * layer.CellsZ);
            }

            return work;
        }

        int StepMode(NumberLayerSet layers, AccessModeSettings s, long step, int cells)
        {
            NumberLayer layer = AccessibilityLayers.Jobs(layers, s.Mode);
            NumberLayer walkability = s.Mode == AccessMode.Walk ? AccessibilityLayers.WalkabilityLayer(layers) : null;
            ModeState m = m_Modes[(int)s.Mode];
            if (m.Graph == null || m_Places.Count == 0)
            {
                if (!layer.IsEmpty) layer.Clear();
                if (walkability != null && !walkability.IsEmpty) walkability.Clear();
                return 0;
            }

            long total = (long)layer.CellsX * layer.CellsZ;
            if (total <= 0)
            {
                return 0;
            }

            cells = (int)Math.Min(cells, total);
            long start = (step % total + total) % total * cells % total;
            int work = 0;
            float needsSeconds = walkability != null ? AccessibilityLayers.WalkabilitySeconds : 0f;
            for (int c = 0; c < cells; c++)
            {
                long index = (start + c) % total;
                int i = (int)(index % layer.CellsX), j = (int)(index / layer.CellsX);
                Measure(s.Mode, layer.CellX(i), layer.CellZ(j), AccessibilityLayers.LimitSeconds, needsSeconds, out float jobs, out NeedKinds needs);
                work += m.Search.Settled.Count;
                layer.Set(i, j, jobs);
                walkability?.Set(i, j, AccessibilityLayers.WalkabilityOf(needs));
            }

            layer.Flush();
            walkability?.Flush();
            return work;
        }
    }
}
