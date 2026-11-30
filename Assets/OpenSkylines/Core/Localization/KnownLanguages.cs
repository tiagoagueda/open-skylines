using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Localization
{
    /// <summary>One language of the settings' dropdown.</summary>
    public readonly struct LanguageChoice
    {
        public readonly string Code, Name;

        /// <summary>The game has a translation for it, so it can be chosen.</summary>
        public readonly bool Available;

        public LanguageChoice(string code, string name, bool available)
        {
            Code = code;
            Name = name;
            Available = available;
        }
    }

    /// <summary>
    /// The widely spoken languages the settings list even with no translation
    /// installed, greyed (issue #832), so a player sees what could be
    /// translated. Each is named in its own language where it is written in the
    /// Latin, Greek or Cyrillic alphabet, and in English otherwise: the
    /// interface's font may not draw the other scripts (#775).
    /// </summary>
    public static class KnownLanguages
    {
        static readonly (string Code, string Name)[] s_All =
        {
            ("ar", "Arabic"), ("bn", "Bengali"), ("ca", "Català"), ("cs", "Čeština"), ("da", "Dansk"), ("de", "Deutsch"),
            ("el", "Ελληνικά"), ("es", "Español"), ("fa", "Persian"), ("fi", "Suomi"), ("fr", "Français"), ("he", "Hebrew"),
            ("hi", "Hindi"), ("hu", "Magyar"), ("id", "Bahasa Indonesia"), ("it", "Italiano"), ("ja", "Japanese"),
            ("ko", "Korean"), ("nb", "Norsk bokmål"), ("nl", "Nederlands"), ("pl", "Polski"), ("pt-BR", "Português (Brasil)"),
            ("pt-PT", "Português (Portugal)"), ("ro", "Română"), ("ru", "Русский"), ("sv", "Svenska"), ("th", "Thai"),
            ("tr", "Türkçe"), ("uk", "Українська"), ("vi", "Tiếng Việt"), ("zh-Hans", "Chinese (simplified)"),
            ("zh-Hant", "Chinese (traditional)"),
        };

        /// <summary>
        /// The dropdown's list: first the languages the game has
        /// (<paramref name="available"/>, in its order, named by
        /// <paramref name="nameOf"/>), then the other known ones by name, not
        /// available. A translation for a bare language (<c>pt</c>) serves all
        /// its regions, so those are not listed as missing.
        /// </summary>
        public static List<LanguageChoice> Choices(IReadOnlyList<string> available, Func<string, string> nameOf)
        {
            var list = new List<LanguageChoice>();
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string code in available ?? Array.Empty<string>())
            {
                if (have.Add(code)) list.Add(new LanguageChoice(code, nameOf(code), true));
            }

            var missing = new List<LanguageChoice>();
            foreach ((string code, string name) in s_All)
            {
                int dash = code.IndexOf('-');
                if (!have.Contains(code) && !(dash > 0 && have.Contains(code.Substring(0, dash))))
                {
                    missing.Add(new LanguageChoice(code, name, false));
                }
            }

            missing.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.InvariantCulture));
            list.AddRange(missing);
            return list;
        }
    }
}
