using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// The game's text in the player's language.
    ///
    /// The game is written in British English (en-GB), and that English text
    /// is the key (gettext style): code reads naturally, a missing translation
    /// falls back to English instead of an id, and translators see the real
    /// sentence. When the same English means two things, a context tells them
    /// apart (<see cref="TC(string, string)"/>).
    ///
    /// <code>
    /// Translations.T("New game")                                    // plain text
    /// Translations.T("Welcome to {0}", city)                        // with values
    /// Translations.TC("verb", "Load")                               // same English, other meaning
    /// Translations.N(count, "{0} household", "{0} households")      // counted text
    /// Translations.Mark("Residential zone")                         // English kept now, translated when shown
    /// </code>
    ///
    /// Translations are gettext PO files: <c>StreamingAssets/Languages/&lt;code&gt;.po</c>,
    /// a package's <c>languages/&lt;code&gt;.po</c>, then <c>&lt;persistent data&gt;/Languages</c>
    /// for community files, each later one winning. The full guide is
    /// docs/TRANSLATING.md. Main thread only.
    /// </summary>
    public static class Translations
    {
        /// <summary>The language the game is written in.</summary>
        public const string English = "en-GB";

        /// <summary>A made-up language that shows which text is translated (see <see cref="PseudoLocale"/>).</summary>
        public const string Pseudo = "qps-ploc";

        static Catalog s_Catalog = new Catalog(English, PluralRule.OneOther);
        static CultureInfo s_Culture = CultureInfo.InvariantCulture;

        /// <summary>Language code in use ("en-GB", "pt-PT"...).</summary>
        public static string Language { get; private set; } = English;

        /// <summary>Formats numbers the way the language writes them (decimal comma in pt-PT). Display only.</summary>
        public static CultureInfo Culture => s_Culture;

        /// <summary>Raised after the language changes, so open screens can re-translate.</summary>
        public static event Action Changed;

        /// <summary>Whether the made-up test language is on.</summary>
        public static bool IsPseudo => Language == Pseudo;

        // ---------- Looking up ----------

        /// <summary>The text in the current language, or <paramref name="english"/> when it has no translation.</summary>
        public static string T(string english) => Shown(s_Catalog.Get(null, english), english);

        /// <summary>Translates a format string, then fills it in (<c>{0}</c>, <c>{1:N0}</c>...).</summary>
        public static string T(string englishFormat, params object[] args) => Format(T(englishFormat), args);

        /// <summary>
        /// The text for one meaning of an English word or phrase: <c>TC("verb", "Load")</c>
        /// and <c>TC("electrical", "Load")</c> can be translated differently.
        /// </summary>
        public static string TC(string context, string english) => Shown(s_Catalog.Get(context, english), english);

        /// <summary><see cref="TC(string, string)"/> with values filled in.</summary>
        public static string TC(string context, string englishFormat, params object[] args) => Format(TC(context, englishFormat), args);

        /// <summary>
        /// Counted text: the right plural form for <paramref name="count"/> in
        /// the current language, filled in with the count as <c>{0}</c> and
        /// <paramref name="args"/> as <c>{1}</c> onwards.
        /// <c>N(3, "{0} household", "{0} households")</c> gives "3 households".
        /// </summary>
        public static string N(long count, string englishSingular, string englishPlural, params object[] args) =>
            NC(null, count, englishSingular, englishPlural, args);

        /// <summary><see cref="N"/> with a context.</summary>
        public static string NC(string context, long count, string englishSingular, string englishPlural, params object[] args)
        {
            string form = Shown(s_Catalog.GetPlural(context, englishSingular, englishPlural, count), count == 1 ? englishSingular : englishPlural);
            var all = new object[(args?.Length ?? 0) + 1];
            all[0] = count;
            if (args != null)
            {
                Array.Copy(args, 0, all, 1, args.Length);
            }

            return Format(form, all);
        }

        /// <summary>
        /// Marks English to be translated later, when it is shown, and returns
        /// it unchanged. Use it for text kept in tables or registries
        /// (<c>Name = Translations.Mark("Traffic")</c>) so the string tools
        /// find it; members marked <see cref="LocalisedAttribute"/> do not need it.
        /// </summary>
        public static string Mark(string english) => english;

        /// <summary>Marks English with a context; show it later with <see cref="TC(string, string)"/> and the same context.</summary>
        public static string Mark(string context, string english) => english;

        /// <summary>
        /// Fills in a format string with the language's number style. A
        /// broken translation (a placeholder too many) shows the English
        /// pattern's values rather than throwing.
        /// </summary>
        public static string Format(string format, params object[] args)
        {
            if (args == null || args.Length == 0 || format == null)
            {
                return format;
            }

            try
            {
                return string.Format(s_Culture, format, args);
            }
            catch (FormatException)
            {
                var sb = new StringBuilder(format);
                foreach (object a in args)
                {
                    sb.Append(' ').Append(Convert.ToString(a, s_Culture));
                }

                return sb.ToString();
            }
        }

        static string Shown(string found, string english)
        {
            if (!IsPseudo || found == null)
            {
                return found;
            }

            return PseudoLocale.Transform(english);
        }

        // ---------- Choosing the language ----------

        /// <summary>Puts a catalog in force. <see cref="English"/> needs none.</summary>
        public static void Use(Catalog catalog)
        {
            s_Catalog = catalog ?? new Catalog(English, PluralRule.OneOther);
            Language = s_Catalog.Language.Length == 0 ? English : s_Catalog.Language;
            s_Culture = Catalog.NumberCulture(Language);
            Changed?.Invoke();
        }

        /// <summary>Uses <paramref name="table"/> (English to translation) as <paramref name="language"/>.</summary>
        public static void Use(string language, IDictionary<string, string> table)
        {
            var catalog = new Catalog(string.IsNullOrEmpty(language) ? English : language);
            if (table != null)
            {
                catalog.Merge(table);
            }

            Use(catalog);
        }

        /// <summary>
        /// Builds <paramref name="language"/> from every source that has it,
        /// in order (later sources win entry by entry). For <c>pt-BR</c>, a
        /// <c>pt.po</c> is read first and <c>pt-BR.po</c> over it. Falls back
        /// to English when no source has the language. A file that cannot be
        /// read is skipped, and a broken entry is left out
        /// (<see cref="Catalog.Merge(PoFile, List{string})"/>); both are added
        /// to <paramref name="warnings"/>.
        /// </summary>
        public static Catalog Build(string language, IEnumerable<TranslationSource> sources, List<string> warnings = null)
        {
            string code = LanguageCode.Normalise(language);
            if (code.Length == 0 || code == English)
            {
                return new Catalog(English, PluralRule.OneOther);
            }

            if (code == Pseudo)
            {
                return new Catalog(Pseudo, PluralRule.OneOther);
            }

            var chain = new List<string>(LanguageCode.FallbackChain(code));
            chain.Reverse(); // least specific first, so the regional file wins
            var catalog = new Catalog(code);
            bool found = false;
            var list = new List<TranslationSource>(sources ?? Array.Empty<TranslationSource>());
            foreach (string candidate in chain)
            {
                foreach (TranslationSource source in list)
                {
                    string text;
                    try
                    {
                        text = source.Read(candidate);
                    }
                    catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
                    {
                        warnings?.Add($"{source.Name}: could not read {candidate}.po ({e.Message})");
                        continue;
                    }

                    if (text == null)
                    {
                        continue;
                    }

                    found = true;
                    var broken = new List<string>();
                    catalog.Merge(PoFile.Parse(TranslationSource.StripBom(text)), broken);
                    foreach (string problem in broken)
                    {
                        warnings?.Add($"{source.Name}: {candidate}.po: left out: {problem}");
                    }

                }
            }

            return found ? catalog : new Catalog(English, PluralRule.OneOther);
        }

        /// <summary>Loads and uses <paramref name="language"/> from <paramref name="sources"/>; see <see cref="Build"/>.</summary>
        public static void Load(string language, IEnumerable<TranslationSource> sources, List<string> warnings = null) =>
            Use(Build(language, sources, warnings));

        /// <summary>Loads <paramref name="language"/> from folders of PO files, later folders winning.</summary>
        public static void Load(string language, params string[] folders) => Load(language, FolderSources(folders));

        /// <summary>
        /// Language codes any source has a file for, plus English, sorted.
        /// The made-up test language is listed only when <paramref name="includePseudo"/> is set.
        /// </summary>
        public static List<string> Available(IEnumerable<TranslationSource> sources, bool includePseudo = false)
        {
            var codes = new SortedSet<string>(StringComparer.Ordinal) { English };
            foreach (TranslationSource source in sources ?? Array.Empty<TranslationSource>())
            {
                foreach (string code in source.Languages())
                {
                    if (code.Length > 0)
                    {
                        codes.Add(code);
                    }
                }
            }

            if (includePseudo)
            {
                codes.Add(Pseudo);
            }

            return new List<string>(codes);
        }

        public static List<string> Available(params string[] folders) => Available(FolderSources(folders));

        /// <summary>The language's own name, from a file's "Language-Name" header, or the code.</summary>
        public static string NativeName(string language, IEnumerable<TranslationSource> sources)
        {
            string code = LanguageCode.Normalise(language);
            if (code == English || code.Length == 0)
            {
                return "English (UK)";
            }

            if (code == Pseudo)
            {
                return "[Þšéûðö]";
            }

            string name = null;
            foreach (TranslationSource source in sources ?? Array.Empty<TranslationSource>())
            {
                string text = source.Read(code);
                if (text != null && PoFile.Parse(TranslationSource.StripBom(text)).Headers.TryGetValue("Language-Name", out string n) && n.Length > 0)
                {
                    name = n;
                }
            }

            return name ?? code;
        }

        public static string NativeName(string language, params string[] folders) => NativeName(language, FolderSources(folders));

        static IEnumerable<TranslationSource> FolderSources(string[] folders)
        {
            foreach (string folder in folders ?? Array.Empty<string>())
            {
                yield return TranslationSource.Folder(folder);
            }
        }

#if UNITY_5_3_OR_NEWER
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
#endif
        internal static void ResetStatics()
        {
            s_Catalog = new Catalog(English, PluralRule.OneOther);
            s_Culture = CultureInfo.InvariantCulture;
            Language = English;
            Changed = null;
        }
    }
}
