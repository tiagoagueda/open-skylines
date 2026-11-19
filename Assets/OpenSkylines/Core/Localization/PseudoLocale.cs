using System.Text;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// A made-up language for testing: every translated text comes out
    /// accented, a third longer and in brackets ("[Ñéŵ ĝåɱé ····]"), so text
    /// that skipped the translation stands out in plain English, cut-off text
    /// shows a missing bracket, and layouts get to try longer languages.
    /// Placeholders (<c>{0}</c>) and rich-text tags (<c>&lt;b&gt;</c>) are kept.
    /// </summary>
    public static class PseudoLocale
    {
        const string Plain = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
        const string Accented = "åƀçđéƒĝĥîĵķļɱñöþǫŕšţûṽŵẋýžÅƁÇĐÉƑĜĤÎĴĶĻṀÑÖÞǪŔŠŢÛṼŴẊÝŽ";

        public static string Transform(string english)
        {
            if (string.IsNullOrEmpty(english))
            {
                return english;
            }

            var sb = new StringBuilder(english.Length * 2 + 2);
            sb.Append('[');
            int letters = 0;
            for (int i = 0; i < english.Length; i++)
            {
                char c = english[i];
                char close = c == '{' ? '}' : c == '<' ? '>' : '\0';
                if (close != '\0')
                {
                    int end = english.IndexOf(close, i);
                    if (end > i)
                    {
                        sb.Append(english, i, end - i + 1);
                        i = end;
                        continue;
                    }
                }

                int k = Plain.IndexOf(c);
                if (k >= 0)
                {
                    sb.Append(Accented[k]);
                    letters++;
                }
                else
                {
                    sb.Append(c);
                }
            }

            if (letters > 0)
            {
                sb.Append(' ').Append('·', (letters + 2) / 3);
            }

            sb.Append(']');
            return sb.ToString();
        }
    }
}
