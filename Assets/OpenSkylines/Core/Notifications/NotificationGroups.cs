using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Notifications
{
    /// <summary>Notices that say the same thing, shown as one alert (issue #679). Newest first.</summary>
    public sealed class NotificationGroup<T>
    {
        public readonly string Key;
        public readonly List<T> Items = new List<T>();

        public NotificationGroup(string key) => Key = key;

        /// <summary>The newest entry, which speaks for the group.</summary>
        public T Head => Items[0];

        public int Count => Items.Count;
    }

    /// <summary>
    /// Which notices are the same alert (issue #679), worked out from a
    /// notification's own data, so whoever posts one need do nothing: its
    /// area, importance and advisor, and its message: the English template
    /// when it has one (<c>Notification.MessageId</c>), else its title with
    /// the numbers left out ("12 buildings without water" and "3 buildings
    /// without water" are one). A graver notice is never the same alert as a
    /// milder one. Pure.
    /// </summary>
    public static class NotificationGrouping
    {
        /// <summary>A group takes the entries up to this long before its newest: older ones make a group of their own.</summary>
        public const long WindowMs = 30 * GameCalendar.MsPerDay;

        public static string Key(NotificationArea area, Importance importance, string source, string messageId, string title)
        {
            string message = string.IsNullOrEmpty(messageId) ? "t:" + Template(title) : "m:" + messageId;
            return (int)area + "|" + (int)importance + "|" + (source ?? string.Empty) + "|" + message;
        }

        /// <summary>The title with every number (with its separators: "1 200", "3.5") as "#".</summary>
        public static string Template(string title)
        {
            if (string.IsNullOrEmpty(title)) return string.Empty;
            var text = new StringBuilder(title.Length);
            for (int i = 0; i < title.Length; i++)
            {
                if (!char.IsDigit(title[i]))
                {
                    text.Append(title[i]);
                    continue;
                }

                text.Append('#');
                while (i + 1 < title.Length
                    && (char.IsDigit(title[i + 1]) || (IsSeparator(title[i + 1]) && i + 2 < title.Length && char.IsDigit(title[i + 2]))))
                {
                    i++;
                }
            }

            return text.ToString();
        }

        // Digit group and decimal marks of the languages the game speaks: comma, full stop, apostrophe and the spaces.
        static bool IsSeparator(char c) => c == ',' || c == '.' || c == '\'' || c == '’' || char.IsWhiteSpace(c);

        /// <summary>
        /// Groups entries given newest first, by <paramref name="key"/>; the
        /// groups come in the order of their newest entries.
        /// </summary>
        public static List<NotificationGroup<T>> Group<T>(IReadOnlyList<T> newestFirst, Func<T, string> key, Func<T, long> calendarMs, long windowMs = WindowMs)
        {
            var groups = new List<NotificationGroup<T>>();
            var open = new Dictionary<string, NotificationGroup<T>>(StringComparer.Ordinal);
            foreach (T item in newestFirst)
            {
                string k = key(item);
                if (!open.TryGetValue(k, out NotificationGroup<T> group) || calendarMs(group.Head) - calendarMs(item) > windowMs)
                {
                    group = new NotificationGroup<T>(k);
                    open[k] = group;
                    groups.Add(group);
                }

                group.Items.Add(item);
            }

            return groups;
        }
    }

    /// <summary>
    /// The alerts the player snoozed (issue #679), each by its
    /// <see cref="NotificationGrouping.Key"/> until a calendar time. The
    /// player's own view of the timeline: nothing in the simulation reads it.
    /// Saved with the timeline.
    /// </summary>
    public sealed class NotificationSnoozes
    {
        /// <summary>A snooze lasts a month of the city's calendar.</summary>
        public const long DurationMs = 30 * GameCalendar.MsPerDay;

        /// <summary>At most this many are kept (and saved): past it, the one ending first goes.</summary>
        public const int Max = 256;

        readonly SortedDictionary<string, long> m_Until = new SortedDictionary<string, long>(StringComparer.Ordinal);

        public int Count => m_Until.Count;

        public void Snooze(string key, long nowMs)
        {
            if (string.IsNullOrEmpty(key)) return;
            Set(key, nowMs + DurationMs);
        }

        public void Wake(string key)
        {
            if (key != null) m_Until.Remove(key);
        }

        public bool IsSnoozed(string key, long atMs) => key != null && m_Until.TryGetValue(key, out long until) && atMs < until;

        /// <summary>When a snoozed alert comes back, or null when it is not snoozed.</summary>
        public long? Until(string key) => key != null && m_Until.TryGetValue(key, out long until) ? until : (long?)null;

        public void Clear() => m_Until.Clear();

        void Set(string key, long untilMs)
        {
            m_Until[key] = untilMs;
            if (m_Until.Count <= Max) return;
            string first = null;
            long soonest = long.MaxValue;
            foreach (KeyValuePair<string, long> pair in m_Until)
            {
                if (pair.Value >= soonest) continue;
                soonest = pair.Value;
                first = pair.Key;
            }

            if (first != null) m_Until.Remove(first);
        }

        /// <summary>The count, then each key (in ordinal order) and the time it comes back.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_Until.Count);
            foreach (KeyValuePair<string, long> pair in m_Until)
            {
                w.Write(pair.Key);
                w.Write(pair.Value);
            }
        }

        public void Read(BinaryReader r)
        {
            m_Until.Clear();
            int count = r.ReadInt32();
            if (count < 0 || count > Max) throw new InvalidDataException($"The save's timeline has {count} snoozed alerts (at most {Max}).");
            for (int i = 0; i < count; i++)
            {
                string key = r.ReadString();
                m_Until[key] = r.ReadInt64();
            }
        }
    }
}
