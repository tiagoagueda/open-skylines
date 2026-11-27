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
    }
}
