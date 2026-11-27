using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Services;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The service building tool's pure part (issue #278): the menu by
    /// category, the asset a type is put up as, footprints, slope, and what
    /// the inspector says.
    /// </summary>
    public class ServiceToolTests
    {
        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("health", "Healthcare", "heart-pulse"));
            r.Register(new ServiceCategory("police", "Police", "shield"));
            r.Register(new ServiceCategory("education", "Education"));
            r.Register(new ServiceType { Id = "health.clinic", Name = "Clinic", CategoryId = "health", Capacity = 8000, Staff = 40 });
            r.Register(new ServiceType { Id = "education.primary", Name = "Primary school", CategoryId = "education", Demand = ServiceDemand.Pupils, Capacity = 400 });
            r.Register(new ServiceType { Id = "health.hospital", Name = "Hospital", CategoryId = "health", Capacity = 50_000 });
            return r;
        }

        [Test]
        public void TheMenuListsCategoriesWithTypesInRegistryOrder()
        {
            List<(ServiceCategory category, List<ServiceType> types)> menu = ServicePlacement.Menu(Registry());
            Assert.That(menu.Select(m => m.category.Id).ToArray(), Is.EqualTo(new[] { "health", "education" }), "police has no types: no row");
            Assert.That(menu[0].types.Select(t => t.Id).ToArray(), Is.EqualTo(new[] { "health.clinic", "health.hospital" }));
            Assert.That(ServicePlacement.Menu(null), Is.Empty);
            Assert.That(ServicePlacement.Menu(new ServiceRegistry()), Is.Empty);
        }

        [Test]
        public void ATypeIsPutUpAsItsFirstAssetTheCatalogOffers()
        {
            var type = new ServiceType { Id = "health.clinic", AssetIds = { "core.x/old-clinic", "medical-clinic", "core.y/clinic" } };
            string Resolve(string id) => id == "medical-clinic" ? "core.europe-services/medical-clinic" : id == "core.y/clinic" ? id : null;
            Assert.That(ServicePlacement.AssetFor(type, Resolve), Is.EqualTo("core.europe-services/medical-clinic"));
            Assert.That(ServicePlacement.AssetFor(type, _ => null), Is.Null);
            Assert.That(ServicePlacement.AssetFor(new ServiceType { Id = "code.only" }, Resolve), Is.Null);
        }

        [Test]
        public void CapacityScalesWithStaff()
        {
            ServiceType clinic = Registry().Find("health.clinic");
            Assert.That(ServicePlacement.EffectiveCapacity(clinic, 10_000), Is.EqualTo(8000));
            Assert.That(ServicePlacement.EffectiveCapacity(clinic, 5_000), Is.EqualTo(4000));
            Assert.That(ServicePlacement.EffectiveCapacity(clinic, 20_000), Is.EqualTo(8000), "never more than full staff");
            Assert.That(ServicePlacement.EffectiveCapacity(clinic, -1), Is.EqualTo(0));
            Assert.That(ServicePlacement.FullStrengthRadius(new ServiceType { RangeMetres = 1500 }), Is.EqualTo(750f));
        }

        [Test]
        public void FootprintTurnsClockwiseFromNorth()
        {
            // Facing north: width along x, depth along z, front at +z.
            (float x, float z)[] north = ServicePlacement.Corners(100f, 200f, 0f, 30f, 20f);
            AssertPoint(north[0], 85f, 190f);   // back left
            AssertPoint(north[1], 115f, 190f);  // back right
            AssertPoint(north[2], 115f, 210f);  // front right
            AssertPoint(north[3], 85f, 210f);   // front left
            AssertPoint(ServicePlacement.Entrance(100f, 200f, 0f, 20f), 100f, 210f);

            // Facing east (90°): the front at +x, its right hand to the south.
            AssertPoint(ServicePlacement.Entrance(100f, 200f, 90f, 20f), 110f, 200f);
            (float x, float z)[] east = ServicePlacement.Corners(100f, 200f, 90f, 30f, 20f);
            AssertPoint(east[2], 110f, 185f);   // front right
            AssertPoint(east[3], 110f, 215f);   // front left
        }

        [Test]
        public void SlopeCombinesBothDirections()
        {
            Assert.That(ServicePlacement.Slope(10f, 10f, 10f, 10f, 30f, 20f), Is.EqualTo(0f));
            // Rises 2 m from back to front over 20 m: 10 %.
            Assert.That(ServicePlacement.Slope(10f, 10f, 12f, 12f, 30f, 20f), Is.EqualTo(0.1f).Within(1e-5f));
            // Rises 3 m left to right over 30 m and 2 m back to front over 20 m: about 14 %.
            Assert.That(ServicePlacement.Slope(10f, 13f, 15f, 12f, 30f, 20f), Is.EqualTo(0.1414f).Within(1e-3f));
            Assert.That(ServicePlacement.Slope(0f, 0f, 10f, 10f, 30f, 20f), Is.GreaterThan(ServicePlacement.MaxSlope), "too steep to build on");
        }

        [Test]
        public void TheInspectorSaysHowFullAndHowStaffed()
        {
            Assert.That(ServiceFacts.ClientsTone(10, 100, open: true), Is.EqualTo(FactTone.Good));
            Assert.That(ServiceFacts.ClientsTone(100, 100, open: true), Is.EqualTo(FactTone.Warning));
            Assert.That(ServiceFacts.ClientsTone(0, 0, open: true), Is.EqualTo(FactTone.Bad));
            Assert.That(ServiceFacts.ClientsTone(0, 100, open: false), Is.EqualTo(FactTone.Normal));
            Assert.That(ServiceFacts.Status(true, 10_000).Tone, Is.EqualTo(FactTone.Good));
            Assert.That(ServiceFacts.Status(true, 6_000).Tone, Is.EqualTo(FactTone.Warning));
            Assert.That(ServiceFacts.Status(true, 0).Tone, Is.EqualTo(FactTone.Bad));
            Assert.That(ServiceFacts.Status(false, 10_000).Tone, Is.EqualTo(FactTone.Warning));
            Assert.That(ServiceFacts.ClientsLine(ServiceDemand.Pupils), Does.Contain("pupils"));
            Assert.That(ServiceFacts.EffectName(ServiceEffects.Healthcare), Is.EqualTo("Healthcare"));
            Assert.That(ServiceFacts.EffectName("green-space"), Is.EqualTo("green-space"), "an effect only its service knows shows by its key");
        }

        static void AssertPoint((float x, float z) p, float x, float z)
        {
            Assert.That(p.x, Is.EqualTo(x).Within(1e-3f));
            Assert.That(p.z, Is.EqualTo(z).Within(1e-3f));
        }
    }
}
