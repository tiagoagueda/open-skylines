using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// How trolleybus wires join up at a junction (see docs/TRANSIT.md,
    /// "Trams and trolleybuses"). Each street with trolleybus wires is an
    /// <see cref="Arm"/> of the junction, with a pair of wires coming in and
    /// a pair going out. Every way from a wired street into another wired
    /// street gets its own pair of wires through the junction (a
    /// <see cref="Run"/>), the same ways the trolleybuses route by (a turn
    /// between two wired lanes is under the wire). Where one approach's wires
    /// split for several exits a <b>turnout</b> (a switch the trolley poles
    /// are steered through) is hung, where several meet on one exit a
    /// <b>merge</b>, and where two runs cross each other a <b>crossing</b>.
    /// Where a wired street meets streets without wires a dual-mode
    /// trolleybus changes over: the wire coming in <b>ends</b> (the poles come
    /// down) and the wire going out starts with a <b>pole funnel</b>, the
    /// pole switch that guides the poles back up onto the wires. Pure: the
    /// wire presenter draws the plan.
    /// </summary>
    public static class TrolleyWires
    {
        /// <summary>
        /// One street at the junction. Angles are where its wires meet the
        /// junction, seen from the junction's centre (radians, any consistent
        /// turning sense): only their order around the junction matters.
        /// </summary>
        public struct Arm
        {
            /// <summary>Whether the street carries trolleybus wires.</summary>
            public bool Wired;

            /// <summary>Whether vehicles come into the junction by it, and where.</summary>
            public bool HasIn;
            public float InAngle;

            /// <summary>Whether vehicles leave the junction by it, and where.</summary>
            public bool HasOut;
            public float OutAngle;
        }

        /// <summary>A pair of wires through the junction, from one arm's incoming wires to another arm's outgoing ones.</summary>
        public readonly struct Run : IEquatable<Run>
        {
            public readonly int From, To;

            public Run(int from, int to)
            {
                From = from;
                To = to;
            }

            public bool Equals(Run other) => From == other.From && To == other.To;

            public override bool Equals(object obj) => obj is Run other && Equals(other);

            public override int GetHashCode() => From * 397 ^ To;

            public override string ToString() => From + "->" + To;
        }

        /// <summary>The wiring of one junction.</summary>
        public sealed class Plan
        {
            /// <summary>Every pair of wires through the junction, ordered by approach then exit.</summary>
            public readonly List<Run> Runs = new List<Run>();

            /// <summary>
            /// Turnouts: (arm, branches) for each approach whose wires split
            /// into more than one run. An approach with n runs needs n - 1 turnouts.
            /// </summary>
            public readonly List<(int arm, int branches)> Turnouts = new List<(int, int)>();

            /// <summary>Merges: (arm, branches) for each exit more than one run feeds; n runs need n - 1 merges.</summary>
            public readonly List<(int arm, int branches)> Merges = new List<(int, int)>();

            /// <summary>Crossings: pairs of runs (indices into <see cref="Runs"/>) whose wires cross.</summary>
            public readonly List<(int a, int b)> Crossings = new List<(int, int)>();

            /// <summary>Wired arms whose incoming wires end here, as a trolleybus may go on along a street without wires.</summary>
            public readonly List<int> WireEnds = new List<int>();

            /// <summary>Wired arms whose outgoing wires start with a pole funnel, for trolleybuses coming from a street without wires.</summary>
            public readonly List<int> PoleFunnels = new List<int>();

            /// <summary>Turnouts counting each branch beyond the first.</summary>
            public int TurnoutCount
            {
                get
                {
                    int n = 0;
                    foreach ((int _, int branches) in Turnouts) n += branches - 1;
                    return n;
                }
            }

            /// <summary>Merges counting each branch beyond the first.</summary>
            public int MergeCount
            {
                get
                {
                    int n = 0;
                    foreach ((int _, int branches) in Merges) n += branches - 1;
                    return n;
                }
            }
        }

        /// <summary>
        /// The wiring of a junction with these arms. No run turns back into
        /// the street it came from: a trolleybus turns on a loop of wire
        /// round a block or a turning circle, not by a U-turn under the wires.
        /// </summary>
        public static Plan PlanJunction(IReadOnlyList<Arm> arms)
        {
            var plan = new Plan();
            if (arms == null)
            {
                return plan;
            }

            bool unwiredIn = false, unwiredOut = false;
            for (int i = 0; i < arms.Count; i++)
            {
                if (arms[i].Wired) continue;
                unwiredIn |= arms[i].HasIn;
                unwiredOut |= arms[i].HasOut;
            }

            for (int a = 0; a < arms.Count; a++)
            {
                if (!arms[a].Wired || !arms[a].HasIn) continue;
                for (int b = 0; b < arms.Count; b++)
                {
                    if (b != a && arms[b].Wired && arms[b].HasOut)
                    {
                        plan.Runs.Add(new Run(a, b));
                    }
                }
            }

            for (int a = 0; a < arms.Count; a++)
            {
                int from = 0, to = 0;
                foreach (Run r in plan.Runs)
                {
                    if (r.From == a) from++;
                    if (r.To == a) to++;
                }

                if (from > 1) plan.Turnouts.Add((a, from));
                if (to > 1) plan.Merges.Add((a, to));
                if (!arms[a].Wired) continue;
                // A wired street meeting one without wires: the poles come down on the way in, go up again on the way out.
                if (arms[a].HasIn && unwiredOut) plan.WireEnds.Add(a);
                if (arms[a].HasOut && unwiredIn) plan.PoleFunnels.Add(a);
            }

            for (int i = 0; i < plan.Runs.Count; i++)
            {
                for (int j = i + 1; j < plan.Runs.Count; j++)
                {
                    if (Cross(arms, plan.Runs[i], plan.Runs[j]))
                    {
                        plan.Crossings.Add((i, j));
                    }
                }
            }

            return plan;
        }

        /// <summary>
        /// Whether two runs' wires cross: their ends interleave around the
        /// junction. Runs sharing an end (they split from one approach or
        /// merge into one exit) meet at a turnout or merge instead.
        /// </summary>
        public static bool Cross(IReadOnlyList<Arm> arms, Run a, Run b)
        {
            if (a.From == b.From || a.To == b.To)
            {
                return false;
            }

            float a0 = Norm(arms[a.From].InAngle), a1 = Norm(arms[a.To].OutAngle);
            float b0 = Norm(arms[b.From].InAngle), b1 = Norm(arms[b.To].OutAngle);
            if (a0 == b0 || a0 == b1 || a1 == b0 || a1 == b1)
            {
                return false;
            }

            return Between(a0, a1, b0) != Between(a0, a1, b1);
        }

        /// <summary>Whether <paramref name="x"/> lies on the arc turning from <paramref name="from"/> to <paramref name="to"/> (all in [0, 2pi)).</summary>
        static bool Between(float from, float to, float x)
        {
            float span = Norm(to - from), at = Norm(x - from);
            return at > 0f && at < span;
        }

        static float Norm(float angle)
        {
            const float Turn = (float)(2.0 * Math.PI);
            angle %= Turn;
            return angle < 0f ? angle + Turn : angle;
        }
    }
}
