using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>Cheap land, training and renovation grants (issue #312): plain C#, stand-in services.</summary>
    public class IncentiveProgrammesTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        /// <summary>Shops that sell grain bought from outside, and offices: commercial firms that need only basic and professional workers.</summary>
        static GoodsCatalog Catalog()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "bread", Cargo = CargoClass.General, WorldPriceCents = 3000_00, HouseholdMicroPerPersonDay = 1000, IncomeElasticityMilli = 300, Necessity = 5 });
            c.Add(new GoodDef { Id = "advice", Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "h", WorldPriceCents = 60_00 });
            var shop = new IndustryDef { Id = "shop", Kind = IndustryKind.Retail, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, SalesCentsPerWorkerDay = 600_00, StartWorkers = 3 };
            shop.Sells.Add(0);
            c.Add(shop);
            var office = new IndustryDef { Id = "office", Kind = IndustryKind.Office, LandUse = "office", SkillMixMilli = new[] { 0, 0, 1000, 0 }, StartWorkers = 2 };
            office.Outputs.Add(new GoodRate(1, 3500));
            c.Add(office);
            return c;
        }

        static EconomyWorld World(int households = 400, uint seed = 7)
        {
            var services = new EconomyServices
            {
                Households = new SyntheticHouseholds(households, new MapPoint(0, 0), 1500, seed),
                Sites = new VirtualSites(),
            };
            var links = new FixedConnections();
            links.Set(new[] { new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-5000, 0), RegionId = 0 } });
            services.Connections = links;
            return new EconomyWorld(Catalog(), new FixedFiscalRules(), services, seed, Start);
        }

        static void RunDays(EconomyWorld w, int days)
        {
            long now = w.NowMs;
            for (long h = 0; h < days * 24L; h++) w.Step(now += EconomyMath.MsPerHour);
        }

        static long Spent(EconomyWorld w, string line) => w.Budget.History.Sum(m => m.Expenses.TryGetValue(line, out long v) ? v : 0);

        static byte[] Save(EconomyWorld world)
        {
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, true)) world.Write(w);
            return stream.ToArray();
        }

        [Test]
        public void FreeLandPaysFirmsRentFromTheBudget()
        {
            EconomyWorld w = World();
            w.Budget.Programmes.SetLandOffer("commercial", 10_000, 5);
            RunDays(w, 92);

            Firm[] shops = w.ActiveFirms.Where(f => f.Industry.Id == "shop").ToArray();
            Assume.That(shops.Length, Is.GreaterThan(0), "shops opened");
            foreach (Firm f in shops)
            {
                Assert.That(w.Budget.Programmes.Leases.ContainsKey(f.Id), "a shop founded on commercial land took up the offer");
                Assert.That(f.LastMonth.Rent, Is.EqualTo(0), "free land: no rent");
            }

            Assert.That(w.ActiveFirms.Where(f => f.Industry.Id == "office").Any(f => w.Budget.Programmes.Leases.ContainsKey(f.Id)), Is.False, "no offer on office land");
            Assert.That(Spent(w, IncentiveProgrammes.LandLine), Is.GreaterThan(0), "the budget pays the rent");
        }

        [Test]
        public void ALandOfferEndsAfterItsYears()
        {
            var p = new IncentiveProgrammes();
            p.SetLandOffer("industrial", 5000, 1);
            p.TakeUpLand(3, "industrial", Start);
            p.TakeUpLand(4, "commercial", Start);
            Assert.That(p.LandDiscountCents(3, 1000_00, Start + 30 * EconomyMath.MsPerDay), Is.EqualTo(500_00), "half the rent");
            Assert.That(p.LandDiscountCents(4, 1000_00, Start), Is.EqualTo(0), "no offer there");
            Assert.That(p.LandDiscountCents(3, 1000_00, Start + 366 * EconomyMath.MsPerDay), Is.EqualTo(0), "a year on, it ran out");
            p.ExpireLeases(Start + 366 * EconomyMath.MsPerDay, _ => true);
            Assert.That(p.Leases.Count, Is.EqualTo(0));

            p.SetLandOffer("industrial", 0, 1);
            Assert.That(p.LandOfferFor("industrial"), Is.Null, "a zero discount withdraws the offer");
        }

        [Test]
        public void TrainingRaisesUnskilledSeekersAndCostsTheBudget()
        {
            EconomyWorld w = World(households: 600);
            var people = (SyntheticHouseholds)w.Services.Households;
            int Unskilled()
            {
                var seekers = new System.Collections.Generic.List<JobSeeker>();
                people.GetJobSeekers(seekers);
                return seekers.Count(s => s.Skill == SkillLevel.Basic);
            }

            int before = Unskilled();
            Assume.That(before, Is.GreaterThan(5));
            w.Budget.Programmes.SetTraining(5, 1500_00);
            int trained = w.Budget.Programmes.RunTraining(people, w.Budget);
            Assert.That(trained, Is.EqualTo(5));
            Assert.That(Unskilled(), Is.EqualTo(before - 5));
            Assert.That(w.Budget.Current.Expenses[IncentiveProgrammes.TrainingLine], Is.EqualTo(5 * 1500_00L));

            // At month end, as part of the economy.
            RunDays(w, 31);
            Assert.That(w.Budget.Programmes.TrainedTotal, Is.GreaterThan(5));
            Assert.That(Spent(w, IncentiveProgrammes.TrainingLine), Is.EqualTo(w.Budget.Programmes.TrainedTotal * 1500_00L), "every course paid for");
        }

        [Test]
        public void NoTrainingWithoutMoney()
        {
            EconomyWorld w = World();
            w.Budget.Programmes.SetTraining(5, IncentiveProgrammes.MaxTrainingCostCents);
            w.Budget.Pay("test", w.Budget.BalanceCents - 1);
            Assert.That(w.Budget.Programmes.RunTraining(w.Services.Households, w.Budget), Is.EqualTo(0));
        }

        [Test]
        public void RenovationGrantsMakeRenovationLikelierAndPayTheirShare()
        {
            var budget = new MunicipalBudget(new FixedFiscalRules(), Start);
            IncentiveProgrammes p = budget.Programmes;
            Assert.That(p.RenovationChancePermille(budget), Is.EqualTo(1000), "no grant");
            Assert.That(p.PayRenovationGrant(budget, 10_000_00), Is.EqualTo(0));

            p.SetRenovationGrant(5000);
            Assert.That(p.RenovationChancePermille(budget), Is.EqualTo(1500));
            Assert.That(p.PayRenovationGrant(budget, 10_000_00), Is.EqualTo(5_000_00));
            Assert.That(budget.Current.Expenses[IncentiveProgrammes.RenovationLine], Is.EqualTo(5_000_00));
            Assert.That(p.RenovationsFunded, Is.EqualTo(1));

            budget.Pay("test", budget.BalanceCents + 1);
            Assert.That(p.RenovationChancePermille(budget), Is.EqualTo(1000), "an overdrawn municipality pays no grants");
            Assert.That(p.PayRenovationGrant(budget, 10_000_00), Is.EqualTo(0));
        }

        [Test]
        public void ProgrammesAreSavedAndPlayOnTheSame()
        {
            EconomyWorld original = World(households: 300);
            original.Budget.Programmes.SetLandOffer("commercial", 7500, 3);
            original.Budget.Programmes.SetTraining(3, 900_00);
            original.Budget.Programmes.SetRenovationGrant(2500);
            RunDays(original, 40);
            byte[] saved = Save(original);

            var loaded = new EconomyWorld(Catalog(), new FixedFiscalRules(), new EconomyServices(), original.Seed, 0);
            using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(saved))) loaded.Read(r);
            Assert.That(Save(loaded), Is.EqualTo(saved));
            IncentiveProgrammes p = loaded.Budget.Programmes;
            Assert.That(p.LandOfferFor("commercial").DiscountBp, Is.EqualTo(7500));
            Assert.That(p.TrainingSeats, Is.EqualTo(3));
            Assert.That(p.RenovationGrantBp, Is.EqualTo(2500));
            Assert.That(p.Leases.Count, Is.EqualTo(original.Budget.Programmes.Leases.Count));

            RunDays(original, 40);
            RunDays(loaded, 40);
            Assert.That(Save(loaded), Is.EqualTo(Save(original)), "the loaded game goes on exactly like the original");
        }
    }
}
