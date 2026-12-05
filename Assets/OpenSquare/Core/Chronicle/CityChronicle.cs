using System;
using System.Collections.Generic;
using System.IO;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Politics.Policies;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Setup;

namespace OpenSquare.Core.Chronicle
{
    /// <summary>What happened, in a <see cref="ChronicleEvent"/>.</summary>
    public enum ChronicleKind : byte
    {
        Election,
        Disaster,
        PolicyEnacted,
        PolicyChanged,
        PolicyRepealed,
        BigBuild,

        /// <summary>A big build that took time to build has opened (issue #762).</summary>
        Opening,
    }

    /// <summary>
    /// A big project waiting for its opening ceremony (issue #762): paid for,
    /// and opening once it is built.
    /// </summary>
    public sealed class ProjectOpening
    {
        /// <summary>The calendar time it was paid for, which is when its road works started.</summary>
        public long PaidMs;

        /// <summary>The project's tag ("roads", "services"...).</summary>
        public string Tag = string.Empty;

        /// <summary>What it is, English, translated when shown ("Primary school"); empty when only the tag is known.</summary>
        public string Name = string.Empty;

        /// <summary>Where it is, world metres; NaN when nowhere in particular.</summary>
        public float X = float.NaN, Z = float.NaN;

        public bool HasPlace => !float.IsNaN(X) && !float.IsNaN(Z);

        /// <summary>What opens, in English (the project's name, else its tag's words).</summary>
        public string EnglishTitle => Name.Length > 0 ? Name : ChronicleEvent.EnglishProjectName(Tag);

        /// <summary>What opens, in the player's language.</summary>
        public string Title() => NameUnits.Shown(EnglishTitle);
    }

    /// <summary>One thing worth marking on a chart or telling in the year in review.</summary>
    public struct ChronicleEvent
    {
        public long CalendarMs;
        public ChronicleKind Kind;

        /// <summary>
        /// English, translated when shown: the winning party, the disaster's or
        /// the policy's name; for a big build, the project's tag ("roads").
        /// </summary>
        public string Name;

        /// <summary>The district a policy is in (the players' own name, not translated); empty for the whole town.</summary>
        public string Place;

        /// <summary>A big build's cost in cents; an election's turnout in thousandths.</summary>
        public long Amount;

        /// <summary>The event as a line of text, in the player's language.</summary>
        public readonly string Describe()
        {
            switch (Kind)
            {
                case ChronicleKind.Election:
                    return Translations.T("Election: {0} won the mayor's office (turnout {1})", Translations.T(Name), DisplayUnits.Permille((int)Amount));
                case ChronicleKind.Disaster:
                    return Translations.T("Disaster: {0}", Translations.T(Name));
                case ChronicleKind.PolicyEnacted:
                    return Place.Length == 0 ? Translations.T("Policy in force: {0}", Translations.T(Name))
                        : Translations.T("Policy in force in {1}: {0}", Translations.T(Name), Place);
                case ChronicleKind.PolicyChanged:
                    return Place.Length == 0 ? Translations.T("Policy changed: {0}", Translations.T(Name))
                        : Translations.T("Policy changed in {1}: {0}", Translations.T(Name), Place);
                case ChronicleKind.PolicyRepealed:
                    return Place.Length == 0 ? Translations.T("Policy repealed: {0}", Translations.T(Name))
                        : Translations.T("Policy repealed in {1}: {0}", Translations.T(Name), Place);
                case ChronicleKind.Opening:
                    return Translations.T("Opening ceremony: {0}", ProjectName(Name));
                default:
                    return Translations.T("Big build: {0} ({1})", ProjectName(Name), DisplayUnits.Money(Amount / 100.0));
            }
        }

        /// <summary>The English words for a project's tag; anything else (a project's own name) as it is.</summary>
        internal static string EnglishProjectName(string tag)
        {
            switch (tag)
            {
                case "roads": return Translations.Mark("roads and tracks");
                case "transport": return Translations.Mark("transport");
                case "utilities": return Translations.Mark("utilities");
                case "services": return Translations.Mark("a service building");
                case "social_housing": return Translations.Mark("social housing");
                default: return tag;
            }
        }

        static string ProjectName(string tag) => NameUnits.Shown(EnglishProjectName(tag));
    }

    /// <summary>
    /// The city's chronicle (issues #672 and #655): the elections, disasters,
    /// policies and big builds, in time order, and what the year in review
    /// needs (the figures at the start of the year, the last review). It only
    /// watches the simulation: nothing in it reads this back. Unity-free;
    /// <c>ChronicleSystem</c> feeds it.
    /// </summary>
    public sealed class CityChronicle
    {
        /// <summary>The most events kept; the oldest go first.</summary>
        public const int MaxEvents = 2000;

