using NUnit.Framework;
using OpenSkylines.Core.Terrain.Import;

namespace OpenSkylines.Tests
{
    /// <summary>The grid spacing a real place is built with (issue #85).</summary>
    public class GridSpacingTests
    {
        [Test]
        public void RealPlacesOffer4To16Metres()
        {
            CollectionAssert.AreEqual(new[] { 4f, 8f, 16f }, GridSpacing.RealPlaceChoices);
            Assert.That(GridSpacing.IsRealPlaceChoice(GridSpacing.Default));
            // 32 m would drop samples GLO-30 has (about 30 m apart).
            Assert.That(GridSpacing.IsRealPlaceChoice(32f), Is.False);
        }

        [Test]
        public void SamplesMatchTheMapGrid()
        {
            // Lisbon, 40 by 30 km at 8 m: 5001 x 3751 samples.
            Assert.That(GridSpacing.Samples(40_000f, 30_000f, 8f), Is.EqualTo(5001L * 3751L));
            // Halving the spacing about quadruples them.
            Assert.That(GridSpacing.Samples(40_000f, 30_000f, 4f), Is.EqualTo(10001L * 7501L));
            Assert.That(GridSpacing.Samples(40_000f, 30_000f, 16f), Is.EqualTo(2501L * 1876L));
        }

        [Test]
        public void TheLargestMapFitsAtTheDefaultSpacingOnly()
        {
            Assert.That(GridSpacing.Fits(200_000f, 200_000f, 8f));
            Assert.That(GridSpacing.Fits(200_000f, 200_000f, 4f), Is.False);
            Assert.That(GridSpacing.Fits(40_000f, 40_000f, 4f));
        }

        [Test]
        public void ForRealPlaceKeepsTheChoiceWhenItFits()
        {
            Assert.That(GridSpacing.ForRealPlace(4f, 20_000f, 20_000f), Is.EqualTo(4f));
            Assert.That(GridSpacing.ForRealPlace(16f, 20_000f, 20_000f), Is.EqualTo(16f));
        }

        [Test]
        public void ForRealPlaceGoesCoarserWhenTooLarge()
        {
            Assert.That(GridSpacing.ForRealPlace(4f, 200_000f, 200_000f), Is.EqualTo(8f));
            Assert.That(GridSpacing.ForRealPlace(4f, 150_000f, 150_000f), Is.EqualTo(8f));
        }

        [Test]
        public void ForRealPlaceReplacesUnsupportedSpacings()
        {
            // A 32 m choice left over from a generated map, or nonsense.
            Assert.That(GridSpacing.ForRealPlace(32f, 20_000f, 20_000f), Is.EqualTo(8f));
            Assert.That(GridSpacing.ForRealPlace(0f, 20_000f, 20_000f), Is.EqualTo(8f));
        }

        [Test]
        public void EstimatedSizeIsAboutAMegabytePerMillionSamples()
        {
            // Lisbon at 8 m was 19 MB.
            Assert.That(GridSpacing.EstimatedMegabytes(40_000f, 30_000f, 8f), Is.InRange(15.0, 25.0));
        }

        [Test]
        public void OtherSpacingsGetTheirOwnFolder()
        {
            Assert.That(GridSpacing.FolderName("Lisboa", 8f), Is.EqualTo("Lisboa"));
            Assert.That(GridSpacing.FolderName("Lisboa", 4f), Is.EqualTo("Lisboa 4 m"));
            Assert.That(GridSpacing.FolderName("Lisboa", 16f), Is.EqualTo("Lisboa 16 m"));
            Assert.That(GridSpacing.FolderName("Lisboa", 4f), Is.Not.EqualTo(GridSpacing.FolderName("Lisboa", 16f)));
        }
    }
}
