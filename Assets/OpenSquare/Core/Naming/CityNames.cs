using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Modding;
using OpenSquare.Core.People;
using OpenSquare.Core.Roads;

namespace OpenSquare.Core.Naming
{
    /// <summary>
    /// The parts one country's city names are built from (issue #626): data
    /// from a package's <c>city-names/*.toml</c> (docs/MAPS.md "City names").
    /// A name is one of the patterns with each <c>{part}</c> replaced by one
    /// entry of that part's list.
    /// </summary>
    public sealed class CityNameStyle
    {
        /// <summary>The ISO 3166 code the style is for, upper case; empty for the neutral one every other country gets.</summary>
        public string Country { get; private set; } = string.Empty;

        /// <summary>One pattern as literal texts and the part lists between them: Literals has one more than Slots.</summary>
        sealed class Pattern
        {
            public readonly List<string> Literals = new List<string>();
            public readonly List<string[]> Slots = new List<string[]>();
            public long Combinations = 1;
        }

        readonly List<Pattern> m_Patterns = new List<Pattern>();
        readonly HashSet<string> m_Taken = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The most names a style's patterns may give between them: what keeps a package's from overflowing.</summary>
        public const long MaxCombinations = 1_000_000_000;

        /// <summary>How many names the patterns give, taken ones included.</summary>
        public long Combinations { get; private set; }

        /// <summary>Reads one file's text; null, with the reason in <paramref name="errors"/>, when it is not sound.</summary>
        public static CityNameStyle Parse(string where, string text, List<string> errors)
        {
            CityNameStyle Fail(string why)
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

            string code = string.Empty;
            if (root.TryGetValue("country", out object country))
            {
                if (!(country is string countryText)) return Fail("'country' must be a text");
                code = countryText;
            }

            if (!(root.TryGetValue("patterns", out object p) && Strings(p) is string[] patterns && patterns.Length > 0))
            {
                return Fail("'patterns' must be a list of texts such as \"{head} {tail}\"");
            }

            Dictionary<string, string[]> parts = Parts(root, out string bad);
            if (bad != null) return Fail(bad);
            string[] taken = Array.Empty<string>();
            if (root.TryGetValue("taken", out object t))
            {
                if (!(Strings(t) is string[] list)) return Fail("'taken' must be a list of names");
                taken = list;
            }

            return Build(where, code, patterns, parts, taken, realPlaces: true, errors);
        }

        /// <summary>A file's <c>[parts]</c> table; null with <paramref name="bad"/> set when it is not sound.</summary>
        internal static Dictionary<string, string[]> Parts(Dictionary<string, object> root, out string bad)
        {
            bad = null;
            var parts = new Dictionary<string, string[]>(StringComparer.Ordinal);
            if (!root.TryGetValue("parts", out object table)) return parts;
            if (!(table is Dictionary<string, object> lists))
            {
                bad = "[parts] must be a table of lists";
                return null;
            }

            foreach (KeyValuePair<string, object> entry in lists)
            {
                if (!(Strings(entry.Value) is string[] values) || values.Length == 0)
                {
                    bad = $"part '{entry.Key}' must be a list of texts";
                    return null;
                }

                parts[entry.Key] = values;
            }

            return parts;
        }

