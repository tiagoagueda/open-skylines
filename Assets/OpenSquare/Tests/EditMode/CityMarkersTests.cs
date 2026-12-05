using System.Collections.Generic;
using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Utilities;
using OpenSquare.UI;

namespace OpenSquare.Tests
{
    /// <summary>The markers over the city: problem icons (issue #662), what the hover card says first (#663) and site progress (#670).</summary>
    public class CityMarkersTests
    {
        static ProblemInput Fine() => new ProblemInput
        {
            RoadChecked = true,
            ReachesRoad = true,
            UtilitiesKnown = true,
            Power = PowerService.On,
            Water = WaterService.Ok,
            Sewage = DrainService.Ok,
        };

        static ProblemInput Shop()
        {
            ProblemInput i = Fine();
            i.HasFirm = true;
            i.FirmKind = IndustryKind.Retail;
            i.FirmAgeDays = 100;
            i.Workers = 5;
            i.TargetWorkers = 5;
            i.LastSalesCents = i.LastRevenueCents = 2000;
            i.WeakSalesCents = 1000;
            return i;
        }

        [Test]
        public void ABuildingWithEverythingHasNoProblem()
        {
            Assert.That(ProblemFacts.Detect(Fine()), Is.EqualTo(BuildingProblem.None));
            Assert.That(ProblemFacts.Detect(Shop()), Is.EqualTo(BuildingProblem.None));
        }

        [Test]
        public void NothingKnownIsNothingWrong()
        {
            Assert.That(ProblemFacts.Detect(default), Is.EqualTo(BuildingProblem.None));
        }

        [Test]
        public void EachMissingServiceHasItsIcon()
        {
            ProblemInput i = Fine();
            i.Power = PowerService.Shed;
            i.Water = WaterService.Dry;
            i.Sewage = DrainService.BackedUp;
            i.ReachesRoad = false;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(
                BuildingProblem.NoPower | BuildingProblem.NoWater | BuildingProblem.NoSewage | BuildingProblem.NoRoadAccess));
        }

