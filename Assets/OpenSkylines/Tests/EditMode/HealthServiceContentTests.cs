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
    /// <summary>The base game's health services (core.europe-services services/health.lua, issue #289), loaded the way a game loads them.</summary>
    public class HealthServiceContentTests
    {
        [Test]
        public void ClinicsAndHospitalsLoadWithBedsAndAmbulances()
        {
            string folder = Path.Combine(Application.streamingAssetsPath, "Packages", "core.europe-services");
            using ModPackage package = ModPackage.Open(folder);
            var errors = new List<string>();
            ServiceRegistry r = ServiceContent.LoadRegistry(new[] { package }, SimClock.Create(42, GameCalendar.DefaultStartMs), errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));

            Assert.That(r.FindCategory(HealthRules.ClinicCategory), Is.Not.Null);
            Assert.That(r.FindCategory(HealthRules.HospitalCategory), Is.Not.Null);
            foreach (string id in new[] { "health.centre", "health.clinic" })
            {
                ServiceType t = r.Find(id);
                Assert.That(t, Is.Not.Null, id);
                Assert.That(t.CategoryId, Is.EqualTo(HealthRules.ClinicCategory));
                Assert.That(t.PointsOf(ServiceEffects.Healthcare), Is.GreaterThan(60), $"{id} beats the region's floor");
                Assert.That(t.Beds, Is.EqualTo(0));
            }

            ServiceType hospital = r.Find("health.hospital");
            Assert.That(hospital.CategoryId, Is.EqualTo(HealthRules.HospitalCategory));
            Assert.That(hospital.Beds, Is.EqualTo(350));
            Assert.That(hospital.Vehicles, Is.Not.Null);
            Assert.That(hospital.Vehicles.Kind, Is.EqualTo("ambulance"));
            Assert.That(hospital.Vehicles.Count, Is.GreaterThan(0));
            Assert.That(HealthRules.BackgroundInpatients(hospital.Capacity), Is.LessThan(hospital.Beds), "a full catchment leaves beds for emergencies");

            Assert.That(r.ForAsset("core.europe-city/hospital")?.Id, Is.EqualTo("health.hospital"));
            Assert.That(r.ForAsset("core.europe-city/health-centre")?.Id, Is.EqualTo("health.centre"));
            Assert.That(r.ForAsset("core.europe-services/medical-clinic")?.Id, Is.EqualTo("health.clinic"));

            // The air ambulance (issue #221): a heliport of the hospitals with one helicopter and no homes of its own.
            ServiceType air = r.Find("health.air-ambulance");
            Assert.That(air, Is.Not.Null);
            Assert.That(air.CategoryId, Is.EqualTo(HealthRules.HospitalCategory));
            Assert.That(air.Capacity, Is.EqualTo(0));
            Assert.That(air.Beds, Is.EqualTo(0));
            Assert.That(air.Vehicles.Flies, Is.True);
            Assert.That(air.Vehicles.SpeedKmh, Is.GreaterThan(hospital.Vehicles.SpeedKmh));
            Assert.That(air.Vehicles.LaunchSeconds, Is.GreaterThan(0));
            Assert.That(r.ForAsset("core.europe-services/heliport")?.Id, Is.EqualTo("health.air-ambulance"));
        }
    }
}
