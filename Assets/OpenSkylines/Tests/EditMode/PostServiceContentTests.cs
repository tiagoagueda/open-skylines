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
    /// <summary>The base game's post offices and sorting centre (core.europe-services services/post.lua, issue #296), loaded the way a game loads them.</summary>
    public class PostServiceContentTests
    {
        [Test]
        public void PostOfficesHaveVansAndTheSortingCentreSortsMail()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            Assert.That(r.FindCategory(PostalRules.Category), Is.Not.Null, "named after the rulesets' services.post entry");

            ServiceType office = r.Find("post.office");
            Assert.That(office, Is.Not.Null);
            Assert.That(office.CategoryId, Is.EqualTo(PostalRules.Category));
            Assert.That(office.Demand, Is.EqualTo(ServiceDemand.Households));
            Assert.That(office.Has(PostalRules.Effect), Is.True);
            Assert.That(office.Vehicles, Is.Not.Null);
            Assert.That(office.Vehicles.Kind, Is.EqualTo("van"));
            Assert.That(office.Vehicles.Count, Is.GreaterThan(0));
            Assert.That(r.ForAsset("core.europe-services/post-office")?.Id, Is.EqualTo("post.office"));

            ServiceType sorting = r.Find("post.sorting");
            Assert.That(sorting, Is.Not.Null);
            Assert.That(sorting.CategoryId, Is.EqualTo(PostalRules.Category));
            Assert.That(sorting.Demand, Is.EqualTo(ServiceDemand.Mail));
            Assert.That(sorting.Capacity, Is.GreaterThan(0));
            Assert.That(sorting.Vehicles, Is.Null, "rounds go out from post offices only");
        }
    }
}
