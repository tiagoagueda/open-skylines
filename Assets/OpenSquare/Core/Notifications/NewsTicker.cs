using System;
using System.Collections.Generic;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Notifications
{
    /// <summary>
    /// The news ticker (issue #668, docs/UI.md "News ticker"): which entries
    /// of the notification feed it reads out, and the local lead-in each gets.
    /// It never makes news up: every line is a feed entry, with that entry's
    /// cause and place.
    /// </summary>
    public static class TickerRules
    {
        /// <summary>
        /// Whether an entry is news for the ticker: anything notable or worse,
        /// and what residents say. The rest (a game saved, a month begun, a
        /// refused order) stays on the timeline only.
        /// </summary>
        public static bool Wants(Importance importance, NotificationArea area) =>
            importance >= Importance.Notable || area == NotificationArea.Citizens;

        /// <summary>Whether the ticker leaves this area out (Settings, News ticker: one area at a time, issue #829).</summary>
        public static bool AreaMuted(NotificationArea area, NotificationArea[] muted) => muted != null && Array.IndexOf(muted, area) >= 0;

        /// <summary>The list of muted areas with <paramref name="area"/> muted or not; the same list when nothing changes.</summary>
        public static NotificationArea[] WithAreaMuted(NotificationArea[] muted, NotificationArea area, bool mute)
        {
            muted ??= Array.Empty<NotificationArea>();
            if (AreaMuted(area, muted) == mute) return muted;
            var list = new List<NotificationArea>(muted);
            if (mute) list.Add(area);
            else list.Remove(area);
            return list.ToArray();
        }

        /// <summary>
        /// <see cref="Wants(Importance, NotificationArea)"/>, unless the player
        /// muted the entry's area on the ticker (<paramref name="muted"/>, null
        /// or empty for none): the timeline still has it.
        /// </summary>
        public static bool Wants(Importance importance, NotificationArea area, IReadOnlyList<NotificationArea> muted)
        {
            if (muted != null)
            {
                for (int i = 0; i < muted.Count; i++)
                {
                    if (muted[i] == area) return false;
                }
            }

            return Wants(importance, area);
        }

        /// <summary>
        /// The lead-in of a line, in the player's language, in the voice of
        /// the city: one of two for the entry's area, by its number, and the
        /// district it happened in (<paramref name="district"/>, empty or null
        /// for none).
        /// </summary>
        public static string Lead(NotificationArea area, long id, string city, string district)
        {
            string lead = Translations.T(Masthead(area, (id & 1) != 0), city);
            return string.IsNullOrEmpty(district) ? lead : Translations.T("{0}, in {1}", lead, district);
        }

        static string Masthead(NotificationArea area, bool second)
        {
            switch (area)
            {
                case NotificationArea.Finance:
                    return second ? Translations.Mark("{0} money matters") : Translations.Mark("{0} town hall accounts");
                case NotificationArea.Planning:
                    return second ? Translations.Mark("Building {0}") : Translations.Mark("{0} planning notes");
                case NotificationArea.Transport:
                    return second ? Translations.Mark("Getting around {0}") : Translations.Mark("{0} on the move");
                case NotificationArea.Utilities:
                    return second ? Translations.Mark("Keeping {0} running") : Translations.Mark("{0} pipes and wires");
                case NotificationArea.Services:
                    return second ? Translations.Mark("Serving {0}") : Translations.Mark("{0} public services");
                case NotificationArea.Politics:
                    return second ? Translations.Mark("{0} council chamber") : Translations.Mark("{0} town hall");
                case NotificationArea.Environment:
                    return second ? Translations.Mark("{0} outdoors") : Translations.Mark("Air, water and ground in {0}");
                case NotificationArea.Citizens:
                    return second ? Translations.Mark("Word on the street in {0}") : Translations.Mark("Overheard in {0}");
                default:
                    return second ? Translations.Mark("{0} bulletin") : Translations.Mark("{0} today");
            }
        }
    }

    /// <summary>
    /// The ticker's lines: one on screen at a time, for
    /// <see cref="LineSeconds"/> of real time. The most important waits least;
    /// of equals, the oldest goes first. A critical line takes the place of a
    /// lesser one at once. Past <see cref="MaxWaiting"/>, the least important
    /// oldest line is dropped (the timeline has it).
    /// </summary>
    public sealed class NewsTicker<T>
    {
        public const float LineSeconds = 10f;
        public const int MaxWaiting = 5;

        readonly List<(T line, Importance importance)> m_Waiting = new List<(T, Importance)>();
        Importance m_Importance;
        float m_Shown;

        public bool Showing { get; private set; }

        /// <summary>The line on screen; meaningful while <see cref="Showing"/>.</summary>
        public T Current { get; private set; }

        public int Waiting => m_Waiting.Count;

        /// <summary>Adds a line; true when it is shown at once.</summary>
        public bool Add(T line, Importance importance)
        {
            if (!Showing || (importance == Importance.Critical && m_Importance < Importance.Critical))
            {
                Show(line, importance);
                return true;
            }

            m_Waiting.Add((line, importance));
            if (m_Waiting.Count > MaxWaiting)
            {
                int drop = 0;
                for (int i = 1; i < m_Waiting.Count; i++)
                {
                    if (m_Waiting[i].importance < m_Waiting[drop].importance) drop = i;
                }

                m_Waiting.RemoveAt(drop);
            }

            return false;
        }

        /// <summary>Passes <paramref name="seconds"/> of real time; true when what is on screen changed.</summary>
        public bool Pass(float seconds)
        {
            if (!Showing) return false;
            m_Shown += seconds;
            if (m_Shown < LineSeconds) return false;
            Next();
            return true;
        }

        /// <summary>The next line waiting, or none.</summary>
        public void Next()
        {
            if (m_Waiting.Count == 0)
            {
                Showing = false;
                Current = default;
                return;
            }

            int best = 0;
            for (int i = 1; i < m_Waiting.Count; i++)
            {
                if (m_Waiting[i].importance > m_Waiting[best].importance) best = i;
            }

            (T line, Importance importance) = m_Waiting[best];
            m_Waiting.RemoveAt(best);
            Show(line, importance);
        }

        /// <summary>Drops the waiting lines that match, and the one on screen too (the next takes its place).</summary>
        public void Drop(System.Predicate<T> match)
        {
            m_Waiting.RemoveAll(w => match(w.line));
            if (Showing && match(Current)) Next();
        }

        public void Clear()
        {
            m_Waiting.Clear();
            Showing = false;
            Current = default;
        }

        void Show(T line, Importance importance)
        {
            Current = line;
            m_Importance = importance;
            m_Shown = 0f;
            Showing = true;
        }
    }
}
