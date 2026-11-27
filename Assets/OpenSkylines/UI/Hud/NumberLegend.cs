using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Legend rows for a number layer shown through a <see cref="NumberRamp"/>:
    /// a few values from the top of the ramp down, each with its colour, for
    /// a <see cref="MapLegend"/>. The caller words each value (with its unit,
    /// translated): <c>v => Translations.T("{0} dB", Mathf.RoundToInt(v))</c>.
    /// </summary>
    public static class NumberLegend
    {
        /// <summary>The rows, highest value first; <paramref name="hiddenName"/> (translated) adds a last, empty-swatch row for where nothing is drawn.</summary>
        public static IEnumerable<MapLegend.Entry> Entries(NumberRamp ramp, Func<float, string> label, int rows = 5, string hiddenName = null)
        {
            if (ramp == null) throw new ArgumentNullException(nameof(ramp));
            if (label == null) throw new ArgumentNullException(nameof(label));
            foreach (NumberRamp.Stop stop in ramp.Legend(rows))
            {
                yield return new MapLegend.Entry { Colour = ColourOf(stop.Rgb), Name = label(stop.Value) };
            }

            if (hiddenName != null)
            {
                yield return new MapLegend.Entry { Colour = new Color(0, 0, 0, 0), Name = hiddenName };
            }
        }

        /// <summary>A 0xRRGGBB colour as an opaque Unity colour.</summary>
        public static Color ColourOf(int rgb) =>
            new Color((rgb >> 16 & 0xFF) / 255f, (rgb >> 8 & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
    }
}
