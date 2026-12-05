using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenSquare.Core.Transit
{
    /// <summary>
    /// Line colours, 0xRRGGBB, as on a network map. A line keeps the colour
    /// the player chose; 0 means none chosen, and the line takes the palette
    /// colour of its number (line 1 red, line 2 blue...), so lines from
    /// older saves keep the colours they always had.
    /// </summary>
    public static class LineColours
    {
        /// <summary>The colours a line is given and the player steps through, in order.</summary>
        public static readonly int[] Palette =
        {
            0xE64D40, 0x408CE6, 0x4DB873, 0xF2B333,
            0x9966CC, 0x26B3BF, 0xE680B3, 0x8C7359,
            0x2E7D32, 0x1A3D8C, 0xB33A1A, 0x6B6B73,
        };

        /// <summary>The first eight are the colours lines had by number before they could choose one.</summary>
        public const int ByNumberCount = 8;

        /// <summary>The colour a line with no colour of its own has, by its number.</summary>
        public static int ByNumber(int number)
        {
            int n = ((number - 1) % ByNumberCount + ByNumberCount) % ByNumberCount;
            return Palette[n];
        }

        /// <summary>A line's colour: the one chosen, or its number's.</summary>
        public static int Of(int chosen, int number) => chosen != 0 ? chosen & 0xFFFFFF : ByNumber(number);

        /// <summary>
        /// The next colour in the palette after the line's colour now (the
        /// first one when its colour is not in the palette). Never 0, so it
        /// always counts as chosen.
        /// </summary>
        public static int Next(int chosen, int number)
        {
            int now = Of(chosen, number);
            int i = Array.IndexOf(Palette, now);
            return Palette[(i + 1) % Palette.Length];
        }

        /// <summary>A colour as people write it: #RRGGBB.</summary>
        public static string Hex(int colour) => "#" + (colour & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);

        /// <summary>
        /// Reads a colour the player typed: six hexadecimal digits (or three,
        /// each doubled), with or without #. Black comes out as 000001, since 0
        /// means no colour chosen. False for anything else.
        /// </summary>
        public static bool TryParse(string text, out int colour)
        {
            colour = 0;
            string s = text?.Trim() ?? string.Empty;
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.Length == 3) s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            if (s.Length != 6) return false;
            foreach (char c in s)
            {
                if (!Uri.IsHexDigit(c)) return false;
            }

            colour = Math.Max(1, int.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            return true;
        }

        /// <summary>Red, green and blue from 0 to 1.</summary>
        public static (float r, float g, float b) Rgb(int colour) =>
            (((colour >> 16) & 0xFF) / 255f, ((colour >> 8) & 0xFF) / 255f, (colour & 0xFF) / 255f);

        /// <summary>Black or white, whichever reads better on the colour (numbers on a line badge).</summary>
        public static bool Dark(int colour)
        {
            (float r, float g, float b) = Rgb(colour);
            return 0.299f * r + 0.587f * g + 0.114f * b > 0.6f;
        }
    }

    /// <summary>The lines whose names the player chooses (those the lines panel lists).</summary>
    public enum NamedLineKind : byte
    {
        /// <summary>Bus, trolleybus, coach, tram, metro and train lines.</summary>
        Transit,
        Monorail,
        // Append only: commands send these numbers.
        Ferry,
        CableCar,
        Funicular,
        Helicopter,
    }

    /// <summary>
    /// A line as it is written on stops, the map and its card: its badge (the
    /// number, "M2" for a monorail) and the name the player gave it, if any.
    /// The name is cleaned like a street's (<see cref="Roads.StreetNames.Clean"/>).
    /// </summary>
    public static class LineLabels
    {
        public static string Of(string badge, string name) => string.IsNullOrEmpty(name) ? badge : badge + " " + name;
    }

    /// <summary>
    /// Picking a line drawn on the map: the line whose path passes nearest a
    /// point on the ground, within reach. Paths are on the ground plane, as
    /// x and z pairs. Ties go to the lower line number, so the same click
    /// always picks the same line.
    /// </summary>
    public static class LinePicking
    {
        /// <summary>Distance from a point to the segment a-b, on the ground.</summary>
        public static float DistanceToSegment(float px, float pz, float ax, float az, float bx, float bz)
        {
            float dx = bx - ax, dz = bz - az;
            float length2 = dx * dx + dz * dz;
            float t = length2 <= 1e-9f ? 0f : Math.Clamp(((px - ax) * dx + (pz - az) * dz) / length2, 0f, 1f);
            float cx = ax + t * dx - px, cz = az + t * dz - pz;
            return MathF.Sqrt(cx * cx + cz * cz);
        }

        /// <summary>Distance from a point to a path (points as x, z pairs); infinity for an empty path.</summary>
        public static float DistanceToPath(float px, float pz, IReadOnlyList<(float x, float z)> path)
        {
            if (path == null || path.Count == 0)
            {
                return float.PositiveInfinity;
            }

            if (path.Count == 1)
            {
                return DistanceToSegment(px, pz, path[0].x, path[0].z, path[0].x, path[0].z);
            }

            float best = float.PositiveInfinity;
            for (int i = 0; i + 1 < path.Count; i++)
            {
                best = MathF.Min(best, DistanceToSegment(px, pz, path[i].x, path[i].z, path[i + 1].x, path[i + 1].z));
            }

            return best;
        }

        /// <summary>The number of the line nearest the point within <paramref name="reach"/> metres, or 0 for none.</summary>
        public static int Nearest(IEnumerable<(int number, IReadOnlyList<(float x, float z)> path)> lines, float px, float pz, float reach)
        {
            int found = 0;
            float best = reach;
            foreach ((int number, IReadOnlyList<(float x, float z)> path) in lines)
            {
                float d = DistanceToPath(px, pz, path);
                if (d <= reach && (found == 0 || d < best || (d == best && number < found)))
                {
                    best = d;
                    found = number;
                }
            }

            return found;
        }
    }

    /// <summary>
    /// A line of the kinds that have no road or rail route (ferry, cable car,
    /// funicular, monorail, helicopter shuttle) as the lines overlay draws it
    /// (issue #829): the points it passes, in order, and the ones that are
    /// stops.
    /// </summary>
    public sealed class MapShape
    {
        /// <summary>Where the line goes, x, y and z.</summary>
        public readonly List<(float x, float y, float z)> Path = new List<(float, float, float)>();

        /// <summary>Its stations, piers or pads, in order.</summary>
        public readonly List<(float x, float y, float z)> Stops = new List<(float, float, float)>();
    }

    /// <summary>
    /// The shapes the lines overlay draws for ferries, cable cars, funiculars,
    /// monorails and helicopter shuttles (issue #829), from the points each
    /// keeps. Pure.
    /// </summary>
    public static class LineMapShapes
    {
        /// <summary>
        /// A line through points of which some are stops (a ferry's route
        /// with its piers, a cable car's towers and stations, a monorail's
        /// beam). Points on top of the one before are left out.
        /// </summary>
        public static MapShape Chain(IReadOnlyList<(float x, float y, float z, bool stop)> points)
        {
            var shape = new MapShape();
            if (points == null)
            {
                return shape;
            }

            foreach ((float x, float y, float z, bool stop) in points)
            {
                if (shape.Path.Count > 0)
                {
                    (float lx, float ly, float lz) = shape.Path[shape.Path.Count - 1];
                    if (Math.Abs(lx - x) < 0.01f && Math.Abs(lz - z) < 0.01f)
                    {
                        // The same place again: it can still be a stop.
                        if (stop && (shape.Stops.Count == 0 || shape.Stops[shape.Stops.Count - 1] != (lx, ly, lz)))
                        {
                            shape.Stops.Add((lx, ly, lz));
                        }

                        continue;
                    }
                }

                shape.Path.Add((x, y, z));
                if (stop)
                {
                    shape.Stops.Add((x, y, z));
                }
            }

            return shape;
        }

        /// <summary>A line of two stops joined straight (a funicular's stations, a helicopter shuttle's pads).</summary>
        public static MapShape Between((float x, float y, float z) from, (float x, float y, float z) to)
        {
            var shape = new MapShape();
            shape.Path.Add(from);
            shape.Path.Add(to);
            shape.Stops.Add(from);
            shape.Stops.Add(to);
            return shape;
        }

        /// <summary>The line's points as x and z pairs, for picking it by a click.</summary>
        public static List<(float x, float z)> Ground(MapShape shape)
        {
            var list = new List<(float x, float z)>();
            if (shape != null)
            {
                foreach (var p in shape.Path) list.Add((p.x, p.z));
            }

            return list;
        }

        /// <summary>
        /// The line nearest a point among several kinds' (kind, number, path),
        /// within reach; ties go to the lower kind, then the lower number.
        /// Found is false when none is near.
        /// </summary>
        public static bool Nearest(IEnumerable<(NamedLineKind kind, int number, IReadOnlyList<(float x, float z)> path)> lines, float px, float pz, float reach,
            out NamedLineKind kind, out int number)
        {
            kind = NamedLineKind.Transit;
            number = 0;
            float best = reach;
            bool found = false;
            foreach ((NamedLineKind k, int n, IReadOnlyList<(float x, float z)> path) in lines)
            {
                float d = LinePicking.DistanceToPath(px, pz, path);
                if (d > reach)
                {
                    continue;
                }

                bool better = !found || d < best || (d == best && (k < kind || (k == kind && n < number)));
                if (better)
                {
                    best = d;
                    kind = k;
                    number = n;
                    found = true;
                }
            }

            return found;
        }
    }
}
