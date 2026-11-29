using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
{
    /// <summary>The steps of the road panel's speed limit control, in km/h and mph.</summary>
    public class RoadSpeedStepsTests
    {
        static float Kmh(double kmh) => (float)(kmh / 3.6);

        static double ShownKmh(float ms) => RoadSpeedSteps.ToDisplay(ms, UnitSystem.Metric);

        static double ShownMph(float ms) => RoadSpeedSteps.ToDisplay(ms, UnitSystem.Imperial);

        [Test]
        public void MetricStepsByTenKmh()
        {
            Assert.That(ShownKmh(RoadSpeedSteps.Step(Kmh(50), true, UnitSystem.Metric)), Is.EqualTo(60).Within(0.01));
            Assert.That(ShownKmh(RoadSpeedSteps.Step(Kmh(50), false, UnitSystem.Metric)), Is.EqualTo(40).Within(0.01));
        }

        [Test]
        public void OffGridLimitMovesToTheNextStep()
        {
            Assert.That(ShownKmh(RoadSpeedSteps.Step(Kmh(45), true, UnitSystem.Metric)), Is.EqualTo(50).Within(0.01));
            Assert.That(ShownKmh(RoadSpeedSteps.Step(Kmh(45), false, UnitSystem.Metric)), Is.EqualTo(40).Within(0.01));
        }

        [Test]
        public void MetricHeldBetweenTenAndOneHundredAndThirty()
        {
            Assert.That(ShownKmh(RoadSpeedSteps.Step(Kmh(130), true, UnitSystem.Metric)), Is.EqualTo(130).Within(0.01));
            Assert.That(ShownKmh(RoadSpeedSteps.Step(Kmh(10), false, UnitSystem.Metric)), Is.EqualTo(10).Within(0.01));
            Assert.That(ShownKmh(RoadSpeedSteps.Step(Kmh(5), true, UnitSystem.Metric)), Is.EqualTo(10).Within(0.01));
        }

        [Test]
        public void ImperialStepsByFiveMph()
        {
            // 50 km/h reads 31 mph: up to 35, down to 30.
            Assert.That(ShownMph(RoadSpeedSteps.Step(Kmh(50), true, UnitSystem.Imperial)), Is.EqualTo(35).Within(0.01));
            Assert.That(ShownMph(RoadSpeedSteps.Step(Kmh(50), false, UnitSystem.Imperial)), Is.EqualTo(30).Within(0.01));
            float thirty = RoadSpeedSteps.FromDisplay(30, UnitSystem.Imperial);
            Assert.That(ShownMph(RoadSpeedSteps.Step(thirty, true, UnitSystem.Imperial)), Is.EqualTo(35).Within(0.01));
            Assert.That(ShownMph(RoadSpeedSteps.Step(RoadSpeedSteps.FromDisplay(80, UnitSystem.Imperial), true, UnitSystem.Imperial)), Is.EqualTo(80).Within(0.01));
        }

        [Test]
        public void SameReadsEqualLimits()
        {
            Assert.That(RoadSpeedSteps.Same(Kmh(50), 50f / 3.6f), Is.True);
            Assert.That(RoadSpeedSteps.Same(Kmh(50), Kmh(60)), Is.False);
        }

        [Test]
        public void ASpeedZoneStartsAtThirtyOrTwentyMphWithinItsBounds()
        {
            Assert.That(ShownKmh(SpeedZones.DefaultLimit(UnitSystem.Metric)), Is.EqualTo(30).Within(0.01));
            Assert.That(ShownMph(SpeedZones.DefaultLimit(UnitSystem.Imperial)), Is.EqualTo(20).Within(0.01));
            foreach (UnitSystem system in new[] { UnitSystem.Metric, UnitSystem.Imperial })
            {
                float lowest = RoadSpeedSteps.Step(0f, false, system), highest = RoadSpeedSteps.Step(100f, true, system);
                Assert.That(lowest, Is.InRange(SpeedZones.MinLimit, SpeedZones.MaxLimit), "every step is a limit the command takes");
                Assert.That(highest, Is.InRange(SpeedZones.MinLimit, SpeedZones.MaxLimit));
            }
        }

        [Test]
        public void TheBrushTakesAStreetByItsMiddleOrAClickOnIt()
        {
            Assert.That(SpeedZones.Covers(64f, 50f, 20f, 6f), Is.True, "its middle is inside");
            Assert.That(SpeedZones.Covers(64f, 200f, 3f, 6f), Is.True, "a click on a long road signs it");
            Assert.That(SpeedZones.Covers(64f, 200f, 30f, 6f), Is.False, "a road the ring only grazes keeps its limit");
        }

        [Test]
        public void AZoneIsSignedWhereItIsEnteredAndNotInside()
        {
            Assert.That(SpeedZones.NeedsSign(Kmh(30), new[] { Kmh(50), Kmh(50) }), Is.True, "turning off a 50 road into the zone");
            Assert.That(SpeedZones.NeedsSign(Kmh(50), new[] { Kmh(50), Kmh(30) }), Is.False, "carrying on along the 50 road");
            Assert.That(SpeedZones.NeedsSign(Kmh(30), new[] { Kmh(30), Kmh(50) }), Is.False, "a junction inside the zone");
            Assert.That(SpeedZones.NeedsSign(Kmh(50), new[] { Kmh(30) }), Is.True, "leaving it");
            Assert.That(SpeedZones.NeedsSign(Kmh(30), new float[0]), Is.False, "a dead end");
        }
    }
}
