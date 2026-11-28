using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// Writes the TOML subset <see cref="TomlLite"/> reads: top-level keys,
    /// then one level of [tables]. Used by the asset editor to write
    /// manifests and asset definitions the game reads back with the same code.
    /// </summary>
    public sealed class TomlWriter
    {
        static readonly Regex s_BareKey = new Regex("^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant);

        readonly StringBuilder m_Text = new StringBuilder();

        public override string ToString() => m_Text.ToString();

        public TomlWriter Comment(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                m_Text.Append("# ").Append(line.TrimEnd()).Append('\n');
            }

            return this;
        }

        public TomlWriter Table(string name)
        {
            if (m_Text.Length > 0)
            {
                m_Text.Append('\n');
            }

            m_Text.Append('[').Append(Key(name)).Append("]\n");
            return this;
        }

        public TomlWriter Set(string key, string value) => Line(key, Quote(value));
        public TomlWriter Set(string key, long value) => Line(key, value.ToString(CultureInfo.InvariantCulture));
        public TomlWriter Set(string key, double value) => Line(key, Number(value));
        public TomlWriter Set(string key, bool value) => Line(key, value ? "true" : "false");
        public TomlWriter Set(string key, IEnumerable<string> values) => Line(key, "[" + string.Join(", ", values.Select(Quote)) + "]");
        public TomlWriter Set(string key, IEnumerable<long> values) => Line(key, "[" + string.Join(", ", values.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "]");

        /// <summary>One [x, y, z] point.</summary>
        public TomlWriter Set(string key, (double, double, double) point) =>
            Line(key, "[" + Number(point.Item1) + ", " + Number(point.Item2) + ", " + Number(point.Item3) + "]");

        /// <summary>An array of [x, y, z] number triples, such as points in a model.</summary>
        public TomlWriter Set(string key, IEnumerable<(double, double, double)> triples) =>
            Line(key, "[" + string.Join(", ", triples.Select(p => "[" + Number(p.Item1) + ", " + Number(p.Item2) + ", " + Number(p.Item3) + "]")) + "]");

        /// <summary>A list of number pairs, such as a polygon: [[x, z], [x, z]].</summary>
        public TomlWriter Set(string key, IEnumerable<(double, double)> pairs) =>
            Line(key, "[" + string.Join(", ", pairs.Select(p => "[" + Number(p.Item1) + ", " + Number(p.Item2) + "]")) + "]");

        /// <summary>A list of number rows of any length, such as boxes: [[x, z, a, b, c], ...].</summary>
        public TomlWriter Set(string key, IEnumerable<double[]> rows) =>
            Line(key, "[" + string.Join(", ", rows.Select(r => "[" + string.Join(", ", r.Select(Number)) + "]")) + "]");

        TomlWriter Line(string key, string value)
        {
            m_Text.Append(Key(key)).Append(" = ").Append(value).Append('\n');
            return this;
        }

        public static string Key(string key) => s_BareKey.IsMatch(key) ? key : Quote(key);

        /// <summary>Shortest text that reads back as the same double, always with a decimal point.</summary>
        public static string Number(double value)
        {
            string s = value.ToString("R", CultureInfo.InvariantCulture);
            return s.Contains(".") || s.Contains("E") || s.Contains("N") || s.Contains("I") ? s : s + ".0";
        }

        public static string Quote(string value)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in value ?? string.Empty)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }

                        break;
                }
            }

            return sb.Append('"').ToString();
        }
    }
}
