using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// Language codes as the game writes them: BCP 47 style, language in
    /// lower case and region in upper case (<c>en-GB</c>, <c>pt-PT</c>,
    /// <c>pt-BR</c>, <c>fr-FR</c>). A translation file is named after its code
    /// (<c>pt-PT.po</c>); a file for the bare language (<c>pt.po</c>) serves
    /// every region that has no file of its own.
    /// </summary>
    public static class LanguageCode
    {
        /// <summary>
        /// Tidies a code: <c>pt_pt</c>, <c>PT-pt</c> and <c>pt-PT</c> all become
        /// <c>pt-PT</c>; a script subtag keeps title case (<c>sr-Latn</c>).
        /// Empty stays empty.
        /// </summary>
        public static string Normalise(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return string.Empty;
            }

            string[] parts = code.Trim().Replace('_', '-').Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i];
                if (i == 0)
                {
                    parts[i] = p.ToLowerInvariant();
                }
                else if (p.Length == 4 && char.IsLetter(p[0]))
                {
                    parts[i] = char.ToUpperInvariant(p[0]) + p.Substring(1).ToLowerInvariant();
                }
                else if (p.Length == 2 || (p.Length == 3 && char.IsDigit(p[0])))
                {
                    parts[i] = p.ToUpperInvariant();
                }
                else
                {
                    parts[i] = p.ToLowerInvariant();
                }
            }

            string result = string.Join("-", parts);
            return string.Equals(result, Translations.Pseudo, StringComparison.OrdinalIgnoreCase) ? Translations.Pseudo : result;
        }

        /// <summary>The language part: <c>pt</c> for <c>pt-PT</c>.</summary>
        public static string Primary(string code)
        {
            string n = Normalise(code);
            int dash = n.IndexOf('-');
            return dash < 0 ? n : n.Substring(0, dash);
        }

        /// <summary>
        /// The codes to look for, most specific first: <c>sr-Latn-RS</c>,
        /// <c>sr-Latn</c>, <c>sr</c>.
        /// </summary>
        public static IEnumerable<string> FallbackChain(string code)
        {
            string n = Normalise(code);
            while (n.Length > 0)
            {
                yield return n;
                int dash = n.LastIndexOf('-');
                n = dash < 0 ? string.Empty : n.Substring(0, dash);
            }
        }

        /// <summary>Whether two codes name the same language and region, ignoring case and separators.</summary>
        public static bool Same(string a, string b) => string.Equals(Normalise(a), Normalise(b), StringComparison.Ordinal);
    }
}
