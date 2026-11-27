using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Universities and polytechnics (issue #293): students served by the
    /// coverage, the degree chance from study quality, students from outside
    /// filling the room left, and the base package's higher-education types.
    /// </summary>
    public class HigherEducationTests
    {
        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("education.higher", "Higher education"));
            r.Register(new ServiceType
            {
                Id = "education.university", CategoryId = "education.higher", Demand = ServiceDemand.Students, Capacity = 10, Staff = 2,
                RangeMetres = 8000, Effects = { new ServiceEffect(ServiceEffects.University, 85) },
            });
            r.Register(new ServiceType
            {
                Id = "education.polytechnic", CategoryId = "education.higher", Demand = ServiceDemand.Students, Capacity = 6, Staff = 2,
                RangeMetres = 6000, Effects = { new ServiceEffect(ServiceEffects.University, 75) },
            });
            return r;
        }

        static ServicePoint Point(ServiceRegistry r, int id, string type, float x, float z, int staffingBp = 10_000, bool open = true) =>
            new ServicePoint { Id = id, TypeKey = r.Find(type).Key, X = x, Z = z, StaffingBp = staffingBp, Open = open };

        static ServiceSite Site(float x, float z, int students, int pupils = 0) =>
            new ServiceSite { Key = ServiceSite.KeyOf(x, z), X = x, Z = z, Households = 1, Residents = 2 + students + pupils, Students = students, Pupils = pupils, PrimaryPupils = pupils };

        sealed class Neighbours : INeighbourOutlooks
        {
            readonly int[] m_Populations;
            public Neighbours(params int[] populations) { m_Populations = populations; }
            public int Count => m_Populations.Length;
            public NeighbourOutlook Get(int index) => new NeighbourOutlook { Population = m_Populations[index] };
        }

        [Test]
        public void DegreeChanceFollowsStudyQuality()
        {
            Assert.That(HigherEducation.DegreeChancePercent(Schooling.StandInQuality), Is.EqualTo(80), "a university elsewhere: the rate before #293");
            Assert.That(HigherEducation.DegreeChancePercent(0), Is.EqualTo(60));
            Assert.That(HigherEducation.DegreeChancePercent(85), Is.EqualTo(94));
            Assert.That(HigherEducation.DegreeChancePercent(100), Is.EqualTo(95), "capped");
            Assert.That(HigherEducation.DegreeChancePercent(Schooling.QualityOf(0, 0)), Is.EqualTo(80), "no month at a university yet counts as elsewhere");
        }

        [Test]
        public void StudyQualityIsTheUniversitysPointsTimesStaffing()
        {
            Assert.That(Schooling.PlaceQuality(85, 10_000), Is.EqualTo(85));
            Assert.That(Schooling.PlaceQuality(85, 5_000), Is.EqualTo(42));
            byte months = 0;
            ushort mean = 0;
            for (int m = 0; m < 48; m++) Schooling.Attend(ref months, ref mean, 85);
            Assert.That(Schooling.QualityOf(months, mean), Is.EqualTo(85), "four years at one university");
            Assert.That(HigherEducation.DegreeChancePercent(Schooling.QualityOf(months, mean)), Is.GreaterThan(80));
        }

        [Test]
        public void StudentsGoToTheNearestUniversityWithRoomAndPupilsDoNot()
        {
            ServiceRegistry r = Registry();
            var points = new[] { Point(r, 1, "education.university", 0, 0), Point(r, 2, "education.polytechnic", 3000, 0) };
            var sites = new List<ServiceSite> { Site(100, 0, 4), Site(200, 0, 5), Site(300, 0, 3), Site(400, 0, 0, pupils: 3) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, points);

            Assert.That(map.ServedBy(100, 0, "education.higher"), Is.EqualTo(1));
            Assert.That(map.ServedBy(200, 0, "education.higher"), Is.EqualTo(1));
            Assert.That(map.ServedBy(300, 0, "education.higher"), Is.EqualTo(2), "the university is full (9 of 10): the next home goes to the polytechnic");
            Assert.That(map.ServedBy(400, 0, "education.higher"), Is.EqualTo(0), "pupils take no university place");
            Assert.That(map.Load(1), Is.EqualTo(9));
            Assert.That(map.Load(2), Is.EqualTo(3));
            Assert.That(map.TryServing(100, 0, ServiceEffects.University, out ServicePoint uni), Is.True);
            Assert.That(uni.Id, Is.EqualTo(1));
        }

        [Test]
        public void ApplicantsComeFromTheNeighboursAndTheCountry()
        {
            Assert.That(HigherEducation.NeighboursPopulation(null), Is.EqualTo(0));
            Assert.That(HigherEducation.NeighboursPopulation(new NoNeighbours()), Is.EqualTo(0));
            Assert.That(HigherEducation.NeighboursPopulation(new Neighbours(30_000, 70_000)), Is.EqualTo(100_000));
            Assert.That(HigherEducation.OutsideApplicants(0), Is.EqualTo(HigherEducation.CountryApplicants));
            // 100 000 residents: 4 200 students, a quarter of them drawn.
            Assert.That(HigherEducation.OutsideApplicants(100_000), Is.EqualTo(1050 + HigherEducation.CountryApplicants));
        }

        [Test]
        public void OutsideStudentsFillTheRoomLeftInIdOrder()
        {
            ServiceRegistry r = Registry();
            var points = new[]
            {
                Point(r, 2, "education.polytechnic", 3000, 0),
                Point(r, 1, "education.university", 0, 0),
                Point(r, 3, "education.university", 9000, 9000, open: false),
            };
            var sites = new List<ServiceSite> { Site(100, 0, 4) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, points);
            Assert.That(map.Load(1), Is.EqualTo(4));

            Dictionary<int, int> outside = HigherEducation.OutsideStudents(map, 8);
            Assert.That(outside[1], Is.EqualTo(6), "the university's room left after the city's four");
            Assert.That(outside[2], Is.EqualTo(2), "the rest at the polytechnic");
            Assert.That(outside.ContainsKey(3), Is.False, "a closed one takes nobody");
            Assert.That(HigherEducation.OutsideStudentsAt(map, 100, 2), Is.EqualTo(6), "never more than the room");
            Assert.That(HigherEducation.OutsideStudentsAt(map, 0, 1), Is.EqualTo(0));

            var halfStaffed = new[] { Point(r, 1, "education.university", 0, 0, staffingBp: 5_000) };
            ServiceCoverageMap half = ServiceCoverageMap.Assign(r, sites, halfStaffed);
            Assert.That(HigherEducation.OutsideStudentsAt(half, 100, 1), Is.EqualTo(1), "room is capacity times staffing: 5, less the city's 4");
        }

        static string PackageFolder(string package)
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", package);
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            Assert.Fail($"{package} not found");
            return null;
        }

        [Test]
        public void BasePackageDeclaresUniversitiesForStudentsOnItsOwnModels()
        {
            string folder = PackageFolder("core.europe-services");
            string manifest = File.ReadAllText(Path.Combine(folder, "manifest.toml"));
            Assert.That(manifest, Does.Contain("\"services/higher-education.lua\""), "the manifest lists the file");

            string lua = File.ReadAllText(Path.Combine(folder, "services", "higher-education.lua"));
            MatchCollection types = Regex.Matches(lua, "\\{ id = \"(education\\.[a-z]+)\"[^}]*category = \"education\\.higher\",\\s*assets = \\{ \"core\\.europe-services/([a-z-]+)\" \\},\\s*demand = \"students\"");
            Assert.That(types.Count, Is.EqualTo(2), "a university and a polytechnic, both for students");
            foreach (Match m in types)
            {
                Assert.That(File.Exists(Path.Combine(folder, "assets", m.Groups[2].Value, "asset.toml")), Is.True, $"{m.Groups[1].Value}: its model {m.Groups[2].Value} is in the package");
            }

            Assert.That(Regex.Matches(lua, "effects = \\{ university = \\d+").Count, Is.EqualTo(2), "both teach (the university effect)");
        }
    }
}
