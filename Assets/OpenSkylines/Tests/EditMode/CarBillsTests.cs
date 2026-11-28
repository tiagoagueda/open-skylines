using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Households' car bills by the kilometres their trips drove, where the
    /// money goes in the economy, and mode choice knowing an electric car
    /// (issue #575). Plain C#.
    /// </summary>
    public class CarBillsTests
    {
        // ---------------------------------------------------------------- kilometres

        [Test]
        public void TheBillChargesTheKilometresDrivenByTheFleetsMix()
        {
            var combustion = new CarOwnership.Fleet(1, 0);
            CarBill none = CarCosts.Bill(combustion, combustion, 2026, 15, 0);
            Assert.That(none.Fuel + none.Charging, Is.EqualTo(0), "a car that stood still burns nothing");
            Assert.That(none.Owning + none.Insurance + none.Upkeep, Is.EqualTo(CarCosts.OwnCombustionCents + CarCosts.InsuranceCents + CarCosts.UpkeepCombustionCents), "but still costs its owning, insurance and upkeep");

            CarBill drove = CarCosts.Bill(combustion, combustion, 2026, 15, 400_000);
            Assert.That(drove.Fuel, Is.EqualTo(400 * 15), "400 km at 15 cents");

            var mixed = new CarOwnership.Fleet(2, 1);
            CarBill half = CarCosts.Bill(mixed, mixed, 2026, 15, 1_000_000);
            Assert.That(half.Fuel, Is.EqualTo(500 * 15), "half the kilometres in the combustion car");
            Assert.That(half.Charging, Is.EqualTo(500 * 15 * CarCosts.ElectricPerKmPermille / 1000), "half in the electric one, cheaper");

            CarBill unknown = CarCosts.Bill(combustion, combustion, 2026, 15, -1);
            Assert.That(unknown.Fuel, Is.EqualTo(CarCosts.KmPerCarPerMonth * 15), "nobody counted: the usual distance");
            Assert.That(unknown.Running, Is.EqualTo(CarCosts.MonthlyCents(combustion, 2026, 15)));

            CarBill sold = CarCosts.Bill(combustion, new CarOwnership.Fleet(0, 0), 2026, 15, 100_000);
            Assert.That(sold.Sale, Is.EqualTo(CarCosts.SaleCents));
            Assert.That(sold.Total, Is.EqualTo(sold.Running - CarCosts.SaleCents));
            CarBill bought = CarCosts.Bill(new CarOwnership.Fleet(0, 0), combustion, 2026, 15, 0);
            Assert.That(bought.Total, Is.EqualTo(CarOwnership.BuyCashCents), "the deposit");
        }

        [Test]
        public void MileageCountsTheRoadMetresOfEachHouseholdsTrips()
        {
            var m = new CarMileage();
            m.AddTrip(7, 1000f, 0f, 1);
            m.AddTrip(7, 1000f, 200f, 3);
            m.AddTrip(9, 500f, 0f, 0);
            Assert.That(m.Of(7), Is.EqualTo(1300 + (1300 + 200) * 3), "the detour, the cruising, the trips a sampled one stands for");
            Assert.That(m.Of(9), Is.EqualTo(650), "weight 0 counts once");

            m.AddTrip(9, float.NaN, 0f, 1);
            m.AddTrip(9, -5f, 0f, 1);
            Assert.That(m.Of(9), Is.EqualTo(650), "nonsense adds nothing");

            m.Add(5, CarMileage.MaxMetres * 3);
            Assert.That(m.Of(5), Is.EqualTo(CarMileage.MaxMetres), "bounded");

            Assert.That(m.Take(7), Is.EqualTo(5800));
            Assert.That(m.Take(7), Is.EqualTo(0), "taken once");
            Assert.That(m.Count, Is.EqualTo(2));
        }

        [Test]
        public void MileageSavesAndRefusesBadBytes()
        {
            var m = new CarMileage();
            m.Add(3, 12_345);
            m.Add(1, 678);
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) m.Write(w);
            var back = new CarMileage();
            ms.Position = 0;
            using (var r = new BinaryReader(ms)) back.Read(r);
            Assert.That(back.Of(3), Is.EqualTo(12_345));
            Assert.That(back.Of(1), Is.EqualTo(678));
            Assert.That(back.Count, Is.EqualTo(2));

            var bad = new MemoryStream();
            using (var w = new BinaryWriter(bad, System.Text.Encoding.UTF8, true))
            {
                w.Write(1);
                w.Write(4u);
                w.Write(-1L);
            }

            bad.Position = 0;
            Assert.Throws<InvalidDataException>(() => new CarMileage().Read(new BinaryReader(bad)), "negative metres");

            var huge = new MemoryStream();
            using (var w = new BinaryWriter(huge, System.Text.Encoding.UTF8, true)) w.Write(int.MaxValue);
            huge.Position = 0;
            Assert.Throws<InvalidDataException>(() => new CarMileage().Read(new BinaryReader(huge)), "a count out of range");
        }

        // ---------------------------------------------------------------- mode choice

        [Test]
        public void ModeChoiceWeighsAnElectricCarsKilometresAsTheBillDoes()
        {
            Assert.That(CarCosts.PerKmMilliCents(0, 15), Is.EqualTo(15_000));
            Assert.That(CarCosts.PerKmMilliCents(1000, 15), Is.EqualTo(15 * CarCosts.ElectricPerKmPermille));
            Assert.That(CarCosts.PerKmMilliCents(500, 15), Is.EqualTo((15_000 + 15 * CarCosts.ElectricPerKmPermille) / 2));
            Assert.That(CarCosts.ElectricPermille(new CarOwnership.Fleet(3, 1)), Is.EqualTo(333));
            Assert.That(CarCosts.ElectricPermille(new CarOwnership.Fleet(0, 0)), Is.EqualTo(0));

            // A long trip, the own car against a taxi: an electric car's cheaper kilometres make the car likelier.
            var p = new ModeChoiceParams { CarCostPerKmCents = 30 };
            var o = new TripOptions { Metres = 20_000f, CarAvailable = true, CarSeconds = 1500f, TaxiAvailable = true, TaxiWaitSeconds = 300f, TaxiFareCents = 600 };
            ModeChoiceResult petrol = ModeChoice.Choose(o, p, 0.5);
            Assert.That(petrol.PCar, Is.InRange(0.01f, 0.99f), "a real choice");
            o.CarElectricPermille = 1000;
            ModeChoiceResult electric = ModeChoice.Choose(o, p, 0.5);
            Assert.That(electric.PCar, Is.GreaterThan(petrol.PCar));
            o.CarElectricPermille = 0;
            Assert.That(ModeChoice.Choose(o, p, 0.5).PCar, Is.EqualTo(petrol.PCar), "a combustion car as before");
        }

        // ---------------------------------------------------------------- the economy

        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        static GoodsCatalog Catalog()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "fuel", Sector = GoodSector.Manufactured, Cargo = CargoClass.Liquid, WorldPriceCents = 1000_00, HouseholdMicroPerPersonDay = 800, Necessity = 15 });
            var station = new IndustryDef { Id = "fuel_station", Kind = IndustryKind.Retail, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, SalesCentsPerWorkerDay = 3000_00, StartWorkers = 3, MinWorkers = 1, MaxWorkers = 20 };
            station.Sells.Add(0);
            c.Add(station);
            return c;
        }

        /// <summary>Synthetic households whose fuel comes from their car bills.</summary>
        sealed class CarHouseholds : IHouseholdDirectory, IGoodsBoughtElsewhere
        {
            readonly SyntheticHouseholds m_Inner;

            public CarHouseholds(SyntheticHouseholds inner) => m_Inner = inner;

            public bool BuysElsewhere(GoodDef good) => CarCosts.IsBilledGood(good.Id);
            public int Population => m_Inner.Population;
            public void GetHouseholds(List<HouseholdView> into) => m_Inner.GetHouseholds(into);
            public void GetJobSeekers(List<JobSeeker> into) => m_Inner.GetJobSeekers(into);
            public void Credit(int householdId, long cents, MoneyReason reason) => m_Inner.Credit(householdId, cents, reason);
            public bool TryDebit(int householdId, long cents, MoneyReason reason) => m_Inner.TryDebit(householdId, cents, reason);
            public void TakeLeavers(List<JobLeaver> into) => m_Inner.TakeLeavers(into);
            public void SetEmployment(long personId, int firmId, MapPoint workplace, long monthlyWageCents) => m_Inner.SetEmployment(personId, firmId, workplace, monthlyWageCents);
        }

        static EconomyWorld World(bool carBills, out Firm station)
        {
            var households = new SyntheticHouseholds(200, new MapPoint(0, 0), 1500, 7);
            var w = new EconomyWorld(Catalog(), new FixedFiscalRules(), new EconomyServices
            {
                Households = carBills ? new CarHouseholds(households) : households,
                Sites = new VirtualSites(),
            }, 7, Start);
            ((VirtualSites)w.Services.Sites).TryFindSite("commercial", 0, 200, null, new MapPoint(100, 0), out FirmSite site);
            station = w.Found(w.Catalog.Industry("fuel_station"), site);
            station.Stock[0] = 1_000_000; // a thousand tonnes
            return w;
        }

        [Test]
        public void ABillsFuelIsBoughtAtTheFuelStationInReach()
        {
            EconomyWorld w = World(true, out Firm station);
            long cash = station.Cash, stock = station.Stock[0];
            long price = station.Price[0];
            long sold = w.SellToHousehold(new MapPoint(0, 0), CarCosts.FuelGood, 60_00);
            Assert.That(sold, Is.GreaterThan(0).And.LessThanOrEqualTo(60_00));
            Assert.That(station.Cash - cash, Is.EqualTo(sold), "the station is paid");
            Assert.That(stock - station.Stock[0], Is.EqualTo(EconomyMath.Affordable(60_00, price)), "and sells the litres");
            Assert.That(w.GoodsThisMonth[0].SoldToHouseholdsMu, Is.GreaterThan(0));

            // Too far from any station, or a good the city does not have: the money leaves.
            long imported = w.GoodsThisMonth[0].ImportValueCents;
            Assert.That(w.SellToHousehold(new MapPoint(50_000, 0), CarCosts.FuelGood, 60_00), Is.EqualTo(0));
            Assert.That(w.GoodsThisMonth[0].ImportValueCents - imported, Is.EqualTo(60_00), "and shows as room for a local station");
            Assert.That(w.SellToHousehold(new MapPoint(0, 0), CarCosts.ChargingGood, 10_00), Is.EqualTo(0));
            Assert.That(w.SellToHousehold(new MapPoint(0, 0), CarCosts.FuelGood, 0), Is.EqualTo(0));
        }

        [Test]
        public void TheDailyShoppingLeavesOutWhatTheCarBillsBuy()
        {
            EconomyWorld billed = World(true, out _);
            EconomyWorld shopping = World(false, out _);
            long now = Start;
            for (int h = 0; h < 72; h++)
            {
                now += EconomyMath.MsPerHour;
                billed.Step(now);
                shopping.Step(now);
            }

            Assert.That(shopping.GoodsThisMonth[0].SoldToHouseholdsMu, Is.GreaterThan(0), "without car bills households buy fuel in their shopping");
            Assert.That(billed.GoodsThisMonth[0].SoldToHouseholdsMu, Is.EqualTo(0), "with them, not twice");
        }
    }
}
