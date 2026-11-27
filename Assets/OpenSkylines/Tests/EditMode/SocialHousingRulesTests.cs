using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;

namespace OpenSkylines.Tests
{
    /// <summary>The rules of social housing (issue #267, <see cref="SocialHousingRules"/>): who may be let a home, the rent, the costs.</summary>
    public class SocialHousingRulesTests
    {
        [TearDown]
        public void TearDown()
        {
            SocialHousingRules.Current = null;
            SocialHousingRules.GodMode = false;
        }

        [Test]
        public void TheIncomeCeilingGrowsWithTheHousehold()
        {
            var rules = SocialHousingRules.Default();
            Assert.That(rules.IncomeCeilingCents(1, 1000_00), Is.EqualTo(1500_00), "one person: one and a half minimum wages");
            Assert.That(rules.IncomeCeilingCents(3, 1000_00), Is.EqualTo(2500_00), "half a minimum wage more for each further member");
            Assert.That(rules.IncomeCeilingCents(0, 1000_00), Is.Zero);
            Assert.That(rules.IncomeCeilingCents(1, 0), Is.EqualTo(SocialHousingRules.FallbackMinimumWageCents * 3 / 2), "no economy: the fallback minimum wage");
        }

        [Test]
        public void OnlyHouseholdsUnderTheCeilingAreEligible()
        {
            var rules = SocialHousingRules.Default();
            Assert.That(rules.Eligible(1500_00, 1, 1000_00), Is.True);
            Assert.That(rules.Eligible(1500_01, 1, 1000_00), Is.False);
            Assert.That(rules.Eligible(2000_00, 2, 1000_00), Is.True);
            Assert.That(rules.Eligible(0, 4, 1000_00), Is.True, "no income at all is eligible");
            Assert.That(rules.Eligible(0, 0, 1000_00), Is.False, "newcomers from outside say no members and are never let one");
        }

        [Test]
        public void RentIsAShareOfIncomeNeverAboveTheMarket()
        {
            var rules = SocialHousingRules.Default();
            Assert.That(rules.Rent(1000_00, 700_00), Is.EqualTo(200_00), "a fifth of the income");
            Assert.That(rules.Rent(0, 700_00), Is.EqualTo(rules.MinimumRentCents), "the least rent");
            Assert.That(rules.Rent(-50, 700_00), Is.EqualTo(rules.MinimumRentCents));
            Assert.That(rules.Rent(10_000_00, 700_00), Is.EqualTo(700_00), "a tenant who earns more pays the market rent at most");
            Assert.That(rules.Rent(0, 5_00), Is.EqualTo(5_00), "never above the market rent, even the least rent");
        }

        [Test]
        public void TheStatePaysItsShareOfSharedHousing()
        {
            var rules = SocialHousingRules.Default();
            Assert.That(rules.PriceCents(1000f), Is.EqualTo(1000 * rules.PricePerM2Cents));
            Assert.That(rules.MunicipalShare(1_000_000_00), Is.EqualTo(1_000_000_00), "municipal: the city pays everything");
            Assert.That(rules.MonthlyUpkeepCents(10), Is.EqualTo(10 * rules.UpkeepPerHomeMonthCents));

            rules.Owner = SocialHousingOwner.Shared;
            rules.MunicipalCostShareBp = 5_000;
            Assert.That(rules.MunicipalShare(1_000_000_00), Is.EqualTo(500_000_00), "shared (Portugal's IHRU): half");
            Assert.That(rules.MonthlyUpkeepCents(10), Is.EqualTo(5 * rules.UpkeepPerHomeMonthCents));
            Assert.That(rules.MonthlyUpkeepCents(-3), Is.Zero);
        }

        [Test]
        public void ThePlayerRunsMunicipalAndSharedHousingAndStateHousingInGodMode()
        {
            var rules = SocialHousingRules.Default();
            Assert.That(rules.PlayerRuns, Is.True);
            rules.Owner = SocialHousingOwner.Shared;
            Assert.That(rules.PlayerRuns, Is.True);
            rules.Owner = SocialHousingOwner.Private;
            Assert.That(rules.PlayerRuns, Is.False);
            rules.Owner = SocialHousingOwner.State;
            Assert.That(rules.PlayerRuns, Is.False);
            SocialHousingRules.GodMode = true;
            Assert.That(rules.PlayerRuns, Is.True);
            rules.Owner = SocialHousingOwner.Intermunicipal;
            Assert.That(rules.PlayerRuns, Is.False, "an association of municipalities is negotiated with, even in god mode");
        }

        [Test]
        public void SocialHousingCountsTowardsItsGrants()
        {
            Assert.That(ProjectTags.ForSocialHousing(), Has.Member("social_housing"));
            Assert.That(ProjectTags.SocialHousing, Is.EqualTo("social_housing"));
        }
    }
}
