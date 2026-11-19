using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenSkylines.Core.Localization
{
    /// <summary>One message of a PO file: the English text, its translation and notes.</summary>
    public sealed class PoEntry
    {
        /// <summary>msgctxt: tells apart the same English used in two meanings ("Load" a game, a "load" on a line). Null for none.</summary>
        public string Context;

        /// <summary>msgid: the English (en-GB) text.</summary>
        public string Id = string.Empty;

        /// <summary>msgid_plural: the English plural, or null for a message without plurals.</summary>
        public string IdPlural;

        /// <summary>msgstr, or msgstr[0..] for a plural message. Empty strings are untranslated.</summary>
        public List<string> Strings = new List<string>();

        /// <summary>"#." lines: notes for translators, from the code.</summary>
        public List<string> ExtractedComments = new List<string>();

        /// <summary>"#:" lines: where the text is used (file:line).</summary>
        public List<string> References = new List<string>();

        /// <summary>"#," flags: fuzzy, csharp-format...</summary>
        public List<string> Flags = new List<string>();

        /// <summary>"# " lines: the translator's own notes.</summary>
        public List<string> TranslatorComments = new List<string>();

        public bool IsHeader => Id.Length == 0 && Context == null;
        public bool IsFuzzy => Flags.Contains("fuzzy");
        public bool IsPlural => IdPlural != null;

        /// <summary>The lookup key: the English text, prefixed by the context and U+0004 when there is one (the gettext convention).</summary>
        public string Key => Catalog.KeyOf(Context, Id);

        /// <summary>Whether every form has a translation.</summary>
        public bool IsTranslated => Strings.Count > 0 && Strings.TrueForAll(s => s.Length > 0);
    }

    /// <summary>
    /// The gettext PO format, read and written: msgctxt, msgid, msgid_plural,
    /// msgstr and msgstr[n], multi-line strings, escapes, comments, flags and
    /// the header entry. Any PO editor (Poedit, Weblate, Lokalize) reads what
    /// this writes, and the other way round.
    /// </summary>
    public sealed class PoFile
    {
        /// <summary>Every message in file order, header excluded, fuzzy included.</summary>
        public List<PoEntry> Messages { get; } = new List<PoEntry>();

        /// <summary>Header fields ("Language", "Plural-Forms", "Language-Name"...).</summary>
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Usable translations by key (see <see cref="PoEntry.Key"/>): the first form, fuzzy and empty ones left out.</summary>
        public Dictionary<string, string> Entries { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Usable plural translations by key: every form, in the order of the file's plural rule.</summary>
        public Dictionary<string, string[]> Plurals { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal);

        public string Language => Headers.TryGetValue("Language", out string l) ? LanguageCode.Normalise(l) : string.Empty;

        /// <summary>The file's plural rule, or the usual rule of its language.</summary>
        public PluralRule PluralRule =>
            PluralRule.TryParse(Headers.TryGetValue("Plural-Forms", out string p) ? p : null, PluralRule.ForLanguage(Language));

        public static PoFile Parse(string text)
        {
            var file = new PoFile();
            PoEntry entry = null;
            List<string> pendingComments = new List<string>(), pendingRefs = new List<string>(), pendingFlags = new List<string>(), pendingNotes = new List<string>();
            StringBuilder current = null;
            int currentIndex = -1; // -1: msgid, -2: msgid_plural, -3: msgctxt, >= 0: msgstr[n]
            var id = new StringBuilder();
            var idPlural = new StringBuilder();
            var context = new StringBuilder();
            var strings = new SortedDictionary<int, StringBuilder>();
            bool hasContext = false, hasPlural = false, hasId = false;

            void Finish()
            {
                if (!hasId)
                {
                    return;
                }

                entry = new PoEntry
                {
                    Context = hasContext ? context.ToString() : null,
                    Id = id.ToString(),
                    IdPlural = hasPlural ? idPlural.ToString() : null,
                    ExtractedComments = pendingComments,
                    References = pendingRefs,
                    Flags = pendingFlags,
                    TranslatorComments = pendingNotes,
                };
                int count = 0;
                foreach (int k in strings.Keys)
                {
                    count = Math.Max(count, k + 1);
                }

                for (int i = 0; i < count; i++)
                {
                    entry.Strings.Add(strings.TryGetValue(i, out StringBuilder s) ? s.ToString() : string.Empty);
                }

                file.Add(entry);
                pendingComments = new List<string>();
                pendingRefs = new List<string>();
                pendingFlags = new List<string>();
                pendingNotes = new List<string>();
                id.Clear();
                idPlural.Clear();
                context.Clear();
                strings.Clear();
                hasContext = hasPlural = hasId = false;
                current = null;
            }

            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (line[0] == '#')
                {
                    if (hasId && current != null && currentIndex >= 0)
                    {
                        Finish(); // a comment after msgstr starts the next entry
                    }

                    if (line.StartsWith("#~", StringComparison.Ordinal))
                    {
                        continue; // obsolete entries are ignored
                    }

                    if (line.StartsWith("#.", StringComparison.Ordinal))
                    {
                        pendingComments.Add(line.Substring(2).Trim());
                    }
                    else if (line.StartsWith("#:", StringComparison.Ordinal))
                    {
                        pendingRefs.AddRange(line.Substring(2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                    }
                    else if (line.StartsWith("#,", StringComparison.Ordinal))
                    {
                        foreach (string flag in line.Substring(2).Split(','))
                        {
                            if (flag.Trim().Length > 0)
                            {
                                pendingFlags.Add(flag.Trim());
                            }
                        }
                    }
                    else if (!line.StartsWith("#|", StringComparison.Ordinal))
                    {
                        pendingNotes.Add(line.Substring(1).TrimStart());
                    }

                    continue;
                }

                if (line.StartsWith("msgctxt", StringComparison.Ordinal))
                {
                    Finish();
                    hasContext = true;
                    context.Append(Unquote(line.Substring(7)));
                    current = context;
                    currentIndex = -3;
                }
                else if (line.StartsWith("msgid_plural", StringComparison.Ordinal))
                {
                    hasPlural = true;
                    idPlural.Append(Unquote(line.Substring(12)));
                    current = idPlural;
                    currentIndex = -2;
                }
                else if (line.StartsWith("msgid", StringComparison.Ordinal))
                {
                    if (hasId)
                    {
                        Finish();
                    }

                    hasId = true;
                    id.Append(Unquote(line.Substring(5)));
                    current = id;
                    currentIndex = -1;
                }
                else if (line.StartsWith("msgstr", StringComparison.Ordinal))
                {
                    int index = 0;
                    string rest = line.Substring(6);
                    if (rest.StartsWith("[", StringComparison.Ordinal))
                    {
                        int close = rest.IndexOf(']');
                        if (close < 0 || !int.TryParse(rest.Substring(1, close - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out index) || index < 0 || index > 9)
                        {
                            current = null;
                            continue;
                        }

                        rest = rest.Substring(close + 1);
                    }

                    var sb = new StringBuilder(Unquote(rest));
                    strings[index] = sb;
                    current = sb;
                    currentIndex = index;
                }
                else if (line[0] == '"')
                {
                    current?.Append(Unquote(line));
                }
            }

            Finish();
            return file;
        }

        /// <summary>Adds a message (or reads the header from it) and indexes its usable translations.</summary>
        public void Add(PoEntry entry)
        {
            if (entry.IsHeader)
            {
                Headers.Clear();
                HeaderComments.Clear();
                HeaderComments.AddRange(entry.TranslatorComments);
                string header = entry.Strings.Count > 0 ? entry.Strings[0] : string.Empty;
                foreach (string line in header.Split('\n'))
                {
                    int colon = line.IndexOf(':');
                    if (colon > 0)
                    {
                        Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                    }
                }

                return;
            }

            Messages.Add(entry);
            if (entry.IsFuzzy)
            {
                return;
            }

            if (entry.IsPlural)
            {
                if (entry.IsTranslated)
                {
                    Plurals[entry.Key] = entry.Strings.ToArray();
                }
            }
            else if (entry.Strings.Count > 0 && entry.Strings[0].Length > 0)
            {
                Entries[entry.Key] = entry.Strings[0];
            }
        }

        /// <summary>
        /// Writes the file in the usual layout: header first, then every
        /// message with its comments, references and flags, long lines kept whole.
        /// </summary>
        public string Write()
        {
            var sb = new StringBuilder();
            foreach (string note in HeaderComments)
            {
                sb.Append(note.Length == 0 ? "#" : "# " + note).Append('\n');
            }

            sb.Append("msgid \"\"\nmsgstr \"\"\n");
            foreach (KeyValuePair<string, string> h in HeaderOrder())
            {
                sb.Append('"').Append(Escape(h.Key + ": " + h.Value + "\n")).Append("\"\n");
            }

            foreach (PoEntry e in Messages)
            {
                sb.Append('\n');
                foreach (string c in e.TranslatorComments)
                {
                    sb.Append(c.Length == 0 ? "#" : "# " + c).Append('\n');
                }

                foreach (string c in e.ExtractedComments)
                {
                    sb.Append("#. ").Append(c).Append('\n');
                }

                if (e.References.Count > 0)
                {
                    sb.Append("#:");
                    foreach (string r in e.References)
                    {
                        sb.Append(' ').Append(r);
                    }

                    sb.Append('\n');
                }

                if (e.Flags.Count > 0)
                {
                    sb.Append("#, ").Append(string.Join(", ", e.Flags)).Append('\n');
                }

                if (e.Context != null)
                {
                    AppendString(sb, "msgctxt", e.Context);
                }

                AppendString(sb, "msgid", e.Id);
                if (e.IsPlural)
                {
                    AppendString(sb, "msgid_plural", e.IdPlural);
                    int forms = Math.Max(e.Strings.Count, 2);
                    for (int i = 0; i < forms; i++)
                    {
                        AppendString(sb, $"msgstr[{i}]", i < e.Strings.Count ? e.Strings[i] : string.Empty);
                    }
                }
                else
                {
                    AppendString(sb, "msgstr", e.Strings.Count > 0 ? e.Strings[0] : string.Empty);
                }
            }

            return sb.ToString();
        }

        /// <summary>Messages no longer used, kept by the tools as "#~" lines so no translation is lost. Never read by the game.</summary>
        public List<PoEntry> Obsolete { get; } = new List<PoEntry>();

        /// <summary>"# " lines written above the header.</summary>
        public List<string> HeaderComments { get; } = new List<string>();

        static readonly string[] s_HeaderOrder =
        {
            "Project-Id-Version", "Report-Msgid-Bugs-To", "Language", "Language-Name", "Language-Team",
            "Last-Translator", "MIME-Version", "Content-Type", "Content-Transfer-Encoding", "Plural-Forms",
        };

        IEnumerable<KeyValuePair<string, string>> HeaderOrder()
        {
            var done = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in s_HeaderOrder)
            {
                if (Headers.TryGetValue(key, out string value))
                {
                    done.Add(key);
                    yield return new KeyValuePair<string, string>(key, value);
                }
            }

            var rest = new List<string>(Headers.Keys);
            rest.Sort(StringComparer.Ordinal);
            foreach (string key in rest)
            {
                if (!done.Contains(key))
                {
                    yield return new KeyValuePair<string, string>(key, Headers[key]);
                }
            }
        }

        static void AppendString(StringBuilder sb, string keyword, string value)
        {
            // Multi-line text is split after each \n, the way PO editors show it.
            if (value.IndexOf('\n') >= 0 && value.IndexOf('\n') < value.Length - 1)
            {
                sb.Append(keyword).Append(" \"\"\n");
                int start = 0;
                while (start < value.Length)
                {
                    int nl = value.IndexOf('\n', start);
                    int end = nl < 0 ? value.Length : nl + 1;
                    sb.Append('"').Append(Escape(value.Substring(start, end - start))).Append("\"\n");
                    start = end;
                }

                return;
            }

            sb.Append(keyword).Append(" \"").Append(Escape(value)).Append("\"\n");
        }

        public static string Escape(string s)
        {
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\r': sb.Append("\\r"); break;
                    default: sb.Append(c); break;
                }
            }

            return sb.ToString();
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
