using NUnit.Framework;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Setup;

namespace OpenSquare.Tests
{
    /// <summary>Which speed sign is chosen for a limit and a style (issue #829).</summary>
    public class SpeedSignStylesTests
    {
        static float Kmh(double kmh) => RoadSpeedSteps.FromDisplay(kmh, UnitSystem.Metric);

        static float Mph(double mph) => RoadSpeedSteps.FromDisplay(mph, UnitSystem.Imperial);

        [Test]
        public void MetricUnitsChooseTheViennaStyleAndImperialTheAmericanOne()
        {
            Assert.That(SpeedSignStyles.For(UnitSystem.Metric), Is.SameAs(SpeedSignStyles.Vienna));
            Assert.That(SpeedSignStyles.For(UnitSystem.Imperial), Is.SameAs(SpeedSignStyles.UnitedStates));
        }

        [TestCase(10)]
        [TestCase(50)]
        [TestCase(110)]
        [TestCase(130)]
        public void ViennaHasARingSignForEveryStepFromTenToOneThirty(int kmh)
        {
            Assert.That(SpeedSignStyles.Vienna.ModelFor(Kmh(kmh)), Is.EqualTo("core.europe-signs/speed-limit-" + kmh));
        }

        [Test]
        public void AnOffGridLimitHasNoSign()
        {
            Assert.That(SpeedSignStyles.Vienna.ModelFor(Kmh(45)), Is.Null);
            Assert.That(SpeedSignStyles.Vienna.ModelFor(Kmh(140)), Is.Null);
            Assert.That(SpeedSignStyles.UnitedStates.ModelFor(Kmh(50)), Is.Null, "31 mph");
        }

        [TestCase(5)]
        [TestCase(25)]
        [TestCase(55)]
        [TestCase(80)]
        public void TheAmericanStyleSignsMilesAnHour(int mph)
        {
            Assert.That(SpeedSignStyles.UnitedStates.ModelFor(Mph(mph)), Is.EqualTo("core.europe-signs/speed-limit-mph-" + mph));
        }

        [Test]
        public void EnteringALowerZoneGetsAPlateWhereTheStyleHasOne()
        {
            var others = new[] { Kmh(50f), Kmh(50f) };
            Assert.That(SpeedSignStyles.Vienna.ZoneModelFor(Kmh(30), others), Is.EqualTo("core.europe-signs/zone-30"));
            Assert.That(SpeedSignStyles.UnitedStates.ZoneModelFor(Mph(20), new[] { Mph(30) }), Is.Null, "the US style has no zone plates");
        }

        [Test]
        public void NoPlateWhereTheRoadIsNotTheLowestOrNotAZoneLimit()
        {
            Assert.That(SpeedSignStyles.Vienna.ZoneModelFor(Kmh(30), new[] { Kmh(20f), Kmh(50f) }), Is.Null, "leaving a slower zone");
            Assert.That(SpeedSignStyles.Vienna.ZoneModelFor(Kmh(30), new[] { Kmh(30f) }), Is.Null, "same limit");
            Assert.That(SpeedSignStyles.Vienna.ZoneModelFor(Kmh(80), new[] { Kmh(120f) }), Is.Null, "80 is not a zone limit");
            Assert.That(SpeedSignStyles.Vienna.ZoneModelFor(Kmh(30), new float[0]), Is.Null);
        }

        [Test]
        public void ARegionStyleCanBeAdded()
        {
            var style = new SpeedSignStyle("test", UnitSystem.Metric, "test.pack/limit-", new[] { 40 });
            SpeedSignStyles.Register(style);
            try
            {
                Assert.That(SpeedSignStyles.For(UnitSystem.Metric), Is.SameAs(style));
                Assert.That(style.ModelFor(Kmh(40)), Is.EqualTo("test.pack/limit-40"));
            }
            finally
            {
                // Statics survive between tests: put the built-in style back first.
                SpeedSignStyles.Unregister(style);
            }
        }
    }
}
