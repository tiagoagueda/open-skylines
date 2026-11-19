using System;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// Where a body is in the sky, seen from a place on the ground. Azimuth is
    /// measured clockwise from true north (90 = east), elevation above the
    /// horizon. Map axes are X east, Y up, Z north, so <see cref="DirX"/>,
    /// <see cref="DirY"/> and <see cref="DirZ"/> point from the ground towards
    /// the body in world space.
    /// </summary>
    public readonly struct SkyPosition
    {
        public readonly double AzimuthDegrees;
        public readonly double ElevationDegrees;

        public SkyPosition(double azimuthDegrees, double elevationDegrees)
        {
            AzimuthDegrees = azimuthDegrees;
            ElevationDegrees = elevationDegrees;
        }

        public bool AboveHorizon => ElevationDegrees > 0.0;

        public double DirX => Math.Cos(Astronomy.Rad(ElevationDegrees)) * Math.Sin(Astronomy.Rad(AzimuthDegrees));
        public double DirY => Math.Sin(Astronomy.Rad(ElevationDegrees));
        public double DirZ => Math.Cos(Astronomy.Rad(ElevationDegrees)) * Math.Cos(Astronomy.Rad(AzimuthDegrees));

        public override string ToString() => $"az {AzimuthDegrees:0.0}°, el {ElevationDegrees:0.0}°";
    }

    /// <summary>The moon's place in the sky and how much of it is lit.</summary>
    public readonly struct MoonState
    {
        public readonly SkyPosition Position;

        /// <summary>Lit fraction of the disc: 0 at new moon, 1 at full moon.</summary>
        public readonly double Illumination;

        /// <summary>True from new moon to full moon.</summary>
        public readonly bool Waxing;

        /// <summary>Days since the last new moon, 0 to about 29.5.</summary>
        public readonly double AgeDays;

        public readonly double DistanceKm;

        public MoonState(SkyPosition position, double illumination, bool waxing, double ageDays, double distanceKm)
        {
            Position = position;
            Illumination = illumination;
            Waxing = waxing;
            AgeDays = ageDays;
            DistanceKm = distanceKm;
        }
    }

    /// <summary>
    /// Sun and moon positions for a place and a moment, from the low-precision
    /// formulas in Jean Meeus, <i>Astronomical Algorithms</i> (chapters 25 and
    /// 47, truncated): the sun to about 0.01°, the moon to a few arcminutes,
    /// which is far below what a player can see. Plain double maths, no Unity,
    /// so it is tested as plain .NET.
    ///
    /// Times are UTC milliseconds since 1 January 1970; convert the calendar's
    /// local time with <see cref="TimeZones"/> first.
    /// </summary>
    public static class Astronomy
    {
        public const double MeanSynodicMonthDays = 29.530588853;

        /// <summary>Apparent radius of the sun's disc; sunrise is when its top edge clears the horizon.</summary>
        public const double SunRadiusDegrees = 0.2666;

        /// <summary>Refraction lifts a body on the horizon by about this much.</summary>
        public const double HorizonRefractionDegrees = 0.5667;

        /// <summary>Elevation of the sun's centre at the official sunrise and sunset.</summary>
        public const double SunriseElevationDegrees = -(SunRadiusDegrees + HorizonRefractionDegrees);

        public static double Rad(double degrees) => degrees * (Math.PI / 180.0);
        public static double Deg(double radians) => radians * (180.0 / Math.PI);

        /// <summary>Angle in [0, 360).</summary>
        public static double Wrap360(double degrees)
        {
            double r = degrees % 360.0;
            return r < 0.0 ? r + 360.0 : r;
        }

        public static float Wrap360Float(float degrees)
        {
            float r = degrees % 360f;
            return r < 0f ? r + 360f : r;
        }

        public static double JulianDay(long utcMs) => 2440587.5 + utcMs / 86_400_000.0;

        static double Centuries(double julianDay) => (julianDay - 2451545.0) / 36525.0;

        /// <summary>Greenwich mean sidereal time, degrees.</summary>
        public static double SiderealDegrees(double julianDay)
        {
            double t = Centuries(julianDay);
            return Wrap360(280.46061837 + 360.98564736629 * (julianDay - 2451545.0) + t * t * (0.000387933 - t / 38710000.0));
        }

        /// <summary>Obliquity of the ecliptic, degrees.</summary>
        static double Obliquity(double t)
        {
            double omega = 125.04 - 1934.136 * t;
            double mean = 23.0 + (26.0 + (21.448 - t * (46.815 + t * (0.00059 - t * 0.001813))) / 60.0) / 60.0;
            return mean + 0.00256 * Math.Cos(Rad(omega));
        }

        /// <summary>The sun's apparent ecliptic longitude, degrees.</summary>
        static double SunLongitude(double t)
        {
            double l0 = Wrap360(280.46646 + t * (36000.76983 + t * 0.0003032));
            double m = Rad(357.52911 + t * (35999.05029 - 0.0001537 * t));
            double c = Math.Sin(m) * (1.914602 - t * (0.004817 + 0.000014 * t))
                       + Math.Sin(2 * m) * (0.019993 - 0.000101 * t)
                       + Math.Sin(3 * m) * 0.000289;
            double omega = 125.04 - 1934.136 * t;
            return Wrap360(l0 + c - 0.00569 - 0.00478 * Math.Sin(Rad(omega)));
        }

        /// <summary>Ecliptic longitude and latitude to right ascension and declination, degrees.</summary>
        static void ToEquatorial(double longitude, double latitude, double obliquity, out double ra, out double dec)
        {
            double l = Rad(longitude), b = Rad(latitude), e = Rad(obliquity);
            ra = Wrap360(Deg(Math.Atan2(Math.Sin(l) * Math.Cos(e) - Math.Tan(b) * Math.Sin(e), Math.Cos(l))));
            dec = Deg(Math.Asin(Math.Sin(b) * Math.Cos(e) + Math.Cos(b) * Math.Sin(e) * Math.Sin(l)));
        }

        /// <summary>Right ascension and declination to azimuth (from north, clockwise) and elevation.</summary>
        static SkyPosition ToHorizontal(double ra, double dec, double julianDay, double latitude, double longitude)
        {
            double hourAngle = Rad(SiderealDegrees(julianDay) + longitude - ra);
            double phi = Rad(latitude), d = Rad(dec);
            double elevation = Math.Asin(Math.Sin(phi) * Math.Sin(d) + Math.Cos(phi) * Math.Cos(d) * Math.Cos(hourAngle));
            double azimuth = Math.Atan2(Math.Sin(hourAngle), Math.Cos(hourAngle) * Math.Sin(phi) - Math.Tan(d) * Math.Cos(phi));
            return new SkyPosition(Wrap360(Deg(azimuth) + 180.0), Deg(elevation));
        }

        /// <summary>The sun's centre, geometric (no refraction).</summary>
        public static SkyPosition Sun(long utcMs, double latitude, double longitude)
        {
            double jd = JulianDay(utcMs);
            double t = Centuries(jd);
            ToEquatorial(SunLongitude(t), 0.0, Obliquity(t), out double ra, out double dec);
            return ToHorizontal(ra, dec, jd, latitude, longitude);
        }

        /// <summary>The sun's declination, degrees: +23.4 at the June solstice.</summary>
        public static double SunDeclination(long utcMs)
        {
            double t = Centuries(JulianDay(utcMs));
            ToEquatorial(SunLongitude(t), 0.0, Obliquity(t), out _, out double dec);
            return dec;
        }

        /// <summary>The moon's centre as seen from the ground (parallax included), its phase and distance.</summary>
        public static MoonState Moon(long utcMs, double latitude, double longitude)
        {
            double jd = JulianDay(utcMs);
            double t = Centuries(jd);

            double lp = Wrap360(218.3164477 + 481267.88123421 * t);
            double d = Rad(Wrap360(297.8501921 + 445267.1114034 * t));
            double m = Rad(Wrap360(357.5291092 + 35999.0502909 * t));
            double mp = Rad(Wrap360(134.9633964 + 477198.8675055 * t));
            double f = Rad(Wrap360(93.2720950 + 483202.0175233 * t));
            double e = 1.0 - 0.002516 * t;

            double lon = lp
                + 6.288774 * Math.Sin(mp)
                + 1.274027 * Math.Sin(2 * d - mp)
                + 0.658314 * Math.Sin(2 * d)
                + 0.213618 * Math.Sin(2 * mp)
                - 0.185116 * e * Math.Sin(m)
                - 0.114332 * Math.Sin(2 * f)
                + 0.058793 * Math.Sin(2 * d - 2 * mp)
                + 0.057066 * e * Math.Sin(2 * d - m - mp)
                + 0.053322 * Math.Sin(2 * d + mp)
                + 0.045758 * e * Math.Sin(2 * d - m)
                - 0.040923 * e * Math.Sin(m - mp)
                - 0.034720 * Math.Sin(d)
                - 0.030383 * e * Math.Sin(m + mp);
            double lat =
                5.128122 * Math.Sin(f)
                + 0.280602 * Math.Sin(mp + f)
                + 0.277693 * Math.Sin(mp - f)
                + 0.173237 * Math.Sin(2 * d - f)
                + 0.055413 * Math.Sin(2 * d - mp + f)
                + 0.046271 * Math.Sin(2 * d - mp - f);
            double distance = 385000.56
                - 20905.355 * Math.Cos(mp)
                - 3699.111 * Math.Cos(2 * d - mp)
                - 2955.968 * Math.Cos(2 * d)
                - 569.925 * Math.Cos(2 * mp);

            ToEquatorial(lon, lat, Obliquity(t), out double ra, out double dec);
            SkyPosition geocentric = ToHorizontal(ra, dec, jd, latitude, longitude);

            // Seen from the surface the moon sits up to about 1° lower than from
            // the earth's centre.
            double parallax = Deg(Math.Asin(6378.14 / distance * Math.Cos(Rad(geocentric.ElevationDegrees))));
            var position = new SkyPosition(geocentric.AzimuthDegrees, geocentric.ElevationDegrees - parallax);

            // Phase from the elongation between moon and sun.
            double sunLon = SunLongitude(t);
            double elongation = Wrap360(lon - sunLon);
            double cosPsi = Math.Cos(Rad(lat)) * Math.Cos(Rad(elongation));
            double illumination = (1.0 - cosPsi) * 0.5;
            double age = elongation / 360.0 * MeanSynodicMonthDays;
            return new MoonState(position, illumination, elongation < 180.0, age, distance);
        }

        /// <summary>
        /// UTC milliseconds of the next moment after <paramref name="fromUtcMs"/>
        /// that the sun's centre crosses <paramref name="elevationDegrees"/>
        /// going up (rising) or down, searched minute by minute over up to two
        /// days; null in polar day or night.
        /// </summary>
        public static long? NextSunCrossing(long fromUtcMs, double latitude, double longitude, bool rising,
            double elevationDegrees = SunriseElevationDegrees)
        {
            const long step = 10 * 60_000L;
            double previous = Sun(fromUtcMs, latitude, longitude).ElevationDegrees - elevationDegrees;
            for (long t = fromUtcMs + step; t <= fromUtcMs + 2 * 86_400_000L; t += step)
            {
                double now = Sun(t, latitude, longitude).ElevationDegrees - elevationDegrees;
                if (rising ? previous < 0 && now >= 0 : previous > 0 && now <= 0)
                {
                    // Refine by bisection to the second.
                    long lo = t - step, hi = t;
                    while (hi - lo > 1000)
                    {
                        long mid = (lo + hi) / 2;
                        double v = Sun(mid, latitude, longitude).ElevationDegrees - elevationDegrees;
                        if ((v >= 0) == rising)
                        {
                            hi = mid;
                        }
                        else
                        {
                            lo = mid;
                        }
                    }

                    return hi;
                }

                previous = now;
            }

            return null;
        }
    }
}
