using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// A map's own climate: <c>climate.json</c> in the map folder, the same
    /// monthly normals a <see cref="Climate"/> holds (and the shipped stations
    /// give). Written when a real map is built (from the nearest station, or
    /// the generic climate of its latitude) and when a generated map is saved
    /// with its chosen climate; read when the map opens, so the climate goes
    /// with the map and can be edited by hand. A map without the file, or with
    /// one this version cannot read, falls back to the stations.
    ///
    /// Plain JSON written by hand (no Unity), invariant culture, fixed field
    /// order, so the same climate always gives the same text.
    /// </summary>
    public static class ClimateFile
    {
        public const string FileName = "climate.json";
        public const int FormatVersion = 1;

        static readonly string[] s_Series =
        {
            "MeanTemperature", "DailyRange", "Precipitation", "WetDays", "FogDays", "ThunderDays", "WindSpeed", "WindFrom",
        };

        /// <summary>The file's text for a climate. <paramref name="source"/> says where the normals came from.</summary>
        public static string Write(Climate climate, string source = null)
        {
            if (climate == null)
            {
                throw new ArgumentNullException(nameof(climate));
            }

            var b = new StringBuilder();
            b.Append("{\n");
            b.Append("  \"Version\": ").Append(FormatVersion).Append(",\n");
            b.Append("  \"Name\": ").Append(Quote(climate.Name ?? string.Empty)).Append(",\n");
            b.Append("  \"Source\": ").Append(Quote(source ?? string.Empty)).Append(",\n");
            b.Append("  \"StationHeight\": ").Append(Number(climate.StationHeight));
            foreach (string name in s_Series)
            {
                b.Append(",\n  ").Append(Quote(name)).Append(": [");
                float[] values = SeriesOf(climate, name);
                for (int i = 0; i < 12; i++)
                {
                    b.Append(i == 0 ? string.Empty : ", ").Append(Number(values != null && i < values.Length ? values[i] : 0f));
                }

                b.Append(']');
            }

            b.Append("\n}\n");
            return b.ToString();
        }

        /// <summary>
        /// The climate in a file's text; null (with the reason) when it is not
        /// one this version can use: bad JSON, a newer version, a series that
        /// is missing or not twelve finite numbers, or numbers out of range.
        /// Unknown fields are ignored.
        /// </summary>
        public static Climate Read(string json, out string error)
        {
            error = null;
            Dictionary<string, object> fields;
            try
            {
                fields = new Parser(json ?? string.Empty).ReadDocument();
            }
            catch (FormatException e)
            {
                error = e.Message;
                return null;
            }

            if (fields.TryGetValue("Version", out object version) && version is double v && v > FormatVersion)
            {
                error = $"climate file version {v} is newer than this game";
                return null;
            }

            var climate = new Climate
            {
                Name = fields.TryGetValue("Name", out object name) && name is string s && s.Length > 0 ? s : "Map climate",
                StationHeight = fields.TryGetValue("StationHeight", out object height) && height is double h ? (float)h : 0f,
            };

            foreach (string series in s_Series)
            {
                if (!fields.TryGetValue(series, out object value) || !(value is List<double> list) || list.Count != 12)
                {
                    error = $"\"{series}\" must be a list of twelve numbers, January first";
                    return null;
                }

                float[] target = SeriesOf(climate, series);
                for (int i = 0; i < 12; i++)
                {
                    target[i] = (float)list[i];
                }
            }

            error = Check(climate);
            return error == null ? climate : null;
        }

        public static Climate Read(string json) => Read(json, out _);

        /// <summary>Null when the numbers make sense for the weather model, else what is wrong.</summary>
        public static string Check(Climate c)
        {
            if (float.IsNaN(c.StationHeight) || float.IsInfinity(c.StationHeight) || c.StationHeight < -500f || c.StationHeight > 9000f)
            {
                return "\"StationHeight\" is out of range";
            }

            for (int m = 0; m < 12; m++)
            {
                if (!InRange(c.MeanTemperature[m], -80f, 60f)) return "\"MeanTemperature\" is out of range";
                if (!InRange(c.DailyRange[m], 0f, 50f)) return "\"DailyRange\" is out of range";
                if (!InRange(c.Precipitation[m], 0f, 5000f)) return "\"Precipitation\" is out of range";
                if (!InRange(c.WetDays[m], 0f, Climate.DaysInMonth[m])) return "\"WetDays\" is more than the days in the month";
                if (!InRange(c.FogDays[m], 0f, Climate.DaysInMonth[m])) return "\"FogDays\" is more than the days in the month";
                if (!InRange(c.ThunderDays[m], 0f, Climate.DaysInMonth[m])) return "\"ThunderDays\" is more than the days in the month";
                if (!InRange(c.WindSpeed[m], 0f, 60f)) return "\"WindSpeed\" is out of range";
                if (!InRange(c.WindFrom[m], -360f, 720f)) return "\"WindFrom\" is out of range";
            }

            return null;
        }

        static bool InRange(float v, float min, float max) => !float.IsNaN(v) && v >= min && v <= max;

        static float[] SeriesOf(Climate c, string name) => name switch
        {
            "MeanTemperature" => c.MeanTemperature,
            "DailyRange" => c.DailyRange,
            "Precipitation" => c.Precipitation,
            "WetDays" => c.WetDays,
            "FogDays" => c.FogDays,
            "ThunderDays" => c.ThunderDays,
            "WindSpeed" => c.WindSpeed,
            _ => c.WindFrom,
        };

        /// <summary>A float to four decimals, invariant culture: the same text on every runtime.</summary>
        static string Number(float v) =>
            float.IsNaN(v) || float.IsInfinity(v) ? "0" : (Math.Round((double)v, 4) + 0.0).ToString("0.####", CultureInfo.InvariantCulture);

        static string Quote(string s)
        {
            var b = new StringBuilder(s.Length + 2);
            b.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            b.Append(c);
                        }

                        break;
                }
            }

            return b.Append('"').ToString();
        }

        /// <summary>
        /// Just enough JSON for this file: one object whose values are strings,
        /// numbers, true/false/null, lists of numbers, or anything else (skipped).
        /// </summary>
        sealed class Parser
        {
            readonly string m_Text;
            int m_At;

            public Parser(string text) => m_Text = text;

            public Dictionary<string, object> ReadDocument()
            {
                var fields = new Dictionary<string, object>(StringComparer.Ordinal);
                Skip();
                if (m_At < m_Text.Length && m_Text[m_At] == '﻿')
                {
                    m_At++;
                    Skip();
                }

                Expect('{');
                Skip();
                if (Peek() == '}')
                {
                    m_At++;
                }
                else
                {
                    while (true)
                    {
                        Skip();
                        string key = ReadString();
                        Skip();
                        Expect(':');
                        Skip();
                        fields[key] = ReadValue();
                        Skip();
                        char c = Next();
                        if (c == '}') break;
                        if (c != ',') throw Error("expected ',' or '}'");
                    }
                }

                Skip();
                if (m_At != m_Text.Length) throw Error("text after the end of the object");
                return fields;
            }

            object ReadValue()
            {
                char c = Peek();
                switch (c)
                {
                    case '"': return ReadString();
                    case '[': return ReadList();
                    case '{': SkipNested(); return null;
                    case 't': Word("true"); return true;
                    case 'f': Word("false"); return false;
                    case 'n': Word("null"); return null;
                    default: return ReadNumber();
                }
            }

            /// <summary>A list of numbers; any other list reads as null.</summary>
            object ReadList()
            {
                Expect('[');
                var list = new List<double>();
                bool numbers = true;
                Skip();
                if (Peek() == ']')
                {
                    m_At++;
                    return list;
                }

                while (true)
                {
                    Skip();
                    object v = ReadValue();
                    if (v is double d) list.Add(d);
                    else numbers = false;
                    Skip();
                    char c = Next();
                    if (c == ']') break;
                    if (c != ',') throw Error("expected ',' or ']'");
                }

                return numbers ? list : null;
            }

            void SkipNested()
            {
                Expect('{');
                Skip();
                if (Peek() == '}')
                {
                    m_At++;
                    return;
                }

                while (true)
                {
                    Skip();
                    ReadString();
                    Skip();
                    Expect(':');
                    Skip();
                    ReadValue();
                    Skip();
                    char c = Next();
                    if (c == '}') return;
                    if (c != ',') throw Error("expected ',' or '}'");
                }
            }

            double ReadNumber()
            {
                int start = m_At;
                while (m_At < m_Text.Length && "+-0123456789.eE".IndexOf(m_Text[m_At]) >= 0)
                {
                    m_At++;
                }

                if (start == m_At ||
                    !double.TryParse(m_Text.Substring(start, m_At - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ||
                    double.IsNaN(v) || double.IsInfinity(v))
                {
                    m_At = start;
                    throw Error("expected a value");
                }

                return v;
            }

            string ReadString()
            {
                Expect('"');
                var b = new StringBuilder();
                while (true)
                {
                    char c = Next();
                    if (c == '"') return b.ToString();
                    if (c != '\\')
                    {
                        b.Append(c);
                        continue;
                    }

                    char e = Next();
                    switch (e)
                    {
                        case '"': b.Append('"'); break;
                        case '\\': b.Append('\\'); break;
                        case '/': b.Append('/'); break;
                        case 'b': b.Append('\b'); break;
                        case 'f': b.Append('\f'); break;
                        case 'n': b.Append('\n'); break;
                        case 'r': b.Append('\r'); break;
                        case 't': b.Append('\t'); break;
                        case 'u':
                            if (m_At + 4 > m_Text.Length ||
                                !int.TryParse(m_Text.Substring(m_At, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                            {
                                throw Error("bad \\u escape");
                            }

                            b.Append((char)code);
                            m_At += 4;
                            break;
                        default: throw Error("bad escape");
                    }
                }
            }

            void Word(string word)
            {
                if (string.CompareOrdinal(m_Text, m_At, word, 0, word.Length) != 0) throw Error("expected a value");
                m_At += word.Length;
            }

            void Skip()
            {
                while (m_At < m_Text.Length && char.IsWhiteSpace(m_Text[m_At]))
                {
                    m_At++;
                }
            }

            char Peek() => m_At < m_Text.Length ? m_Text[m_At] : throw Error("unexpected end");

            char Next() => m_At < m_Text.Length ? m_Text[m_At++] : throw Error("unexpected end");

            void Expect(char c)
            {
                if (Next() != c) throw Error($"expected '{c}'");
            }

            FormatException Error(string what) => new FormatException($"{what} at character {m_At}");
        }
    }
}
