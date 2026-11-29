using System;
using NUnit.Framework;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;

namespace OpenSkylines.Tests
{
    /// <summary>The measure tool's maths and units (issue #705).</summary>
    public class MeasureMathTests
    {
        static double Flat(double x, double z) => 10.0;

        [Test]
        public void ASlopeGivesItsLengthsHeightAndGrade()
        {
            Measurement m = MeasureMath.Of(new[] { (0.0, 0.0), (300.0, 0.0) }, (x, z) => 5.0 + x * 0.1);
            Assert.That(m.PlanLength, Is.EqualTo(300.0).Within(1e-6));
            Assert.That(m.GroundLength, Is.EqualTo(300.0 * Math.Sqrt(1.01)).Within(1e-6));
            Assert.That(m.HeightDifference, Is.EqualTo(30.0).Within(1e-6));
            Assert.That(m.Direct, Is.EqualTo(Math.Sqrt(300.0 * 300.0 + 30.0 * 30.0)).Within(1e-6));
            Assert.That(m.Grade, Is.EqualTo(0.1).Within(1e-9));
            Assert.That((m.Climb, m.Fall), Is.EqualTo((m.Climb, 0.0)));
            Assert.That(m.Climb, Is.EqualTo(30.0).Within(1e-6));
            Assert.That(m.Area, Is.EqualTo(0.0), "two points enclose nothing");
        }

        [Test]
        public void AHillBetweenLevelEndsCountsAsClimbAndFall()
        {
            Measurement m = MeasureMath.Of(new[] { (0.0, 0.0), (200.0, 0.0) }, (x, z) => 20.0 - Math.Abs(x - 100.0) * 0.2);
            Assert.That(m.HeightDifference, Is.EqualTo(0.0).Within(1e-6));
            Assert.That(m.Climb, Is.EqualTo(20.0).Within(1e-6));
            Assert.That(m.Fall, Is.EqualTo(20.0).Within(1e-6));
            Assert.That(m.Highest - m.Lowest, Is.EqualTo(20.0).Within(1e-6));
            Assert.That(m.GroundLength, Is.GreaterThan(m.PlanLength));
        }

        [Test]
        public void ThreePointsAndMoreGiveTheAreaEitherWayRound()
        {
            var square = new[] { (5000.0, 7000.0), (5100.0, 7000.0), (5100.0, 7050.0), (5000.0, 7050.0) };
            Measurement m = MeasureMath.Of(square, Flat);
            Assert.That(m.Crosses, Is.False);
            Assert.That(m.Area, Is.EqualTo(5000.0).Within(1e-6));
            Assert.That(m.Perimeter, Is.EqualTo(300.0).Within(1e-6));
            Assert.That(m.PlanLength, Is.EqualTo(250.0).Within(1e-6), "the closing side is not part of the path");
            Array.Reverse(square);
            Assert.That(MeasureMath.PolygonArea(square), Is.EqualTo(5000.0).Within(1e-6));
        }

        [Test]
        public void ACrossedOutlineHasNoArea()
        {
            var bowTie = new[] { (0.0, 0.0), (100.0, 100.0), (100.0, 0.0), (0.0, 100.0) };
            Measurement m = MeasureMath.Of(bowTie, Flat);
            Assert.That(m.Crosses, Is.True);
            Assert.That(m.Area, Is.EqualTo(0.0));
            Assert.That(MeasureMath.SelfIntersects(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0), (0.0, 10.0) }), Is.False);
            Assert.That(MeasureMath.Of(null, Flat).PlanLength, Is.EqualTo(0.0));
        }

        [Test]
        public void SmallAreasAreInSquareMetresOrFeet()
        {
            Assert.That(DisplayUnits.SurveyArea(250, UnitSystem.Metric), Does.EndWith("m²"));
            Assert.That(DisplayUnits.SurveyArea(25_000, UnitSystem.Metric), Does.EndWith("ha"));
            Assert.That(DisplayUnits.SurveyArea(250, UnitSystem.Imperial), Does.EndWith("ft²"));
            Assert.That(DisplayUnits.SurveyArea(25_000, UnitSystem.Imperial), Does.EndWith("ac"));
        }
    }
}
