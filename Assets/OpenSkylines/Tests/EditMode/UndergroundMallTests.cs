using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>The Unity-free arithmetic of underground shopping malls (<see cref="UndergroundMalls"/>).</summary>
    public class UndergroundMallTests
    {
        static MallType Centre => UndergroundMalls.Type("mall.centre");
        static MallType Arcade => UndergroundMalls.Type("mall.arcade");

        [Test]
        public void TheTypesAreThereWithTheirUnits()
        {
            Assert.That(Centre, Is.Not.Null);
            Assert.That(Arcade, Is.Not.Null);
            Assert.That(UndergroundMalls.Type("mall.nowhere"), Is.Null);
            Assert.That(Centre.ClampLevels(0), Is.EqualTo(Centre.DefaultLevels));
            Assert.That(Centre.ClampLevels(9), Is.EqualTo(Centre.MaxLevels));
            Assert.That(Arcade.Units(1), Is.EqualTo(8));
            Assert.That(Centre.Units(3), Is.EqualTo(48));
            foreach (MallType t in UndergroundMalls.Types)
            {
                // The lettable units fit inside the gross floor of a level.
                Assert.That(t.UnitsPerLevel * t.UnitAreaM2, Is.LessThan(t.Width * t.Depth), t.Id);
            }
        }

        [Test]
        public void ItsEnvelopeRunsFromUnderThePavingToItsRaft()
        {
            UndergroundVolume v = UndergroundMalls.Volume(5, Centre, 100f, 200f, new Vector2(0f, 1f), 20f, 2);
            Assert.That(v.Owner, Is.EqualTo(new UndergroundOwner(UndergroundKind.Station, 5, UndergroundMalls.OwnerDetail)));
            Assert.That(v.Top, Is.EqualTo(20f - UndergroundMalls.RoofCover).Within(1e-4));
            Assert.That(v.Bottom, Is.EqualTo(20f - (1f + 2 * UndergroundMalls.LevelHeight + 1f)).Within(1e-4));
            Assert.That(v.Length, Is.EqualTo(Centre.Depth).Within(1e-3));
            Assert.That(v.HalfWidth, Is.EqualTo(Centre.Width * 0.5f).Within(1e-4));
        }

        [Test]
        public void UnderAStreetItCutsTheMainsButPassesOverADeepTunnel()
        {
            var mall = new[] { UndergroundMalls.Volume(-1, Arcade, 0f, 0f, new Vector2(0f, 1f), 10f, 1) };
            var main = UndergroundVolume.Line(new UndergroundOwner(UndergroundKind.UtilityLine, 7, 1), new Vector3(-50f, 8.6f, 0f), new Vector3(50f, 8.6f, 0f), 0.4f);
            var tunnel = new UndergroundVolume(new UndergroundOwner(UndergroundKind.Tunnel, 3), new Vector3(-50f, -15f, 0f), new Vector3(50f, -15f, 0f), 5f, 3.5f);
            Assert.That(ClashCheck.Find(mall, new[] { main }), Has.Count.EqualTo(1));
            Assert.That(ClashCheck.Find(mall, new[] { tunnel }), Is.Empty);
        }

        [Test]
        public void ItCostsMoreDeeperAndInHardGround()
        {
            long one = UndergroundMalls.BuildCostCents(Centre, 1, 10_000);
            Assert.That(one, Is.EqualTo((long)System.Math.Round(Centre.Width * Centre.Depth) * UndergroundMalls.BuildPerM2Cents));
            Assert.That(UndergroundMalls.BuildCostCents(Centre, 2, 10_000), Is.EqualTo(2 * one));
            Assert.That(UndergroundMalls.BuildCostCents(Centre, 1, 24_000), Is.GreaterThan(one));
        }

        [Test]
        public void AStationLinkBringsFootfall()
        {
            long street = UndergroundMalls.UnitRentCents(Centre, false);
            long station = UndergroundMalls.UnitRentCents(Centre, true);
            Assert.That(street, Is.EqualTo(Centre.UnitAreaM2 * UndergroundMalls.RentPerM2Cents * UndergroundMalls.StreetFootfallBp / 10_000));
            Assert.That(station, Is.GreaterThan(Centre.UnitAreaM2 * UndergroundMalls.RentPerM2Cents), "dearer than a street shop");
            Assert.That(UndergroundMalls.UnitValueCents(Centre, true), Is.GreaterThan(UndergroundMalls.UnitValueCents(Centre, false)));
            Assert.That(UndergroundMalls.WeighedDistance(1000, true), Is.EqualTo(750));
            Assert.That(UndergroundMalls.WeighedDistance(1000, false), Is.EqualTo(1000));
        }
    }
}