        /// <summary>
        /// A style from its patterns and parts (what <see cref="Parse"/> reads; a
        /// street name style builds one per kind of street). With
        /// <paramref name="realPlaces"/> it never gives the name of a
        /// municipality the game ships figures for.
        /// </summary>
        internal static CityNameStyle Build(string where, string country, IEnumerable<string> patterns, Dictionary<string, string[]> parts,
            IEnumerable<string> taken, bool realPlaces, List<string> errors)
        {
            CityNameStyle Fail(string why)
            {
                errors?.Add($"{where}: {why}");
                return null;
            }

            var style = new CityNameStyle { Country = (country ?? string.Empty).Trim().ToUpperInvariant() };
            foreach (string pattern in patterns)
            {
                var built = new Pattern();
                int at = 0;
                while (true)
                {
                    int open = pattern.IndexOf('{', at);
                    if (open < 0)
                    {
                        built.Literals.Add(pattern.Substring(at));
                        break;
                    }

                    int close = pattern.IndexOf('}', open + 1);
                    if (close < 0) return Fail($"pattern '{pattern}' has an unclosed '{{'");
                    string name = pattern.Substring(open + 1, close - open - 1);
                    if (!parts.TryGetValue(name, out string[] values)) return Fail($"pattern '{pattern}' names the part '{name}', which [parts] does not have");
                    built.Literals.Add(pattern.Substring(at, open - at));
                    built.Slots.Add(values);
                    built.Combinations = Math.Min(MaxCombinations, built.Combinations * values.Length);
                    at = close + 1;
                }

                style.m_Patterns.Add(built);
                style.Combinations = Math.Min(MaxCombinations, style.Combinations + built.Combinations);
            }

            foreach (string name in taken ?? Array.Empty<string>()) style.m_Taken.Add(CensusCatalog.Normalise(name));

            // Never the name of a municipality the game ships figures for.
            if (realPlaces)
            {
                foreach (string name in CensusCatalog.MunicipalityNames) style.m_Taken.Add(CensusCatalog.Normalise(name));
            }

            return style;
        }

        internal static string[] Strings(object value)
        {
            if (!(value is List<object> list) || !list.All(v => v is string)) return null;
            return list.Cast<string>().ToArray();
        }

        /// <summary>The name at a place in the style's list (0 to <see cref="Combinations"/> less one), cleaned.</summary>
        public string At(long index)
        {
            index %= Combinations;
            foreach (Pattern p in m_Patterns)
            {
                if (index >= p.Combinations)
                {
                    index -= p.Combinations;
                    continue;
                }

                var text = new System.Text.StringBuilder(p.Literals[0]);
                for (int i = 0; i < p.Slots.Count; i++)
                {
                    string[] values = p.Slots[i];
                    text.Append(values[index % values.Length]).Append(p.Literals[i + 1]);
                    index /= values.Length;
                }

                return CityNameCatalog.Clean(text.ToString());
            }

            return string.Empty;
        }

        /// <summary>Whether a name is one the style must not give (a real municipality's).</summary>
        public bool IsTaken(string name) => m_Taken.Contains(CensusCatalog.Normalise(name));
    }

    /// <summary>
    /// City names (issue #626): the loaded packages' styles by country, the
    /// generator and the rules a name keeps to. A seed and a style give the
    /// same names on every machine; the names of one seed do not repeat until
    /// the style runs out.
    /// </summary>
    public sealed class CityNameCatalog
    {
        public const string Folder = "city-names/";

        /// <summary>Longest city name kept, in characters.</summary>
        public const int MaxChars = 40;

        readonly Dictionary<string, CityNameStyle> m_ByCountry = new Dictionary<string, CityNameStyle>(StringComparer.Ordinal);

        /// <summary>The running game's styles; empty until its packages are loaded.</summary>
        public static CityNameCatalog Current { get; set; } = new CityNameCatalog();

        /// <summary>The country of the ruleset in force, whose style invented places are named in.</summary>
        public static string RulesetCountry { get; set; } = string.Empty;

        public int Count => m_ByCountry.Count;

        /// <summary>A name as the game keeps it: as a street name is cleaned (<see cref="StreetNames.Clean"/>), at most <see cref="MaxChars"/> characters; empty for none.</summary>
        public static string Clean(string name)
        {
            string clean = StreetNames.Clean(name);
            if (clean.Length <= MaxChars) return clean;
            int end = char.IsHighSurrogate(clean[MaxChars - 1]) ? MaxChars - 1 : MaxChars;
            return clean.Substring(0, end).TrimEnd();
        }

