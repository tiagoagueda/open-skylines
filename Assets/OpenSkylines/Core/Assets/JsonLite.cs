using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// A small, strict JSON reader for glTF files. Objects come back as
    /// <see cref="Dictionary{TKey,TValue}"/> of string to object, arrays as
    /// <see cref="List{T}"/> of object, numbers as double, plus string, bool
    /// and null.
    /// </summary>
    public static class JsonLite
    {
        public sealed class ParseException : Exception
        {
            public ParseException(int position, string message) : base($"JSON at {position}: {message}")
            {
            }
        }

        public static object Parse(string text)
        {
            var reader = new Reader(text ?? string.Empty);
            reader.SkipWhitespace();
            object value = reader.ReadValue(0);
            reader.SkipWhitespace();
            if (!reader.AtEnd)
            {
                throw reader.Error("unexpected text after the value");
            }

            return value;
        }

        // Helpers for reading parsed glTF.

        public static Dictionary<string, object> Obj(object o, string key) =>
            o is Dictionary<string, object> d && d.TryGetValue(key, out object v) ? v as Dictionary<string, object> : null;

        public static List<object> Arr(object o, string key) =>
            o is Dictionary<string, object> d && d.TryGetValue(key, out object v) ? v as List<object> : null;

        public static string Str(object o, string key) =>
            o is Dictionary<string, object> d && d.TryGetValue(key, out object v) ? v as string : null;

        public static double? Num(object o, string key) =>
            o is Dictionary<string, object> d && d.TryGetValue(key, out object v) && v is double n ? n : (double?)null;

        public static int Int(object o, string key, int fallback = -1) =>
            Num(o, key) is double n ? (int)n : fallback;

        public static double[] Numbers(object o, string key)
        {
            List<object> list = Arr(o, key);
            if (list == null)
            {
                return null;
            }

            var result = new double[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is double n))
                {
                    return null;
                }

                result[i] = n;
            }

            return result;
        }

        sealed class Reader
        {
            const int MaxDepth = 128;
            readonly string m_Text;
            int m_Pos;

            public Reader(string text)
            {
                m_Text = text;
            }

            public bool AtEnd => m_Pos >= m_Text.Length;
            char Peek => AtEnd ? '\0' : m_Text[m_Pos];

            public ParseException Error(string message) => new ParseException(m_Pos, message);

            public void SkipWhitespace()
            {
                while (!AtEnd && (Peek == ' ' || Peek == '\t' || Peek == '\n' || Peek == '\r'))
                {
                    m_Pos++;
                }
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxDepth)
                {
                    throw Error("nested too deeply");
                }

                switch (Peek)
                {
                    case '{': return ReadObject(depth);
                    case '[': return ReadArray(depth);
                    case '"': return ReadString();
                    case 't': return Literal("true", true);
                    case 'f': return Literal("false", false);
                    case 'n': return Literal("null", null);
                    default: return ReadNumber();
                }
            }

            object Literal(string word, object value)
            {
                if (string.CompareOrdinal(m_Text, m_Pos, word, 0, word.Length) != 0)
                {
                    throw Error("unexpected character");
                }

                m_Pos += word.Length;
                return value;
            }

            Dictionary<string, object> ReadObject(int depth)
            {
                m_Pos++;
                var result = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWhitespace();
                if (Peek == '}')
                {
                    m_Pos++;
                    return result;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (Peek != '"')
                    {
                        throw Error("expected a key");
                    }

                    string key = ReadString();
                    SkipWhitespace();
                    if (Peek != ':')
                    {
                        throw Error("expected ':'");
                    }

                    m_Pos++;
                    SkipWhitespace();
                    result[key] = ReadValue(depth + 1);
                    SkipWhitespace();
                    if (Peek == ',')
                    {
                        m_Pos++;
                        continue;
                    }

                    if (Peek == '}')
                    {
                        m_Pos++;
                        return result;
                    }

                    throw Error("expected ',' or '}'");
                }
            }

            List<object> ReadArray(int depth)
            {
                m_Pos++;
                var result = new List<object>();
                SkipWhitespace();
                if (Peek == ']')
                {
                    m_Pos++;
                    return result;
                }

                while (true)
                {
                    SkipWhitespace();
                    result.Add(ReadValue(depth + 1));
                    SkipWhitespace();
                    if (Peek == ',')
                    {
                        m_Pos++;
                        continue;
                    }

                    if (Peek == ']')
                    {
                        m_Pos++;
                        return result;
                    }

                    throw Error("expected ',' or ']'");
                }
            }

            string ReadString()
            {
                m_Pos++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd)
                    {
                        throw Error("unterminated string");
                    }

                    char c = m_Text[m_Pos++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }

                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }

                    if (AtEnd)
                    {
                        throw Error("unterminated string");
                    }

                    char e = m_Text[m_Pos++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (m_Pos + 4 > m_Text.Length || !int.TryParse(m_Text.Substring(m_Pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                            {
                                throw Error("bad \\u escape");
                            }

                            sb.Append((char)code);
                            m_Pos += 4;
                            break;
                        default: throw Error($"bad escape '\\{e}'");
                    }
                }
            }

            double ReadNumber()
            {
                int start = m_Pos;
                while (!AtEnd && "+-0123456789.eE".IndexOf(Peek) >= 0)
                {
                    m_Pos++;
                }

                if (start == m_Pos || !double.TryParse(m_Text.Substring(start, m_Pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                {
                    throw Error("unexpected character");
                }

                return d;
            }
        }
    }
}
