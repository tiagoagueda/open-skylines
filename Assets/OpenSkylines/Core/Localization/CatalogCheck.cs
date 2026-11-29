using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// Checks a translation file against the English: placeholders kept,
    /// braces a format string can be read with, the right number of plural
    /// forms, a sane plural rule, a language header that matches the file
    /// name. The tools report what they find as warnings, and the game leaves
    /// a broken entry out (<see cref="EntryProblems"/>, <see cref="Catalog.Merge(PoFile, List{string})"/>):
    /// a translation never blocks a build and never garbles a release.
    /// </summary>
    public static class CatalogCheck
    {
        static readonly Regex s_Placeholder = new Regex(@"(?<!\{)\{(\d+)(?:[,:][^}]*)?\}(?!\})", RegexOptions.CultureInvariant);

        /// <summary>The placeholder numbers a text uses ("{0} of {1:N0}" gives 0 and 1).</summary>
        public static SortedSet<int> Placeholders(string text)
        {
            var set = new SortedSet<int>();
            foreach (Match m in s_Placeholder.Matches(text ?? string.Empty))
            {
                set.Add(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
            }

            return set;
        }

        /// <summary>
        /// Problems in <paramref name="file"/>, one line each, empty when it is
        /// fine. <paramref name="fileLanguage"/> is the code from the file name.
        /// </summary>
        public static List<string> Problems(PoFile file, string fileLanguage = null)
        {
            var problems = new List<string>();
            if (fileLanguage != null && file.Language.Length > 0 && !LanguageCode.Same(fileLanguage, file.Language))
            {
                problems.Add($"the header says Language: {file.Language}, but the file is named {fileLanguage}");
            }

            PluralRule rule = file.PluralRule;
            if (file.Headers.TryGetValue("Plural-Forms", out string forms))
            {
                try
                {
                    PluralRule.Parse(forms);
                }
                catch (FormatException e)
                {
                    problems.Add($"Plural-Forms cannot be read: {e.Message}");
                }
            }

            foreach (PoEntry e in file.Messages)
            {
                if (e.IsFuzzy || !e.Strings.Any(s => s.Length > 0))
                {
                    continue;
                }

                problems.AddRange(EntryProblems(e, rule));
            }

            return problems;
        }

        /// <summary>What is wrong with one translated entry under <paramref name="rule"/>, one line each; empty when the game can use it.</summary>
        public static List<string> EntryProblems(PoEntry e, PluralRule rule)
        {
            var problems = new List<string>();
            string where = e.Context == null ? $"\"{e.Id}\"" : $"\"{e.Id}\" ({e.Context})";
            if (e.IsPlural)
            {
                if (e.Strings.Count != rule.Count)
                {
                    problems.Add($"{where}: {e.Strings.Count} plural forms, the language's rule has {rule.Count}");
                }

                // A form may drop {0} (e.g. "one household" for 1), but must not invent placeholders.
                SortedSet<int> allowed = Placeholders(e.Id);
                allowed.UnionWith(Placeholders(e.IdPlural));
                foreach (string s in e.Strings)
                {
                    bool invented = false;
                    foreach (int p in Placeholders(s))
                    {
                        if (!allowed.Contains(p))
                        {
                            invented = true;
                            problems.Add($"{where}: the translation uses {{{p}}}, which the English does not have");
                        }
                    }

                    if (!invented && allowed.Count > 0 && !IsFormat(s, allowed.Max))
                    {
                        problems.Add($"{where}: a brace of the translation is unmatched or misplaced");
                    }
                }
            }
            else
            {
                string translation = e.Strings.Count > 0 ? e.Strings[0] : string.Empty;
                SortedSet<int> english = Placeholders(e.Id);
                SortedSet<int> translated = Placeholders(translation);
                if (!english.SetEquals(translated))
                {
                    problems.Add($"{where}: placeholders {Show(translated)} in the translation, {Show(english)} in the English");
                }
                else if (english.Count > 0 && !IsFormat(translation, english.Max))
                {
                    problems.Add($"{where}: a brace of the translation is unmatched or misplaced");
                }
            }

            return problems;
        }

        // Whether the game can format it with values 0 to highest (no values given: only the braces count).
        static bool IsFormat(string text, int highest)
        {
            if (highest > 99)
            {
                return true;   // the English itself is not a format string anyone fills in
            }

            try
            {
                string.Format(System.Globalization.CultureInfo.InvariantCulture, text, new object[highest + 1]);
                return true;
            }
            catch (System.FormatException)
            {
                return false;
            }
        }

        static string Show(SortedSet<int> set) => set.Count == 0 ? "none" : string.Join(" ", set.Select(i => "{" + i + "}"));
    }
}
