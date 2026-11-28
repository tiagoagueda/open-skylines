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
    /// <summary>The base game's police posts, stations and headquarters (core.europe-services services/police.lua, issue #285), loaded the way a game loads them.</summary>
    public class PoliceServiceContentTests
    {
        [Test]
        public void PoliceBuildingsGiveSafetyAndKeepPatrolCars()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(r.FindCategory(PoliceRules.Category), Is.Not.Null);

            (string id, string asset)[] expected =
            {
                ("police.post", "core.europe-services/police-post"),
                ("police.station", "core.europe-city/police-station"),
                ("police.headquarters", "core.europe-services/police-headquarters"),
            };
            int lastCars = 0;
            foreach ((string id, string asset) in expected)
            {
                ServiceType t = r.Find(id);
                Assert.That(t, Is.Not.Null, id);
                Assert.That(t.CategoryId, Is.EqualTo(PoliceRules.Category), id);
                Assert.That(t.PointsOf(PoliceRules.SafetyEffect), Is.GreaterThan(0), id);
                Assert.That(t.Vehicles, Is.Not.Null, id);
                Assert.That(t.Vehicles.Kind, Is.EqualTo("police"), id);
                Assert.That(t.Vehicles.Count, Is.GreaterThan(lastCars), $"{id}: bigger buildings keep more cars");
                lastCars = t.Vehicles.Count;
                Assert.That(t.TravelMode, Is.EqualTo(ServiceTravel.Drive), id);
                Assert.That(r.ForAsset(asset)?.Id, Is.EqualTo(id));
            }

            // Police air support (issue #221): a heliport with one helicopter, covering no homes.
            ServiceType air = r.Find("police.air-support");
            Assert.That(air, Is.Not.Null);
            Assert.That(air.CategoryId, Is.EqualTo(PoliceRules.Category));
            Assert.That(air.Capacity, Is.EqualTo(0));
            Assert.That(air.Vehicles.Flies, Is.True);
            Assert.That(r.ForAsset("core.europe-services/police-heliport")?.Id, Is.EqualTo("police.air-support"));
        }
    }
}
