using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads
{
    /// <summary>One strip of a road preset as a file gives it; the surface is the lane type's own when not given.</summary>
    public readonly struct PresetLane
    {
        public readonly LaneType Type;
        public readonly LaneDirection Direction;
        public readonly float Width;
        public readonly Surface? Surface;

        public PresetLane(LaneType type, LaneDirection direction, float width, Surface? surface)
        {
            Type = type;
            Direction = direction;
            Width = width;
            Surface = surface;
        }
    }

    /// <summary>
    /// A road preset as read from a package file, before it becomes a
    /// cross-section (<c>RoadPresetLoader</c>): lanes left to
    /// right for right-hand traffic, then supplements switched on in order
    /// and wires overhead.
    /// </summary>
    public sealed class RoadPresetData
    {
        public string Id;
        public string Name;
        public RoadClass Class;

        /// <summary>Speed limit in metres per second (the file gives km/h).</summary>
        public float SpeedLimit;

        public readonly List<PresetLane> Lanes = new List<PresetLane>();

        /// <summary>Road supplement words ("water", "tram", "trolleybus"...), applied in this order.</summary>
        public readonly List<string> Supplements = new List<string>();

        /// <summary>Overhead wire words: "trolleybus", "tram", "rail", "third-rail".</summary>
        public readonly List<string> Overhead = new List<string>();

        /// <summary>Gauge of its tram track in millimetres; 0 for standard gauge.</summary>
        public int TrackGaugeMm;
    }

    /// <summary>
    /// Reads road and railway presets from a package's preset files (listed
    /// under <c>roads</c> in manifest.toml). One table per preset, its id as
    /// the table name. The base game's are in the package <c>core.roads</c>;
    /// the format is in docs/MODDING.md ("Road and rail presets").
    /// <code>
    /// ["someone.boulevard"]
    /// name = "Boulevard"
    /// class = "arterial"          # local, collector, arterial, rural, motorway, footway, trunk
    /// speed = 50                  # km/h
    /// lanes = ["sidewalk both 4 calcada", "driving backward 3.5", "median both 2", "driving forward 3.5", "sidewalk both 4 calcada"]
    /// supplements = ["water", "trees"]   # optional, switched on in order
    /// overhead = ["trolleybus"]          # optional
    ///
    /// ["someone.rail.heritage"]
    /// network = "rail"
    /// name = "Heritage line"
    /// kind = "heavy"              # light-rail, metro, commuter, heavy, high-speed
    /// electrification = "none"    # none, overhead, third-rail
    /// power = "25kV 50Hz"         # when electrified
    /// speed = 60
    /// clearance = 4.8             # metres above the rails
    /// strips = ["cess 3", "track both main 4 1000", "cess 3"]
    /// </code>
    /// </summary>
    public static class RoadPresetFile
    {
        public const string ManifestKey = "roads";

        /// <summary>The same factor the built-in presets are written with, so speeds read from files match them exactly.</summary>
        const float Kmh = 1f / 3.6f;

        /// <summary>
        /// Reads every preset of a file. A preset with a problem is left out
        /// and the problem added to <paramref name="errors"/> (prefixed with
        /// <paramref name="where"/>); the others are kept.
        /// </summary>
        public static void Parse(string where, string text, List<RoadPresetData> roads, List<RailCrossSection> rails, List<string> errors)
        {
            Dictionary<string, object> toml;
            try
            {
                toml = TomlLite.Parse(text);
            }
            catch (TomlLite.ParseException e)
            {
                errors.Add($"{where}: {e.Message}");
                return;
            }

            foreach (KeyValuePair<string, object> entry in toml)
            {
                if (!(entry.Value is Dictionary<string, object> table))
                {
                    errors.Add($"{where}: '{entry.Key}' is not a preset: give each preset its own [\"id\"] table");
                    continue;
                }

                try
                {
                    if (!ModManifest.IsValidId(entry.Key))
                    {
                        throw new FormatException("the id must look like \"yourname.my-road\"");
                    }

                    string network = Text(table, "network", false) ?? "road";
                    switch (network)
                    {
                        case "road":
                            roads.Add(ReadRoad(entry.Key, table));
                            break;
                        case "rail":
                            rails.Add(ReadRail(entry.Key, table));
                            break;
                        default:
                            throw new FormatException($"network '{network}' is not road or rail");
                    }
                }
                catch (FormatException e)
                {
                    errors.Add($"{where}: {entry.Key}: {e.Message}");
                }
            }
        }

        static RoadPresetData ReadRoad(string id, Dictionary<string, object> table)
        {
            var preset = new RoadPresetData
            {
                Id = id,
                Name = Text(table, "name", false) ?? id,
                Class = Word<RoadClass>(Text(table, "class", true), "class"),
                SpeedLimit = (float)Number(table, "speed", true) * Kmh,
                TrackGaugeMm = (int)Number(table, "gauge", false),
            };

            foreach (string lane in List(table, "lanes", true))
            {
                preset.Lanes.Add(ReadLane(lane));
            }

            preset.Supplements.AddRange(List(table, "supplements", false));
            foreach (string wire in List(table, "overhead", false))
            {
                if (Array.IndexOf(OverheadWords, wire) < 0)
                {
                    throw new FormatException($"overhead '{wire}' is not one of {string.Join(", ", OverheadWords)}");
                }

                preset.Overhead.Add(wire);
            }

            return preset;
        }

        /// <summary>The words <c>overhead</c> takes.</summary>
        public static readonly string[] OverheadWords = { "trolleybus", "tram", "rail", "third-rail" };

        /// <summary>Reads "driving forward 3.5" or "sidewalk both 4 calcada": type, direction, width in metres, optional surface.</summary>
        public static PresetLane ReadLane(string text)
        {
            string[] parts = Split(text);
            if (parts.Length < 3 || parts.Length > 4)
            {
                throw new FormatException($"lane \"{text}\" should read \"<type> <direction> <width> [surface]\"");
            }

            return new PresetLane(
                Word<LaneType>(parts[0], "lane type"),
                Word<LaneDirection>(parts[1], "direction"),
                Width(parts[2], text),
                parts.Length == 4 ? Word<Surface>(parts[3], "surface") : (Surface?)null);
        }

        static RailCrossSection ReadRail(string id, Dictionary<string, object> table)
        {
            string kindWord = Text(table, "kind", true);
            if (!RailKindExtensions.TryParse(kindWord, out RailKind kind))
            {
                throw new FormatException($"kind '{kindWord}' is not light-rail, metro, commuter, heavy or high-speed");
            }

            string electrificationWord = Text(table, "electrification", false) ?? "none";
            if (!ElectrificationExtensions.TryParse(electrificationWord, out Electrification electrification))
            {
                throw new FormatException($"electrification '{electrificationWord}' is not none, overhead or third-rail");
            }

            PowerSystem power = default;
            string powerText = Text(table, "power", false);
            if (powerText != null && !PowerSystem.TryParse(powerText, out power))
            {
                throw new FormatException($"power '{powerText}' is not a power system such as \"25kV 50Hz\" or \"750V DC\"");
            }

            if (electrification != Electrification.None && power.IsNone)
            {
                power = RailRules.Current.PowerOf(kind, electrification);
            }

            var strips = new List<RailStrip>();
            foreach (string strip in List(table, "strips", true))
            {
                strips.Add(ReadStrip(strip));
            }

            float clearance = table.ContainsKey("clearance") ? (float)Number(table, "clearance", true) : 0f;
            return new RailCrossSection(id, Text(table, "name", false) ?? id, kind, electrification, power,
                (float)Number(table, "speed", true) * Kmh, clearance, strips);
        }

        /// <summary>Reads "cess 4.5", "interspace 1.5" or "track forward main 4.5 1668" (a dual-gauge track "1668+1435").</summary>
        public static RailStrip ReadStrip(string text)
        {
            string[] parts = Split(text);
            RailStripType type = parts.Length > 0 ? Word<RailStripType>(parts[0], "strip type") : RailStripType.Cess;
            if (type != RailStripType.Track)
            {
                if (parts.Length != 2)
                {
                    throw new FormatException($"strip \"{text}\" should read \"<cess|interspace> <width>\"");
                }

                return new RailStrip(type, Width(parts[1], text));
            }

            if (parts.Length != 5)
            {
                throw new FormatException($"track \"{text}\" should read \"track <direction> <role> <width> <gauge mm>\"");
            }

            string[] gauges = parts[4].Split('+');
            if (gauges.Length > 2 || !int.TryParse(gauges[0], NumberStyles.None, CultureInfo.InvariantCulture, out int gauge)
                || (gauges.Length == 2 && !int.TryParse(gauges[1], NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            {
                throw new FormatException($"gauge '{parts[4]}' should be millimetres, such as 1435 or 1668+1435");
            }

            int second = gauges.Length == 2 ? int.Parse(gauges[1], CultureInfo.InvariantCulture) : 0;
            return new RailStrip(RailStripType.Track, Width(parts[3], text),
                Word<TrackDirection>(parts[1], "direction"), Word<TrackRole>(parts[2], "track role"), gauge, second);
        }

        /// <summary>An enum value from its name in lower case with hyphens: "shared-left-turn" is SharedLeftTurn.</summary>
        public static T Word<T>(string word, string what) where T : struct, Enum
        {
            string wanted = (word ?? string.Empty).Replace("-", string.Empty).Replace("_", string.Empty);
            foreach (T value in (T[])Enum.GetValues(typeof(T)))
            {
                if (string.Equals(value.ToString(), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return value;
                }
            }

            var known = new List<string>();
            foreach (T value in (T[])Enum.GetValues(typeof(T)))
            {
                known.Add(Kebab(value.ToString()));
            }

            throw new FormatException($"{what} '{word}' is not one of {string.Join(", ", known)}");
        }

        /// <summary>"SharedLeftTurn" as "shared-left-turn".</summary>
        public static string Kebab(string name)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]))
                {
                    sb.Append('-');
                }

                sb.Append(char.ToLowerInvariant(name[i]));
            }

            return sb.ToString();
        }

        static string[] Split(string text) => (text ?? string.Empty).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        static float Width(string word, string text)
        {
            if (!double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double width) || !(width > 0) || width > 50)
            {
                throw new FormatException($"width '{word}' in \"{text}\" should be metres above 0");
            }

            return (float)width;
        }

        static string Text(Dictionary<string, object> table, string key, bool required)
        {
            if (!table.TryGetValue(key, out object value))
            {
                if (required) throw new FormatException($"\"{key}\" is missing");
                return null;
            }

            return value as string ?? throw new FormatException($"\"{key}\" must be a string");
        }

        static double Number(Dictionary<string, object> table, string key, bool required)
        {
            if (!table.TryGetValue(key, out object value))
            {
                return required ? throw new FormatException($"\"{key}\" is missing") : 0;
            }

            return value switch
            {
                long l => l,
                double d => d,
                _ => throw new FormatException($"\"{key}\" must be a number"),
            };
        }

        static List<string> List(Dictionary<string, object> table, string key, bool required)
        {
            var list = new List<string>();
            if (!table.TryGetValue(key, out object value))
            {
                return required ? throw new FormatException($"\"{key}\" is missing") : list;
            }

            if (!(value is List<object> items))
            {
                throw new FormatException($"\"{key}\" must be a list of strings");
            }

            foreach (object item in items)
            {
                list.Add(item as string ?? throw new FormatException($"\"{key}\" must be a list of strings"));
            }

            return list;
        }
    }
}
