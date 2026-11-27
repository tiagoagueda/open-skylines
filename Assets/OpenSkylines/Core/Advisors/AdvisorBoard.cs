using System;
using System.Collections.Generic;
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

        // ---- People (the daily recount) ----
        public int Workers;
        public int JobSeekers;

        // ---- Traffic, since the previous daily run ----
        /// <summary>Trips that ended, however they ended.</summary>
        public int TripsEnded;

        /// <summary>Of those, trips removed from the roads because they were gridlocked or stuck.</summary>
        public int TripsJammed;

        // ---- Utilities (the last solve) ----
        public UtilityReading Power;
        public UtilityReading Water;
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

    /// <summary>Advice the board decided to post, ready for the notification feed.</summary>
    public readonly struct PostedAdvice
    {
        public readonly string CheckId;
        public readonly NotificationArea Area;
        public readonly long CalendarMs;
        public readonly Advice Advice;

        public PostedAdvice(string checkId, NotificationArea area, long calendarMs, Advice advice)
        {
            CheckId = checkId;
            Area = area;
            CalendarMs = calendarMs;
            Advice = advice;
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
    /// reads it, and its memory is not saved (after a load, standing advice
    /// is given once more).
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

        /// <summary>Forgets everything (a new game or a load).</summary>
        public void Reset()
        {
            m_Memory.Clear();
            m_LastDay = m_LastMonth = long.MinValue;
        }

        /// <summary>
        /// Runs the checks due at <see cref="AdvisorReadings.CalendarMs"/> (daily
        /// ones on a new day, monthly ones on a new month) and returns the advice
        /// to post, in check order. <paramref name="isMuted"/> may be null.
        /// </summary>
        public List<PostedAdvice> Run(AdvisorReadings readings, Func<NotificationArea, bool> isMuted = null)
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

                if (m_Memory.TryGetValue(check.Id, out Memory m) && advice.Severity <= m.Severity && now - m.PostedMs < check.CooldownMs)
                {
                    // Same or better: stay quiet, but remember the lower level so a relapse is news.
                    m.Severity = advice.Severity;
                    m_Memory[check.Id] = m;
                    continue;
                }

                m_Memory[check.Id] = new Memory { Severity = advice.Severity, PostedMs = now };
                posted.Add(new PostedAdvice(check.Id, check.Area, now, advice));
            }

            return posted;
        }
    }
}
