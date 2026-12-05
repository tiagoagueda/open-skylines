using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Utilities;
using OpenSquare.UI;

namespace OpenSquare.Tests
{
    /// <summary>The top problems list (issue #665): what is counted and how it is ranked.</summary>
    public class CityProblemsTests
    {
        [Test]
        public void TheFiveWorstByPeopleAffected()
        {
            var tally = new CityProblemTally();
            tally.Add(CityProblemKind.Electricity, 10);
            tally.Add(CityProblemKind.Water, 60);
            tally.Add(CityProblemKind.Sewage, 30);
            tally.Add(CityProblemKind.Crime, 50);
            tally.Add(CityProblemKind.Homeless, 40);
            tally.Add(CityProblemKind.Gridlock, 20);
            tally.Add(CityProblemKind.Electricity, 100);

            var worst = tally.Worst();
            Assert.That(worst.Select(p => p.Kind), Is.EqualTo(new[]
            {
                CityProblemKind.Electricity, CityProblemKind.Water, CityProblemKind.Crime, CityProblemKind.Homeless, CityProblemKind.Sewage,
            }));
            Assert.That(worst[0].People, Is.EqualTo(110));
            Assert.That(worst[0].Places, Is.EqualTo(2));
            Assert.That(new CityProblemTally().Worst(), Is.Empty);
        }

        [Test]
        public void EqualPeopleAreRankedByPlacesThenKind()
        {
            var tally = new CityProblemTally();
            tally.Add(CityProblemKind.Crime, 0);
            tally.Add(CityProblemKind.Abandoned, 0);
            tally.Add(CityProblemKind.Abandoned, 0);
            tally.Add(CityProblemKind.Water, 0);
            Assert.That(tally.Worst().Select(p => p.Kind), Is.EqualTo(new[] { CityProblemKind.Abandoned, CityProblemKind.Water, CityProblemKind.Crime }));
        }

        [Test]
        public void GoToShowsThePlaceWithTheMostPeople()
        {
            var tally = new CityProblemTally();
            tally.Add(CityProblemKind.Homeless, 90); // nowhere to go to
            tally.AddAt(CityProblemKind.Homeless, 3, 1, 2, 3);
            tally.AddAt(CityProblemKind.Homeless, 8, 4, 5, 6);
            tally.AddAt(CityProblemKind.Homeless, 8, 7, 8, 9);
            CityProblem p = tally.Worst().Single();
            Assert.That(p.HasPlace, Is.True);
            Assert.That(new[] { p.X, p.Y, p.Z }, Is.EqualTo(new[] { 4f, 5f, 6f }), "the first of the largest");
        }

        [Test]
        public void TheCardsFactsDecideAndTheCommonestReasonPicksTheLens()
        {
            var tally = new CityProblemTally();
            Assert.That(tally.AddFact(CityProblemKind.Electricity, BuildingFacts.Power(PowerService.On, false), 50, 0, 0, 0), Is.False, "powered");
            Fact never = BuildingFacts.Power(PowerService.NotConnected, true);
            Fact shed = BuildingFacts.Power(PowerService.Shed, false);
            Assert.That(tally.AddFact(CityProblemKind.Electricity, never, 30, 0, 0, 0, neverConnected: true), Is.True);
            Assert.That(tally.AddFact(CityProblemKind.Electricity, shed, 20, 0, 0, 0), Is.True);
            tally.AddBuilding(new ProblemInput { UtilitiesKnown = true, Water = WaterService.Ok, Sewage = DrainService.Ok }, 900, 0, 0, 0); // a city without a grid

            CityProblem p = tally.Worst().Single();
            Assert.That(p.People, Is.EqualTo(50));
            Assert.That(p.Reason, Is.EqualTo(never.English));
            Assert.That(p.LensId, Is.EqualTo("unconnected"));

            tally.AddFact(CityProblemKind.Electricity, shed, 20, 0, 0, 0);
            p = tally.Worst().Single();
            Assert.That(p.Reason, Is.EqualTo(shed.English));
            Assert.That(p.LensId, Is.EqualTo("power"));
        }

