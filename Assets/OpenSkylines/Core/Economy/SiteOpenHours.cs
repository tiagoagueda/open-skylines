using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// How open each building's premises are, 0 shut to 1 open, from the real
    /// opening hours of the firms working there (issue #384): what a
    /// building's <c>hours</c> animation driver reads (shutters, doors,
    /// barriers, signs). A site with no active firm has no entry, so the view
    /// falls back to the generic table (<c>ModelMotion.PlaceOpen</c>).
    ///
    /// <para>The value eases over <see cref="EaseMs"/> of the calendar at
    /// opening and closing (a shutter rolling up or down). Built from
    /// <see cref="EconomyWorld.Firms"/> and rebuilt once a calendar day, when
    /// the economy changes and when a firm is founded
    /// (<see cref="RefreshIfStale"/>), so a frame asks a dictionary, not every
    /// firm. Presentation only reads it: nothing here is saved or changes
    /// the simulation.</para>
    /// </summary>
    public sealed class SiteOpenHours
    {
        /// <summary>How long a shutter takes to roll up or down, calendar milliseconds (two minutes).</summary>
        public const long EaseMs = 2 * GameCalendar.MsPerMinute;

        readonly Dictionary<int, List<OpeningHours>> m_Sites = new Dictionary<int, List<OpeningHours>>();
        EconomyWorld m_Source;
        long m_Day = long.MinValue;
        int m_FirmCount = -1;

        /// <summary>Sites with at least one firm.</summary>
        public int Count => m_Sites.Count;

        public void Clear()
        {
            m_Sites.Clear();
            m_Source = null;
            m_Day = long.MinValue;
            m_FirmCount = -1;
        }

        /// <summary>A firm with these hours works at <paramref name="siteId"/>; unset hours (a firm shut today) keep it shut.</summary>
        public void Add(int siteId, OpeningHours hours)
        {
            if (!m_Sites.TryGetValue(siteId, out List<OpeningHours> list)) m_Sites[siteId] = list = new List<OpeningHours>(1);
            list.Add(hours);
        }

        /// <summary>
        /// Takes the sites from a list of firms: every active firm counts at
        /// its site, with its own hours (<see cref="Firm.Hours"/>), or as shut
        /// all day when an outage stops it (<see cref="Firm.WorkPermille"/> 0).
        /// </summary>
        public void Refresh(IReadOnlyList<Firm> firms)
        {
            m_Sites.Clear();
            if (firms == null) return;
            for (int i = 0; i < firms.Count; i++)
            {
                Firm f = firms[i];
                if (f == null || f.State != FirmState.Active) continue;
                Add(f.SiteId, f.WorkPermille > 0 ? f.Hours : default);
            }
        }

        /// <summary>
        /// Rebuilds from <paramref name="economy"/> when it is another economy,
        /// another calendar day or has another number of firms; true when it
        /// did. A null economy (before the first tick) empties it.
        /// </summary>
        public bool RefreshIfStale(EconomyWorld economy, long calendarMs)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            int count = economy?.Firms.Count ?? -1;
            if (ReferenceEquals(economy, m_Source) && day == m_Day && count == m_FirmCount) return false;
            Refresh(economy?.Firms);
            m_Source = economy;
            m_Day = day;
            m_FirmCount = count;
            return true;
        }

        /// <summary>
        /// How open the premises at <paramref name="siteId"/> are at a calendar
        /// time, 0 to 1 (the most open of the firms there); false when no
        /// firm works there.
        /// </summary>
        public bool TryOpenAmount(int siteId, long calendarMs, out float amount)
        {
            amount = 0f;
            if (!m_Sites.TryGetValue(siteId, out List<OpeningHours> list)) return false;
            for (int i = 0; i < list.Count && amount < 1f; i++)
            {
                amount = Math.Max(amount, Eased(list[i], calendarMs));
            }

            return true;
        }

        /// <summary>The premises' open amount, or <paramref name="fallback"/> when no firm works there.</summary>
        public float OpenAmount(int siteId, long calendarMs, float fallback) =>
            TryOpenAmount(siteId, calendarMs, out float amount) ? amount : fallback;

        /// <summary>
        /// How open a place with these hours is, 0 to 1, easing over
        /// <paramref name="easeMs"/> after each opening (0 up to 1) and each
        /// closing (1 down to 0). Hours change state only on whole minutes.
        /// </summary>
        public static float Eased(in OpeningHours hours, long calendarMs, long easeMs = EaseMs)
        {
            bool open = hours.IsOpenAt(calendarMs);
            if (easeMs <= 0) return open ? 1f : 0f;
            long minute = FloorDiv(calendarMs, GameCalendar.MsPerMinute) * GameCalendar.MsPerMinute;
            long since = calendarMs - minute;
            // Walk back minute by minute while the state was the same, up to the ease.
            for (long t = minute - GameCalendar.MsPerMinute; since < easeMs; t -= GameCalendar.MsPerMinute)
            {
                if (hours.IsOpenAt(t) != open) break;
                since += GameCalendar.MsPerMinute;
            }

            float f = Math.Min(1f, since / (float)easeMs);
            return open ? f : 1f - f;
        }

        static long FloorDiv(long a, long b)
        {
            long q = a / b;
            return (a % b != 0 && (a < 0) != (b < 0)) ? q - 1 : q;
        }
    }
}
