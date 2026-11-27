using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>Which way a measure should move for the city to be better off.</summary>
    public enum BetterWhen
    {
        Lower,
        Higher,
        Neither,
    }

    /// <summary>How a measure's value reads.</summary>
    public enum MeasureUnit
    {
        Count,
        Seconds,

        /// <summary>Money, in cents.</summary>
        Money,
        Permille,
    }

    /// <summary>What a change did to one measure.</summary>
    public enum Verdict
    {
        Same,
        Better,
        Worse,

        /// <summary>Moved, for a measure with no better direction.</summary>
        Changed,
    }

    /// <summary>One figure the before and after comparison shows.</summary>
    public sealed class MeasureDef
    {
        public readonly string Id;

        /// <summary>English name, marked for translation; show it with <see cref="Translations.T(string)"/>.</summary>
        public readonly string Name;
        public readonly MeasureUnit Unit;
        public readonly BetterWhen Better;

        public MeasureDef(string id, string name, MeasureUnit unit, BetterWhen better)
        {
            Id = id;
            Name = name;
            Unit = unit;
            Better = better;
        }
    }

    /// <summary>
    /// The city's running totals at one moment, as the replay reads them
    /// (traffic counters only grow; the rest are levels). Two readings, at the
    /// start and the end of a replayed span, give that span's
    /// <see cref="DayMeasures"/>.
    /// </summary>
    public struct CityTotals
    {
        public long TripsAdded;
        public long Arrived;

        /// <summary>Trips given up: no route, gridlock, stuck, flooded, road works.</summary>
        public long Failed;
        public long GridlocksFound;
        public double TripSeconds;
        public long TollCents;

        /// <summary>Vehicles and people on the move now (a level, not a total).</summary>
        public long Moving;
        public long BalanceCents;
        public long Residents;
        public int UnemploymentPermille;
    }

    /// <summary>The measures of one replayed span, by <see cref="MeasureDef.Id"/>.</summary>
    public sealed class DayMeasures
    {
        readonly SortedDictionary<string, double> m_Values = new SortedDictionary<string, double>(StringComparer.Ordinal);

        public IReadOnlyDictionary<string, double> Values => m_Values;

        public void Set(string id, double value) => m_Values[id] = value;

        public bool TryGet(string id, out double value) => m_Values.TryGetValue(id, out value);
    }

    /// <summary>One line of the comparison view.</summary>
    public readonly struct ComparisonRow
    {
        public readonly MeasureDef Measure;
        public readonly double Before;
        public readonly double After;
        public readonly Verdict Verdict;

        public ComparisonRow(MeasureDef measure, double before, double after, Verdict verdict)
        {
            Measure = measure;
            Before = before;
            After = after;
            Verdict = verdict;
        }

        public double Delta => After - Before;

        /// <summary>The change as a share of the before figure, or null when that is zero.</summary>
        public double? Percent => Before == 0 ? (double?)null : (After - Before) / Math.Abs(Before) * 100.0;
    }

    /// <summary>
    /// Before and after comparison (A/B Street's idea): the same span of
    /// play replayed from one snapshot without and with the player's changes,
    /// then measured the same way. The replay itself is
    /// <c>OpenSkylines.Commands.DayReplay</c>; this is the arithmetic, Unity-free.
    /// </summary>
    public static class BeforeAfter
    {
        public static readonly MeasureDef TripsArrived = new MeasureDef("trips_arrived", Translations.Mark("Trips made"), MeasureUnit.Count, BetterWhen.Higher);
        public static readonly MeasureDef TripTime = new MeasureDef("trip_time", Translations.Mark("Average trip time"), MeasureUnit.Seconds, BetterWhen.Lower);
        public static readonly MeasureDef TripsFailed = new MeasureDef("trips_failed", Translations.Mark("Trips given up"), MeasureUnit.Count, BetterWhen.Lower);
        public static readonly MeasureDef Gridlocks = new MeasureDef("gridlocks", Translations.Mark("Gridlocks"), MeasureUnit.Count, BetterWhen.Lower);
        public static readonly MeasureDef StillMoving = new MeasureDef("still_moving", Translations.Mark("Still on the move at the end"), MeasureUnit.Count, BetterWhen.Lower);
        public static readonly MeasureDef TripsStarted = new MeasureDef("trips_started", Translations.Mark("Trips started"), MeasureUnit.Count, BetterWhen.Neither);
        public static readonly MeasureDef Tolls = new MeasureDef("tolls", Translations.Mark("Tolls collected"), MeasureUnit.Money, BetterWhen.Neither);
        public static readonly MeasureDef Balance = new MeasureDef("balance", Translations.Mark("Change in the city's money"), MeasureUnit.Money, BetterWhen.Higher);
        public static readonly MeasureDef Residents = new MeasureDef("residents", Translations.Mark("Residents at the end"), MeasureUnit.Count, BetterWhen.Higher);
        public static readonly MeasureDef Unemployment = new MeasureDef("unemployment", Translations.Mark("Unemployment at the end"), MeasureUnit.Permille, BetterWhen.Lower);

        /// <summary>Every measure, in the order the view lists them.</summary>
        public static readonly MeasureDef[] Measures =
        {
            TripsArrived, TripTime, TripsFailed, Gridlocks, StillMoving, TripsStarted, Tolls, Balance, Residents, Unemployment,
        };

        /// <summary>
        /// The measures of the span between two readings of the same replay.
        /// The average trip time is over the trips that arrived in the span
        /// (absent when none did).
        /// </summary>
        public static DayMeasures Measure(CityTotals start, CityTotals end)
        {
            var m = new DayMeasures();
            long arrived = end.Arrived - start.Arrived;
            m.Set(TripsArrived.Id, arrived);
            if (arrived > 0) m.Set(TripTime.Id, (end.TripSeconds - start.TripSeconds) / arrived);
            m.Set(TripsFailed.Id, end.Failed - start.Failed);
            m.Set(Gridlocks.Id, end.GridlocksFound - start.GridlocksFound);
            m.Set(StillMoving.Id, end.Moving);
            m.Set(TripsStarted.Id, end.TripsAdded - start.TripsAdded);
            m.Set(Tolls.Id, end.TollCents - start.TollCents);
            m.Set(Balance.Id, end.BalanceCents - start.BalanceCents);
            m.Set(Residents.Id, end.Residents);
            m.Set(Unemployment.Id, end.UnemploymentPermille);
            return m;
        }

        /// <summary>
        /// One row per measure both sides have, in <see cref="Measures"/>
        /// order. A difference within a millionth of the before figure is the same.
        /// </summary>
        public static List<ComparisonRow> Compare(DayMeasures before, DayMeasures after)
        {
            var rows = new List<ComparisonRow>();
            foreach (MeasureDef def in Measures)
            {
                if (!before.TryGet(def.Id, out double b) || !after.TryGet(def.Id, out double a))
                {
                    continue;
                }

                rows.Add(new ComparisonRow(def, b, a, Judge(def.Better, b, a)));
            }

            return rows;
        }

        public static Verdict Judge(BetterWhen better, double before, double after)
        {
            double tolerance = 1e-6 * Math.Max(1.0, Math.Abs(before));
            if (Math.Abs(after - before) <= tolerance)
            {
                return Verdict.Same;
            }

            switch (better)
            {
                case BetterWhen.Lower: return after < before ? Verdict.Better : Verdict.Worse;
                case BetterWhen.Higher: return after > before ? Verdict.Better : Verdict.Worse;
                default: return Verdict.Changed;
            }
        }

        /// <summary>Ticks in one game day at a pace of <paramref name="msPerTick"/> calendar ms per tick.</summary>
        public static long TicksPerDay(int msPerTick) => msPerTick <= 0 ? 0 : (GameCalendar.MsPerDay + msPerTick - 1) / msPerTick;
    }

    /// <summary>
    /// The player's actions to replay, each on the tick it was applied on.
    /// <see cref="TakeDue"/> hands them out in the order they were added (which
    /// is the order the game applied them), so a replay gives each tick the
    /// same actions in the same order as the original.
    /// </summary>
    public sealed class ReplayScript<T>
    {
        readonly List<(ulong tick, T action)> m_Actions = new List<(ulong, T)>();
        int m_Next;

        public int Count => m_Actions.Count;

        /// <summary>Adds an action. Ticks must not go down (the game's history never does).</summary>
        public void Add(ulong tick, T action)
        {
            if (m_Actions.Count > 0 && tick < m_Actions[m_Actions.Count - 1].tick)
            {
                throw new ArgumentException($"Action at tick {tick} comes after one at tick {m_Actions[m_Actions.Count - 1].tick}.");
            }

            m_Actions.Add((tick, action));
        }

        /// <summary>Starts handing out actions from the first again, for another replay.</summary>
        public void Rewind() => m_Next = 0;

        /// <summary>
        /// Adds to <paramref name="into"/> every action not handed out yet for
        /// ticks up to <paramref name="tick"/>; returns how many.
        /// </summary>
        public int TakeDue(ulong tick, List<T> into)
        {
            int taken = 0;
            while (m_Next < m_Actions.Count && m_Actions[m_Next].tick <= tick)
            {
                into.Add(m_Actions[m_Next].action);
                m_Next++;
                taken++;
            }

            return taken;
        }

        /// <summary>Drops actions before <paramref name="tick"/> (taken before a snapshot) without handing them out.</summary>
        public int SkipBefore(ulong tick)
        {
            int skipped = 0;
            while (m_Next < m_Actions.Count && m_Actions[m_Next].tick < tick)
            {
                m_Next++;
                skipped++;
            }

            return skipped;
        }
    }
}
