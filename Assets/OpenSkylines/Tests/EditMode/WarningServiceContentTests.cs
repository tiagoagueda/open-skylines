using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Services;
using OpenSkylines.Scripting;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>The base game's warning facilities (core.europe-services services/warning.lua, issue #357), loaded the way a game loads them.</summary>
    public class WarningServiceContentTests
    {
        [Test]
        public void SensorsSirensAndACentre()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            Assert.That(r.FindCategory("civil_protection"), Is.Not.Null, "named after the rulesets' services.civil_protection entry");

            ServiceType siren = r.Find("civil_protection.siren");
            Assert.That(siren?.Warning, Is.Not.Null);
            Assert.That(siren.Warning.SirenMetres, Is.GreaterThan(0));
            Assert.That(siren.Capacity, Is.EqualTo(0), "serves no homes");

            ServiceType centre = r.Find("civil_protection.centre");
            Assert.That(centre?.Warning?.Centre, Is.True);

            // Every kind that can be warned of has a facility that senses it, but the meteor.
            var sensed = new HashSet<string>();
            foreach (ServiceType t in r.Types)
            {
                if (t.Warning == null) continue;
                Assert.That(t.CategoryId, Is.EqualTo("civil_protection"), t.Id);
                foreach (string kind in HazardKinds.All)
                {
                    if (t.Warning.SensesKind(kind)) sensed.Add(kind);
                }
            }

            foreach (string kind in HazardKinds.All)
            {
                if (!WarningRules.Applies(kind) || kind == DisasterIds.Meteor) continue;
                Assert.That(sensed, Has.Member(kind), kind);
            }
        }
    }
}
