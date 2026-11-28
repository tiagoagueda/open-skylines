using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Scripting;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>The base game's emergency shelter and the schools opened as shelters (core.europe-services services/shelters.lua, issue #358), loaded the way a game loads them.</summary>
    public class ShelterServiceContentTests
    {
        [Test]
        public void SheltersLoadAndSchoolsTakeEvacueesIn()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            ServiceType shelter = r.Find("civil_protection.shelter");
            Assert.That(shelter, Is.Not.Null);
            Assert.That(shelter.CategoryId, Is.EqualTo("civil_protection"), "named after the rulesets' services entry, for ownership");
            Assert.That(shelter.Demand, Is.EqualTo(ServiceDemand.Evacuees));
            Assert.That(EvacuationLedger.ShelterPlaces(shelter), Is.GreaterThan(0));
            Assert.That(EvacuationLedger.ShelterPlaces(r.Find("education.primary")), Is.GreaterThan(0));
            Assert.That(EvacuationLedger.ShelterPlaces(r.Find("education.secondary")), Is.GreaterThan(0));
            Assert.That(EvacuationLedger.ShelterPlaces(r.Find("education.daycare")), Is.EqualTo(0));
        }
    }
}
