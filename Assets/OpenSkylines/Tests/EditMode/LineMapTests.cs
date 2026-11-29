using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Lines on the map: their colours, and picking one by clicking near its path.</summary>
    public class LineMapTests
    {
        [Test]
        public void ALineWithNoColourOfItsOwnTakesItsNumbersAsBefore()
        {
            Assert.AreEqual(0xE64D40, LineColours.Of(0, 1));
            Assert.AreEqual(0x408CE6, LineColours.Of(0, 2));
            Assert.AreEqual(LineColours.Of(0, 1), LineColours.Of(0, 1 + LineColours.ByNumberCount), "the number colours repeat every eight lines");
            Assert.AreEqual(LineColours.Palette[LineColours.ByNumberCount - 1], LineColours.Of(0, 0), "never out of the palette");
            Assert.AreEqual(LineColours.Palette[6], LineColours.Of(0, -1));
        }

        [Test]
        public void AChosenColourWins()
        {
            Assert.AreEqual(0x123456, LineColours.Of(0x123456, 1));
            Assert.AreEqual(0x123456, LineColours.Of(unchecked((int)0xFF123456), 1), "only the red, green and blue count");
        }

        [Test]
        public void NextStepsThroughThePaletteAndComesRound()
        {
            int colour = 0;
            var seen = new HashSet<int>();
            for (int i = 0; i < LineColours.Palette.Length; i++)
            {
                colour = LineColours.Next(colour, 3);
                Assert.AreNotEqual(0, colour);
                Assert.IsTrue(seen.Add(colour), "each palette colour once");
            }

            Assert.AreEqual(LineColours.Of(0, 3), colour, "back to where it started");
            Assert.AreEqual(LineColours.Palette[4], LineColours.Next(0, 4), "line 4 (palette 3) steps to palette 4");
            Assert.AreEqual(LineColours.Palette[0], LineColours.Next(0x010203, 1), "a colour not in the palette steps to the first");
        }

        [Test]
        public void RgbAndContrast()
        {
            (float r, float g, float b) = LineColours.Rgb(0xFF8000);
            Assert.AreEqual(1f, r, 1e-6f);
            Assert.AreEqual(128f / 255f, g, 1e-6f);
            Assert.AreEqual(0f, b, 1e-6f);
            Assert.IsTrue(LineColours.Dark(0xFFFF80), "dark text on pale yellow");
            Assert.IsFalse(LineColours.Dark(0x1A3D8C), "light text on dark blue");
        }

        [Test]
        public void DistanceToAPathIsToItsNearestSegment()
        {
            var path = new List<(float, float)> { (0f, 0f), (100f, 0f), (100f, 100f) };
            Assert.AreEqual(5f, LinePicking.DistanceToPath(50f, 5f, path), 1e-4f);
            Assert.AreEqual(3f, LinePicking.DistanceToPath(103f, 50f, path), 1e-4f);
            Assert.AreEqual(5f, LinePicking.DistanceToPath(-3f, 4f, path), 1e-4f, "past the end, to the end point");
            Assert.AreEqual(5f, LinePicking.DistanceToPath(3f, 4f, new List<(float, float)> { (0f, 0f) }), 1e-4f);
            Assert.AreEqual(float.PositiveInfinity, LinePicking.DistanceToPath(0f, 0f, new List<(float, float)>()));
        }

        [Test]
        public void ATypedColourIsReadAndWrittenAsHex()
        {
            Assert.IsTrue(LineColours.TryParse("#1a3D8c", out int colour));
            Assert.AreEqual(0x1A3D8C, colour);
            Assert.AreEqual("#1A3D8C", LineColours.Hex(colour));
            Assert.IsTrue(LineColours.TryParse(" f80 ", out colour));
            Assert.AreEqual(0xFF8800, colour);
            Assert.IsTrue(LineColours.TryParse("000000", out colour));
            Assert.AreEqual(1, colour, "black stays chosen: 0 would mean the number's colour");
            foreach (string bad in new[] { null, "", "#", "12345", "1234567", "GG0000", "-12345", "red" })
            {
                Assert.IsFalse(LineColours.TryParse(bad, out _), bad ?? "null");
            }
        }

        [Test]
        public void ALineIsWrittenWithItsNumberAndItsNameWhenItHasOne()
        {
            Assert.AreEqual("12", LineLabels.Of("12", null));
            Assert.AreEqual("12", LineLabels.Of("12", string.Empty));
            Assert.AreEqual("M2 Airport", LineLabels.Of("M2", "Airport"));
        }

        [Test]
        public void PickingTakesTheNearestLineWithinReach()
        {
            IReadOnlyList<(float x, float z)> north = new List<(float, float)> { (0f, 10f), (100f, 10f) };
            IReadOnlyList<(float x, float z)> south = new List<(float, float)> { (0f, -10f), (100f, -10f) };
            var lines = new List<(int, IReadOnlyList<(float x, float z)>)> { (2, north), (5, south) };

            Assert.AreEqual(2, LinePicking.Nearest(lines, 50f, 7f, 8f));
            Assert.AreEqual(5, LinePicking.Nearest(lines, 50f, -4f, 8f));
            Assert.AreEqual(0, LinePicking.Nearest(lines, 50f, 40f, 8f), "nothing within reach");
            Assert.AreEqual(0, LinePicking.Nearest(new List<(int, IReadOnlyList<(float x, float z)>)>(), 0f, 0f, 8f));
        }

        [Test]
        public void LinesOnTheSameStreetPickTheLowerNumberEveryTime()
        {
            IReadOnlyList<(float x, float z)> street = new List<(float, float)> { (0f, 0f), (100f, 0f) };
            var lines = new List<(int, IReadOnlyList<(float x, float z)>)> { (7, street), (3, street), (9, street) };
            Assert.AreEqual(3, LinePicking.Nearest(lines, 50f, 2f, 8f));
        }
    }
}
