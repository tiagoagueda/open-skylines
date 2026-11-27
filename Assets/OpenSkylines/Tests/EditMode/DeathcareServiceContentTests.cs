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
    /// <summary>The base game's cemetery and crematorium (core.europe-services services/deathcare.lua, issue #291), loaded the way a game loads them.</summary>
    public class DeathcareServiceContentTests
    {
        [Test]
        public void CemeteriesAndCrematoriaLoadWithHearses()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            ServiceType cemetery = r.Find("deathcare.cemetery");
            ServiceType crematorium = r.Find("deathcare.crematorium");
            Assert.That(cemetery, Is.Not.Null);
            Assert.That(crematorium, Is.Not.Null);
            Assert.That(cemetery.CategoryId, Is.EqualTo(Deathcare.Category), "named after the rulesets' services entry, for ownership");
            Assert.That(cemetery.Demand, Is.EqualTo(ServiceDemand.Graves));
            Assert.That(crematorium.Demand, Is.EqualTo(ServiceDemand.Cremations));
            Assert.That(cemetery.Capacity, Is.GreaterThan(0));
            Assert.That(crematorium.Capacity, Is.GreaterThan(0));
            Assert.That(cemetery.Vehicles, Is.Not.Null, "hearses");
            Assert.That(crematorium.Vehicles, Is.Not.Null, "hearses");
            Assert.That(r.ForAsset("core.europe-services/cemetery")?.Id, Is.EqualTo("deathcare.cemetery"));
        }
    }
}
