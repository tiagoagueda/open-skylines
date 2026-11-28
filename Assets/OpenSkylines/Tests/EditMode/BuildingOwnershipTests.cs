using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>Building owners (Core.Zoning.BuildingOwnership, issue #274), Unity-free.</summary>
    public class BuildingOwnershipTests
    {
        static OwnershipFacts House => new OwnershipFacts { Homes = 1, HousingArea = 120f };
        static OwnershipFacts Flats => new OwnershipFacts { Homes = 24, HousingArea = 2000f, BusinessArea = 200f };
        static OwnershipFacts Works => new OwnershipFacts { BusinessArea = 3000f, Industrial = true };
        static OwnershipFacts Offices => new OwnershipFacts { BusinessArea = 3000f };

        [Test]
        public void TheChoiceIsTheSameEveryTime()
        {
            var rules = OwnershipRules.Default();
            for (ulong id = 1; id < 200; id++)
            {
                OwnerKind a = BuildingOwnership.Choose(rules, Flats, 1234u, id, out int ownerA);
                OwnerKind b = BuildingOwnership.Choose(rules, Flats, 1234u, id, out int ownerB);
                Assert.That(b, Is.EqualTo(a));
                Assert.That(ownerB, Is.EqualTo(ownerA));
            }
        }

        [Test]
        public void SharesFollowTheRules()
        {
            var rules = OwnershipRules.Default();
            int houses = 0, flats = 0, works = 0;
            const int n = 4000;
            for (ulong id = 1; id <= n; id++)
            {
                if (BuildingOwnership.Choose(rules, House, 77u, id, out _) == OwnerKind.OwnerOccupiers) houses++;
                if (BuildingOwnership.Choose(rules, Flats, 77u, id, out _) == OwnerKind.OwnerOccupiers) flats++;
                if (BuildingOwnership.Choose(rules, Works, 77u, id, out _) == OwnerKind.Firm) works++;
            }

            Assert.That(houses * 1000 / n, Is.InRange(rules.OwnerOccupiedHousesPermille - 40, rules.OwnerOccupiedHousesPermille + 40), "houses");
            Assert.That(flats * 1000 / n, Is.InRange(rules.OwnerOccupiedFlatsPermille - 40, rules.OwnerOccupiedFlatsPermille + 40), "flats");
            Assert.That(works * 1000 / n, Is.InRange(rules.FirmOwnedWorksPermille - 40, rules.FirmOwnedWorksPermille + 40), "works");
        }

        [Test]
        public void OfficesAreLetAndLandlordsAreNumbered()
        {
            var rules = OwnershipRules.Default();
            for (ulong id = 1; id < 300; id++)
            {
                Assert.That(BuildingOwnership.Choose(rules, Offices, 5u, id, out int landlord), Is.EqualTo(OwnerKind.Landlord));
                Assert.That(landlord, Is.InRange(1, rules.Landlords));
            }
        }

        [Test]
        public void SocialHousingIsPublic()
        {
            OwnershipFacts social = Flats;
            social.Social = true;
            Assert.That(BuildingOwnership.Choose(null, social, 1u, 9, out int id), Is.EqualTo(OwnerKind.Municipality));
            Assert.That(id, Is.EqualTo(0));
            social.StateSocial = true;
            Assert.That(BuildingOwnership.Choose(null, social, 1u, 9, out _), Is.EqualTo(OwnerKind.State));
        }

        [Test]
        public void TakenIntoAndGivenBackFromTheStock()
        {
            var rules = OwnershipRules.Default();
            OwnershipFacts social = Flats;
            social.Social = true;
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.OwnerOccupiers, 0, social, -1, 3u, 11, out int id), Is.EqualTo(OwnerKind.Municipality));
            Assert.That(id, Is.EqualTo(0));
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Municipality, 0, Flats, -1, 3u, 11, out id), Is.EqualTo(OwnerKind.Landlord), "sold to a landlord");
            Assert.That(id, Is.InRange(1, rules.Landlords));
        }

        [Test]
        public void NothingChangesWhenNothingHappened()
        {
            var rules = OwnershipRules.Default();
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Landlord, 7, Flats, -1, 3u, 11, out int id), Is.EqualTo(OwnerKind.Landlord));
            Assert.That(id, Is.EqualTo(7));
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.OwnerOccupiers, 0, House, -1, 3u, 11, out id), Is.EqualTo(OwnerKind.OwnerOccupiers));
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Firm, 42, Works, 42, 3u, 11, out id), Is.EqualTo(OwnerKind.Firm));
            Assert.That(id, Is.EqualTo(42));
        }

        [Test]
        public void TheFirstFirmOwnsItsWorksAndSellsWhenItLeaves()
        {
            var rules = OwnershipRules.Default();
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Firm, -1, Works, -1, 3u, 11, out int id), Is.EqualTo(OwnerKind.Firm));
            Assert.That(id, Is.EqualTo(-1), "no firm yet");
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Firm, -1, Works, 42, 3u, 11, out id), Is.EqualTo(OwnerKind.Firm));
            Assert.That(id, Is.EqualTo(42), "the first firm in it");
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.Firm, 42, Works, -1, 3u, 11, out id), Is.EqualTo(OwnerKind.Landlord), "the firm left");
            Assert.That(id, Is.InRange(1, rules.Landlords));
        }

        [Test]
        public void NoOwnerYetGetsTheFirstChoice()
        {
            var rules = OwnershipRules.Default();
            OwnerKind first = BuildingOwnership.Choose(rules, Flats, 8u, 5, out int expected);
            Assert.That(BuildingOwnership.Follow(rules, OwnerKind.None, 0, Flats, -1, 8u, 5, out int id), Is.EqualTo(first));
            Assert.That(id, Is.EqualTo(expected));
        }

        [Test]
        public void UpkeepAndOwnerCosts()
        {
            var rules = OwnershipRules.Default();
            Assert.That(BuildingOwnership.UpkeepCents(rules, 10, 100f), Is.EqualTo(10 * rules.UpkeepPerHomeMonthCents + 100 * rules.UpkeepPerM2MonthCents));
            Assert.That(BuildingOwnership.UpkeepCents(rules, -1, -5f), Is.EqualTo(0));
            int cost = BuildingOwnership.OwnerOccupierCostCents(rules, 700_00);
            Assert.That(cost, Is.EqualTo(rules.UpkeepPerHomeMonthCents + 700_00 * rules.OwnerCostPermille / 1000));
            Assert.That(cost, Is.LessThan(700_00), "owning costs less a month than renting");
            Assert.That(BuildingOwnership.RenovationCostCents(rules, 100f), Is.EqualTo(100 * rules.RenovationPerM2Cents));
        }

        [Test]
        public void WhoRenovates()
        {
            Assert.That(BuildingOwnership.RenovationPermille(OwnerKind.Landlord, 1000, 500, true), Is.EqualTo(1000));
            Assert.That(BuildingOwnership.RenovationPermille(OwnerKind.Landlord, 100, 500, true), Is.EqualTo(500), "a landlord who must borrow");
            Assert.That(BuildingOwnership.RenovationPermille(OwnerKind.OwnerOccupiers, 0, 500, true), Is.EqualTo(800));
            Assert.That(BuildingOwnership.RenovationPermille(OwnerKind.Municipality, 0, 500, false), Is.EqualTo(0), "a municipality without the money");
            Assert.That(BuildingOwnership.RenovationPermille(OwnerKind.Municipality, 0, 500, true), Is.EqualTo(1000));
            Assert.That(BuildingOwnership.RenovationPermille(OwnerKind.None, 0, 500, false), Is.EqualTo(1000));
        }

        [Test]
        public void OnlyPrivateOwnersKeepAnAccount()
        {
            Assert.That(BuildingOwnership.KeepsAccount(OwnerKind.Landlord), Is.True);
            Assert.That(BuildingOwnership.KeepsAccount(OwnerKind.OwnerOccupiers), Is.True);
            Assert.That(BuildingOwnership.KeepsAccount(OwnerKind.Municipality), Is.False);
            Assert.That(BuildingOwnership.KeepsAccount(OwnerKind.State), Is.False);
        }

        [Test]
        public void EveryOwnerHasWords()
        {
            for (int k = 0; k <= (int)OwnerKind.State; k++)
            {
                Assert.That(BuildingOwnership.Describe((OwnerKind)k), Is.Not.Empty);
            }
        }

        // ---------- Home sales (issue #275) ----------

        [Test]
        public void AMortgageIsAnAnnuityThatPaysItselfOff()
        {
            // 100 000 € over 30 years at 3.5 %: about 449.04 € a month.
            int payment = HomeSales.MonthlyPayment(10_000_000, 350, 360);
            Assert.That(payment, Is.InRange(44_900, 44_910));
            Assert.That(HomeSales.MonthlyPayment(0, 350, 360), Is.EqualTo(0));
            Assert.That(HomeSales.MonthlyPayment(12_000, 0, 12), Is.EqualTo(1_000), "no interest: the principal in equal parts");

            long owed = 10_000_000;
            int instalment = payment;
            long paid = 0;
            int months = 0;
            while (owed > 0 && months < 400)
            {
                paid += HomeSales.Instalment(ref owed, ref instalment, 350);
                months++;
            }

            Assert.That(months, Is.InRange(359, 360), "paid off on time");
            Assert.That(owed, Is.EqualTo(0));
            Assert.That(instalment, Is.EqualTo(0));
            Assert.That(paid, Is.GreaterThan(10_000_000 * 3 / 2).And.LessThan(10_000_000 * 17 / 10), "the interest adds about 62 %");
            Assert.That(HomeSales.Instalment(ref owed, ref instalment, 350), Is.EqualTo(0), "nothing once it is paid");
        }

        [Test]
        public void HouseholdsBuyOnlyWhatTheirSavingsAndIncomeCarry()
        {
            var rules = HomeSaleRules.Default();
            const long price = 15_000_000; // 150 000 €
            // Too little for the 10 % deposit and the tax.
            Assert.That(HomeSales.Plan(rules, price, 1_200_000, 300_000, 300_000).Buys, Is.False);
            // Enough savings, but an income the instalment would swamp.
            Assert.That(HomeSales.Plan(rules, price, 2_500_000, 100_000, 300_000).Buys, Is.False);

            PurchasePlan plan = HomeSales.Plan(rules, price, 2_500_000, 300_000, 300_000);
            Assert.That(plan.Buys);
            // It keeps a month's income back and pays the tax; the rest is the deposit.
            Assert.That(plan.DepositCents, Is.EqualTo(2_500_000 - 300_000 - 300_000));
            Assert.That(plan.MortgageCents, Is.EqualTo(price - plan.DepositCents));
            Assert.That(plan.PaymentCents, Is.EqualTo(HomeSales.MonthlyPayment(plan.MortgageCents, rules.MortgageRateBp, rules.MortgageMonths)));
            Assert.That((long)plan.PaymentCents * 1000, Is.LessThanOrEqualTo(300_000L * rules.MaxDebtServicePermille));

            PurchasePlan cash = HomeSales.Plan(rules, price, 30_000_000, 300_000, 300_000);
            Assert.That(cash.Buys && cash.DepositCents == price && cash.MortgageCents == 0 && cash.PaymentCents == 0, "a rich buyer pays it all");
            Assert.That(HomeSales.Equity(20_000_000, 12_000_000), Is.EqualTo(8_000_000), "a seller keeps the price less its mortgage");
        }

        [Test]
        public void TheTransferTaxGoesToTheBudgetByItsMunicipalShare()
        {
            var rules = new FixedFiscalRules();
            rules.TaxList.Add(new TaxRate { Id = "property_transfer", Name = "Property transfer tax", Base = TaxBase.PropertyTransfer, RateBp = 200, MaxRateBp = 800, MunicipalShareBp = 5_000 });
            var budget = new MunicipalBudget(rules, 0);
            long before = budget.BalanceCents;
            Assert.That(PropertyTransferTax.Due(budget, 20_000_000, true), Is.EqualTo(400_000), "2 % of 200 000 €");
            Assert.That(budget.BalanceCents, Is.EqualTo(before), "asking costs nothing");
            Assert.That(PropertyTransferTax.Pay(budget, 20_000_000, true), Is.EqualTo(400_000), "the buyer pays it all");
            Assert.That(budget.BalanceCents - before, Is.EqualTo(200_000), "half of it is the municipality's");
            Assert.That(budget.Current.Income["tax:property_transfer"], Is.EqualTo(200_000));
            Assert.That(PropertyTransferTax.Due(null, 20_000_000, true), Is.EqualTo(0), "no economy, no tax");
            Assert.That(PropertyTransferTax.Due(new MunicipalBudget(new FixedFiscalRules(), 0), 20_000_000, true), Is.EqualTo(0), "rules without a transfer tax");
        }
    }
}
