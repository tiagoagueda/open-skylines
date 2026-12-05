using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Services;
using OpenSquare.Scripting;
using UnityEngine;

namespace OpenSquare.Tests
{
    /// <summary>The base game's courthouse and prison (core.europe-services services/justice.lua, issue #286), loaded the way a game loads them.</summary>
    public class JusticeServiceContentTests
    {
        [Test]
        public void CourtsAndPrisonsLoadInTheRulesetsCategories()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            ServiceType court = r.Find("courts.courthouse");
            ServiceType prison = r.Find("prisons.prison");
            Assert.That(court, Is.Not.Null);
            Assert.That(prison, Is.Not.Null);
            Assert.That(court.CategoryId, Is.EqualTo("courts"), "named after the rulesets' services entry, for ownership");
            Assert.That(prison.CategoryId, Is.EqualTo("prisons"));
            Assert.That(court.Demand, Is.EqualTo(ServiceDemand.Cases));
            Assert.That(prison.Demand, Is.EqualTo(ServiceDemand.Inmates));
            Assert.That(court.Capacity, Is.GreaterThan(0));
            Assert.That(prison.Capacity, Is.GreaterThan(0));
            Assert.That(r.ForAsset("core.europe-services/courthouse")?.Id, Is.EqualTo("courts.courthouse"));
            Assert.That(r.ForAsset("core.europe-services/prison")?.Id, Is.EqualTo("prisons.prison"));
        }
    }
}
