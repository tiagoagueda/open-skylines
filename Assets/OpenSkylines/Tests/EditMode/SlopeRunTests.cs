using NUnit.Framework;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Tests
{
    /// <summary>The slope's numbers and the typed height (issue #699).</summary>
    public class SlopeRunTests
    {
        [Test]
        public void TheSlopeIsEvenAndStaysBetweenItsEnds()
        {
            Assert.That(SlopeRun.Height(10f, 30f, 0f), Is.EqualTo(10f));
            Assert.That(SlopeRun.Height(10f, 30f, 0.25f), Is.EqualTo(15f));
            Assert.That(SlopeRun.Height(10f, 30f, 1f), Is.EqualTo(30f));
            Assert.That(SlopeRun.Height(10f, 30f, 2f), Is.EqualTo(30f));
        }

        [Test]
        public void ALongLineIsCutIntoShortPieces()
        {
            Assert.That(SlopeRun.Pieces(1f), Is.EqualTo(1));
            Assert.That(SlopeRun.Pieces(SlopeRun.PieceLength), Is.EqualTo(1));
            Assert.That(SlopeRun.Pieces(SlopeRun.PieceLength * 10 + 1), Is.EqualTo(11));
        }

        [Test]
        public void TheGradeIsSignedPercent()
        {
            Assert.That(SlopeRun.Percent(5, 100), Is.EqualTo(5));
            Assert.That(SlopeRun.Percent(-3, 60), Is.EqualTo(-5));
            Assert.That(SlopeRun.Percent(3, 0), Is.EqualTo(0));
        }

        [Test]
        public void AHeightIsTypedInThePlayersUnit()
        {
            Assert.That(DisplayUnits.TryParseHeight(" 12.5 ", out double metric, UnitSystem.Metric), Is.True);
            Assert.That(metric, Is.EqualTo(12.5));
            Assert.That(DisplayUnits.TryParseHeight("100", out double feet, UnitSystem.Imperial), Is.True);
            Assert.That(feet, Is.EqualTo(30.48).Within(1e-9));
            Assert.That(DisplayUnits.TryParseHeight("-4", out double below, UnitSystem.Metric), Is.True);
            Assert.That(below, Is.EqualTo(-4));
        }

        [TestCase("")]
        [TestCase("ten")]
        [TestCase("1,250.5")]
        [TestCase("NaN")]
        [TestCase(null)]
        public void WhatIsNotAHeightIsRefused(string text) =>
            Assert.That(DisplayUnits.TryParseHeight(text, out _, UnitSystem.Metric), Is.False);

        [Test]
        public void TheEntryBoxShowsTheNumberItReadsBack()
        {
            foreach (UnitSystem system in new[] { UnitSystem.Metric, UnitSystem.Imperial })
            {
                string shown = DisplayUnits.HeightEntry(120.4, system);
                Assert.That(DisplayUnits.TryParseHeight(shown, out double metres, system), Is.True);
                Assert.That(metres, Is.EqualTo(120.4).Within(0.01));
            }
        }
    }
}
