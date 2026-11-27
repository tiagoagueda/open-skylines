using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>The rules of protected areas and how OpenStreetMap tags become them (Unity-free; also run in .NET).</summary>
    public class ProtectedAreaRulesTests
    {
        [Test]
        public void NatureAndHeritageTakeNoZoningAndFloodPlainsNoHomes()
        {
            Assert.That(ProtectedAreaRules.ZoneRefusal(ProtectedKind.None, "residential"), Is.Null);
            Assert.That(ProtectedAreaRules.ZoneRefusal(ProtectedKind.Nature, "industrial"), Is.Not.Null);
            Assert.That(ProtectedAreaRules.ZoneRefusal(ProtectedKind.Heritage, "commercial"), Is.Not.Null);
            Assert.That(ProtectedAreaRules.ZoneRefusal(ProtectedKind.FloodPlain, "residential"), Is.Not.Null);
            Assert.That(ProtectedAreaRules.ZoneRefusal(ProtectedKind.FloodPlain, "mixed"), Is.Not.Null);
            Assert.That(ProtectedAreaRules.ZoneRefusal(ProtectedKind.FloodPlain, "industrial"), Is.Null);
            Assert.That(ProtectedAreaRules.ZoneRefusal(ProtectedKind.FloodPlain | ProtectedKind.Nature, "industrial"),
                Is.EqualTo(ProtectedAreaRules.ZoneRefusal(ProtectedKind.Nature, "industrial")), "the strictest kind gives the reason");
        }

        [Test]
        public void EachKindConditionsBuildingsItsOwnWay()
        {
            Assert.That(ProtectedAreaRules.BuildingRefusal(ProtectedKind.Nature, ProtectedBuilding.PublicService), Is.Not.Null);
            Assert.That(ProtectedAreaRules.BuildingRefusal(ProtectedKind.Nature, ProtectedBuilding.Utility), Is.Not.Null);
            Assert.That(ProtectedAreaRules.BuildingRefusal(ProtectedKind.Nature, ProtectedBuilding.Stop), Is.Null, "stops go anywhere");

            Assert.That(ProtectedAreaRules.BuildingRefusal(ProtectedKind.Heritage, ProtectedBuilding.PublicService), Is.Null);
            Assert.That(ProtectedAreaRules.BuildingRefusal(ProtectedKind.Heritage, ProtectedBuilding.Transport), Is.Not.Null);

            Assert.That(ProtectedAreaRules.BuildingRefusal(ProtectedKind.FloodPlain, ProtectedBuilding.PublicService), Is.Not.Null);
            Assert.That(ProtectedAreaRules.BuildingRefusal(ProtectedKind.FloodPlain, ProtectedBuilding.Utility), Is.Null);
            Assert.That(ProtectedAreaRules.BuildingRefusal(ProtectedKind.Heritage | ProtectedKind.FloodPlain, ProtectedBuilding.PublicService), Is.Not.Null);
        }

        static ProtectedKind Kinds(params string[] pairs)
        {
            var tags = new Dictionary<string, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) tags[pairs[i]] = pairs[i + 1];
            return ProtectedAreaRules.Classify(tags);
        }

        [Test]
        public void OpenStreetMapTagsBecomeKinds()
        {
            Assert.That(Kinds("boundary", "protected_area", "protect_class", "4"), Is.EqualTo(ProtectedKind.Nature));
            Assert.That(Kinds("boundary", "protected_area"), Is.EqualTo(ProtectedKind.Nature));
            Assert.That(Kinds("boundary", "protected_area", "protect_class", "22"), Is.EqualTo(ProtectedKind.Heritage));
            Assert.That(Kinds("boundary", "national_park"), Is.EqualTo(ProtectedKind.Nature));
            Assert.That(Kinds("leisure", "nature_reserve"), Is.EqualTo(ProtectedKind.Nature));
            Assert.That(Kinds("building", "church", "heritage", "2"), Is.EqualTo(ProtectedKind.Heritage));
            Assert.That(Kinds("heritage", "no"), Is.EqualTo(ProtectedKind.None));
            Assert.That(Kinds("flood_prone", "yes"), Is.EqualTo(ProtectedKind.FloodPlain));
            Assert.That(Kinds("boundary", "hazard", "hazard", "flood"), Is.EqualTo(ProtectedKind.FloodPlain));
            Assert.That(Kinds("leisure", "nature_reserve", "flood_prone", "yes"), Is.EqualTo(ProtectedKind.Nature | ProtectedKind.FloodPlain));
            Assert.That(Kinds("landuse", "residential"), Is.EqualTo(ProtectedKind.None));
        }

        [Test]
        public void ConsoleNamesParse()
        {
            Assert.That(ProtectedAreaRules.Parse("Heritage"), Is.EqualTo(ProtectedKind.Heritage));
            Assert.That(ProtectedAreaRules.Parse("nature"), Is.EqualTo(ProtectedKind.Nature));
            Assert.That(ProtectedAreaRules.Parse("flood"), Is.EqualTo(ProtectedKind.FloodPlain));
            Assert.That(ProtectedAreaRules.Parse("castle"), Is.EqualTo(ProtectedKind.None));
        }
    }
}
