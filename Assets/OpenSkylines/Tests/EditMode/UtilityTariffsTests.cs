using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Customers pay for the utilities they use; whoever runs the network that reaches them is paid.</summary>
    public class UtilityTariffsTests
    {
        static readonly RoadCostRules Tariffs = new RoadCostRules();
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        [Test]
        public void ABillIsAMonthOfWhatWasUsedAtTheTariffs()
        {
            // About a home's average: 300 W, 5 mL/s of water (13 m³ a month), 200 W of gas.
            var meter = new UtilityMeter { PowerW = 300, PowerStandingBp = 10_000, WaterMlps = 5, SewerMlps = 5, GasW = 200, HeatW = 0 };
            UtilityBill bill = UtilityTariffs.Bill(meter, Tariffs, UtilityRules.Default(), _ => UtilityOperator.Direct);

            double kwh = 0.3 * UtilityCosts.HoursPerMonth;
            double m3 = 0.000005 * 3600 * UtilityCosts.HoursPerMonth;
            Assert.That(bill.ElectricityCents, Is.EqualTo((long)(kwh * Tariffs.TariffElectricityCentsPerKwh) + Tariffs.TariffElectricityStandingCents).Within(1),
                "the kWh and one standing charge");
            Assert.That(bill.WaterCents, Is.EqualTo((long)(m3 * Tariffs.TariffWaterCentsPerM3)).Within(1));
            Assert.That(bill.SewageCents, Is.EqualTo((long)(m3 * Tariffs.TariffSewageCentsPerM3)).Within(1), "sewage on the water let into the sewer");
            Assert.That(bill.GasCents, Is.EqualTo((long)(0.2 * UtilityCosts.HoursPerMonth * Tariffs.TariffGasCentsPerKwh)).Within(1));
            Assert.That(bill.HeatingCents, Is.Zero);
            Assert.That(bill.TotalCents, Is.EqualTo(bill.ElectricityCents + bill.WaterCents + bill.SewageCents + bill.GasCents));

            UtilityBill unconnected = UtilityTariffs.Bill(default, Tariffs, UtilityRules.Default(), null);
            Assert.That(unconnected.TotalCents, Is.Zero, "nothing used, no connection: nothing to pay");
        }

        [Test]
        public void TariffsComeFromTheRuleset()
        {
            var prices = new RoadCostRules { TariffElectricityCentsPerKwh = 10, TariffElectricityStandingCents = 0, TariffHeatingCentsPerKwh = 50 };
            var meter = new UtilityMeter { PowerW = 1000, HeatW = 1000 };
            UtilityBill bill = UtilityTariffs.Bill(meter, prices, UtilityRules.Default(), null);
            Assert.That(bill.ElectricityCents, Is.EqualTo((long)(UtilityCosts.HoursPerMonth * 10)));
            Assert.That(bill.HeatingCents, Is.EqualTo((long)(UtilityCosts.HoursPerMonth * 50)));
            Assert.That(RoadCostRules.Default().Clone().TariffWaterCentsPerM3, Is.EqualTo(Tariffs.TariffWaterCentsPerM3), "copied with the rest");
        }

        [Test]
        public void TheCityCollectsWhereItRunsTheNetworkThatReachesTheCustomer()
        {
            var meter = new UtilityMeter { PowerW = 300, PowerStandingBp = 10_000, WaterMlps = 5_000, SewerMlps = 5_000, GasW = 200, HeatW = 100 };

            UtilityBill direct = UtilityTariffs.Bill(meter, Tariffs, UtilityRules.Default(), _ => UtilityOperator.Direct);
            Assert.That(direct.CityCents, Is.EqualTo(direct.TotalCents), "a city that runs everything itself collects every bill");

            // Low voltage under concession (as in Portugal); gas distribution the state's (a private network); water intermunicipal.
            UtilityRules rules = UtilityRules.FromOwners((network, part) =>
                network == "gas" ? UtilityOwner.State : network == "water" ? UtilityOwner.Regional : UtilityOwner.Municipal);
            UtilityBill mixed = UtilityTariffs.Bill(meter, Tariffs, rules,
                layer => layer == UtilityLayer.PowerLowVoltage ? UtilityOperator.Concession : UtilityOperator.Direct);
            Assert.That(mixed.CityCollects(UtilityBillLine.Electricity), Is.False, "the concessionaire bills electricity");
            Assert.That(mixed.CityCollects(UtilityBillLine.Gas), Is.False, "the gas company bills gas");
            Assert.That(mixed.CityCollects(UtilityBillLine.Water), Is.True, "an intermunicipal company's water is the city's revenue");
            Assert.That(mixed.CityCollects(UtilityBillLine.Sewage), Is.True);
            Assert.That(mixed.CityCents, Is.EqualTo(mixed.WaterCents + mixed.SewageCents + mixed.HeatingCents));
            Assert.That(mixed.TotalCents, Is.EqualTo(direct.TotalCents), "the customer pays the same whoever is paid");
        }

        [Test]
        public void TheTypicalHomeSharesWhatTheHomesUsed()
        {
            // A block of 10 homes on every network, and 10 homes with nothing.
            var served = new UtilityMeter { PowerW = 3_000, PowerStandingBp = 10_000, WaterMlps = 52_000, SewerMlps = 52_000 };
            UtilityMeter home = UtilityTariffs.TypicalHome(new[] { (served, 10), (default(UtilityMeter), 10) }, out long homes);
            Assert.That(homes, Is.EqualTo(20));
            Assert.That(home.PowerW, Is.EqualTo(150));
            Assert.That(home.PowerStandingBp, Is.EqualTo(5_000), "half the homes have a connection to pay for");
            Assert.That(home.WaterMlps, Is.EqualTo(2_600));

            UtilityTariffs.TypicalHome(new (UtilityMeter, int)[0], out long none);
            Assert.That(none, Is.Zero);
        }

        /// <summary>Every household or site gets the same bill.</summary>
        sealed class FlatBills : IUtilityBilling
        {
            public UtilityBill Household, Site;
            public bool Households, Sites;

            public bool TryBillHousehold(int householdId, out UtilityBill bill)
            {
                bill = Household;
                return Households;
            }

            public bool TryBillSite(int siteId, out UtilityBill bill)
            {
                bill = Site;
                return Sites;
            }
        }

        static UtilityBill WaterAndElectricity(long water, long electricity) => new UtilityBill
        {
            WaterCents = water,
            ElectricityCents = electricity,
            CityLines = 1 << (int)UtilityBillLine.Water,
        };

        static EconomyWorld Run(IUtilityBilling bills, int households, int months)
        {
            GoodsCatalog catalog = new GoodsCatalog();
            catalog.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            catalog.Add(new GoodDef { Id = "bread", Cargo = CargoClass.General, WorldPriceCents = 3000_00, HouseholdMicroPerPersonDay = 1000, IncomeElasticityMilli = 300, Necessity = 5 });
            var bakery = new IndustryDef { Id = "bakery", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 4 };
            bakery.Inputs.Add(new GoodRate(0, 400));
            bakery.Outputs.Add(new GoodRate(1, 250));
            catalog.Add(bakery);

            var services = new EconomyServices
            {
                Households = new SyntheticHouseholds(households, new MapPoint(0, 0), 1500, 11),
                Sites = new VirtualSites(),
                Bills = bills,
            };
            var connections = new FixedConnections();
            connections.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-5000, 0), RegionId = 0 } });
            services.Connections = connections;
            var w = new EconomyWorld(catalog, new FixedFiscalRules(), services, 11, Start);
            long now = w.NowMs;
            for (int h = 0; h < 24 * 31 * months; h++) w.Step(now += EconomyMath.MsPerHour);
            return w;
        }

        [Test]
        public void HouseholdsPayTheirBillsAndTheCityBooksItsShare()
        {
            var bills = new FlatBills { Households = true, Household = WaterAndElectricity(40_00, 60_00) };
            EconomyWorld w = Run(bills, 50, 2);
            BudgetMonth month = w.Budget.History.Last();
            Assert.That(month.Income.TryGetValue("tariff:water", out long water), Is.True, "water bills are the city's");
            Assert.That(water, Is.GreaterThan(0));
            Assert.That(water % 40_00, Is.Zero, "whole bills");
            Assert.That(month.Income.ContainsKey("tariff:electricity"), Is.False, "electricity is the concessionaire's");
            Assert.That(month.CurrentRevenue, Is.GreaterThanOrEqualTo(water), "tariffs count as revenue for the debt limit");

            var unaffordable = new FlatBills { Households = true, Household = WaterAndElectricity(1_000_000_000_00, 0) };
            BudgetMonth unpaid = Run(unaffordable, 50, 2).Budget.History.Last();
            Assert.That(unpaid.Income.ContainsKey("tariff:water"), Is.False, "nobody could pay");
            Assert.That(unpaid.Uncollected, Is.GreaterThanOrEqualTo(1_000_000_000_00), "unpaid bills are uncollected");
        }

        [Test]
        public void FirmsPayForTheirPremises()
        {
            var bills = new FlatBills { Sites = true, Site = WaterAndElectricity(25_00, 75_00) };
            EconomyWorld w = Run(bills, 400, 6);
            Assert.That(w.ActiveFirms.Any(), "the test needs a firm to open");
            BudgetMonth month = w.Budget.History.Last();
            Assert.That(month.Income.TryGetValue("tariff:water", out long water), Is.True);
            Assert.That(water, Is.GreaterThan(0));
            Assert.That(water % 25_00, Is.Zero, "whole bills, the city's part only");
            Assert.That(month.Income.ContainsKey("tariff:electricity"), Is.False);
            Assert.That(w.ActiveFirms.Any(f => f.LastMonth.Inputs >= 100_00), Is.True, "the whole bill counts with the inputs");
        }

        [Test]
        public void TheSameGameBillsTheSame()
        {
            var bills = new FlatBills { Households = true, Sites = true, Household = WaterAndElectricity(30_00, 10_00), Site = WaterAndElectricity(20_00, 5_00) };
            EconomyWorld a = Run(bills, 200, 2), b = Run(bills, 200, 2);
            Assert.That(a.Budget.History.Last().Income["tariff:water"], Is.EqualTo(b.Budget.History.Last().Income["tariff:water"]));
            Assert.That(a.Budget.BalanceCents, Is.EqualTo(b.Budget.BalanceCents));
        }
    }
}
