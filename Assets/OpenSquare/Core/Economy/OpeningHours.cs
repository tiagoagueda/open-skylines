using System;
using OpenSquare.Core.Calendar;

namespace OpenSquare.Core.Economy
{
    /// <summary>
    /// When a firm is open: one opening and closing time and the days it
    /// opens. A firm that closes at or before the time it opens closes after
    /// midnight, on the next day (a bar open 21:00 to 04:00 on Friday is open
    /// until 04:00 on Saturday). Integer minutes only, no managed data, so
    /// the day planner's Burst jobs can use it.
    /// From content per industry (<c>hours = { open = 9, close = 20, days = "mon-sat" }</c>,
    /// see <see cref="GoodsContentReader"/>), else <see cref="For"/> its kind.
    /// Not saved: it follows from the industry and the firm's id.
    /// </summary>
    public struct OpeningHours : IEquatable<OpeningHours>
    {
        public const int MinutesPerDay = 24 * 60;

        /// <summary>Day masks: bit 0 is Monday ... bit 6 Sunday.</summary>
        public const byte EveryDay = 0x7F;
        public const byte Weekdays = 0x1F;
        public const byte MondayToSaturday = 0x3F;

        /// <summary>Minute of the day it opens, 0 to 1439.</summary>
        public short OpenMinute;

        /// <summary>Minute of the day it closes, 1 to 1440; at or before <see cref="OpenMinute"/> it closes after midnight.</summary>
        public short CloseMinute;

        /// <summary>Days it opens (bit 0 Monday ... bit 6 Sunday).</summary>
        public byte Days;

        public OpeningHours(int openMinute, int closeMinute, byte days)
        {
            if (openMinute < 0 || openMinute >= MinutesPerDay) throw new ArgumentOutOfRangeException(nameof(openMinute));
            if (closeMinute == 0) closeMinute = MinutesPerDay;
            if (closeMinute < 0 || closeMinute > MinutesPerDay) throw new ArgumentOutOfRangeException(nameof(closeMinute));
            if (closeMinute == openMinute) throw new ArgumentException("a firm cannot close when it opens");
            OpenMinute = (short)openMinute;
            CloseMinute = (short)closeMinute;
            Days = (byte)(days & EveryDay);
        }

        /// <summary>Open around the clock, every day (refineries, steel mills, fuel stations on motorways).</summary>
        public static OpeningHours Always => new OpeningHours(0, MinutesPerDay, EveryDay);

        /// <summary>Not set (a default struct): read as the hours of the industry's kind.</summary>
        public bool IsSet => CloseMinute != 0;

        public bool AlwaysOpen => Days == EveryDay && OpenMinute == 0 && CloseMinute == MinutesPerDay;

        /// <summary>Closes after midnight, on the day after it opened.</summary>
        public bool PastMidnight => CloseMinute <= OpenMinute;

        /// <summary>Minutes open on a day it opens.</summary>
        public int LengthMinutes => PastMidnight ? CloseMinute + MinutesPerDay - OpenMinute : CloseMinute - OpenMinute;

        /// <summary>A night venue: open after midnight, or until 23:00 or later.</summary>
        public bool Nightlife => !AlwaysOpen && (PastMidnight || CloseMinute >= 23 * 60);

        /// <summary>
        /// Typical hours of a kind of firm when its industry gives none: shops
        /// 09:00 to 20:00 Monday to Saturday, restaurants and salons 10:00 to
        /// 23:00 every day, offices and works 08:00 to 19:00 and 07:00 to 19:00
        /// on weekdays.
        /// </summary>
        public static OpeningHours For(IndustryKind kind) => kind switch
        {
            IndustryKind.Retail => new OpeningHours(9 * 60, 20 * 60, MondayToSaturday),
            IndustryKind.Service => new OpeningHours(10 * 60, 23 * 60, EveryDay),
            IndustryKind.Office => new OpeningHours(8 * 60, 19 * 60, Weekdays),
            _ => new OpeningHours(7 * 60, 19 * 60, Weekdays),
        };

        /// <summary>Monday = 0 ... Sunday = 6, of a day number (day 0, 1 January 1970, was a Thursday).</summary>
        public static int DayOfWeek(long day) => (int)(((day + 3) % 7 + 7) % 7);

        public bool OpensOn(int dayOfWeek) => (Days & (1 << (((dayOfWeek % 7) + 7) % 7))) != 0;

        /// <summary>Whether it is open at <paramref name="minuteOfDay"/> (0 to 1439) on that day of the week.</summary>
        public bool IsOpen(int dayOfWeek, int minuteOfDay) => IsOpen(dayOfWeek, dayOfWeek + 6, minuteOfDay);

        /// <summary>
        /// Whether it is open at <paramref name="minuteOfDay"/> on a day that
        /// is a <paramref name="dayOfWeek"/> and followed one that was a
        /// <paramref name="previousDayOfWeek"/> (a public holiday counts as a
        /// Sunday, so the two need not be neighbours in the week).
        /// </summary>
        public bool IsOpen(int dayOfWeek, int previousDayOfWeek, int minuteOfDay)
        {
            if (!IsSet) return false;
            if (!PastMidnight)
            {
                return OpensOn(dayOfWeek) && minuteOfDay >= OpenMinute && minuteOfDay < CloseMinute;
            }

            // Open from tonight's opening, or still open from last night's.
            return (OpensOn(dayOfWeek) && minuteOfDay >= OpenMinute) || (OpensOn(previousDayOfWeek) && minuteOfDay < CloseMinute);
        }

