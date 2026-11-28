using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>Private schools, clinics and security firms (issue #298): who subscribes, what it costs, what it gives.</summary>
    public class PrivateServicesTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);
        const long Hour = EconomyMath.MsPerHour;

        static PrivateServiceDef Plan(int from = 500, int full = 800, int share = 1000) => new PrivateServiceDef
        {
            Effect = PrivateServices.Healthcare, Points = 80, Clients = PrivateClients.Persons, MuPerClientDay = 100,
            FromIncomeMilli = from, FullIncomeMilli = full, MaxSharePermille = share,
        };

        /// <summary>A health plan sold by clinics, and grain so the catalogue has an ordinary good too.</summary>
        static GoodsCatalog Catalog()
        {
            var c = new GoodsCatalog();
            c.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            c.Add(new GoodDef { Id = "care", Sector = GoodSector.Service, Cargo = CargoClass.None, Unit = "h", WorldPriceCents = 20_00, Necessity = 35, Private = Plan() });
            var clinic = new IndustryDef { Id = "clinic", Kind = IndustryKind.Service, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 3, MinWorkers = 1, MaxWorkers = 50 };
            clinic.Outputs.Add(new GoodRate(1, 25_000));
            c.Add(clinic);
            return c;
        }

        static EconomyWorld World(GoodsCatalog catalog, uint seed = 7) =>
            new EconomyWorld(catalog, new FixedFiscalRules(), new EconomyServices
            {
                Households = new SyntheticHouseholds(200, new MapPoint(0, 0), 1500, seed),
                Sites = new VirtualSites(),
            }, seed, Start);

        static Firm OpenClinic(EconomyWorld w)
        {
            ((VirtualSites)w.Services.Sites).TryFindSite("commercial", 0, 200, null, new MapPoint(100, 0), out FirmSite site);
            return w.Found(w.Catalog.Industry("clinic"), site);
        }

        static void RunHours(EconomyWorld w, long hours)
        {
            long now = w.NowMs;
            for (long h = 0; h < hours; h++) w.Step(now += Hour);
        }

        static byte[] Save(EconomyWorld w)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) w.PrivateUse.Write(writer, w.Catalog);
            return stream.ToArray();
        }

        [Test]
        public void TakeUpRisesWithIncome()
        {
            PrivateServiceDef p = Plan(from: 1000, full: 3000, share: 600);
            Assert.That(PrivateServices.TakeUpPermille(p, 999), Is.EqualTo(0), "nobody below the income it starts at");
            Assert.That(PrivateServices.TakeUpPermille(p, 2000), Is.EqualTo(300), "half way up, half the share");
            Assert.That(PrivateServices.TakeUpPermille(p, 3000), Is.EqualTo(600));
            Assert.That(PrivateServices.TakeUpPermille(p, 4000), Is.EqualTo(600), "never more than the share");

            // A household's draw does not change from day to day, so a richer one keeps what a poorer one has.
            Assert.That(PrivateServices.Draw(3, 42, "care"), Is.EqualTo(PrivateServices.Draw(3, 42, "care")));
            for (int id = 0; id < 200; id++)
            {
                if (PrivateServices.TakesUp(p, 3, id, "care", 1500)) Assert.That(PrivateServices.TakesUp(p, 3, id, "care", 2500), $"household {id}");
            }

            int takers = Enumerable.Range(0, 1000).Count(id => PrivateServices.TakesUp(p, 3, id, "care", 3000));
            Assert.That(takers, Is.InRange(540, 660), "about the share take it up at full income");
        }

        [Test]
        public void EffectsFollowTheDaysServed()
        {
            PrivateServiceDef p = Plan();
            Assert.That(PrivateServices.PointsFor(p, 0), Is.EqualTo(0));
            Assert.That(PrivateServices.PointsFor(p, 14), Is.EqualTo(40), "half a month, half the points");
            Assert.That(PrivateServices.PointsFor(p, 28), Is.EqualTo(80));
            Assert.That(PrivateServices.PointsFor(p, 31), Is.EqualTo(80));
            Assert.That(PrivateServices.ReducedPenalty(20, 60), Is.EqualTo(8), "security takes 60 % of the crime penalty away");
            Assert.That(PrivateServices.ReducedPenalty(20, 0), Is.EqualTo(20));
            // Without a running economy, nothing changes.
            Assert.That(PrivateServices.HealthcareFor(1, 60), Is.EqualTo(60));
            Assert.That(PrivateServices.SchoolQualityFor(1, 50), Is.EqualTo(50));
            Assert.That(PrivateServices.CrimePenaltyFor(1, 12), Is.EqualTo(12));
        }

        [Test]
        public void ClientsDependOnTheService()
        {
            var h = new HouseholdView { Persons = 4, Pupils = 2 };
            Assert.That(PrivateServices.ClientsOf(new PrivateServiceDef { Clients = PrivateClients.Persons }, h), Is.EqualTo(4));
            Assert.That(PrivateServices.ClientsOf(new PrivateServiceDef { Clients = PrivateClients.Pupils }, h), Is.EqualTo(2));
            Assert.That(PrivateServices.ClientsOf(new PrivateServiceDef { Clients = PrivateClients.Household }, h), Is.EqualTo(1));
            Assert.That(PrivateServices.ClientsOf(new PrivateServiceDef { Clients = PrivateClients.Pupils }, new HouseholdView { Persons = 2 }), Is.EqualTo(0));
        }

        [Test]
        public void ContentReaderReadsPrivateServices()
        {
            var root = new Dictionary<string, object>
            {
                ["goods"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "tuition", ["sector"] = "service", ["unit"] = "h", ["price"] = 4.0,
                        ["private"] = new Dictionary<string, object>
                        {
                            ["effect"] = "school", ["points"] = 85.0, ["clients"] = "pupils", ["use"] = 4.0,
                            ["income"] = 1.4, ["full_income"] = 3.0, ["share"] = 0.6,
                        },
                    },
                },
            };
            var c = new GoodsCatalog();
            GoodsContentReader.Read(c, root, "test");
            PrivateServiceDef p = c.Good("tuition").Private;
            Assert.That(p.Effect, Is.EqualTo(PrivateServices.School));
            Assert.That(p.Clients, Is.EqualTo(PrivateClients.Pupils));
            Assert.That((p.Points, p.MuPerClientDay, p.FromIncomeMilli, p.FullIncomeMilli, p.MaxSharePermille), Is.EqualTo((85, 4000L, 1400, 3000, 600)));
            Assert.That(c.Good("tuition").IsConsumer, Is.False, "households subscribe; they do not shop for it");

            var goods = (List<object>)root["goods"];
            var good = (Dictionary<string, object>)goods[0];
            ((Dictionary<string, object>)good["private"])["effect"] = "fun";
            Assert.Throws<GoodsContentReader.ContentException>(() => GoodsContentReader.Read(new GoodsCatalog(), root, "test"), "an unknown effect");
            ((Dictionary<string, object>)good["private"])["effect"] = "school";
            good["sector"] = "manufactured";
            Assert.Throws<GoodsContentReader.ContentException>(() => GoodsContentReader.Read(new GoodsCatalog(), root, "test"), "only services");
        }

        [Test]
        public void HouseholdsSubscribeByIncomeAndGetTheEffectNextMonth()
        {
            EconomyWorld w = World(Catalog());
            Firm clinic = OpenClinic(w);
            int care = w.Catalog.Good("care").Index;
            RunHours(w, 24 * 10);

            var households = new List<HouseholdView>();
            w.Services.Households.GetHouseholds(households);
            var subscribers = w.PrivateUse.Entries.Where(e => e.Clients > 0).Select(e => e.HouseholdId).ToHashSet();
            Assert.That(subscribers, Is.Not.Empty);
            foreach (HouseholdView h in households)
            {
                long ratio = h.MonthlyIncomeCents / h.Persons * 1000 / w.Tuning.ReferenceIncomePerPersonCents;
                if (ratio < 500) Assert.That(subscribers, Has.No.Member(h.Id), $"household {h.Id} earns too little");
            }

            Assert.That(clinic.ThisMonth.Sales, Is.GreaterThan(0), "subscribers pay the clinic");
            int id = subscribers.First();
            Assert.That(w.PrivatePoints(id, PrivateServices.Healthcare), Is.EqualTo(0), "no effect before a month was served");

            RunHours(w, 24 * 31); // into February: January closes
            PrivateServiceUse.Entry entry = w.PrivateUse.Entries.First(e => e.DaysLastMonth >= 20);
            Assert.That(w.PrivatePoints(entry.HouseholdId, PrivateServices.Healthcare), Is.GreaterThan(50));
            Assert.That(w.PrivatePoints(entry.HouseholdId, PrivateServices.School), Is.EqualTo(0), "a health plan is not a school");
            Assert.That(w.PrivateUse.SubscribersLastMonth(care), Is.GreaterThan(0));
        }

        [Test]
        public void WithoutAPlaceTheWantIsRoomForAFirm()
        {
            EconomyWorld w = World(Catalog());
            RunHours(w, 24 * 3);
            int care = w.Catalog.Good("care").Index;
            Assert.That(w.PrivateUse.Entries.All(e => e.DaysThisMonth == 0), "nobody is served without a clinic");
            Assert.That(w.GoodsThisMonth[care].ImportValueCents, Is.GreaterThan(0), "the want shows as room for a clinic");
            Assert.That(w.GoodsThisMonth[care].UnmetMu, Is.GreaterThan(0));
        }

        [Test]
        public void SubscriptionsAreDeterministicAndSaved()
        {
            EconomyWorld a = World(Catalog());
            EconomyWorld b = World(Catalog());
            OpenClinic(a);
            OpenClinic(b);
            RunHours(a, 24 * 40 + 5);
            RunHours(b, 24 * 40 + 5);
            byte[] saved = Save(a);
            Assert.That(Save(b), Is.EqualTo(saved), "the same city subscribes the same way");

            var loaded = new PrivateServiceUse();
            using (var r = new BinaryReader(new MemoryStream(saved))) loaded.Read(r, a.Catalog);
            Assert.That(loaded.Count, Is.EqualTo(a.PrivateUse.Count));
            Assert.That(loaded.Entries.Select(e => (e.HouseholdId, e.Good, e.Clients, e.DaysThisMonth, e.DaysLastMonth)),
                Is.EqualTo(a.PrivateUse.Entries.Select(e => (e.HouseholdId, e.Good, e.Clients, e.DaysThisMonth, e.DaysLastMonth))));

            // A catalogue without the service drops its subscriptions.
            var other = new GoodsCatalog();
            other.Add(new GoodDef { Id = "grain", Sector = GoodSector.Primary, Cargo = CargoClass.Bulk, WorldPriceCents = 230_00 });
            var dropped = new PrivateServiceUse();
            using (var r = new BinaryReader(new MemoryStream(saved))) dropped.Read(r, other);
            Assert.That(dropped.Count, Is.EqualTo(0));
        }
    }
}
