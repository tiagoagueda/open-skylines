using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The utility menus' families, built from the catalogue (issue #604), and
    /// the data every HUD entry carries (issue #600). Runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class UtilityFamiliesTests
    {
        [SetUp]
        public void BuiltIn() => UtilityCatalog.UseBuiltIn();

        [TearDown]
        public void Restore() => UtilityCatalog.UseBuiltIn();

        static IEnumerable<string> AllTypes() => UtilityCatalog.Lines.Select(l => l.Id).Concat(UtilityCatalog.Facilities.Select(f => f.Id));

        [Test]
        public void EveryTypeButTheRetiredSolarFarmIsInOneFamily()
        {
            List<string> listed = UtilityFamilies.Keys.SelectMany(UtilityFamilies.Members).ToList();
            Assert.That(listed, Is.Unique);
            Assert.That(AllTypes().Except(listed).ToList(), Is.EqualTo(new List<string> { "power.solar" }));
            Assert.That(UtilityFamilies.FamilyOfType("power.solar"), Is.Null);
            Assert.That(UtilityCatalog.Facility("power.solar").Family, Is.EqualTo(UtilityFamilies.Retired));
        }

        [Test]
        public void EveryFamilyTheGameNamesHasTypesAndComesInItsOrder()
        {
            Assert.That(UtilityFamilies.Keys.ToList(), Is.EqualTo(UtilityFamilies.Known.Select(k => k.Key).ToList()));
            foreach (UtilityFamilyInfo known in UtilityFamilies.Known)
            {
                if (known.Key == UtilityFamilies.Demand) continue;
                foreach (string id in UtilityFamilies.Members(known.Key))
                {
                    UtilityKind kind = UtilityCatalog.Line(id)?.Kind ?? UtilityCatalog.Facility(id).Kind;
                    Assert.That(kind, Is.EqualTo(known.Kind), id);
                }
            }
        }

        static void AssertMembers(string family, params string[] ids) =>
            Assert.That(UtilityFamilies.Members(family).ToList(), Is.EqualTo(ids.ToList()), family);

        [Test]
        public void TheTypesNoMenuListedHaveTheirPlace()
        {
            AssertMembers(UtilityFamilies.PowerStorage, "power.battery", "power.pumped_storage");
            AssertMembers(UtilityFamilies.Pumps, "water.pump", "water.pump_small");
            AssertMembers(UtilityFamilies.Transformers, "power.transformer", "power.transformer_compact", "power.substation", "power.substation_compact",
                "power.substation_150", "power.substation_220", "power.substation_400", "power.substation_400_220", "power.substation_400_150");
        }

        [Test]
        public void VariantsKeepTheOrderPlayersKnow()
        {
            // The first is what the family opens at.
            AssertMembers(UtilityFamilies.GridConnections, "power.grid_mv", "power.grid_hv", "power.grid_150", "power.grid_220", "power.grid_400");
            AssertMembers(UtilityFamilies.SewageTreatment, "sewage.treatment_small", "sewage.treatment_large", "sewage.connection");
            AssertMembers(UtilityFamilies.OverheadLines, "power.lv_overhead", "power.mv_overhead", "power.hv_overhead",
                "power.vhv_150_overhead", "power.vhv_220_overhead", "power.vhv_400_overhead");
            Assert.That(UtilityFamilies.Members(UtilityFamilies.PowerPlants)[0], Is.EqualTo(SolarFarm.FacilityTypeId));
            AssertMembers(UtilityFamilies.WindArrayCables, WindFarms.ArrayCableId);
            AssertMembers(UtilityFamilies.WindSubstations, "power.wind_substation");
            AssertMembers(UtilityFamilies.WindSubstationsMv, "power.wind_substation_mv");
            AssertMembers(UtilityFamilies.GasWells, GasWells.TypeId);
            AssertMembers(UtilityFamilies.GasLngTerminals, Regasification.TypeId);
            AssertMembers(UtilityFamilies.GasRegulators, GasPressure.RegulatorTypeId);
        }

        [Test]
        public void APackagesTypesAreListedAsTheCatalogueChanges()
        {
            Assert.That(UtilityFamilies.FamilyOfType("mod.battery"), Is.Null);
            var set = new UtilityTypeSet();
            foreach (LineType l in UtilityCatalog.BuiltInLines) set.Add(l);
            foreach (FacilityType f in UtilityCatalog.BuiltInFacilities) set.Add(f);
            // One that names no family, one in a family of the game's own with a place, two in a family of its own, one retired.
            set.Add(new FacilityType { Id = "mod.battery", Name = "Mod battery", Kind = UtilityKind.Power, Role = FacilityRole.Producer, Output = OutputProfile.Storage });
            set.Add(new FacilityType { Id = "mod.kiosk", Name = "Mod kiosk", Kind = UtilityKind.Power, Role = FacilityRole.Transformer, LowRating = 4, Family = UtilityFamilies.Transformers, Order = 5 });
            set.Add(new LineType { Id = "mod.duct_2", Name = "Mod duct, {0} mm", NameArgument = 200, Kind = UtilityKind.Heating, Family = "mod.ducts", Order = 2 });
            set.Add(new LineType { Id = "mod.duct_1", Name = "Mod duct, {0} mm", NameArgument = 100, Kind = UtilityKind.Heating, Family = "mod.ducts", Order = 1 });
            set.Add(new LineType { Id = "mod.old", Name = "Old", Kind = UtilityKind.Water, Family = UtilityFamilies.Retired });
            UtilityCatalog.Use(set);

            AssertMembers(UtilityFamilies.PowerStorage, "power.battery", "power.pumped_storage", "mod.battery");
            Assert.That(UtilityFamilies.Members(UtilityFamilies.Transformers)[0], Is.EqualTo("mod.kiosk"));
            AssertMembers("mod.ducts", "mod.duct_1", "mod.duct_2");
            Assert.That(UtilityFamilies.Keys[UtilityFamilies.Keys.Count - 1], Is.EqualTo("mod.ducts"), "a package's own families come last");
            Assert.That(UtilityFamilies.IsKnown("mod.ducts"), Is.False);
            Assert.That(UtilityFamilies.KindOf("mod.ducts"), Is.EqualTo(UtilityKind.Heating));
            Assert.That(UtilityFamilies.NameOf("mod.ducts"), Is.EqualTo("Mod duct, 100 mm"), "named after its first member");
            Assert.That(UtilityFamilies.FamilyOfType("mod.old"), Is.Null);

            UtilityCatalog.UseBuiltIn();
            Assert.That(UtilityFamilies.Members("mod.ducts"), Is.Empty);
        }

        [Test]
        public void EveryUtilityMenuIsInTheUtilitiesCategory()
        {
            foreach (string group in new[] { "Electricity", "Water", "Sewage", "Storm drains", "Gas", "Telecommunications", "District heating" })
            {
                Assert.That(HudTaxonomy.Of(group).category, Is.EqualTo(HudTaxonomy.Utilities), group);
            }
        }

        [Test]
        public void EveryGroupsCategoryIsOneOfTheSeven()
        {
            Assert.That(HudTaxonomy.Categories.Count, Is.EqualTo(7));
            foreach (string group in HudTaxonomy.Groups)
            {
                Assert.That(HudTaxonomy.Categories, Has.Member(HudTaxonomy.Of(group).category), group);
            }

            Assert.That(HudTaxonomy.Of("My plugin"), Is.EqualTo((HudTaxonomy.More, "plugins")));
            Assert.That(HudTaxonomy.RowFamily("Roads", "line kinds"), Is.EqualTo("roads.line-kinds"));
            Assert.That(HudTaxonomy.RowFamily("Roads", null), Is.Null);
        }

        [Test]
        public void APriceSaysWhatItIsFor()
        {
            Assert.That(HudPrice.None.IsNone, Is.True);
            Assert.That(HudPrice.None.Text(), Is.Null);
            Assert.That(HudPrice.Each(0).Text(), Is.Null, "free: no price to show");
            Assert.That(HudPrice.Each(100_000).Text(), Is.Not.Null.And.Not.EqualTo(HudPrice.PerKm(100_000).Text()));
            Assert.That(HudPrice.PerKm(5), Is.Not.EqualTo(HudPrice.Each(5)));
        }
    }
}
