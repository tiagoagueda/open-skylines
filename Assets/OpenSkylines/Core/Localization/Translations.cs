using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// The game's text in the player's language. The English text is the key
    /// (gettext style), so the code and the UI files read naturally and a
    /// missing translation falls back to English rather than to an id.
    ///
    /// Translations are community files in the gettext PO format, one per
    /// language, in <c>StreamingAssets/Languages/&lt;code&gt;.po</c> (shipped)
    /// or <c>&lt;persistent data&gt;/Languages</c> (community, wins over shipped).
    /// Any PO editor (Poedit, Weblate) can edit them. Main thread only.
    /// </summary>
    public static class Translations
    {
        public const string English = "en";

        static Dictionary<string, string> s_Table = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Language code in use ("en", "pt"...).</summary>
        public static string Language { get; private set; } = English;

        /// <summary>Raised after the language changes, so open screens can re-translate.</summary>
        public static event Action Changed;

        /// <summary>The text in the current language, or <paramref name="english"/> when it has no translation.</summary>
        public static string T(string english)
        {
            if (string.IsNullOrEmpty(english))
            {
                return english;
            }

            return s_Table.TryGetValue(english, out string translated) && translated.Length > 0 ? translated : english;
        }

        /// <summary>Translates a format string, then fills it in (invariant culture for numbers).</summary>
        public static string T(string englishFormat, params object[] args) =>
            string.Format(CultureInfo.InvariantCulture, T(englishFormat), args);

        /// <summary>Uses <paramref name="table"/> as the current language. English needs no table.</summary>
        public static void Use(string language, IDictionary<string, string> table)
        {
            Language = string.IsNullOrEmpty(language) ? English : language;
            s_Table = table == null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(table, StringComparer.Ordinal);
            Changed?.Invoke();
        }

        /// <summary>
        /// Loads <paramref name="language"/> from the first folder that has it
        /// (later folders win, so community files override shipped ones).
        /// Falls back to English when no file is found.
        /// </summary>
        public static void Load(string language, params string[] folders)
        {
            if (string.IsNullOrEmpty(language) || language == English)
            {
                Use(English, null);
                return;
            }

            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            bool found = false;
            foreach (string folder in folders)
            {
                string path = Path.Combine(folder ?? string.Empty, language + ".po");
                if (!File.Exists(path))
                {
                    continue;
                }

                found = true;
                foreach (KeyValuePair<string, string> entry in PoFile.Parse(File.ReadAllText(path, Encoding.UTF8)).Entries)
                {
                    table[entry.Key] = entry.Value;
                }
            }

            Use(found ? language : English, found ? table : null);
        }

        /// <summary>Language codes with a file in any of the folders, plus English, sorted.</summary>
        public static List<string> Available(params string[] folders)
        {
            var codes = new SortedSet<string>(StringComparer.Ordinal) { English };
            foreach (string folder in folders)
            {
                if (folder == null || !Directory.Exists(folder))
                {
                    continue;
                }

                foreach (string file in Directory.GetFiles(folder, "*.po"))
                {
                    codes.Add(Path.GetFileNameWithoutExtension(file));
                }
            }

            return new List<string>(codes);
        }

        /// <summary>The language's own name, read from the file's "Language-Name" header, or the code.</summary>
        public static string NativeName(string language, params string[] folders)
        {
            if (language == English)
            {
                return "English";
            }

            foreach (string folder in folders)
            {
                string path = Path.Combine(folder ?? string.Empty, language + ".po");
                if (File.Exists(path))
                {
                    PoFile file = PoFile.Parse(File.ReadAllText(path, Encoding.UTF8));
                    if (file.Headers.TryGetValue("Language-Name", out string name) && name.Length > 0)
                    {
                        return name;
                    }
                }
            }

            return language;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Table = new Dictionary<string, string>(StringComparer.Ordinal);
            Language = English;
            Changed = null;
        }
    }

    /// <summary>
    /// Reads the parts of the gettext PO format a translation needs: msgid,
    /// msgstr, multi-line strings, escapes, comments and the header entry.
    /// Plural forms and contexts are read but only the first form is used.
    /// </summary>
    public sealed class PoFile
    {
        public Dictionary<string, string> Entries { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public static PoFile Parse(string text)
        {
            var file = new PoFile();
            string id = null, str = null;
            StringBuilder current = null;
            bool fuzzy = false, nextFuzzy = false;

            void Flush()
            {
                if (id != null && str != null)
                {
                    if (id.Length == 0)
                    {
                        foreach (string line in str.Split('\n'))
                        {
                            int colon = line.IndexOf(':');
                            if (colon > 0)
                            {
                                file.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                            }
                        }
                    }
                    else if (!fuzzy && str.Length > 0)
                    {
                        file.Entries[id] = str;
                    }
                }

                id = null;
                str = null;
                current = null;
            }

            StringBuilder idBuilder = null, strBuilder = null;
            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (line.StartsWith("#", StringComparison.Ordinal))
                {
                    if (line.StartsWith("#,", StringComparison.Ordinal) && line.Contains("fuzzy"))
                    {
                        nextFuzzy = true;
                    }

                    continue;
                }

                if (line.StartsWith("msgctxt", StringComparison.Ordinal) || line.StartsWith("msgid ", StringComparison.Ordinal))
                {
                    if (idBuilder != null)
                    {
                        id = idBuilder.ToString();
                        str = strBuilder?.ToString();
                        Flush();
                    }

                    fuzzy = nextFuzzy;
                    nextFuzzy = false;
                    idBuilder = null;
                    strBuilder = null;
                    if (line.StartsWith("msgctxt", StringComparison.Ordinal))
                    {
                        current = null; // context is ignored
                        continue;
                    }

                    idBuilder = new StringBuilder(Unquote(line.Substring(6)));
                    current = idBuilder;
                }
                else if (line.StartsWith("msgid_plural", StringComparison.Ordinal))
                {
                    current = null;
                }
                else if (line.StartsWith("msgstr", StringComparison.Ordinal))
                {
                    int quote = line.IndexOf('"');
                    bool first = !line.StartsWith("msgstr[", StringComparison.Ordinal) || line.StartsWith("msgstr[0]", StringComparison.Ordinal);
                    if (first && quote >= 0)
                    {
                        strBuilder = new StringBuilder(Unquote(line.Substring(quote)));
                        current = strBuilder;
                    }
                    else
                    {
                        current = null;
                    }
                }
                else if (line.StartsWith("\"", StringComparison.Ordinal))
                {
                    current?.Append(Unquote(line));
                }
            }

            if (idBuilder != null)
            {
                id = idBuilder.ToString();
                str = strBuilder?.ToString();
                Flush();
            }

            return file;
        }

        static string Unquote(string s)
        {
            s = s.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                s = s.Substring(1, s.Length - 2);
            }

            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[++i];
                    sb.Append(n switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        '"' => '"',
                        '\\' => '\\',
                        _ => n,
                    });
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }
    }
}
