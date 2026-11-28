using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Rooftop solar for households (issue #36): who puts panels up, what they cost, and what a home then draws from the grid.</summary>
    public class RooftopSolarTests
    {
        const double Lisbon = 38.7;

        static readonly long SummerNoon = GameCalendar.ToMilliseconds(2025, 6, 18, 12, 30);
        static readonly long WinterNight = GameCalendar.ToMilliseconds(2025, 1, 15, 21, 0);

        [Test]
        public void IncomeClassGoesByIncomePerAdult()
        {
            Assert.That(RooftopSolar.ClassOf(3_400_00, 2), Is.EqualTo(IncomeClass.High));
            Assert.That(RooftopSolar.ClassOf(3_400_00, 3), Is.EqualTo(IncomeClass.Medium));
            Assert.That(RooftopSolar.ClassOf(900_00, 1), Is.EqualTo(IncomeClass.Low));
            Assert.That(RooftopSolar.ClassOf(0, 0), Is.EqualTo(IncomeClass.Low));
        }

        [Test]
        public void HousesHaveRoomForPanelsAndTowersDoNot()
        {
            Assert.That(RooftopSolar.PanelsPerHome(100f, true, 1), Is.EqualTo(RooftopSolar.MaxPanelsPerHome), "a house");
            int lowBlock = RooftopSolar.PanelsPerHome(240f, false, 9);
            Assert.That(lowBlock, Is.GreaterThanOrEqualTo(RooftopSolar.MinPanelsPerHome).And.LessThan(RooftopSolar.MaxPanelsPerHome), "a low block");
            Assert.That(RooftopSolar.PanelsPerHome(300f, false, 60), Is.EqualTo(0), "a tower");
            Assert.That(RooftopSolar.PanelsPerHome(100f, true, 0), Is.EqualTo(0));
        }

        [Test]
        public void PanelsSpreadFromTheirYearAndGetCheaper()
        {
            Assert.That(RooftopSolar.MonthlyChancePer10000(1999, 2000), Is.EqualTo(0));
            Assert.That(RooftopSolar.MonthlyChancePer10000(2000, 2000), Is.GreaterThan(0));
            Assert.That(RooftopSolar.MonthlyChancePer10000(2025, 2000), Is.GreaterThan(RooftopSolar.MonthlyChancePer10000(2010, 2000)));
            Assert.That(RooftopSolar.InstallCostCents(2025, 8), Is.LessThan(RooftopSolar.InstallCostCents(2005, 8)));
            Assert.That(RooftopSolar.InstallCostCents(2025, 8), Is.GreaterThan(RooftopSolar.HeatingKitCents(2025)));
        }

        [Test]
        public void HighIncomeHouseholdsPayThemselves()
        {
            var rules = RooftopSolarRules.Default();
            long cost = RooftopSolar.InstallCostCents(2025, 8);
            Assert.That(RooftopSolar.Decide(2025, IncomeClass.High, cost, 8, rules, default, 0, out RooftopQuote q), Is.True);
            Assert.That(q.HouseholdCents, Is.EqualTo(cost));
            Assert.That(q.CityCents + q.StateCents, Is.EqualTo(0));
            Assert.That(RooftopSolar.Decide(2025, IncomeClass.High, cost - 1, 8, rules, default, 0, out _), Is.False, "not enough saved");
            Assert.That(RooftopSolar.Decide(1995, IncomeClass.High, cost * 10, 8, rules, default, 0, out _), Is.False, "before panels came");
            Assert.That(RooftopSolar.Decide(2025, IncomeClass.High, cost, 8, rules, default, 9_999, out _), Is.False, "an unlucky month");
        }

        [Test]
        public void OthersNeedASubsidy()
        {
            var rules = RooftopSolarRules.Default();
            long cost = RooftopSolar.InstallCostCents(2025, 8);
            Assert.That(RooftopSolar.Decide(2025, IncomeClass.Medium, cost, 8, rules, default, 0, out _), Is.False, "no subsidy");

            var city = new RooftopSolarSubsidy { ShareBp = 5_000, YearlyCapCents = 1_000_000_00 };
            Assert.That(RooftopSolar.Decide(2025, IncomeClass.Medium, cost, 8, rules, city, 0, out RooftopQuote q), Is.True);
            Assert.That(q.CityCents, Is.EqualTo(cost / 2));
            Assert.That(q.HouseholdCents, Is.EqualTo(cost - cost / 2));
            Assert.That(RooftopSolar.Decide(2025, IncomeClass.Low, q.HouseholdCents - 1, 8, rules, city, 0, out _), Is.False, "cannot pay its part");

            // The cap: what is left of it this year is all the city gives.
            city.Spend(2025, 1_000_000_00 - 100_00);
            // (So small a grant tempts hardly anyone.)
            RooftopSolar.Decide(2025, IncomeClass.Medium, cost, 8, rules, city, 0, out q);
            Assert.That(q.CityCents, Is.EqualTo(100_00));
            Assert.That(city.Remaining(2026), Is.EqualTo(1_000_000_00), "a new year, a new cap");

            // The state's subsidy, in its years only.
            var state = new RooftopSolarRules { StateSubsidyBp = 5_000, StateSubsidyFromYear = 2020, StateSubsidyUntilYear = 2023 };
            Assert.That(RooftopSolar.Decide(2021, IncomeClass.Low, cost, 8, state, default, 0, out q), Is.True);
            Assert.That(q.StateCents, Is.GreaterThan(0));
            Assert.That(q.CityCents, Is.EqualTo(0));
            Assert.That(RooftopSolar.Decide(2025, IncomeClass.Low, cost, 8, state, default, 0, out _), Is.False, "the state's scheme has ended");
        }

        [Test]
        public void SubsidySpendingCountsByYear()
        {
            var s = new RooftopSolarSubsidy { ShareBp = 3_000, YearlyCapCents = 500_00 };
            Assert.That(s.Remaining(2030), Is.EqualTo(500_00));
            s.Spend(2030, 200_00);
            s.Spend(2030, 100_00);
            Assert.That(s.Remaining(2030), Is.EqualTo(200_00));
            Assert.That(s.HomesThisYear, Is.EqualTo(2));
            s.Spend(2031, 50_00);
            Assert.That(s.SpentThisYearCents, Is.EqualTo(50_00));
            Assert.That(s.HomesThisYear, Is.EqualTo(1));
            Assert.That(new RooftopSolarSubsidy { ShareBp = 1 }.Remaining(2030), Is.EqualTo(long.MaxValue), "no cap");
        }

        [Test]
        public void PanelsMakePowerInDaylightOnly()
        {
            Assert.That(RooftopSolar.OutputPermille(180, -5, 0.0, Lisbon, false), Is.EqualTo(0));
            int flat = RooftopSolar.OutputPermille(180, 70, 0.0, Lisbon, false);
            int pitched = RooftopSolar.OutputPermille(180, 70, 0.0, Lisbon, true);
            Assert.That(flat, Is.GreaterThan(500));
            Assert.That(pitched, Is.GreaterThan(500));
            Assert.That(RooftopSolar.OutputPermille(180, 70, 1.0, Lisbon, false), Is.LessThan(flat), "cloud");
        }

        [Test]
        public void WithoutPanelsABuildingDrawsAsBefore()
        {
            var cold = new WeatherSample(50, 300);
            long before = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 6, WinterNight, cold);
            Assert.That(RooftopSolar.GridWatts(ConsumerCategory.Residential, 6, 0, 0, 0, WinterNight, cold, true, out long export), Is.EqualTo(before));
            Assert.That(export, Is.EqualTo(0));
            long gasHeated = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 6, WinterNight, DemandModel.WithoutElectricHeating(cold));
            Assert.That(RooftopSolar.GridWatts(ConsumerCategory.Residential, 6, 0, 0, 0, WinterNight, cold, false, out _), Is.EqualTo(gasHeated));
            Assert.That(RooftopSolar.GridWatts(ConsumerCategory.Commercial, 6, 6, 8, 1000, WinterNight, cold, true, out _),
                Is.EqualTo(DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Commercial, 6, WinterNight, cold)), "no rooftop solar on jobs");
        }

        [Test]
        public void HomesWithPanelsDrawLessByDayAndTheirHeatPumpAtNight()
        {
            var warm = new WeatherSample(260, 0);
            long without = RooftopSolar.GridWatts(ConsumerCategory.Residential, 1, 0, 0, 0, SummerNoon, warm, false, out _);
            long with = RooftopSolar.GridWatts(ConsumerCategory.Residential, 1, 1, 8, 800, SummerNoon, warm, false, out long export);
            Assert.That(with, Is.EqualTo(0), "a sunny noon covers the house");
            Assert.That(export, Is.GreaterThan(1000), "and the rest goes back into the grid");
            Assert.That(without, Is.GreaterThan(0));

            // A cold night: no sun, the heat pump runs instead of the gas boiler.
            var cold = new WeatherSample(30, 800);
            long gasHome = RooftopSolar.GridWatts(ConsumerCategory.Residential, 1, 0, 0, 0, WinterNight, cold, false, out _);
            long solarHome = RooftopSolar.GridWatts(ConsumerCategory.Residential, 1, 1, 8, 0, WinterNight, cold, false, out _);
            Assert.That(solarHome, Is.GreaterThan(gasHome));
            Assert.That(solarHome - gasHome, Is.EqualTo(RooftopSolar.HeatPumpWatts(1, cold)));
            Assert.That(RooftopSolar.HeatPumpWatts(1, cold), Is.GreaterThan(RooftopSolar.HeatPumpWatts(1, warm)));
            Assert.That(RooftopSolar.HeatPumpWatts(1, cold), Is.LessThan(DemandModel.HeatWatts(ConsumerCategory.Residential, 1, cold)), "a heat pump needs less than the heat it gives");
        }

        [Test]
        public void TheRollIsFixed()
        {
            Assert.That(RooftopSolar.Roll(7, 300, 0), Is.EqualTo(RooftopSolar.Roll(7, 300, 0)));
            Assert.That(RooftopSolar.Roll(7, 300, 0), Is.Not.EqualTo(RooftopSolar.Roll(7, 301, 0)));
            Assert.That(RooftopSolar.Roll(7, 300, 0), Is.Not.EqualTo(RooftopSolar.Roll(7, 300, 1)));
        }
    }
}
