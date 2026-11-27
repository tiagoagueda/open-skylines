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
    /// <summary>The base game's park service types (core.europe-parks services/parks.lua, issue #294), loaded the way a game loads them.</summary>
    public class ParksServiceContentTests
    {
        [Test]
        public void ParksLoadAsLeisureServicesForTheirModels()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-parks");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            Assert.That(r.FindCategory("parks"), Is.Not.Null);
            foreach (string id in new[] { "parks.playground", "parks.small", "parks.plaza", "parks.large" })
            {
                ServiceType t = r.Find(id);
                Assert.That(t, Is.Not.Null, id);
                Assert.That(t.CategoryId, Is.EqualTo("parks"));
                Assert.That(t.Demand, Is.EqualTo(ServiceDemand.Residents));
                Assert.That(t.Capacity, Is.GreaterThan(0), $"{id} is an area with a capacity");
                Assert.That(t.Has(ServiceEffects.Leisure), Is.True, $"{id}: leisure trips go there");
                Assert.That(t.Has(ServiceEffects.Quality), Is.True);
                Assert.That(t.Has(ServiceEffects.GreenSpace), Is.True);
                Assert.That(t.TravelMode, Is.EqualTo(ServiceTravel.Walk));
            }

            Assert.That(r.ForAsset("core.europe-parks/town-park")?.Id, Is.EqualTo("parks.large"));
            Assert.That(r.ForAsset("core.europe-parks/pocket-park")?.Id, Is.EqualTo("parks.small"));
            Assert.That(r.ForAsset("core.europe-parks/town-square")?.Id, Is.EqualTo("parks.plaza"));
            Assert.That(r.ForAsset("core.europe-parks/playground")?.Id, Is.EqualTo("parks.playground"));
            Assert.That(r.Find("parks.large").Capacity, Is.GreaterThan(r.Find("parks.small").Capacity));
            Assert.That(r.Find("parks.large").PointsOf(ServiceEffects.Leisure), Is.GreaterThan(r.Find("parks.small").PointsOf(ServiceEffects.Leisure)));
        }
    }
}
