using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Day care, primary and secondary schools (issue #292): levels by age, places by level, and how school quality moves outcomes.</summary>
    public class SchoolingTests
    {
        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("education.daycare", "Day care"));
            r.Register(new ServiceCategory("education.primary", "Primary schools"));
            r.Register(new ServiceCategory("education.secondary", "Secondary schools"));
            r.Register(new ServiceType
            {
                Id = "education.daycare", CategoryId = "education.daycare", Demand = ServiceDemand.Infants, Capacity = 10, Staff = 2,
                RangeMetres = 800, Effects = { new ServiceEffect(ServiceEffects.School, 60) },
            });
            r.Register(new ServiceType
            {
                Id = "education.primary", CategoryId = "education.primary", Demand = ServiceDemand.PrimaryPupils, Capacity = 5, Staff = 2,
                RangeMetres = 1000, Effects = { new ServiceEffect(ServiceEffects.School, 75) },
            });
            r.Register(new ServiceType
            {
                Id = "education.secondary", CategoryId = "education.secondary", Demand = ServiceDemand.SecondaryPupils, Capacity = 5, Staff = 2,
                RangeMetres = 2000, Effects = { new ServiceEffect(ServiceEffects.School, 75) },
            });
            return r;
        }

        static ServicePoint Point(ServiceRegistry r, int id, string type, float x, float z, int staffingBp = 10_000) =>
            new ServicePoint { Id = id, TypeKey = r.Find(type).Key, X = x, Z = z, StaffingBp = staffingBp, Open = true };

        static ServiceSite Site(float x, float z, int infants, int primary, int secondary) =>
            new ServiceSite
            {
                Key = ServiceSite.KeyOf(x, z), X = x, Z = z, Households = 1, Residents = 2 + infants + primary + secondary,
                Infants = infants, PrimaryPupils = primary, SecondaryPupils = secondary, Pupils = primary + secondary,
            };

        [Test]
        public void LevelsFollowAge()
        {
            Assert.That(Schooling.LevelOf(true, false, false, 3), Is.EqualTo(SchoolLevel.DayCare));
            Assert.That(Schooling.LevelOf(false, true, false, 6), Is.EqualTo(SchoolLevel.Primary));
            Assert.That(Schooling.LevelOf(false, true, false, 14), Is.EqualTo(SchoolLevel.Primary));
            Assert.That(Schooling.LevelOf(false, true, false, 15), Is.EqualTo(SchoolLevel.Secondary));
            Assert.That(Schooling.LevelOf(false, true, false, 17), Is.EqualTo(SchoolLevel.Secondary));
            Assert.That(Schooling.LevelOf(false, false, true, 19), Is.EqualTo(SchoolLevel.University));
            Assert.That(Schooling.LevelOf(false, false, false, 40), Is.EqualTo(SchoolLevel.None));
        }

        [Test]
        public void EachDemandTakesItsLevels()
        {
            Assert.That(Schooling.Serves(ServiceDemand.PrimaryPupils, SchoolLevel.Primary), Is.True);
            Assert.That(Schooling.Serves(ServiceDemand.PrimaryPupils, SchoolLevel.Secondary), Is.False);
            Assert.That(Schooling.Serves(ServiceDemand.SecondaryPupils, SchoolLevel.Secondary), Is.True);
            Assert.That(Schooling.Serves(ServiceDemand.SecondaryPupils, SchoolLevel.Primary), Is.False);
            Assert.That(Schooling.Serves(ServiceDemand.Pupils, SchoolLevel.Primary), Is.True, "a school for all pupils takes both");
            Assert.That(Schooling.Serves(ServiceDemand.Pupils, SchoolLevel.Secondary), Is.True);
            Assert.That(Schooling.Serves(ServiceDemand.Infants, SchoolLevel.DayCare), Is.True);
            Assert.That(Schooling.Serves(ServiceDemand.Pupils, SchoolLevel.DayCare), Is.False, "infants are not pupils");
            Assert.That(Schooling.Serves(ServiceDemand.Students, SchoolLevel.University), Is.True);
            Assert.That(Schooling.Serves(ServiceDemand.Residents, SchoolLevel.Primary), Is.False);
        }

        [Test]
        public void PupilsAreServedByTheSchoolOfTheirLevel()
        {
            ServiceRegistry r = Registry();
            var points = new[]
            {
                Point(r, 1, "education.daycare", 0, 0), Point(r, 2, "education.primary", 10, 0), Point(r, 3, "education.secondary", 20, 0),
            };
            var sites = new[] { Site(100, 0, 1, 2, 0), Site(200, 0, 0, 0, 3), Site(300, 0, 0, 0, 0) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, points);

            Assert.That(map.ServedBy(100, 0, "education.daycare"), Is.EqualTo(1));
            Assert.That(map.ServedBy(100, 0, "education.primary"), Is.EqualTo(2));
            Assert.That(map.ServedBy(100, 0, "education.secondary"), Is.EqualTo(0), "no secondary pupils there");
            Assert.That(map.ServedBy(200, 0, "education.primary"), Is.EqualTo(0), "no primary pupils there");
            Assert.That(map.ServedBy(200, 0, "education.secondary"), Is.EqualTo(3));
            Assert.That(map.ServedBy(300, 0, "education.primary"), Is.EqualTo(0), "a home without children takes no place");
            Assert.That(map.Load(1), Is.EqualTo(1));
            Assert.That(map.Load(2), Is.EqualTo(2));
            Assert.That(map.Load(3), Is.EqualTo(3));
        }

        [Test]
        public void AFullSchoolLeavesTheFurtherPupilsWithoutAPlace()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 2, "education.primary", 0, 0) };
            var sites = new[] { Site(100, 0, 0, 3, 0), Site(200, 0, 0, 2, 0), Site(300, 0, 0, 1, 0) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, points);
            Assert.That(map.ServedBy(100, 0, "education.primary"), Is.EqualTo(2));
            Assert.That(map.ServedBy(200, 0, "education.primary"), Is.EqualTo(2));
            Assert.That(map.ServedBy(300, 0, "education.primary"), Is.EqualTo(0), "five places, all taken by the nearer homes");
            Assert.That(map.Load(2), Is.EqualTo(5));
        }

        [Test]
        public void SchoolsAreWalkedTo()
        {
            ServiceRegistry r = Registry();
            Assert.That(r.Find("education.daycare").TravelMode, Is.EqualTo(ServiceTravel.Walk));
            Assert.That(r.Find("education.primary").TravelMode, Is.EqualTo(ServiceTravel.Walk));
            Assert.That(r.Find("education.secondary").TravelMode, Is.EqualTo(ServiceTravel.Walk));
        }

        [Test]
        public void ContentNamesTheDemandsByLevel()
        {
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "education.primary" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "a", ["category"] = "education.primary", ["demand"] = "primary_pupils" },
                    new Dictionary<string, object> { ["id"] = "b", ["category"] = "education.primary", ["demand"] = "secondary_pupils" },
                    new Dictionary<string, object> { ["id"] = "c", ["category"] = "education.primary", ["demand"] = "infants" },
                },
            };
            var r = new ServiceRegistry();
            ServiceContentReader.Read(r, root, "education.lua");
            Assert.That(r.Find("a").Demand, Is.EqualTo(ServiceDemand.PrimaryPupils));
            Assert.That(r.Find("b").Demand, Is.EqualTo(ServiceDemand.SecondaryPupils));
            Assert.That(r.Find("c").Demand, Is.EqualTo(ServiceDemand.Infants));
        }

        [Test]
        public void PlaceQualityIsThePointsTimesTheStaffing()
        {
            Assert.That(Schooling.PlaceQuality(75, 10_000), Is.EqualTo(75));
            Assert.That(Schooling.PlaceQuality(75, 5_000), Is.EqualTo(37));
            Assert.That(Schooling.PlaceQuality(75, 0), Is.EqualTo(0));
            Assert.That(Schooling.PlaceQuality(250, 10_000), Is.EqualTo(100));
        }

        [Test]
        public void SchoolQualityIsARunningMean()
        {
            byte months = 0;
            ushort mean = 0;
            Assert.That(Schooling.QualityOf(months, mean), Is.EqualTo(Schooling.StandInQuality), "no schooling yet: the stand-in's");
            Schooling.Attend(ref months, ref mean, 80);
            Assert.That(Schooling.QualityOf(months, mean), Is.EqualTo(80), "the first month sets it");
            Schooling.Attend(ref months, ref mean, 40);
            Assert.That(Schooling.QualityOf(months, mean), Is.EqualTo(60), "two months: their mean");
            for (int i = 0; i < 200; i++) Schooling.Attend(ref months, ref mean, 20);
            Assert.That(Schooling.QualityOf(months, mean), Is.InRange(20, 21), "years at a poor school bring it down");
            Assert.That(months, Is.EqualTo(202));
            for (int i = 0; i < 100; i++) Schooling.Attend(ref months, ref mean, 90);
            Assert.That(months, Is.EqualTo(255), "months stop at 255");
            Assert.That(Schooling.QualityOf(months, mean), Is.InRange(85, 90), "and it still follows a better school");
        }

        [Test]
        public void TheStandInKeepsTheOldRatesAndCitySchoolsBeatIt()
        {
            Assert.That(Schooling.BasicChancePercent(Schooling.StandInQuality), Is.EqualTo(97), "as before issue #292");
            Assert.That(Schooling.SecondaryChancePercent(Schooling.StandInQuality), Is.EqualTo(85));
            Assert.That(Schooling.BasicChancePercent(75), Is.GreaterThan(97));
            Assert.That(Schooling.SecondaryChancePercent(75), Is.GreaterThan(85));
            Assert.That(Schooling.BasicChancePercent(10), Is.LessThan(97), "an understaffed school does worse than the neighbours'");
            Assert.That(Schooling.SecondaryChancePercent(10), Is.LessThan(85));
            Assert.That(Schooling.BasicChancePercent(100), Is.LessThanOrEqualTo(99));
            Assert.That(Schooling.SecondaryChancePercent(100), Is.LessThanOrEqualTo(97));
        }
    }
}
