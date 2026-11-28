using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Service staff hired from the labour market (issue #299): posts, hiring, layoffs, wages on the budget, saves.</summary>
    public class PublicStaffTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        static GoodsCatalog Catalog()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            var farm = new IndustryDef { Id = "farm", LandUse = "agricultural", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            farm.Outputs.Add(new GoodRate(0, 1000));
            c.Add(farm);
            return c;
        }

        static EconomyWorld World(int households = 400, uint seed = 7)
        {
            var services = new EconomyServices { Households = new SyntheticHouseholds(households, new MapPoint(0, 0), 1500, seed), Sites = new VirtualSites() };
            return new EconomyWorld(Catalog(), new FixedFiscalRules(), services, seed, Start);
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += EconomyMath.MsPerHour);
        }

        static PublicPost Post(int id, params int[] posts) => new PublicPost { Id = id, Position = new MapPoint(100, 100), Posts = posts };

        static ServiceType School() => new ServiceType
        {
            Id = "education.primary", Name = "Primary school", CategoryId = "education", Capacity = 300, Staff = 30,
            UpkeepCentsPerMonth = 70_000_00, StaffSkillsMilli = new[] { 100, 300, 500, 100 },
        };

        [Test]
        public void PostsSplitTheStaffBySkill()
        {
            ServiceType t = School();
            Assert.That(ServiceStaffing.Posts(t, 10_000), Is.EqualTo(new[] { 3, 9, 15, 3 }));
            int[] half = ServiceStaffing.Posts(t, 5_000);
            Assert.That(half.Sum(), Is.EqualTo(15), "the posts add up to the staff at the level");
            Assert.That(ServiceStaffing.Posts(t, 0).Sum(), Is.EqualTo(0));
            Assert.That(ServiceStaffing.Posts(new ServiceType { Id = "x.y", Staff = 7 }, 10_000).Sum(), Is.EqualTo(7), "the default mix adds up too");
        }

        [Test]
        public void StaffingIsThePeopleAtWorkUpToTheLevel()
        {
            ServiceType t = School();
            Assert.That(ServiceStaffing.StaffingBp(t, 10_000, 30), Is.EqualTo(10_000));
            Assert.That(ServiceStaffing.StaffingBp(t, 10_000, 15), Is.EqualTo(5_000), "half the staff, half the capacity");
            Assert.That(ServiceStaffing.StaffingBp(t, 4_000, 30), Is.EqualTo(4_000), "never above what the level pays for");
            Assert.That(ServiceStaffing.StaffingBp(t, 10_000, 0), Is.EqualTo(0));
            Assert.That(ServiceStaffing.StaffingBp(new ServiceType { Id = "parks.x" }, 8_000, 0), Is.EqualTo(8_000), "no staff: runs at the level");
        }

        [Test]
        public void TheLabourMarketFillsThePosts()
        {
            EconomyWorld w = World();
            w.SetPublicPosts(new[] { Post(5, 3, 4, 2, 1) });
            RunHours(w, 2);
            PublicEmployer e = w.PublicStaff.Find(5);
            Assert.That(e.Workers, Is.EqualTo(10));
            for (int s = 0; s < GoodDef.SkillCount; s++) Assert.That(e.WorkersAt((SkillLevel)s), Is.EqualTo(e.Posts[s]));
            Assert.That(e.Employees.All(x => x.HouseholdId >= 0), "residents are hired before in-commuters");
            Assert.That(e.Employees.All(x => x.MonthlyWageCents == w.Labour[(int)x.Skill].WageCents), "at the going wage for the post");
            Assert.That(w.Labour.Sum(l => l.Employed), Is.EqualTo(10), "public staff count as employed");
            Assert.That(e.JobId, Is.EqualTo(PublicStaff.JobIdBase + 5));
            Assert.That(PublicStaff.IsJob(e.JobId) && !PublicStaff.IsJob(0));
        }

        [Test]
        public void WithoutPeopleThePostsStayOpen()
        {
            EconomyWorld w = World(households: 0);
            w.SetPublicPosts(new[] { Post(1, 2, 2, 2, 2) });
            RunHours(w, 2);
            Assert.That(w.PublicStaff.Workers(1), Is.EqualTo(0));
            Assert.That(w.Labour.Sum(l => l.Vacancies), Is.EqualTo(8));
        }

        [Test]
        public void FewerPostsLayOffAndGoneBuildingsLetEveryoneGo()
        {
            EconomyWorld w = World();
            var households = (SyntheticHouseholds)w.Services.Households;
            w.SetPublicPosts(new[] { Post(1, 4, 4, 0, 0), Post(2, 2, 0, 0, 0) });
            RunHours(w, 2);
            Assert.That(households.Employed, Is.EqualTo(10));

            int version = w.PublicStaff.Version;
            w.SetPublicPosts(new[] { Post(1, 1, 4, 0, 0) });
            Assert.That(w.PublicStaff.Workers(1), Is.EqualTo(5));
            Assert.That(w.PublicStaff.Find(2), Is.Null, "a building pulled down has no posts");
            Assert.That(households.Employed, Is.EqualTo(5), "the people let go look for work again");
            Assert.That(w.PublicStaff.Version, Is.Not.EqualTo(version));

            version = w.PublicStaff.Version;
            w.SetPublicPosts(new[] { Post(1, 1, 4, 0, 0) });
            Assert.That(w.PublicStaff.Version, Is.EqualTo(version), "the same posts change nothing");
        }

        [Test]
        public void StaffArePaidAtTheMonthsEnd()
        {
            EconomyWorld w = World();
            w.SetPublicPosts(new[] { Post(1, 0, 0, 0, 3) });
            RunHours(w, 24);
            Employee first = w.PublicStaff.Find(1).Employees[0];
            RunHours(w, 24 * 31);
            var after = new List<HouseholdView>();
            w.Services.Households.GetHouseholds(after);
            Assert.That(after.Single(h => h.Id == first.HouseholdId).MonthlyIncomeCents, Is.GreaterThanOrEqualTo(first.MonthlyWageCents / 2), "the wage, after tax, reached the household");
            Assert.That(w.PublicStaff.MonthlyWagesCents(1), Is.GreaterThan(0));
        }

        [Test]
        public void WagesReplaceTheStaffShareOfTheUpkeep()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("education", "Schools"));
            r.Register(School());
            var points = new[] { new ServicePoint { Id = 4, TypeKey = r.Find("education.primary").Key, StaffingBp = 10_000, Open = true } };
            Assert.That(ServiceUpkeep.MonthlyByCategory(r, points)[0].cents, Is.EqualTo(70_000_00), "without the labour market: the whole upkeep");
            long wages = 40_000_00;
            long cents = ServiceUpkeep.MonthlyByCategory(r, points, staffWages: id => id == 4 ? wages : 0)[0].cents;
            Assert.That(cents, Is.EqualTo(21_000_00 + wages), "30 % running costs plus the wages actually paid");
            Assert.That(ServiceUpkeep.MonthlyByCategory(r, points, staffWages: id => 0)[0].cents, Is.EqualTo(21_000_00), "nobody hired, nobody paid");
        }

        [Test]
        public void StaffSkillsAndShareAreReadFromContent()
        {
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "health", ["name"] = "Health" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "health.clinic", ["category"] = "health", ["staff"] = 40.0, ["upkeep"] = 100000.0, ["staff_share"] = 0.6,
                        ["staff_skills"] = new Dictionary<string, object> { ["basic"] = 0.1, ["skilled"] = 0.3, ["professional"] = 0.4, ["expert"] = 0.2 },
                    },
                },
            };
            var reg = new ServiceRegistry();
            ServiceContentReader.Read(reg, root, "test.lua");
            ServiceType t = reg.Find("health.clinic");
            Assert.That(t.StaffSkillsMilli, Is.EqualTo(new[] { 100, 300, 400, 200 }));
            Assert.That(t.StaffShareBp, Is.EqualTo(6_000));
            Assert.That(ServiceStaffing.RunningCostCents(t), Is.EqualTo(40_000_00));

            var bad = (Dictionary<string, object>)((List<object>)root["services"])[0];
            bad["staff_skills"] = new Dictionary<string, object> { ["basic"] = 0.5 };
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "bad.lua"));
            bad["staff_skills"] = new Dictionary<string, object> { ["wizard"] = 1.0 };
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "bad.lua"));
        }

        [Test]
        public void PublicStaffAreSavedAndTheSameHiresFollow()
        {
            byte[] Save(EconomyWorld w)
            {
                var stream = new MemoryStream();
                using (var bw = new BinaryWriter(stream)) w.Write(bw);
                return stream.ToArray();
            }

            EconomyWorld a = World();
            a.SetPublicPosts(new[] { Post(3, 2, 3, 1, 1), Post(9, 1, 1, 1, 0) });
            RunHours(a, 30);
            byte[] saved = Save(a);

            var b = new EconomyWorld(Catalog(), new FixedFiscalRules(), new EconomyServices { Households = new SyntheticHouseholds(), Sites = new VirtualSites() }, 7, 0);
            using (var br = new BinaryReader(new MemoryStream(saved))) b.Read(br);
            Assert.That(Save(b), Is.EqualTo(saved), "the same bytes again");
            Assert.That(b.PublicStaff.Workers(3), Is.EqualTo(a.PublicStaff.Workers(3)));
            Assert.That(b.PublicStaff.Find(9).Posts, Is.EqualTo(new[] { 1, 1, 1, 0 }));

            RunHours(a, 24 * 40);
            RunHours(b, 24 * 40);
            Assert.That(Save(b), Is.EqualTo(Save(a)), "a loaded game goes on as the saved one would");
        }
    }
}
