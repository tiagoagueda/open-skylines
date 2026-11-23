using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// How an overhead wire hangs between its supports (power lines, tram
    /// and trolleybus wires): poles at even spacing along the route, the wire
    /// sagging between them under its own weight, and a minimum clearance
    /// above the ground it crosses. Where a span would sag too close to the
    /// ground (over a rise, a bank), a pole is added where the wire comes
    /// nearest, until every span clears. Pure maths, used by the views; the
    /// numbers are the order of magnitude of European practice (EN 50341 for
    /// lines over ground vehicles can reach, EN 50122/50119 for traction wires).
    /// </summary>
    public static class OverheadSpans
    {
        // Points are System.Numerics vectors in map metres (x east, y up, z north), so this
        // builds without Unity; "ground" takes (x, z).
        /// <summary>Shortest span the layout will split down to, metres.</summary>
        public const float ShortestSpan = 10f;

        /// <summary>At most this many poles are added to one line to keep the clearance.</summary>
        public const int MaxAddedPoles = 64;

        /// <summary>Samples per span when checking the clearance.</summary>
        const int Samples = 16;

        /// <summary>
        /// Minimum height of a power wire above the ground, metres, by voltage
        /// (rating in units of 100 V): 5.5 m for low voltage, 6 m for medium,
        /// 7 m from 60 kV up.
        /// </summary>
        public static float PowerClearance(ushort rating) => rating >= 600 ? 7.0f : rating >= 100 ? 6.0f : 5.5f;

        /// <summary>
        /// The catenary constant (horizontal tension over weight per metre),
        /// metres: the larger it is, the tauter the wire. Low-voltage
        /// conductors are strung slack, high-voltage ones taut.
        /// </summary>
        public static float PowerTautness(ushort rating) => rating >= 600 ? 1500f : rating >= 100 ? 800f : 500f;

        /// <summary>Tram and trolleybus wires: a tensioned contact wire, nearly level.</summary>
        public const float TractionTautness = 2500f;

        /// <summary>Lowest contact wire over a street with tram or trolleybus wires, metres.</summary>
        public const float TractionClearance = 5.5f;

        static float Flat(Vector3 a, Vector3 b) => new Vector2(b.X - a.X, b.Z - a.Z).Length();

        static Vector2 Xz(Vector3 p) => new Vector2(p.X, p.Z);

        static float Clamp(float v, float lo, float hi) => Math.Min(hi, Math.Max(lo, v));

        static float Lerp(float a, float b, float t) => a + (b - a) * t;

        /// <summary>Sag at the middle of a span of this length, metres (the parabola close to a catenary at these sags).</summary>
        public static float MidSpanSag(float span, float tautness) => span * span / (8f * Math.Max(1f, tautness));

        /// <summary>
        /// The wire at a fraction t of a span between two attachment points:
        /// the straight line between them, lowered by the sag.
        /// </summary>
        public static Vector3 WireAt(Vector3 from, Vector3 to, float t, float tautness)
        {
            Vector3 p = Vector3.Lerp(from, to, t);
            p.Y -= MidSpanSag(Flat(from, to), tautness) * 4f * t * (1f - t);
            return p;
        }

        /// <summary>
        /// Where the poles of a line from a to b stand: evenly at about
        /// <paramref name="spacing"/>, plus any needed so the wire, attached
        /// <paramref name="attachHeight"/> above the ground at each pole, keeps
        /// <paramref name="clearance"/> above the ground everywhere between.
        /// Returned in order from a to b, y on the ground.
        /// </summary>
        public static List<Vector3> Poles(Vector3 a, Vector3 b, float spacing, float attachHeight, float clearance, float tautness,
            Func<Vector2, float> ground)
        {
            float length = Flat(a, b);
            int count = Math.Max(1, (int)Math.Round(length / Math.Max(1f, spacing)));
            var ts = new List<float>(count + 1);
            for (int i = 0; i <= count; i++)
            {
                ts.Add(i / (float)count);
            }

            for (int added = 0; added < MaxAddedPoles; added++)
            {
                if (!WorstGap(a, b, ts, length, attachHeight, clearance, tautness, ground, out int span, out float t))
                {
                    break;
                }

                ts.Insert(span + 1, t);
            }

            var poles = new List<Vector3>(ts.Count);
            foreach (float t in ts)
            {
                Vector3 p = Vector3.Lerp(a, b, t);
                poles.Add(new Vector3(p.X, ground(Xz(p)), p.Z));
            }

            return poles;
        }

        /// <summary>The wire's attachment point on a pole standing at p.</summary>
        public static Vector3 Attachment(Vector3 pole, float attachHeight) => new Vector3(pole.X, pole.Y + attachHeight, pole.Z);

        /// <summary>The lowest the wire comes over the ground on a line laid out by <see cref="Poles"/>, metres.</summary>
        public static float LowestClearance(IReadOnlyList<Vector3> poles, float attachHeight, float tautness, Func<Vector2, float> ground)
        {
            float lowest = float.MaxValue;
            for (int i = 0; i + 1 < poles.Count; i++)
            {
                Vector3 from = Attachment(poles[i], attachHeight), to = Attachment(poles[i + 1], attachHeight);
                for (int k = 0; k <= Samples; k++)
                {
                    Vector3 w = WireAt(from, to, k / (float)Samples, tautness);
                    lowest = Math.Min(lowest, w.Y - ground(Xz(w)));
                }
            }

            return lowest;
        }

        /// <summary>The span (index into ts) where the wire comes closest under the clearance, and where along the line to add a pole; false when all clear.</summary>
        static bool WorstGap(Vector3 a, Vector3 b, List<float> ts, float length, float attachHeight, float clearance, float tautness,
            Func<Vector2, float> ground, out int worstSpan, out float worstT)
        {
            worstSpan = -1;
            worstT = 0f;
            float worst = 0f;
            for (int i = 0; i + 1 < ts.Count; i++)
            {
                float spanLength = (ts[i + 1] - ts[i]) * length;
                if (spanLength < ShortestSpan * 2f)
                {
                    continue;   // splitting it would make spans shorter than poles allow
                }

                Vector3 pa = Vector3.Lerp(a, b, ts[i]), pb = Vector3.Lerp(a, b, ts[i + 1]);
                var from = new Vector3(pa.X, ground(Xz(pa)) + attachHeight, pa.Z);
                var to = new Vector3(pb.X, ground(Xz(pb)) + attachHeight, pb.Z);
                for (int k = 1; k < Samples; k++)
                {
                    float f = k / (float)Samples;
                    Vector3 w = WireAt(from, to, f, tautness);
                    float shortfall = clearance - (w.Y - ground(Xz(w)));
                    if (shortfall > worst)
                    {
                        // Not too near either pole, so neither new span is shorter than the shortest.
                        float margin = ShortestSpan / spanLength;
                        worst = shortfall;
                        worstSpan = i;
                        worstT = Lerp(ts[i], ts[i + 1], Clamp(f, margin, 1f - margin));
                    }
                }
            }

            return worstSpan >= 0;
        }
    }
}
