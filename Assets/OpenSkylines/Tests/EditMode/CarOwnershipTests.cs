using NUnit.Framework;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>How many cars households own and how many are electric: the Unity-free rules.</summary>
    public class CarOwnershipTests
    {
        static double Average(int income, int adults, int children, HomeDensity density)
        {
            long cars = 0;
            for (uint id = 1; id <= 2000; id++)
            {
                cars += CarOwnership.Target(income, adults, children, density, CarOwnership.HouseholdSeed(id));
            }

            return cars / 2000.0;
        }

        [Test]
        public void TheSameHouseholdAlwaysWantsTheSameCars()
        {
            uint seed = CarOwnership.HouseholdSeed(42);
            int first = CarOwnership.Target(1800_00, 2, 1, HomeDensity.Mixed, seed);
            for (int n = 0; n < 5; n++)
            {
                Assert.That(CarOwnership.Target(1800_00, 2, 1, HomeDensity.Mixed, seed), Is.EqualTo(first));
            }
        }

        [Test]
        public void RicherHouseholdsAndSuburbsHaveMoreCars()
        {
            Assert.That(Average(3000_00, 2, 0, HomeDensity.Mixed), Is.GreaterThan(Average(1200_00, 2, 0, HomeDensity.Mixed)));
            Assert.That(Average(2000_00, 2, 0, HomeDensity.Sparse), Is.GreaterThan(Average(2000_00, 2, 0, HomeDensity.Dense)));
            Assert.That(Average(2000_00, 2, 2, HomeDensity.Mixed), Is.GreaterThan(Average(2000_00, 2, 0, HomeDensity.Mixed)));
        }

        [Test]
        public void TheAverageFollowsTheExpectedShare()
        {
            // Two adults on 1 300 a month each, mixed area: 0.8 x 0.85 = 0.68 cars per adult.
            Assert.That(Average(2600_00, 2, 0, HomeDensity.Mixed), Is.EqualTo(1.36).Within(0.06));
        }

        [Test]
        public void NeverMoreCarsThanAdultsOrTheCap()
        {
            for (uint id = 1; id < 500; id++)
            {
                uint seed = CarOwnership.HouseholdSeed(id);
                Assert.That(CarOwnership.Target(9000_00, 1, 3, HomeDensity.Sparse, seed), Is.LessThanOrEqualTo(1));
                Assert.That(CarOwnership.Target(50000_00, 6, 0, HomeDensity.Sparse, seed), Is.LessThanOrEqualTo(CarOwnership.MaxCars));
                Assert.That(CarOwnership.Target(5000_00, 0, 2, HomeDensity.Sparse, seed), Is.EqualTo(0));
            }
        }

        [Test]
        public void DensityComesFromTheWalkToTheShops()
        {
            Assert.That(CarOwnership.DensityFrom(200), Is.EqualTo(HomeDensity.Dense));
            Assert.That(CarOwnership.DensityFrom(900), Is.EqualTo(HomeDensity.Mixed));
            Assert.That(CarOwnership.DensityFrom(3000), Is.EqualTo(HomeDensity.Sparse));
            Assert.That(CarOwnership.DensityFrom(-1), Is.EqualTo(HomeDensity.Sparse));
        }

        [Test]
        public void HouseholdsBuyOverMonthsOnlyWithSavings()
        {
            uint seed = CarOwnership.HouseholdSeed(7);
            var fleet = new CarOwnership.Fleet(0, 0);
            for (long month = 0; month < 36; month++)
            {
                fleet = CarOwnership.MonthlyStep(fleet, 2, 100_00, 2026, seed, month);
            }

            Assert.That(fleet.Cars, Is.EqualTo(0), "no deposit, no car");

            int boughtBy = -1;
            for (long month = 0; month < 120 && fleet.Cars < 2; month++)
            {
                fleet = CarOwnership.MonthlyStep(fleet, 2, 10_000_00, 2026, seed, month);
                Assert.That(fleet.Cars, Is.LessThanOrEqualTo(2));
                if (fleet.Cars > 0 && boughtBy < 0) boughtBy = (int)month;
            }

            Assert.That(fleet.Cars, Is.EqualTo(2));
            Assert.That(boughtBy, Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void HouseholdsInDebtSellAtOnce()
        {
            var fleet = new CarOwnership.Fleet(2, 1);
            fleet = CarOwnership.MonthlyStep(fleet, 1, -500_00, 2026, CarOwnership.HouseholdSeed(3), 5);
            Assert.That(fleet.Cars, Is.EqualTo(1));
            // The combustion car goes first.
            Assert.That(fleet.Electric, Is.EqualTo(1));
        }

        [Test]
        public void ElectricSharesGrowWithTheYears()
        {
            Assert.That(CarOwnership.ElectricSalesPermille(2010), Is.LessThan(CarOwnership.ElectricSalesPermille(2024)));
            Assert.That(CarOwnership.ElectricSalesPermille(2024), Is.LessThan(CarOwnership.ElectricSalesPermille(2030)));
            Assert.That(CarOwnership.ElectricSalesPermille(2035), Is.EqualTo(1000));
            Assert.That(CarOwnership.ElectricFleetPermille(2026), Is.LessThan(CarOwnership.ElectricSalesPermille(2026)));
        }

        [Test]
        public void TheFleetTurnsElectricOverDecades()
        {
            int cars = 0, electric = 0, laterElectric = 0;
            for (uint id = 1; id <= 500; id++)
            {
                uint seed = CarOwnership.HouseholdSeed(id);
                CarOwnership.Fleet fleet = CarOwnership.Arriving(1, 2026, seed);
                cars += fleet.Cars;
                electric += fleet.Electric;
                for (long month = 0; month < 20 * 12; month++)
                {
                    fleet = CarOwnership.MonthlyStep(fleet, 1, 5000_00, 2026 + (int)(month / 12), seed, month);
                }

                laterElectric += fleet.Electric;
            }

            Assert.That(cars, Is.EqualTo(500));
            Assert.That(electric / 500.0, Is.LessThan(0.15));
            Assert.That(laterElectric, Is.GreaterThan(electric * 3));
        }

        // ---------------------------------------------------------------- what cars cost (#575)

        [Test]
        public void ACarCostsItsOwningInsuranceUpkeepAndKilometres()
        {
            long combustion = CarCosts.CarMonthlyCents(false, 2026, 15);
            Assert.That(combustion, Is.EqualTo(CarCosts.OwnCombustionCents + CarCosts.InsuranceCents + CarCosts.UpkeepCombustionCents + 15 * CarCosts.KmPerCarPerMonth));
            Assert.That(combustion, Is.InRange(250_00L, 450_00L), "a few hundred euros a month");

            // Electric: dearer to own for now, cheaper to run, the same to own from the parity year.
            Assert.That(CarCosts.OwnCents(true, 2024), Is.GreaterThan(CarCosts.OwnCents(false, 2024)));
            Assert.That(CarCosts.OwnCents(true, 2028), Is.LessThan(CarCosts.OwnCents(true, 2024)));
            Assert.That(CarCosts.OwnCents(true, CarCosts.ElectricParityYear), Is.EqualTo(CarCosts.OwnCents(false, CarCosts.ElectricParityYear)));
            Assert.That(CarCosts.PerKmCents(true, 15), Is.LessThan(CarCosts.PerKmCents(false, 15)));

            Assert.That(CarCosts.MonthlyCents(new CarOwnership.Fleet(2, 1), 2026, 15), Is.EqualTo(CarCosts.CarMonthlyCents(true, 2026, 15) + combustion));
            Assert.That(CarCosts.MonthlyCents(new CarOwnership.Fleet(0, 0), 2026, 15), Is.EqualTo(0));
            Assert.That(CarCosts.MonthlyCents(new CarOwnership.Fleet(1, 0), 2026, 30), Is.GreaterThan(combustion), "dearer fuel, a dearer month");
        }

        [Test]
        public void BuyingPaysADepositAndSellingFetchesSomething()
        {
            var none = new CarOwnership.Fleet(0, 0);
            var one = new CarOwnership.Fleet(1, 0);
            Assert.That(CarCosts.MonthCents(none, one, 2026, 15), Is.EqualTo(CarOwnership.BuyCashCents));
            Assert.That(CarCosts.MonthCents(one, one, 2026, 15), Is.EqualTo(CarCosts.CarMonthlyCents(false, 2026, 15)));
            Assert.That(CarCosts.MonthCents(one, none, 2026, 15), Is.EqualTo(CarCosts.CarMonthlyCents(false, 2026, 15) - CarCosts.SaleCents));
        }

        [Test]
        public void ATripsCarCostIsTheMonthsPerKmOverTheSameDetour()
        {
            // 10 km in a straight line: 13 km of road at mode choice's per-km cost.
            Assert.That(CarCosts.TripCents(10_000f, 15), Is.EqualTo(15 * 13));
            Assert.That(CarCosts.DetourPermille / 1000f, Is.EqualTo(1.3f), "mode choice's detour");
        }

        [Test]
        public void HouseholdsBuyOnlyCarsTheyCanAffordAndSellWhatTheyCannot()
        {
            int boughtRich = 0, boughtShort = 0, soldShort = 0, soldFine = 0;
            long carCost = CarCosts.CarMonthlyCents(false, 2026, 15);
            for (uint id = 1; id <= 300; id++)
            {
                uint seed = CarOwnership.HouseholdSeed(id);
                var none = new CarOwnership.Fleet(0, 0);
                var one = new CarOwnership.Fleet(1, 0);
                for (long month = 0; month < 24; month++)
                {
                    boughtRich += CarOwnership.MonthlyStep(none, 1, 10_000_00, 2026, seed, month, carCost * 2, 15).Cars;
                    boughtShort += CarOwnership.MonthlyStep(none, 1, 10_000_00, 2026, seed, month, carCost / 2, 15).Cars;
                    soldShort += 1 - CarOwnership.MonthlyStep(one, 1, 10_000_00, 2026, seed, month, -1, 15).Cars;
                    soldFine += 1 - CarOwnership.MonthlyStep(one, 1, 10_000_00, 2026, seed, month, carCost, 15).Cars;
                }
            }

            Assert.That(boughtRich, Is.GreaterThan(300 * 24 / 10), "with the money to run it, they buy");
            Assert.That(boughtShort, Is.EqualTo(0), "without it, they do not");
            Assert.That(soldShort, Is.GreaterThan(300 * 24 / 10), "cars costing more than is left are sold");
            Assert.That(soldFine, Is.EqualTo(0), "a car the household wants and can run stays");

            // In debt: sold at once.
            Assert.That(CarOwnership.MonthlyStep(new CarOwnership.Fleet(1, 0), 1, -1, 2026, 7, 0, -1, 15).Cars, Is.EqualTo(0));
        }

        [Test]
        public void WithoutAMonthlySpareTheOldStepIsUnchanged()
        {
            for (uint id = 1; id <= 200; id++)
            {
                uint seed = CarOwnership.HouseholdSeed(id);
                var f = new CarOwnership.Fleet(1, 0);
                for (long month = 0; month < 36; month++)
                {
                    CarOwnership.Fleet a = CarOwnership.MonthlyStep(f, 2, 5000_00, 2026, seed, month);
                    CarOwnership.Fleet b = CarOwnership.MonthlyStep(f, 2, 5000_00, 2026, seed, month, long.MaxValue, 15);
                    Assert.That((a.Cars, a.Electric), Is.EqualTo((b.Cars, b.Electric)));
                }
            }
        }
    }
}