        [Test]
        public void ABuildingNoStreetReachesIsCountedWithItsPeople()
        {
            // #828: the same rule as the icon over it.
            var tally = new CityProblemTally();
            tally.AddBuilding(new ProblemInput { RoadChecked = true, ReachesRoad = false }, 12, 5f, 0f, 7f);
            tally.AddBuilding(new ProblemInput { RoadChecked = true, ReachesRoad = true }, 40, 0f, 0f, 0f);
            tally.AddBuilding(new ProblemInput { RoadChecked = false }, 40, 0f, 0f, 0f);
            CityProblem p = tally.Worst().Single();
            Assert.That(p.Kind, Is.EqualTo(CityProblemKind.RoadAccess));
            Assert.That(p.People, Is.EqualTo(12));
            Assert.That(p.X, Is.EqualTo(5f));
            Assert.That(p.LensId, Is.EqualTo("zoning"));
        }

        [Test]
        public void EveryKindHasANameAndALens()
        {
            foreach (CityProblemKind kind in System.Enum.GetValues(typeof(CityProblemKind)))
            {
                Assert.That(CityProblemTally.Title(kind), Is.Not.Empty);
                Assert.That(CityProblemTally.LensFor(kind), Is.Not.Empty);
            }
        }

        [Test]
        public void UnemploymentCountsFromTheAdvisorsThreshold()
        {
            Assert.That(CityProblemTally.UnemploymentIsHigh(900, 100), Is.True);
            Assert.That(CityProblemTally.UnemploymentIsHigh(901, 99), Is.False);
            Assert.That(CityProblemTally.UnemploymentIsHigh(10, 50), Is.False, "too few to be a trend");
        }

        [Test]
        public void NoiseAndPollutionCountOnlyWherePeopleAreAndTheLevelIsHigh()
        {
            var tally = new CityProblemTally();
            Assert.That(tally.AddNoise(64.9f, 10, 0, 0, 0), Is.False);
            Assert.That(tally.AddNoise(70f, 0, 0, 0, 0), Is.False, "nobody there");
            Assert.That(tally.AddNoise(65f, 10, 1, 2, 3), Is.True);
            Assert.That(tally.AddPollution(24f, 10, 0, 0, 0), Is.False);
            Assert.That(tally.AddPollution(40f, 7, 4, 5, 6), Is.True);
            var worst = tally.Worst();
            Assert.That(worst.Select(p => p.Kind), Is.EqualTo(new[] { CityProblemKind.Noise, CityProblemKind.Pollution }));
            Assert.That(worst[0].LensId, Is.EqualTo("noise"));
            Assert.That(worst[1].LensId, Is.EqualTo("pollution"));
            Assert.That(worst[1].HasPlace, Is.True);
        }

        [Test]
        public void MissingServicesAreNamedByTheService()
        {
            var tally = new CityProblemTally();
            tally.AddUnserved("Fire", 30, 1, 0, 1);
            tally.AddUnserved("Police", 10, 1, 0, 1);
            tally.AddUnserved("Fire", 20, 5, 0, 5);
            tally.AddUnserved("Fire", 0, 9, 0, 9);
            CityProblem p = tally.Worst().Single();
            Assert.That(p.Kind, Is.EqualTo(CityProblemKind.MissingService));
            Assert.That(p.People, Is.EqualTo(60));
            Assert.That(p.Reason, Is.EqualTo("Fire"), "the commonest by people");
            Assert.That(p.LensId, Is.EqualTo("services"));
        }

        [Test]
        public void ABuildingWithoutRoadAccessIsCounted()
        {
            var tally = new CityProblemTally();
            var input = new ProblemInput { RoadChecked = true, ReachesRoad = false };
            tally.AddBuilding(input, 12, 1, 2, 3);
            CityProblem p = tally.Worst().Single();
            Assert.That(p.Kind, Is.EqualTo(CityProblemKind.RoadAccess));
            Assert.That(p.People, Is.EqualTo(12));
        }
    }
}
