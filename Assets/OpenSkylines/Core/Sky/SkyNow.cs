using System;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// The sky over a map at one calendar moment: sun, moon, season, how dark
    /// it is and whether lights are on. Pure function of the place, the zone
    /// and the calendar time, so the simulation and the views agree.
    /// </summary>
    public readonly struct SkyNow
    {
        public readonly long LocalMs;
        public readonly long UtcMs;
        public readonly SkyPosition Sun;
        public readonly MoonState Moon;
        public readonly Season Season;

        public SkyNow(long localMs, long utcMs, SkyPosition sun, MoonState moon, Season season)
        {
            LocalMs = localMs;
            UtcMs = utcMs;
            Sun = sun;
            Moon = moon;
            Season = season;
        }

        public static SkyNow At(long calendarMs, double latitude, double longitude, in MapTimeZone zone)
        {
            if (double.IsNaN(latitude) || double.IsNaN(longitude))
            {
                latitude = ClimateCatalog.DefaultLatitude;
                longitude = ClimateCatalog.DefaultLongitude;
            }

            long utc = TimeZones.ToUtc(zone, calendarMs);
            CalendarDate date = GameCalendar.ToDate(calendarMs);
            return new SkyNow(calendarMs, utc,
                Astronomy.Sun(utc, latitude, longitude),
                Astronomy.Moon(utc, latitude, longitude),
                GameCalendar.SeasonOf(date.Month, latitude < 0));
        }

        /// <summary>Daylight from 0 (sun 6° or more below the horizon: night) to 1 (sun 6° or more above it).</summary>
        public double Daylight => Smooth(-6.0, 6.0, Sun.ElevationDegrees);

        public bool IsNight => Sun.ElevationDegrees < -6.0;

        static double Smooth(double edge0, double edge1, double x)
        {
            double t = Math.Max(0.0, Math.Min(1.0, (x - edge0) / (edge1 - edge0)));
            return t * t * (3.0 - 2.0 * t);
        }
    }

    /// <summary>
    /// When the city's lights are on. Street lamps follow the light outside
    /// (photocells): on a little before sunset, earlier under heavy cloud or
    /// fog. Windows follow people: homes light up in the evening and early
    /// morning, offices and shops during opening hours. Buildings read
    /// <see cref="WindowLitShare"/>; the street-lamp view reads <see cref="StreetLights"/>.
    /// </summary>
    public static class NightLights
    {
        /// <summary>Street lamps from 0 (off) to 1 (all on).</summary>
        public static float StreetLights(double sunElevationDegrees, in WeatherState w)
        {
            // Darker sky switches the photocells earlier: clouds and fog are worth a few degrees of sun.
            double gloom = 3.0 * w.CloudCover + (w.Visibility < 1000f ? 3.0 : 0.0);
            double t = (4.0 - (sunElevationDegrees - gloom)) / 4.0;
            return (float)Math.Max(0.0, Math.Min(1.0, t));
        }

        /// <summary>Kinds of buildings with different hours.</summary>
        public enum Use : byte
        {
            Home,
            Office,
            Shop,
            Industry,
        }

        // Share of windows lit per hour of day, when it is dark outside.
        static readonly float[] s_Home =
        {
            0.12f, 0.06f, 0.04f, 0.03f, 0.03f, 0.05f, 0.20f, 0.35f, 0.20f, 0.10f, 0.08f, 0.08f,
            0.10f, 0.10f, 0.10f, 0.12f, 0.20f, 0.40f, 0.60f, 0.70f, 0.70f, 0.60f, 0.42f, 0.25f,
        };

        static readonly float[] s_Office =
        {
            0.04f, 0.03f, 0.03f, 0.03f, 0.03f, 0.04f, 0.10f, 0.40f, 0.80f, 0.90f, 0.90f, 0.90f,
            0.85f, 0.90f, 0.90f, 0.90f, 0.85f, 0.70f, 0.45f, 0.25f, 0.15f, 0.10f, 0.06f, 0.05f,
        };

        static readonly float[] s_Shop =
        {
            0.10f, 0.10f, 0.10f, 0.10f, 0.10f, 0.10f, 0.10f, 0.20f, 0.50f, 0.90f, 0.95f, 0.95f,
            0.95f, 0.95f, 0.95f, 0.95f, 0.95f, 0.95f, 0.95f, 0.90f, 0.70f, 0.40f, 0.20f, 0.12f,
        };

        static readonly float[] s_Industry =
        {
            0.40f, 0.40f, 0.40f, 0.40f, 0.40f, 0.45f, 0.70f, 0.85f, 0.85f, 0.85f, 0.85f, 0.85f,
            0.85f, 0.85f, 0.85f, 0.85f, 0.85f, 0.80f, 0.60f, 0.50f, 0.45f, 0.40f, 0.40f, 0.40f,
        };

        /// <summary>
        /// Share of a building's windows that are lit, 0 to 1: the hour's
        /// occupancy, seen only when it is dark enough outside for lights to show.
        /// </summary>
        public static float WindowLitShare(Use use, double hourOfDay, float darkness)
        {
            float[] table = use switch
            {
                Use.Office => s_Office,
                Use.Shop => s_Shop,
                Use.Industry => s_Industry,
                _ => s_Home,
            };
            int h0 = ((int)Math.Floor(hourOfDay) % 24 + 24) % 24;
            int h1 = (h0 + 1) % 24;
            float f = (float)(hourOfDay - Math.Floor(hourOfDay));
            float occupancy = table[h0] + (table[h1] - table[h0]) * f;
            return occupancy * Climate.Clamp01(darkness);
        }
    }
}
