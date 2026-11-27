using System;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Tests
{
    /// <summary>The drawn sky's maths: the turning star sphere, the star field, the moon's lit side and the cloud layer.</summary>
    public class NightSkyTests
    {
        const double LisbonLat = 38.7223, LisbonLon = -9.1393;

        static long Utc(int y, int mo, int d, int h = 0, int mi = 0) => GameCalendar.ToMilliseconds(y, mo, d, h, mi);

        [TestCase(38.7)]
        [TestCase(-33.9)]
        [TestCase(0.0)]
        public void CelestialPoleStandsDueNorthAtTheLatitudesHeight(double latitude)
        {
            SkyMatrix m = NightSky.EquatorialToWorld(latitude, 123.0);
            (double x, double y, double z) = m.Apply(0, 0, 1);
            double phi = latitude * Math.PI / 180.0;
            Assert.That(x, Is.EqualTo(0).Within(1e-12));
            Assert.That(y, Is.EqualTo(Math.Sin(phi)).Within(1e-12), "the pole's height is the latitude");
            Assert.That(z, Is.EqualTo(Math.Cos(phi)).Within(1e-12), "north is +Z");
        }

        [Test]
        public void StarDirectionsAgreeWithTheHorizontalFormula()
        {
            var random = new Random(7);
            for (int i = 0; i < 200; i++)
            {
                double lat = random.NextDouble() * 160 - 80, lst = random.NextDouble() * 360;
                double ra = random.NextDouble() * 360, dec = random.NextDouble() * 170 - 85;
                double h = (lst - ra) * Math.PI / 180.0, phi = lat * Math.PI / 180.0, d = dec * Math.PI / 180.0;
                double el = Math.Asin(Math.Sin(phi) * Math.Sin(d) + Math.Cos(phi) * Math.Cos(d) * Math.Cos(h));
                double az = Math.Atan2(Math.Sin(h), Math.Cos(h) * Math.Sin(phi) - Math.Tan(d) * Math.Cos(phi)) * 180.0 / Math.PI + 180.0;
                var expected = new SkyPosition(az, el * 180.0 / Math.PI);

                (double ex, double ey, double ez) = NightSky.Equatorial(ra, dec);
                (double x, double y, double z) = NightSky.EquatorialToWorld(lat, lst).Apply(ex, ey, ez);
                Assert.That(x, Is.EqualTo(expected.DirX).Within(1e-9));
                Assert.That(y, Is.EqualTo(expected.DirY).Within(1e-9));
                Assert.That(z, Is.EqualTo(expected.DirZ).Within(1e-9));
            }
        }

        [Test]
        public void SkyTurnsOnceASiderealDayFromEastToWest()
        {
            long t = Utc(2026, 11, 27, 22);
            double lst = NightSky.LocalSiderealDegrees(t, LisbonLon);
            double hourLater = NightSky.LocalSiderealDegrees(t + 3_600_000L, LisbonLon);
            Assert.That(Astronomy.Wrap360(hourLater - lst), Is.EqualTo(15.041).Within(0.001), "15° an hour, a little more than the sun");
            long siderealDay = (long)(86164.0905 * 1000);
            double dayLater = NightSky.LocalSiderealDegrees(t + siderealDay, LisbonLon);
            Assert.That(Math.Abs(Astronomy.Wrap360(dayLater - lst + 180) - 180), Is.LessThan(0.01));

            // A star on the meridian, due south, is west of it a little later.
            (double ex, double ey, double ez) = NightSky.Equatorial(lst, 0);
            (double x0, _, double z0) = NightSky.EquatorialToWorld(LisbonLat, lst).Apply(ex, ey, ez);
            Assert.That(x0, Is.EqualTo(0).Within(1e-9));
            Assert.That(z0, Is.LessThan(0), "due south");
            (double x1, _, _) = NightSky.EquatorialToWorld(LisbonLat, hourLater).Apply(ex, ey, ez);
            Assert.That(x1, Is.LessThan(0), "moving west (-X)");
        }

        [Test]
        public void SiderealTimeLinesTheSunUpWithItsMeridianAtNoon()
        {
            // At the sun's highest the local sidereal time is its right ascension: the sun is on the meridian.
            long noon = Utc(2026, 3, 20, 12, 44);
            double lst = NightSky.LocalSiderealDegrees(noon, LisbonLon);
            SkyPosition sun = Astronomy.Sun(noon, LisbonLat, LisbonLon);
            double dec = Astronomy.SunDeclination(noon);
            (double ex, double ey, double ez) = NightSky.Equatorial(lst, dec);
            (double x, double y, double z) = NightSky.EquatorialToWorld(LisbonLat, lst).Apply(ex, ey, ez);
            Assert.That(x, Is.EqualTo(sun.DirX).Within(0.02));
            Assert.That(y, Is.EqualTo(sun.DirY).Within(0.02));
            Assert.That(z, Is.EqualTo(sun.DirZ).Within(0.02));
        }

        [Test]
        public void StarFieldIsEvenAndFaintStarsOutnumberBrightOnes()
        {
            Star[] stars = NightSky.GenerateStars(4000);
            Star[] again = NightSky.GenerateStars(4000);
            double meanZ = 0;
            int bright = 0, faint = 0;
            for (int i = 0; i < stars.Length; i++)
            {
                Star s = stars[i];
                Assert.That(s.X * s.X + s.Y * s.Y + s.Z * s.Z, Is.EqualTo(1).Within(1e-4));
                Assert.That(s.Magnitude, Is.InRange(NightSky.BrightestMagnitude - 0.01f, NightSky.FaintestMagnitude + 0.01f));
                Assert.That(s.Colour, Is.InRange(-1f, 1f));
                Assert.That(again[i].X, Is.EqualTo(s.X), "the same sky every time");
                meanZ += s.Z;
                bright += s.Magnitude < 2f ? 1 : 0;
                faint += s.Magnitude >= 4f ? 1 : 0;
            }

            Assert.That(meanZ / stars.Length, Is.EqualTo(0).Within(0.05), "as many in the north as in the south");
            Assert.That(bright * 10, Is.LessThan(faint));
            Assert.That(bright, Is.GreaterThan(0));
            Assert.That(NightSky.StarBrightness(-1f), Is.EqualTo(1f));
            Assert.That(NightSky.StarBrightness(5.5f), Is.GreaterThan(0f).And.LessThan(NightSky.StarBrightness(2f)));
        }

        [Test]
        public void StarsComeOutAsTwilightEndsAndHideInFog()
        {
            Assert.That(NightSky.StarVisibility(5, 30000), Is.EqualTo(0));
            Assert.That(NightSky.StarVisibility(-2, 30000), Is.EqualTo(0));
            Assert.That(NightSky.StarVisibility(-8, 30000), Is.GreaterThan(0).And.LessThan(1));
            Assert.That(NightSky.StarVisibility(-15, 30000), Is.EqualTo(1));
            Assert.That(NightSky.StarVisibility(-20, 500), Is.EqualTo(0), "fog");
            Assert.That(NightSky.StarVisibility(-20, 5000), Is.LessThan(1), "haze");
        }

        [Test]
        public void MoonIsLitOnTheSunsSide()
        {
            var south = new SkyPosition(180, 30);
            // Full moon: the sun is opposite.
            Assert.That(NightSky.MoonLitFraction(south, new SkyPosition(0, -30)), Is.EqualTo(1).Within(1e-9));
            Assert.That(NightSky.MoonSunInDiscFrame(south, new SkyPosition(0, -30)).Z, Is.EqualTo(1).Within(1e-9));
            // New moon: the sun is behind it.
            Assert.That(NightSky.MoonLitFraction(south, south), Is.EqualTo(0).Within(1e-9));

            // An evening first quarter seen from the north: moon in the south, sun set in the west.
            // Looking south, west is on the right, so the right side is lit.
            (double x, double y, double z) = NightSky.MoonSunInDiscFrame(south, new SkyPosition(270, -5));
            Assert.That(x, Is.GreaterThan(0.9));
            Assert.That(y, Is.LessThan(0), "the sun is below, so the lit side tilts down");
            Assert.That(Math.Abs(z), Is.LessThan(0.6));
            Assert.That(x * x + y * y + z * z, Is.EqualTo(1).Within(1e-9));

            // A moon straight overhead still has a frame.
            (double ox, double oy, double oz) = NightSky.MoonSunInDiscFrame(new SkyPosition(0, 90), new SkyPosition(90, 0));
            Assert.That(ox * ox + oy * oy + oz * oz, Is.EqualTo(1).Within(1e-9));
        }

        [Test]
        public void MoonLitFractionMatchesTheMoonsPhase()
        {
            for (int day = 1; day <= 30; day += 3)
            {
                long t = Utc(2026, 11, day, 21);
                MoonState moon = Astronomy.Moon(t, LisbonLat, LisbonLon);
                SkyPosition sun = Astronomy.Sun(t, LisbonLat, LisbonLon);
                Assert.That(NightSky.MoonLitFraction(moon.Position, sun), Is.EqualTo(moon.Illumination).Within(0.03), $"day {day}");
            }
        }

        [TestCase(0.2f)]
        [TestCase(0.5f)]
        [TestCase(0.8f)]
        public void CloudLayerCoversTheWeathersShareOfTheSky(float cover)
        {
            var layer = new CloudLayer(128);
            float threshold = layer.Threshold(cover);
            int cloudy = 0;
            for (int y = 0; y < layer.Size; y++)
            {
                for (int x = 0; x < layer.Size; x++)
                {
                    cloudy += layer.DensityAt(x, y, threshold) > 0.5f ? 1 : 0;
                }
            }

            Assert.That(cloudy / (float)(layer.Size * layer.Size), Is.EqualTo(cover).Within(0.02));
        }

        [Test]
        public void ClearAndOvercastSkiesAreEvenAndTheLayerTiles()
        {
            var layer = new CloudLayer(64);
            float clear = layer.Threshold(0f), overcast = layer.Threshold(1f);
            float worstSeam = 0f;
            for (int y = 0; y < layer.Size; y++)
            {
                for (int x = 0; x < layer.Size; x++)
                {
                    Assert.That(layer.DensityAt(x, y, clear), Is.EqualTo(0f));
                    Assert.That(layer.DensityAt(x, y, overcast), Is.EqualTo(1f));
                }

                worstSeam = Math.Max(worstSeam, Math.Abs(layer.NoiseAt(layer.Size - 1, y) - layer.NoiseAt(0, y)));
            }

            Assert.That(worstSeam, Is.LessThan(0.15f), "no seam where the tile repeats");
            Assert.Throws<ArgumentOutOfRangeException>(() => new CloudLayer(100));
        }

        [Test]
        public void CloudShadowsFadeAsTheSkyClosesOver()
        {
            Assert.That(CloudLayer.ShadowTransmission(0f, 0.4f), Is.EqualTo(1f));
            Assert.That(CloudLayer.ShadowTransmission(1f, 0.4f), Is.LessThan(0.5f));
            Assert.That(CloudLayer.ShadowTransmission(1f, 1f), Is.EqualTo(1f), "overcast is evenly dim, not patchy");
            Assert.That(CloudLayer.ShadowTransmission(1f, 0.9f), Is.GreaterThan(CloudLayer.ShadowTransmission(1f, 0.5f)));
        }

        [Test]
        public void CloudsDriftDownwind()
        {
            (double x, double z) = CloudLayer.Drift(270f, 10f, 10.0);
            Assert.That(x, Is.EqualTo(10 * 10 * CloudLayer.CloudWindFactor).Within(1e-6), "a west wind carries them east");
            Assert.That(z, Is.EqualTo(0).Within(1e-6));
            (double nx, double nz) = CloudLayer.Drift(0f, 5f, 1.0);
            Assert.That(nz, Is.LessThan(0), "a north wind carries them south");
            Assert.That(nx, Is.EqualTo(0).Within(1e-6));
        }
    }
}
