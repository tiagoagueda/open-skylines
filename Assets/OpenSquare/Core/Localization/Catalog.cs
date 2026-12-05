using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenSquare.Core.Localization
{
    /// <summary>
    /// The text of one language, merged from every file that provides it
    /// (the game's own, then packages, then the player's community files;
    /// later ones win entry by entry). Lookups never fail: what is missing
    /// comes back in English.
    /// </summary>
    public sealed class Catalog
    {
        /// <summary>gettext's separator between a context and the English text in a key.</summary>
        public const char ContextSeparator = '\u0004';

        readonly Dictionary<string, string> m_Singular = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, string[]> m_Plural = new Dictionary<string, string[]>(StringComparer.Ordinal);

        public Catalog(string language, PluralRule rule = null)
        {
            Language = LanguageCode.Normalise(language);
            Rule = rule ?? PluralRule.ForLanguage(Language);
        }

        /// <summary>The language code, normalised.</summary>
        public string Language { get; }

        /// <summary>The plural rule of the translated forms.</summary>
        public PluralRule Rule { get; private set; }

        /// <summary>The language's own name from a file header ("Português"), or null.</summary>
        public string NativeName { get; private set; }

        /// <summary>Number of usable translations.</summary>
        public int Count => m_Singular.Count + m_Plural.Count;

        public static string KeyOf(string context, string english) =>
            string.IsNullOrEmpty(context) ? english : context + ContextSeparator + english;

        /// <summary>
        /// Adds a file's translations over the ones already here. Its plural
        /// rule wins when it states one. A broken entry (placeholders, braces,
        /// plural forms: <see cref="CatalogCheck.EntryProblems"/>) is left
        /// out, so its text shows as it did without this file (in English, or
        /// an earlier file's translation); each problem goes to <paramref name="warnings"/>.
        /// </summary>
        public void Merge(PoFile file, List<string> warnings = null) => Merge(file, warnings, null);

        /// <summary>
        /// <see cref="Merge(PoFile, List{string})"/> keeping only the entries
        /// <paramref name="accept"/> allows (null allows all). Returns the keys
        /// it set. Without <paramref name="useHeaders"/> the file's plural
        /// rule and language name are ignored (a package's file must not
        /// change them for the game's text).
        /// </summary>
        public List<string> Merge(PoFile file, List<string> warnings, Func<PoEntry, bool> accept, bool useHeaders = true)
        {
            if (useHeaders && file.Headers.TryGetValue("Plural-Forms", out string forms))
            {
                Rule = PluralRule.TryParse(forms, Rule);
            }

            if (useHeaders && file.Headers.TryGetValue("Language-Name", out string name) && name.Length > 0)
            {
                NativeName = name;
            }

            var broken = new HashSet<string>(StringComparer.Ordinal);
            foreach (PoEntry entry in file.Messages)
            {
                // The entries the file offers (fuzzy and untranslated ones are not in them anyway).
                if (entry.IsFuzzy || !(entry.IsPlural ? entry.IsTranslated : entry.Strings.Count > 0 && entry.Strings[0].Length > 0))
                {
                    continue;
                }

                List<string> problems = CatalogCheck.EntryProblems(entry, Rule);
                if (problems.Count > 0)
                {
                    broken.Add(entry.Key);
                    warnings?.AddRange(problems);
                }
                else if (accept != null && !accept(entry))
                {
                    broken.Add(entry.Key);
                }
            }

            var set = new List<string>();
            foreach (KeyValuePair<string, string> e in file.Entries)
            {
                if (!broken.Contains(e.Key))
                {
                    m_Singular[e.Key] = e.Value;
                    set.Add(e.Key);
                }
            }

            foreach (KeyValuePair<string, string[]> e in file.Plurals)
            {
                if (!broken.Contains(e.Key))
                {
                    m_Plural[e.Key] = e.Value;
                    set.Add(e.Key);
                }
            }

            return set;
        }

        // ---------- A package's own text (#821) ----------

        readonly Dictionary<string, Catalog> m_Packages = new Dictionary<string, Catalog>(StringComparer.Ordinal);

        /// <summary>
        /// The translations a package's own <c>languages/</c> files give, in
        /// this language; null when it has none. Its text is looked up here
        /// first (<see cref="Translations.TP(string, string)"/>), so another
        /// package cannot change its wording.
        /// </summary>
        public Catalog Package(string packageId) =>
            packageId != null && m_Packages.TryGetValue(packageId, out Catalog c) ? c : null;

        /// <summary>The package's own catalog, made when it has none yet.</summary>
        public Catalog PackageOrNew(string packageId)
        {
            if (!m_Packages.TryGetValue(packageId, out Catalog c))
            {
                c = new Catalog(Language, Rule);
                m_Packages[packageId] = c;
            }

            return c;
        }

        /// <summary>The translation of <paramref name="english"/> in <paramref name="context"/>, if there is one.</summary>
        public bool TryGet(string context, string english, out string translation)
        {
            translation = null;
            return !string.IsNullOrEmpty(english) && m_Singular.TryGetValue(KeyOf(context, english), out translation);
        }

        /// <summary>Adds plain English to translation pairs (tests, generated tables).</summary>
        public void Merge(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            foreach (KeyValuePair<string, string> e in pairs)
            {
                if (!string.IsNullOrEmpty(e.Key) && !string.IsNullOrEmpty(e.Value))
                {
                    m_Singular[e.Key] = e.Value;
                }
            }
        }

        /// <summary>The translation of <paramref name="english"/> in <paramref name="context"/>, or the English.</summary>
        public string Get(string context, string english)
        {
            if (string.IsNullOrEmpty(english))
            {
                return english;
            }

            return m_Singular.TryGetValue(KeyOf(context, english), out string t) ? t : english;
        }

        /// <summary>
        /// The form of a counted text for <paramref name="count"/>: a
        /// translation's form by its plural rule, or English singular for 1
        /// and plural otherwise.
        /// </summary>
        public string GetPlural(string context, string singular, string plural, long count)
        {
            string key = KeyOf(context, singular);
            if (m_Plural.TryGetValue(key, out string[] forms) && forms.Length > 0)
            {
                int form = Rule.FormFor(count);
                return forms[Math.Min(form, forms.Length - 1)];
            }

            // A language with a single form may translate a plural message as a plain one.
            if (m_Singular.TryGetValue(key, out string only))
            {
                return only;
            }

            return Math.Abs(count) == 1 ? singular : plural;
        }

        /// <summary>Whether a translation exists for the key (tests and tools).</summary>
        public bool Has(string context, string english) =>
            m_Singular.ContainsKey(KeyOf(context, english)) || m_Plural.ContainsKey(KeyOf(context, english));

        /// <summary>Culture for numbers in this language (decimal comma, grouping); invariant when unknown.</summary>
        public static CultureInfo NumberCulture(string language)
        {
            string code = LanguageCode.Normalise(language);
            if (code.Length == 0 || code == Translations.English || code == Translations.Pseudo)
            {
                return CultureInfo.InvariantCulture;
            }

            foreach (string candidate in LanguageCode.FallbackChain(code))
            {
                try
                {
                    CultureInfo culture = CultureInfo.GetCultureInfo(candidate);
                    if (!string.IsNullOrEmpty(culture.Name))
                    {
                        return culture;
                    }
                }
                catch (CultureNotFoundException)
                {
                    // try the next, less specific code
                }
                catch (ArgumentException)
                {
                }
            }

            return CultureInfo.InvariantCulture;
        }
    }
}
