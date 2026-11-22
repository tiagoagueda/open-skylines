using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Networks.Parallel
{
    /// <summary>What a strand of a parallel layout builds. Part of the template file format: append, never renumber.</summary>
    public enum StrandKind : byte
    {
        /// <summary>A road, street, cycle track or footpath: any road preset.</summary>
        Road = 0,
        /// <summary>A railway: any rail preset (single track, double track, any gauge and power).</summary>
        Rail = 1,
        /// <summary>A power line, cable or pipe: any utility line type.</summary>
        Utility = 2,
        /// <summary>A row of props or trees at an exact spacing along the path.</summary>
        PropRow = 3,
    }

    /// <summary>
    /// One line of a parallel layout: what it builds, with which preset, and
    /// how far from the drawn path. Offsets are true metres from the drawn
    /// path to the strand's centre line, positive to the right looking along
    /// the path, negative to the left; on a bend each strand keeps its offset
    /// all the way round, so inner strands come out shorter.
    /// </summary>
    public sealed class ParallelStrand
    {
        public StrandKind Kind;

        /// <summary>
        /// Road preset id (<c>core.cycle-track</c>), rail preset id
        /// (<c>core.rail.heavy-single-none-iberian</c>) or the words of one
        /// (<c>heavy single none</c>, composed in the rules in force), utility line id
        /// (<c>power.mv_overhead</c>) or prop asset full id (<c>core.europe-starter/tree-plane</c>).
        /// </summary>
        public string Preset;

        /// <summary>Metres from the drawn path to this strand's centre line, right positive.</summary>
        public double Offset;

        /// <summary>Prop rows: metres between props, measured along the strand. Utilities: the longest span between poles or joints (0 for the default).</summary>
        public double Spacing;

        /// <summary>Prop rows: metres along the strand before the first prop.</summary>
        public double Phase;

        /// <summary>Prop rows: degrees the props turn from the direction of the row, clockwise.</summary>
        public double Turn;

        /// <summary>Builds the strand in the opposite direction to the drawn path (the far carriageway of a dual carriageway, a track's running direction).</summary>
        public bool Reversed;

        public ParallelStrand Clone() => (ParallelStrand)MemberwiseClone();

        public static ParallelStrand Road(string preset, double offset, bool reversed = false) =>
            new ParallelStrand { Kind = StrandKind.Road, Preset = preset, Offset = offset, Reversed = reversed };

        public static ParallelStrand Rail(string preset, double offset, bool reversed = false) =>
            new ParallelStrand { Kind = StrandKind.Rail, Preset = preset, Offset = offset, Reversed = reversed };

        public static ParallelStrand Utility(string lineType, double offset, double span = 0.0) =>
            new ParallelStrand { Kind = StrandKind.Utility, Preset = lineType, Offset = offset, Spacing = span };

        public static ParallelStrand Props(string asset, double offset, double spacing, double phase = 0.0, double turn = 0.0) =>
            new ParallelStrand { Kind = StrandKind.PropRow, Preset = asset, Offset = offset, Spacing = spacing, Phase = phase, Turn = turn };

        public override string ToString() => FormattableString.Invariant($"{KindWord(Kind)} {Preset} {Offset:0.###} m{(Reversed ? " reversed" : string.Empty)}");

        public static string KindWord(StrandKind kind) => kind switch
        {
            StrandKind.Rail => "rail",
            StrandKind.Utility => "utility",
            StrandKind.PropRow => "props",
            _ => "road",
        };

        public static bool TryParseKind(string word, out StrandKind kind)
        {
            switch ((word ?? string.Empty).ToLowerInvariant())
            {
                case "road": case "street": case "path": case "cycle": kind = StrandKind.Road; return true;
                case "rail": case "track": kind = StrandKind.Rail; return true;
                case "utility": case "line": case "pipe": case "cable": kind = StrandKind.Utility; return true;
                case "props": case "prop": case "trees": case "row": kind = StrandKind.PropRow; return true;
                default: kind = StrandKind.Road; return false;
            }
        }
    }

    /// <summary>
    /// A saved set of strands laid along one drawn path at set offsets: a
    /// street with a cycle track and a row of trees, two single tracks of
    /// different presets, a dual carriageway. The game ships some; players
    /// save their own, and packages can add more.
    /// </summary>
    public sealed class ParallelTemplate
    {
        /// <summary>Prefix of the templates the game ships.</summary>
        public const string BuiltInPrefix = "core.parallel.";

        /// <summary>Prefix of the templates players save.</summary>
        public const string UserPrefix = "user.";

        public string Id;
        public string Name;

        /// <summary>
        /// Whether the layout is mirrored for left-hand traffic: offsets change
        /// side, so the far carriageway and the kerbside cycle track keep their
        /// place relative to the traffic. On by default.
        /// </summary>
        public bool MirrorForLeftTraffic = true;

        public readonly List<ParallelStrand> Strands = new List<ParallelStrand>();

        public ParallelTemplate()
        {
        }

        public ParallelTemplate(string id, string name, IEnumerable<ParallelStrand> strands)
        {
            Id = id;
            Name = name;
            foreach (ParallelStrand s in strands) Strands.Add(s.Clone());
        }

        public bool IsBuiltIn => Id != null && Id.StartsWith(BuiltInPrefix, StringComparison.Ordinal);

        public ParallelTemplate Clone()
        {
            var copy = new ParallelTemplate(Id, Name, Strands) { MirrorForLeftTraffic = MirrorForLeftTraffic };
            return copy;
        }

        /// <summary>The strands as built: mirrored (offsets negated) when asked.</summary>
        public List<ParallelStrand> StrandsFor(bool leftTraffic)
        {
            var list = new List<ParallelStrand>(Strands.Count);
            foreach (ParallelStrand s in Strands)
            {
                ParallelStrand c = s.Clone();
                if (leftTraffic && MirrorForLeftTraffic) c.Offset = -c.Offset;
                list.Add(c);
            }

            return list;
        }

        /// <summary>The strands from left to right (most negative offset first), as indices into <see cref="Strands"/>.</summary>
        public List<int> LeftToRight()
        {
            var order = new List<int>();
            for (int i = 0; i < Strands.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                int c = Strands[a].Offset.CompareTo(Strands[b].Offset);
                return c != 0 ? c : a.CompareTo(b);
            });
            return order;
        }

        /// <summary>A safe id for a player's template from its name: <c>user.my-street</c>.</summary>
        public static string UserIdFor(string name)
        {
            var sb = new StringBuilder(UserPrefix);
            bool dash = false;
            foreach (char ch in (name ?? string.Empty).Trim().ToLowerInvariant())
            {
                if (ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9')
                {
                    sb.Append(ch);
                    dash = false;
                }
                else if (!dash && sb.Length > UserPrefix.Length)
                {
                    sb.Append('-');
                    dash = true;
                }
            }

            string id = sb.ToString().TrimEnd('-');
            return id.Length > UserPrefix.Length ? id : UserPrefix + "template";
        }

        // ------------------------------------------------------------ file format

        /// <summary>
        /// The template as JSON: <c>{"id":…,"name":…,"mirror":true,"strands":[{"kind":"road","preset":…,"offset":…}]}</c>.
        /// Numbers are written with invariant culture and up to millimetres.
        /// </summary>
        public string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\n  \"format\": 1,\n  \"id\": ").Append(Quote(Id)).Append(",\n  \"name\": ").Append(Quote(Name));
            sb.Append(",\n  \"mirror\": ").Append(MirrorForLeftTraffic ? "true" : "false").Append(",\n  \"strands\": [");
            for (int i = 0; i < Strands.Count; i++)
            {
                ParallelStrand s = Strands[i];
                sb.Append(i == 0 ? "\n" : ",\n").Append("    {\"kind\": ").Append(Quote(ParallelStrand.KindWord(s.Kind)));
                sb.Append(", \"preset\": ").Append(Quote(s.Preset)).Append(", \"offset\": ").Append(Num(s.Offset));
                if (s.Spacing != 0.0) sb.Append(", \"spacing\": ").Append(Num(s.Spacing));
                if (s.Phase != 0.0) sb.Append(", \"phase\": ").Append(Num(s.Phase));
                if (s.Turn != 0.0) sb.Append(", \"turn\": ").Append(Num(s.Turn));
                if (s.Reversed) sb.Append(", \"reversed\": true");
                sb.Append('}');
            }

            sb.Append(Strands.Count > 0 ? "\n  ]\n}\n" : "]\n}\n");
            return sb.ToString();
        }

        /// <summary>Reads a template written by <see cref="ToJson"/> (or by hand). Throws <see cref="FormatException"/> with the reason when it cannot.</summary>
        public static ParallelTemplate FromJson(string json)
        {
            object root;
            try
            {
                root = JsonLite.Parse(json);
            }
            catch (JsonLite.ParseException e)
            {
                throw new FormatException(e.Message);
            }

            if (!(root is Dictionary<string, object> o)) throw new FormatException("a template is a JSON object");
            var t = new ParallelTemplate
            {
                Id = JsonLite.Str(o, "id"),
                Name = JsonLite.Str(o, "name") ?? JsonLite.Str(o, "id"),
                MirrorForLeftTraffic = !(o.TryGetValue("mirror", out object m) && m is bool b && !b),
            };
            if (string.IsNullOrEmpty(t.Id)) throw new FormatException("the template has no id");
            List<object> strands = JsonLite.Arr(o, "strands") ?? throw new FormatException("the template has no strands");
            foreach (object item in strands)
            {
                if (!(item is Dictionary<string, object> so)) throw new FormatException("a strand is a JSON object");
                if (!ParallelStrand.TryParseKind(JsonLite.Str(so, "kind"), out StrandKind kind)) throw new FormatException($"unknown strand kind '{JsonLite.Str(so, "kind")}'");
                string preset = JsonLite.Str(so, "preset");
                if (string.IsNullOrEmpty(preset)) throw new FormatException("a strand has no preset");
                t.Strands.Add(new ParallelStrand
                {
                    Kind = kind,
                    Preset = preset,
                    Offset = JsonLite.Num(so, "offset") ?? 0.0,
                    Spacing = JsonLite.Num(so, "spacing") ?? 0.0,
                    Phase = JsonLite.Num(so, "phase") ?? 0.0,
                    Turn = JsonLite.Num(so, "turn") ?? 0.0,
                    Reversed = so.TryGetValue("reversed", out object r) && r is bool rb && rb,
                });
            }

            return t;
        }

        static string Num(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

        static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s ?? string.Empty)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }

            return sb.Append('"').ToString();
        }
    }

    /// <summary>
    /// The parallel templates on offer: the built-in ones, then packages', then
    /// the player's saved ones. Saving and loading files is the presentation's
    /// job; this keeps the list.
    /// </summary>
    public static class ParallelTemplates
    {
        public const string CycleTrackWithTrees = ParallelTemplate.BuiltInPrefix + "cycle-track-trees";
        public const string StreetCycleTrackTrees = ParallelTemplate.BuiltInPrefix + "street-cycle-track-trees";
        public const string TwoTracks = ParallelTemplate.BuiltInPrefix + "two-tracks";
        public const string DualCarriageway = ParallelTemplate.BuiltInPrefix + "dual-carriageway";
        public const string RoadWithPowerLine = ParallelTemplate.BuiltInPrefix + "road-power-line";
        public const string TreeAvenue = ParallelTemplate.BuiltInPrefix + "tree-avenue";

        /// <summary>The tree the built-in templates plant; packages without it make those strands report a missing asset.</summary>
        public const string DefaultTree = "core.europe-starter/tree-plane";

        static readonly Dictionary<string, ParallelTemplate> s_Templates = new Dictionary<string, ParallelTemplate>();
        static readonly List<string> s_Order = new List<string>();

        /// <summary>Raised when a template is added, replaced or removed.</summary>
        public static event Action Changed;

        static ParallelTemplates() => ResetToBuiltIn();

        public static IReadOnlyList<string> Ids => s_Order;

        /// <summary>A copy of the template, or null.</summary>
        public static ParallelTemplate Get(string id) => id != null && s_Templates.TryGetValue(id, out ParallelTemplate t) ? t.Clone() : null;

        /// <summary>Adds or replaces a template. Returns why it was refused, or null.</summary>
        public static string Register(ParallelTemplate template)
        {
            if (template == null || string.IsNullOrEmpty(template.Id)) return "a template needs an id";
            if (template.Strands.Count == 0) return "a template needs at least one strand";
            if (template.Strands.Count > ParallelLayout.MaxStrands) return $"a template has at most {ParallelLayout.MaxStrands} strands";
            if (!s_Templates.ContainsKey(template.Id)) s_Order.Add(template.Id);
            s_Templates[template.Id] = template.Clone();
            Changed?.Invoke();
            return null;
        }

        /// <summary>Forgets a template that is not built in. Returns whether it was there.</summary>
        public static bool Remove(string id)
        {
            if (id == null || id.StartsWith(ParallelTemplate.BuiltInPrefix, StringComparison.Ordinal) || !s_Templates.Remove(id)) return false;
            s_Order.Remove(id);
            Changed?.Invoke();
            return true;
        }

        public static void ResetToBuiltIn()
        {
            s_Templates.Clear();
            s_Order.Clear();
            foreach (ParallelTemplate t in BuiltIn())
            {
                s_Templates[t.Id] = t;
                s_Order.Add(t.Id);
            }

            Changed?.Invoke();
        }

        /// <summary>
        /// The built-in templates, for right-hand traffic. Offsets are worked out
        /// from the built-in presets' widths so neighbours touch or keep a verge:
        /// a 12 m local street has its edge at 6 m; the 3 m cycle track's centre
        /// at 9.5 m leaves a 2 m verge for the trees at 7 m.
        /// </summary>
        public static IEnumerable<ParallelTemplate> BuiltIn()
        {
            yield return new ParallelTemplate(CycleTrackWithTrees, Translations.Mark("Cycle track with a row of trees"), new[]
            {
                ParallelStrand.Road("core.cycle-track", 0.0),
                ParallelStrand.Props(DefaultTree, 3.0, 8.0, 4.0),
            });

            yield return new ParallelTemplate(StreetCycleTrackTrees, Translations.Mark("Street, trees and a cycle track"), new[]
            {
                ParallelStrand.Road("core.local-street", 0.0),
                ParallelStrand.Props(DefaultTree, 7.0, 8.0, 4.0),
                ParallelStrand.Road("core.cycle-track", 9.5),
            });

            // Two single heavy-rail tracks 4 m apart, the heavy-rail track spacing
            // of the default rules: one wired, one not, as when a line is
            // electrified in stages. Rail presets can be named by their words, so
            // the gauge and power system follow the rules in force.
            yield return new ParallelTemplate(TwoTracks, Translations.Mark("Two single tracks, different presets"), new[]
            {
                ParallelStrand.Rail("heavy single overhead", -2.0),
                ParallelStrand.Rail("heavy single none", 2.0),
            });

            // Two one-way streets (10.7 m each) either side of a 3 m planted median.
            yield return new ParallelTemplate(DualCarriageway, Translations.Mark("Dual carriageway with a planted median"), new[]
            {
                ParallelStrand.Road("core.one-way-street", -6.85, reversed: true),
                ParallelStrand.Props(DefaultTree, 0.0, 10.0, 5.0),
                ParallelStrand.Road("core.one-way-street", 6.85),
            });

            yield return new ParallelTemplate(RoadWithPowerLine, Translations.Mark("Rural road with a power line alongside"), new[]
            {
                ParallelStrand.Road("core.rural-road", 0.0),
                ParallelStrand.Utility("power.mv_overhead", 9.0, 60.0),
            });

            yield return new ParallelTemplate(TreeAvenue, Translations.Mark("Two rows of trees"), new[]
            {
                ParallelStrand.Props(DefaultTree, -4.0, 8.0, 4.0),
                ParallelStrand.Props(DefaultTree, 4.0, 8.0, 4.0),
            });
        }
    }
}
