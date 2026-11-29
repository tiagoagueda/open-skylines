using NUnit.Framework;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Tests
{
    /// <summary>Which placed asset the props tool's move picks up (issue #618). Pure: runs in .NET too.</summary>
    public class PlacedPickingTests
    {
        [Test]
        public void AFootprintIsPickedAsItIsTurned()
        {
            // 20 m across, 4 m deep, at the origin.
            Assert.That(PlacedPicking.Score(9f, 1f, 0f, 0f, 0f, 20f, 4f), Is.GreaterThan(0f));
            Assert.That(PlacedPicking.Score(1f, 9f, 0f, 0f, 0f, 20f, 4f), Is.LessThan(0f));
            // Turned a quarter, its long side runs north to south.
            Assert.That(PlacedPicking.Score(1f, 9f, 0f, 0f, 90f, 20f, 4f), Is.GreaterThan(0f));
            Assert.That(PlacedPicking.Score(9f, 1f, 0f, 0f, 90f, 20f, 4f), Is.LessThan(0f));
        }

        [Test]
        public void ASmallPropIsPickedNearItsMiddleAndWinsOverWhatItStandsOn()
        {
            float bollard = PlacedPicking.Score(1f, 0.5f, 0f, 0f, 0f, 0.2f, 0.2f);
            float square = PlacedPicking.Score(1f, 0.5f, 3f, 3f, 0f, 30f, 30f);
            Assert.That(bollard, Is.GreaterThan(0f));
            Assert.That(bollard, Is.LessThan(square));
            Assert.That(PlacedPicking.Score(3f, 0f, 0f, 0f, 0f, 0.2f, 0.2f), Is.LessThan(0f));
        }
    }
}
