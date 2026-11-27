using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Services;
using OpenSkylines.Scripting;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>The base game's waste collection type (core.europe-waste services/waste.lua, issue #283), loaded the way a game loads it.</summary>
    public class WasteServiceContentTests
    {
        [Test]
        public void TheRefuseDepotSendsTrucksOnRounds()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-waste");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            Assert.That(r.FindCategory(WasteRules.Category), Is.Not.Null);
            ServiceType depot = r.ForAsset("core.europe-waste/refuse-depot");
            Assert.That(depot, Is.Not.Null);
            Assert.That(depot.CategoryId, Is.EqualTo(WasteRules.Category));
            Assert.That(depot.Vehicles, Is.Not.Null);
            Assert.That(depot.Vehicles.Kind, Is.EqualTo("refuse"));
            Assert.That(depot.Vehicles.Rounds, Is.True);
            Assert.That(depot.Vehicles.Capacity, Is.GreaterThan(1000), "kilograms a truck carries");
        }

        [Test]
        public void TheWasteFacilitiesAreServicesThatTakeWaste()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-waste");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            var kinds = new Dictionary<string, WasteFacilityKind>
            {
                ["core.europe-waste/landfill"] = WasteFacilityKind.Landfill,
                ["core.europe-waste/recycling-centre"] = WasteFacilityKind.Recycling,
                ["core.europe-waste/materials-recovery-facility"] = WasteFacilityKind.Recycling,
                ["core.europe-waste/composting-site"] = WasteFacilityKind.Composting,
                ["core.europe-waste/transfer-station"] = WasteFacilityKind.Transfer,
            };
            foreach (KeyValuePair<string, WasteFacilityKind> kv in kinds)
            {
                ServiceType t = r.ForAsset(kv.Key);
                Assert.That(t, Is.Not.Null, kv.Key);
                Assert.That(t.CategoryId, Is.EqualTo(WasteRules.Category), kv.Key);
                Assert.That(t.Demand, Is.EqualTo(ServiceDemand.Waste), kv.Key);
                Assert.That(t.Waste, Is.Not.Null, kv.Key);
                Assert.That(t.Waste.Kind, Is.EqualTo(kv.Value), kv.Key);
                Assert.That(t.Capacity, Is.GreaterThan(0), kv.Key);
                Assert.That(t.Vehicles, Is.Null, $"{kv.Key}: the depots' trucks bring the waste");
            }

            Assert.That(r.ForAsset("core.europe-waste/landfill").Waste.NuisanceMetres, Is.GreaterThan(0), "a landfill smells");
        }
    }
}
