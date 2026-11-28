using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Core.Advisors
{
    /// <summary>How often a check looks at the city: on each new calendar day, or on the first day of each month.</summary>
    public enum AdvisorCadence : byte
    {
        Daily,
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

        // ---- Finance (from the municipal budget) ----
        public bool HasBudget;
        public bool UnlimitedMoney;
        public long BalanceCents;
        public long DebtCents;
        public long DebtLimitCents;

        /// <summary>Whether a month has closed yet; <see cref="LastMonthNetCents"/> is its income minus spending.</summary>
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

        // ---- Traffic, since the previous daily run ----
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

        public virtual AdvisorCadence Cadence => AdvisorCadence.Daily;

        /// <summary>How long the same advice stays quiet while the situation does not get worse.</summary>
        public virtual long CooldownMs => 30L * GameCalendar.MsPerDay;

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
    /// Runs the advisors' checks on the calendar and decides what is worth
    /// saying: new advice is posted; the same advice is not repeated until it
    /// gets worse (a higher severity) or its cool-down passes; advice that
    /// clears is forgotten, so it is posted again if the problem returns. A
    /// muted area is not looked at. Output only: nothing in the simulation
    /// reads it. Its memory is saved with the game (<see cref="Write"/>,
    /// issue #447), so a loaded game does not repeat what it already said;
    /// it is one machine's own, left out of the multiplayer hash.
    /// </summary>
    public sealed class AdvisorBoard
    {
        const string SourcePrefix = "advisor.";

        struct Memory
        {
            public int Severity;
            public long PostedMs;
        }

        readonly Dictionary<string, Memory> m_Memory = new Dictionary<string, Memory>(StringComparer.Ordinal);
        long m_LastDay = long.MinValue;
        long m_LastMonth = long.MinValue;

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

        /// <summary>Whether a run at this time would look at anything: a new calendar day.</summary>
        public bool IsDue(long calendarMs) => GameCalendar.DayNumber(calendarMs) != m_LastDay;

        /// <summary>Forgets everything (a new game, or a load of a save without the board's memory).</summary>
        public void Reset()
        {
            m_Memory.Clear();
            m_LastDay = m_LastMonth = long.MinValue;
        }

        /// <summary>The most remembered checks a saved memory may hold (#444: saves are read as hostile).</summary>
        public const int MaxRemembered = 4096;

        /// <summary>
        /// Writes what the board remembers (#447): the day and month it last
        /// ran, and each check's last posted severity and time, by check id in
        /// ordinal order, so the same memory always writes the same bytes.
        /// </summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_LastDay);
            w.Write(m_LastMonth);
            var ids = new List<string>(m_Memory.Keys);
            ids.Sort(StringComparer.Ordinal);
            w.Write(ids.Count);
            foreach (string id in ids)
            {
                Memory m = m_Memory[id];
                w.Write(id);
                w.Write(m.Severity);
                w.Write(m.PostedMs);
            }
        }

        /// <summary>Replaces the memory with what <see cref="Write"/> wrote, so a loaded game does not post again what it already said.</summary>
        public void Read(BinaryReader r)
        {
            Reset();
            long lastDay = r.ReadInt64();
            long lastMonth = r.ReadInt64();
            int count = r.ReadInt32();
            // At least a one-byte id, the severity and the time each.
            if (count < 0 || count > MaxRemembered || (r.BaseStream.CanSeek && (long)count * 13 > r.BaseStream.Length - r.BaseStream.Position))
            {
                throw new InvalidDataException($"The save is damaged (the advisors remember {count} things).");
            }

            for (int k = 0; k < count; k++)
            {
                string id = r.ReadString();
                m_Memory[id] = new Memory { Severity = r.ReadInt32(), PostedMs = r.ReadInt64() };
            }

            m_LastDay = lastDay;
            m_LastMonth = lastMonth;
        }

        /// <summary>The severity the board last posted or saw for a check, 0 when it remembers nothing of it (tests, the docs' examples).</summary>
        public int Remembered(string checkId) => m_Memory.TryGetValue(checkId, out Memory m) ? m.Severity : 0;

        /// <summary>
        /// Runs the checks due at <see cref="AdvisorReadings.CalendarMs"/> (daily
        /// ones on a new day, monthly ones on a new month) and returns the advice
        /// to post, in check order. <paramref name="isMuted"/> may be null.
        /// <paramref name="route"/> (co-op roles, may be null: everything is
        /// heard) drops advice that is another role's; such advice is
        /// forgotten, so it is news when it does reach this player (their
        /// role changed, or it got serious enough for the head to hear).
        /// </summary>
        public List<PostedAdvice> Run(AdvisorReadings readings, Func<NotificationArea, bool> isMuted = null, AdvisorRoute route = null)
        {
            var posted = new List<PostedAdvice>();
            long now = readings.CalendarMs;
            long day = GameCalendar.DayNumber(now);
            if (day == m_LastDay)
            {
                return posted;
            }

            m_LastDay = day;
            long month = GameCalendar.MonthNumber(now);
            bool newMonth = month != m_LastMonth;
            m_LastMonth = month;

            foreach (AdvisorCheck check in Checks)
            {
                if (check.Cadence == AdvisorCadence.Monthly && !newMonth)
                {
                    continue;
                }

                if (isMuted != null && isMuted(check.Area))
                {
                    continue;
                }

                if (!check.Evaluate(readings, out Advice advice))
                {
                    m_Memory.Remove(check.Id);
                    continue;
                }

                AdvisorHearing hearing = route?.Invoke(check.Id, check.Area, advice.Severity) ?? AdvisorHearing.Heard;
                if (hearing == AdvisorHearing.NotHeard)
                {
                    m_Memory.Remove(check.Id);
                    continue;
                }

                if (m_Memory.TryGetValue(check.Id, out Memory m) && advice.Severity <= m.Severity && now - m.PostedMs < check.CooldownMs)
                {
                    // Same or better: stay quiet, but remember the lower level so a relapse is news.
                    m.Severity = advice.Severity;
                    m_Memory[check.Id] = m;
                    continue;
                }

                m_Memory[check.Id] = new Memory { Severity = advice.Severity, PostedMs = now };
                posted.Add(new PostedAdvice(check.Id, check.Area, now, advice, hearing));
            }

            return posted;
        }
    }
}