        /// <summary>A project is a big build from this share of the ruleset's starting cash (basis points), so it follows the currency.</summary>
        public const long BigBuildBp = 500;

        /// <summary>The starting cash assumed when the rules give none, cents.</summary>
        public const long FallbackStartingCashCents = 10_000_000_00;

        /// <summary>The layout <see cref="Write"/> writes (the save section's version).</summary>
        public const int Layout = 3;

        /// <summary>The most past reviews kept besides the last.</summary>
        public const int MaxPastReviews = 50;

        /// <summary>The most openings that wait at once; the oldest go without a ceremony.</summary>
        public const int MaxWaitingOpenings = 32;

        const int MaxTracked = 1 << 16;

        readonly List<ChronicleEvent> m_Events = new List<ChronicleEvent>();
        readonly List<ProjectOpening> m_Waiting = new List<ProjectOpening>();

        /// <summary>The big projects waiting for their opening ceremony, oldest first (issue #762).</summary>
        public IReadOnlyList<ProjectOpening> WaitingOpenings => m_Waiting;

        // The policies in force when last looked, "id@district" to value and names, so a change is told once.
        readonly SortedDictionary<string, (int value, string name, string place)> m_Policies =
            new SortedDictionary<string, (int, string, string)>(StringComparer.Ordinal);

        readonly SortedSet<int> m_Disasters = new SortedSet<int>();
        long m_LastElectionDay = long.MinValue;

        /// <summary>The figures at the start of the running year (or of the record); Year 0 before the first look.</summary>
        public YearFigures YearStart { get; private set; }

        /// <summary>The review of the last year that ended, or null.</summary>
        public YearReview LastReview { get; set; }

        readonly List<YearReview> m_Past = new List<YearReview>();

        /// <summary>The reviews of the years before the last one, oldest first (issue #828).</summary>
        public IReadOnlyList<YearReview> PastReviews => m_Past;

        /// <summary>Keeps a review that has just been written as the last, the one before it going to the past reviews.</summary>
        public void RecordReview(YearReview review)
        {
            if (review == null) return;
            if (LastReview != null && LastReview.Year != review.Year)
            {
                m_Past.Add(LastReview);
                if (m_Past.Count > MaxPastReviews) m_Past.RemoveAt(0);
            }

            LastReview = review;
        }

        /// <summary>The review of a year, the last or a past one; null when there is none.</summary>
        public YearReview ReviewOf(int year)
        {
            if (LastReview != null && LastReview.Year == year) return LastReview;
            foreach (YearReview r in m_Past)
            {
                if (r.Year == year) return r;
            }

            return null;
        }

        /// <summary>The municipality this machine's chronicle is of (-1 before the first look).</summary>
        public int Municipality { get; set; } = -1;

        /// <summary>Goes up when events come or go, so a chart knows to draw again.</summary>
        public uint Revision { get; private set; }

        /// <summary>Oldest first.</summary>
        public IReadOnlyList<ChronicleEvent> Events => m_Events;

        public static long BigBuildFromCents(long startingCashCents) =>
            (startingCashCents > 0 ? startingCashCents : FallbackStartingCashCents) / 10_000 * BigBuildBp;

        public void Clear()
        {
            m_Events.Clear();
            m_Waiting.Clear();
            m_Policies.Clear();
            m_Disasters.Clear();
            m_LastElectionDay = long.MinValue;
            YearStart = default;
            LastReview = null;
            m_Past.Clear();
            Municipality = -1;
            Revision++;
        }

        void Add(long calendarMs, ChronicleKind kind, string name, string place = null, long amount = 0)
        {
            var e = new ChronicleEvent { CalendarMs = calendarMs, Kind = kind, Name = name ?? string.Empty, Place = place ?? string.Empty, Amount = amount };
            int at = m_Events.Count;
            while (at > 0 && m_Events[at - 1].CalendarMs > calendarMs) at--;
            m_Events.Insert(at, e);
            if (m_Events.Count > MaxEvents) m_Events.RemoveAt(0);
            Revision++;
        }

        /// <summary>
        /// A project paid for: kept when it is a big build, which then waits
        /// for its opening ceremony (one for all the payments of one project:
        /// the same tag and name at the same moment).
        /// </summary>
        public void ObserveProject(long calendarMs, string tag, long costCents, long startingCashCents,
            string name = null, float x = float.NaN, float z = float.NaN)
        {
            if (costCents < Math.Max(1, BigBuildFromCents(startingCashCents))) return;
            Add(calendarMs, ChronicleKind.BigBuild, tag, null, costCents);

            name ??= string.Empty;
            foreach (ProjectOpening o in m_Waiting)
            {
                if (o.PaidMs == calendarMs && o.Tag == (tag ?? string.Empty) && o.Name == name) return;
            }

            m_Waiting.Add(new ProjectOpening { PaidMs = calendarMs, Tag = tag ?? string.Empty, Name = name, X = x, Z = z });
            if (m_Waiting.Count > MaxWaitingOpenings) m_Waiting.RemoveAt(0);
        }

