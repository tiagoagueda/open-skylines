using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// How a number layer is coloured on the map, and its legend: colours at
    /// a few values (stops), blended in between, clamped past the ends. Values
    /// at or below <see cref="HideAtOrBelow"/> are transparent, so the ground
    /// shows where there is nothing to see. Colours are 0xRRGGBB (opaque) at
    /// the stops and come out as 0xRRGGBBAA. Plain C#; the terrain overlay
    /// (<c>TerrainRenderer.ShowNumbers</c>) and the legend (<c>NumberLegend</c>) read it.
    /// </summary>
    public sealed class NumberRamp
    {
        /// <summary>One stop: a value and its colour (0xRRGGBB).</summary>
        public readonly struct Stop
        {
            public readonly float Value;
            public readonly int Rgb;

            public Stop(float value, int rgb)
            {
                Value = value;
                Rgb = rgb & 0xFFFFFF;
            }
        }

        readonly Stop[] m_Stops;

        /// <summary>Values at or below this are drawn transparent (negative infinity: none are).</summary>
        public readonly float HideAtOrBelow;

        /// <summary>The stops, lowest value first; at least one.</summary>
        public IReadOnlyList<Stop> Stops => m_Stops;

        public float Low => m_Stops[0].Value;
        public float High => m_Stops[m_Stops.Length - 1].Value;

        public NumberRamp(IEnumerable<Stop> stops, float hideAtOrBelow = float.NegativeInfinity)
        {
            var list = new List<Stop>(stops ?? throw new ArgumentNullException(nameof(stops)));
            if (list.Count == 0) throw new ArgumentException("A ramp needs at least one stop.", nameof(stops));
            for (int n = 1; n < list.Count; n++)
            {
                if (!(list[n].Value > list[n - 1].Value)) throw new ArgumentException("Ramp stops must rise in value.", nameof(stops));
            }

            m_Stops = list.ToArray();
            HideAtOrBelow = hideAtOrBelow;
        }

        /// <summary>A ramp from (value, 0xRRGGBB) pairs, lowest first.</summary>
        public static NumberRamp Of(float hideAtOrBelow, params (float value, int rgb)[] stops)
        {
            var list = new List<Stop>();
            foreach ((float value, int rgb) in stops) list.Add(new Stop(value, rgb));
            return new NumberRamp(list, hideAtOrBelow);
        }

        /// <summary>The colour of a value, 0xRRGGBBAA (alpha 0 where hidden or NaN).</summary>
        public uint Colour(float value)
        {
            if (float.IsNaN(value) || value <= HideAtOrBelow) return 0u;
            int rgb = Rgb(value);
            return ((uint)rgb << 8) | 0xFFu;
        }

        /// <summary>The colour of a value as 0xRRGGBB, ignoring <see cref="HideAtOrBelow"/>.</summary>
        public int Rgb(float value)
        {
            if (!(value > m_Stops[0].Value)) return m_Stops[0].Rgb;
            for (int n = 1; n < m_Stops.Length; n++)
            {
                if (value <= m_Stops[n].Value)
                {
                    Stop a = m_Stops[n - 1], b = m_Stops[n];
                    return Mix(a.Rgb, b.Rgb, (value - a.Value) / (b.Value - a.Value));
                }
            }

            return m_Stops[m_Stops.Length - 1].Rgb;
        }

        /// <summary>
        /// The legend's rows: <paramref name="rows"/> values evenly spaced from
        /// the highest stop down to the lowest (the highest first, as legends
        /// read), each with its colour. The caller labels them (with units, translated).
        /// </summary>
        public IEnumerable<Stop> Legend(int rows = 5)
        {
            if (rows < 1) yield break;
            if (rows == 1 || m_Stops.Length == 1)
            {
                yield return new Stop(High, Rgb(High));
                yield break;
            }

            for (int n = 0; n < rows; n++)
            {
                float value = High + (Low - High) * n / (rows - 1);
                yield return new Stop(value, Rgb(value));
            }
        }

        static int Mix(int a, int b, float t)
        {
            int r = Lerp(a >> 16 & 0xFF, b >> 16 & 0xFF, t);
            int g = Lerp(a >> 8 & 0xFF, b >> 8 & 0xFF, t);
            int bl = Lerp(a & 0xFF, b & 0xFF, t);
            return r << 16 | g << 8 | bl;
        }

        static int Lerp(int a, int b, float t) => (int)Math.Round(a + (b - a) * t, MidpointRounding.AwayFromZero);

        // ---- Ready-made ramps -------------------------------------------------

        /// <summary>
        /// For something that is bad in quantity (noise, pollution, heat):
        /// nothing at 0 (hidden), pale yellow, orange, red, deep purple at <paramref name="high"/>.
        /// </summary>
        public static NumberRamp Intensity(float high, float low = 0f) => Of(
            low,
            (low, 0xFFF3B0),
            (low + (high - low) * 0.33f, 0xFDB84D),
            (low + (high - low) * 0.66f, 0xE8452C),
            (high, 0x6B1D5C));

        /// <summary>For something that is good in quantity (land value, tree cover, accessibility): pale to deep green, nothing hidden but values at or below <paramref name="low"/>.</summary>
        public static NumberRamp Goodness(float high, float low = 0f) => Of(
            low,
            (low, 0xEDF8E0),
            (low + (high - low) * 0.5f, 0x7BC77A),
            (high, 0x1B6B3A));

        /// <summary>For something with a neutral middle (wellbeing, a change since last year): blue below <paramref name="middle"/>, white at it, red above.</summary>
        public static NumberRamp Diverging(float low, float middle, float high) => Of(
            float.NegativeInfinity,
            (low, 0x2C6FB8),
            (middle, 0xF4F4F0),
            (high, 0xC8302A));
    }
}