        [Test]
        public void LowOrShortWaterIsAWaterProblemAsTheCardWarns()
        {
            foreach (WaterService water in new[] { WaterService.LowPressure, WaterService.HighPressure, WaterService.Short })
            {
                ProblemInput i = Fine();
                i.Water = water;
                Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.NoWater), water.ToString());
                Assert.That(ProblemFacts.Warnings(BuildingProblem.NoWater, i), Is.EqualTo(BuildingProblem.NoWater), water.ToString());
            }
        }

        [Test]
        public void NotConnectedCountsOnceNeverConnectedOrAfterItHadBeen()
        {
            ProblemInput i = Fine();
            i.Power = PowerService.NotConnected;
            i.Water = WaterService.NotConnected;
            i.Sewage = DrainService.NotConnected;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.None), "just finished, or a city without the networks");
            i.Missing = HookupNetworks.Power;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.NoPower));
            Assert.That(ProblemFacts.NeverConnected(BuildingProblem.NoPower, i), Is.True);
            i.Ever = HookupNetworks.Water;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.NoPower | BuildingProblem.NoWater));
            Assert.That(ProblemFacts.NeverConnected(BuildingProblem.NoWater, i), Is.False);
        }

        [Test]
        public void AnIconAndTheCityProblemsListAgreeOnTheSameBuilding()
        {
            var shared = new[]
            {
                (BuildingProblem.NoPower, CityProblemKind.Electricity),
                (BuildingProblem.NoWater, CityProblemKind.Water),
                (BuildingProblem.NoSewage, CityProblemKind.Sewage),
                (BuildingProblem.Crime, CityProblemKind.Crime),
                (BuildingProblem.Abandoned, CityProblemKind.Abandoned),
            };
            var records = new[] { (HookupNetworks.None, HookupNetworks.None), (HookupNetworks.All, HookupNetworks.None), (HookupNetworks.None, HookupNetworks.All) };
            foreach (PowerService power in (PowerService[])System.Enum.GetValues(typeof(PowerService)))
            foreach (WaterService water in (WaterService[])System.Enum.GetValues(typeof(WaterService)))
            foreach (DrainService sewage in (DrainService[])System.Enum.GetValues(typeof(DrainService)))
            foreach ((HookupNetworks missing, HookupNetworks ever) in records)
            foreach (float crime in new[] { 0f, 60f })
            foreach (bool abandoned in new[] { false, true })
            {
                var i = new ProblemInput
                {
                    UtilitiesKnown = true, Power = power, Water = water, Sewage = sewage,
                    Missing = missing, Ever = ever, CrimeIndex = crime, Abandoned = abandoned,
                };
                BuildingProblem icons = ProblemFacts.Detect(i);
                var tally = new CityProblemTally();
                tally.AddBuilding(i, 0, 0f, 0f, 0f);
                List<CityProblem> list = tally.Worst(int.MaxValue);
                foreach ((BuildingProblem problem, CityProblemKind kind) in shared)
                {
                    CityProblem line = list.Find(p => p.Kind == kind);
                    Assert.That(line != null, Is.EqualTo((icons & problem) != 0), $"{kind}: {power} {water} {sewage} {missing} {ever} {crime} {abandoned}");
                    if (line != null && (kind == CityProblemKind.Electricity || kind == CityProblemKind.Water || kind == CityProblemKind.Sewage))
                    {
                        Assert.That(line.Reason, Is.EqualTo(ProblemFacts.Describe(problem, i).English));
                    }
                }
            }
        }

        [Test]
        public void AnAbandonedBuildingShowsOnlyThat()
        {
            ProblemInput i = Fine();
            i.Abandoned = true;
            i.Power = PowerService.NotConnected;
            i.CrimeIndex = 90f;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.Abandoned));
        }

        [Test]
        public void UnderHalfItsWorkersIsAProblemOnceItHasHadTimeToHire()
        {
            ProblemInput i = Shop();
            i.Workers = 3;
            i.TargetWorkers = 6;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.None), "half is enough");
            i.Workers = 2;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.NoWorkers));
            i.FirmAgeDays = ProblemFacts.HiringDays - 1;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.None));
        }

        [Test]
        public void WeakSalesAreTooFewCustomersAfterAWholeMonth()
        {
            ProblemInput i = Shop();
            i.LastSalesCents = 999;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.NoCustomers));
            i.FirmAgeDays = ProblemFacts.TradingDays - 1;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.None));
            i.FirmAgeDays = ProblemFacts.TradingDays;
            i.FirmKind = IndustryKind.Producer;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.None), "a factory has no customers at its door");
            i.FirmKind = IndustryKind.Service;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.None), "a service that took money");
            i.LastRevenueCents = 0;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.NoCustomers));
        }

        [Test]
        public void CrimeShowsFromTheHighLevel()
        {
            ProblemInput i = Fine();
            i.CrimeIndex = 29f;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.None));
            i.CrimeIndex = 30f;
            Assert.That(ProblemFacts.Detect(i), Is.EqualTo(BuildingProblem.Crime));
        }

        [Test]
        public void TheTopProblemIsTheMostUrgentAndTheFilterTakesKindsOut()
        {
            BuildingProblem all = BuildingProblem.Crime | BuildingProblem.NoWater | BuildingProblem.NoWorkers;
            Assert.That(ProblemFacts.Top(all), Is.EqualTo(BuildingProblem.NoWater));
            Assert.That(ProblemFacts.Top(all & ~BuildingProblem.NoWater), Is.EqualTo(BuildingProblem.NoWorkers));
            Assert.That(ProblemFacts.Top(BuildingProblem.None), Is.EqualTo(BuildingProblem.None));
            Assert.That(ProblemFacts.Count(all), Is.EqualTo(3));
        }

        [Test]
        public void EveryKindIsInTheFilterOnceWithItsOwnNameAndWords()
        {
            BuildingProblem seen = BuildingProblem.None;
            var names = new HashSet<string>();
            foreach (BuildingProblem p in ProblemFacts.ByUrgency)
            {
                Assert.That(seen & p, Is.EqualTo(BuildingProblem.None));
                seen |= p;
                Assert.That(names.Add(ProblemFacts.Name(p)), Is.True, ProblemFacts.Name(p));
                Assert.That(ProblemFacts.Describe(p, Fine()).English, Is.Not.Empty);
            }

            Assert.That(seen, Is.EqualTo(BuildingProblem.All));
        }

        [Test]
        public void TheCauseIsWordedAsTheInspectPanelWordsIt()
        {
            var i = new ProblemInput { Power = PowerService.NotConnected, Missing = HookupNetworks.Power };
            Assert.That(ProblemFacts.Describe(BuildingProblem.NoPower, i).English,
                Is.EqualTo(BuildingFacts.Power(PowerService.NotConnected, true).English));
            Assert.That(ProblemFacts.Describe(BuildingProblem.None, i).Tone, Is.EqualTo(FactTone.Good));
        }

        [Test]
        public void EveryKindOfRoadWorksHasItsWords()
        {
            var words = new HashSet<string>();
            foreach (RoadWorksKind kind in (RoadWorksKind[])System.Enum.GetValues(typeof(RoadWorksKind)))
            {
                Assert.That(words.Add(ProblemFacts.RoadWorks(kind)), Is.True, kind.ToString());
            }
        }

        [Test]
        public void ProgressRunsFromStartToEndAndDaysLeftRoundUp()
        {
            const long day = GameCalendar.MsPerDay;
            Assert.That(SiteProgress.Fraction(10 * day, 20 * day, 5 * day), Is.EqualTo(0f), "waiting to start");
            Assert.That(SiteProgress.Fraction(10 * day, 20 * day, 15 * day), Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(SiteProgress.Fraction(10 * day, 20 * day, 25 * day), Is.EqualTo(1f));
            Assert.That(SiteProgress.Fraction(10 * day, 10 * day, 5 * day), Is.EqualTo(1f), "no time to take");
            Assert.That(SiteProgress.DaysLeft(20 * day, 10 * day), Is.EqualTo(10));
            Assert.That(SiteProgress.DaysLeft(20 * day, 20 * day - 1), Is.EqualTo(1), "a part day is a day");
            Assert.That(SiteProgress.DaysLeft(20 * day, 21 * day), Is.EqualTo(0));
        }

        [Test]
        public void ARoadReachesThePlotsBesideItAndNoFurther()
        {
            var grid = new RoadReachGrid(30f);
            // 400 m along X, across several cells, 6 m to either side.
            grid.Add(-200f, 0f, 200f, 0f, 6f);
            Assert.That(grid.Reaches(0f, 8f), Is.True);
            Assert.That(grid.Reaches(150f, -36f), Is.True, "at the edge of the reach");
            Assert.That(grid.Reaches(150f, -37f), Is.False);
            Assert.That(grid.Reaches(230f, 0f), Is.True, "round the end");
            Assert.That(grid.Reaches(240f, 0f), Is.False);
            grid.Clear();
            Assert.That(grid.Reaches(0f, 8f), Is.False);
        }

        static MarkerSelector.Candidate At(int index, float distance, float x, float y = 0f) =>
            new MarkerSelector.Candidate { Index = index, Distance = distance, X = x, Y = y };

        [Test]
        public void TheNearestMarkersAreDrawnWithoutOverlap()
        {
            var selector = new MarkerSelector();
            var chosen = new List<int>();
            var candidates = new List<MarkerSelector.Candidate> { At(0, 50f, 0f), At(1, 10f, 10f), At(2, 20f, 500f), At(3, 30f, -500f) };
            selector.Select(candidates, 10, 30f, chosen);
            Assert.That(chosen, Is.EqualTo(new[] { 1, 2, 3 }), "0 would sit on the nearer 1");

            candidates = new List<MarkerSelector.Candidate> { At(0, 50f, 0f), At(1, 10f, 100f), At(2, 20f, 500f) };
            selector.Select(candidates, 2, 30f, chosen);
            Assert.That(chosen, Is.EqualTo(new[] { 1, 2 }), "no more than the pool's worth");
        }

        [Test]
        public void AHillBetweenTheCameraAndAnIconHidesIt()
        {
            // The camera at 200 m height, 400 m west of the icon on flat ground; a 300 m hill stands in the middle.
            System.Func<float, float, float> flat = (x, z) => 0f;
            System.Func<float, float, float> hill = (x, z) => x > 150f && x < 250f ? 300f : 0f;
            Assert.That(TerrainOcclusion.Blocked(-200f, 200f, 0f, 200f, 10f, 0f, flat), Is.False);
            Assert.That(TerrainOcclusion.Blocked(-200f, 200f, 0f, 400f, 10f, 0f, hill), Is.True);
            Assert.That(TerrainOcclusion.Blocked(-200f, 200f, 0f, 400f, 10f, 0f, null), Is.False, "no ground to look at");
            // The icon on the hill itself is not hidden by it.
            Assert.That(TerrainOcclusion.Blocked(-200f, 500f, 0f, 200f, 310f, 0f, hill), Is.False);
        }

        [Test]
        public void IconsInOneCellOfTheScreenFormOneCluster()
        {
            var candidates = new List<MarkerSelector.Candidate> { At(0, 50f, 10f), At(1, 10f, 20f), At(2, 20f, 500f), At(3, 30f, 15f) };
            var clusters = new List<MarkerClusters.Cluster>();
            var members = new List<int>();
            MarkerClusters.Group(candidates, 100f, clusters, members);
            Assert.That(clusters, Has.Count.EqualTo(2));
            Assert.That(clusters[0].Count, Is.EqualTo(3));
            Assert.That(clusters[0].Distance, Is.EqualTo(10f));
            Assert.That(members.GetRange(clusters[0].Start, 3), Is.EqualTo(new[] { 1, 3, 0 }), "nearest first");
            Assert.That(clusters[1].Count, Is.EqualTo(1));
            Assert.That(clusters[1].X, Is.EqualTo(500f));
            MarkerClusters.Group(new List<MarkerSelector.Candidate>(), 100f, clusters, members);
            Assert.That(clusters, Is.Empty);
        }
    }
}
