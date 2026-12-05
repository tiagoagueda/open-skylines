using NUnit.Framework;
using OpenSquare.Core.Setup;

namespace OpenSquare.Tests
{
    /// <summary>The units inside a content package's names (issue #776). Plain .NET.</summary>
    public class NameUnitsTests
    {
        [Test]
        public void ALengthInTheOtherSystemIsWrittenInThePlayersUnits()
        {
            Assert.AreEqual("Rail station, 525 ft platform", NameUnits.Convert("Rail station, 160 m platform", UnitSystem.Imperial));
            Assert.AreEqual("Mid-rise block with shops, 39 ft", NameUnits.Convert("Mid-rise block with shops, 12 m", UnitSystem.Imperial));
            Assert.AreEqual("Platform, 12 m", NameUnits.Convert("Platform, 40 ft", UnitSystem.Metric));
            Assert.That(NameUnits.Convert("Freight sidings, 4 roads of 120 m", UnitSystem.Imperial), Is.EqualTo("Freight sidings, 4 roads of 394 ft"));
        }

        [Test]
        public void AFigureInThePlayersOwnUnitsIsLeftAsWritten()
        {
            Assert.AreEqual("Rail station, 160 m platform", NameUnits.Convert("Rail station, 160 m platform", UnitSystem.Metric));
            Assert.AreEqual("Block, 12.5 m", NameUnits.Convert("Block, 12.5 m", UnitSystem.Metric), "no rounding of what needs no conversion");
            Assert.AreEqual("Platform, 40 ft", NameUnits.Convert("Platform, 40 ft", UnitSystem.Imperial));
        }

        [Test]
        public void ASpeedOnASignStaysAsItsFaceReadsIt()
        {
            Assert.AreEqual("Speed limit 50 km/h", NameUnits.Convert("Speed limit 50 km/h", UnitSystem.Imperial));
            Assert.AreEqual("Speed limit 30 mph", NameUnits.Convert("Speed limit 30 mph", UnitSystem.Metric));
            Assert.IsEmpty(NameUnits.Unreadable("Speed limit 50 km/h"));
        }

        [Test]
        public void SmallSizesKeepTheirSmallSteps()
        {
            Assert.AreEqual("Track, 56.5 in gauge", NameUnits.Convert("Track, 1435 mm gauge", UnitSystem.Imperial));
            Assert.AreEqual("Pipe, 300 mm", NameUnits.Convert("Pipe, 11.811 in", UnitSystem.Metric));
        }

        [Test]
        public void WordsAndNamesWithoutFiguresAreNotTouched()
        {
            Assert.AreEqual("Platform 3 in the north", NameUnits.Convert("Platform 3 in the north", UnitSystem.Metric));
            Assert.AreEqual("Platform 3 in the north", NameUnits.Convert("Platform 3 in the north", UnitSystem.Imperial));
            Assert.AreEqual("Line 12 minutes apart", NameUnits.Convert("Line 12 minutes apart", UnitSystem.Imperial));
            Assert.AreEqual("Rail platform", NameUnits.Convert("Rail platform", UnitSystem.Imperial));
            Assert.IsNull(NameUnits.Convert(null, UnitSystem.Imperial));
            Assert.AreEqual(string.Empty, NameUnits.Convert(string.Empty, UnitSystem.Imperial));
            Assert.IsEmpty(NameUnits.Unreadable("Platform 3 in the north"));
        }

        [Test]
        public void UnitsTheGameCannotReadAreListedAsWritten()
        {
            Assert.That(NameUnits.Unreadable("Tug, 40 knots, 5 t bollard pull"), Is.EqualTo(new[] { "40 knots", "5 t" }));
            Assert.That(NameUnits.Unreadable("Depot, 2 acres"), Is.EqualTo(new[] { "2 acres" }));
            Assert.That(NameUnits.Unreadable("Hall, 300 m²"), Is.EqualTo(new[] { "300 m²" }));
            Assert.IsEmpty(NameUnits.Unreadable("Rail station, 160 m platform"));
            Assert.AreEqual("Tug, 40 knots", NameUnits.Convert("Tug, 40 knots", UnitSystem.Imperial));
        }

        [Test]
        public void SeveralFiguresInOneNameAreAllConverted()
        {
            Assert.AreEqual("Yard, 328 ft by 164 ft", NameUnits.Convert("Yard, 100 m by 50 m", UnitSystem.Imperial));
        }

        [Test]
        public void TheBasePackagesWriteOnlyUnitsTheGameReads()
        {
            foreach (string name in new[]
            {
                "Rail station, 160 m platform", "Main rail station, 240 m platform", "High-speed station, 400 m platform",
                "Underground station, 120 m platforms", "Freight sidings, 4 roads of 120 m", "Mid-rise block with shops, 18 m", "Speed limit 120 km/h",
            })
            {
                Assert.IsEmpty(NameUnits.Unreadable(name), name);
            }
        }
    }
}
