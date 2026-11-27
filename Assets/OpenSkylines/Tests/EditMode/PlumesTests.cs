using System;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Tests
{
    /// <summary>Chimney smoke and steam (#382): the puffs' arithmetic.</summary>
    public class PlumesTests
    {
        static readonly WindSample Calm = WindField.Calm;

        /// <summary>A wind of this strength (0 calm to 1 a gale) from the west.</summary>
        static WindSample West(float strength) => new WindSample(strength * WindField.GaleSpeed, 270f);

        [Test]
        public void OnlySmokeAndSteamArePlumes()
        {
            Assert.That(Plumes.TryStyle("smoke", out PlumeStyle smoke), Is.True);
            Assert.That(Plumes.TryStyle("steam", out PlumeStyle steam), Is.True);
            Assert.That(Plumes.TryStyle("water", out _), Is.False);
            Assert.That(Plumes.TryStyle("shimmer", out _), Is.False);
            Assert.That(Plumes.TryStyle("sparks", out _), Is.False);
            Assert.That(smoke.Shade, Is.LessThan(steam.Shade), "smoke darker than steam");
            Assert.That(steam.Life, Is.LessThan(smoke.Life), "steam clears faster");
        }

        [Test]
        public void TheSamePuffAtTheSameMomentIsTheSame()
        {
            Puff a = Plumes.At(Plumes.Smoke, 3, 1234.5, 0.37f, 0.8f, West(0.2f));
            Puff b = Plumes.At(Plumes.Smoke, 3, 1234.5, 0.37f, 0.8f, West(0.2f));
            Assert.That(a.X, Is.EqualTo(b.X));
            Assert.That(a.Y, Is.EqualTo(b.Y));
            Assert.That(a.Z, Is.EqualTo(b.Z));
            Assert.That(a.Opacity, Is.EqualTo(b.Opacity));
            Assert.That(Plumes.Seed(10f, 20f, 30f), Is.EqualTo(Plumes.Seed(10f, 20f, 30f)));
            Assert.That(Plumes.Seed(10f, 20f, 30f), Is.Not.EqualTo(Plumes.Seed(14f, 20f, 30f)), "neighbouring chimneys out of step");
        }

        [Test]
        public void NoUseNoPlume()
        {
            for (int i = 0; i < Plumes.Smoke.Puffs; i++)
            {
                Assert.That(Plumes.At(Plumes.Smoke, i, 50.0, 0.5f, 0f, Calm).Opacity, Is.EqualTo(0f));
            }
        }

        [Test]
        public void MoreUseShowsMorePuffs()
        {
            double full = 0, weak = 0;
            for (int t = 0; t < 400; t++)
            {
                for (int i = 0; i < Plumes.Smoke.Puffs; i++)
                {
                    full += Plumes.At(Plumes.Smoke, i, t * 0.73, 0.21f, 1f, Calm).Opacity;
                    weak += Plumes.At(Plumes.Smoke, i, t * 0.73, 0.21f, 0.2f, Calm).Opacity;
                }
            }

            Assert.That(full, Is.GreaterThan(0));
            Assert.That(weak, Is.GreaterThan(0), "a building barely in use still smokes a little");
            Assert.That(weak, Is.LessThan(full * 0.6), "but much less");
        }

        [Test]
        public void PuffsRiseGrowAndFadeAsTheyAge()
        {
            PlumeStyle s = Plumes.Steam;
            // Puff 0 with seed 0 is at the start of its life at whole multiples of its life.
            double born = s.Life * 10;
            Puff young = Plumes.At(s, 0, born + s.Life * 0.15, 0f, 1f, Calm);
            Puff old = Plumes.At(s, 0, born + s.Life * 0.85, 0f, 1f, Calm);
            Assert.That(old.Y, Is.GreaterThan(young.Y), "rises");
            Assert.That(old.Radius, Is.GreaterThan(young.Radius), "spreads");
            Assert.That(old.Opacity, Is.LessThan(young.Opacity), "thins out");
            Assert.That(young.Y, Is.GreaterThan(0f), "above the mouth");
            Assert.That(young.Opacity, Is.LessThanOrEqualTo(s.Opacity));
        }

        [Test]
        public void WindCarriesItFurtherAndLaysItOver()
        {
            PlumeStyle s = Plumes.Smoke;
            double t = s.Life * 20 + s.Life * 0.8;
            Puff calm = Plumes.At(s, 0, t, 0f, 1f, West(0f));
            Puff gale = Plumes.At(s, 0, t, 0f, 1f, West(1f));
            float calmAcross = MathF.Sqrt(calm.X * calm.X + calm.Z * calm.Z);
            float galeAcross = MathF.Sqrt(gale.X * gale.X + gale.Z * gale.Z);
            Assert.That(galeAcross, Is.GreaterThan(calmAcross * 3f), "blown further downwind");
            Assert.That(gale.Y, Is.LessThan(calm.Y), "laid over");
            Assert.That(Plumes.DriftSpeed(0f), Is.GreaterThan(0f), "a light air even when calm");
        }

        [Test]
        public void SmokeDriftsDownwind()
        {
            PlumeStyle s = Plumes.Smoke;
            double t = s.Life * 30 + s.Life * 0.9;
            Puff fromWest = Plumes.At(s, 0, t, 0f, 1f, West(0.5f));
            Assert.That(fromWest.X, Is.GreaterThan(10f), "a west wind carries it east");
            Assert.That(MathF.Abs(fromWest.Z), Is.LessThan(fromWest.X / 3f));

            Puff fromNorth = Plumes.At(s, 0, t, 0f, 1f, new WindSample(9f, 0f));
            Assert.That(fromNorth.Z, Is.LessThan(-10f), "a north wind carries it south");
            Assert.That(MathF.Abs(fromNorth.X), Is.LessThan(-fromNorth.Z / 3f));
        }

        [Test]
        public void PlumesFadeWithDistance()
        {
            Assert.That(Plumes.DistanceFade(10f), Is.EqualTo(1f));
            Assert.That(Plumes.DistanceFade(Plumes.FadeFrom), Is.EqualTo(1f));
            float mid = Plumes.DistanceFade((Plumes.FadeFrom + Plumes.FadeTo) / 2);
            Assert.That(mid, Is.GreaterThan(0f).And.LessThan(1f));
            Assert.That(Plumes.DistanceFade(Plumes.FadeTo), Is.EqualTo(0f));
            Assert.That(Plumes.DistanceFade(1e6f), Is.EqualTo(0f));
        }
    }
}
