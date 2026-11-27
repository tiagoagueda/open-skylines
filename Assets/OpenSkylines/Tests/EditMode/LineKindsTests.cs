using NUnit.Framework;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>The kinds a line is made as: where it runs from, what an automatic line tries, its starting timetable.</summary>
    public class LineKindsTests
    {
        [Test]
        public void EachKindRunsFromItsDepot()
        {
            foreach (TransitMode rail in new[] { TransitMode.Metro, TransitMode.CommuterRail, TransitMode.HeavyRail, TransitMode.HighSpeedRail, TransitMode.LightRail })
            {
                Assert.That(LineKinds.RunsFrom(rail, TransportFacilityKind.RailDepot), Is.True, rail.ToString());
                Assert.That(LineKinds.RunsFrom(rail, TransportFacilityKind.BusDepot), Is.False, rail.ToString());
                Assert.That(LineKinds.DepotReason(rail, TransportFacilityKind.BusDepot), Does.Contain("train depot"));
            }

            Assert.That(LineKinds.RunsFrom(TransitMode.Tram, TransportFacilityKind.TramDepot), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.Tram, TransportFacilityKind.RailDepot), Is.False);
            Assert.That(LineKinds.RunsFrom(TransitMode.Trolleybus, TransportFacilityKind.BusDepot), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.Bus, TransportFacilityKind.TramDepot), Is.False);
            Assert.That(LineKinds.DepotReason(TransitMode.Bus, TransportFacilityKind.RailDepot), Does.Contain("bus depot"));
            Assert.That(LineKinds.DepotReason(TransitMode.Metro, TransportFacilityKind.RailDepot), Is.Null);
        }

        [Test]
        public void AnAutomaticTrainLineTriesCommuterFirstThenTheOtherRailKinds()
        {
            Assert.That(LineKinds.AutomaticFor(TransportFacilityKind.RailDepot)[0], Is.EqualTo(TransitMode.CommuterRail));
            Assert.That(LineKinds.AutomaticFor(TransportFacilityKind.RailDepot), Has.Member(TransitMode.Metro));
            Assert.That(LineKinds.AutomaticFor(TransportFacilityKind.RailDepot), Has.Member(TransitMode.HighSpeedRail));
            Assert.That(LineKinds.AutomaticFor(TransportFacilityKind.BusDepot), Is.EqualTo(new[] { TransitMode.Bus }));
            Assert.That(LineKinds.AutomaticFor(TransportFacilityKind.TramDepot), Is.EqualTo(new[] { TransitMode.Tram }));
        }

        [Test]
        public void EachKindStartsWithItsOwnTimetable()
        {
            Assert.That(LineKinds.DefaultTimetable(TransitMode.Bus), Is.Null, "the standard urban timetable");
            Assert.That(LineKinds.DefaultTimetable(TransitMode.Tram), Is.Null);
            Assert.That(LineKinds.DefaultTimetable(TransitMode.Metro).Periods(ServiceDay.Weekday)[1].HeadwaySeconds, Is.EqualTo(5 * 60));
            Assert.That(LineKinds.DefaultTimetable(TransitMode.CommuterRail).Periods(ServiceDay.Weekday)[1].HeadwaySeconds, Is.EqualTo(15 * 60));

            Timetable intercity = LineKinds.DefaultTimetable(TransitMode.HeavyRail);
            Assert.That(intercity.Kind, Is.EqualTo(TimetableKind.ClockFace));
            Assert.That(intercity.Periods(ServiceDay.Weekday)[0].HeadwaySeconds, Is.EqualTo(60 * 60));

            Timetable highSpeed = LineKinds.DefaultTimetable(TransitMode.HighSpeedRail);
            Assert.That(highSpeed.Kind, Is.EqualTo(TimetableKind.ClockFace));
            Assert.That(highSpeed.Periods(ServiceDay.Weekday)[1].HeadwaySeconds, Is.EqualTo(60 * 60), "hourly in the morning peak");
            Assert.That(highSpeed.Periods(ServiceDay.Weekday)[2].HeadwaySeconds, Is.EqualTo(120 * 60), "two-hourly between the peaks");

            // Every starting timetable is one the lines panel would accept: 1 to 240 minutes, ending by midnight.
            foreach (TransitMode mode in LineKinds.All)
            {
                Timetable t = LineKinds.DefaultTimetable(mode);
                if (t == null) continue;
                for (int d = 0; d < 3; d++)
                {
                    foreach (ServicePeriod p in t.Periods((ServiceDay)d))
                    {
                        Assert.That(p.HeadwaySeconds, Is.InRange(60, 240 * 60), mode.ToString());
                        Assert.That(p.EndMinute, Is.LessThanOrEqualTo(24 * 60), mode.ToString());
                    }
                }
            }
        }

        [Test]
        public void KindsAreReadFromTheirWords()
        {
            Assert.That(LineKinds.TryParse("metro", out TransitMode m) && m == TransitMode.Metro, Is.True);
            Assert.That(LineKinds.TryParse("Intercity", out m) && m == TransitMode.HeavyRail, Is.True);
            Assert.That(LineKinds.TryParse("high-speed", out m) && m == TransitMode.HighSpeedRail, Is.True);
            Assert.That(LineKinds.TryParse("commuter", out m) && m == TransitMode.CommuterRail, Is.True);
            Assert.That(LineKinds.TryParse("hovercraft", out _), Is.False);
            foreach (TransitMode mode in LineKinds.All)
            {
                Assert.That(LineKinds.Name(mode), Does.EndWith("line"), mode.ToString());
            }
        }
    }
}
