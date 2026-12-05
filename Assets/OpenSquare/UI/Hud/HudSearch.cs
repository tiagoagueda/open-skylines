using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenSquare.UI
{
    /// <summary>What the tool search found (issue #693).</summary>
    public enum HudSearchKind : byte
    {
        Tool,
        Option,
        Overlay,
        Panel,
    }

    /// <summary>One thing the tool search can find and open.</summary>
    public sealed class HudSearchEntry
    {
        public HudSearchKind Kind;

        /// <summary>The registry id (<see cref="HudTool"/>, option, overlay or panel).</summary>
        public string Id;

        /// <summary>The name shown, already translated.</summary>
        public string Name;

        /// <summary>The same name in English, found too when the game runs in another language.</summary>
        public string EnglishName;

        /// <summary>The toolbar group it sits in, translated, shown beside the name; may be null.</summary>
        public string Group;

        /// <summary>Why it cannot be chosen (locked by the scenario, another office's, not built yet), translated; null when it can.</summary>
        public string Locked;

        /// <summary>
        /// Greyed as the state's, but still taken up to draw what to ask the state for (issue #829, as on the
        /// toolbar: <c>HudMenuOption.AsksState</c>). Never for what a lock holds.
        /// </summary>
        public bool AsksState;

        /// <summary>Whether choosing it does anything: not greyed, or greyed but asked of the state.</summary>
        public bool Choosable => Locked == null || AsksState;

        /// <summary>The caller's own object: the tool, option or overlay.</summary>
        public object Target;
    }

    /// <summary>
    /// The tool search's matching (issue #693), Unity-free so it is tested in
    /// .NET (<c>HudSearchTests</c>). Every word typed must be found in the
    /// name, the English name, the group or the id; case and accents do not
    /// matter. Names that match from their start come first, then words that
    /// do, then matches inside words, then those found only by group or id.
    /// Among equals, what can be chosen (or asked of the state) comes before what is locked.
    /// </summary>
    public static class HudSearch
    {
        /// <summary>Lower case without accents, punctuation turned into spaces.</summary>
        public static string Fold(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var folded = new StringBuilder(text.Length);
            foreach (char c in text.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                folded.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }

            return folded.ToString().Normalize(NormalizationForm.FormC);
        }

        /// <summary>The best <paramref name="limit"/> matches of <paramref name="query"/>; none for an empty query.</summary>
        public static List<HudSearchEntry> Find(IReadOnlyList<HudSearchEntry> entries, string query, int limit)
        {
            var found = new List<(HudSearchEntry entry, int score, string name, int index)>();
            string whole = Fold(query).Trim();
            string[] words = whole.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var result = new List<HudSearchEntry>();
            if (words.Length == 0 || entries == null) return result;

            for (int i = 0; i < entries.Count; i++)
            {
                HudSearchEntry e = entries[i];
                string name = Fold(e.Name).Trim();
                int score = Score(name, Fold(e.EnglishName).Trim(), Fold(e.Group) + " " + Fold(e.Id), whole, words);
                if (score < int.MaxValue) found.Add((e, score, name, i));
            }

            found.Sort((a, b) =>
            {
                int c = a.score.CompareTo(b.score);
                if (c == 0) c = (!a.entry.Choosable).CompareTo(!b.entry.Choosable);
                if (c == 0) c = a.name.Length.CompareTo(b.name.Length);
                return c != 0 ? c : a.index.CompareTo(b.index);
            });
            for (int i = 0; i < found.Count && i < limit; i++) result.Add(found[i].entry);
            return result;
        }

        // Lower is better; int.MaxValue when a word is nowhere.
        static int Score(string name, string english, string other, string whole, string[] words)
        {
            int worst = 0;
            foreach (string word in words)
            {
                int w = Math.Min(Place(name, word), Place(english, word));
                if (w == int.MaxValue)
                {
                    if (other.IndexOf(word, StringComparison.Ordinal) < 0) return int.MaxValue;
                    w = 4;
                }

                worst = Math.Max(worst, w);
            }

            if (name == whole || english == whole) return 0;
            if (name.StartsWith(whole, StringComparison.Ordinal) || english.StartsWith(whole, StringComparison.Ordinal)) return 1;
            return worst;
        }

        // 2: a word of the text starts with it; 3: it is inside a word.
        static int Place(string text, string word)
        {
            int best = int.MaxValue;
            for (int at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
            {
                if (at == 0 || text[at - 1] == ' ') return 2;
                best = 3;
            }

            return best;
        }
    }
}
