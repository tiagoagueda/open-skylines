using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// One kind of event a sports venue holds (issue #295): a home match, a
    /// tournament, a swimming gala, a concert. Data on a <see cref="ServiceType"/>
    /// (its <c>events</c> table, read by <see cref="ServiceContentReader"/>).
    /// Held on set weekdays, every so many weeks, in its season, at a set time;
    /// people of the city come to it as trips (crowds and traffic), fans from
    /// outside fill a share of the seats, tickets and the day's running cost
    /// go on the budget. See docs/design/SERVICES.md, "Sports venues and events".
    /// </summary>
    public sealed class SportsEventSpec
    {
        /// <summary>A short name for the kind of event ("match", "gala", "concert"); lower case, as an effect key.</summary>
        public string Kind = "match";

        /// <summary>English, translated when shown ("Home match").</summary>
        public string Name = "Match";

        /// <summary>Weekdays it may fall on: bit 0 Monday ... bit 6 Sunday.</summary>
        public int DaysMask = 1 << 5;

        /// <summary>Held in one week of this many (2: every other week). Venues are staggered by their id.</summary>
        public int EveryWeeks = 1;

        /// <summary>Kick-off, minutes after midnight.</summary>
        public int StartMinute = 15 * 60;

        /// <summary>How long it lasts, minutes: the crowd goes home after.</summary>
        public int DurationMinutes = 120;

        /// <summary>Spectators it holds at most.</summary>
        public int Seats;

        /// <summary>Thousandths of the residents in its catchment (aged 12 and over) who want to go to each one.</summary>
        public int DrawPermille = 20;

        /// <summary>Per cent of the seats taken by fans from outside the city (tickets only: no trips yet).</summary>
        public int VisitorsPercent;

        /// <summary>Price of a ticket, in cents.</summary>
        public long TicketCents;

        /// <summary>The city's cost of putting it on, in cents: stewards, policing, cleaning, floodlights.</summary>
        public long CostCents;

        /// <summary>First and last month of the season, 1 to 12 (a season may run over the new year); 0 and 0 for all year.</summary>
        public int SeasonFrom;
        public int SeasonTo;

        /// <summary>Open air: bad weather keeps some of the crowd at home.</summary>
        public bool Outdoor;

        /// <summary>How far its fans come from, metres in a straight line; 0 for the whole city.</summary>
        public int CatchmentMetres;

        /// <summary>Null when sound, else why not (for content authors, not translated).</summary>
        public string Check(string serviceId)
        {
            string at = $"service '{serviceId}': event '{Kind}'";
            if (!ServiceEffects.IsValidKey(Kind)) return $"{at}: kind must be lower case letters, digits, '_' or '-'";
            if ((DaysMask & 0x7F) == 0 || (DaysMask & ~0x7F) != 0) return $"{at}: needs at least one weekday";
            if (EveryWeeks < 1 || EveryWeeks > 52) return $"{at}: every must be 1 to 52 weeks";
            if (StartMinute < 0 || StartMinute >= 24 * 60) return $"{at}: start must be 00:00 to 23:59";
            if (DurationMinutes < 15 || DurationMinutes > 12 * 60) return $"{at}: duration must be 15 minutes to 12 hours";
            if (StartMinute + DurationMinutes > DayPlannerLatestEnd) return $"{at}: must end by 02:00";
            if (Seats < 1 || Seats > 200_000) return $"{at}: seats must be 1 to 200 000";
            if (DrawPermille < 0 || DrawPermille > 1000) return $"{at}: draw must be 0 to 1000 per thousand";
            if (VisitorsPercent < 0 || VisitorsPercent > 100) return $"{at}: visitors must be 0 to 100 %";
            if (TicketCents < 0 || CostCents < 0) return $"{at}: amounts must not be negative";
            if (SeasonFrom < 0 || SeasonFrom > 12 || SeasonTo < 0 || SeasonTo > 12 || (SeasonFrom == 0) != (SeasonTo == 0))
                return $"{at}: season must be two months, 1 to 12, or none";
            if (CatchmentMetres < 0 || CatchmentMetres > 200_000) return $"{at}: catchment must be 0 to 200 km";
            return null;
        }

        /// <summary>Latest an event may end, minutes from the start of its day (the trips home leave then): 02:00 the next night.</summary>
        public const int DayPlannerLatestEnd = 26 * 60;
    }

    /// <summary>How many came to one event: residents (who travel) and visitors from outside.</summary>
    public readonly struct SportsAttendance
    {
        public readonly int Residents;
        public readonly int Visitors;

        public SportsAttendance(int residents, int visitors)
        {
            Residents = residents;
            Visitors = visitors;
        }

        public int Total => Residents + Visitors;
    }

    /// <summary>
    /// The rules of sports events (issue #295), pure and integer, so every
    /// machine holds the same events with the same crowds: when an event is
    /// held, how many come, who of the city comes, and when they travel.
    /// </summary>
    public static class SportsEvents
    {
        /// <summary>Youngest who go to events (with their family or friends).</summary>
        public const int MinAge = 12;

        /// <summary>Monday = 0 ... Sunday = 6. Day 0 (1 January 1970) was a Thursday (as <c>DayPlanner.DayOfWeek</c>).</summary>
        public static int DayOfWeek(int day) => (int)(((long)day + 3) % 7 + 7) % 7;

        /// <summary>Weeks since the Monday before day 0: the same for every day of a Monday-to-Sunday week.</summary>
        public static int WeekOf(int day) => (int)GameCalendar.FloorDiv((long)day + 3, 7);

        /// <summary>Whether <paramref name="month"/> (1 to 12) is in the spec's season.</summary>
        public static bool InSeason(SportsEventSpec spec, int month)
        {
            if (spec.SeasonFrom == 0) return true;
            return spec.SeasonFrom <= spec.SeasonTo
                ? month >= spec.SeasonFrom && month <= spec.SeasonTo
                : month >= spec.SeasonFrom || month <= spec.SeasonTo;
        }

        /// <summary>
        /// Whether venue <paramref name="venueId"/>, built on <paramref name="builtDay"/>,
        /// holds an event of <paramref name="spec"/> on <paramref name="day"/>:
        /// one of its weekdays, in its season, in the venue's week of every
        /// <see cref="SportsEventSpec.EveryWeeks"/> (staggered by the id, so two
        /// stadiums take turns), and not on the day it was built.
        /// </summary>
        public static bool IsHeld(SportsEventSpec spec, int venueId, int builtDay, int day)
        {
            if (spec == null || day <= builtDay) return false;
            if ((spec.DaysMask & (1 << DayOfWeek(day))) == 0) return false;
            if (spec.EveryWeeks > 1 && (int)(((long)WeekOf(day) - venueId) % spec.EveryWeeks + spec.EveryWeeks) % spec.EveryWeeks != 0) return false;
            GameCalendar.CivilFromDays(day, out _, out int month, out _);
            return InSeason(spec, month);
        }

        /// <summary>The next day after <paramref name="today"/> (up to a year on) an event of <paramref name="spec"/> is held at the venue, or -1.</summary>
        public static int NextDay(SportsEventSpec spec, int venueId, int builtDay, int today)
        {
            for (int d = today + 1; d <= today + 366; d++)
            {
                if (IsHeld(spec, venueId, builtDay, d)) return d;
            }

            return -1;
        }

        /// <summary>
        /// How many come: of the <paramref name="interested"/> residents in the
        /// catchment, the spec's draw (thousandths), cut by the weather for open
        /// air events (<paramref name="weatherPercent"/>: <c>WeatherEffects.LeisureTripPercent</c>,
        /// half of whose cut keeps fans home) and by the venue's staffing; fans
        /// from outside take their share of the seats; all within the seats,
        /// residents first.
        /// </summary>
        public static SportsAttendance Attendance(SportsEventSpec spec, int interested, int staffingBp, int weatherPercent = 100)
        {
            if (spec == null || interested < 0) return default;
            long residents = (long)interested * spec.DrawPermille / 1000;
            if (spec.Outdoor) residents = residents * (100 + Math.Max(0, Math.Min(100, weatherPercent))) / 200;
            int staffing = Math.Max(0, Math.Min(10_000, staffingBp));
            long seats = (long)spec.Seats * staffing / 10_000;
            long visitors = seats * spec.VisitorsPercent / 100;
            if (spec.Outdoor) visitors = visitors * (100 + Math.Max(0, Math.Min(100, weatherPercent))) / 200;
            residents = Math.Min(residents, seats);
            visitors = Math.Min(visitors, seats - residents);
            return new SportsAttendance((int)residents, (int)visitors);
        }

        /// <summary>A well-mixed 64-bit key for one person at one event (SplitMix64 of the inputs).</summary>
        public static ulong Draw(uint worldSeed, int venueId, int day, int specIndex, ulong personId)
        {
            ulong x = Mix(((ulong)worldSeed << 32) ^ (uint)venueId);
            x = Mix(x ^ ((ulong)(uint)day << 16) ^ (uint)specIndex);
            return Mix(x ^ personId);
        }

        static ulong Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>
        /// Who of the city goes: the <paramref name="count"/> candidates with the
        /// lowest draws (<see cref="Draw"/>; ties by id), returned in id order.
        /// The same candidates always give the same crowd, whatever order they
        /// come in.
        /// </summary>
        public static List<ulong> Choose(IReadOnlyList<ulong> candidates, int count, uint worldSeed, int venueId, int day, int specIndex)
        {
            var result = new List<ulong>();
            if (candidates == null || count <= 0) return result;
            var keyed = new List<(ulong draw, ulong id)>(candidates.Count);
            foreach (ulong id in candidates) keyed.Add((Draw(worldSeed, venueId, day, specIndex, id), id));
            keyed.Sort((a, b) => a.draw != b.draw ? a.draw.CompareTo(b.draw) : a.id.CompareTo(b.id));
            for (int i = 0; i < keyed.Count && i < count; i++) result.Add(keyed[i].id);
            result.Sort();
            return result;
        }

        /// <summary>
        /// Whether a sampled trip is made for this person (at faster paces one
        /// attendee in <paramref name="sampleEvery"/> travels, standing for that
        /// many, as <c>TripSampling</c> does for every other trip).
        /// </summary>
        public static bool Sampled(ulong draw, int sampleEvery) => sampleEvery <= 1 || (draw >> 40) % (ulong)sampleEvery == 0;

        /// <summary>
        /// When a fan leaves home, minutes from the start of the day: the
        /// travel time and 15 to 44 minutes early (spread by the draw), never
        /// before 06:00.
        /// </summary>
        public static int LeaveMinute(SportsEventSpec spec, int travelSeconds, ulong draw) =>
            Math.Max(6 * 60, spec.StartMinute - (travelSeconds + 59) / 60 - 15 - (int)(draw % 30));

        /// <summary>When a fan sets off home: at the final whistle, up to 24 minutes later.</summary>
        public static int BackMinute(SportsEventSpec spec, ulong draw) =>
            spec.StartMinute + spec.DurationMinutes + (int)((draw >> 8) % 25);
    }

    /// <summary>One event held: when, where, what, the crowd and the money.</summary>
    public struct SportsEventRecord
    {
        public int Day;
        public int VenueId;

        /// <summary>The venue's service type id and the event's kind and name.</summary>
        public string TypeId;
        public string Kind;
        public string Name;
        public int StartMinute;
        public int Residents;
        public int Visitors;

        /// <summary>Resident attendees' trips actually sent to traffic (the sample at faster paces).</summary>
        public int Trips;
        public long TicketCents;
        public long CostCents;

        public int Attendance => Residents + Visitors;
        public long NetCents => TicketCents - CostCents;
    }

    /// <summary>One venue's totals.</summary>
    public struct SportsVenueTotals
    {
        public int Events;
        public long Attendance;
        public long TicketCents;
        public long CostCents;
    }

    /// <summary>
    /// The events held so far: city totals, totals per venue and the latest
    /// events (for the inspector and the advisers). Saved (<c>services.events</c>).
    /// </summary>
    public sealed class SportsEventLog
    {
        /// <summary>Latest events kept.</summary>
        public const int RecentCount = 32;

        readonly List<SportsEventRecord> m_Recent = new List<SportsEventRecord>();
        readonly SortedDictionary<int, SportsVenueTotals> m_Venues = new SortedDictionary<int, SportsVenueTotals>();

        public int Events { get; private set; }
        public long Attendance { get; private set; }
        public long TicketCents { get; private set; }
        public long CostCents { get; private set; }

        /// <summary>Last day events were run for (so a loaded game does not hold the same day twice); int.MinValue for none.</summary>
        public int LastDay { get; set; } = int.MinValue;

        /// <summary>Oldest first.</summary>
        public IReadOnlyList<SportsEventRecord> Recent => m_Recent;

        public IEnumerable<KeyValuePair<int, SportsVenueTotals>> Venues => m_Venues;

        public SportsVenueTotals Of(int venueId) => m_Venues.TryGetValue(venueId, out SportsVenueTotals t) ? t : default;

        /// <summary>The venue's latest event, if it held one among the recent ones.</summary>
        public bool TryLast(int venueId, out SportsEventRecord record)
        {
            for (int i = m_Recent.Count - 1; i >= 0; i--)
            {
                if (m_Recent[i].VenueId != venueId) continue;
                record = m_Recent[i];
                return true;
            }

            record = default;
            return false;
        }

        public void Add(SportsEventRecord r)
        {
            Events++;
            Attendance += r.Attendance;
            TicketCents += r.TicketCents;
            CostCents += r.CostCents;
            SportsVenueTotals t = Of(r.VenueId);
            t.Events++;
            t.Attendance += r.Attendance;
            t.TicketCents += r.TicketCents;
            t.CostCents += r.CostCents;
            m_Venues[r.VenueId] = t;
            m_Recent.Add(r);
            if (m_Recent.Count > RecentCount) m_Recent.RemoveAt(0);
        }

        /// <summary>Forgets a venue's totals (it was pulled down); its past events stay in <see cref="Recent"/>.</summary>
        public void Forget(int venueId) => m_Venues.Remove(venueId);

        public const int FormatVersion = 1;

        public void Write(BinaryWriter o)
        {
            o.Write(FormatVersion);
            o.Write(LastDay);
            o.Write(Events);
            o.Write(Attendance);
            o.Write(TicketCents);
            o.Write(CostCents);
            o.Write(m_Venues.Count);
            foreach (KeyValuePair<int, SportsVenueTotals> kv in m_Venues)
            {
                o.Write(kv.Key);
                o.Write(kv.Value.Events);
                o.Write(kv.Value.Attendance);
                o.Write(kv.Value.TicketCents);
                o.Write(kv.Value.CostCents);
            }

            o.Write(m_Recent.Count);
            foreach (SportsEventRecord r in m_Recent)
            {
                o.Write(r.Day);
                o.Write(r.VenueId);
                o.Write(r.TypeId ?? string.Empty);
                o.Write(r.Kind ?? string.Empty);
                o.Write(r.Name ?? string.Empty);
                o.Write(r.StartMinute);
                o.Write(r.Residents);
                o.Write(r.Visitors);
                o.Write(r.Trips);
                o.Write(r.TicketCents);
                o.Write(r.CostCents);
            }
        }

        public static SportsEventLog Read(BinaryReader i)
        {
            int version = i.ReadInt32();
            if (version < 1 || version > FormatVersion) throw new InvalidDataException($"sports events format {version} is newer than this game reads");
            var log = new SportsEventLog
            {
                LastDay = i.ReadInt32(),
                Events = i.ReadInt32(),
                Attendance = i.ReadInt64(),
                TicketCents = i.ReadInt64(),
                CostCents = i.ReadInt64(),
            };
            int venues = i.ReadInt32();
            for (int k = 0; k < venues; k++)
            {
                int id = i.ReadInt32();
                log.m_Venues[id] = new SportsVenueTotals
                {
                    Events = i.ReadInt32(),
                    Attendance = i.ReadInt64(),
                    TicketCents = i.ReadInt64(),
                    CostCents = i.ReadInt64(),
                };
            }

            int recent = i.ReadInt32();
            for (int k = 0; k < recent; k++)
            {
                log.m_Recent.Add(new SportsEventRecord
                {
                    Day = i.ReadInt32(),
                    VenueId = i.ReadInt32(),
                    TypeId = i.ReadString(),
                    Kind = i.ReadString(),
                    Name = i.ReadString(),
                    StartMinute = i.ReadInt32(),
                    Residents = i.ReadInt32(),
                    Visitors = i.ReadInt32(),
                    Trips = i.ReadInt32(),
                    TicketCents = i.ReadInt64(),
                    CostCents = i.ReadInt64(),
                });
            }

            return log;
        }
    }
}