        /// <summary>
        /// The ceremony: <paramref name="opening"/> stops waiting. One that took
        /// time to build is marked on the day it opens; one open as soon as it
        /// was paid for has its big build to mark it.
        /// </summary>
        public bool Open(ProjectOpening opening, long nowMs)
        {
            if (!m_Waiting.Remove(opening)) return false;
            if (nowMs - opening.PaidMs >= GameCalendar.MsPerDay)
            {
                Add(nowMs, ChronicleKind.Opening, opening.Name.Length > 0 ? opening.Name : opening.Tag);
            }

            return true;
        }

        /// <summary>The project was pulled down before it was built: no ceremony.</summary>
        public void CancelOpening(ProjectOpening opening) => m_Waiting.Remove(opening);

        /// <summary>Adds the elections held since the last look (all of them the first time).</summary>
        public void ObserveElections(IReadOnlyList<ElectionResult> elections, Func<int, string> partyName)
        {
            if (elections == null) return;
            foreach (ElectionResult e in elections)
            {
                if (e.Day <= m_LastElectionDay) continue;
                m_LastElectionDay = e.Day;
                long turnout = e.Electors > 0 ? e.Turnout * 1000 / e.Electors : 0;
                Add(e.Day * GameCalendar.MsPerDay + 12 * GameCalendar.MsPerHour, ChronicleKind.Election, partyName(e.MayorParty), null, turnout);
            }
        }

        /// <summary>A disaster that has struck: told once, by its number.</summary>
        public void ObserveDisaster(int id, string name, long impactMs)
        {
            if (!m_Disasters.Add(id)) return;
            // Numbers only rise: the lowest are long gone from the scheduler.
            if (m_Disasters.Count > 256) m_Disasters.Remove(m_Disasters.Min);
            Add(impactMs, ChronicleKind.Disaster, name);
        }

        /// <summary>
        /// Compares the policies in force with those at the last look: a new
        /// one is marked on the day it was enacted, a changed value likewise,
        /// and one that is gone as repealed now.
        /// </summary>
        public void ObservePolicies(IReadOnlyList<PolicyInForce> inForce, Func<string, string> policyName, Func<byte, string> placeName, long nowMs)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (PolicyInForce p in inForce)
            {
                string key = p.Id + "@" + p.District.ToString(System.Globalization.CultureInfo.InvariantCulture);
                seen.Add(key);
                bool known = m_Policies.TryGetValue(key, out var was);
                if (known && was.value == p.Value) continue;
                string name = policyName(p.Id) ?? p.Id;
                string place = p.District == 0 ? string.Empty : placeName(p.District) ?? string.Empty;
                m_Policies[key] = (p.Value, name, place);
                Add(Math.Min(nowMs, p.SinceDay * GameCalendar.MsPerDay + 12 * GameCalendar.MsPerHour),
                    known ? ChronicleKind.PolicyChanged : ChronicleKind.PolicyEnacted, name, place);
            }

            if (m_Policies.Count == seen.Count) return;
            var gone = new List<string>();
            foreach (string key in m_Policies.Keys)
            {
                if (!seen.Contains(key)) gone.Add(key);
            }

            foreach (string key in gone)
            {
                (int _, string name, string place) = m_Policies[key];
                m_Policies.Remove(key);
                Add(nowMs, ChronicleKind.PolicyRepealed, name, place);
            }
        }

        /// <summary>
        /// Takes the figures now. When their year is a new one, returns true
        /// with the figures the ended year started with; the new year starts
        /// with these.
        /// </summary>
        public bool ObserveYear(in YearFigures now, out YearFigures started)
        {
            started = YearStart;
            if (YearStart.Year == 0 || now.Year < YearStart.Year)
            {
                YearStart = now;
                return false;
            }

            if (now.Year == YearStart.Year) return false;
            YearStart = now;
            return true;
        }

        /// <summary>The events of one calendar year, oldest first.</summary>
        public List<ChronicleEvent> EventsOf(int year)
        {
            var list = new List<ChronicleEvent>();
            foreach (ChronicleEvent e in m_Events)
            {
                if (GameCalendar.YearOf(e.CalendarMs) == year) list.Add(e);
            }

            return list;
        }

