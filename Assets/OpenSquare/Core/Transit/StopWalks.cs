using System.Collections.Generic;
using OpenSquare.Core.Accessibility;

namespace OpenSquare.Core.Transit
{
    /// <summary>
    /// Walks from stops along the streets and paths (issue #829): from the
    /// street nodes near a stop, a shortest-path search over the walking
    /// <see cref="TravelGraph"/>, stopped at the walk the journey planner
    /// allows to a stop of that kind (<see cref="LimitSeconds"/>). Each walk
    /// is kept per stop place and reach, and the homes' nearest street
    /// nodes per home, for as long as the graph lives: make a new one when
    /// the network changes. It only reads the graph; nothing of it is saved.
    /// </summary>
    public sealed class StopWalks
    {
        /// <summary>A stop this close to a street (straight line) walks from it, metres; as the route graph links stops.</summary>
        public const float StreetMetres = 250f;

        /// <summary>A home this close to a street node (straight line) is on that street, metres.</summary>
        public const float DoorMetres = 100f;

        /// <summary>
        /// Another street node is a start of a stop's walk, or a door of a home,
        /// only when at most this much further than the nearest, metres: so a
        /// walk does not start on the far bank of a river or across a railway.
        /// </summary>
        public const float NearMarginMetres = 40f;

        /// <summary>The nearest street nodes a walk may start from.</summary>
        public const int StartNodes = 4;

        /// <summary>Walks kept at most; all are dropped when more are asked for.</summary>
        public const int MaxWalks = 4096;

        /// <summary>The street nodes a walk reached and the seconds of walk left at each (at least 0).</summary>
        public sealed class Walk
        {
            public readonly int[] Nodes;
            public readonly float[] Slack;

            public Walk(int[] nodes, float[] slack)
            {
                Nodes = nodes;
                Slack = slack;
            }
        }

        /// <summary>Up to two street nodes a home is reached from, with the seconds from each to the door (node -1: none).</summary>
        public struct Doors
        {
            public int A;
            public float SecondsA;
            public int B;
            public float SecondsB;

            public bool Any => A >= 0;
        }

        readonly TravelGraph m_Streets;
        readonly TravelSearch m_Search;
        readonly Dictionary<(float, float, float), Walk> m_Walks = new Dictionary<(float, float, float), Walk>();
        readonly Dictionary<long, Doors> m_Doors = new Dictionary<long, Doors>();
        readonly List<NodeDistance> m_Near = new List<NodeDistance>();

        public StopWalks(TravelGraph streets)
        {
            m_Streets = streets ?? throw new System.ArgumentNullException(nameof(streets));
            m_Search = new TravelSearch(streets);
        }

        /// <summary>The walking graph.</summary>
        public TravelGraph Streets => m_Streets;

        /// <summary>Walks searched so far (not taken from the ones kept).</summary>
        public int Searches { get; private set; }

        /// <summary>Seconds of walk allowed to a stop people walk <paramref name="reach"/> straight metres to (as <see cref="JourneyPlanner.WalkSeconds"/>).</summary>
        public static float LimitSeconds(float reach) => JourneyPlanner.WalkSeconds(reach);

        /// <summary>Seconds to walk <paramref name="metres"/> straight, off the streets (from a stop to a street, from a street to a door).</summary>
        public static float StraightSeconds(float metres) => metres * TravelSearch.WalkDetour / TravelSearch.WalkSpeed;

        /// <summary>
        /// The walk from a stop at (x, z) out to <paramref name="reach"/>, from
        /// the nearest street nodes (<see cref="NearMarginMetres"/>); null when
        /// no street is within <see cref="StreetMetres"/> (then the straight
        /// line stands).
        /// </summary>
        public Walk From(float x, float z, float reach)
        {
            if (!(reach > 0f))
            {
                return null;
            }

            (float, float, float) key = (x, z, reach);
            if (m_Walks.TryGetValue(key, out Walk kept))
            {
                return kept;
            }

            if (m_Walks.Count >= MaxWalks)
            {
                m_Walks.Clear();
            }

            Searches++;
            Walk walk = null;
            float limit = LimitSeconds(reach);
            int found = m_Streets.Nearest(x, z, StreetMetres, StartNodes, m_Near);
            if (found > 0)
            {
                m_Search.Clear();
                foreach (NodeDistance n in m_Near)
                {
                    if (n.Metres <= m_Near[0].Metres + NearMarginMetres) m_Search.AddStart(n.Node, StraightSeconds(n.Metres));
                }

                m_Search.Run(limit);
                IReadOnlyList<int> settled = m_Search.Settled;
                var nodes = new int[settled.Count];
                var slack = new float[settled.Count];
                for (int i = 0; i < nodes.Length; i++)
                {
                    nodes[i] = settled[i];
                    slack[i] = limit - m_Search.SecondsTo(settled[i]);
                }

                walk = new Walk(nodes, slack);
            }

            m_Walks[key] = walk;
            return walk;
        }

        /// <summary>The street nodes of a home (kept by its key); none when no street is within <see cref="DoorMetres"/>.</summary>
        public Doors DoorsOf(long key, float x, float z)
        {
            if (m_Doors.TryGetValue(key, out Doors kept))
            {
                return kept;
            }

            var doors = new Doors { A = -1, B = -1 };
            int found = m_Streets.Nearest(x, z, DoorMetres, 2, m_Near);
            if (found > 0)
            {
                doors.A = m_Near[0].Node;
                doors.SecondsA = StraightSeconds(m_Near[0].Metres);
                if (found > 1 && m_Near[1].Metres <= m_Near[0].Metres + NearMarginMetres)
                {
                    doors.B = m_Near[1].Node;
                    doors.SecondsB = StraightSeconds(m_Near[1].Metres);
                }
            }

            m_Doors[key] = doors;
            return doors;
        }
    }
}
