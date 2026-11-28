using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Passenger helicopters drawn flying their lines' timetable (issue #425): when they are in the air, where along the flight, how high.</summary>
    public class HeliFlightsTests
    {
        static HelicopterServiceType Type() => new HelicopterServiceType
        {
            Id = "test.heli", HeadwayMinutes = 60, OpenMinute = 7 * 60, CloseMinute = 21 * 60, CruiseSpeedMs = 60f,
        };

        [Test]
        public void FlightsFlyTheirTimetableBothWays()
        {
            HelicopterServiceType type = Type();
            // 36 km at 60 m/s: 10 minutes cruising, 4 minutes taking off and landing.
            Assert.That(type.FlightMinutes(36), Is.EqualTo(14f).Within(1e-3));
            var air = new List<HeliInAir>();
            HeliFlights.InAir(type, 36, 7 * 60 + 7, air);
            Assert.That(air.Count, Is.EqualTo(2), "the 7:00 out and back, halfway");
            Assert.That(air[0].Share, Is.EqualTo(0.5).Within(1e-9));
            Assert.That(air[0].Outbound, Is.Not.EqualTo(air[1].Outbound));
            Assert.That(air[0].Lift, Is.EqualTo(HeliFlights.CruiseHeightM).Within(1e-3), "level at cruise height mid-flight");

            air.Clear();
            HeliFlights.InAir(type, 36, 7 * 60 + 30, air);
            Assert.That(air, Is.Empty, "landed by 7:14, the next leaves at 8:00");

            air.Clear();
            HeliFlights.InAir(type, 36, 6 * 60, air);
            Assert.That(air, Is.Empty, "nothing before the first departure");

            air.Clear();
            HeliFlights.InAir(type, 36, 21 * 60 + 5, air);
            Assert.That(air.Count, Is.EqualTo(2), "the last departure, at closing");
        }

        [Test]
        public void TheyClimbOffThePadAndComeDownOntoTheOther()
        {
            Assert.That(HeliFlights.Lift(0), Is.EqualTo(0f));
            Assert.That(HeliFlights.Lift(1), Is.EqualTo(0f));
            Assert.That(HeliFlights.Lift(0.1), Is.InRange(1f, HeliFlights.CruiseHeightM - 1f), "climbing");
            Assert.That(HeliFlights.Lift(0.9), Is.EqualTo(HeliFlights.Lift(0.1)).Within(1e-3), "the descent mirrors the climb");
        }

        [Test]
        public void CharterLinesHaveNoTimetableToDraw()
        {
            HelicopterServiceType type = Type();
            type.Charter = true;
            var air = new List<HeliInAir>();
            HeliFlights.InAir(type, 36, 7 * 60 + 7, air);
            Assert.That(air, Is.Empty);
        }
    }
}
