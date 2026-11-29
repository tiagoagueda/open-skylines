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

    /// <summary>Ready-made timetables a line can start from.</summary>
    public enum TimetablePreset : byte
    {
        Urban,
        Frequent,
        Suburban,
        Rural,
        /// <summary>Every 10 minutes by day and 30 at night, round the clock (issue #726).</summary>
        DayNight,
    }

    /// <summary>Which end of a service period an edit moves.</summary>
    public enum TimetableEdge : byte
    {
        Before,
        After,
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

        /// <summary>
        /// A frequent city line: every 5 minutes in the weekday peaks, 8
        /// between them, 15 in the evening, from 5:30 to midnight;
        /// every 8 to 15 minutes at weekends.
        /// </summary>
        public static Timetable Frequent()
        {
            var t = new Timetable();
            t.SetPeriods(ServiceDay.Weekday, new[]
            {
                new ServicePeriod(5 * 60 + 30, 7 * 60, 10 * 60),
                new ServicePeriod(7 * 60, 10 * 60, 5 * 60),
                new ServicePeriod(10 * 60, 16 * 60, 8 * 60),
                new ServicePeriod(16 * 60, 20 * 60, 5 * 60),
                new ServicePeriod(20 * 60, 24 * 60, 15 * 60),
            });
            t.SetPeriods(ServiceDay.Saturday, new[]
            {
                new ServicePeriod(6 * 60, 10 * 60, 12 * 60),
                new ServicePeriod(10 * 60, 20 * 60, 8 * 60),
                new ServicePeriod(20 * 60, 24 * 60, 15 * 60),
            });
            t.SetPeriods(ServiceDay.Sunday, new[]
            {
                new ServicePeriod(7 * 60, 21 * 60, 12 * 60),
                new ServicePeriod(21 * 60, 24 * 60, 15 * 60),
            });
            return t;
        }

        /// <summary>A suburban line: every 15 minutes in the weekday peaks, 30 otherwise, 6 to 23; hourly on Sundays.</summary>
        public static Timetable Suburban()
        {
            var t = new Timetable();
            t.SetPeriods(ServiceDay.Weekday, new[]
            {
                new ServicePeriod(6 * 60, 7 * 60, 30 * 60),
                new ServicePeriod(7 * 60, 10 * 60, 15 * 60),
                new ServicePeriod(10 * 60, 16 * 60, 30 * 60),
                new ServicePeriod(16 * 60, 20 * 60, 15 * 60),
                new ServicePeriod(20 * 60, 23 * 60, 30 * 60),
            });
            t.SetPeriods(ServiceDay.Saturday, new[] { new ServicePeriod(7 * 60, 22 * 60, 30 * 60) });
            t.SetPeriods(ServiceDay.Sunday, new[] { new ServicePeriod(8 * 60, 21 * 60, 60 * 60) });
            return t;
        }

        /// <summary>A rural or village line at published times: a bus an hour on weekdays from 7 to 20, every two hours on Saturdays, none on Sundays.</summary>
        public static Timetable Rural()
        {
            var t = new Timetable { Kind = TimetableKind.ClockFace };
            t.SetPeriods(ServiceDay.Weekday, new[] { new ServicePeriod(7 * 60, 20 * 60, 60 * 60) });
            t.SetPeriods(ServiceDay.Saturday, new[] { new ServicePeriod(8 * 60, 18 * 60, 120 * 60) });
            t.SetPeriods(ServiceDay.Sunday, Array.Empty<ServicePeriod>());
            return t;
        }

        /// <summary>The day of <see cref="DayAndNight"/>: from 7 to 20.</summary>
        public const int DayStartMinute = 7 * 60;
        public const int DayEndMinute = 20 * 60;

        /// <summary>
        /// Every 10 minutes by day (7 to 20) and every 30 at night, round the
        /// clock, the same every day (issue #726).
        /// </summary>
        public static Timetable DayAndNight()
        {
            var t = new Timetable();
            t.SetAllDays(new[]
            {
                new ServicePeriod(0, DayStartMinute, 30 * 60),
                new ServicePeriod(DayStartMinute, DayEndMinute, 10 * 60),
                new ServicePeriod(DayEndMinute, 24 * 60, 30 * 60),
            });
            return t;
        }

        /// <summary>The presets the lines panel offers, by name.</summary>
        public static Timetable Preset(TimetablePreset preset) => preset switch
        {
            TimetablePreset.Frequent => Frequent(),
            TimetablePreset.Suburban => Suburban(),
            TimetablePreset.Rural => Rural(),
            TimetablePreset.DayNight => DayAndNight(),
            _ => UrbanDefault(),
        };

        /// <summary>Headways a player steps through, seconds: the usual clock-face intervals.</summary>
        public static readonly int[] HeadwaySteps =
        {
            2 * 60, 3 * 60, 4 * 60, 5 * 60, 6 * 60, 7 * 60 + 30, 8 * 60, 10 * 60, 12 * 60, 15 * 60, 20 * 60, 30 * 60, 40 * 60, 60 * 60, 90 * 60, 120 * 60,
        };

        /// <summary>The next headway step from <paramref name="seconds"/>: shorter (more often) or longer; 0 (no service) is past the longest.</summary>
        public static int StepHeadway(int seconds, bool moreOften)
        {
            if (seconds <= 0)
            {
                return moreOften ? HeadwaySteps[HeadwaySteps.Length - 1] : 0;
            }

            if (moreOften)
            {
                for (int i = HeadwaySteps.Length - 1; i >= 0; i--)
                {
                    if (HeadwaySteps[i] < seconds) return HeadwaySteps[i];
                }

                return HeadwaySteps[0];
            }

            foreach (int step in HeadwaySteps)
            {
                if (step > seconds) return step;
            }

            return 0;
        }

        /// <summary>Changes one period's headway (0: no service then).</summary>
        public void SetHeadway(ServiceDay day, int index, int headwaySeconds)
        {
            List<ServicePeriod> list = m_Periods[(int)day];
            if (index < 0 || index >= list.Count || headwaySeconds < 0)
            {
                throw new ArgumentException("no such period");
            }

            ServicePeriod p = list[index];
            p.HeadwaySeconds = headwaySeconds;
            list[index] = p;
        }

        /// <summary>Splits a period of at least two hours in two at a whole hour near its middle; false when too short.</summary>
        public bool Split(ServiceDay day, int index)
        {
            List<ServicePeriod> list = m_Periods[(int)day];
            if (index < 0 || index >= list.Count)
            {
                return false;
            }

            ServicePeriod p = list[index];
            int at = (p.StartMinute + p.EndMinute) / 2 / 60 * 60;
            if (at <= p.StartMinute || at >= p.EndMinute)
            {
                at = (p.StartMinute + p.EndMinute) / 2;
            }

            if (at - p.StartMinute < 30 || p.EndMinute - at < 30)
            {
                return false;
            }

            list[index] = new ServicePeriod(p.StartMinute, at, p.HeadwaySeconds);
            list.Insert(index + 1, new ServicePeriod(at, p.EndMinute, p.HeadwaySeconds));
            return true;
        }

        /// <summary>Joins a period to the next one, keeping its own headway; false when it is the last or there is a gap between them.</summary>
        public bool MergeWithNext(ServiceDay day, int index)
        {
            List<ServicePeriod> list = m_Periods[(int)day];
            if (index < 0 || index + 1 >= list.Count || list[index].EndMinute != list[index + 1].StartMinute)
            {
                return false;
            }

            list[index] = new ServicePeriod(list[index].StartMinute, list[index + 1].EndMinute, list[index].HeadwaySeconds);
            list.RemoveAt(index + 1);
            return true;
        }

        /// <summary>
        /// Moves the boundary between a period and the next by
        /// <paramref name="minutes"/> (or the start of the first, or end of the last, with index -1 or Count-1 and <paramref name="edge"/>);
        /// false when a period would become shorter than 30 minutes or leave the service day.
        /// </summary>
        public bool MoveBoundary(ServiceDay day, int index, int minutes, TimetableEdge edge = TimetableEdge.After)
        {
            List<ServicePeriod> list = m_Periods[(int)day];
            if (index < 0 || index >= list.Count)
            {
                return false;
            }

            ServicePeriod p = list[index];
            if (edge == TimetableEdge.Before)
            {
                int start = p.StartMinute + minutes;
                bool joined = index > 0 && list[index - 1].EndMinute == p.StartMinute;
                if (start < 0 || p.EndMinute - start < 30 || (index > 0 && (joined ? start - list[index - 1].StartMinute < 30 : start < list[index - 1].EndMinute)))
                {
                    return false;
                }

                if (joined)
                {
                    list[index - 1] = new ServicePeriod(list[index - 1].StartMinute, start, list[index - 1].HeadwaySeconds);
                }

                list[index] = new ServicePeriod(start, p.EndMinute, p.HeadwaySeconds);
                return true;
            }

            int end = p.EndMinute + minutes;
            bool next = index + 1 < list.Count && list[index + 1].StartMinute == p.EndMinute;
            if (end > 24 * 60 || end - p.StartMinute < 30 || (index + 1 < list.Count && (next ? list[index + 1].EndMinute - end < 30 : end > list[index + 1].StartMinute)))
            {
                return false;
            }

            if (next)
            {
                list[index + 1] = new ServicePeriod(end, list[index + 1].EndMinute, list[index + 1].HeadwaySeconds);
            }

            list[index] = new ServicePeriod(p.StartMinute, end, p.HeadwaySeconds);
            return true;
        }

        /// <summary>Copies one day's periods to another.</summary>
        public void CopyDay(ServiceDay from, ServiceDay to) => m_Periods[(int)to] = new List<ServicePeriod>(m_Periods[(int)from]);

        /// <summary>Whether two timetables give the same service.</summary>
        public bool SameAs(Timetable other)
        {
            if (other == null || other.Kind != Kind)
            {
                return false;
            }

            for (int d = 0; d < 3; d++)
            {
                if (m_Periods[d].Count != other.m_Periods[d].Count)
                {
                    return false;
                }

                for (int i = 0; i < m_Periods[d].Count; i++)
                {
                    if (!m_Periods[d][i].Equals(other.m_Periods[d][i]))
                    {
                        return false;
                    }
                }
            }

            return true;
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