        /// <summary>Whether it is open at a calendar time (see <see cref="GameCalendar"/>).</summary>
        public bool IsOpenAt(long calendarMs)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            int minute = (int)((calendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            return IsOpen(EffectiveDayOfWeek(day), EffectiveDayOfWeek(day - 1), minute);
        }

        /// <summary>
        /// The weekday a day's hours follow: its own, or a Sunday's on a
        /// public holiday (issue #829, <c>PublicHolidayCalendar</c>).
        /// </summary>
        public static int EffectiveDayOfWeek(long day) =>
            day >= int.MinValue && day <= int.MaxValue && Core.People.PublicHolidayCalendar.Current.IsHoliday((int)day) ? 6 : DayOfWeek(day);

        /// <summary>
        /// These hours varied a little for one firm, so a street's shops don't
        /// all open and shut on the same minute: half an hour earlier, the
        /// same, or half an hour later, by the firm's id. Round-the-clock
        /// hours stay as they are.
        /// </summary>
        public OpeningHours VariedFor(int firmId)
        {
            if (!IsSet || AlwaysOpen) return this;
            int shift = ((int)(Mix((uint)firmId) % 3u) - 1) * 30;
            int open = OpenMinute + shift;
            int close = CloseMinute + shift;
            if (open < 0 || open >= MinutesPerDay || close <= 0 || close > MinutesPerDay) return this;
            return new OpeningHours(open, close, Days);
        }

        /// <summary>
        /// Minute of the day a worker's shift starts, from 0 to 1439, spread
        /// by person. Around the clock: three shifts (06:00, 14:00, 22:00).
        /// Where customers come in (<paramref name="customerFacing"/>): half an
        /// hour before opening, or, when the day is longer than one shift, a
        /// late shift that ends half an hour after closing. Elsewhere hours
        /// are flexible: from opening to an hour and a half after.
        /// </summary>
        public int ShiftStartMinute(long personId, bool customerFacing)
        {
            uint spread = Mix(unchecked((uint)personId ^ (uint)(personId >> 32)));
            if (!IsSet) return 8 * 60;
            if (AlwaysOpen) return 6 * 60 + (int)(spread % 3u) * 8 * 60;
            int start;
            if (!customerFacing)
            {
                start = OpenMinute + (int)(spread % 7u) * 15;
            }
            else if (LengthMinutes <= 9 * 60 || PastMidnight || spread % 2u == 0)
            {
                start = OpenMinute - (PastMidnight ? 60 : 30);
            }
            else
            {
                // 8 h 30 with the break, ending half an hour after closing.
                start = CloseMinute + 30 - 8 * 60 - 30;
            }

            return ((start % MinutesPerDay) + MinutesPerDay) % MinutesPerDay;
        }

        /// <summary>
        /// Reads a set of days: "daily", "weekdays", "weekends", a day
        /// ("sat"), a range ("mon-sat", "fri-sun", wrapping "sat-mon") or a
        /// comma list of those ("mon-thu,sat"). Three-letter English names.
        /// </summary>
        public static bool TryParseDays(string text, out byte days)
        {
            days = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim().ToLowerInvariant();
            if (s == "daily" || s == "every day") { days = EveryDay; return true; }
            if (s == "weekdays") { days = Weekdays; return true; }
            if (s == "weekends") { days = 0x60; return true; }
            foreach (string part in s.Split(','))
            {
                string[] ends = part.Trim().Split('-');
                if (ends.Length > 2) return false;
                int from = DayIndex(ends[0].Trim());
                int to = ends.Length == 2 ? DayIndex(ends[1].Trim()) : from;
                if (from < 0 || to < 0) return false;
                for (int d = from; ; d = (d + 1) % 7)
                {
                    days |= (byte)(1 << d);
                    if (d == to) break;
                }
            }

            return days != 0;
        }

        static readonly string[] s_DayNames = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };

        static int DayIndex(string name) => Array.IndexOf(s_DayNames, name);

        static uint Mix(uint x)
        {
            unchecked
            {
                x ^= x >> 16;
                x *= 0x7feb352du;
                x ^= x >> 15;
                x *= 0x846ca68bu;
                x ^= x >> 16;
                return x;
            }
        }

        public bool Equals(OpeningHours other) => OpenMinute == other.OpenMinute && CloseMinute == other.CloseMinute && Days == other.Days;
        public override bool Equals(object obj) => obj is OpeningHours o && Equals(o);
        public override int GetHashCode() => (OpenMinute * 1441 + CloseMinute) * 128 + Days;

        /// <summary>"09:00-20:00 mon,tue,wed,thu,fri,sat", for logs and tests.</summary>
        public override string ToString()
        {
            if (!IsSet) return "unset";
            var names = new System.Collections.Generic.List<string>();
            for (int d = 0; d < 7; d++)
            {
                if (OpensOn(d)) names.Add(s_DayNames[d]);
            }

            return $"{OpenMinute / 60:00}:{OpenMinute % 60:00}-{CloseMinute / 60:00}:{CloseMinute % 60:00} {string.Join(",", names)}";
        }
    }
}