        /// <summary>Adds a style, replacing the one of its country.</summary>
        public void Add(CityNameStyle style)
        {
            if (style != null) m_ByCountry[style.Country] = style;
        }

        /// <summary>Every <c>city-names/*.toml</c> of the packages in load order: a later package's style replaces its country's.</summary>
        public static CityNameCatalog Load(IEnumerable<ModPackage> loadOrder, List<string> errors)
        {
            var catalog = new CityNameCatalog();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in package.ListFiles())
                {
                    if (!path.StartsWith(Folder, StringComparison.Ordinal) || !path.EndsWith(".toml", StringComparison.Ordinal)) continue;
                    catalog.Add(CityNameStyle.Parse($"{package.Id}: {path}", package.ReadText(path), errors));
                }
            }

            return catalog;
        }

        /// <summary>A country's style, else the neutral one; null when neither is loaded.</summary>
        public CityNameStyle StyleFor(string country)
        {
            if (m_ByCountry.TryGetValue((country ?? string.Empty).ToUpperInvariant(), out CityNameStyle style)) return style;
            return m_ByCountry.TryGetValue(string.Empty, out style) ? style : null;
        }

        /// <summary>
        /// The <paramref name="index"/>-th name of a seed in a country's style
        /// (0 is the city's own; each next one is what the dice button or the
        /// next neighbour gets), never a taken one and never one of
        /// <paramref name="avoid"/>. Empty when no style is loaded.
        /// </summary>
        public string Generate(string country, uint seed, int index = 0, ICollection<string> avoid = null)
        {
            CityNameStyle style = StyleFor(country);
            if (style == null || style.Combinations <= 0) return string.Empty;
            long total = style.Combinations;
            ulong mixed = Mix(seed);
            long start = (long)(mixed % (ulong)total);
            long stride = StrideFor(total, Mix(mixed));
            long wanted = Math.Max(0, index) % total;
            string last = string.Empty;
            // Taken names are stepped over, so the index-th name stays distinct from those before it.
            for (long k = 0, found = 0; k < total; k++)
            {
                string name = style.At((start + k * stride) % total);
                if (name.Length == 0 || style.IsTaken(name) || avoid != null && avoid.Contains(name)) continue;
                last = name;
                if (found++ == wanted) return name;
            }

            return last;
        }

        /// <summary>
        /// The name a key (a street's id, issue #627) gets in a style: the key
        /// picks a place in the seed's order of the style's names, and the
        /// first name from there that is not taken and not in
        /// <paramref name="avoid"/> is it. The same seed, key and names in use
        /// give the same name on every machine. When every name is in use, the
        /// key's first one, repeated. Empty when there is no style.
        /// </summary>
        public static string Pick(CityNameStyle style, uint seed, ulong key, ICollection<string> avoid)
        {
            if (style == null || style.Combinations <= 0) return string.Empty;
            long total = style.Combinations;
            ulong mixed = Mix(seed);
            long stride = StrideFor(total, Mix(mixed));
            long start = (long)(Mix(mixed ^ Mix(key)) % (ulong)total);
            string first = string.Empty;
            for (long k = 0; k < total; k++)
            {
                string name = style.At((start + k * stride) % total);
                if (name.Length == 0 || style.IsTaken(name)) continue;
                if (first.Length == 0) first = name;
                if (avoid == null || !avoid.Contains(name)) return name;
            }

            return first;
        }

        /// <summary>A step with no common factor with <paramref name="total"/>, so every name is visited once.</summary>
        static long StrideFor(long total, ulong random)
        {
            if (total <= 2) return 1;
            long stride = 1 + (long)(random % (ulong)(total - 1));
            while (Gcd(stride, total) != 1) stride = stride % (total - 1) + 1;
            return stride;
        }

        static long Gcd(long a, long b)
        {
            while (b != 0) (a, b) = (b, a % b);
            return a;
        }

        /// <summary>SplitMix64, the same on every machine.</summary>
        static ulong Mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }
    }
}
