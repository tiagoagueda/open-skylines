using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Service permissions by who runs the service, and service levels per category (issue #282).</summary>
    public class ServicePermissionTests
    {
        ServiceOwnership m_Ownership;
        bool m_GodMode;

        [SetUp]
        public void SetUp()
        {
            m_Ownership = ServiceOwnership.Current;
            m_GodMode = ServiceOwnership.GodMode;
        }

        [TearDown]
        public void TearDown()
        {
            ServiceOwnership.Current = m_Ownership;
            ServiceOwnership.GodMode = m_GodMode;
        }

        static ServiceOwnership Portugal()
        {
            // As core.rules-portugal's services table says.
            var o = new ServiceOwnership();
            o.Set("police", ServiceOwner.State, municipalOption: true);
            o.Set("fire", ServiceOwner.Municipality);
            o.Set("health", ServiceOwner.State);
            o.Set("social_housing", ServiceOwner.Shared);
            o.Set("post", ServiceOwner.Private);
            o.Set("courts", ServiceOwner.State);
            return o;
        }

        static ServiceType Type(string category) => new ServiceType { Id = category + ".a", CategoryId = category };

        [Test]
        public void MunicipalServicesNeedTheServicesPermissions()
        {
            ServiceOwnership.Current = Portugal();
            ServiceOwnership.GodMode = false;
            Assert.That(ServiceOwnership.BuildPermission(Type("fire")), Is.EqualTo(Permissions.ServicesBuild));
            Assert.That(ServiceOwnership.LevelPermission("fire"), Is.EqualTo(Permissions.ServicesLevel));
            Assert.That(ServiceOwnership.BuildPermission(Type("social_housing")), Is.EqualTo(Permissions.ServicesBuild), "shared");
            Assert.That(ServiceOwnership.BuildPermission(Type("police")), Is.EqualTo(Permissions.ServicesBuild), "a municipal police is allowed");
            Assert.That(ServiceOwnership.BuildPermission(Type("parks")), Is.EqualTo(Permissions.ServicesBuild), "not in the ruleset: the municipality's");
            Assert.That(ServiceOwnership.BuildPermission(null), Is.EqualTo(Permissions.ServicesBuild));
            Assert.That(ServiceOwnership.PlayerRuns("fire"), Is.True);
        }

        [Test]
        public void StateServicesNeedTheStateAndGodMode()
        {
            ServiceOwnership.Current = Portugal();
            ServiceOwnership.GodMode = false;
            Assert.That(ServiceOwnership.BuildPermission(Type("health")), Is.EqualTo(Permissions.StateServices));
            Assert.That(ServiceOwnership.LevelPermission("courts"), Is.EqualTo(Permissions.StateServices));
            Assert.That(ServiceOwnership.BuildPermission(Type("post")), Is.EqualTo(Permissions.StateServices), "a private concession");
            Assert.That(ServiceOwnership.PlayerRuns("health"), Is.False);
            ServiceOwnership.GodMode = true;
            Assert.That(ServiceOwnership.PlayerRuns("health"), Is.True);
        }

        [Test]
        public void WithoutARulesetEveryServiceIsTheMunicipality()
        {
            ServiceOwnership.Current = null;
            ServiceOwnership.GodMode = false;
            Assert.That(ServiceOwnership.BuildPermission(Type("health")), Is.EqualTo(Permissions.ServicesBuild));
            Assert.That(ServiceOwnership.PlayerRuns("courts"), Is.True);
        }

        [Test]
        public void TheServiceToolsNeedServicesBuild()
        {
            Assert.That(ToolPermissions.For("services.place"), Is.EqualTo(Permissions.ServicesBuild));
            Assert.That(ToolPermissions.For("services.remove"), Is.EqualTo(Permissions.ServicesBuild));
            Assert.That(Permissions.Builtin, Has.Member(Permissions.ServicesLevel));
        }

        [Test]
        public void LevelsAreClampedAndScaleStaffingAndUpkeep()
        {
            var levels = new ServiceLevels();
            Assert.That(levels.LevelBp("health"), Is.EqualTo(10_000));
            Assert.That(levels.Set("health", 12_000), Is.False, "full service already");
            Assert.That(levels.Set("health", 6_000), Is.True);
            Assert.That(levels.Version, Is.EqualTo(1));
            Assert.That(levels.Set("education", -5), Is.True);
            Assert.That(levels.LevelBp("education"), Is.EqualTo(0));
            Assert.That(levels.StaffingBp("health", 5_000), Is.EqualTo(3_000), "the department's level times the category's");
            Assert.That(levels.StaffingBp("police", 5_000), Is.EqualTo(5_000));
            Assert.That(levels.Upkeep("health", 100_000), Is.EqualTo(60_000));
            Assert.That(levels.Set("health", 10_000), Is.True);
            Assert.That(levels.Reduced, Has.No.Member(new KeyValuePair<string, int>("health", 10_000)));
        }

        [Test]
        public void LevelsAreSaved()
        {
            var levels = new ServiceLevels();
            levels.Set("health", 7_500);
            levels.Set("education", 2_500);
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) levels.Write(w);
            stream.Position = 0;
            using var r = new BinaryReader(stream);
            ServiceLevels read = ServiceLevels.Read(r);
            Assert.That(read.LevelBp("health"), Is.EqualTo(7_500));
            Assert.That(read.LevelBp("education"), Is.EqualTo(2_500));
            Assert.That(read.LevelBp("police"), Is.EqualTo(10_000));
        }

        [Test]
        public void UpkeepFollowsTheCategoryLevel()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("health", "Healthcare"));
            r.Register(new ServiceType { Id = "health.clinic", Name = "Clinic", CategoryId = "health", Capacity = 100, Staff = 10, UpkeepCentsPerMonth = 50_000_00 });
            var points = new[] { new ServicePoint { Id = 1, TypeKey = r.Find("health.clinic").Key, StaffingBp = 10_000, Open = true } };
            var levels = new ServiceLevels();
            levels.Set("health", 5_000);
            Assert.That(ServiceUpkeep.MonthlyByCategory(r, points)[0].cents, Is.EqualTo(50_000_00));
            Assert.That(ServiceUpkeep.MonthlyByCategory(r, points, levels)[0].cents, Is.EqualTo(25_000_00));
        }

        [Test]
        public void TheCityPaysOnlyItsShareOfServicesItDoesNotRun()
        {
            ServiceOwnership.Current = Portugal();
            ServiceOwnership.Current.Set("education", ServiceOwner.Shared, municipalCostShareBp: 4_000);
            ServiceOwnership.GodMode = true;
            Assert.That(ServiceOwnership.CityCost("health", 1_000_000), Is.EqualTo(0), "the state's, even in god mode");
            Assert.That(ServiceOwnership.CityCost("post", 1_000_000), Is.EqualTo(0), "a private operator's");
            Assert.That(ServiceOwnership.CityCost("social_housing", 1_000_000), Is.EqualTo(500_000), "shared: half by default");
            Assert.That(ServiceOwnership.CityCost("education", 1_000_000), Is.EqualTo(400_000), "the ruleset's share");
            Assert.That(ServiceOwnership.CityCost("police", 1_000_000), Is.EqualTo(1_000_000), "a municipal police is the city's");
            Assert.That(ServiceOwnership.CityCost("fire", 1_000_000), Is.EqualTo(1_000_000));
            Assert.That(ServiceOwnership.CityCost("parks", 1_000_000), Is.EqualTo(1_000_000), "not in the ruleset");
            ServiceOwnership.Current = null;
            Assert.That(ServiceOwnership.CityCost("health", 1_000_000), Is.EqualTo(1_000_000), "no ruleset: all the city's");
        }

        [Test]
        public void UpkeepOfStateServicesIsNotBookedOnTheCity()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("health", "Healthcare"));
            r.Register(new ServiceCategory("fire", "Fire"));
            r.Register(new ServiceType { Id = "health.clinic", Name = "Clinic", CategoryId = "health", Capacity = 100, Staff = 10, UpkeepCentsPerMonth = 50_000_00 });
            r.Register(new ServiceType { Id = "fire.station", Name = "Fire station", CategoryId = "fire", Capacity = 100, Staff = 10, UpkeepCentsPerMonth = 30_000_00 });
            var points = new[]
            {
                new ServicePoint { Id = 1, TypeKey = r.Find("health.clinic").Key, StaffingBp = 10_000, Open = true },
                new ServicePoint { Id = 2, TypeKey = r.Find("fire.station").Key, StaffingBp = 10_000, Open = true },
            };
            ServiceOwnership.Current = Portugal();
            var city = ServiceUpkeep.MonthlyByCategory(r, points, cityShareOnly: true);
            Assert.That(city[0].cents, Is.EqualTo(0), "the state pays for its health centres");
            Assert.That(city[1].cents, Is.EqualTo(30_000_00));
            Assert.That(ServiceUpkeep.MonthlyByCategory(r, points)[0].cents, Is.EqualTo(50_000_00), "the full upkeep is still known");
        }
    }
}
