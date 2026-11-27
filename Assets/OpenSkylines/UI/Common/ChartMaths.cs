using System;
using System.Collections.Generic;

namespace OpenSkylines.UI
{
    /// <summary>
    /// A value axis with round ticks: from <see cref="Min"/> to <see cref="Max"/>
    /// every <see cref="Step"/>, all three multiples of the step.
    /// </summary>
    public readonly struct ChartAxis
    {
        public readonly double Min;
        public readonly double Max;
        public readonly double Step;

        public ChartAxis(double min, double max, double step)
        {
            Min = min;
            Max = max;
            Step = step;
        }

        public int TickCount => Step <= 0 ? 1 : (int)Math.Round((Max - Min) / Step) + 1;

        /// <summary>Decimals a tick label needs (0 for steps of 1 and more, 1 for 2.5 or 0.5...).</summary>
        public int Decimals => ChartMaths.Decimals(Step);

        /// <summary>The value of tick <paramref name="index"/>, rounded so 0.1 + 0.2 shows as 0.3.</summary>
        public double Tick(int index) => Math.Round(Min + index * Step, Math.Min(15, Decimals + 1));

        /// <summary>Where <paramref name="value"/> sits on the axis: 0 at <see cref="Min"/>, 1 at <see cref="Max"/>.</summary>
        public double Fraction(double value) => Max <= Min ? 0 : (value - Min) / (Max - Min);
    }

    /// <summary>
    /// The arithmetic of the charts (<c>Chart</c>): round axis ticks, value
    /// ranges, where bars and points sit and which labels to show. Unity-free,
    /// built and tested in .NET.
    /// </summary>
    public static class ChartMaths
    {
        /// <summary>The smallest of 1, 2, 2.5 and 5 times a power of ten that is at least <paramref name="rough"/>.</summary>
        public static double NiceStep(double rough)
        {
            if (!(rough > 0) || double.IsInfinity(rough)) return 1;
            double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            double f = rough / power;
            // A little slack so 2.0000000001 (rounding) still counts as 2.
            double nice = f <= 1 + 1e-9 ? 1 : f <= 2 + 1e-9 ? 2 : f <= 2.5 + 1e-9 ? 2.5 : f <= 5 + 1e-9 ? 5 : 10;
            return nice * power;
        }

        /// <summary>
        /// An axis covering <paramref name="min"/> to <paramref name="max"/> in at
        /// most <paramref name="maxIntervals"/> round steps. With
        /// <paramref name="includeZero"/> (the default) the axis reaches zero, so
        /// bars and amounts are not exaggerated. An empty or flat range still
        /// gets a usable axis.
        /// </summary>
        public static ChartAxis Axis(double min, double max, int maxIntervals = 4, bool includeZero = true)
        {
            if (maxIntervals < 1) maxIntervals = 1;
            if (!IsFinite(min) || !IsFinite(max) || min > max)
            {
                min = 0;
                max = 0;
            }

            if (includeZero)
            {
                min = Math.Min(min, 0);
                max = Math.Max(max, 0);
            }

            if (max == min)
            {
                double pad = min == 0 ? 1 : Math.Abs(min) * 0.1;
                if (includeZero && min >= 0) max += pad;
                else if (includeZero) min -= pad;
                else
                {
                    min -= pad;
                    max += pad;
                }
            }

            double step = NiceStep((max - min) / maxIntervals);
            for (int guard = 0; guard < 8; guard++)
            {
                double lo = Math.Floor(min / step + 1e-9) * step;
                double hi = Math.Ceiling(max / step - 1e-9) * step;
                if (Math.Round((hi - lo) / step) <= maxIntervals) return new ChartAxis(lo, hi, step);
                step = NiceStep(step * 1.01);
            }

            return new ChartAxis(Math.Floor(min / step) * step, Math.Ceiling(max / step) * step, step);
        }

        /// <summary>The smallest and largest finite value of every series (NaN marks a gap); false when there is none.</summary>
        public static bool Range(IEnumerable<IReadOnlyList<double>> series, out double min, out double max)
        {
            min = double.PositiveInfinity;
            max = double.NegativeInfinity;
            foreach (IReadOnlyList<double> values in series)
            {
                if (values == null) continue;
                foreach (double v in values)
                {
                    if (!IsFinite(v)) continue;
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            }

            if (min > max)
            {
                min = max = 0;
                return false;
            }

            return true;
        }

        /// <summary>The middle of column <paramref name="index"/> of <paramref name="count"/>, from 0 (left) to 1 (right). Bars and points both sit there.</summary>
        public static double ColumnCentre(int index, int count) => count <= 0 ? 0.5 : (index + 0.5) / count;

        /// <summary>
        /// Which of <paramref name="count"/> columns get a label when at most
        /// <paramref name="maxLabels"/> fit: evenly spaced, counted back from the
        /// last (the most recent month is always labelled). Ascending.
        /// </summary>
        public static List<int> LabelIndices(int count, int maxLabels)
        {
            var list = new List<int>();
            if (count <= 0 || maxLabels <= 0) return list;
            int every = count <= maxLabels ? 1 : maxLabels == 1 ? count : (int)Math.Ceiling((count - 1) / (double)(maxLabels - 1));
            for (int i = count - 1; i >= 0; i -= every) list.Add(i);
            list.Reverse();
            return list;
        }

        /// <summary>Decimals needed to write multiples of <paramref name="step"/> exactly (at most 6).</summary>
        public static int Decimals(double step)
        {
            if (!(step > 0) || double.IsInfinity(step)) return 0;
            for (int d = 0; d < 6; d++)
            {
                double scaled = step * Math.Pow(10, d);
                if (Math.Abs(scaled - Math.Round(scaled)) < 1e-6 * Math.Max(1, scaled)) return d;
            }

            return 6;
        }

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
