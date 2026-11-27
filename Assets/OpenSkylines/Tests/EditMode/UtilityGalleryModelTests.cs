using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The Unity-free rules of utility galleries: what runs in them and how
    /// much room it takes, which lines a gallery holds, its envelope below
    /// the street and what it costs.
    /// </summary>
    public class UtilityGalleryModelTests
    {
        static GalleryType Compact => UtilityGalleries.Type("gallery.compact");
        static GalleryType Standard => UtilityGalleries.Type("gallery.standard");
        static GalleryType Twin => UtilityGalleries.Type("gallery.twin");

        [Test]
        public void TheTypesAreWalkThroughAndGrowInRoomAndPrice()
        {
            GalleryType previous = null;
            foreach (GalleryType t in UtilityGalleries.Types)
            {
                Assert.That(t.InnerHeight, Is.GreaterThanOrEqualTo(2.0f), t.Id + " is tall enough to walk through");
                Assert.That(t.InnerWidth, Is.GreaterThanOrEqualTo(1.5f), t.Id);
                if (previous != null)
                {
                    Assert.That(t.Space, Is.GreaterThan(previous.Space));
                    Assert.That(t.CostCentsPerMetre, Is.GreaterThan(previous.CostCentsPerMetre));
                }

                previous = t;
            }

            Assert.That(UtilityGalleries.Type("gallery.none"), Is.Null);
        }

        [Test]
        public void SewersStayInTheGroundAndGasNeedsItsOwnCell()
        {
            Assert.That(UtilityGalleries.Refusal(Twin, UtilityKind.Sewage, 300), Is.Not.Null);
            Assert.That(UtilityGalleries.Refusal(Twin, UtilityKind.Storm, 600), Is.Not.Null);
            Assert.That(UtilityGalleries.Refusal(Twin, UtilityKind.Radio, 0), Is.Not.Null);
            Assert.That(UtilityGalleries.Refusal(Standard, UtilityKind.Gas, 110), Is.Not.Null);
            Assert.That(UtilityGalleries.Refusal(Twin, UtilityKind.Gas, 110), Is.Null);
            Assert.That(UtilityGalleries.Refusal(Compact, UtilityKind.Water, 400), Is.Not.Null, "a trunk main is too big for the compact one");
            Assert.That(UtilityGalleries.Refusal(Standard, UtilityKind.Water, 400), Is.Null);
            foreach (UtilityKind k in new[] { UtilityKind.Power, UtilityKind.Fibre, UtilityKind.Copper, UtilityKind.Coax, UtilityKind.Water, UtilityKind.Heating })
            {
                Assert.That(UtilityGalleries.Refusal(Compact, k, 100), Is.Null, k + " runs in any gallery");
            }
        }

        [Test]
        public void RoomFillsUpByWhatIsLaid()
        {
            Assert.That(UtilityGalleries.Space(UtilityKind.Power, 4), Is.EqualTo(1));
            Assert.That(UtilityGalleries.Space(UtilityKind.Power, 600), Is.EqualTo(2), "60 kV takes a tray of its own");
            Assert.That(UtilityGalleries.Space(UtilityKind.Water, 150), Is.LessThan(UtilityGalleries.Space(UtilityKind.Water, 600)));
            Assert.That(UtilityGalleries.Space(UtilityKind.Sewage, 300), Is.EqualTo(0));
            Assert.That(UtilityGalleries.Fits(Compact, Compact.Space - 1, 1), Is.True);
            Assert.That(UtilityGalleries.Fits(Compact, Compact.Space - 1, 2), Is.False);
            Assert.That(UtilityGalleries.Fits(Compact, 0, 0), Is.False, "nothing that takes no room is laid in one");
        }

        [Test]
        public void ALineAlongTheAxisIsInsideAndOneAcrossIsNot()
        {
            var a = new Vector2(0f, 0f);
            var b = new Vector2(100f, 0f);
            Assert.That(UtilityGalleries.Holds(a, b, new Vector2(10f, 1f), new Vector2(90f, -2f)), Is.True);
            Assert.That(UtilityGalleries.Holds(a, b, new Vector2(-2f, 0f), new Vector2(102f, 0f)), Is.True, "ends at the gallery's ends, within reach");
            Assert.That(UtilityGalleries.Holds(a, b, new Vector2(50f, -40f), new Vector2(50f, 40f)), Is.False, "across it");
            Assert.That(UtilityGalleries.Holds(a, b, new Vector2(50f, 0f), new Vector2(150f, 0f)), Is.False, "running out past its end");
            Assert.That(UtilityGalleries.Holds(a, b, new Vector2(10f, 5f), new Vector2(90f, 5f)), Is.False, "beside it, not in it");
            Assert.That(UtilityGalleries.Holds(a, b, new Vector2(10f, 0f), new Vector2(10f, 0f)), Is.False, "no length");
        }

        [Test]
        public void ItFollowsTheGroundAMetreDown()
        {
            var owner = new UndergroundOwner(UndergroundKind.Gallery, 3);
            List<UndergroundVolume> pieces = UtilityGalleries.Volumes(owner, Standard, new Vector3(0f, 0f, 0f), new Vector3(100f, 0f, 0f),
                (x, z) => 10f + x * 0.05f);
            Assert.That(pieces, Has.Count.EqualTo(10), "a piece every 10 m");
            foreach (UndergroundVolume v in pieces)
            {
                float midX = (v.A.X + v.B.X) * 0.5f;
                float ground = 10f + midX * 0.05f;
                Assert.That(ground - v.Top, Is.EqualTo(UtilityGalleries.Cover).Within(0.3f));
                Assert.That(v.HalfWidth * 2f, Is.EqualTo(Standard.OuterWidth).Within(1e-4f));
                Assert.That(v.Top - v.Bottom, Is.GreaterThanOrEqualTo(Standard.OuterHeight - 1e-4f));
                Assert.That(v.Owner, Is.EqualTo(owner));
            }

            Assert.That(UtilityGalleries.FloorDepth(Standard), Is.EqualTo(UtilityGalleries.Cover + Standard.OuterHeight).Within(1e-4f));
        }

        [Test]
        public void ABasementAndAMainAcrossAreInItsWay()
        {
            var owner = new UndergroundOwner(UndergroundKind.Gallery, -1);
            List<UndergroundVolume> gallery = UtilityGalleries.Volumes(owner, Standard, new Vector3(-50f, 10f, 0f), new Vector3(50f, 10f, 0f), null);
            var basement = UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Foundation, 1), 0f, 3f, Vector2.UnitX, 20f, 10f, 10f, 4f);
            var main = UndergroundVolume.Line(new UndergroundOwner(UndergroundKind.UtilityLine, 2, 1), new Vector3(20f, 8.6f, -30f), new Vector3(20f, 8.6f, 30f), 0.4f);
            List<Clash> clashes = ClashCheck.Find(gallery, new[] { basement, main });
            Assert.That(clashes, Has.Count.EqualTo(2));
            Assert.That(clashes[0].Owner.Kind, Is.EqualTo(UndergroundKind.Foundation));
            Assert.That(clashes[1].Owner.Kind, Is.EqualTo(UndergroundKind.UtilityLine));
        }

        [Test]
        public void ItCostsByLengthAndGroundAndSavesOnTheLines()
        {
            long soil = UtilityGalleries.CostCents(Standard, 100f, DigClass.Soil);
            Assert.That(soil, Is.EqualTo(Standard.CostCentsPerMetre * 100));
            Assert.That(UtilityGalleries.CostCents(Standard, 100f, DigClass.HardRock), Is.EqualTo(soil * 2));
            Assert.That(UtilityGalleries.CostCents(Standard, 100f, DigClass.SoftRock), Is.GreaterThan(soil));
            Assert.That(UtilityGalleries.CostCents(null, 100f, DigClass.Soil), Is.EqualTo(0));
            Assert.That(UtilityGalleries.UpkeepCentsPerYear(soil), Is.EqualTo(soil * UtilityGalleries.UpkeepBpPerYear / 10_000));
            Assert.That(UtilityGalleries.LineCostCents(1_000_000), Is.EqualTo(350_000));
        }
    }
}
