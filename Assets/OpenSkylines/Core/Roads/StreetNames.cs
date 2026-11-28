using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// Street names (issue #566): the rules a road's name keeps to, wherever it
    /// comes from (OpenStreetMap's <c>name</c>, a player's rename, a save):
    /// control characters dropped, runs of spaces made one, trimmed, and cut
    /// to <see cref="MaxChars"/> characters and <see cref="MaxBytes"/> bytes of
    /// UTF-8 (what the segment's name component holds) without splitting a
    /// character. Empty means no name. And the save format of the names
    /// (<see cref="Write"/>, <see cref="Read"/>), Unity-free so it is tested in .NET.
    /// </summary>
    public static class StreetNames
    {
        /// <summary>Longest name kept, in characters.</summary>
        public const int MaxChars = 60;

        /// <summary>Longest name kept, in bytes of UTF-8 (a FixedString128Bytes holds 125).</summary>
        public const int MaxBytes = 120;

        /// <summary>Format of <see cref="Write"/>.</summary>
        public const int Version = 1;

        /// <summary>Most named roads a save may hold.</summary>
        public const int MaxNames = 1_000_000;

        /// <summary>A name as the game keeps it; empty for none.</summary>
        public static string Clean(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            var s = new StringBuilder(Math.Min(name.Length, MaxChars * 2));
            bool space = false;
            foreach (char c in name)
            {
                if (char.IsWhiteSpace(c))
                {
                    space = s.Length > 0;
                    continue;
                }

                if (char.IsControl(c) || c == '﻿' || c == '​') continue;
                if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format && c != '‍') continue; // direction overrides and such
                if (space)
                {
                    s.Append(' ');
                    space = false;
                }

                s.Append(c);
                if (s.Length >= MaxChars * 2) break;
            }

            string clean = s.ToString();
            return Cut(clean);
        }

        /// <summary>The name cut to the limits, never between the two halves of a surrogate pair; trailing space trimmed.</summary>
        static string Cut(string text)
        {
            int chars = 0, bytes = 0, end = 0;
            for (int i = 0; i < text.Length; i++)
            {
                bool pair = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
                if (char.IsSurrogate(text[i]) && !pair)
                {
                    break; // a lone half: the name ends before it
                }

                int size = pair ? 4 : text[i] < 0x80 ? 1 : text[i] < 0x800 ? 2 : 3;
                if (chars + 1 > MaxChars || bytes + size > MaxBytes) break;
                chars++;
                bytes += size;
                if (pair) i++;
                end = i + 1;
            }

            return text.Substring(0, end).TrimEnd();
        }

        /// <summary>Writes names by key (whatever the caller's save writes before each, here a number), in key order.</summary>
        public static void Write(BinaryWriter w, IEnumerable<KeyValuePair<long, string>> names)
        {
            var list = new List<KeyValuePair<long, string>>();
            foreach (KeyValuePair<long, string> n in names)
            {
                string clean = Clean(n.Value);
                if (clean.Length > 0) list.Add(new KeyValuePair<long, string>(n.Key, clean));
            }

            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            w.Write(list.Count);
            foreach (KeyValuePair<long, string> n in list)
            {
                w.Write(n.Key);
                w.Write(n.Value);
            }
        }

        /// <summary>
        /// Reads what <see cref="Write"/> wrote, every name cleaned again; a
        /// count the stream cannot hold is refused before anything is read.
        /// </summary>
        public static List<KeyValuePair<long, string>> Read(BinaryReader r)
        {
            int count = r.ReadInt32();
            long left = r.BaseStream.CanSeek ? r.BaseStream.Length - r.BaseStream.Position : long.MaxValue;
            // Each entry is at least a key and a one-byte length.
            if (count < 0 || count > MaxNames || (long)count * 9 > left) throw new InvalidDataException($"Bad street name count {count}.");
            var names = new List<KeyValuePair<long, string>>(Math.Min(count, 4096));
            for (int i = 0; i < count; i++)
            {
                long key = r.ReadInt64();
                string name = Clean(r.ReadString());
                if (name.Length > 0) names.Add(new KeyValuePair<long, string>(key, name));
            }

            return names;
        }
    }
}
