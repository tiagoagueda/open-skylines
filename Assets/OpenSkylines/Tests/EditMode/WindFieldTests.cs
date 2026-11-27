using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Tests
{
    /// <summary>The wind that flags, vanes and turbines feel (issue #383): <see cref="WindField"/>.</summary>
    public class WindFieldTests
    {
        static WeatherState Hour(float speed, float gust, float from) => new WeatherState { WindSpeed = speed, WindGust = gust, WindFrom = from };

        [Test]
        public void TheSameWeatherAndMomentGiveTheSameWind()
        {
            WeatherState w = Hour(6f, 11f, 250f);
            for (double s = 0; s < 120; s += 3.7)
            {
                WindSample a = WindField.At(w, s), b = WindField.At(w, s);
                Assert.That(a.Speed, Is.EqualTo(b.Speed));
                Assert.That(a.FromDegrees, Is.EqualTo(b.FromDegrees));
            }
        }

        [Test]
        public void GustsStayBetweenTheMeanAndTheHoursStrongest()
        {
            WeatherState w = Hour(6f, 11f, 250f);
            float low = float.MaxValue, high = 0f;
            for (double s = 0; s < 3600; s += 0.5)
            {
                WindSample x = WindField.At(w, s);
                Assert.That(x.Speed, Is.InRange(6f, 11f));
                low = System.Math.Min(low, x.Speed);
                high = System.Math.Max(high, x.Speed);
            }

            Assert.That(high - low, Is.GreaterThan(2.5f), "the wind gusts within the hour");
        }

        [Test]
        public void DirectionVeersOnlyALittle()
        {
            WeatherState w = Hour(5f, 7f, 355f);
            for (double s = 0; s < 600; s += 1.3)
            {
                float off = System.Math.Abs(((WindField.At(w, s).FromDegrees - 355f) % 360f + 540f) % 360f - 180f);
                Assert.That(off, Is.LessThanOrEqualTo(WindField.VeerDegrees + 1e-3f));
            }
        }

        [Test]
        public void UpwindPointsWhereTheWindComesFrom()
        {
            WindSample north = new WindSample(5f, 0f), west = new WindSample(5f, 270f);
            Assert.That(north.UpwindX, Is.EqualTo(0f).Within(1e-6f));
            Assert.That(north.UpwindZ, Is.EqualTo(1f).Within(1e-6f), "a north wind comes from +Z");
            Assert.That(west.UpwindX, Is.EqualTo(-1f).Within(1e-6f), "a west wind comes from -X");
            Assert.That(west.DownwindX, Is.EqualTo(1f).Within(1e-6f), "and blows smoke east");
        }

        [Test]
        public void StrengthRunsFromCalmToAGale()
        {
            Assert.That(WindField.StrengthOf(0f), Is.EqualTo(0f));
            Assert.That(WindField.StrengthOf(WindField.GaleSpeed / 2f), Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(WindField.StrengthOf(40f), Is.EqualTo(1f));
            Assert.That(WindField.StrengthOf(float.NaN), Is.EqualTo(0f));
            Assert.That(WindField.Calm.Strength, Is.EqualTo(0f));
        }

        [Test]
        public void TurbinesTurnBetweenCutInAndCutOut()
        {
            Assert.That(WindField.TurbineRpm(2f), Is.EqualTo(0f), "too little wind");
            Assert.That(WindField.TurbineRpm(5f), Is.GreaterThan(0f));
            Assert.That(WindField.TurbineRpm(8f), Is.GreaterThan(WindField.TurbineRpm(5f)));
            Assert.That(WindField.TurbineRpm(15f), Is.EqualTo(WindField.TurbineRatedRpm));
            Assert.That(WindField.TurbineRpm(26f), Is.EqualTo(0f), "feathered in a storm");

            Assert.That(WindField.TurbinePower(WindField.CutInSpeed), Is.EqualTo(0f).Within(1e-6f));
            Assert.That(WindField.TurbinePower(7.5f), Is.InRange(0.1f, 0.4f), "the cube of the speed");
            Assert.That(WindField.TurbinePower(20f), Is.EqualTo(1f));
            Assert.That(WindField.TurbinePower(30f), Is.EqualTo(0f));
            Assert.That(WindField.HubSpeed(5f), Is.GreaterThan(5f), "stronger at the hub than at 10 m");
            Assert.That(WindField.TurbinePermille(Hour(9f, 12f, 0f)), Is.InRange(1, 1000));
        }

        [Test]
        public void WindmillSailsRestInACalmAndAreFurledInAGale()
        {
            Assert.That(WindField.SailRpm(0f), Is.EqualTo(0f));
            Assert.That(WindField.SailRpm(0.3f), Is.GreaterThan(0f));
            Assert.That(WindField.SailRpm(1f), Is.EqualTo(0f));
        }

        [Test]
        public void FlagsHangInACalmAndFlyInABreeze()
        {
            Assert.That(WindField.FlagLift(0f), Is.EqualTo(0f));
            Assert.That(WindField.FlagLift(0.2f), Is.InRange(0.3f, 0.7f));
            Assert.That(WindField.FlagLift(0.5f), Is.EqualTo(1f));
            Assert.That(WindField.FlutterDegrees(0.25, 0f), Is.EqualTo(0f), "still in a calm");
            Assert.That(System.Math.Abs(WindField.FlutterDegrees(0.25, 0.3f)), Is.GreaterThan(1f));
            Assert.That(WindField.FlutterHz(1f), Is.GreaterThan(WindField.FlutterHz(0.1f)));
        }

        [Test]
        public void YawTurnsPlusZToTheDirection()
        {
            Assert.That(WindField.YawTowards(0f, 1f), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(WindField.YawTowards(1f, 0f), Is.EqualTo(90f).Within(1e-4f));
            Assert.That(System.Math.Abs(WindField.YawTowards(0f, -1f)), Is.EqualTo(180f).Within(1e-4f));
            Assert.That(WindField.YawTowards(0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void TheSimulatedWeatherGivesAWindThatFollowsIt()
        {
            Climate lisbon = ClimateCatalog.Lisbon;
            WeatherState w = WeatherModel.Start(lisbon, 11, GameCalendar.ToMilliseconds(2026, 2, 3, 6), ClimateSettings.Default);
            for (int h = 1; h <= 48; h++)
            {
                WeatherModel.AdvanceTo(ref w, lisbon, 11, w.HourNumber + 1, ClimateSettings.Default);
                WindSample x = WindField.At(w, h * 90.0);
                Assert.That(x.Speed, Is.InRange(w.WindSpeed - 1e-4f, System.Math.Max(w.WindSpeed, w.WindGust) + 1e-4f));
                Assert.That(x.Strength, Is.InRange(0f, 1f));
            }
        }
    }
}
