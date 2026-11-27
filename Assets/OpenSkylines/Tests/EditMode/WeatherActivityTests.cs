using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>What the weather does to trips, building sites, farms, shops and health (issue #339).</summary>
    public class WeatherActivityTests
    {
        static WeatherState Fair => new WeatherState
        {
            Temperature = 21f, CloudCover = 0.2f, Visibility = 30000f, WindSpeed = 3f, WindGust = 5f, Condition = WeatherCondition.PartlyCloudy,
        };

        static WeatherState HeavyRain
        {
            get
            {
                WeatherState w = Fair;
                w.Temperature = 12f;
                w.PrecipitationRate = 6f;
                w.PrecipitationKind = PrecipitationKind.Rain;
                w.GroundWetness = 1f;
                w.Condition = WeatherCondition.HeavyRain;
                w.DayWet = true;
                w.RainHours = 10;
                w.DayAmount = 25f;
                return w;
            }
        }

        static WeatherState Storm
        {
            get
            {
                WeatherState w = HeavyRain;
                w.Condition = WeatherCondition.Thunderstorm;
                w.DayStorm = true;
                w.WindGust = 25f;
                return w;
            }
        }

        static WeatherState Heat(float t)
        {
            WeatherState w = Fair;
            w.Temperature = t;
            w.Condition = WeatherCondition.Clear;
            return w;
        }

        [Test]
        public void FairWeatherChangesNothing()
        {
            Assert.That(WeatherEffects.LeisureTripPercent(Fair), Is.EqualTo(100));
            Assert.That(WeatherEffects.ShoppingTripPercent(Fair), Is.EqualTo(100));
            Assert.That(WeatherEffects.HeatColdMortalityPercent(Fair), Is.EqualTo(100));
            Assert.That(WeatherEffects.ConstructionWorkFactor(Fair), Is.EqualTo(1f));
            Assert.That(WeatherEffects.FieldWorkPermille(Fair), Is.EqualTo(1000));
            Assert.That(WeatherEffects.DiscretionarySpendingPermille(Fair), Is.EqualTo(1000));
            Assert.That(WeatherEffects.WalkWeatherFactor(Fair), Is.EqualTo(1f));
            Assert.That(WeatherEffects.BikeWeatherFactor(Fair), Is.EqualTo(1f));
        }

        [Test]
        public void ADownpourKeepsPeopleInAndOffTheirBikes()
        {
            int leisure = WeatherEffects.LeisureTripPercent(HeavyRain);
            Assert.That(leisure, Is.InRange(50, 80), "indoor outings carry on");
            Assert.That(WeatherEffects.LeisureTripPercent(Storm), Is.LessThanOrEqualTo(leisure));
            Assert.That(WeatherEffects.ShoppingTripPercent(HeavyRain), Is.InRange(75, 95), "errands still get done");
            Assert.That(WeatherEffects.ShoppingTripPercent(Storm), Is.LessThan(WeatherEffects.ShoppingTripPercent(HeavyRain)));
            Assert.That(WeatherEffects.WalkWeatherFactor(HeavyRain), Is.GreaterThan(1.5f));
            Assert.That(WeatherEffects.BikeWeatherFactor(HeavyRain), Is.GreaterThan(WeatherEffects.WalkWeatherFactor(HeavyRain)), "cyclists mind rain more");
        }

        [Test]
        public void AShowerInTheMorningSpoilsLessOfTheDayThanAWetDay()
        {
            WeatherState shower = Fair;
            shower.DayWet = true;
            shower.RainHours = 2;
            shower.DayAmount = 3f;
            Assert.That(WeatherEffects.LeisureTripPercent(shower), Is.GreaterThan(WeatherEffects.LeisureTripPercent(HeavyRain)));
            Assert.That(WeatherEffects.LeisureTripPercent(shower), Is.LessThan(100));
        }

        [Test]
        public void HeatAndColdKeepPeopleIndoorsAndHeatKills()
        {
            Assert.That(WeatherEffects.LeisureTripPercent(Heat(38f)), Is.LessThan(90));
            Assert.That(WeatherEffects.LeisureTripPercent(Heat(-5f)), Is.LessThan(90));
            Assert.That(WeatherEffects.HeatColdMortalityPercent(Heat(30f)), Is.EqualTo(100));
            Assert.That(WeatherEffects.HeatColdMortalityPercent(Heat(38f)), Is.EqualTo(132), "about 4 % a degree above 30 °C");
            Assert.That(WeatherEffects.HeatColdMortalityPercent(Heat(-10f)), Is.EqualTo(115));
            Assert.That(WeatherEffects.HeatColdMortalityPercent(Heat(80f)), Is.EqualTo(250), "capped");
        }

        [Test]
        public void StormsStopBuildingSitesAndFrostSlowsThem()
        {
            Assert.That(WeatherEffects.ConstructionWorkFactor(Storm), Is.EqualTo(0f));
            Assert.That(WeatherEffects.ConstructionWorkFactor(HeavyRain), Is.InRange(0.1f, 0.5f));
            WeatherState frost = Heat(-5f);
            Assert.That(WeatherEffects.ConstructionWorkFactor(frost), Is.InRange(0.4f, 0.8f), "no concrete pours");
            WeatherState gale = Fair;
            gale.WindGust = 24f;
            Assert.That(WeatherEffects.ConstructionWorkFactor(gale), Is.LessThan(0.5f), "cranes stood down");
        }

        [Test]
        public void FarmsAndShopsFeelTheWeather()
        {
            Assert.That(WeatherEffects.FieldWorkPermille(HeavyRain), Is.LessThan(800));
            Assert.That(WeatherEffects.FieldWorkPermille(Storm), Is.LessThan(WeatherEffects.FieldWorkPermille(HeavyRain)));
            Assert.That(WeatherEffects.DiscretionarySpendingPermille(HeavyRain), Is.InRange(800, 950));
        }

        [Test]
        public void RainTurnsCyclistsAndWalkersToTheCarAndTheBus()
        {
            var fair = new TripOptions { Metres = 2500f, CarAvailable = true };
            var wet = fair;
            wet.WalkWeatherFactor = WeatherEffects.WalkWeatherFactor(HeavyRain);
            wet.BikeWeatherFactor = WeatherEffects.BikeWeatherFactor(HeavyRain);
            var p = ModeChoiceParams.CyclingCountry();
            ModeChoiceResult dry = ModeChoice.Choose(fair, p, 0.5);
            ModeChoiceResult rain = ModeChoice.Choose(wet, p, 0.5);
            Assert.That(rain.PBike, Is.LessThan(dry.PBike));
            Assert.That(rain.PWalk, Is.LessThanOrEqualTo(dry.PWalk));
            Assert.That(rain.PCar, Is.GreaterThan(dry.PCar));

            var neutral = fair;
            neutral.WalkWeatherFactor = 1f;
            neutral.BikeWeatherFactor = 1f;
            Assert.That(ModeChoice.Choose(neutral, p, 0.5).PBike, Is.EqualTo(dry.PBike), "unset factors are fair weather");
        }

        [Test]
        public void TheDayOutlookIsTheAfternoonOfThatDayAndReplays()
        {
            Climate lisbon = ClimateCatalog.Lisbon;
            ClimateSettings settings = ClimateSettings.Default;
            long start = GameCalendar.ToMilliseconds(2026, 7, 1, 0, 0);
            WeatherState now = WeatherModel.Start(lisbon, 11u, start, settings);
            long day = GameCalendar.DayNumber(start);
            WeatherState a = WeatherEffects.DayOutlook(now, lisbon, 11u, day, settings);
            WeatherState b = WeatherEffects.DayOutlook(now, lisbon, 11u, day, settings);
            Assert.That(a.HourNumber, Is.EqualTo(day * 24 + WeatherEffects.OutlookHour));
            Assert.That(a.Temperature, Is.EqualTo(b.Temperature));
            Assert.That(a.DayNumber, Is.EqualTo(day), "it carries that day's plan");
            Assert.That(now.HourNumber, Is.EqualTo(day * 24), "the weather itself is not moved on");

            // The same as the weather would really be at that hour.
            WeatherState real = now;
            WeatherModel.AdvanceTo(ref real, lisbon, 11u, day * 24 + WeatherEffects.OutlookHour, settings);
            Assert.That(a.Temperature, Is.EqualTo(real.Temperature));
            Assert.That(a.PrecipitationRate, Is.EqualTo(real.PrecipitationRate));

            Assert.That(WeatherEffects.DayOutlook(now, null, 11u, day, settings).HourNumber, Is.EqualTo(now.HourNumber), "no climate: as it is");
        }
    }
}
