using System.Collections.Generic;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Accessibility
{
    /// <summary>
    /// Public transport as a <see cref="TravelGraph"/>: the walking graph, plus
    /// a node at every stop (linked on foot to the nearest street corners) and
    /// one at every place of every running line's round. Boarding a line at a
    /// stop waits half its headway; riding takes the line's seconds from place
    /// to place; getting off is free; changing walks between stops through
    /// the streets. So a search on it gives door-to-door times by public
    /// transport and on foot, as <see cref="JourneyPlanner"/> would without
    /// its weights (accessibility counts real minutes, not felt ones).
    /// A rider may stay aboard past a terminus where the line turns round
    /// (the graph does not know where each rider boarded): a little optimistic
    /// on lines with segments.
    /// </summary>
    public static class TransitAccess
    {
        /// <summary>A stop is linked to the street corners within this many metres.</summary>
        public const float StopLinkMetres = 250f;

        /// <summary>At most this many corners per stop.</summary>
        public const int StopLinks = 3;

        /// <summary>
        /// The transit graph over <paramref name="walking"/> (null: stops reached
        /// in a straight line only). Lines that do not run (headway 0) are left out.
        /// </summary>
        public static TravelGraph Build(TravelGraph walking, TransitGraph transit)
        {
            TravelGraph g = walking != null ? walking.Clone() : new TravelGraph();
            if (transit == null)
            {
                return g;
            }

            float perMetre = TravelSearch.WalkDetour / TravelSearch.WalkSpeed;
            var stopNode = new Dictionary<long, int>();
            var near = new List<NodeDistance>();
            foreach (TransitGraph.Stop stop in transit.Stops)
            {
                int s = g.AddNode(stop.X, stop.Z, access: true);
                stopNode[stop.Key] = s;
                if (walking == null)
                {
                    continue;
                }

                walking.Nearest(stop.X, stop.Z, StopLinkMetres, StopLinks, near);
                foreach (NodeDistance n in near)
                {
                    g.AddBothWays(n.Node, s, n.Metres * perMetre);
                }
            }

            foreach (TransitGraph.Line line in transit.Lines)
            {
                int count = line.Round.Count;
                if (line.HeadwaySeconds <= 0 || count < 2 || line.LegSeconds.Count < count)
                {
                    continue;
                }

                var place = new int[count];
                for (int i = 0; i < count; i++)
                {
                    place[i] = -1;
                    if (stopNode.TryGetValue(line.Round[i], out int s))
                    {
                        place[i] = g.AddNode(g.X(s), g.Z(s), access: false);
                        g.AddEdge(s, place[i], line.HeadwaySeconds * 0.5f);
                        g.AddEdge(place[i], s, 0f);
                    }
                }

                for (int i = 0; i < count; i++)
                {
                    int next = (i + 1) % count;
                    if (place[i] >= 0 && place[next] >= 0 && line.SegmentEnd(i) >= i + 1)
                    {
                        g.AddEdge(place[i], place[next], line.LegSeconds[i]);
                    }
                }
            }

            return g;
        }
    }
}
