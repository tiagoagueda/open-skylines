using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Balloons and airships (issue #222): the launch site types, the weather
    /// that grounds them, who flies each round, when the rounds go up, and
    /// where a craft is during its flight.
    /// </summary>
    public class AirTourTests
    {
        static AirTourType Balloon => AirTourCatalog.Type(AirTourCatalog.BalloonField);
        static AirTourType Airship => AirTourCatalog.Type(AirTourCatalog.AirshipMast);

        static readonly long Day = GameCalendar.DayNumber(GameCalendar.DefaultStartMs) + 10;

        static long At(int hour, int minute = 0) => Day * GameCalendar.MsPerDay + hour * GameCalendar.MsPerHour + minute * GameCalendar.MsPerMinute;

        static WeatherState Fair => AirTourWeather.Fair;

        [Test]
        public void TheCatalogueHasABalloonFieldAndAnAirshipMast()
        {
            Assert.That(Balloon, Is.Not.Null);
            Assert.That(Airship, Is.Not.Null);
            Assert.That(Balloon.Kind, Is.EqualTo(AirTourKind.Balloon));
            Assert.That(Airship.Kind, Is.EqualTo(AirTourKind.Airship));
            Assert.That(AirTourCatalog.Type("nonsense"), Is.Null);

            // The package's balloon carries four passengers and a pilot.
            Assert.That(Balloon.Seats, Is.EqualTo(4));
            Assert.That(Balloon.Crew, Is.EqualTo(1));
            Assert.That(Balloon.VehicleAsset, Is.EqualTo("core.europe-vehicles/hot-air-balloon"));
            Assert.That(Balloon.CapacityPerSlot, Is.EqualTo(Balloon.Craft * 4));
            Assert.That(Balloon.CapacityPerDay, Is.EqualTo(Balloon.CapacityPerSlot * Balloon.LaunchMinutes.Length));

            foreach (AirTourType t in AirTourCatalog.Types)
            {
                Assert.That(t.LaunchMinutes.Length, Is.GreaterThan(0), t.Id);
                for (int i = 1; i < t.LaunchMinutes.Length; i++)
                {
                    Assert.That(t.LaunchMinutes[i], Is.GreaterThan(t.LaunchMinutes[i - 1]), t.Id + ": rounds in order");
                }

                // A flight lands before the next round goes up.
                for (int i = 1; i < t.LaunchMinutes.Length; i++)
                {
                    Assert.That(t.LaunchMinutes[i] - t.LaunchMinutes[i - 1], Is.GreaterThanOrEqualTo(t.FlightMinutes), t.Id);
                }

                Assert.That(t.Attraction().Check(t.Id), Is.Null, t.Id);
                Assert.That(t.Attraction().CapacityPerDay, Is.EqualTo(t.CapacityPerDay));
                Assert.That(t.Attraction().TicketCents, Is.EqualTo(0), "charged when the flight goes up, not by the visit");
                Assert.That(t.Attraction().Outdoor, Is.True);
                Assert.That(t.BuildCents, Is.GreaterThan(0));
                Assert.That(t.UpkeepYearCents, Is.GreaterThan(0));
            }
        }

        [Test]
        public void BalloonsFlyOnlyInLightWinds()
        {
            Assert.That(AirTourWeather.Verdict(Balloon, Fair), Is.EqualTo(FlightVerdict.Fly));
            Assert.That(AirTourWeather.Verdict(Airship, Fair), Is.EqualTo(FlightVerdict.Fly));

            WeatherState breezy = Fair;
            breezy.WindSpeed = 6f;
            breezy.WindGust = 9f;
            Assert.That(AirTourWeather.Verdict(Balloon, breezy), Is.EqualTo(FlightVerdict.TooWindy));
            Assert.That(AirTourWeather.Verdict(Airship, breezy), Is.EqualTo(FlightVerdict.Fly), "an airship flies in a breeze");

            WeatherState gusty = Fair;
            gusty.WindSpeed = 3f;
            gusty.WindGust = 10f;
            Assert.That(AirTourWeather.Verdict(Balloon, gusty), Is.EqualTo(FlightVerdict.TooGusty));

            WeatherState gale = Fair;
            gale.WindSpeed = 15f;
            gale.WindGust = 22f;
            Assert.That(AirTourWeather.Verdict(Airship, gale), Is.EqualTo(FlightVerdict.TooWindy));
        }

        [Test]
        public void RainFogAndThunderGroundEveryone()
        {
            WeatherState rain = Fair;
            rain.PrecipitationKind = PrecipitationKind.Rain;
            rain.PrecipitationRate = 2f;
            Assert.That(AirTourWeather.Verdict(Balloon, rain), Is.EqualTo(FlightVerdict.Wet));
            Assert.That(AirTourWeather.Verdict(Airship, rain), Is.EqualTo(FlightVerdict.Wet));

            WeatherState drizzle = Fair;
            drizzle.PrecipitationKind = PrecipitationKind.Rain;
            drizzle.PrecipitationRate = 0.3f;
            Assert.That(AirTourWeather.Verdict(Balloon, drizzle), Is.EqualTo(FlightVerdict.Wet), "a wet envelope is not flown");
            Assert.That(AirTourWeather.Verdict(Airship, drizzle), Is.EqualTo(FlightVerdict.Fly));

            WeatherState fog = Fair;
            fog.Visibility = 600f;
            Assert.That(AirTourWeather.Verdict(Balloon, fog), Is.EqualTo(FlightVerdict.PoorVisibility));
            Assert.That(AirTourWeather.Verdict(Balloon, default), Is.EqualTo(FlightVerdict.PoorVisibility), "no visibility reading is not fair weather");

            WeatherState storm = Fair;
            storm.LightningStrikes = 3;
            Assert.That(AirTourWeather.Verdict(Airship, storm), Is.EqualTo(FlightVerdict.Thunder));
            storm = Fair;
            storm.Condition = WeatherCondition.Thunderstorm;
            Assert.That(AirTourWeather.Verdict(Balloon, storm), Is.EqualTo(FlightVerdict.Thunder));
        }

        [Test]
        public void EachRoundTakesItsShareOfTheWaitingTourists()
        {
            // Five waiting for the morning round of two: three now (rounded up), the rest wait.
            AirTourSlot morning = AirTourSlot.Plan(Balloon, 0, 5, 0, FlightVerdict.Fly);
            Assert.That(morning.TouristsServed, Is.EqualTo(3));
            Assert.That(morning.Passengers, Is.EqualTo(3));
            Assert.That(morning.Craft, Is.EqualTo(1));
            Assert.That(morning.TicketCents, Is.EqualTo(3 * Balloon.TicketCents));
            Assert.That(morning.TurnedAway, Is.EqualTo(0));

            // The day's last round takes everyone still waiting, up to the seats.
            AirTourSlot evening = AirTourSlot.Plan(Balloon, 1, 30, 0, FlightVerdict.Fly);
            Assert.That(evening.TouristsServed, Is.EqualTo(30));
            Assert.That(evening.Passengers, Is.EqualTo(Balloon.CapacityPerSlot));
            Assert.That(evening.Craft, Is.EqualTo(Balloon.Craft));
            Assert.That(evening.TurnedAway, Is.EqualTo(30 - Balloon.CapacityPerSlot));

            // Five passengers need two baskets.
            Assert.That(AirTourSlot.Plan(Balloon, 1, 5, 0, FlightVerdict.Fly).Craft, Is.EqualTo(2));
        }

        [Test]
        public void AGroundedRoundSendsItsShareHome()
        {
            AirTourSlot grounded = AirTourSlot.Plan(Balloon, 0, 6, 0, FlightVerdict.TooWindy);
            Assert.That(grounded.Verdict, Is.EqualTo(FlightVerdict.TooWindy));
            Assert.That(grounded.Passengers, Is.EqualTo(0));
            Assert.That(grounded.Craft, Is.EqualTo(0));
            Assert.That(grounded.TicketCents, Is.EqualTo(0));
            Assert.That(grounded.TouristsServed, Is.EqualTo(3));
            Assert.That(grounded.TurnedAway, Is.EqualTo(3));

            AirTourSlot empty = AirTourSlot.Plan(Airship, 0, 0, 0, FlightVerdict.Fly);
            Assert.That(empty.Verdict, Is.EqualTo(FlightVerdict.NoPassengers));
            Assert.That(empty.Craft, Is.EqualTo(0));
        }

        [Test]
        public void ResidentsFlyNowAndThen()
        {
            Assert.That(AirTourSlot.ResidentsFor(Balloon, 0, 0), Is.EqualTo(0));
            Assert.That(AirTourSlot.ResidentsFor(Balloon, 0, 9_999), Is.EqualTo(0));

            // 50 000 people: five a day over two rounds, the odd one in the morning.
            Assert.That(AirTourSlot.ResidentsFor(Balloon, 0, 50_000), Is.EqualTo(3));
            Assert.That(AirTourSlot.ResidentsFor(Balloon, 1, 50_000), Is.EqualTo(2));
            int day = 0;
            for (int i = 0; i < Airship.LaunchMinutes.Length; i++) day += AirTourSlot.ResidentsFor(Airship, i, 300_000);
            Assert.That(day, Is.EqualTo(300_000 / Airship.ResidentsPerFlyer));

            AirTourSlot round = AirTourSlot.Plan(Balloon, 0, 0, 50_000, FlightVerdict.Fly);
            Assert.That(round.Passengers, Is.EqualTo(3));
            Assert.That(round.TouristsServed, Is.EqualTo(0));
        }

        [Test]
        public void RoundsGoUpWhenTheClockPassesThem()
        {
            var crossed = new List<(long launchMs, int slot)>();
            AirTourSchedule.Crossed(Balloon, At(6, 59), At(7, 1), crossed);
            Assert.That(crossed.Count, Is.EqualTo(1));
            Assert.That(crossed[0].launchMs, Is.EqualTo(At(7)));
            Assert.That(crossed[0].slot, Is.EqualTo(0));

            // Exactly on the minute counts once: the tick that reaches it, not the next.
            crossed.Clear();
            AirTourSchedule.Crossed(Balloon, At(6, 30), At(7), crossed);
            AirTourSchedule.Crossed(Balloon, At(7), At(7, 30), crossed);
            Assert.That(crossed.Count, Is.EqualTo(1));

            crossed.Clear();
            AirTourSchedule.Crossed(Balloon, At(8), At(9), crossed);
            Assert.That(crossed, Is.Empty);

            // Over midnight into the next morning.
            crossed.Clear();
            AirTourSchedule.Crossed(Balloon, At(17), At(31), crossed);
            Assert.That(crossed.Count, Is.EqualTo(2));
            Assert.That(crossed[0].slot, Is.EqualTo(1));
            Assert.That(crossed[1].launchMs, Is.EqualTo(At(31)));

            // A long jump flies at most the last three days' rounds.
            crossed.Clear();
            AirTourSchedule.Crossed(Airship, At(0), At(0) + 400 * GameCalendar.MsPerDay, crossed);
            Assert.That(crossed.Count, Is.LessThanOrEqualTo(3 * Airship.LaunchMinutes.Length));

            Assert.That(AirTourSchedule.Next(Balloon, At(7, 1)), Is.EqualTo(At(18)));
            Assert.That(AirTourSchedule.Next(Balloon, At(19)), Is.EqualTo(At(31)));
            Assert.That(AirTourSchedule.Next(Airship, At(7)), Is.EqualTo(At(10)));
        }

        static AirTourFlight Flight(int craft, float windFrom, float windSpeed) =>
            new AirTourFlight { LaunchMs = At(7), LaunchSeconds = 1000.0, Craft = (byte)craft, Passengers = 4, WindFrom = windFrom, WindSpeed = windSpeed };

        [Test]
        public void ABalloonDriftsDownwindAndComesDown()
        {
            AirTourFlight f = Flight(1, 270f, 5f); // the middle balloon of three, a west wind
            AirTourPath.At(Balloon, f, 100f, 200f, At(7), 1000.0, out float x0, out float h0, out float z0, out _);
            Assert.That(x0, Is.EqualTo(100f).Within(0.01f));
            Assert.That(z0, Is.EqualTo(200f).Within(0.01f));
            Assert.That(h0, Is.EqualTo(0f).Within(0.01f));

            AirTourPath.At(Balloon, f, 100f, 200f, At(7, 30), 1100.0, out float x1, out float h1, out float z1, out _);
            Assert.That(x1 - 100f, Is.EqualTo(500f).Within(1f), "100 s at 5 m/s, east");
            Assert.That(z1, Is.EqualTo(200f).Within(1f));
            Assert.That(h1, Is.EqualTo(Balloon.CruiseAltitude).Within(0.5f));

            Assert.That(f.Airborne(Balloon, At(7, 59)), Is.True);
            Assert.That(f.Airborne(Balloon, At(8)), Is.False);
            AirTourPath.At(Balloon, f, 100f, 200f, f.LandMs(Balloon) - 1, 1200.0, out _, out float h2, out _, out _);
            Assert.That(h2, Is.LessThan(1f), "down on the ground at the end");

            AirTourPath.Landing(Balloon, f, 100f, 200f, At(7, 30), 1100.0, out float lx, out float lz);
            Assert.That(lx - 100f, Is.EqualTo(1000f).Within(2f), "at this pace it comes down twice as far on");
            Assert.That(lz, Is.EqualTo(200f).Within(2f));

            // The field's balloons take off side by side and spread out.
            AirTourPath.At(Balloon, Flight(0, 270f, 5f), 100f, 200f, At(7), 1000.0, out float ax, out _, out float az, out _);
            AirTourPath.At(Balloon, Flight(2, 270f, 5f), 100f, 200f, At(7), 1000.0, out float bx, out _, out float bz, out _);
            float apart = (float)Math.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
            Assert.That(apart, Is.EqualTo(2f * AirTourPath.CraftSpacing).Within(0.1f));
        }

        [Test]
        public void AnAirshipFliesARoundAndComesBackToItsMast()
        {
            var f = new AirTourFlight { LaunchMs = At(10), LaunchSeconds = 0.0, Craft = 0, Passengers = 12, WindFrom = 0f, WindSpeed = 8f };
            float far = 0f;
            for (int minute = 0; minute < Airship.FlightMinutes; minute++)
            {
                double seconds = minute * 2.5; // a day an hour: 45 calendar minutes are under two real minutes
                AirTourPath.At(Airship, f, 0f, 0f, At(10, minute), seconds, out float x, out float h, out float z, out _);
                far = Math.Max(far, (float)Math.Sqrt(x * x + z * z));
                Assert.That(h, Is.InRange(0f, Airship.CruiseAltitude + 0.01f));
            }

            Assert.That(far, Is.GreaterThan(500f), "it goes somewhere");
            Assert.That(far, Is.LessThanOrEqualTo(2f * Airship.CircuitRadius + 1f), "and stays on its round");

            // It sets off into the wind (from the north: towards +Z).
            AirTourPath.At(Airship, f, 0f, 0f, At(10, 1), 2.5, out float sx, out _, out float sz, out float yaw);
            Assert.That(sz, Is.GreaterThan(0f));
            Assert.That(Math.Abs(sx), Is.LessThan(sz));
            Assert.That(Math.Abs(yaw), Is.LessThan(0.2f));

            AirTourPath.At(Airship, f, 0f, 0f, f.LandMs(Airship) - 1, Airship.FlightMinutes * 2.5, out float ex, out float eh, out float ez, out _);
            Assert.That(Math.Sqrt(ex * ex + ez * ez), Is.LessThan(5.0), "back at the mast");
            Assert.That(eh, Is.LessThan(1f));
        }

        [Test]
        public void HeightClimbsLevelsAndComesDown()
        {
            Assert.That(AirTourPath.HeightShare(0f), Is.EqualTo(0f));
            Assert.That(AirTourPath.HeightShare(0.5f), Is.EqualTo(1f));
            Assert.That(AirTourPath.HeightShare(1f), Is.EqualTo(0f));
            Assert.That(AirTourPath.HeightShare(float.NaN), Is.EqualTo(0f));
            float previous = 0f;
            for (int i = 1; i <= 15; i++)
            {
                float h = AirTourPath.HeightShare(i / 100f);
                Assert.That(h, Is.GreaterThanOrEqualTo(previous));
                previous = h;
            }
        }

        [Test]
        public void LaunchSitesHaveTheirOwnAttractionKeys()
        {
            var service = new Attraction { Source = AttractionSource.Service, Id = 7 };
            var landmark = new Attraction { Source = AttractionSource.Landmark, Id = 7 };
            var site = new Attraction { Source = AttractionSource.AirTour, Id = 7 };
            Assert.That(site.Key, Is.EqualTo(Attraction.AirTourKey(7)));
            Assert.That(site.Key, Is.Not.EqualTo(service.Key));
            Assert.That(site.Key, Is.Not.EqualTo(landmark.Key));
            Assert.That(Attraction.AirTourKey(1), Is.GreaterThan((long)int.MaxValue), "clear of every building's id");
        }

        [Test]
        public void TheWindAloftIsStrongerThanAtTheGround()
        {
            WeatherState w = Fair;
            w.WindSpeed = 3f;
            Assert.That(AirTourWeather.CruiseWind(Balloon, w), Is.GreaterThan(3f));
            Assert.That(AirTourWeather.CruiseWind(Balloon, w), Is.LessThan(8f), "about twice as strong at 450 m");
            Assert.That(AirTourWeather.CruiseWind(null, w), Is.EqualTo(0f));
        }
    }
}
