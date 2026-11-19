using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Draws the simple SVG shapes icon sets use (path, line, circle, ellipse,
    /// rect, polyline, polygon) with Painter2D, stroked in the current colour
    /// like Lucide's own style. Enough SVG for icons, not a general renderer:
    /// no transforms, gradients or text.
    /// </summary>
    public static class SvgShapes
    {
        static readonly Regex s_Element = new Regex(@"<(path|line|circle|ellipse|rect|polyline|polygon)\b([^>]*)/?>", RegexOptions.Compiled);
        static readonly Regex s_Attribute = new Regex(@"([\w-]+)\s*=\s*""([^""]*)""", RegexOptions.Compiled);

        /// <summary>One drawable shape, already turned into path commands.</summary>
        public sealed class Shape
        {
            public readonly List<Segment> Segments = new List<Segment>();
            public bool Fill;
        }

        public enum Op
        {
            Move,
            Line,
            Cubic,
            Close,
        }

        public struct Segment
        {
            public Op Op;
            public Vector2 A, B, C;
        }

        static readonly Dictionary<string, List<Shape>> s_Cache = new Dictionary<string, List<Shape>>();

        /// <summary>Parses (and caches) the shape markup of an icon.</summary>
        public static List<Shape> Parse(string markup)
        {
            if (s_Cache.TryGetValue(markup, out List<Shape> cached))
            {
                return cached;
            }

            var shapes = new List<Shape>();
            foreach (Match element in s_Element.Matches(markup))
            {
                var a = new Dictionary<string, string>();
                foreach (Match attribute in s_Attribute.Matches(element.Groups[2].Value))
                {
                    a[attribute.Groups[1].Value] = attribute.Groups[2].Value;
                }

                var shape = new Shape { Fill = a.TryGetValue("fill", out string fill) && fill != "none" };
                switch (element.Groups[1].Value)
                {
                    case "path":
                        ParsePath(a.GetValueOrDefault("d", string.Empty), shape.Segments);
                        break;
                    case "line":
                        Move(shape, new Vector2(F(a, "x1"), F(a, "y1")));
                        Line(shape, new Vector2(F(a, "x2"), F(a, "y2")));
                        break;
                    case "circle":
                        Ellipse(shape, new Vector2(F(a, "cx"), F(a, "cy")), F(a, "r"), F(a, "r"));
                        break;
                    case "ellipse":
                        Ellipse(shape, new Vector2(F(a, "cx"), F(a, "cy")), F(a, "rx"), F(a, "ry"));
                        break;
                    case "rect":
                        Rect(shape, F(a, "x"), F(a, "y"), F(a, "width"), F(a, "height"),
                            a.ContainsKey("rx") ? F(a, "rx") : F(a, "ry"), a.ContainsKey("ry") ? F(a, "ry") : F(a, "rx"));
                        break;
                    case "polyline":
                    case "polygon":
                        List<float> n = Numbers(a.GetValueOrDefault("points", string.Empty));
                        for (int i = 0; i + 1 < n.Count; i += 2)
                        {
                            if (i == 0) Move(shape, new Vector2(n[0], n[1]));
                            else Line(shape, new Vector2(n[i], n[i + 1]));
                        }

                        if (element.Groups[1].Value == "polygon") shape.Segments.Add(new Segment { Op = Op.Close });
                        break;
                }

                if (shape.Segments.Count > 0)
                {
                    shapes.Add(shape);
                }
            }

            s_Cache[markup] = shapes;
            return shapes;
        }

        /// <summary>Draws parsed shapes, mapping the icon's <paramref name="viewBox"/>-unit square onto <paramref name="rect"/>.</summary>
        public static void Draw(Painter2D p, List<Shape> shapes, Rect rect, Color colour, float viewBox = 24f, float strokeWidth = 2f)
        {
            float scale = Mathf.Min(rect.width, rect.height) / viewBox;
            var origin = new Vector2(rect.x + (rect.width - viewBox * scale) * 0.5f, rect.y + (rect.height - viewBox * scale) * 0.5f);
            Vector2 T(Vector2 v) => origin + v * scale;

            p.strokeColor = colour;
            p.fillColor = colour;
            p.lineWidth = Mathf.Max(1f, strokeWidth * scale);
            p.lineCap = LineCap.Round;
            p.lineJoin = LineJoin.Round;
            foreach (Shape shape in shapes)
            {
                p.BeginPath();
                foreach (Segment s in shape.Segments)
                {
                    switch (s.Op)
                    {
                        case Op.Move: p.MoveTo(T(s.A)); break;
                        case Op.Line: p.LineTo(T(s.A)); break;
                        case Op.Cubic: p.BezierCurveTo(T(s.A), T(s.B), T(s.C)); break;
                        case Op.Close: p.ClosePath(); break;
                    }
                }

                if (shape.Fill) p.Fill();
                p.Stroke();
            }
        }

        static float F(Dictionary<string, string> a, string key) =>
            a.TryGetValue(key, out string v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 0f;

        static List<float> Numbers(string text)
        {
            var result = new List<float>();
            foreach (Match m in Regex.Matches(text, @"[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?"))
            {
                result.Add(float.Parse(m.Value, CultureInfo.InvariantCulture));
            }

            return result;
        }

        static void Move(Shape s, Vector2 v) => s.Segments.Add(new Segment { Op = Op.Move, A = v });
        static void Line(Shape s, Vector2 v) => s.Segments.Add(new Segment { Op = Op.Line, A = v });

        // Four cubic arcs approximate a circle; kappa is the control-point distance.
        const float Kappa = 0.5522847f;

        static void Ellipse(Shape s, Vector2 c, float rx, float ry)
        {
            float kx = rx * Kappa, ky = ry * Kappa;
            Move(s, c + new Vector2(rx, 0));
            s.Segments.Add(Cubic(c + new Vector2(rx, ky), c + new Vector2(kx, ry), c + new Vector2(0, ry)));
            s.Segments.Add(Cubic(c + new Vector2(-kx, ry), c + new Vector2(-rx, ky), c + new Vector2(-rx, 0)));
            s.Segments.Add(Cubic(c + new Vector2(-rx, -ky), c + new Vector2(-kx, -ry), c + new Vector2(0, -ry)));
            s.Segments.Add(Cubic(c + new Vector2(kx, -ry), c + new Vector2(rx, -ky), c + new Vector2(rx, 0)));
            s.Segments.Add(new Segment { Op = Op.Close });
        }

        static void Rect(Shape s, float x, float y, float w, float h, float rx, float ry)
        {
            rx = Mathf.Min(rx, w / 2f);
            ry = Mathf.Min(ry, h / 2f);
            if (rx <= 0f || ry <= 0f)
            {
                Move(s, new Vector2(x, y));
                Line(s, new Vector2(x + w, y));
                Line(s, new Vector2(x + w, y + h));
                Line(s, new Vector2(x, y + h));
                s.Segments.Add(new Segment { Op = Op.Close });
                return;
            }

            float kx = rx * (1 - Kappa), ky = ry * (1 - Kappa);
            Move(s, new Vector2(x + rx, y));
            Line(s, new Vector2(x + w - rx, y));
            s.Segments.Add(Cubic(new Vector2(x + w - kx, y), new Vector2(x + w, y + ky), new Vector2(x + w, y + ry)));
            Line(s, new Vector2(x + w, y + h - ry));
            s.Segments.Add(Cubic(new Vector2(x + w, y + h - ky), new Vector2(x + w - kx, y + h), new Vector2(x + w - rx, y + h)));
            Line(s, new Vector2(x + rx, y + h));
            s.Segments.Add(Cubic(new Vector2(x + kx, y + h), new Vector2(x, y + h - ky), new Vector2(x, y + h - ry)));
            Line(s, new Vector2(x, y + ry));
            s.Segments.Add(Cubic(new Vector2(x, y + ky), new Vector2(x + kx, y), new Vector2(x + rx, y)));
            s.Segments.Add(new Segment { Op = Op.Close });
        }

        static Segment Cubic(Vector2 a, Vector2 b, Vector2 c) => new Segment { Op = Op.Cubic, A = a, B = b, C = c };

        // ---------- Path data ----------

        sealed class Reader
        {
            readonly string m_Text;
            int m_Pos;

            public Reader(string text) => m_Text = text;

            void SkipSeparators()
            {
                while (m_Pos < m_Text.Length && (char.IsWhiteSpace(m_Text[m_Pos]) || m_Text[m_Pos] == ','))
                {
                    m_Pos++;
                }
            }

            public bool AtEnd
            {
                get
                {
                    SkipSeparators();
                    return m_Pos >= m_Text.Length;
                }
            }

            /// <summary>A command letter if one is next, else '\0'.</summary>
            public char PeekCommand()
            {
                SkipSeparators();
                return m_Pos < m_Text.Length && char.IsLetter(m_Text[m_Pos]) && m_Text[m_Pos] != 'e' && m_Text[m_Pos] != 'E' ? m_Text[m_Pos] : '\0';
            }

            public char ReadCommand() => m_Text[m_Pos++];

            public float Number()
            {
                SkipSeparators();
                int start = m_Pos;
                if (m_Pos < m_Text.Length && (m_Text[m_Pos] == '-' || m_Text[m_Pos] == '+')) m_Pos++;
                bool dot = false;
                while (m_Pos < m_Text.Length)
                {
                    char c = m_Text[m_Pos];
                    if (char.IsDigit(c)) m_Pos++;
                    else if (c == '.' && !dot) { dot = true; m_Pos++; }
                    else if ((c == 'e' || c == 'E') && m_Pos + 1 < m_Text.Length && (char.IsDigit(m_Text[m_Pos + 1]) || m_Text[m_Pos + 1] == '-'))
                    {
                        m_Pos += 2;
                        while (m_Pos < m_Text.Length && char.IsDigit(m_Text[m_Pos])) m_Pos++;
                        break;
                    }
                    else break;
                }

                if (start == m_Pos) throw new FormatException($"number expected at {start} in '{m_Text}'");
                return float.Parse(m_Text.Substring(start, m_Pos - start), CultureInfo.InvariantCulture);
            }

            /// <summary>An arc flag: a single 0 or 1, which SVG allows without separators ("a2 2 0 012-2").</summary>
            public bool Flag()
            {
                SkipSeparators();
                return m_Text[m_Pos++] == '1';
            }
        }

        public static void ParsePath(string d, List<Segment> output)
        {
            var r = new Reader(d);
            Vector2 current = default, start = default, lastControl = default;
            char command = '\0';
            char previous = '\0';
            while (!r.AtEnd)
            {
                char next = r.PeekCommand();
                if (next != '\0')
                {
                    command = r.ReadCommand();
                }
                else if (command == 'M')
                {
                    command = 'L'; // extra pairs after a move are lines
                }
                else if (command == 'm')
                {
                    command = 'l';
                }

                bool relative = char.IsLower(command);
                Vector2 Rel(Vector2 v) => relative ? current + v : v;
                switch (char.ToUpperInvariant(command))
                {
                    case 'M':
                        current = start = Rel(new Vector2(r.Number(), r.Number()));
                        output.Add(new Segment { Op = Op.Move, A = current });
                        break;
                    case 'L':
                        current = Rel(new Vector2(r.Number(), r.Number()));
                        output.Add(new Segment { Op = Op.Line, A = current });
                        break;
                    case 'H':
                        float h = r.Number();
                        current = new Vector2(relative ? current.x + h : h, current.y);
                        output.Add(new Segment { Op = Op.Line, A = current });
                        break;
                    case 'V':
                        float v = r.Number();
                        current = new Vector2(current.x, relative ? current.y + v : v);
                        output.Add(new Segment { Op = Op.Line, A = current });
                        break;
                    case 'C':
                    {
                        Vector2 c1 = Rel(new Vector2(r.Number(), r.Number()));
                        Vector2 c2 = Rel(new Vector2(r.Number(), r.Number()));
                        Vector2 end = Rel(new Vector2(r.Number(), r.Number()));
                        output.Add(Cubic(c1, c2, end));
                        lastControl = c2;
                        current = end;
                        break;
                    }

                    case 'S':
                    {
                        Vector2 c1 = "CcSs".IndexOf(previous) >= 0 ? 2 * current - lastControl : current;
                        Vector2 c2 = Rel(new Vector2(r.Number(), r.Number()));
                        Vector2 end = Rel(new Vector2(r.Number(), r.Number()));
                        output.Add(Cubic(c1, c2, end));
                        lastControl = c2;
                        current = end;
                        break;
                    }

                    case 'Q':
                    {
                        Vector2 q = Rel(new Vector2(r.Number(), r.Number()));
                        Vector2 end = Rel(new Vector2(r.Number(), r.Number()));
                        output.Add(Cubic(current + 2f / 3f * (q - current), end + 2f / 3f * (q - end), end));
                        lastControl = q;
                        current = end;
                        break;
                    }

                    case 'T':
                    {
                        Vector2 q = "QqTt".IndexOf(previous) >= 0 ? 2 * current - lastControl : current;
                        Vector2 end = Rel(new Vector2(r.Number(), r.Number()));
                        output.Add(Cubic(current + 2f / 3f * (q - current), end + 2f / 3f * (q - end), end));
                        lastControl = q;
                        current = end;
                        break;
                    }

                    case 'A':
                    {
                        float rx = r.Number(), ry = r.Number(), rotation = r.Number();
                        bool large = r.Flag(), sweep = r.Flag();
                        Vector2 end = Rel(new Vector2(r.Number(), r.Number()));
                        Arc(output, current, end, rx, ry, rotation, large, sweep);
                        current = end;
                        break;
                    }

                    case 'Z':
                        output.Add(new Segment { Op = Op.Close });
                        current = start;
                        break;
                    default:
                        throw new FormatException($"unsupported path command '{command}' in '{d}'");
                }

                previous = command;
            }
        }

        /// <summary>An SVG elliptical arc as cubic Béziers (endpoint to centre parameterisation, SVG spec F.6).</summary>
        static void Arc(List<Segment> output, Vector2 from, Vector2 to, float rx, float ry, float rotationDegrees, bool large, bool sweep)
        {
            if (rx == 0f || ry == 0f || from == to)
            {
                output.Add(new Segment { Op = Op.Line, A = to });
                return;
            }

            rx = Mathf.Abs(rx);
            ry = Mathf.Abs(ry);
            float phi = rotationDegrees * Mathf.Deg2Rad;
            float cos = Mathf.Cos(phi), sin = Mathf.Sin(phi);
            Vector2 half = (from - to) * 0.5f;
            var p = new Vector2(cos * half.x + sin * half.y, -sin * half.x + cos * half.y);

            float lambda = p.x * p.x / (rx * rx) + p.y * p.y / (ry * ry);
            if (lambda > 1f)
            {
                float s = Mathf.Sqrt(lambda);
                rx *= s;
                ry *= s;
            }

            float numerator = rx * rx * ry * ry - rx * rx * p.y * p.y - ry * ry * p.x * p.x;
            float denominator = rx * rx * p.y * p.y + ry * ry * p.x * p.x;
            float coefficient = Mathf.Sqrt(Mathf.Max(0f, numerator / denominator)) * (large == sweep ? -1f : 1f);
            var cp = new Vector2(coefficient * rx * p.y / ry, -coefficient * ry * p.x / rx);
            Vector2 centre = new Vector2(cos * cp.x - sin * cp.y, sin * cp.x + cos * cp.y) + (from + to) * 0.5f;

            float Angle(Vector2 u, Vector2 v) => Mathf.Atan2(u.x * v.y - u.y * v.x, Vector2.Dot(u, v));
            var u1 = new Vector2((p.x - cp.x) / rx, (p.y - cp.y) / ry);
            var u2 = new Vector2((-p.x - cp.x) / rx, (-p.y - cp.y) / ry);
            float theta = Angle(Vector2.right, u1);
            float delta = Angle(u1, u2);
            if (!sweep && delta > 0f) delta -= 2f * Mathf.PI;
            else if (sweep && delta < 0f) delta += 2f * Mathf.PI;

            int pieces = Mathf.CeilToInt(Mathf.Abs(delta) / (Mathf.PI / 2f) - 1e-4f);
            float step = delta / pieces;
            float k = 4f / 3f * Mathf.Tan(step / 4f);
            Vector2 Point(float t) => centre + new Vector2(cos * rx * Mathf.Cos(t) - sin * ry * Mathf.Sin(t), sin * rx * Mathf.Cos(t) + cos * ry * Mathf.Sin(t));
            Vector2 Tangent(float t) => new Vector2(-cos * rx * Mathf.Sin(t) - sin * ry * Mathf.Cos(t), -sin * rx * Mathf.Sin(t) + cos * ry * Mathf.Cos(t));
            for (int i = 0; i < pieces; i++)
            {
                float t0 = theta + i * step, t1 = t0 + step;
                Vector2 end = i == pieces - 1 ? to : Point(t1);
                output.Add(Cubic(Point(t0) + k * Tangent(t0), end - k * Tangent(t1), end));
            }
        }
    }
}
