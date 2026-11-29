using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Roads
{
    /// <summary>One strip of a road preset as a file gives it; the surface is the lane type's own when not given.</summary>
    public readonly struct PresetLane
    {
        public readonly LaneType Type;
        public readonly LaneDirection Direction;
        public readonly float Width;
        public readonly Surface? Surface;

        /// <summary>Movements marked on the lane at the junction it leads into; None for no marking (every movement the junction offers).</summary>
        public readonly TurnMask Turns;

        public PresetLane(LaneType type, LaneDirection direction, float width, Surface? surface, TurnMask turns = TurnMask.None)
        {
            Type = type;
            Direction = direction;
            Width = width;
            Surface = surface;
            Turns = turns;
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

        /// <summary>
        /// Utility supplement words ("water", "low-voltage") the road tool adds when
        /// a player picks the preset (issue #638). They are not part of the preset.
        /// </summary>
        public readonly List<string> Starter = new List<string>();

        /// <summary>Gauge of its tram track in millimetres; 0 for standard gauge.</summary>
        public int TrackGaugeMm;

        /// <summary>Whether buses may stop on it (<c>bus_stops</c>), over its class's rule (issue #824).</summary>
        public BusStoppingRule BusStops;

        /// <summary>How the bays of its parking strips are laid out and reserved (the default: parallel, none reserved).</summary>
        public KerbParking Kerb;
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
    /// lanes = ["sidewalk both 4 calcada", "parking backward 4.8", "driving backward 3.5", "median both 2",
    ///          "driving forward 3.5 turns=left+straight", "driving forward 3.5 turns=right", "sidewalk both 4 calcada"]
    /// supplements = ["water", "trees"]   # optional, switched on in order
    /// overhead = ["trolleybus"]          # optional
    /// starter = ["water", "low-voltage"] # optional: utility lines the road tool adds when a player picks it
    /// parking = "angled"                 # optional: bay layout of every parking strip
    /// bays = ["disabled 2", "ev-charging 1"]  # optional: reserved bays per 100 m of kerb
    /// charger = "dc-fast"                # optional, with ev-charging bays
    /// bus_stops = false                  # optional: whether buses may stop on it; left out, the ruleset's rule for its class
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
            preset.Starter.AddRange(List(table, "starter", false));
            foreach (string wire in List(table, "overhead", false))
            {
                if (Array.IndexOf(OverheadWords, wire) < 0)
                {
                    throw new FormatException($"overhead '{wire}' is not one of {string.Join(", ", OverheadWords)}");
                }

                preset.Overhead.Add(wire);
            }

            preset.Kerb = ReadKerb(table, preset);
            if (table.TryGetValue("bus_stops", out object busStops))
            {
                if (!(busStops is bool allowed)) throw new FormatException("\"bus_stops\" must be true or false");
                preset.BusStops = allowed ? BusStoppingRule.Allowed : BusStoppingRule.Forbidden;
            }

            return preset;
        }

        /// <summary>
        /// The kerb parking keys: <c>parking</c> (bay layout), <c>bays</c>
        /// ("&lt;use&gt; &lt;per 100 m&gt;") and <c>charger</c>. They apply to every
        /// parking strip, so a preset that gives them needs one, in its lanes
        /// or from the "parking" supplement; a strip given in its lanes must be
        /// as deep as the layout needs.
        /// </summary>
        static KerbParking ReadKerb(Dictionary<string, object> table, RoadPresetData preset)
        {
            var kerb = default(KerbParking);
            string layout = Text(table, "parking", false);
            List<string> bays = List(table, "bays", false);
            string charger = Text(table, "charger", false);
            if (layout == null && bays.Count == 0 && charger == null)
            {
                return kerb;
            }

            bool strip = preset.Supplements.Contains("parking");
            foreach (PresetLane lane in preset.Lanes)
            {
                strip |= lane.Type == LaneType.Parking;
            }

            if (!strip)
            {
                throw new FormatException("kerb parking (parking, bays, charger) needs a parking strip in lanes or the \"parking\" supplement");
            }

            if (layout != null)
            {
                kerb.Layout = Word<ParkingLayout>(layout, "parking");
            }

            float depth = KerbParking.StripWidth(kerb.Layout);
            foreach (PresetLane lane in preset.Lanes)
            {
                if (lane.Type == LaneType.Parking && lane.Width < depth - 1e-3f)
                {
                    throw new FormatException(
                        $"a parking strip {lane.Width.ToString("0.##", CultureInfo.InvariantCulture)} m deep is too shallow for {Kebab(kerb.Layout.ToString())} bays " +
                        $"({depth.ToString("0.##", CultureInfo.InvariantCulture)} m)");
                }
            }

            if (bays.Count > KerbParking.Reserved.Length)
            {
                throw new FormatException($"\"bays\" lists at most {KerbParking.Reserved.Length} uses");
            }

            foreach (string bay in bays)
            {
                string[] parts = Split(bay);
                if (parts.Length != 2)
                {
                    throw new FormatException($"bays \"{bay}\" should read \"<use> <bays per 100 m>\"");
                }

                BayUse use = Word<BayUse>(parts[0], "bay use");
                if (use == BayUse.General)
                {
                    throw new FormatException("general bays are what the reserved ones leave; list only reserved uses");
                }

                if (kerb.PerHundred(use) > 0)
                {
                    throw new FormatException($"bays '{parts[0]}' is listed twice");
                }

                if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int perHundred)
                    || perHundred < 1 || perHundred > KerbParking.MaxPerHundred)
                {
                    throw new FormatException($"bays \"{bay}\" should give 1 to {KerbParking.MaxPerHundred} bays per 100 m");
                }

                kerb = kerb.With(use, perHundred);
            }

            if (charger != null)
            {
                if (kerb.EvCharging == 0)
                {
                    throw new FormatException("\"charger\" needs ev-charging bays");
                }

                kerb.Charger = Word<ChargerKind>(charger, "charger");
            }

            return kerb;
        }

        /// <summary>The words <c>overhead</c> takes.</summary>
        public static readonly string[] OverheadWords = { "trolleybus", "tram", "rail", "third-rail" };

        /// <summary>
        /// Reads "driving forward 3.5", "sidewalk both 4 calcada" or "driving
        /// forward 3.25 setts turns=left+straight": type, direction, width in
        /// metres, then an optional surface and optional turn markings.
        /// </summary>
        public static PresetLane ReadLane(string text)
        {
            string[] parts = Split(text);
            if (parts.Length < 3 || parts.Length > 5)
            {
                throw new FormatException($"lane \"{text}\" should read \"<type> <direction> <width> [surface] [turns=<turn>+<turn>...]\"");
            }

            LaneType type = Word<LaneType>(parts[0], "lane type");
            LaneDirection direction = Word<LaneDirection>(parts[1], "direction");
            float width = Width(parts[2], text);
            Surface? surface = null;
            TurnMask turns = TurnMask.None;
            bool turnsGiven = false;
            for (int i = 3; i < parts.Length; i++)
            {
                if (parts[i].StartsWith(TurnsPrefix, StringComparison.Ordinal))
                {
                    if (turnsGiven)
                    {
                        throw new FormatException($"lane \"{text}\" gives turns twice");
                    }

                    turnsGiven = true;
                    turns = ReadTurns(parts[i].Substring(TurnsPrefix.Length), text);
                }
                else if (surface != null || turnsGiven)
                {
                    throw new FormatException($"lane \"{text}\" should read \"<type> <direction> <width> [surface] [turns=<turn>+<turn>...]\"");
                }
                else
                {
                    surface = Word<Surface>(parts[i], "surface");
                }
            }

            if (turnsGiven)
            {
                if (!LaneStripChoices.HasTurns(type))
                {
                    throw new FormatException($"lane \"{text}\": only driving, bus and biking lanes take turn markings");
                }

                if (direction == LaneDirection.Both)
                {
                    throw new FormatException($"lane \"{text}\": turn markings need a lane that runs one way");
                }
            }

            return new PresetLane(type, direction, width, surface, turns);
        }

        const string TurnsPrefix = "turns=";

        /// <summary>Reads "left+straight": turn words joined by '+', each at most once.</summary>
        static TurnMask ReadTurns(string words, string text)
        {
            var turns = TurnMask.None;
            string[] parts = words.Split('+');
            if (parts.Length > LaneStripChoices.Turns.Length)
            {
                throw new FormatException($"lane \"{text}\" lists more turns than there are ({TurnWordList()})");
            }

            foreach (string word in parts)
            {
                TurnMask turn = TurnMask.None;
                foreach (TurnMask known in LaneStripChoices.Turns)
                {
                    if (string.Equals(TurnWord(known), word, StringComparison.Ordinal))
                    {
                        turn = known;
                    }
                }

                if (turn == TurnMask.None)
                {
                    throw new FormatException($"turn '{word}' in \"{text}\" is not one of {TurnWordList()}");
                }

                if ((turns & turn) != 0)
                {
                    throw new FormatException($"turn '{word}' in \"{text}\" is given twice");
                }

                turns |= turn;
            }

            return turns;
        }

        /// <summary>A single turn's word: "u-turn", "left", "slight-left", "straight", "slight-right", "right".</summary>
        public static string TurnWord(TurnMask turn) => Kebab(turn.ToString());

        static string TurnWordList()
        {
            var words = new List<string>();
            foreach (TurnMask turn in LaneStripChoices.Turns)
            {
                words.Add(TurnWord(turn));
            }

            return string.Join(", ", words);
        }

        /// <summary>"left+straight" for a lane's turn markings (in the lane editor's order, u-turn to right); empty for none.</summary>
        public static string TurnWords(TurnMask turns)
        {
            var words = new List<string>();
            foreach (TurnMask turn in LaneStripChoices.Turns)
            {
                if ((turns & turn) != 0)
                {
                    words.Add(TurnWord(turn));
                }
            }

            return string.Join("+", words);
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

        /// <summary>
        /// A preset file holding these presets, roads then railways, that
        /// <see cref="Parse"/> reads back to the same presets: what a tool or a
        /// player's exported road writes. Keys at their defaults are left out.
        /// </summary>
        public static string Write(IEnumerable<RoadPresetData> roads, IEnumerable<RailCrossSection> rails = null)
        {
            var sb = new StringBuilder();
            foreach (RoadPresetData road in roads ?? Array.Empty<RoadPresetData>())
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("[").Append(Quote(road.Id)).Append("]\n");
                sb.Append("name = ").Append(Quote(road.Name ?? road.Id)).Append('\n');
                sb.Append("class = ").Append(Quote(Kebab(road.Class.ToString()))).Append('\n');
                sb.Append("speed = ").Append(KmhText(road.SpeedLimit)).Append('\n');
                if (road.TrackGaugeMm != 0)
                {
                    sb.Append("gauge = ").Append(road.TrackGaugeMm.ToString(CultureInfo.InvariantCulture)).Append('\n');
                }

                var lanes = new List<string>();
                foreach (PresetLane lane in road.Lanes)
                {
                    lanes.Add(WriteLane(lane));
                }

                AppendList(sb, "lanes", lanes, true);
                AppendList(sb, "supplements", road.Supplements, false);
                AppendList(sb, "overhead", road.Overhead, false);
                AppendList(sb, "starter", road.Starter, false);
                if (road.BusStops != BusStoppingRule.ByClass)
                {
                    sb.Append("bus_stops = ").Append(road.BusStops == BusStoppingRule.Allowed ? "true" : "false").Append('\n');
                }

                KerbParking kerb = road.Kerb;
                if (kerb.Layout != ParkingLayout.Parallel)
                {
                    sb.Append("parking = ").Append(Quote(Kebab(kerb.Layout.ToString()))).Append('\n');
                }

                var bays = new List<string>();
                foreach (BayUse use in KerbParking.Reserved)
                {
                    if (kerb.PerHundred(use) > 0)
                    {
                        bays.Add($"{Kebab(use.ToString())} {kerb.PerHundred(use).ToString(CultureInfo.InvariantCulture)}");
                    }
                }

                AppendList(sb, "bays", bays, false);
                if (kerb.EvCharging > 0 && kerb.Charger != default(ChargerKind))
                {
                    sb.Append("charger = ").Append(Quote(Kebab(kerb.Charger.ToString()))).Append('\n');
                }
            }

            foreach (RailCrossSection rail in rails ?? Array.Empty<RailCrossSection>())
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("[").Append(Quote(rail.Id)).Append("]\n");
                sb.Append("network = \"rail\"\n");
                sb.Append("name = ").Append(Quote(rail.Name ?? rail.Id)).Append('\n');
                sb.Append("kind = ").Append(Quote(rail.Kind.IdPart())).Append('\n');
                sb.Append("electrification = ").Append(Quote(rail.Electrification.IdPart())).Append('\n');
                if (!rail.Power.IsNone)
                {
                    sb.Append("power = ").Append(Quote(rail.Power.ToString())).Append('\n');
                }

                sb.Append("speed = ").Append(KmhText(rail.SpeedLimit)).Append('\n');
                if (rail.Clearance > 0f)
                {
                    sb.Append("clearance = ").Append(Metres(rail.Clearance)).Append('\n');
                }

                var strips = new List<string>();
                foreach (RailStrip strip in rail.Strips)
                {
                    strips.Add(WriteStrip(strip));
                }

                AppendList(sb, "strips", strips, true);
            }

            return sb.ToString();
        }

        /// <summary>A lane as <see cref="ReadLane"/> reads it: "driving forward 3.25 setts turns=left+straight".</summary>
        public static string WriteLane(PresetLane lane)
        {
            string text = $"{Kebab(lane.Type.ToString())} {Kebab(lane.Direction.ToString())} {Metres(lane.Width)}";
            if (lane.Surface.HasValue)
            {
                text += " " + Kebab(lane.Surface.Value.ToString());
            }

            if (lane.Turns != TurnMask.None)
            {
                text += " " + TurnsPrefix + TurnWords(lane.Turns);
            }

            return text;
        }

        /// <summary>A strip as <see cref="ReadStrip"/> reads it: "cess 3" or "track both main 4 1668+1435".</summary>
        public static string WriteStrip(RailStrip strip)
        {
            if (!strip.IsTrack)
            {
                return $"{Kebab(strip.Type.ToString())} {Metres(strip.Width)}";
            }

            string gauge = strip.GaugeMm.ToString(CultureInfo.InvariantCulture);
            if (strip.SecondGaugeMm > 0)
            {
                gauge += "+" + strip.SecondGaugeMm.ToString(CultureInfo.InvariantCulture);
            }

            return $"track {Kebab(strip.Direction.ToString())} {Kebab(strip.Role.ToString())} {Metres(strip.Width)} {gauge}";
        }

        static void AppendList(StringBuilder sb, string key, List<string> items, bool always)
        {
            if (items.Count == 0 && !always)
            {
                return;
            }

            sb.Append(key).Append(" = [");
            if (items.Count > 0)
            {
                sb.Append('\n');
                foreach (string item in items)
                {
                    sb.Append("  ").Append(Quote(item)).Append(",\n");
                }
            }

            sb.Append("]\n");
        }

        /// <summary>A speed in metres per second as the km/h the file gives, to the thousandth.</summary>
        static string KmhText(float metresPerSecond) =>
            Math.Round(metresPerSecond * 3.6, 3).ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>Metres, written so they read back to the same float.</summary>
        static string Metres(float metres) => metres.ToString("R", CultureInfo.InvariantCulture);

        static string Quote(string text)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in text ?? string.Empty)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\r': sb.Append("\\r"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }

            return sb.Append('"').ToString();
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
