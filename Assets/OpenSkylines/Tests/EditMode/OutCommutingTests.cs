using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>Residents commuting out to jobs in the regions (issue #302): reach, order, pay, leaving, saves. Plain C#.</summary>
    public class OutCommutingTests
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

        /// <summary>A town of 400 households around the centre, no firms, and a neighbouring town reached by a road <paramref name="roadM"/> metres west.</summary>
        static EconomyWorld World(int roadM, out ExternalRegion town, out FixedConnections connections, int population = 100_000)
        {
            connections = new FixedConnections();
            var services = new EconomyServices { Households = new SyntheticHouseholds(400, new MapPoint(0, 0), 1500, 7), Sites = new VirtualSites(), Connections = connections };
            var w = new EconomyWorld(Catalog(), new FixedFiscalRules(), services, 7, Start);
            town = w.AddRegion(new ExternalRegion { Name = "Town", Kind = RegionKind.Neighbour, Population = population });
            connections.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-roadM, 0), RegionId = town.Id } });
            return w;
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += EconomyMath.MsPerHour);
        }

        static int Seekers(EconomyWorld w)
        {
            var list = new List<JobSeeker>();
            w.Services.Households.GetJobSeekers(list);
            return list.Count;
        }

        /// <summary>Straight-line commutes, one at a time or many to one place in one search; counts both.</summary>
        sealed class BatchTravel : ITravelTimes, ICommutesTo
        {
            public int Single, Batches, BatchedHomes;
            readonly StraightLineTravel m_Plain = new StraightLineTravel();

            public int CommuteSeconds(MapPoint from, MapPoint to)
            {
                Single++;
                return m_Plain.CommuteSeconds(from, to);
            }

            public void CommuteSecondsTo(MapPoint to, IReadOnlyList<MapPoint> froms, int maxSeconds, int[] seconds)
            {
                Batches++;
                BatchedHomes += froms.Count;
                for (int i = 0; i < froms.Count; i++)
                {
                    int t = m_Plain.CommuteSeconds(froms[i], to);
                    seconds[i] = t <= maxSeconds ? t : -1;
                }
            }
        }

        /// <summary>
        /// Issue #550: the trips of every resident looking for work to the road
        /// they would leave by are asked in one search for the road, not one a
        /// home; and the same people take the same jobs as asking one by one.
        /// </summary>
        [Test]
        public void OutCommutersAreAskedAboutInOneSearchALink()
        {
            EconomyWorld one = World(3000, out _, out _);
            EconomyWorld many = World(3000, out _, out _);
            var travel = new BatchTravel();
            many.Services.Travel = travel;
            RunHours(one, 2);
            RunHours(many, 2);
            Assert.That(many.OutsideJobs.Count, Is.GreaterThan(100), "the town takes most of those looking");
            Assert.That(travel.Batches, Is.EqualTo(1), "one search for the town's road");
            Assert.That(travel.Single, Is.EqualTo(0), "no home asked on its own");
            Assert.That(travel.BatchedHomes, Is.GreaterThan(100));
            Assert.That(many.OutsideJobs.Workers.Select(j => (j.PersonId, j.RegionId, j.Skill)),
                Is.EqualTo(one.OutsideJobs.Workers.Select(j => (j.PersonId, j.RegionId, j.Skill))), "the same people take the same jobs");
        }

        [Test]
        public void ARegionOffersJobsByItsJobsAndSkill()
        {
            Assert.That(OutsideJobs.Capacity(50_000, SkillLevel.Basic), Is.EqualTo(1000));
            Assert.That(OutsideJobs.Capacity(50_000, SkillLevel.Expert), Is.EqualTo(200));
            Assert.That(OutsideJobs.Capacity(0, SkillLevel.Skilled), Is.EqualTo(0));
            Assert.That(OutsideJobs.IsJob(OutsideJobs.JobIdOf(3)) && OutsideJobs.RegionOf(OutsideJobs.JobIdOf(3)) == 3);
            Assert.That(OutsideJobs.IsJob(0) || OutsideJobs.IsJob(PublicStaff.JobIdBase), Is.False, "firms' and public posts' ids are not outside jobs");
        }

        [Test]
        public void ResidentsWithoutWorkInTheCityTakeJobsInTheRegion()
        {
            EconomyWorld w = World(3000, out ExternalRegion town, out _);
            int before = Seekers(w);
            RunHours(w, 2);
            Assert.That(w.OutsideJobs.Count, Is.EqualTo(before), "nobody in the city hires: everyone looking works in the town");
            Assert.That(Seekers(w), Is.EqualTo(0));
            Assert.That(((SyntheticHouseholds)w.Services.Households).Employed, Is.EqualTo(before));
            Assert.That(w.OutsideJobs.Workers.All(j => j.RegionId == town.Id && j.LinkId == 1 && j.Gate.Equals(new MapPoint(-3000, 0))), "they leave by the town's road");
            Assert.That(w.OutsideJobs.Workers.All(j => j.MonthlyWageCents >= w.Budget.Rules.MinimumWageMonthCents));
            Assert.That(w.Labour.Sum(l => l.OutCommuters), Is.EqualTo(before));
            Assert.That(w.Labour.Sum(l => l.Employed), Is.EqualTo(0), "out-commuters are not counted as working in the city");
            Assert.That(w.OutsideJobsOpen(town, SkillLevel.Basic), Is.EqualTo(1000 - w.OutsideJobs.CountIn(town.Id, SkillLevel.Basic)));
        }

        [Test]
        public void TooFarOrWithoutAWayOutNobodyGoes()
        {
            EconomyWorld far = World(40_000, out _, out _);
            RunHours(far, 2);
            Assert.That(far.OutsideJobs.Count, Is.EqualTo(0), "more than an hour away");

            EconomyWorld oneWay = World(3000, out ExternalRegion town, out FixedConnections c);
            c.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-3000, 0), RegionId = town.Id, CommutersPerDay = -1 } });
            RunHours(oneWay, 2);
            Assert.That(oneWay.OutsideJobs.Count, Is.EqualTo(0), "a road nobody can come back by takes nobody to work");

            EconomyWorld noJobs = World(3000, out _, out _, population: 0);
            RunHours(noJobs, 2);
            Assert.That(noJobs.OutsideJobs.Count, Is.EqualTo(0), "a region without jobs offers none");
        }

        [Test]
        public void TheCityHiresFirst()
        {
            EconomyWorld w = World(3000, out _, out _);
            w.SetPublicPosts(new[] { new PublicPost { Id = 1, Position = new MapPoint(100, 100), Posts = new[] { 5, 5, 3, 1 } } });
            int looking = Seekers(w);
            RunHours(w, 2);
            Assert.That(w.PublicStaff.Find(1).Workers, Is.EqualTo(14));
            Assert.That(w.PublicStaff.Find(1).Employees.All(e => e.HouseholdId >= 0), "residents fill the city's posts");
            Assert.That(w.OutsideJobs.Count, Is.EqualTo(looking - 14), "the rest work outside");
        }

        [Test]
        public void ARegionWithFewerJobsOrNoRoadLetsPeopleGo()
        {
            EconomyWorld w = World(3000, out ExternalRegion town, out FixedConnections c);
            RunHours(w, 2);
            Assert.That(w.OutsideJobs.Count, Is.GreaterThan(0));

            // A second road to the town: those working there keep their jobs and leave by it when the first goes.
            c.Set(new[] { new ExternalLinkView { Id = 2, Mode = TransportMode.Road, Position = new MapPoint(0, -3000), RegionId = town.Id } });
            RunHours(w, 24);
            Assert.That(w.OutsideJobs.Count, Is.GreaterThan(0));
            Assert.That(w.OutsideJobs.Workers.All(j => j.LinkId == 2 && j.Gate.Equals(new MapPoint(0, -3000))));

            // The town shrinks to no jobs: everyone working there looks for work again.
            town.Jobs = 0;
            RunHours(w, 24);
            Assert.That(w.OutsideJobs.Count, Is.EqualTo(0));
            Assert.That(((SyntheticHouseholds)w.Services.Households).Employed, Is.EqualTo(0));
        }

        [Test]
        public void WagesFromOutsideReachTheHouseholdsAndNoFirmPays()
        {
            EconomyWorld w = World(3000, out _, out _);
            RunHours(w, 24);
            OutsideJob first = w.OutsideJobs.Workers[0];
            RunHours(w, 24 * 31);
            var after = new List<HouseholdView>();
            w.Services.Households.GetHouseholds(after);
            Assert.That(after.Single(h => h.Id == first.HouseholdId).MonthlyIncomeCents, Is.GreaterThanOrEqualTo(first.MonthlyWageCents / 2), "the wage, after the local income tax, reached the household");
            Assert.That(w.OutsideJobs.MonthlyWagesCents, Is.GreaterThan(0));
        }

        [Test]
        public void JobsOpenInTheCityCallPeopleBack()
        {
            // The town lends no workers here, so the city's new posts stay open until the month's end.
            EconomyWorld w = World(3000, out ExternalRegion town, out _);
            System.Array.Clear(town.CommutersAvailable, 0, town.CommutersAvailable.Length);
            RunHours(w, 24);
            int outside = w.OutsideJobs.Count;
            w.SetPublicPosts(new[] { new PublicPost { Id = 1, Position = new MapPoint(100, 100), Posts = new[] { 6, 0, 0, 0 } } });
            RunHours(w, 24 * 32);
            Assert.That(w.PublicStaff.Find(1).Workers, Is.EqualTo(6), "after the month, residents came back to the city's open posts");
            Assert.That(w.PublicStaff.Find(1).Employees.All(e => e.HouseholdId >= 0));
            Assert.That(w.OutsideJobs.Count, Is.LessThanOrEqualTo(outside - 6));
        }

        [Test]
        public void OutCommutersAreSavedAndTheGameGoesOnTheSame()
        {
            byte[] Save(EconomyWorld w)
            {
                var stream = new MemoryStream();
                using (var bw = new BinaryWriter(stream)) w.Write(bw);
                return stream.ToArray();
            }

            EconomyWorld a = World(3000, out _, out _);
            RunHours(a, 30);
            byte[] saved = Save(a);

            var b = new EconomyWorld(Catalog(), new FixedFiscalRules(), new EconomyServices { Households = new SyntheticHouseholds(), Sites = new VirtualSites() }, 7, 0);
            using (var br = new BinaryReader(new MemoryStream(saved))) b.Read(br);
            Assert.That(Save(b), Is.EqualTo(saved), "the same bytes again");
            Assert.That(b.OutsideJobs.Workers.Select(j => (j.PersonId, j.RegionId, j.LinkId, j.MonthlyWageCents)),
                Is.EqualTo(a.OutsideJobs.Workers.Select(j => (j.PersonId, j.RegionId, j.LinkId, j.MonthlyWageCents))));
            Assert.That(b.Labour.Select(l => l.OutCommuters), Is.EqualTo(a.Labour.Select(l => l.OutCommuters)));

            RunHours(a, 24 * 40);
            RunHours(b, 24 * 40);
            Assert.That(Save(b), Is.EqualTo(Save(a)), "a loaded game goes on as the saved one would");
        }
    }
}
