using System;
using System.Collections.Generic;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Roads.Lanes;

namespace OpenSquare.Core.Naming
{
    /// <summary>
    /// The parts one country's street names are built from (issue #627): data
    /// from a package's <c>street-names/*.toml</c> (docs/MAPS.md "Street
    /// names"). Each kind of street (<see cref="StreetNameCatalog.KindOf"/>)
    /// has its own patterns over shared parts, as a city name style has
    /// (<see cref="CityNameStyle"/>); a kind the file leaves out takes the
    /// <c>local</c> one's.
    /// </summary>
    public sealed class StreetNameStyle
    {
        /// <summary>The ISO 3166 code the style is for, upper case; empty for the neutral one every other country gets.</summary>
        public string Country { get; private set; } = string.Empty;

        readonly Dictionary<string, CityNameStyle> m_Kinds = new Dictionary<string, CityNameStyle>(StringComparer.Ordinal);

        /// <summary>The kinds the file names patterns for.</summary>
        public IEnumerable<string> Kinds => m_Kinds.Keys;

        /// <summary>A kind's patterns, else the local street's.</summary>
        public CityNameStyle For(string kind) =>
            m_Kinds.TryGetValue(kind ?? string.Empty, out CityNameStyle style) ? style : m_Kinds[StreetNameCatalog.Local];

        /// <summary>Reads one file's text; null, with the reason in <paramref name="errors"/>, when it is not sound.</summary>
        public static StreetNameStyle Parse(string where, string text, List<string> errors)
        {
            StreetNameStyle Fail(string why)
            {
                errors?.Add($"{where}: {why}");
                return null;
            }

            Dictionary<string, object> root;
            try
            {
                root = TomlLite.Parse(text);
            }
            catch (TomlLite.ParseException e)
            {
                return Fail(e.Message);
            }

            var style = new StreetNameStyle();
            if (root.TryGetValue("country", out object country))
            {
                if (!(country is string code)) return Fail("'country' must be a text");
                style.Country = code.Trim().ToUpperInvariant();
            }

            Dictionary<string, string[]> parts = CityNameStyle.Parts(root, out string bad);
            if (bad != null) return Fail(bad);
            string[] taken = Array.Empty<string>();
            if (root.TryGetValue("taken", out object t))
            {
                if (!(CityNameStyle.Strings(t) is string[] list)) return Fail("'taken' must be a list of names");
                taken = list;
            }

            if (!(root.TryGetValue("patterns", out object p) && p is Dictionary<string, object> kinds))
            {
                return Fail("[patterns] must be a table of lists by kind of street, such as local = [\"{head} Street\"]");
            }

            foreach (KeyValuePair<string, object> kind in kinds)
            {
                if (!(CityNameStyle.Strings(kind.Value) is string[] patterns) || patterns.Length == 0)
                {
                    return Fail($"patterns of '{kind.Key}' must be a list of texts");
                }

                CityNameStyle built = CityNameStyle.Build(where, style.Country, patterns, parts, taken, realPlaces: false, errors);
                if (built == null) return null;
                style.m_Kinds[kind.Key] = built;
            }

            if (!style.m_Kinds.ContainsKey(StreetNameCatalog.Local)) return Fail("[patterns] must have 'local', the patterns every other kind falls back on");
            return style;
        }
    }

    /// <summary>
    /// Street names (issue #627): the loaded packages' styles by country and
    /// the generator. A street's name follows from the world seed, its id and
    /// the names already in use, so every machine gives the same one; it is
    /// built in the style of the ruleset's country, with the word the kind of
    /// street takes (an avenue, a lane, a square round a roundabout).
    /// </summary>
    public sealed class StreetNameCatalog
    {
        public const string Folder = "street-names/";

        /// <summary>The kinds of street a style may give patterns for: <see cref="KindOf"/> picks one.</summary>
        public const string Local = "local", Collector = "collector", Arterial = "arterial", Rural = "rural", Motorway = "motorway",
            Trunk = "trunk", Footway = "footway", Square = "square";

        readonly Dictionary<string, StreetNameStyle> m_ByCountry = new Dictionary<string, StreetNameStyle>(StringComparer.Ordinal);

        /// <summary>The running game's styles; empty until its packages are loaded.</summary>
        public static StreetNameCatalog Current { get; set; } = new StreetNameCatalog();

        public int Count => m_ByCountry.Count;

        /// <summary>The kind of street a road of a class is (a ring round a roundabout is a square).</summary>
        public static string KindOf(RoadClass roadClass, bool ring)
        {
            if (ring) return Square;
            return roadClass switch
            {
                RoadClass.Collector => Collector,
                RoadClass.Arterial => Arterial,
                RoadClass.Rural => Rural,
                RoadClass.Motorway => Motorway,
                RoadClass.Trunk => Trunk,
                RoadClass.Footway => Footway,
                _ => Local,
            };
        }

        /// <summary>Adds a style, replacing the one of its country.</summary>
        public void Add(StreetNameStyle style)
        {
            if (style != null) m_ByCountry[style.Country] = style;
        }

        /// <summary>Every <c>street-names/*.toml</c> of the packages in load order: a later package's style replaces its country's.</summary>
        public static StreetNameCatalog Load(IEnumerable<ModPackage> loadOrder, List<string> errors)
        {
            var catalog = new StreetNameCatalog();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in package.ListFiles())
                {
                    if (!path.StartsWith(Folder, StringComparison.Ordinal) || !path.EndsWith(".toml", StringComparison.Ordinal)) continue;
                    catalog.Add(StreetNameStyle.Parse($"{package.Id}: {path}", package.ReadText(path), errors));
                }
            }

            return catalog;
        }

        /// <summary>A country's style, else the neutral one; null when neither is loaded.</summary>
        public StreetNameStyle StyleFor(string country)
        {
            if (m_ByCountry.TryGetValue((country ?? string.Empty).ToUpperInvariant(), out StreetNameStyle style)) return style;
            return m_ByCountry.TryGetValue(string.Empty, out style) ? style : null;
        }

        /// <summary>
        /// The name of a new street: from the world seed and the street's id,
        /// in the country's style for its kind, never one of
        /// <paramref name="inUse"/> while the style has others. Empty when no
        /// style is loaded.
        /// </summary>
        public string Generate(string country, string kind, uint seed, uint street, ICollection<string> inUse)
        {
            StreetNameStyle style = StyleFor(country);
            if (style == null) return string.Empty;
            // Each kind walks its own order, so an avenue and a lane of the same id are not built alike.
            uint kindSeed = seed ^ (uint)StableHash(kind ?? Local);
            return CityNameCatalog.Pick(style.For(kind), kindSeed, street, inUse);
        }

        /// <summary>FNV-1a of a text, the same on every machine (string.GetHashCode is not).</summary>
        static int StableHash(string text)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char c in text) h = (h ^ c) * 16777619;
                return (int)h;
            }
        }
    }
}
