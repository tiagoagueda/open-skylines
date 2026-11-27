using NUnit.Framework;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>Redevelopment decisions (Core.Zoning.Redevelopment, issue #259), Unity-free.</summary>
    public class RedevelopmentTests
    {
        static RedevelopmentCase Good() => new RedevelopmentCase
        {
            FloorArea = 200f,
            NewFloorArea = 900f,
            AgeYears = 40,
            DemandPermille = 1000,
            LandValuePermille = 1000,
            QualityPermille = 1000,
        };

        [Test]
        public void DemandFallsAsSpaceStandsEmpty()
        {
            Assert.That(Redevelopment.DemandFromVacancy(0, 100), Is.EqualTo(1000));
            Assert.That(Redevelopment.DemandFromVacancy(5, 100), Is.EqualTo(500));
            Assert.That(Redevelopment.DemandFromVacancy(10, 100), Is.EqualTo(0));
            Assert.That(Redevelopment.DemandFromVacancy(50, 100), Is.EqualTo(0));
            Assert.That(Redevelopment.DemandFromVacancy(0, 0), Is.EqualTo(0), "no space at all is no evidence of demand");
        }

        [Test]
        public void AGoodCaseIsWorthwhile()
        {
            RedevelopmentCase c = Good();
            Assert.That(Redevelopment.Worthwhile(c), Is.True);
            Assert.That(Redevelopment.DailyChance(c), Is.GreaterThan(0f));
            Assert.That(Redevelopment.DailyChance(c), Is.LessThanOrEqualTo(Redevelopment.UpperChance(1000, 1000, 1000)));
        }

        [Test]
        public void TooSmallAGainIsNotWorthIt()
        {
            RedevelopmentCase c = Good();
            c.NewFloorArea = c.FloorArea * 1.2f;
            Assert.That(Redevelopment.Worthwhile(c), Is.False);
            Assert.That(Redevelopment.DailyChance(c), Is.EqualTo(0f));
            c.NewFloorArea = 0f;
            Assert.That(Redevelopment.Worthwhile(c), Is.False, "the zone allows nothing there");
        }

        [Test]
        public void YoungBuildingsWeakDemandAndBlightedLandStayPut()
        {
            RedevelopmentCase young = Good();
            young.AgeYears = Redevelopment.MinAgeYears - 1;
            Assert.That(Redevelopment.Worthwhile(young), Is.False);
            RedevelopmentCase unknown = Good();
            unknown.AgeYears = -1;
            Assert.That(Redevelopment.Worthwhile(unknown), Is.True, "an unknown age (old saves) counts as old enough");

            RedevelopmentCase slack = Good();
            slack.DemandPermille = Redevelopment.MinDemandPermille - 1;
            Assert.That(Redevelopment.Worthwhile(slack), Is.False);

            RedevelopmentCase blighted = Good();
            blighted.LandValuePermille = Redevelopment.MinLandValuePermille - 1;
            Assert.That(Redevelopment.Worthwhile(blighted), Is.False);
        }

        [Test]
        public void BetterCasesAreLikelierButRare()
        {
            RedevelopmentCase c = Good();
            float best = Redevelopment.DailyChance(c);
            RedevelopmentCase smaller = c;
            smaller.NewFloorArea = c.FloorArea * Redevelopment.MinGain;
            RedevelopmentCase cheaper = c;
            cheaper.LandValuePermille = 800;
            RedevelopmentCase slower = c;
            slower.DemandPermille = 600;
            Assert.That(Redevelopment.DailyChance(smaller), Is.LessThan(best));
            Assert.That(Redevelopment.DailyChance(cheaper), Is.LessThan(best));
            Assert.That(Redevelopment.DailyChance(slower), Is.LessThan(best));
            // Even the best case waits years on average.
            Assert.That(1f / best, Is.GreaterThan(365f * 2f));
        }
    }
}
