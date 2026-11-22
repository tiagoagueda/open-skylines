using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenSkylines.Core.Rail
{
    /// <summary>
    /// Reads an OpenStreetMap railway way's tags into a railway preset, so a
    /// map made from a real place can lay its lines with their real kind,
    /// gauge and power: <c>railway</c>, <c>usage</c>, <c>highspeed</c>,
    /// <c>railway:traffic_mode</c>, <c>tracks</c>, <c>electrified</c>,
    /// <c>voltage</c>, <c>frequency</c>, <c>gauge</c> and <c>maxspeed</c>.
    /// OSM usually draws each track as its own way, so <c>tracks</c> is 1
    /// unless tagged; the importer merges parallel ways.
    /// </summary>
    public static class OsmRail
    {
        /// <summary>
        /// The railway section for a way, or null when the way is not a railway
        /// this game builds as rail (trams are road lanes; disused, abandoned,
        /// funiculars and miniature railways are left out).
        /// </summary>
        public static RailCrossSection Section(IReadOnlyDictionary<string, string> tags, RailRules rules)
        {
            if (!TryKind(tags, out RailKind kind))
            {
                return null;
            }

            int tracks = 1;
            if (tags.TryGetValue("tracks", out string t) && int.TryParse(First(t), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
            {
                tracks = Math.Max(1, Math.Min(4, n));
            }

            Electrification e = Electrification.None;
            if (tags.TryGetValue("electrified", out string el))
            {
                e = First(el) switch
                {
                    "contact_line" or "yes" => Electrification.Overhead,
                    "rail" or "4th_rail" => Electrification.ThirdRail,
                    _ => Electrification.None,
                };
            }

            PowerSystem power = default;
            if (e != Electrification.None)
            {
                power = rules.PowerOf(kind, e);
                if (tags.TryGetValue("voltage", out string v) && int.TryParse(First(v), NumberStyles.None, CultureInfo.InvariantCulture, out int volts) && volts > 0 && volts <= 50_000)
                {
                    int centiHz = volts >= 10_000 ? (volts == 15_000 ? 1670 : 5000) : 0;
                    if (tags.TryGetValue("frequency", out string f) &&
                        double.TryParse(First(f), NumberStyles.Float, CultureInfo.InvariantCulture, out double hz) && hz >= 0 && hz <= 100)
                    {
                        centiHz = (int)Math.Round(hz * 100);
                    }

                    power = new PowerSystem(volts, centiHz);
                }
            }

            int gauge = 0;
            int second = 0;
            if (tags.TryGetValue("gauge", out string g))
            {
                string[] parts = g.Split(';');
                if (int.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int g1) && g1 >= 600 && g1 <= 1700)
                {
                    gauge = g1;
                }

                if (gauge > 0 && parts.Length > 1 && int.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int g2) && g2 >= 600 && g2 <= 1700 && g2 != gauge)
                {
                    second = g2;
                }
            }

            RailCrossSection section = RailPresets.Compose(kind, tracks, e, rules, gauge, second, power);
            if (tags.TryGetValue("maxspeed", out string ms) && TryMaxSpeed(ms, out float speed))
            {
                section.SpeedLimit = e == Electrification.ThirdRail ? Math.Min(speed, rules.ThirdRailMaxSpeed) : speed;
            }

            return section;
        }

        static bool TryKind(IReadOnlyDictionary<string, string> tags, out RailKind kind)
        {
            kind = RailKind.Heavy;
            if (!tags.TryGetValue("railway", out string railway))
            {
                return false;
            }

            switch (railway)
            {
                case "light_rail":
                    kind = RailKind.LightRail;
                    return true;
                case "subway":
                    kind = RailKind.Metro;
                    return true;
                case "rail":
                case "narrow_gauge":
                    break;
                default:
                    return false;
            }

            bool highSpeed = tags.TryGetValue("highspeed", out string hs) && hs == "yes";
            if (!highSpeed && tags.TryGetValue("maxspeed", out string ms) && TryMaxSpeed(ms, out float speed))
            {
                highSpeed = speed >= 250f / 3.6f - 0.01f;
            }

            if (highSpeed)
            {
                kind = RailKind.HighSpeed;
            }
            else if (tags.TryGetValue("railway:traffic_mode", out string mode) && mode == "passenger" &&
                     !(tags.TryGetValue("usage", out string usage) && usage == "main"))
            {
                kind = RailKind.Commuter;
            }
            else
            {
                kind = RailKind.Heavy;
            }

            return true;
        }

        /// <summary>OSM maxspeed: "120" (km/h), "75 mph", "80 knots" is not rail. Returns metres per second.</summary>
        public static bool TryMaxSpeed(string text, out float speed)
        {
            speed = 0f;
            string s = First(text);
            float factor = 1f / 3.6f;
            if (s.EndsWith("mph", StringComparison.Ordinal))
            {
                factor = 0.44704f;
                s = s.Substring(0, s.Length - 3).Trim();
            }
            else if (s.EndsWith("km/h", StringComparison.Ordinal))
            {
                s = s.Substring(0, s.Length - 4).Trim();
            }

            if (!float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || value <= 0f || value > 700f)
            {
                return false;
            }

            speed = value * factor;
            return true;
        }

        static string First(string value) => (value ?? string.Empty).Split(';')[0].Trim();
    }
}
