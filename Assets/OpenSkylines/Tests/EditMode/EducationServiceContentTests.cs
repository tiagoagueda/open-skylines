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
    /// <summary>The base game's day care and schools (core.europe-services services/education.lua, issue #292), loaded the way a game loads them.</summary>
    public class EducationServiceContentTests
    {
        [Test]
        public void SchoolsLoadOneCategoryPerLevelForTheirModels()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            (string id, ServiceDemand demand, SchoolLevel level, string asset)[] expected =
            {
                ("education.daycare", ServiceDemand.Infants, SchoolLevel.DayCare, "core.europe-city/kindergarten"),
                ("education.primary", ServiceDemand.PrimaryPupils, SchoolLevel.Primary, "core.europe-city/primary-school"),
                ("education.secondary", ServiceDemand.SecondaryPupils, SchoolLevel.Secondary, "core.europe-services/secondary-school"),
            };
            var categories = new HashSet<string>();
            foreach ((string id, ServiceDemand demand, SchoolLevel level, string asset) in expected)
            {
                ServiceType t = r.Find(id);
                Assert.That(t, Is.Not.Null, id);
                Assert.That(t.Demand, Is.EqualTo(demand), id);
                Assert.That(Schooling.Serves(t.Demand, level), Is.True, id);
                Assert.That(t.Has(ServiceEffects.School), Is.True, $"{id}: chosen by its school effect");
                Assert.That(t.Capacity, Is.GreaterThan(0));
                Assert.That(t.UpkeepCentsPerMonth, Is.GreaterThan(0));
                Assert.That(t.TravelMode, Is.EqualTo(ServiceTravel.Walk));
                Assert.That(r.ForAsset(asset)?.Id, Is.EqualTo(id));
                Assert.That(r.FindCategory(t.CategoryId), Is.Not.Null);
                categories.Add(t.CategoryId);
            }

            Assert.That(categories.Count, Is.EqualTo(3), "a home has one building of each level");
        }
    }
}
