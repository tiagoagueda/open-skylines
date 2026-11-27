using NUnit.Framework;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>What the household and person inspect panels say (issue #89).</summary>
    public class HouseholdInspectTests
    {
        [Test]
        public void SatisfactionFollowsWhenHouseholdsStartThinkingOfLeaving()
        {
            Assert.That(HouseholdFacts.Satisfaction(80).Tone, Is.EqualTo(FactTone.Good));
            Assert.That(HouseholdFacts.Satisfaction(50).Tone, Is.EqualTo(FactTone.Normal));
            // Below 50 the monthly chance of leaving rises.
            Assert.That(HouseholdFacts.Satisfaction(49).Tone, Is.EqualTo(FactTone.Warning));
            Assert.That(HouseholdFacts.Satisfaction(10).Tone, Is.EqualTo(FactTone.Bad));
        }

        [Test]
        public void RentIsJudgedAgainstIncomeAsHouseholdsFeelIt()
        {
            Assert.That(HouseholdFacts.RentTone(500_00, 2000_00), Is.EqualTo(FactTone.Good));
            Assert.That(HouseholdFacts.RentTone(800_00, 2000_00), Is.EqualTo(FactTone.Normal));
            Assert.That(HouseholdFacts.RentTone(1200_00, 2000_00), Is.EqualTo(FactTone.Bad));
            Assert.That(HouseholdFacts.RentTone(500_00, 0), Is.EqualTo(FactTone.Bad), "Rent with no income");
            Assert.That(HouseholdFacts.RentTone(0, 0), Is.EqualTo(FactTone.Normal), "No rent at all");
        }

        [Test]
        public void SharesAreInTenthsOfAPercent()
        {
            Assert.That(HouseholdFacts.SharePermille(1, 4), Is.EqualTo(250));
            Assert.That(HouseholdFacts.SharePermille(5, 0), Is.EqualTo(0));
        }

        [Test]
        public void SavingsWorryBelowAMonthOfCostsAndDebtIsBad()
        {
            Assert.That(HouseholdFacts.SavingsTone(-1, 1000), Is.EqualTo(FactTone.Bad));
            Assert.That(HouseholdFacts.SavingsTone(500, 1000), Is.EqualTo(FactTone.Warning));
            Assert.That(HouseholdFacts.SavingsTone(5000, 1000), Is.EqualTo(FactTone.Normal));
        }

        [Test]
        public void EveryEnumValueHasAName()
        {
            // Activity (6), HouseholdRole (4), HouseholdKind (5), Education (4), SkillLevel (4), TripPurpose (5).
            for (int i = 0; i < 6; i++) Assert.That(HouseholdFacts.Activity(i), Is.Not.Empty);
            Assert.That(HouseholdFacts.Activity(4), Is.EqualTo("Looking for work"));
            Assert.That(HouseholdFacts.Role(1), Is.EqualTo("Partner"));
            Assert.That(HouseholdFacts.Kind(2), Is.EqualTo("Couple with children"));
            Assert.That(HouseholdFacts.Education(3), Is.EqualTo("University"));
            Assert.That(HouseholdFacts.Skill(0), Is.EqualTo("Basic"));
            Assert.That(HouseholdFacts.Purpose(4), Is.EqualTo("Back home"));
        }
    }
}
