using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>Which timetable applies on a day.</summary>
    public enum ServiceDay : byte
    {
        Weekday,
        Saturday,
        /// <summary>Sundays and public holidays.</summary>
        Sunday,
    }

    /// <summary>How departures are kept.</summary>
    public enum TimetableKind : byte
    {
        /// <summary>
        /// Every N minutes: vehicles leave the terminus at the headway and are
        /// held at timing stops to keep it even (frequent urban lines).
        /// </summary>
        Headway,

        /// <summary>
        /// At published times: vehicles leave at the clock-face minutes and
        /// wait at the terminus when early (rural, coach and railway lines).
        /// </summary>
        ClockFace,
    }

    /// <summary>A stretch of the day with one headway.</summary>
    public struct ServicePeriod : IEquatable<ServicePeriod>
    {
        /// <summary>Minutes after midnight, start inclusive, end exclusive (up to 1 440, or later for service past midnight).</summary>
        public int StartMinute;
        public int EndMinute;

        /// <summary>Seconds between departures; 0 means no service.</summary>
        public int HeadwaySeconds;

        public ServicePeriod(int startMinute, int endMinute, int headwaySeconds)
        {
            StartMinute = startMinute;
            EndMinute = endMinute;
            HeadwaySeconds = headwaySeconds;
        }

        public bool Contains(int minute) => minute >= StartMinute && minute < EndMinute;

        public bool Equals(ServicePeriod o) => StartMinute == o.StartMinute && EndMinute == o.EndMinute && HeadwaySeconds == o.HeadwaySeconds;
        public override bool Equals(object obj) => obj is ServicePeriod o && Equals(o);
        public override int GetHashCode() => (StartMinute * 397) ^ (EndMinute * 31) ^ HeadwaySeconds;
    }

    /// <summary>
    /// When a line runs and how often, for each kind of day. The service day
    /// follows the calendar clock (the morning peak is at 8 in the morning
    /// whatever the pace); headways are in seconds of the movement clock,
    /// which is the one the vehicles move by. See docs/TRANSIT.md.
    /// </summary>
    public sealed class Timetable
    {
        public TimetableKind Kind = TimetableKind.Headway;

        readonly List<ServicePeriod>[] m_Periods = { new List<ServicePeriod>(), new List<ServicePeriod>(), new List<ServicePeriod>() };

        public IReadOnlyList<ServicePeriod> Periods(ServiceDay day) => m_Periods[(int)day];

        /// <summary>Replaces a day's periods. They are sorted, and must not overlap.</summary>
        public void SetPeriods(ServiceDay day, IEnumerable<ServicePeriod> periods)
        {
            var list = new List<ServicePeriod>(periods);
            list.Sort((a, b) => a.StartMinute.CompareTo(b.StartMinute));
            for (int i = 0; i < list.Count; i++)
            {
                ServicePeriod p = list[i];
                if (p.EndMinute <= p.StartMinute || p.StartMinute < 0 || p.EndMinute > 30 * 60 || p.HeadwaySeconds < 0)
                {
                    throw new ArgumentException($"bad service period {p.StartMinute}-{p.EndMinute}");
                }

                if (i > 0 && list[i - 1].EndMinute > p.StartMinute)
                {
                    throw new ArgumentException("service periods overlap");
                }
            }

            m_Periods[(int)day] = list;
        }

        /// <summary>Same periods every day.</summary>
        public void SetAllDays(IEnumerable<ServicePeriod> periods)
        {
            var list = new List<ServicePeriod>(periods);
            SetPeriods(ServiceDay.Weekday, list);
            SetPeriods(ServiceDay.Saturday, list);
            SetPeriods(ServiceDay.Sunday, list);
        }

        /// <summary>Headway at a minute of a service day, seconds; 0 when the line does not run.</summary>
        public int HeadwayAt(ServiceDay day, int minute)
        {
            foreach (ServicePeriod p in m_Periods[(int)day])
            {
                if (p.Contains(minute))
                {
                    return p.HeadwaySeconds;
                }
            }

            // Service after midnight belongs to the day before (a night bus at 00:30 runs on Friday's timetable).
            return 0;
        }

        /// <summary>The shortest headway of any day: the peak the fleet must be sized for; 0 when the line never runs.</summary>
        public int PeakHeadwaySeconds
        {
            get
            {
                int best = 0;
                foreach (List<ServicePeriod> day in m_Periods)
                {
                    foreach (ServicePeriod p in day)
                    {
                        if (p.HeadwaySeconds > 0 && (best == 0 || p.HeadwaySeconds < best))
                        {
                            best = p.HeadwaySeconds;
                        }
                    }
                }

                return best;
            }
        }

        /// <summary>Departures from the first stop over a service day, as calendar minutes (clock-face times).</summary>
        public List<int> DepartureMinutes(ServiceDay day)
        {
            var list = new List<int>();
            foreach (ServicePeriod p in m_Periods[(int)day])
            {
                if (p.HeadwaySeconds <= 0)
                {
                    continue;
                }

                for (int s = p.StartMinute * 60; s < p.EndMinute * 60; s += p.HeadwaySeconds)
                {
                    list.Add(s / 60);
                }
            }

            return list;
        }

        public Timetable Clone()
        {
            var t = new Timetable { Kind = Kind };
            for (int d = 0; d < 3; d++)
            {
                t.m_Periods[d] = new List<ServicePeriod>(m_Periods[d]);
            }

            return t;
        }

        /// <summary>
        /// A typical European city bus line: from 6 in the morning to midnight,
        /// every 8 minutes in the peaks (7-10, 16-20), 12 minutes between them
        /// and 20 in the evening; every 12 to 20 minutes on Saturdays and 20 to
        /// 30 on Sundays.
        /// </summary>
        public static Timetable UrbanDefault()
        {
            var t = new Timetable();
            t.SetPeriods(ServiceDay.Weekday, new[]
            {
                new ServicePeriod(6 * 60, 7 * 60, 15 * 60),
                new ServicePeriod(7 * 60, 10 * 60, 8 * 60),
                new ServicePeriod(10 * 60, 16 * 60, 12 * 60),
                new ServicePeriod(16 * 60, 20 * 60, 8 * 60),
                new ServicePeriod(20 * 60, 24 * 60, 20 * 60),
            });
            t.SetPeriods(ServiceDay.Saturday, new[]
            {
                new ServicePeriod(6 * 60 + 30, 10 * 60, 20 * 60),
                new ServicePeriod(10 * 60, 20 * 60, 12 * 60),
                new ServicePeriod(20 * 60, 24 * 60, 20 * 60),
            });
            t.SetPeriods(ServiceDay.Sunday, new[]
            {
                new ServicePeriod(7 * 60, 10 * 60, 30 * 60),
                new ServicePeriod(10 * 60, 21 * 60, 20 * 60),
                new ServicePeriod(21 * 60, 24 * 60, 30 * 60),
            });
            return t;
        }

        /// <summary>The same headway all day, every day, from 6 to midnight.</summary>
        public static Timetable Every(int headwaySeconds)
        {
            var t = new Timetable();
            t.SetAllDays(new[] { new ServicePeriod(6 * 60, 24 * 60, headwaySeconds) });
            return t;
        }

        /// <summary>Monday to Friday are weekdays; day 0 (1 January 1970) was a Thursday.</summary>
        public static ServiceDay DayOf(int day, bool publicHoliday = false)
        {
            if (publicHoliday)
            {
                return ServiceDay.Sunday;
            }

            int dow = (int)((((long)day + 3) % 7 + 7) % 7);
            return dow < 5 ? ServiceDay.Weekday : dow == 5 ? ServiceDay.Saturday : ServiceDay.Sunday;
        }
    }
}
