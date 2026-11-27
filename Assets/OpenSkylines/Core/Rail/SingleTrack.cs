using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Rail
{
    /// <summary>
    /// Single-track working (#204): which blocks of track are single-track
    /// sections, and what a train claims on its way, so two trains facing each
    /// other meet at a passing place (a loop, or a station with two tracks)
    /// instead of waiting on each other for good.
    /// <para>
    /// A block is a stretch of track between two junctions. A single-track
    /// section is a two-way track no train can get round: a bridge of the track
    /// graph (junctions joined by blocks). Every other block is a passing place:
    /// a one-way track of a double line, or a two-way track with another way
    /// beside it (the two tracks of a loop or a station).
    /// </para>
    /// </summary>
    public static class SingleTrack
    {
        /// <summary>One block of track between two junctions; <see cref="TwoWay"/> when trains run it both ways.</summary>
        public readonly struct Track
        {
            public readonly long Block;
            public readonly int From;
            public readonly int To;
            public readonly bool TwoWay;

            public Track(long block, int from, int to, bool twoWay)
            {
                Block = block;
                From = from;
                To = to;
                TwoWay = twoWay;
            }
        }

        /// <summary>
        /// The single-track sections among <paramref name="tracks"/>: two-way
        /// blocks that are bridges of the track graph. A block listed more than
        /// once (a two-way track's lane each way) counts once, two-way if any of
        /// its lanes is.
        /// </summary>
        public static HashSet<long> Sections(IEnumerable<Track> tracks)
        {
            var index = new Dictionary<long, int>();
            var edges = new List<Track>();
            foreach (Track t in tracks)
            {
                if (index.TryGetValue(t.Block, out int at))
                {
                    if (t.TwoWay && !edges[at].TwoWay) edges[at] = new Track(edges[at].Block, edges[at].From, edges[at].To, true);
                    continue;
                }

                index[t.Block] = edges.Count;
                edges.Add(t);
            }

            var adjacent = new Dictionary<int, List<(int to, int edge)>>();
            void Link(int a, int b, int edge)
            {
                if (!adjacent.TryGetValue(a, out List<(int, int)> list)) adjacent[a] = list = new List<(int, int)>();
                list.Add((b, edge));
            }

            for (int e = 0; e < edges.Count; e++)
            {
                Link(edges[e].From, edges[e].To, e);
                if (edges[e].From != edges[e].To) Link(edges[e].To, edges[e].From, e);
            }

            // Bridges (Tarjan), without recursion; roots in junction order so the walk is the same every time.
            var nodes = new List<int>(adjacent.Keys);
            nodes.Sort();
            var discovered = new Dictionary<int, int>();
            var low = new Dictionary<int, int>();
            var bridges = new HashSet<int>();
            int time = 0;
            var stack = new Stack<(int node, int via, int next)>();
            foreach (int root in nodes)
            {
                if (discovered.ContainsKey(root)) continue;
                discovered[root] = low[root] = time++;
                stack.Push((root, -1, 0));
                while (stack.Count > 0)
                {
                    (int node, int via, int next) = stack.Pop();
                    List<(int to, int edge)> around = adjacent[node];
                    if (next < around.Count)
                    {
                        stack.Push((node, via, next + 1));
                        (int to, int edge) = around[next];
                        if (edge == via) continue;
                        if (discovered.TryGetValue(to, out int seen))
                        {
                            low[node] = Math.Min(low[node], seen);
                        }
                        else
                        {
                            discovered[to] = low[to] = time++;
                            stack.Push((to, edge, 0));
                        }
                    }
                    else if (via >= 0)
                    {
                        int parent = edges[via].From == node ? edges[via].To : edges[via].From;
                        low[parent] = Math.Min(low[parent], low[node]);
                        if (low[node] > discovered[parent]) bridges.Add(via);
                    }
                }
            }

            var sections = new HashSet<long>();
            foreach (int e in bridges)
            {
                if (edges[e].TwoWay) sections.Add(edges[e].Block);
            }

            return sections;
        }

        /// <summary>
        /// The blocks a train claims for a leg (<paramref name="leg"/>, in order,
        /// ending where it stops): the leg's own, and when it stops inside a
        /// single-track section, the rest of that section on its way on
        /// (<paramref name="beyond"/>: the blocks of its following legs, in
        /// order) up to and including the next passing place, so no train
        /// coming the other way gets into the section while it stands there.
        /// <paramref name="onward"/> is what was added beyond the leg;
        /// <paramref name="reached"/> whether a passing place ends the claim
        /// (false when the way on runs out first: no passing place on it).
        /// </summary>
        public static List<long> Claim(IReadOnlyList<long> leg, IReadOnlyList<long> beyond, ISet<long> sections, out List<long> onward, out bool reached)
        {
            var claim = new List<long>(leg);
            onward = new List<long>();
            reached = true;
            if (leg.Count == 0 || !sections.Contains(leg[leg.Count - 1])) return claim;
            reached = false;
            foreach (long b in beyond)
            {
                if (!claim.Contains(b))
                {
                    claim.Add(b);
                    onward.Add(b);
                }

                if (!sections.Contains(b))
                {
                    reached = true;
                    break;
                }
            }

            return claim;
        }

        /// <summary>
        /// Where a train whose way (<paramref name="way"/>, its blocks in order,
        /// the first where it stands) is not all free may go meanwhile: the index
        /// of the farthest passing place just before a single-track section that
        /// it reaches on free track, to wait there for the section; -1 when
        /// there is none beyond where it stands.
        /// </summary>
        public static int HoldAt(IReadOnlyList<long> way, ISet<long> sections, Func<long, bool> free)
        {
            int best = -1;
            for (int i = 0; i < way.Count; i++)
            {
                if (!free(way[i])) break;
                if (i >= 1 && i + 1 < way.Count && !sections.Contains(way[i]) && sections.Contains(way[i + 1])) best = i;
            }

            return best;
        }

        /// <summary>
        /// Which of two trains wanting the same track goes first: the one that
        /// asked first, then the lower line number, then the lower vehicle of
        /// its line. True when (<paramref name="sinceA"/>, <paramref name="lineA"/>,
        /// <paramref name="runA"/>) comes before the other.
        /// </summary>
        public static bool Before(ulong sinceA, int lineA, int runA, ulong sinceB, int lineB, int runB)
        {
            if (sinceA != sinceB) return sinceA < sinceB;
            if (lineA != lineB) return lineA < lineB;
            return runA < runB;
        }
    }
}
