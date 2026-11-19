using System;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Sky
{
    /// <summary>Summer-time rule of a time zone.</summary>
    public enum DaylightSaving : byte
    {
        None,

        /// <summary>European Union: last Sunday of March to last Sunday of October, at 01:00 UTC.</summary>
        European,

        /// <summary>United States and Canada: second Sunday of March to first Sunday of November, at 02:00 local.</summary>
        NorthAmerican,
    }

    /// <summary>A place's civil time: standard offset from UTC and summer-time rule.</summary>
    public readonly struct MapTimeZone
    {
        public readonly int StandardOffsetMinutes;
        public readonly DaylightSaving Saving;

        public MapTimeZone(int standardOffsetMinutes, DaylightSaving saving)
        {
            StandardOffsetMinutes = standardOffsetMinutes;
            Saving = saving;
        }

        public static MapTimeZone Utc => new MapTimeZone(0, DaylightSaving.None);
    }

    /// <summary>
    /// The game's calendar shows local civil time, the time on the clocks of the
    /// place the map is made from. The sun and the moon need UTC. This holds
    /// the zones of the places the game is tested on (Portugal and its
    /// neighbours) as boxes of latitude and longitude, and falls back to the
    /// nautical zone (longitude / 15) elsewhere, with no summer time. A map can
    /// carry its own zone later; there is no full time-zone database.
    /// </summary>
    public static class TimeZones
    {
        readonly struct Box
        {
            public readonly double South, North, West, East;
            public readonly MapTimeZone Zone;

            public Box(double south, double north, double west, double east, int offsetMinutes, DaylightSaving saving)
            {
                South = south;
                North = north;
                West = west;
                East = east;
                Zone = new MapTimeZone(offsetMinutes, saving);
            }

            public bool Contains(double lat, double lon) => lat >= South && lat <= North && lon >= West && lon <= East;
        }

        // First match wins: small boxes before the big ones they sit in.
        static readonly Box[] s_Boxes =
        {
            new Box(36.8, 40.0, -31.5, -24.5, -60, DaylightSaving.European), // Azores
            new Box(32.3, 33.3, -17.5, -16.0, 0, DaylightSaving.European), // Madeira
            new Box(27.5, 29.5, -18.5, -13.0, 0, DaylightSaving.European), // Canary Islands
            new Box(36.9, 42.2, -9.6, -7.0, 0, DaylightSaving.European), // mainland Portugal (the border is near 7° W)
            new Box(49.8, 61.0, -11.0, 2.0, 0, DaylightSaving.European), // Great Britain and Ireland
            new Box(35.5, 71.5, -10.0, 24.0, 60, DaylightSaving.European), // Spain to Poland, Scandinavia
            new Box(34.5, 70.0, 19.0, 32.0, 120, DaylightSaving.European), // Finland, the Baltics, Greece, Romania
            new Box(24.0, 50.0, -125.0, -114.0, -480, DaylightSaving.NorthAmerican), // US Pacific
            new Box(24.0, 50.0, -114.0, -102.0, -420, DaylightSaving.NorthAmerican), // US Mountain (Arizona aside)
            new Box(24.0, 50.0, -102.0, -87.0, -360, DaylightSaving.NorthAmerican), // US Central
            new Box(24.0, 50.0, -87.0, -66.0, -300, DaylightSaving.NorthAmerican), // US Eastern
        };

        /// <summary>The zone of a place.</summary>
        public static MapTimeZone ForPlace(double latitude, double longitude)
        {
            if (double.IsNaN(latitude) || double.IsNaN(longitude))
            {
                return MapTimeZone.Utc;
            }

            foreach (Box box in s_Boxes)
            {
                if (box.Contains(latitude, longitude))
                {
                    return box.Zone;
                }
            }

            return new MapTimeZone((int)Math.Round(longitude / 15.0) * 60, DaylightSaving.None);
        }

        /// <summary>Minutes to add to UTC to get local time at a local calendar moment.</summary>
        public static int OffsetMinutes(in MapTimeZone zone, long localMs)
        {
            return zone.StandardOffsetMinutes + (IsSummerTime(zone, localMs) ? 60 : 0);
        }

        /// <summary>UTC milliseconds for a local calendar moment.</summary>
        public static long ToUtc(in MapTimeZone zone, long localMs) => localMs - OffsetMinutes(zone, localMs) * GameCalendar.MsPerMinute;

        /// <summary>Local calendar milliseconds for a UTC moment.</summary>
        public static long ToLocal(in MapTimeZone zone, long utcMs)
        {
            long standard = utcMs + zone.StandardOffsetMinutes * GameCalendar.MsPerMinute;
            return IsSummerTime(zone, standard + GameCalendar.MsPerHour) ? standard + GameCalendar.MsPerHour : standard;
        }

        public static bool IsSummerTime(in MapTimeZone zone, long localMs)
        {
            if (zone.Saving == DaylightSaving.None)
            {
                return false;
            }

            int year = GameCalendar.YearOf(localMs);
            long start, end;
            if (zone.Saving == DaylightSaving.European)
            {
                // 01:00 UTC, in local standard time.
                long offset = zone.StandardOffsetMinutes * GameCalendar.MsPerMinute;
                start = LastSunday(year, 3) * GameCalendar.MsPerDay + GameCalendar.MsPerHour + offset;
                end = LastSunday(year, 10) * GameCalendar.MsPerDay + GameCalendar.MsPerHour + offset + GameCalendar.MsPerHour;
            }
            else
            {
                start = NthSunday(year, 3, 2) * GameCalendar.MsPerDay + 2 * GameCalendar.MsPerHour;
                end = NthSunday(year, 11, 1) * GameCalendar.MsPerDay + 2 * GameCalendar.MsPerHour;
            }

            return localMs >= start && localMs < end;
        }

        /// <summary>Day number (days since 1970) of the last Sunday of a month.</summary>
        static long LastSunday(int year, int month)
        {
            long last = GameCalendar.DaysFromCivil(year, month, GameCalendar.DaysInMonth(year, month));
            return last - DayOfWeek(last);
        }

        static long NthSunday(int year, int month, int n)
        {
            long first = GameCalendar.DaysFromCivil(year, month, 1);
            long firstSunday = first + (7 - DayOfWeek(first)) % 7;
            return firstSunday + 7 * (n - 1);
        }

        /// <summary>0 = Sunday. 1 January 1970 was a Thursday.</summary>
        static long DayOfWeek(long dayNumber) => ((dayNumber + 4) % 7 + 7) % 7;
    }
}
