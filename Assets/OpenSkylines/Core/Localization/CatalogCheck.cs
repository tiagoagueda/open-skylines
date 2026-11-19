using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// Checks a translation file against the English, so a broken community
    /// file is caught by the tests and the tools rather than by players:
    /// placeholders kept, the right number of plural forms, a sane plural
    /// rule, a language header that matches the file name.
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
                        foreach (int p in Placeholders(s))
                        {
                            if (!allowed.Contains(p))
                            {
                                problems.Add($"{where}: the translation uses {{{p}}}, which the English does not have");
                            }
                        }
                    }
                }
                else
                {
                    SortedSet<int> english = Placeholders(e.Id);
                    SortedSet<int> translated = Placeholders(e.Strings[0]);
                    if (!english.SetEquals(translated))
                    {
                        problems.Add($"{where}: placeholders {Show(translated)} in the translation, {Show(english)} in the English");
                    }
                }
            }

            return problems;
        }

        static string Show(SortedSet<int> set) => set.Count == 0 ? "none" : string.Join(" ", set.Select(i => "{" + i + "}"));
    }
}
