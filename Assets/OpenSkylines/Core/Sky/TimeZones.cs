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
    /// place the map is made from. The sun and the moon need UTC.
    ///
    /// Offline and compact, no time-zone database: a table of IANA zones
    /// (standard offset and summer-time rule) and boxes of latitude and
    /// longitude that pick one for a place. It covers Europe, the
    /// Mediterranean and the Caucasus, and the United States; elsewhere it
    /// falls back to the nautical zone (longitude / 15, "Etc/GMT-1" and so on),
    /// with no summer time. Near a border a box may give the neighbour's zone
    /// name; across Western and Central Europe the neighbours keep the same
    /// clocks ("CET" where no country box applies). A real map stores its
    /// zone's name in map.json (<see cref="ForMap"/>).
    /// </summary>
    public static class TimeZones
    {
        /// <summary>The zone invented maps use: they sit in Lisbon.</summary>
        public const string DefaultId = "Europe/Lisbon";

        readonly struct Zone
        {
            public readonly string Id;
            public readonly MapTimeZone Rules;

            public Zone(string id, int offsetMinutes, DaylightSaving saving)
            {
                Id = id;
                Rules = new MapTimeZone(offsetMinutes, saving);
            }
        }

        readonly struct Box
        {
            public readonly double South, North, West, East;
            public readonly string Id;

            public Box(double south, double north, double west, double east, string id)
            {
                South = south;
                North = north;
                West = west;
                East = east;
                Id = id;
            }

            public bool Contains(double lat, double lon) => lat >= South && lat <= North && lon >= West && lon <= East;
        }

        const DaylightSaving Eu = DaylightSaving.European, Na = DaylightSaving.NorthAmerican, No = DaylightSaving.None;

        static readonly Zone[] s_Zones =
        {
            new Zone("Etc/UTC", 0, No),
            new Zone("WET", 0, Eu),
            new Zone("CET", 60, Eu),
            new Zone("EET", 120, Eu),
            new Zone("Europe/Lisbon", 0, Eu),
            new Zone("Atlantic/Azores", -60, Eu),
            new Zone("Atlantic/Madeira", 0, Eu),
            new Zone("Atlantic/Canary", 0, Eu),
            new Zone("Atlantic/Faroe", 0, Eu),
            new Zone("Atlantic/Reykjavik", 0, No),
            new Zone("Europe/London", 0, Eu),
            new Zone("Europe/Dublin", 0, Eu),
            new Zone("Europe/Madrid", 60, Eu),
            new Zone("Europe/Paris", 60, Eu),
            new Zone("Europe/Rome", 60, Eu),
            new Zone("Europe/Berlin", 60, Eu),
            new Zone("Europe/Copenhagen", 60, Eu),
            new Zone("Europe/Oslo", 60, Eu),
            new Zone("Europe/Stockholm", 60, Eu),
            new Zone("Europe/Warsaw", 60, Eu),
            new Zone("Europe/Tirane", 60, Eu),
            new Zone("Europe/Skopje", 60, Eu),
            new Zone("Arctic/Longyearbyen", 60, Eu),
            new Zone("Africa/Casablanca", 60, No),
            new Zone("Africa/Algiers", 60, No),
            new Zone("Africa/Tunis", 60, No),
            new Zone("Africa/Tripoli", 120, No),
            new Zone("Europe/Helsinki", 120, Eu),
            new Zone("Europe/Tallinn", 120, Eu),
            new Zone("Europe/Riga", 120, Eu),
            new Zone("Europe/Vilnius", 120, Eu),
            new Zone("Europe/Kyiv", 120, Eu),
            new Zone("Europe/Chisinau", 120, Eu),
            new Zone("Europe/Bucharest", 120, Eu),
            new Zone("Europe/Sofia", 120, Eu),
            new Zone("Europe/Athens", 120, Eu),
            new Zone("Asia/Nicosia", 120, Eu),
            new Zone("Europe/Kaliningrad", 120, No),
            new Zone("Europe/Minsk", 180, No),
            new Zone("Europe/Istanbul", 180, No),
            new Zone("Europe/Moscow", 180, No),
            new Zone("Asia/Tbilisi", 240, No),
            new Zone("Asia/Yerevan", 240, No),
            new Zone("Asia/Baku", 240, No),
            new Zone("America/New_York", -300, Na),
            new Zone("America/Chicago", -360, Na),
            new Zone("America/Denver", -420, Na),
            new Zone("America/Phoenix", -420, No),
            new Zone("America/Los_Angeles", -480, Na),
        };

        // First match wins: small boxes before the big ones they sit in.
        static readonly Box[] s_Boxes =
        {
            // Atlantic and Arctic islands.
            new Box(36.8, 40.0, -31.5, -24.5, "Atlantic/Azores"),
            new Box(32.3, 33.3, -17.5, -16.0, "Atlantic/Madeira"),
            new Box(27.5, 29.5, -18.5, -13.0, "Atlantic/Canary"),
            new Box(63.0, 67.0, -25.0, -13.0, "Atlantic/Reykjavik"),
            new Box(61.3, 62.5, -7.8, -6.2, "Atlantic/Faroe"),
            new Box(74.0, 81.0, 10.0, 34.0, "Arctic/Longyearbyen"),

            // Mainland Portugal: the border with Spain runs from 6.2° W in the north-east to 7.4° W on the Guadiana.
            new Box(41.0, 41.95, -9.6, -6.18, "Europe/Lisbon"),
            new Box(41.95, 42.16, -8.75, -8.05, "Europe/Lisbon"),
            new Box(39.0, 41.0, -9.6, -6.8, "Europe/Lisbon"),
            new Box(38.2, 39.0, -9.6, -7.0, "Europe/Lisbon"),
            new Box(36.9, 38.2, -9.6, -7.42, "Europe/Lisbon"),

            // France's Channel coast, before Britain's box takes it.
            new Box(49.8, 50.3, 0.9, 2.6, "Europe/Paris"),
            new Box(50.3, 51.09, 1.45, 2.6, "Europe/Paris"),

            // Ireland and Britain (Northern Ireland first).
            new Box(54.0, 55.35, -7.55, -5.4, "Europe/London"),
            new Box(51.3, 55.5, -10.7, -5.9, "Europe/Dublin"),
            new Box(49.8, 61.0, -8.7, 2.0, "Europe/London"),
            new Box(49.15, 49.75, -2.75, -2.0, "Europe/London"), // the Channel Islands

            // Spain and North Africa.
            new Box(35.85, 42.45, -9.4, 4.4, "Europe/Madrid"),
            new Box(42.45, 43.8, -9.4, -1.78, "Europe/Madrid"),
            new Box(30.2, 37.6, 7.5, 11.6, "Africa/Tunis"),
            new Box(21.0, 35.85, -17.2, -1.0, "Africa/Casablanca"),
            new Box(19.5, 33.2, 10.0, 25.0, "Africa/Tripoli"),
            new Box(18.9, 37.1, -8.7, 12.0, "Africa/Algiers"),

            // France, Corsica and Italy.
            new Box(41.3, 43.05, 8.5, 9.6, "Europe/Paris"),
            new Box(42.3, 49.5, -5.2, 7.6, "Europe/Paris"),
            new Box(49.5, 51.1, -2.0, 3.2, "Europe/Paris"),
            new Box(36.6, 41.95, 8.0, 18.6, "Europe/Rome"),
            new Box(41.95, 47.1, 6.6, 13.9, "Europe/Rome"),
            new Box(41.95, 43.0, 13.9, 16.2, "Europe/Rome"),

            // Scandinavia and Finland.
            new Box(69.6, 71.3, 21.0, 31.2, "Europe/Oslo"),
            new Box(57.9, 64.0, 4.5, 11.2, "Europe/Oslo"),
            new Box(65.5, 67.0, 17.0, 24.14, "Europe/Stockholm"),
            new Box(67.0, 68.4, 17.0, 23.5, "Europe/Stockholm"),
            new Box(68.4, 69.1, 17.0, 22.0, "Europe/Stockholm"),
            new Box(54.8, 56.2, 8.0, 12.65, "Europe/Copenhagen"),
            new Box(56.2, 57.8, 8.0, 11.0, "Europe/Copenhagen"),
            new Box(55.3, 62.5, 11.9, 19.5, "Europe/Stockholm"),
            new Box(62.5, 65.5, 11.9, 21.5, "Europe/Stockholm"),
            new Box(59.7, 60.9, 19.5, 27.9, "Europe/Helsinki"),
            new Box(60.9, 70.1, 19.5, 31.6, "Europe/Helsinki"),

            // The Baltic states, Kaliningrad, Belarus, Poland.
            new Box(54.4, 55.3, 19.6, 22.9, "Europe/Kaliningrad"),
            new Box(54.35, 56.45, 20.9, 26.9, "Europe/Vilnius"),
            new Box(53.9, 54.35, 23.5, 26.9, "Europe/Vilnius"),
            new Box(56.45, 58.1, 20.9, 28.3, "Europe/Riga"),
            new Box(58.1, 59.8, 21.7, 28.3, "Europe/Tallinn"),
            new Box(51.9, 56.2, 23.2, 32.8, "Europe/Minsk"),
            new Box(50.0, 54.9, 15.0, 24.2, "Europe/Warsaw"),

            // Moldova, Romania, Ukraine.
            new Box(45.4, 46.95, 28.1, 30.2, "Europe/Chisinau"),
            new Box(46.95, 48.5, 27.6, 30.2, "Europe/Chisinau"),
            new Box(45.0, 48.3, 22.0, 29.7, "Europe/Bucharest"),
            new Box(43.6, 45.0, 22.7, 29.7, "Europe/Bucharest"),
            new Box(45.6, 47.3, 21.0, 22.0, "Europe/Bucharest"),
            new Box(47.7, 49.2, 22.1, 39.0, "Europe/Kyiv"),
            new Box(44.3, 47.7, 28.2, 39.0, "Europe/Kyiv"),
            new Box(49.2, 52.4, 23.7, 35.5, "Europe/Kyiv"),
            new Box(49.2, 50.4, 35.5, 38.2, "Europe/Kyiv"),

            // The Balkans, Greece, Turkey, Cyprus and the Caucasus.
            new Box(39.85, 42.2, 19.2, 20.8, "Europe/Tirane"),
            new Box(40.85, 41.9, 20.8, 23.0, "Europe/Skopje"),
            new Box(41.9, 42.4, 20.8, 22.4, "Europe/Skopje"),
            new Box(40.0, 41.75, 26.55, 29.95, "Europe/Istanbul"),
            new Box(41.2, 42.4, 22.3, 28.6, "Europe/Sofia"),
            new Box(42.4, 44.2, 22.65, 28.6, "Europe/Sofia"),
            new Box(35.85, 36.5, 27.6, 28.3, "Europe/Athens"), // Rhodes
            new Box(36.7, 36.95, 26.9, 27.35, "Europe/Athens"), // Kos
            new Box(37.6, 37.82, 26.55, 27.08, "Europe/Athens"), // Samos
            new Box(38.1, 38.62, 25.8, 26.17, "Europe/Athens"), // Chios
            new Box(38.95, 39.42, 25.8, 26.62, "Europe/Athens"), // Lesbos
            new Box(34.8, 39.5, 19.3, 26.25, "Europe/Athens"),
            new Box(39.5, 41.8, 19.3, 26.15, "Europe/Athens"),
            new Box(34.5, 35.75, 32.2, 34.65, "Asia/Nicosia"),
            new Box(41.5, 43.6, 40.0, 43.5, "Asia/Tbilisi"),
            new Box(41.1, 42.8, 43.5, 46.8, "Asia/Tbilisi"),
            new Box(38.8, 41.3, 43.4, 46.7, "Asia/Yerevan"),
            new Box(38.4, 41.9, 46.7, 50.6, "Asia/Baku"),
            new Box(35.8, 42.2, 26.15, 44.8, "Europe/Istanbul"),

            // Western Russia, then the rest of Central Europe.
            new Box(41.0, 70.0, 27.0, 48.0, "Europe/Moscow"),
            new Box(35.5, 71.5, -10.0, 24.2, "CET"),

            // The United States.
            new Box(31.3, 37.0, -114.8, -109.05, "America/Phoenix"),
            new Box(24.0, 50.0, -125.0, -114.0, "America/Los_Angeles"),
            new Box(24.0, 50.0, -114.0, -102.0, "America/Denver"),
            new Box(24.0, 50.0, -102.0, -87.0, "America/Chicago"),
            new Box(24.0, 50.0, -87.0, -66.0, "America/New_York"),
        };

        /// <summary>The zone of a place.</summary>
        public static MapTimeZone ForPlace(double latitude, double longitude) =>
            TryFromId(IdForPlace(latitude, longitude), out MapTimeZone zone) ? zone : MapTimeZone.Utc;

        /// <summary>
        /// The zone of a map: the one its map.json names when this version
        /// knows it, else the one of its place.
        /// </summary>
        public static MapTimeZone ForMap(string id, double latitude, double longitude) =>
            TryFromId(id, out MapTimeZone zone) ? zone : ForPlace(latitude, longitude);

        /// <summary>
        /// The IANA name of a place's zone, such as "Europe/Lisbon"; the
        /// nautical "Etc/GMT-1" style name where the table has none; "Etc/UTC"
        /// for no place.
        /// </summary>
        public static string IdForPlace(double latitude, double longitude)
        {
            if (double.IsNaN(latitude) || double.IsNaN(longitude))
            {
                return "Etc/UTC";
            }

            foreach (Box box in s_Boxes)
            {
                if (box.Contains(latitude, longitude))
                {
                    return box.Id;
                }
            }

            int hours = (int)Math.Round(longitude / 15.0);
            // POSIX signs: Etc/GMT-1 is one hour ahead of UTC.
            return hours == 0 ? "Etc/GMT" : "Etc/GMT" + (hours > 0 ? "-" : "+") + Math.Abs(hours).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>The rules of a named zone: one of the table's, "UTC", "Etc/UTC", "Etc/GMT" or "Etc/GMT±N". False for others.</summary>
        public static bool TryFromId(string id, out MapTimeZone zone)
        {
            zone = MapTimeZone.Utc;
            if (string.IsNullOrWhiteSpace(id))
            {
                return false;
            }

            id = id.Trim();
            foreach (Zone z in s_Zones)
            {
                if (string.Equals(z.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    zone = z.Rules;
                    return true;
                }
            }

            if (string.Equals(id, "UTC", StringComparison.OrdinalIgnoreCase) || string.Equals(id, "Etc/GMT", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            const string prefix = "Etc/GMT";
            if (id.Length > prefix.Length + 1 && id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (id[prefix.Length] == '+' || id[prefix.Length] == '-') &&
                int.TryParse(id.Substring(prefix.Length + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int hours) &&
                hours <= 14)
            {
                zone = new MapTimeZone((id[prefix.Length] == '-' ? hours : -hours) * 60, DaylightSaving.None);
                return true;
            }

            return false;
        }

        /// <summary>"UTC+1", "UTC-3:30", "UTC" for an offset in minutes.</summary>
        public static string OffsetText(int offsetMinutes)
        {
            if (offsetMinutes == 0)
            {
                return "UTC";
            }

            int abs = Math.Abs(offsetMinutes);
            string text = "UTC" + (offsetMinutes > 0 ? "+" : "-") + (abs / 60).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return abs % 60 == 0 ? text : text + ":" + (abs % 60).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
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
