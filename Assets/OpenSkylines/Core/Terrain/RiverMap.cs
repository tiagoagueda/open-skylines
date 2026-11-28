using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>How a river's flow now stands against its yearly mean, for the river flow map mode (issue #581).</summary>
    public enum RiverFlowBand : byte
    {
        /// <summary>Under a quarter of its mean: a drought.</summary>
        VeryLow,

        /// <summary>Under half its mean.</summary>
        Low,

        /// <summary>Half to twice its mean.</summary>
        Normal,

        /// <summary>Twice to four times its mean: running high.</summary>
        High,

        /// <summary>Over four times its mean: in flood.</summary>
        Flood,
    }

    /// <summary>
    /// The arithmetic of the river flow map mode and of rivers through
    /// reservoirs (issue #581), Unity-free and tested in .NET
    /// (<c>RiverMapTests</c>): a stretch's band and drawn width from its
    /// flow, which points of a line a reservoir drowns and the dry runs
    /// between them, and a mean flow read from OpenStreetMap tags.
    /// </summary>
    public static class RiverMap
    {
        /// <summary>The band of a flow against its yearly mean; Normal when the mean is not known yet.</summary>
        public static RiverFlowBand Band(double nowM3s, double meanM3s)
        {
            if (!(meanM3s > 0d) || double.IsNaN(nowM3s)) return RiverFlowBand.Normal;
            double ratio = nowM3s / meanM3s;
            return ratio < 0.25d ? RiverFlowBand.VeryLow
                : ratio < 0.5d ? RiverFlowBand.Low
                : ratio <= 2d ? RiverFlowBand.Normal
                : ratio <= 4d ? RiverFlowBand.High
                : RiverFlowBand.Flood;
        }

        /// <summary>Least and greatest half width a river is drawn with in the map mode, metres.</summary>
        public const float MinHalfWidthM = 3f, MaxHalfWidthM = 40f;

        /// <summary>
        /// Half the width a stretch is drawn with, metres: growing with the
        /// logarithm of its flow (a brook 3 m, 10 m³/s about 12 m, 1 000 m³/s
        /// about 30 m), so a big river stands out without hiding the rest.
        /// </summary>
        public static float HalfWidthM(double flowM3s)
        {
            if (!(flowM3s > 0d)) return MinHalfWidthM;
            double w = MinHalfWidthM + 9d * Math.Log10(1d + flowM3s);
            return (float)Math.Min(MaxHalfWidthM, Math.Max(MinHalfWidthM, w));
        }

        /// <summary>
        /// For each point of a line, the play-time water body over it (0 for
        /// none): <paramref name="bodyAt"/> gives the body wet at a point and
        /// its level. With <paramref name="surface"/> (the river's own water
        /// level at each point), only water standing more than
        /// <paramref name="marginM"/> above it counts: the river's own water
        /// or a flood barely over it does not drown it.
        /// </summary>
        public static int[] Drowned(float[] xs, float[] zs, Func<float, float, (int body, float level)> bodyAt, float[] surface = null, float marginM = 0.25f)
        {
            int n = Math.Min(xs?.Length ?? 0, zs?.Length ?? 0);
            var drowned = new int[n];
            for (int k = 0; k < n; k++)
            {
                (int body, float level) = bodyAt(xs[k], zs[k]);
                if (body == 0) continue;
                if (surface != null && k < surface.Length && !(level > surface[k] + marginM)) continue;
                drowned[k] = body;
            }

            return drowned;
        }

        /// <summary>
        /// The runs of a line's points (first and last index, at least two
        /// points) where it is not drowned: a segment is drawn only when both
        /// its ends are dry, so the line stops at a reservoir's shore and
        /// carries on past it.
        /// </summary>
        public static List<(int first, int last)> DryRuns(int[] drowned)
        {
            var runs = new List<(int, int)>();
            int start = -1;
            for (int k = 0; k <= drowned.Length; k++)
            {
                bool dry = k < drowned.Length && drowned[k] == 0;
                if (dry && start < 0) start = k;
                if (!dry && start >= 0)
                {
                    if (k - 1 > start) runs.Add((start, k - 1));
                    start = -1;
                }
            }

            return runs;
        }

        /// <summary>The bodies a line passes through, each once, in the order met.</summary>
        public static List<int> BodiesCrossed(int[] drowned)
        {
            var bodies = new List<int>();
            foreach (int b in drowned)
            {
                if (b != 0 && !bodies.Contains(b)) bodies.Add(b);
            }

            return bodies;
        }

        /// <summary>
        /// A mean flow in m³/s from a waterway's OpenStreetMap tags
        /// (<c>discharge</c>, else <c>flow_rate</c>: a number, optionally
        /// followed by "m3/s" or "m³/s"; litres a second, "l/s", are
        /// converted); NaN when none is tagged or it does not read.
        /// </summary>
        public static double MeanFromTags(IReadOnlyDictionary<string, string> tags)
        {
            if (tags == null) return double.NaN;
            foreach (string key in new[] { "discharge", "flow_rate" })
            {
                if (!tags.TryGetValue(key, out string text) || string.IsNullOrWhiteSpace(text)) continue;
                double value = ReadFlow(text);
                if (!double.IsNaN(value)) return value;
            }

            return double.NaN;
        }

        static double ReadFlow(string text)
        {
            string t = text.Trim().ToLowerInvariant().Replace(',', '.');
            double factor = 1d;
            foreach ((string unit, double f) in new[] { ("m³/s", 1d), ("m3/s", 1d), ("m^3/s", 1d), ("cumecs", 1d), ("l/s", 0.001d) })
            {
                if (t.EndsWith(unit, StringComparison.Ordinal))
                {
                    t = t.Substring(0, t.Length - unit.Length).Trim();
                    factor = f;
                    break;
                }
            }

            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return double.NaN;
            v *= factor;
            return v > 0d && v < 1_000_000d ? v : double.NaN;
        }
    }
}
