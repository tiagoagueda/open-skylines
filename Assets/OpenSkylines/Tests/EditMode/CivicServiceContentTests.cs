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
    /// <summary>
    /// The town hall, libraries, the care home and places of worship
    /// (core.europe-services services/civic.lua, #436), loaded the way a game
    /// loads them: each model is a service the player places, with its staff.
    /// </summary>
    public class CivicServiceContentTests
    {
        [Test]
        public void CivicBuildingsCareAndWorshipAreServices()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            foreach (string category in new[] { "civic", "social_care", "worship" })
            {
                Assert.That(r.FindCategory(category), Is.Not.Null, category);
            }

            var expected = new Dictionary<string, string>
            {
                ["core.europe-city/town-hall"] = "civic.town_hall",
                ["core.europe-city/public-library"] = "civic.library",
                ["core.europe-services/care-home"] = "social_care.care_home",
                ["core.europe-services/modern-church"] = "worship.church",
                ["core.europe-services/small-chapel"] = "worship.chapel",
                ["core.europe-services/mosque"] = "worship.mosque",
                ["core.europe-services/synagogue"] = "worship.synagogue",
            };
            foreach (KeyValuePair<string, string> pair in expected)
            {
                ServiceType type = r.ForAsset(pair.Key);
                Assert.That(type?.Id, Is.EqualTo(pair.Value), pair.Key);
                Assert.That(type.Staff, Is.GreaterThan(0), pair.Value + ": somebody works there");
            }

            Assert.That(r.Find("worship.church").Has(ServiceEffects.Worship), Is.True, "a church is a place of worship within reach");
            Assert.That(r.Find("civic.library").Has(ServiceEffects.Leisure), Is.True, "a library is somewhere to go");
            Assert.That(r.Find("social_care.care_home").Has(ServiceEffects.Healthcare), Is.True);
        }
    }
}
