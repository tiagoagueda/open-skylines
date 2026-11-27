using System;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// One star of the drawn star field: a unit vector in the equatorial
    /// frame (X towards right ascension 0h on the celestial equator, Y towards
    /// 6h, Z towards the north celestial pole), its visual magnitude and a
    /// colour from -1 (blue-white) to 1 (orange).
    /// </summary>
    public readonly struct Star
    {
        public readonly float X, Y, Z;
        public readonly float Magnitude;
        public readonly float Colour;

        public Star(float x, float y, float z, float magnitude, float colour)
        {
            X = x;
            Y = y;
            Z = z;
            Magnitude = magnitude;
            Colour = colour;
        }
    }

    /// <summary>
    /// A 3×3 rotation (or reflection) as nine doubles, row by row:
    /// <c>world = M · v</c>.
    /// </summary>
    public readonly struct SkyMatrix
    {
        public readonly double M00, M01, M02, M10, M11, M12, M20, M21, M22;

        public SkyMatrix(double m00, double m01, double m02, double m10, double m11, double m12, double m20, double m21, double m22)
        {
            M00 = m00; M01 = m01; M02 = m02;
            M10 = m10; M11 = m11; M12 = m12;
            M20 = m20; M21 = m21; M22 = m22;
        }

        public (double X, double Y, double Z) Apply(double x, double y, double z) =>
            (M00 * x + M01 * y + M02 * z, M10 * x + M11 * y + M12 * z, M20 * x + M21 * y + M22 * z);
    }

    /// <summary>
    /// The night sky's pure maths for the drawn stars and moon: where the
    /// star sphere stands for the map's latitude and the sidereal time, a
    /// fixed random star field, how much of it shows through twilight and
    /// haze, and which side of the moon's disc the sun lights. Plain double
    /// maths, no Unity, tested in .NET (<c>NightSkyTests</c>).
    ///
    /// World axes as everywhere in the sky: X east, Y up, Z north.
    /// </summary>
    public static class NightSky
    {
        /// <summary>Stars from this magnitude down are drawn (about what a dark suburban sky shows).</summary>
        public const float FaintestMagnitude = 5.5f;

        /// <summary>The brightest drawn star (Sirius is -1.5).</summary>
        public const float BrightestMagnitude = -1.0f;

        /// <summary>Local mean sidereal time, degrees: Greenwich's plus the east longitude.</summary>
        public static double LocalSiderealDegrees(long utcMs, double longitude) =>
            Astronomy.Wrap360(Astronomy.SiderealDegrees(Astronomy.JulianDay(utcMs)) + longitude);

        /// <summary>
        /// The matrix that takes an equatorial unit vector (see <see cref="Star"/>)
        /// to the world direction it is seen in from <paramref name="latitude"/>
        /// at local sidereal time <paramref name="localSiderealDegrees"/>. The
        /// north celestial pole sits due north at the latitude's height and the
        /// sky turns about it once a sidereal day, east to west. It has
        /// determinant -1 (the sky seen from inside), so it is passed to shaders
        /// as a matrix, not a quaternion.
        /// </summary>
        public static SkyMatrix EquatorialToWorld(double latitude, double localSiderealDegrees)
        {
            double phi = Astronomy.Rad(latitude), l = Astronomy.Rad(localSiderealDegrees);
            double sp = Math.Sin(phi), cp = Math.Cos(phi), sl = Math.Sin(l), cl = Math.Cos(l);
            // Hour angle H = LST - RA: east = -cosδ sinH, up = sinδ sinφ + cosδ cosH cosφ,
            // north = sinδ cosφ - cosδ cosH sinφ, written for the vector (cosδ cosα, cosδ sinα, sinδ).
            return new SkyMatrix(
                -sl, cl, 0.0,
                cp * cl, cp * sl, sp,
                -sp * cl, -sp * sl, cp);
        }

        /// <summary>Equatorial unit vector of right ascension and declination, degrees.</summary>
        public static (double X, double Y, double Z) Equatorial(double rightAscensionDegrees, double declinationDegrees)
        {
            double a = Astronomy.Rad(rightAscensionDegrees), d = Astronomy.Rad(declinationDegrees);
            return (Math.Cos(d) * Math.Cos(a), Math.Cos(d) * Math.Sin(a), Math.Sin(d));
        }

        /// <summary>
        /// A fixed random star field, the same on every map (the stars are the
        /// same everywhere; the latitude and the time only turn them): evenly
        /// spread over the sphere, with about three times as many stars per
        /// magnitude fainter, as in the real sky.
        /// </summary>
        public static Star[] GenerateStars(int count, uint seed = 0x5743A5u)
        {
            var random = new SkyRandom(seed, 0x57A2u, 0);
            var stars = new Star[count];
            // Cumulative count N(<m) grows as 10^(0.47 m); invert it for m.
            double lo = Math.Pow(10.0, 0.47 * BrightestMagnitude), hi = Math.Pow(10.0, 0.47 * FaintestMagnitude);
            for (int i = 0; i < count; i++)
            {
                double z = random.NextFloat() * 2.0 - 1.0;
                double a = random.NextFloat() * 2.0 * Math.PI;
                double r = Math.Sqrt(Math.Max(0.0, 1.0 - z * z));
                double m = Math.Log10(lo + random.NextFloat() * (hi - lo)) / 0.47;
                float colour = Climate.Clamp01((random.NextFloat() + random.NextFloat()) * 0.5f) * 2f - 1f;
                stars[i] = new Star((float)(r * Math.Cos(a)), (float)(r * Math.Sin(a)), (float)z, (float)m, colour);
            }

            return stars;
        }

        /// <summary>
        /// Drawn brightness of a star from 0 to 1: its light (2.512 times per
        /// magnitude, magnitude 0 is 1) on a square-root curve, so the faint
        /// ones still show as faint points on a screen.
        /// </summary>
        public static float StarBrightness(float magnitude)
        {
            double flux = Math.Pow(10.0, -0.4 * magnitude);
            return Climate.Clamp01((float)Math.Sqrt(flux));
        }

        /// <summary>
        /// How much of the star field shows, 0 to 1: none while the sun is less
        /// than 3° down, all of it from 14° down (near astronomical night),
        /// less in haze and none in fog. Clouds hide stars where they are, in
        /// the shader.
        /// </summary>
        public static float StarVisibility(double sunElevationDegrees, float visibilityMetres)
        {
            double t = Math.Max(0.0, Math.Min(1.0, (-3.0 - sunElevationDegrees) / 11.0));
            float twilight = (float)(t * t * (3.0 - 2.0 * t));
            float haze = Climate.Clamp01((visibilityMetres - 1000f) / 9000f);
            return twilight * haze;
        }

        /// <summary>
        /// The sun's direction in the moon disc's own frame, as the moon is
        /// drawn: X to the disc's right (the horizontal across the line of
        /// sight), Y up the disc, Z from the moon towards the viewer. Lighting a
        /// half sphere with it gives the phase and which side is lit: Z is 1 at
        /// full moon and -1 at new moon. The shader builds the same frame.
        /// </summary>
        public static (double X, double Y, double Z) MoonSunInDiscFrame(in SkyPosition moon, in SkyPosition sun)
        {
            double fx = moon.DirX, fy = moon.DirY, fz = moon.DirZ;
            // right = up × forward, up' = forward × right (Unity's arithmetic).
            double rx = fz, rz = -fx;
            double rl = Math.Sqrt(rx * rx + rz * rz);
            if (rl < 1e-9)
            {
                rx = 1.0;
                rz = 0.0;
                rl = 1.0;
            }

            rx /= rl;
            rz /= rl;
            double ux = fy * rz, uy = fz * rx - fx * rz, uz = -fy * rx;
            double sx = sun.DirX, sy = sun.DirY, sz = sun.DirZ;
            return (sx * rx + sz * rz, sx * ux + sy * uy + sz * uz, -(sx * fx + sy * fy + sz * fz));
        }

        /// <summary>Lit fraction of the moon's disc from the angle between moon and sun as seen from the ground.</summary>
        public static double MoonLitFraction(in SkyPosition moon, in SkyPosition sun) =>
            (1.0 + MoonSunInDiscFrame(moon, sun).Z) * 0.5;
    }
}
