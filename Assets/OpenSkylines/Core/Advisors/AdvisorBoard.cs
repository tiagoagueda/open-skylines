using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Core.Advisors
{
    /// <summary>
    /// What a check's figures are. Every check is looked at on every look
    /// (every <see cref="AdvisorBoard.LookTicks"/> of play); this decides when
    /// unchanged advice may be said again.
    /// </summary>
    public enum AdvisorCadence : byte
    {
        /// <summary>Figures of now: the same advice again once its cool-down passed.</summary>
        Current,

        /// <summary>Figures of the last closed month: the same advice again once its cool-down passed and a new calendar month began.</summary>
        Monthly,
    }

    /// <summary>One utility's totals at the last solve, in its own units (watts, millilitres per second).</summary>
    public struct UtilityReading
    {
        public long Demand;
        public long Served;
        public long Capacity;

        /// <summary>Consumers the network does not reach at all (the "never connected" warning covers them).</summary>
        public int NotConnected;

        /// <summary>Share of demand met in basis points; 10 000 when nothing asks for it.</summary>
        public readonly long SuppliedBp => Demand <= 0 ? 10_000 : Math.Min(10_000, Served * 10_000 / Demand);
    }

    /// <summary>
    /// What the advisors see of the city, gathered once per run by the
    /// simulation (<c>AdvisorSystem</c>). Plain numbers only, so checks are
    /// Unity-free and testable. A figure that does not exist yet stays at its
    /// default and the checks that need it say nothing.
    /// </summary>
    public sealed class AdvisorReadings
    {
        /// <summary>Calendar milliseconds of the run.</summary>
        public long CalendarMs;

        /// <summary>Simulation ticks since the city was founded (<c>SimClock.Tick</c>): play time, which the advisors' pace and cool-downs count.</summary>
        public long PlayTick;

        // ---- Finance (from the municipal budget) ----
        public bool HasBudget;
        public bool UnlimitedMoney;
        public long BalanceCents;
        public long DebtCents;
        public long DebtLimitCents;

        /// <summary>What a month costs whatever happens: the recurring costs (upkeep, services) and the loan instalments.</summary>
        public long CommittedMonthlyCents;

        /// <summary>Whether a month has closed yet;<see cref="LastMonthNetCents"/> is its income minus spending.</summary>
        public bool HasClosedMonth;
        public long LastMonthNetCents;

        /// <summary>The last closed month's current revenue (taxes, fees, tariffs, transfers) and what households could not pay of it.</summary>
        public long LastMonthRevenueCents;
        public long LastMonthUncollectedCents;

        /// <summary>The last closed month's public transport fares, and what running the lines cost (operations, concessions, the fleet).</summary>
        public long LastMonthFaresCents;
        public long LastMonthTransitCostCents;

        /// <summary>How each department's last month went against its share, in <c>Departments.All</c> order (empty when there is no budget).</summary>
        public readonly List<DepartmentReading> Departments = new List<DepartmentReading>();

        // ---- People (the daily recount) ----
        public int Workers;
        public int JobSeekers;
        public int Households;

        /// <summary>Households without a home, and homes nobody lives in.</summary>
        public int HomelessHouseholds;
        public int VacantHomes;

        /// <summary>Open jobs firms cannot fill, all skills.</summary>
        public int JobVacancies;

        // ---- Traffic, over the last full window of play (AdvisorTrafficWindow) ----
        /// <summary>Minutes of play the traffic figures cover; 0 before the first window has passed.</summary>
        public int TrafficMinutes;

        /// <summary>Trips that ended, however they ended.</summary>
        public int TripsEnded;

        /// <summary>Of those, trips removed from the roads because they were gridlocked or stuck.</summary>
        public int TripsJammed;

        /// <summary>The junction with the most vehicles taken off in the gridlock log, if any.</summary>
        public AdvicePlace? WorstJam;

        /// <summary>Winter service level (<c>WinterServiceLevel</c>: 0 off to 3 full), road segments the snow slows now, and of those the badly slowed.</summary>
        public int WinterService;
        public int WinterServiceTop = 3;
        public int RoadsSnowSlowed;
        public int RoadsSnowBad;

        // ---- Public transport, yesterday ----
        public int TransitLines;

        /// <summary>Real trips (simulated riders times the sampling) who boarded, and who were left behind by full vehicles.</summary>
        public long TransitBoardings;
        public long TransitLeftBehind;

        /// <summary>Lines that ran nearly empty, the emptiest one's number and its load factor (basis points).</summary>
        public int TransitQuietLines;
        public int TransitQuietestLine;
        public int TransitQuietestLoadBp;

        // ---- Utilities (the last solve) ----
        public UtilityReading Power;
        public UtilityReading Water;
        public UtilityReading Gas;
        public UtilityReading Heat;

        /// <summary>Buildings the telecom network reaches, and how many are slower than people expect this year (0 expected: before the web).</summary>
        public int BroadbandBuildings;
        public int BroadbandShort;
        public long BroadbandExpectedKbps;

        // ---- Politics ----
        public bool HasPolitics;
        public bool PlayerIsMayor;
        public bool InCampaign;
        public int ApprovalBp = 5_000;

        /// <summary>The topic electors are least happy with (<c>Topic</c>, -1 when unknown) and its satisfaction, basis points.</summary>
        public int WorstTopic = -1;
        public int WorstTopicBp = 5_000;

        /// <summary>Proposals waiting for the player's decision as mayor, and days to the nearest deadline.</summary>
        public int DecisionsWaiting;
        public long NearestDecisionDays;

        /// <summary>The player's open promises falling due soon, the nearest one's text (translated) and days left.</summary>
        public int PromisesDueSoon;
        public string NearestPromise;
        public long NearestPromiseDays;
    }

    /// <summary>One budget department's last month, for the advisors.</summary>
    public struct DepartmentReading
    {
        public string Id;

        /// <summary>English, for <see cref="Translations.T(string)"/>.</summary>
        public string Name;
        public Economy.OverrunRule Rule;
        public long NeedCents;
        public long AllocationCents;
        public long BacklogCents;
        public int ServiceLevelBp;
        public bool Over;

        /// <summary>It was over its share the month before as well (the budget's own alert told the first month).</summary>
        public bool WasOver;
    }

    /// <summary>A place on the map to jump to, in world metres.</summary>
    public readonly struct AdvicePlace
    {
        public readonly float X, Y, Z;

        public AdvicePlace(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }
    }

    /// <summary>What a check found: already translated texts, how bad it is, and where.</summary>
    public readonly struct Advice
    {
        /// <summary>1 and up; a rise re-posts the advice before its cool-down ends.</summary>
        public readonly int Severity;
        public readonly Importance Importance;
        public readonly string Title;
        public readonly string Body;

        /// <summary>The suggested fix, one or two sentences.</summary>
        public readonly string Fix;
        public readonly AdvicePlace? Where;

        public Advice(int severity, Importance importance, string title, string body, string fix, AdvicePlace? where = null)
        {
            Severity = Math.Max(1, severity);
            Importance = importance;
            Title = title ?? string.Empty;
            Body = body ?? string.Empty;
            Fix = fix ?? string.Empty;
            Where = where;
        }

        /// <summary>Body and fix in one text, as the timeline shows it.</summary>
        public string FullBody => Fix.Length == 0 ? Body : Translations.T("{0} What to do: {1}", Body, Fix);
    }

    /// <summary>
    /// One thing an advisor watches. Subclass it, give it a stable
    /// <see cref="Id"/> ("area.topic"), and add it to
    /// <see cref="AdvisorBoard.FirstChecks"/> (or to a board's
    /// <see cref="AdvisorBoard.Checks"/>). Must be cheap and read only the
    /// readings: no clocks, no randomness. See docs/ADVISORS.md.
    /// </summary>
    public abstract class AdvisorCheck
    {
        /// <summary>Stable id, "finance.deficit". Keys the board's memory.</summary>
        public abstract string Id { get; }

        /// <summary>The advisor that speaks: muting this area silences the check.</summary>
        public abstract NotificationArea Area { get; }

        public virtual AdvisorCadence Cadence => AdvisorCadence.Current;

        /// <summary>How long, in ticks of play, the same advice stays quiet while the situation does not get worse (<see cref="AdvisorBoard.Minutes"/>).</summary>
        public virtual long CooldownTicks => AdvisorBoard.Minutes(30);

        /// <summary>True, with the advice, when there is something to say now.</summary>
        public abstract bool Evaluate(AdvisorReadings readings, out Advice advice);
    }

    /// <summary>Whether advice reaches the player on this machine (co-op roles, issue #375: <c>CoopRoles.Hears</c>).</summary>
    public enum AdvisorHearing : byte
    {
        /// <summary>Theirs to fix (and always outside co-op).</summary>
        Heard,

        /// <summary>A teammate's to fix, heard by the head of the team because it got serious.</summary>
        Summary,

        /// <summary>Another role's: not posted on this machine.</summary>
        NotHeard,
    }

    /// <summary>Routes a check's advice to the player on this machine, given the check, its area and the severity it found.</summary>
    public delegate AdvisorHearing AdvisorRoute(string checkId, NotificationArea area, int severity);

    /// <summary>Advice the board decided to post, ready for the notification feed.</summary>
    public readonly struct PostedAdvice
    {
        public readonly string CheckId;
        public readonly NotificationArea Area;
        public readonly long CalendarMs;
        public readonly Advice Advice;

        /// <summary>Heard as the player's own, or as a summary of a teammate's (co-op).</summary>
        public readonly AdvisorHearing Hearing;

        public PostedAdvice(string checkId, NotificationArea area, long calendarMs, Advice advice, AdvisorHearing hearing = AdvisorHearing.Heard)
        {
            CheckId = checkId;
            Area = area;
            CalendarMs = calendarMs;
            Advice = advice;
            Hearing = hearing;
        }

        /// <summary>The notification's source: the advisor's id, <see cref="AdvisorBoard.SourceOf"/>.</summary>
        public string Source => AdvisorBoard.SourceOf(Area);
    }

    /// <summary>
    /// Runs the advisors' checks every <see cref="LookTicks"/> of play (ticks,
    /// not game days, so advice arrives while it still matters at any pace,
    /// and every machine looks on the same tick) and decides what is worth
    /// saying: new advice is posted; the same advice is not repeated until it
    /// gets worse (a higher severity) or its cool-down passes; a problem that
    /// stayed cleared (or milder) for <see cref="SettleTicks"/> is forgotten
    /// (or remembered as milder), so a relapse is news but a flicker is not;
    /// and one look posts at most <see cref="MaxPerLook"/> things. A muted
    /// area is not looked at. Output only: nothing in the simulation reads
    /// it. Its memory is saved with the game (<see cref="Write"/>, issue
    /// #447), so a loaded game does not repeat what it already said; it is
    /// one machine's own, left out of the multiplayer hash.
    /// </summary>
    public sealed class AdvisorBoard
    {
        const string SourcePrefix = "advisor.";

        /// <summary>The ticks in <paramref name="minutes"/> minutes of play at 1x speed.</summary>
        public static long Minutes(int minutes) => minutes * 60L * SimConstants.TicksPerSecond;

        /// <summary>How often the advisors look at the city: every two minutes of play.</summary>
        public static readonly long LookTicks = Minutes(2);

        /// <summary>How long a problem must stay cleared, or milder, before the board believes it.</summary>
        public static readonly long SettleTicks = Minutes(10);

        /// <summary>The most one look posts; the rest wait for the next, the most severe first.</summary>
        public const int DefaultMaxPerLook = 2;

        public int MaxPerLook = DefaultMaxPerLook;

        // A tick or month not known: never looked, not calm, or (from a save older than play time) not yet stamped.
        const long Never = long.MinValue;

        struct Memory
        {
            public int Severity;
            public long PostedTick;
            public long PostedMonth;

            /// <summary>Since when the check has found nothing, or less than <see cref="Severity"/>; <see cref="Never"/> while it has not.</summary>
            public long CalmTick;
        }

        readonly Dictionary<string, Memory> m_Memory = new Dictionary<string, Memory>(StringComparer.Ordinal);
        long m_LastLookTick = Never;

        /// <summary>Checks in the order they run (and post).</summary>
        public readonly List<AdvisorCheck> Checks = new List<AdvisorCheck>();

        /// <summary>A board with the game's first checks.</summary>
        public static AdvisorBoard WithFirstChecks()
        {
            var board = new AdvisorBoard();
            board.Checks.AddRange(FirstChecks());
            return board;
        }

        /// <summary>
        /// The first set of checks. Buildings never connected to the networks are
        /// not here: <c>UnconnectedBuildingSystem</c> already warns of them.
        /// </summary>
        public static IEnumerable<AdvisorCheck> FirstChecks()
        {
            yield return new BudgetDeficitCheck();
            yield return new DebtNearLimitCheck();
            yield return new UnemploymentCheck();
            yield return new TrafficJamCheck();
            yield return new UtilityShortfallCheck(UtilityShortfallCheck.Utility.Power);
            yield return new UtilityShortfallCheck(UtilityShortfallCheck.Utility.Water);

            // By area (issue #96): see AreaChecks.cs.
            yield return new UncollectedCheck();
            yield return new HousingCheck();
            yield return new EmptyHomesCheck();
            yield return new WorkerShortageCheck();
            yield return new SnowCheck();
            yield return new TransitCrowdingCheck();
            yield return new QuietLinesCheck();
            yield return new FareRecoveryCheck();
            yield return new UtilityShortfallCheck(UtilityShortfallCheck.Utility.Gas);
            yield return new UtilityShortfallCheck(UtilityShortfallCheck.Utility.Heat);
            yield return new BroadbandCheck();
            yield return new DepartmentCheck(Economy.Departments.Roads);
            yield return new DepartmentCheck(Economy.Departments.Transport);
            yield return new DepartmentCheck(Economy.Departments.Utilities);
            yield return new DepartmentCheck(Economy.Departments.Services);
            yield return new ApprovalCheck();
            yield return new DecisionsCheck();
            yield return new PromisesCheck();
        }

        /// <summary>The notification source of an area's advisor, "advisor.finance".</summary>
        public static string SourceOf(NotificationArea area) => SourcePrefix + area.ToString().ToLowerInvariant();

        /// <summary>Whether a notification came from an advisor, and which.</summary>
        public static bool IsAdvisorSource(string source, out NotificationArea area)
        {
            area = NotificationArea.General;
            if (source == null || !source.StartsWith(SourcePrefix, StringComparison.Ordinal))
            {
                return false;
            }

            return Enum.TryParse(source.Substring(SourcePrefix.Length), true, out area) && Enum.IsDefined(typeof(NotificationArea), area);
        }

        /// <summary>Whether a run at this tick would look at anything: <see cref="LookTicks"/> of play since the last look.</summary>
        public bool IsDue(long playTick) => m_LastLookTick == Never || playTick - m_LastLookTick >= LookTicks || playTick < m_LastLookTick;

        /// <summary>Forgets everything (a new game, or a load of a save without the board's memory).</summary>
        public void Reset()
        {
            m_Memory.Clear();
            m_LastLookTick = Never;
        }

        /// <summary>The most remembered checks a saved memory may hold (#444: saves are read as hostile).</summary>
        public const int MaxRemembered = 4096;

        /// <summary>The layout <see cref="Write"/> writes, as the save section's version: 3 counts play ticks (#669).</summary>
        public const int Layout = 3;

        /// <summary>
        /// Writes what the board remembers (#447): the tick it last looked on,
        /// and for each check the severity and when it was posted (tick and
        /// calendar month) and since when it has been calmer, by check id in
        /// ordinal order, so the same memory always writes the same bytes.
        /// </summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_LastLookTick);
            var ids = new List<string>(m_Memory.Keys);
            ids.Sort(StringComparer.Ordinal);
            w.Write(ids.Count);
            foreach (string id in ids)
            {
                Memory m = m_Memory[id];
                w.Write(id);
                w.Write(m.Severity);
                w.Write(m.PostedTick);
                w.Write(m.PostedMonth);
                w.Write(m.CalmTick);
            }
        }

        /// <summary>
        /// Replaces the memory with what <see cref="Write"/> wrote (of
        /// <paramref name="layout"/>), so a loaded game does not post again
        /// what it already said. A memory from before play time (layouts 1
        /// and 2) counts its cool-downs from the first look after the load.
        /// </summary>
        public void Read(BinaryReader r, int layout = Layout)
        {
            Reset();
            long lastLook = Never;
            if (layout >= 3)
            {
                lastLook = r.ReadInt64();
            }
            else
            {
                r.ReadInt64(); // the day and month it last ran
                r.ReadInt64();
            }

            int count = r.ReadInt32();
            // At least a one-byte id, the severity and the time each.
            if (count < 0 || count > MaxRemembered || (r.BaseStream.CanSeek && (long)count * 13 > r.BaseStream.Length - r.BaseStream.Position))
            {
                throw new InvalidDataException($"The save is damaged (the advisors remember {count} things).");
            }

            for (int k = 0; k < count; k++)
            {
                string id = r.ReadString();
                var m = new Memory { Severity = r.ReadInt32(), PostedTick = Never, CalmTick = Never };
                if (layout >= 3)
                {
                    m.PostedTick = r.ReadInt64();
                    m.PostedMonth = r.ReadInt64();
                    m.CalmTick = r.ReadInt64();
                }
                else
                {
                    m.PostedMonth = GameCalendar.MonthNumber(r.ReadInt64());
                }

                m_Memory[id] = m;
            }

            m_LastLookTick = lastLook;
        }

        /// <summary>The severity the board last posted or saw for a check, 0 when it remembers nothing of it (tests, the docs' examples).</summary>
        public int Remembered(string checkId) => m_Memory.TryGetValue(checkId, out Memory m) ? m.Severity : 0;

        /// <summary>
        /// Looks at the city when a look is due at <see cref="AdvisorReadings.PlayTick"/>
        /// and returns the advice to post, in check order, at most
        /// <see cref="MaxPerLook"/> of them. <paramref name="isMuted"/> may be null.
        /// <paramref name="route"/> (co-op roles, may be null: everything is
        /// heard) drops advice that is another role's; such advice is
        /// forgotten, so it is news when it does reach this player (their
        /// role changed, or it got serious enough for the head to hear).
        /// </summary>
        public List<PostedAdvice> Run(AdvisorReadings readings, Func<NotificationArea, bool> isMuted = null, AdvisorRoute route = null)
        {
            var posted = new List<PostedAdvice>();
            long tick = readings.PlayTick;
            if (!IsDue(tick))
            {
                return posted;
            }

            m_LastLookTick = tick;
            long now = readings.CalendarMs;
            long month = GameCalendar.MonthNumber(now);

            foreach (AdvisorCheck check in Checks)
            {
                if (isMuted != null && isMuted(check.Area))
                {
                    continue;
                }

                bool found = check.Evaluate(readings, out Advice advice);
                int severity = found ? advice.Severity : 0;
                if (m_Memory.TryGetValue(check.Id, out Memory m))
                {
                    if (m.PostedTick == Never) m.PostedTick = tick; // a memory from an older save
                    if (severity >= m.Severity)
                    {
                        m.CalmTick = Never;
                    }
                    else if (m.CalmTick == Never)
                    {
                        m.CalmTick = tick;
                    }
                    else if (tick - m.CalmTick >= SettleTicks)
                    {
                        // Calmer for long enough: believe it, so a relapse is news.
                        m.Severity = severity;
                        m.CalmTick = Never;
                    }

                    if (m.Severity <= 0) m_Memory.Remove(check.Id);
                    else m_Memory[check.Id] = m;
                }

                if (!found)
                {
                    continue;
                }

                AdvisorHearing hearing = route?.Invoke(check.Id, check.Area, severity) ?? AdvisorHearing.Heard;
                if (hearing == AdvisorHearing.NotHeard)
                {
                    m_Memory.Remove(check.Id);
                    continue;
                }

                if (m_Memory.TryGetValue(check.Id, out m) && severity <= m.Severity)
                {
                    // Said already: again only when it is still as bad, the cool-down passed and, for a month's figures, a new month began.
                    if (severity < m.Severity || tick - m.PostedTick < check.CooldownTicks
                        || (check.Cadence == AdvisorCadence.Monthly && month == m.PostedMonth))
                    {
                        continue;
                    }
                }

                posted.Add(new PostedAdvice(check.Id, check.Area, now, advice, hearing));
            }

            // Not everything at once: the most severe now (the earlier check on a tie), the rest on later looks.
            int most = Math.Max(1, MaxPerLook);
            while (posted.Count > most)
            {
                int drop = posted.Count - 1;
                for (int k = posted.Count - 2; k >= 0; k--)
                {
                    if (posted[k].Advice.Severity < posted[drop].Advice.Severity) drop = k;
                }

                posted.RemoveAt(drop);
            }

            foreach (PostedAdvice p in posted)
            {
                m_Memory[p.CheckId] = new Memory { Severity = p.Advice.Severity, PostedTick = tick, PostedMonth = month, CalmTick = Never };
            }

            return posted;
        }
    }
}