        /// <summary>
        /// For a chart whose columns are months (<see cref="GameCalendar.MonthNumber"/>):
        /// each column's events, or null where there are none. A month shown
        /// twice (a "now" column) keeps its events in the first.
        /// </summary>
        public static List<ChronicleEvent>[] ByColumn(IReadOnlyList<ChronicleEvent> events, IReadOnlyList<int> months)
        {
            var columns = new List<ChronicleEvent>[months.Count];
            var at = new Dictionary<long, int>();
            for (int i = 0; i < months.Count; i++)
            {
                if (!at.ContainsKey(months[i])) at[months[i]] = i;
            }

            foreach (ChronicleEvent e in events)
            {
                if (!at.TryGetValue(GameCalendar.MonthNumber(e.CalendarMs), out int i)) continue;
                (columns[i] ??= new List<ChronicleEvent>()).Add(e);
            }

            return columns;
        }

        // ---------- Saving ----------

        public void Write(BinaryWriter w)
        {
            w.Write(Municipality);
            w.Write(m_Events.Count);
            foreach (ChronicleEvent e in m_Events)
            {
                w.Write(e.CalendarMs);
                w.Write((byte)e.Kind);
                w.Write(e.Name);
                w.Write(e.Place);
                w.Write(e.Amount);
            }

            w.Write(m_Policies.Count);
            foreach (KeyValuePair<string, (int value, string name, string place)> p in m_Policies)
            {
                w.Write(p.Key);
                w.Write(p.Value.value);
                w.Write(p.Value.name);
                w.Write(p.Value.place);
            }

            w.Write(m_Disasters.Count);
            foreach (int id in m_Disasters) w.Write(id);
            w.Write(m_LastElectionDay);
            YearStart.Write(w);
            w.Write(LastReview != null);
            LastReview?.Write(w);

            // Layout 2: the openings waiting (issue #762).
            w.Write(m_Waiting.Count);
            foreach (ProjectOpening o in m_Waiting)
            {
                w.Write(o.PaidMs);
                w.Write(o.Tag);
                w.Write(o.Name);
                w.Write(o.X);
                w.Write(o.Z);
            }

            // Layout 3: the objectives of the last review, and the past reviews (issue #828).
            if (LastReview != null) LastReview.WriteExtra(w);
            w.Write(m_Past.Count);
            foreach (YearReview p in m_Past)
            {
                p.Write(w);
                p.WriteExtra(w);
            }
        }

        public void Read(BinaryReader r, int layout = Layout)
        {
            Clear();
            Municipality = r.ReadInt32();
            int events = BoundedRead.Count(r, 19, MaxEvents, "the chronicle");
            for (int i = 0; i < events; i++)
            {
                var e = new ChronicleEvent { CalendarMs = r.ReadInt64(), Kind = (ChronicleKind)r.ReadByte() };
                e.Name = BoundedRead.String(r, 1024);
                e.Place = BoundedRead.String(r, 1024);
                e.Amount = r.ReadInt64();
                if (e.Kind > ChronicleKind.Opening) throw new InvalidDataException("The save is damaged (an unknown kind of event).");
                m_Events.Add(e);
            }

            int policies = BoundedRead.Count(r, 7, MaxTracked, "the chronicle's policies");
            for (int i = 0; i < policies; i++)
            {
                string key = BoundedRead.String(r, 1024);
                int value = r.ReadInt32();
                string name = BoundedRead.String(r, 1024);
                m_Policies[key] = (value, name, BoundedRead.String(r, 1024));
            }

            int disasters = BoundedRead.Count(r, 4, MaxTracked, "the chronicle's disasters");
            for (int i = 0; i < disasters; i++) m_Disasters.Add(r.ReadInt32());
            m_LastElectionDay = r.ReadInt64();
            YearStart = YearFigures.Read(r);
            LastReview = r.ReadBoolean() ? YearReview.Read(r) : null;

            if (layout < 2) return;
            int waiting = BoundedRead.Count(r, 18, MaxWaitingOpenings, "the chronicle's openings");
            for (int i = 0; i < waiting; i++)
            {
                m_Waiting.Add(new ProjectOpening
                {
                    PaidMs = r.ReadInt64(), Tag = BoundedRead.String(r, 1024), Name = BoundedRead.String(r, 1024),
                    X = r.ReadSingle(), Z = r.ReadSingle(),
                });
            }

            if (layout < 3) return;
            LastReview?.ReadExtra(r);
            // A review is at least 80 bytes: 71 of figures, grades and two empty district names, 9 of objectives.
            int past = BoundedRead.Count(r, 80, MaxPastReviews, "the chronicle's past reviews");
            for (int i = 0; i < past; i++)
            {
                YearReview p = YearReview.Read(r);
                p.ReadExtra(r);
                m_Past.Add(p);
            }
        }
    }
}
