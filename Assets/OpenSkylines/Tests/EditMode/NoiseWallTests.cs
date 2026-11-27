using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Noise walls as part of a road's cross-section (issue #111): the supplement, the sides, the price.</summary>
    public class NoiseWallTests
    {
        [TearDown]
        public void TearDown() => RoadCostRules.Current = null;

        static CrossSection Street() => RoadPresets.Get(RoadPresets.LocalStreet);

        [Test]
        public void TheSupplementPutsWallsOnBothEdges()
        {
            CrossSection walled = RoadSupplements.Toggle(Street(), RoadSupplement.NoiseWalls);
            Assert.That(walled.NoiseWalls, Is.EqualTo(NoiseWallSides.Both));
            Assert.That(walled.NoiseWallHeightOrDefault, Is.EqualTo(CrossSection.DefaultNoiseWallHeight));
            Assert.That(RoadSupplements.Has(walled, RoadSupplement.NoiseWalls), Is.True);
            Assert.That(walled.Validate(), Is.Empty);
            Assert.That(walled.TotalWidth, Is.EqualTo(Street().TotalWidth), "walls stand outside the strips");

            CrossSection bare = RoadSupplements.Toggle(walled, RoadSupplement.NoiseWalls);
            Assert.That(bare.NoiseWalls, Is.EqualTo(NoiseWallSides.None));
            Assert.That(bare.NoiseWallHeightOrDefault, Is.EqualTo(0f));
            Assert.That(RoadSupplements.TryParse("noise-walls", out RoadSupplement s) && s == RoadSupplement.NoiseWalls, Is.True);
            Assert.That(RoadSupplements.Street, Has.Member(RoadSupplement.NoiseWalls));
        }

        [Test]
        public void OneSidedWallsChangeSidesWithTheRoad()
        {
            CrossSection left = Street().WithNoiseWalls(RoadSide.Left, true, 4f);
            Assert.That(left.NoiseWalls, Is.EqualTo(NoiseWallSides.Left));
            Assert.That(left.NoiseWallHeight, Is.EqualTo(4f));
            Assert.That(left.Reversed().NoiseWalls, Is.EqualTo(NoiseWallSides.Right));
            Assert.That(left.Mirrored().NoiseWalls, Is.EqualTo(NoiseWallSides.Right));
            Assert.That(left.Clone().NoiseWallHeight, Is.EqualTo(4f));
            Assert.That(left.WithNoiseWalls(RoadSide.Right, true).NoiseWalls, Is.EqualTo(NoiseWallSides.Both));
            Assert.That(left.WithNoiseWalls(RoadSide.Left, false).NoiseWalls, Is.EqualTo(NoiseWallSides.None));
        }

        [Test]
        public void WallsMustBeOfAReasonableHeight()
        {
            Assert.That(Street().WithNoiseWalls(RoadSide.Both, true, 12f).Validate(), Is.Not.Empty);
            Assert.That(Street().WithNoiseWalls(RoadSide.Both, true, 0.5f).Validate(), Is.Not.Empty);
            Assert.That(Street().WithNoiseWalls(RoadSide.Both, true, 6f).Validate(), Is.Empty);
        }

        [Test]
        public void WallsArePricedByTheirFace()
        {
            CrossSection walled = Street().WithNoiseWalls(RoadSide.Both, true, 3f);
            RoadCostQuantities q = RoadCosts.Quantities(walled, 100.0);
            Assert.That(q.NoiseWallArea, Is.EqualTo(2 * 3 * 100.0).Within(1e-6));
            RoadCostEstimate price = RoadCosts.Build(walled, 100.0);
            Assert.That(price[RoadCostItem.NoiseWalls], Is.EqualTo(600L * RoadCostRules.Current.NoiseWallPerSquareMetreCents));
            Assert.That(RoadCosts.UpkeepPerYear(walled, 100.0)[RoadCostItem.NoiseWalls],
                Is.EqualTo(price[RoadCostItem.NoiseWalls] * RoadCostRules.Current.NoiseWallsUpkeepBp / RoadCostRules.BasisPoints));

            // Adding walls to a road pays for the walls alone: the strips are the same.
            RoadCostEstimate upgrade = RoadCosts.Upgrade(Street(), walled, 100.0);
            Assert.That(upgrade.Total, Is.EqualTo(price[RoadCostItem.NoiseWalls]));
        }
    }
}
