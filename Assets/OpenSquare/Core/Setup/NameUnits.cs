using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Setup
{
    /// <summary>
    /// The units inside a content package's names (issue #776): "Rail station,
    /// 160 m platform", "Mid-rise block with shops, 12 m". A name is the
    /// package's own text, so its figures are written in whatever units its
    /// author used. <see cref="Convert"/> writes the lengths in the player's
    /// units (<see cref="DisplayUnits"/>); speeds stay as written, because a
    /// sign's name says what its face reads. <see cref="Unreadable"/> lists the
    /// units a name uses that the game cannot read, for the package checks to
    /// warn about. Pure text, Unity-free.
    /// </summary>
    public static class NameUnits
    {
        enum Kind : byte
        {
            Metric,
            Imperial,
            Speed,
            Unreadable,
        }

        // A number and a unit after it, on word edges. "in" counts only at the end of a clause, so "3 in the north" is not inches.
        static readonly Regex s_Figure = new Regex(
            @"(?<![\w.,])(?<num>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)\s?(?<unit>km/h|kph|mph|m²|m³|sq ft|kilometres?|kilometers?|km|miles?|mi|metres?|meters?|m|cm|mm|feet|foot|ft|inches|inch|in(?=\s*(?:$|[,;:)]))|yards?|yds?|furlongs?|fathoms?|knots?|kn|kg|lbs?|tonnes?|tons?|t|ha|acres?)(?![\w/²³])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        static Kind KindOf(string unit, out double metres)
        {
            metres = 0;
            switch (unit.ToLowerInvariant())
            {
                case "km": case "kilometre": case "kilometres": case "kilometer": case "kilometers": metres = 1000; return Kind.Metric;
                case "m": case "metre": case "metres": case "meter": case "meters": metres = 1; return Kind.Metric;
                case "cm": metres = 0.01; return Kind.Metric;
                case "mm": metres = 0.001; return Kind.Metric;
                case "mi": case "mile": case "miles": metres = DisplayUnits.MetresPerMile; return Kind.Imperial;
                case "ft": case "foot": case "feet": metres = DisplayUnits.MetresPerFoot; return Kind.Imperial;
                case "in": case "inch": case "inches": metres = DisplayUnits.MillimetresPerInch / 1000.0; return Kind.Imperial;
                case "yd": case "yds": case "yard": case "yards": metres = 0.9144; return Kind.Imperial;
                case "km/h": case "kph": case "mph": return Kind.Speed;
                default: return Kind.Unreadable;
            }
        }

        static bool TryNumber(string text, out double value) =>
            double.TryParse(text.Replace(",", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        /// <summary>
        /// The name with its lengths written in the player's units: a metric
        /// figure becomes feet or miles for an imperial player, an imperial one
        /// metres or kilometres for a metric player. A figure already in the
        /// player's units, a speed and a unit the game cannot read stay as
        /// written.
        /// </summary>
        public static string Convert(string name, UnitSystem? system = null)
        {
            if (string.IsNullOrEmpty(name)) return name;
            UnitSystem to = system ?? DisplayUnits.System;
            StringBuilder sb = null;
            int last = 0;
            foreach (Match m in s_Figure.Matches(name))
            {
                Kind kind = KindOf(m.Groups["unit"].Value, out double metres);
                if (kind != Kind.Metric && kind != Kind.Imperial) continue;
                if ((kind == Kind.Metric) == (to == UnitSystem.Metric)) continue;
                if (!TryNumber(m.Groups["num"].Value, out double value)) continue;

                string shown = Written(value * metres, m.Groups["unit"].Value, to);
                sb ??= new StringBuilder(name.Length + 8);
                sb.Append(name, last, m.Index - last).Append(shown);
                last = m.Index + m.Length;
            }

            if (sb == null) return name;
            return sb.Append(name, last, name.Length - last).ToString();
        }

        // Small sizes (millimetres, centimetres, inches) keep their small steps; the rest is a distance.
        static string Written(double metres, string unit, UnitSystem to)
        {
            string u = unit.ToLowerInvariant();
            bool small = u == "mm" || u == "cm" || u == "in" || u == "inch" || u == "inches";
            return small ? DisplayUnits.Millimetres(metres * 1000.0, to) : DisplayUnits.Length(metres, to);
        }

        /// <summary>A package's own name for something, in the player's language and units.</summary>
        public static string Shown(string englishName) => Convert(Translations.T(englishName));

        /// <summary>
        /// The units a name writes beside a figure that the game can read
        /// neither as a length nor as a speed ("40 knots", "5 t"), as written,
        /// in order. Empty when it has none, or no figure.
        /// </summary>
        public static List<string> Unreadable(string name)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(name)) return found;
            foreach (Match m in s_Figure.Matches(name))
            {
                if (KindOf(m.Groups["unit"].Value, out _) == Kind.Unreadable) found.Add(m.Value);
            }

            return found;
        }

        /// <summary>The figures with a length unit, as written: what <see cref="Convert"/> would change for the other unit system.</summary>
        public static List<string> Lengths(string name)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(name)) return found;
            foreach (Match m in s_Figure.Matches(name))
            {
                Kind k = KindOf(m.Groups["unit"].Value, out _);
                if (k == Kind.Metric || k == Kind.Imperial) found.Add(m.Value);
            }

            return found;
        }
    }
}
