using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>The charts' arithmetic: round ticks, ranges with gaps, column positions and labels.</summary>
    public class ChartMathsTests
    {
        [TestCase(0.7, 1)]
        [TestCase(1, 1)]
        [TestCase(1.3, 2)]
        [TestCase(2.2, 2.5)]
        [TestCase(3, 5)]
        [TestCase(7, 10)]
        [TestCase(23, 25)]
        [TestCase(0.031, 0.05)]
        [TestCase(1200, 2000)]
        public void StepsAreRound(double rough, double nice)
        {
            Assert.That(ChartMaths.NiceStep(rough), Is.EqualTo(nice).Within(1e-9));
        }

        [Test]
        public void AxisCoversTheDataInRoundSteps()
        {
            ChartAxis a = ChartMaths.Axis(0, 1234, 4);
            Assert.That(a.Min, Is.EqualTo(0));
            Assert.That(a.Max, Is.GreaterThanOrEqualTo(1234));
            Assert.That(a.TickCount - 1, Is.LessThanOrEqualTo(4));
            Assert.That(a.Step, Is.EqualTo(500));
            Assert.That(a.Max, Is.EqualTo(1500));
            for (int i = 0; i < a.TickCount; i++)
            {
                Assert.That(a.Tick(i) / a.Step, Is.EqualTo(System.Math.Round(a.Tick(i) / a.Step)).Within(1e-9), "every tick is a multiple of the step");
            }
        }

        [Test]
        public void AxisReachesZeroUnlessToldNot()
        {
            Assert.That(ChartMaths.Axis(900, 1000).Min, Is.EqualTo(0));
            ChartAxis tight = ChartMaths.Axis(900, 1000, 4, includeZero: false);
            Assert.That(tight.Min, Is.GreaterThanOrEqualTo(800).And.LessThanOrEqualTo(900));
            Assert.That(tight.Max, Is.GreaterThanOrEqualTo(1000));
        }

        [Test]
        public void NegativeValuesGetRoomBelowZero()
        {
            ChartAxis a = ChartMaths.Axis(-320, 180, 4);
            Assert.That(a.Min, Is.LessThanOrEqualTo(-320));
            Assert.That(a.Max, Is.GreaterThanOrEqualTo(180));
            Assert.That(a.Fraction(0), Is.GreaterThan(0).And.LessThan(1));
            Assert.That(a.TickCount - 1, Is.LessThanOrEqualTo(4));
        }

        [Test]
        public void FlatAndEmptyDataStillGiveAnAxis()
        {
            ChartAxis zero = ChartMaths.Axis(0, 0);
            Assert.That(zero.Max, Is.GreaterThan(zero.Min));
            ChartAxis flat = ChartMaths.Axis(50, 50, 4, includeZero: false);
            Assert.That(flat.Min, Is.LessThan(50));
            Assert.That(flat.Max, Is.GreaterThan(50));
            ChartAxis nan = ChartMaths.Axis(double.NaN, double.NaN);
            Assert.That(nan.Max, Is.GreaterThan(nan.Min));
        }

        [Test]
        public void FractionsPlaceValuesOnTheAxis()
        {
            var a = new ChartAxis(0, 200, 50);
            Assert.That(a.TickCount, Is.EqualTo(5));
            Assert.That(a.Fraction(0), Is.EqualTo(0));
            Assert.That(a.Fraction(200), Is.EqualTo(1));
            Assert.That(a.Fraction(50), Is.EqualTo(0.25));
        }

        [Test]
        public void TicksAreWrittenWithTheDecimalsTheyNeed()
        {
            Assert.That(ChartMaths.Decimals(20), Is.EqualTo(0));
            Assert.That(ChartMaths.Decimals(2.5), Is.EqualTo(1));
            Assert.That(ChartMaths.Decimals(0.25), Is.EqualTo(2));
            ChartAxis a = ChartMaths.Axis(0, 0.9, 3);
            Assert.That(a.Step, Is.EqualTo(0.5).Within(1e-12));
            var small = new ChartAxis(0, 0.3, 0.1);
            Assert.That(small.Tick(3), Is.EqualTo(0.3), "no 0.30000000000000004");
        }

        [Test]
        public void RangeSkipsGaps()
        {
            var series = new List<IReadOnlyList<double>>
            {
                new[] { double.NaN, 3, 7 },
                new[] { -2.0, double.NaN },
                null,
            };
            Assert.That(ChartMaths.Range(series, out double min, out double max), Is.True);
            Assert.That(min, Is.EqualTo(-2));
            Assert.That(max, Is.EqualTo(7));
            Assert.That(ChartMaths.Range(new List<IReadOnlyList<double>> { new[] { double.NaN } }, out _, out _), Is.False);
        }

        [Test]
        public void ColumnsSitInTheMiddleOfTheirShare()
        {
            Assert.That(ChartMaths.ColumnCentre(0, 4), Is.EqualTo(0.125));
            Assert.That(ChartMaths.ColumnCentre(3, 4), Is.EqualTo(0.875));
            Assert.That(ChartMaths.ColumnCentre(0, 1), Is.EqualTo(0.5));
        }

        [Test]
        public void LabelsAreSpacedAndTheLastIsAlwaysShown()
        {
            Assert.That(ChartMaths.LabelIndices(4, 6), Is.EqualTo(new[] { 0, 1, 2, 3 }));
            List<int> many = ChartMaths.LabelIndices(37, 6);
            Assert.That(many.Count, Is.LessThanOrEqualTo(6));
            Assert.That(many[many.Count - 1], Is.EqualTo(36));
            Assert.That(many, Is.Ordered);
            Assert.That(ChartMaths.LabelIndices(10, 1), Is.EqualTo(new[] { 9 }));
            Assert.That(ChartMaths.LabelIndices(0, 6), Is.Empty);
        }
    }
}
