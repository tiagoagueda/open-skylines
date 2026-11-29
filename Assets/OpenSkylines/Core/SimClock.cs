using OpenSkylines.Core.Calendar;
using Unity.Entities;

namespace OpenSkylines.Core
{
    /// <summary>
    /// Singleton holding the simulation's two clocks. Advanced only by the
    /// simulation tick; presentation code reads it and never writes it.
    ///
    /// <para><b>Movement clock.</b> Every tick is <see cref="SimConstants.TickSeconds"/>
    /// of real time for anything that moves: a car at 50 km/h covers
    /// 50 / 3.6 * TickSeconds metres per tick, a pedestrian walks at 1.4 m/s. The
    /// pace setting never changes this, so motion is always true to scale.</para>
    ///
    /// <para><b>Calendar clock.</b> Days, months, seasons and years, for
    /// demographics, the economy, politics and disasters. It advances by
    /// <see cref="CalendarMsPerTick"/> each tick, set by the
    /// <see cref="CalendarPace"/> (a new game's default is 1 hour of play = 30 days). Slow systems
    /// trigger on its boundaries (<see cref="StartedNewDay"/> and friends).</para>
    /// </summary>
    public struct SimClock : IComponentData
    {
        /// <summary>Number of ticks simulated since the city was founded. The movement clock.</summary>
        public ulong Tick;

        /// <summary>Seed the city was created with. Every random stream derives from it.</summary>
        public uint WorldSeed;

        /// <summary>Calendar time, in milliseconds since 1 January 1970 00:00 (see <see cref="GameCalendar"/>).</summary>
        public long CalendarMs;

        /// <summary>Calendar time before the last tick advanced it, to detect day and month boundaries.</summary>
        public long PreviousCalendarMs;

        /// <summary>Current pace. Changed only by a command, so replays and multiplayer agree.</summary>
        public CalendarPace Pace;

        public static SimClock Create(uint worldSeed, long calendarStartMs, CalendarPace pace = GameCalendar.ClockPace) =>
            new SimClock
            {
                Tick = 0,
                WorldSeed = worldSeed,
                CalendarMs = calendarStartMs,
                PreviousCalendarMs = calendarStartMs,
                Pace = pace,
            };

        /// <summary>Real seconds of movement simulated so far.</summary>
        public readonly double MovementSeconds => Tick / (double)SimConstants.TicksPerSecond;

        public readonly int CalendarMsPerTick => GameCalendar.MsPerTick(Pace);

        public readonly CalendarDate Date => GameCalendar.ToDate(CalendarMs);

        /// <summary>Days since 1 January 1970.</summary>
        public readonly long DayNumber => GameCalendar.DayNumber(CalendarMs);

        /// <summary>Millisecond of the current calendar day, 0 to 86 399 999.</summary>
        public readonly long MsOfDay => CalendarMs - DayNumber * GameCalendar.MsPerDay;

        /// <summary>True during the tick after the calendar crossed midnight.</summary>
        public readonly bool StartedNewDay => GameCalendar.DayNumber(CalendarMs) != GameCalendar.DayNumber(PreviousCalendarMs);

        /// <summary>True during the tick after the calendar crossed into a new month.</summary>
        public readonly bool StartedNewMonth => StartedNewDay && GameCalendar.MonthNumber(CalendarMs) != GameCalendar.MonthNumber(PreviousCalendarMs);

        /// <summary>True during the tick after the calendar crossed into a new year.</summary>
        public readonly bool StartedNewYear => StartedNewDay && GameCalendar.YearOf(CalendarMs) != GameCalendar.YearOf(PreviousCalendarMs);

        /// <summary>Advances both clocks by one tick.</summary>
        public void Advance()
        {
            Tick++;
            PreviousCalendarMs = CalendarMs;
            CalendarMs += GameCalendar.MsPerTick(Pace);
        }
    }
}
