using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Modding
{
    /// <summary>One text a package shows players, as written in its content (English).</summary>
    public sealed class PackageText
    {
        public string English;

        /// <summary>The file inside the package, and the line (1 when unknown).</summary>
        public string File;
        public int Line = 1;

        /// <summary>For translators: what it is ("name", "text"...).</summary>
        public string Note = string.Empty;

        public override string ToString() => $"{File}:{Line}: \"{English}\"";
    }

    /// <summary>What <see cref="PackageTranslations.CheckFiles"/> found, one line each.</summary>
    public sealed class PackageTranslationReport
    {
        /// <summary>Things that make the package unfit to publish (it is not in English).</summary>
        public readonly List<string> Errors = new List<string>();

        /// <summary>Broken files or entries; the game leaves them out and shows the English.</summary>
        public readonly List<string> Warnings = new List<string>();

        /// <summary>What it has: languages and how much of the package each translates.</summary>
        public readonly List<string> Infos = new List<string>();
    }

    /// <summary>
    /// A package's own translations (#821). The rule: every text a package
    /// shows is written in English in its content (names, descriptions,
    /// tutorial steps, scenario objectives, plugin text...); other languages
    /// are optional and go in <c>languages/&lt;code&gt;.po</c>, gettext files
    /// whose <c>msgid</c> is that English. <c>languages/en.po</c> may only
    /// correct the English wording of the package's own text. A text with no
    /// translation shows in English.
    ///
    /// This class reads those files with bounds (they are untrusted), finds
    /// the texts a package shows (for its template and the English check),
    /// and checks both: <see cref="ModVerification"/>, <c>ossign check</c>,
    /// the asset editor and <c>osi18n package-check</c> use it.
    /// docs/MODDING.md ("Translations") and docs/TRANSLATING.md.
    /// </summary>
    public static class PackageTranslations
    {
        /// <summary>The folder of a package's language files.</summary>
        public const string Folder = "languages/";

        /// <summary>Most language files the game reads from one package; the rest are ignored.</summary>
        public const int MaxFiles = 64;

        /// <summary>Largest language file the game reads, in bytes; a larger one is ignored.</summary>
        public const int MaxFileBytes = 2 * 1024 * 1024;

        /// <summary>The manifest key that may state the language of the package's texts; only English is accepted.</summary>
        public const string ManifestKey = "language";

        /// <summary>
        /// Keys whose string values players read, in a package's TOML and
        /// Lua files. Anything else (ids, icons, conditions) is not text.
        /// </summary>
        public static readonly IReadOnlyCollection<string> TextKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "name", "description", "title", "text", "message", "body", "label", "tooltip",
            "summary", "hint", "caption", "objective", "notice", "subtitle", "button",
        };

        // ---------- Reading ----------

        /// <summary>
        /// The package's language files as a translation source, read now
        /// (the package may be closed later): at most <see cref="MaxFiles"/>,
        /// each at most <see cref="MaxFileBytes"/>, named <c>&lt;code&gt;.po</c>
        /// directly in <c>languages/</c>. Null when it has none. What is
        /// skipped goes to <paramref name="warnings"/>.
        /// </summary>
        /// <param name="mayOverride">Whether the package is part of the game being played (<see cref="TranslationSource.MayOverride"/>).</param>
        public static TranslationSource Source(ModPackage package, bool mayOverride, List<string> warnings = null)
        {
            Dictionary<string, string> texts = ReadFiles(package, warnings);
            if (texts.Count == 0)
            {
                return null;
            }

            return TranslationSource.ForPackage(package.Id, () => texts.Keys, language => texts.TryGetValue(language, out string text) ? text : null, mayOverride);
        }

        /// <summary>The language files a package has, by normalised code, bounded as <see cref="Source"/> says.</summary>
        public static Dictionary<string, string> ReadFiles(ModPackage package, List<string> warnings = null)
        {
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in LanguageFiles(package))
            {
                string code = CodeOf(file);
                if (code.Length == 0)
                {
                    continue;
                }

                if (texts.Count >= MaxFiles)
                {
                    warnings?.Add($"{package.Id}: more than {MaxFiles} language files; the rest are ignored");
                    break;
                }

                byte[] bytes;
                try
                {
                    bytes = package.ReadBytes(file);
                }
                catch (ModException e)
                {
                    warnings?.Add($"{package.Id}: {file}: {e.Message}");
                    continue;
                }

                if (bytes.Length > MaxFileBytes)
                {
                    warnings?.Add($"{package.Id}: {file} is larger than {MaxFileBytes / (1024 * 1024)} MB and is ignored");
                    continue;
                }

                if (texts.ContainsKey(code))
                {
                    warnings?.Add($"{package.Id}: {file} is a second file for {code} and is ignored");
                    continue;
                }

                texts[code] = TranslationSource.StripBom(Encoding.UTF8.GetString(bytes));
            }

            return texts;
        }

        /// <summary>The <c>languages/*.po</c> files of a package, sorted (sub-folders are not read).</summary>
        public static List<string> LanguageFiles(ModPackage package)
        {
            try
            {
                return package.ListFiles()
                    .Where(f => f.StartsWith(Folder, StringComparison.Ordinal) && f.EndsWith(".po", StringComparison.Ordinal) && f.IndexOf('/', Folder.Length) < 0)
                    .ToList();
            }
            catch (ModException)
            {
                return new List<string>();
            }
        }

        /// <summary>The language code of <c>languages/pt-PT.po</c>: <c>pt-PT</c>.</summary>
        public static string CodeOf(string file) =>
            LanguageCode.Normalise(file.Substring(Folder.Length, file.Length - Folder.Length - 3));

        // ---------- The texts a package shows ----------

        /// <summary>
        /// The texts a package shows players, in file order: the manifest's
        /// name and description, then the <see cref="TextKeys"/> values of
        /// every TOML file (assets, achievements, tutorials, transport,
        /// presets...) and every Lua file (rulesets, scenarios, policies,
        /// plugins: string literals assigned to those keys). Files that cannot
        /// be read are skipped; the other checks report them.
        /// </summary>
        public static List<PackageText> Texts(ModPackage package)
        {
            var texts = new List<PackageText>();
            ModManifest m = package.Manifest;
            AddText(texts, m.Raw != null && m.Raw.ContainsKey("name") ? m.Name : null, ModManifest.FileName, LineOf(package, ModManifest.FileName, "name"), "name of the package");
            AddText(texts, m.Description, ModManifest.FileName, LineOf(package, ModManifest.FileName, "description"), "description of the package");

            List<string> files;
            try
            {
                files = package.ListFiles().ToList();
            }
            catch (ModException)
            {
                return texts;
            }

            foreach (string file in files)
            {
                if (file == ModManifest.FileName || file == ModSigning.FileName || file.StartsWith(Folder, StringComparison.Ordinal))
                {
                    continue;
                }

                bool toml = file.EndsWith(".toml", StringComparison.OrdinalIgnoreCase);
                bool lua = file.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
                if (!toml && !lua)
                {
                    continue;
                }

                string source;
                try
                {
                    source = package.ReadText(file);
                }
                catch (ModException)
                {
                    continue;
                }

                if (toml)
                {
                    TomlTexts(texts, file, source);
                }
                else
                {
                    LuaTexts(texts, file, source);
                }
            }

            return texts;
        }

        static void AddText(List<PackageText> texts, string english, string file, int line, string note)
        {
            if (!string.IsNullOrWhiteSpace(english))
            {
                texts.Add(new PackageText { English = english, File = file, Line = Math.Max(1, line), Note = note });
            }
        }

        static int LineOf(ModPackage package, string file, string key)
        {
            try
            {
                string[] lines = package.ReadText(file).Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].TrimStart().StartsWith(key, StringComparison.Ordinal) && lines[i].Substring(lines[i].IndexOf(key, StringComparison.Ordinal) + key.Length).TrimStart().StartsWith("=", StringComparison.Ordinal))
                    {
                        return i + 1;
                    }
                }
            }
            catch (ModException)
            {
            }

            return 1;
        }

        static void TomlTexts(List<PackageText> texts, string file, string source)
        {
            Dictionary<string, object> root;
            try
            {
                root = TomlLite.Parse(source);
            }
            catch (TomlLite.ParseException)
            {
                return;
            }

            string[] lines = source.Split('\n');
            var found = new List<PackageText>();
            Walk(root, string.Empty);
            texts.AddRange(found.OrderBy(t => t.Line));

            void Walk(Dictionary<string, object> table, string path)
            {
                foreach (KeyValuePair<string, object> kv in table)
                {
                    if (kv.Value is Dictionary<string, object> child)
                    {
                        Walk(child, path.Length == 0 ? kv.Key : path + "." + kv.Key);
                    }
                    else if (kv.Value is List<object> list && list.All(o => o is Dictionary<string, object>))
                    {
                        foreach (Dictionary<string, object> item in list.Cast<Dictionary<string, object>>())
                        {
                            Walk(item, path.Length == 0 ? kv.Key : path + "." + kv.Key);
                        }
                    }
                    else if (kv.Value is string s && TextKeys.Contains(kv.Key))
                    {
                        int line = FindLine(lines, kv.Key, s);
                        AddText(found, s, file, line, path.Length == 0 ? kv.Key : $"{kv.Key} of [{path}]");
                    }
                }
            }
        }

        static int FindLine(string[] lines, string key, string value)
        {
            string start = value.Length > 20 ? value.Substring(0, 20) : value;
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i].TrimStart();
                if (l.StartsWith(key, StringComparison.Ordinal) && l.IndexOf(start, StringComparison.Ordinal) >= 0)
                {
                    return i + 1;
                }
            }

            return 1;
        }

        /// <summary>
        /// String literals assigned to a <see cref="TextKeys"/> key in Lua
        /// (<c>name = "River town"</c>, <c>{ text = 'Reach 10 000 residents' }</c>),
        /// outside comments. Text built at run time is not found: write it
        /// whole, or translate each piece.
        /// </summary>
        public static List<PackageText> LuaTexts(string file, string source)
        {
            var texts = new List<PackageText>();
            LuaTexts(texts, file, source);
            return texts;
        }

        static void LuaTexts(List<PackageText> texts, string file, string lua)
        {
            int i = 0, line = 1;
            string lastName = null;
            int lastNameEnd = -1;
            while (i < lua.Length)
            {
                char c = lua[i];
                if (c == '\n')
                {
                    line++;
                    i++;
                    continue;
                }

                if (c == '-' && i + 1 < lua.Length && lua[i + 1] == '-')
                {
                    i += 2;
                    int level = LongBracket(lua, i);
                    int end = level >= 0 ? SkipLong(lua, i, level) : IndexOrEnd(lua, '\n', i);
                    line += Count(lua, '\n', i, end);
                    i = end;
                    lastName = null;
                    continue;
                }

                int startLine = line;
                string literal = null;
                if (c == '"' || c == '\'')
                {
                    var sb = new StringBuilder();
                    int j = i + 1;
                    while (j < lua.Length && lua[j] != c && lua[j] != '\n')
                    {
                        if (lua[j] == '\\' && j + 1 < lua.Length)
                        {
                            j++;
                            switch (lua[j])
                            {
                                case 'n': sb.Append('\n'); break;
                                case 't': sb.Append('\t'); break;
                                default: sb.Append(lua[j]); break;
                            }
                        }
                        else
                        {
                            sb.Append(lua[j]);
                        }

                        j++;
                    }

                    literal = sb.ToString();
                    i = Math.Min(lua.Length, j + 1);
                }
                else if (c == '[' && LongBracket(lua, i) >= 0)
                {
                    int level = LongBracket(lua, i);
                    int end = SkipLong(lua, i, level);
                    int open = i + level + 2;
                    int close = Math.Max(open, end - level - 2);
                    literal = lua.Substring(open, Math.Max(0, close - open));
                    if (literal.StartsWith("\n", StringComparison.Ordinal)) literal = literal.Substring(1);
                    line += Count(lua, '\n', i, end);
                    i = end;
                }

                if (literal != null)
                {
                    // name = "..." : an identifier, then only blanks and one '=' before the literal.
                    if (lastName != null && TextKeys.Contains(lastName) && IsAssignment(lua, lastNameEnd))
                    {
                        AddText(texts, literal, file, startLine, lastName);
                    }

                    lastName = null;
                    continue;
                }

                if (char.IsLetter(c) || c == '_')
                {
                    int j = i;
                    while (j < lua.Length && (char.IsLetterOrDigit(lua[j]) || lua[j] == '_')) j++;
                    lastName = lua.Substring(i, j - i);
                    lastNameEnd = j;
                    i = j;
                    continue;
                }

                if (!char.IsWhiteSpace(c) && c != '=')
                {
                    lastName = null;
                }

                i++;
            }
        }

        // Whether only blanks and a single '=' lie between the identifier's end and the literal's opening quote.
        static bool IsAssignment(string lua, int nameEnd)
        {
            int j = nameEnd;
            while (j < lua.Length && (lua[j] == ' ' || lua[j] == '\t')) j++;
            if (j >= lua.Length || lua[j] != '=' || (j + 1 < lua.Length && lua[j + 1] == '='))
            {
                return false;
            }

            j++;
            while (j < lua.Length && char.IsWhiteSpace(lua[j])) j++;
            return j < lua.Length && (lua[j] == '"' || lua[j] == '\'' || lua[j] == '[');
        }

        static int IndexOrEnd(string s, char c, int from)
        {
            int at = s.IndexOf(c, from);
            return at < 0 ? s.Length : at;
        }

        static int Count(string s, char c, int from, int to)
        {
            int n = 0;
            for (int k = from; k < to && k < s.Length; k++)
            {
                if (s[k] == c) n++;
            }

            return n;
        }

        static int LongBracket(string s, int at)
        {
            if (at >= s.Length || s[at] != '[') return -1;
            int j = at + 1;
            while (j < s.Length && s[j] == '=') j++;
            return j < s.Length && s[j] == '[' ? j - at - 1 : -1;
        }

        static int SkipLong(string s, int at, int level)
        {
            string close = "]" + new string('=', level) + "]";
            int end = s.IndexOf(close, at + level + 2, StringComparison.Ordinal);
            return end < 0 ? s.Length : end + close.Length;
        }

        /// <summary>
        /// The package's translation template (<c>.pot</c>): every text it
        /// shows once, with where it comes from. Write it as
        /// <c>languages/&lt;id&gt;.pot</c> (the game reads only <c>.po</c>).
        /// </summary>
        public static PoFile Template(ModPackage package)
        {
            var file = new PoFile();
            file.HeaderComments.Add($"{package.Id} {package.Version}: every text of the package, in English.");
            file.HeaderComments.Add("Generated by osi18n package-template; do not edit by hand. See docs/TRANSLATING.md.");
            file.Headers["Project-Id-Version"] = $"{package.Id} {package.Version}";
            file.Headers["Language"] = string.Empty;
            file.Headers["MIME-Version"] = "1.0";
            file.Headers["Content-Type"] = "text/plain; charset=UTF-8";
            file.Headers["Content-Transfer-Encoding"] = "8bit";
            file.Headers["Plural-Forms"] = "nplurals=2; plural=(n != 1);";

            var byId = new Dictionary<string, PoEntry>(StringComparer.Ordinal);
            var order = new List<PoEntry>();
            foreach (PackageText t in Texts(package))
            {
                if (!byId.TryGetValue(t.English, out PoEntry e))
                {
                    e = new PoEntry { Id = t.English };
                    e.Strings.Add(string.Empty);
                    byId[t.English] = e;
                    order.Add(e);
                }

                string reference = $"{t.File}:{t.Line}";
                if (!e.References.Contains(reference)) e.References.Add(reference);
                if (t.Note.Length > 0 && !e.ExtractedComments.Contains(t.Note)) e.ExtractedComments.Add(t.Note);
            }

            foreach (PoEntry e in order)
            {
                if (CatalogCheck.Placeholders(e.Id).Count > 0) e.Flags.Add("csharp-format");
                file.Add(e);
            }

            return file;
        }

        // ---------- Checks ----------

        /// <summary>
        /// Whether a text can be English: false when it has letters but none
        /// of them Latin ("東京タワー", "Москва"). A text with no letters at all
        /// ("1984", "★") passes. This is the one check that can be trusted
        /// alone; a French text written in Latin letters is not caught, which
        /// is why the docs and the manifest's <see cref="ManifestKey"/> state the rule.
        /// </summary>
        public static bool CanBeEnglish(string text)
        {
            bool letters = false;
            foreach (char c in text ?? string.Empty)
            {
                if (!char.IsLetter(c)) continue;
                if (IsLatin(c)) return true;
                letters = true;
            }

            return !letters;
        }

        static bool IsLatin(char c) =>
            (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')
            || (c >= 'À' && c <= 'ɏ' && c != '×' && c != '÷')
            || (c >= 'Ḁ' && c <= 'ỿ');

        /// <summary>
        /// Why the package is not in English, one line each; empty when it may
        /// be. The manifest may state <c>language = "en"</c> (any English
        /// code); another language is refused. Every text with letters must
        /// have Latin ones (<see cref="CanBeEnglish"/>).
        /// </summary>
        public static List<string> NotEnglish(ModPackage package)
        {
            var problems = new List<string>();
            ModManifest m = package.Manifest;
            if (m.Raw != null && m.Raw.TryGetValue(ManifestKey, out object declared))
            {
                if (!(declared is string code) || LanguageCode.Primary(code) != "en")
                {
                    problems.Add($"{package.Id}: {ModManifest.FileName} says language = \"{declared}\"; a package's texts must be written in English (language = \"en\"), and other languages go in {Folder}<code>.po");
                }
            }

            foreach (PackageText t in Texts(package))
            {
                if (!CanBeEnglish(t.English))
                {
                    problems.Add($"{package.Id}: {t.File}:{t.Line}: \"{Clip(t.English)}\" is not English: write the English in the content and this text in {Folder}<code>.po");
                }
            }

            return problems.Distinct().Take(ModVerification.MaxLines).ToList();
        }

        /// <summary>
        /// Checks the package's language files and that the package is in
        /// English: file names, size, parsing, placeholders, plural forms,
        /// markup and length (<see cref="CatalogCheck"/>), and that
        /// <c>en.po</c> corrects only the package's own text.
        /// </summary>
        public static PackageTranslationReport CheckFiles(ModPackage package)
        {
            var report = new PackageTranslationReport();
            report.Errors.AddRange(NotEnglish(package));

            var own = new HashSet<string>(Texts(package).Select(t => t.English), StringComparer.Ordinal);
            List<string> files = LanguageFiles(package);
            if (files.Count == 0)
            {
                report.Infos.Add($"languages: English only ({own.Count} texts)");
                return report;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in files.Take(MaxFiles + 1))
            {
                if (seen.Count >= MaxFiles)
                {
                    report.Warnings.Add($"{Folder}: more than {MaxFiles} language files; the game ignores the rest");
                    break;
                }

                string raw = file.Substring(Folder.Length, file.Length - Folder.Length - 3);
                string code = CodeOf(file);
                if (code.Length == 0)
                {
                    report.Warnings.Add($"{file}: not named after a language code (such as pt-PT.po)");
                    continue;
                }

                if (code != raw)
                {
                    report.Warnings.Add($"{file}: name it {Folder}{code}.po");
                }

                if (!seen.Add(code))
                {
                    report.Warnings.Add($"{file}: a second file for {code}; the game reads only one");
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = package.ReadBytes(file);
                }
                catch (ModException e)
                {
                    report.Warnings.Add($"{file}: {e.Message}");
                    continue;
                }

                if (bytes.Length > MaxFileBytes)
                {
                    report.Warnings.Add($"{file}: larger than {MaxFileBytes / (1024 * 1024)} MB; the game ignores it");
                    continue;
                }

                PoFile po = PoFile.Parse(TranslationSource.StripBom(Encoding.UTF8.GetString(bytes)));
                if (po.Messages.Count > CatalogCheck.MaxPackageEntries)
                {
                    report.Warnings.Add($"{file}: more than {CatalogCheck.MaxPackageEntries} entries; the game leaves the rest out");
                }

                report.Warnings.AddRange(CatalogCheck.Problems(po, code).Select(p => $"{file}: {p}"));
                foreach (PoEntry e in po.Messages)
                {
                    report.Warnings.AddRange(CatalogCheck.UntrustedProblems(e).Select(p => $"{file}: {p}"));
                }

                List<PoEntry> translated = po.Messages.Where(e => !e.IsFuzzy && e.Strings.Any(s => s.Length > 0)).ToList();
                bool english = LanguageCode.Primary(code) == "en";
                List<PoEntry> foreign = translated.Where(e => !own.Contains(e.Id)).ToList();
                if (english)
                {
                    foreach (PoEntry e in foreign)
                    {
                        report.Warnings.Add($"{file}: \"{Clip(e.Id)}\" is not a text of this package; {code}.po may only correct the package's own English");
                    }
                }
                else if (foreign.Count > 0)
                {
                    report.Infos.Add($"{file}: {foreign.Count} entries translate text that is not this package's (the game's or another package's); they apply only where no other translation exists, or with #, override");
                }

                int done = own.Count(t => translated.Any(e => e.Id == t));
                report.Infos.Add($"{file}: {done} of {own.Count} texts translated");
            }

            return report;
        }

        static string Clip(string s) => s.Length <= 60 ? s : s.Substring(0, 57) + "...";
    }
}
