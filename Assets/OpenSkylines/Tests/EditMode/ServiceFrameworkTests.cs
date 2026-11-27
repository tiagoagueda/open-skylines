using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>The public service framework's pure part: types as data, coverage, upkeep (docs/design/SERVICES.md).</summary>
    public class ServiceFrameworkTests
    {
        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("health", "Healthcare"));
            r.Register(new ServiceCategory("education", "Education"));
            r.Register(new ServiceType
            {
                Id = "health.clinic", Name = "Clinic", CategoryId = "health", Capacity = 100, Staff = 10, UpkeepCentsPerMonth = 50_000_00,
                RangeMetres = 1000, Effects = { new ServiceEffect(ServiceEffects.Healthcare, 80), new ServiceEffect(ServiceEffects.Quality, 10) },
            });
            r.Register(new ServiceType
            {
                Id = "education.school", Name = "School", CategoryId = "education", Demand = ServiceDemand.Pupils, Capacity = 30, Staff = 4,
                UpkeepCentsPerMonth = 20_000_00, RangeMetres = 800, AssetIds = { "core.europe-services/primary-school" },
                Effects = { new ServiceEffect(ServiceEffects.School, 100), new ServiceEffect(ServiceEffects.Quality, 20) },
            });
            return r;
        }

        static ServicePoint Point(ServiceRegistry r, int id, string type, float x, float z, int staffingBp = 10_000, bool open = true) =>
            new ServicePoint { Id = id, TypeKey = r.Find(type).Key, X = x, Z = z, StaffingBp = staffingBp, Open = open };

        static ServiceSite Site(float x, float z, int residents, int pupils = 0) =>
            new ServiceSite { Key = ServiceSite.KeyOf(x, z), X = x, Z = z, Residents = residents, Households = 1, Pupils = pupils };

        [Test]
        public void TypesAreFoundByIdKeyAndAsset()
        {
            ServiceRegistry r = Registry();
            ServiceType school = r.Find("education.school");
            Assert.That(r.Find(school.Key), Is.SameAs(school));
            Assert.That(r.ForAsset("core.europe-services/primary-school"), Is.SameAs(school));
            Assert.That(r.ForAsset("my.mod/primary-school"), Is.Null, "a full id must match exactly");
            Assert.That(r.TypesOf("health"), Has.Member(r.Find("health.clinic")));
        }

        [Test]
        public void ALaterRegistrationReplacesTheType()
        {
            ServiceRegistry r = Registry();
            int before = r.Types.Count;
            r.Register(new ServiceType { Id = "health.clinic", CategoryId = "health", Capacity = 500 });
            Assert.That(r.Types.Count, Is.EqualTo(before));
            Assert.That(r.Find("health.clinic").Capacity, Is.EqualTo(500));
        }

        [Test]
        public void UnsoundTypesAreRefused()
        {
            ServiceRegistry r = Registry();
            Assert.Throws<ArgumentException>(() => r.Register(new ServiceType { Id = "police.station", CategoryId = "police" }));
            Assert.Throws<ArgumentException>(() => r.Register(new ServiceType { Id = "Bad Id", CategoryId = "health" }));
            Assert.Throws<ArgumentException>(() => r.Register(new ServiceType { Id = "health.x", CategoryId = "health", Effects = { new ServiceEffect("healthcare", 150) } }));
        }

        [Test]
        public void ContentIsReadFromAPlainTree()
        {
            var r = new ServiceRegistry();
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "police", ["name"] = "Police", ["icon"] = "shield" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "police.station", ["name"] = "Police station", ["category"] = "police", ["demand"] = "households",
                        ["capacity"] = 2000.0, ["staff"] = 40.0, ["upkeep"] = 85000.5, ["build_cost"] = 1200000.0, ["range"] = 2500.0,
                        ["assets"] = new List<object> { "core.europe-services/police-station" },
                        ["effects"] = new Dictionary<string, object> { ["safety"] = 70.0, ["quality"] = 5.0 },
                    },
                },
            };
            ServiceContentReader.Read(r, root, "test.lua", "test");
            ServiceType t = r.Find("police.station");
            Assert.That(t, Is.Not.Null);
            Assert.That(t.Demand, Is.EqualTo(ServiceDemand.Households));
            Assert.That(t.UpkeepCentsPerMonth, Is.EqualTo(85000_50));
            Assert.That(t.BuildCostCents, Is.EqualTo(1_200_000_00));
            Assert.That(t.PointsOf("safety"), Is.EqualTo(70));
            Assert.That(t.Package, Is.EqualTo("test"));
            Assert.That(r.FindCategory("police").CostId, Is.EqualTo("services.police"));
        }

        [Test]
        public void BadContentNamesTheFile()
        {
            var root = new Dictionary<string, object>
            {
                ["services"] = new List<object> { new Dictionary<string, object> { ["id"] = "x.y", ["category"] = "none" } },
            };
            var e = Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "bad.lua"));
            StringAssert.Contains("bad.lua", e.Message);
            root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "x" } },
                ["services"] = new List<object> { new Dictionary<string, object> { ["id"] = "x.y", ["category"] = "x", ["demand"] = "dogs" } },
            };
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "bad.lua"));
        }

        [Test]
        public void NearestHomesAreServedFirstUpToCapacity()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "health.clinic", 0, 0) };
            var sites = new[] { Site(500, 0, 60), Site(100, 0, 60), Site(2000, 0, 10) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, points);
            Assert.That(map.ServedBy(100, 0, "health"), Is.EqualTo(1), "the nearest home is served");
            Assert.That(map.ServedBy(500, 0, "health"), Is.EqualTo(0), "no room left for 60 more");
            Assert.That(map.ServedBy(2000, 0, "health"), Is.EqualTo(0), "out of range");
            Assert.That(map.Load(1), Is.EqualTo(60));
            Assert.That(map.Score(100, 0, ServiceEffects.Healthcare), Is.EqualTo(80));
            Assert.That(map.Score(500, 0, ServiceEffects.Healthcare), Is.EqualTo(0));
        }

        [Test]
        public void AFullBuildingSendsHomesToTheNextOne()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "health.clinic", 0, 0), Point(r, 2, "health.clinic", 900, 0) };
            var sites = new[] { Site(100, 0, 80), Site(200, 0, 80) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, points);
            Assert.That(map.ServedBy(100, 0, "health"), Is.EqualTo(1));
            Assert.That(map.ServedBy(200, 0, "health"), Is.EqualTo(2));
            Assert.That(map.Score(200, 0, ServiceEffects.Healthcare), Is.LessThan(80), "the far clinic reaches it weaker");
        }

        [Test]
        public void OnlyClientsOfTheDemandAreServed()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "education.school", 0, 0) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, new[] { Site(50, 0, 3, pupils: 0), Site(60, 0, 4, pupils: 2) }, points);
            Assert.That(map.ServedBy(50, 0, "education"), Is.EqualTo(0), "no pupils, no school");
            Assert.That(map.TryServing(60, 0, ServiceEffects.School, out ServicePoint school), Is.True);
            Assert.That(school.Id, Is.EqualTo(1));
            Assert.That(map.Load(1), Is.EqualTo(2));
        }

        [Test]
        public void EffectsAddUpAcrossCategoriesAndScaleWithStaff()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "health.clinic", 0, 0), Point(r, 2, "education.school", 10, 0, staffingBp: 5000) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, new[] { Site(20, 0, 4, pupils: 2) }, points);
            Assert.That(map.Score(20, 0, ServiceEffects.Quality), Is.EqualTo(10 + 10), "the clinic's 10 and half the school's 20");
        }

        [Test]
        public void StaffingScalesCapacity()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "health.clinic", 0, 0, staffingBp: 5000) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, new[] { Site(100, 0, 60) }, points);
            Assert.That(map.ServedBy(100, 0, "health"), Is.EqualTo(0), "half staffed, it has room for 50");
        }

        [Test]
        public void ClosedBuildingsServeNobody()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "health.clinic", 0, 0, open: false) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, new[] { Site(100, 0, 10) }, points);
            Assert.That(map.ServedBy(100, 0, "health"), Is.EqualTo(0));
            Assert.That(map.AnyWith(ServiceEffects.Healthcare), Is.False);
        }

        [Test]
        public void PlacesThatWereNotHomesGetTheNearestBuilding()
        {
            ServiceRegistry r = Registry();
            ServiceCoverageMap map = ServiceCoverageMap.Empty(r, new[] { Point(r, 1, "health.clinic", 0, 0), Point(r, 2, "health.clinic", 300, 0) });
            Assert.That(map.ServedBy(250, 0, "health"), Is.EqualTo(2));
            Assert.That(map.Score(250, 0, ServiceEffects.Healthcare), Is.EqualTo(80));
            Assert.That(map.Score(5000, 0, ServiceEffects.Healthcare), Is.EqualTo(0));
        }

        [Test]
        public void ARemovedBuildingStopsServingAtOnce()
        {
            ServiceRegistry r = Registry();
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, new[] { Site(100, 0, 10) }, new[] { Point(r, 1, "health.clinic", 0, 0) });
            ServiceCoverageMap after = map.WithPoints(Array.Empty<ServicePoint>());
            Assert.That(after.ServedBy(100, 0, "health"), Is.EqualTo(0));
            Assert.That(after.Score(100, 0, ServiceEffects.Healthcare), Is.EqualTo(0));
        }

        [Test]
        public void TheAssignmentDoesNotDependOnInputOrder()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "health.clinic", 0, 0), Point(r, 2, "health.clinic", 400, 0) };
            var sites = new List<ServiceSite> { Site(100, 0, 40), Site(200, 0, 40), Site(300, 0, 40), Site(150, 50, 40) };
            byte[] a = Bytes(ServiceCoverageMap.Assign(r, sites, points));
            sites.Reverse();
            Array.Reverse(points);
            byte[] b = Bytes(ServiceCoverageMap.Assign(r, sites, points));
            Assert.That(b, Is.EqualTo(a));
        }

        [Test]
        public void TheAssignmentSavesAndReads()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "health.clinic", 0, 0), Point(r, 2, "education.school", 10, 10) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, new[] { Site(100, 0, 10, pupils: 2), Site(-50, 30, 3) }, points);
            byte[] saved = Bytes(map);
            using var reader = new BinaryReader(new MemoryStream(saved));
            ServiceCoverageMap read = ServiceCoverageMap.Read(reader, r, points);
            Assert.That(Bytes(read), Is.EqualTo(saved));
            Assert.That(read.ServedBy(100, 0, "education"), Is.EqualTo(2));
            Assert.That(read.Load(1), Is.EqualTo(13));

            // A registry without education drops that column.
            var smaller = new ServiceRegistry();
            smaller.Register(new ServiceCategory("health", "Healthcare"));
            smaller.Register(r.Find("health.clinic"));
            using var again = new BinaryReader(new MemoryStream(saved));
            ServiceCoverageMap partial = ServiceCoverageMap.Read(again, smaller, points);
            Assert.That(partial.ServedBy(100, 0, "health"), Is.EqualTo(1));
        }

        [Test]
        public void UpkeepIsBookedPerCategoryToTheServicesDepartment()
        {
            ServiceRegistry r = Registry();
            var points = new[]
            {
                Point(r, 1, "health.clinic", 0, 0), Point(r, 2, "health.clinic", 50, 0), Point(r, 3, "education.school", 0, 0, open: false),
            };
            List<(ServiceCategory category, long cents)> upkeep = ServiceUpkeep.MonthlyByCategory(r, points);
            Assert.That(upkeep.Count, Is.EqualTo(2), "every category, zeros included");
            Assert.That(upkeep[0].cents, Is.EqualTo(100_000_00));
            Assert.That(upkeep[1].cents, Is.EqualTo(0), "a closed school costs nothing");
            Assert.That(Departments.All[Departments.ForCost(upkeep[0].category.CostId)].Id, Is.EqualTo(Departments.Services));
            Assert.That(ServiceUpkeep.Staffed(r.Find("health.clinic"), 7500), Is.EqualTo(7));
        }

        [Test]
        public void StraightLineReachFadesToHalfAtTheEdge()
        {
            ServiceRegistry r = Registry();
            ServiceType clinic = r.Find("health.clinic");
            ServicePoint p = Point(r, 1, "health.clinic", 0, 0);
            Assert.That(StraightLineReach.Instance.TryReach(clinic, p, 400, 0, out int near, out _), Is.True);
            Assert.That(near, Is.EqualTo(10_000));
            Assert.That(StraightLineReach.Instance.TryReach(clinic, p, 1000, 0, out int edge, out _), Is.True);
            Assert.That(edge, Is.EqualTo(5000));
            Assert.That(StraightLineReach.Instance.TryReach(clinic, p, 1001, 0, out _, out _), Is.False);
        }

        static byte[] Bytes(ServiceCoverageMap map)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream)) map.Write(w);
            return stream.ToArray();
        }
    }
}
