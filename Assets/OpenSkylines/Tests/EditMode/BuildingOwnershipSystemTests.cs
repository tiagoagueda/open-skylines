using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Building owners in the world (issue #274, <see cref="BuildingOwnershipSystem"/>):
    /// finished buildings get an owner, social housing changes hands, rents
    /// reach the owner and owner-occupiers pay their costs, and saves keep it all.
    /// </summary>
    public class BuildingOwnershipSystemTests
    {
        readonly List<World> m_Worlds = new List<World>();

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            CityMarkets.Reset();
            OwnershipRules.Current = null;
            HomeSaleRules.Current = null;
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            CityMarkets.Reset();
            OwnershipRules.Current = null;
            HomeSaleRules.Current = null;
            foreach (World w in m_Worlds) w.Dispose();
            m_Worlds.Clear();
        }

        World NewWorld()
        {
            var world = new World("Building ownership test " + m_Worlds.Count);
            m_Worlds.Add(world);
            world.CreateSystem<SimClockSystem>();
            return world;
        }

        static Entity Block(EntityManager em, float2 at, int homes)
        {
            Entity e = em.CreateEntity(typeof(Building));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new Building
            {
                Plot = new Rect2(at, new float2(0f, -1f), new float2(10f, 10f)),
                Footprint = new Rect2(at, new float2(0f, -1f), new float2(8f, 8f)),
                GroundLevel = 2f,
                Floors = 4,
                GroundFloorHeight = 3f,
                UpperFloorHeight = 3f,
                HousingArea = homes * 85f,
                Homes = homes,
                BuiltYear = 2000,
            });
            return e;
        }

        static SimClock Clock() => SimClock.Create(1234u, GameCalendar.ToMilliseconds(2030, 1, 1));

        [Test]
        public void FinishedBuildingsGetTheOwnerTheirFactsChoose()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            var blocks = new List<Entity>();
            for (int i = 0; i < 20; i++) blocks.Add(Block(em, new float2(i * 30f, 0f), 1 + i % 3 * 10));
            Entity site = Block(em, new float2(0f, 100f), 6);
            em.AddComponentData(site, new UnderConstruction { StartMs = 0, EndMs = long.MaxValue });

            BuildingOwnershipSystem.SyncResult result = BuildingOwnershipSystem.Sync(em, Clock(), false);
            Assert.That(result.Assigned, Is.EqualTo(20));
            Assert.That(em.HasComponent<BuildingOwner>(site), Is.False, "not finished");
            foreach (Entity e in blocks)
            {
                Building b = em.GetComponentData<Building>(e);
                OwnerKind expected = BuildingOwnership.Choose(OwnershipRules.Current, BuildingOwners.Facts(b, false), 1234u, PersistentIds.Of(em, e), out int id);
                BuildingOwner owner = em.GetComponentData<BuildingOwner>(e);
                Assert.That(owner.Kind, Is.EqualTo(expected));
                Assert.That(owner.OwnerId, Is.EqualTo(id));
            }

            Assert.That(BuildingOwnershipSystem.Sync(em, Clock(), true).Changed, Is.EqualTo(0), "nothing happened");
        }

        [Test]
        public void SocialHousingIsTheMunicipalitysAndSoldWhenGivenBack()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Entity e = Block(em, new float2(0f, 0f), 12);
            BuildingOwnershipSystem.Sync(em, Clock(), false);
            int homeId = HomeIds.ForBuilding(PersistentIds.Of(em, e));
            Assert.That(SocialHousingOps.Add(em, homeId), Is.True);
            BuildingOwnershipSystem.Sync(em, Clock(), false);
            BuildingOwner owner = em.GetComponentData<BuildingOwner>(e);
            Assert.That(owner.Kind, Is.EqualTo(OwnerKind.Municipality));
            Assert.That(owner.PriceCents, Is.GreaterThan(0), "bought at the stock's price");

            SocialHousingOps.Remove(em, homeId);
            BuildingOwnershipSystem.Sync(em, Clock(), false);
            Assert.That(em.GetComponentData<BuildingOwner>(e).Kind, Is.EqualTo(OwnerKind.Landlord));
        }

        [Test]
        public void TenantsPayTheOwnerAndOwnerOccupiersTheirCosts()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Entity let = Block(em, new float2(0f, 0f), 12);
            Entity owned = Block(em, new float2(50f, 0f), 12);
            em.AddComponentData(let, new BuildingOwner { Kind = OwnerKind.Landlord, OwnerId = 3 });
            em.AddComponentData(owned, new BuildingOwner { Kind = OwnerKind.OwnerOccupiers });

            var paid = new Dictionary<Entity, long>();
            Assert.That(BuildingOwners.ResidentPays(em, let, 500_00, false, paid), Is.EqualTo(500_00));
            int cost = BuildingOwners.ResidentPays(em, owned, 500_00, false, paid);
            Assert.That(cost, Is.EqualTo(BuildingOwnership.OwnerOccupierCostCents(OwnershipRules.Current, 500_00)));
            BuildingOwners.BookResidentPayments(em, paid);

            Assert.That(em.GetComponentData<BuildingOwner>(let).RentCents, Is.EqualTo(500_00));
            Assert.That(em.GetComponentData<BuildingOwner>(let).BalanceCents, Is.EqualTo(500_00));
            Assert.That(em.GetComponentData<BuildingOwner>(owned).RentCents, Is.EqualTo(OwnershipRules.Current.UpkeepPerHomeMonthCents), "only the upkeep share");

            BuildingOwnershipSystem.RunMonth(em);
            BuildingOwner after = em.GetComponentData<BuildingOwner>(let);
            Assert.That(after.CostsCents, Is.EqualTo(BuildingOwnership.UpkeepCents(OwnershipRules.Current, 12, 0f)));
            Assert.That(after.BalanceCents, Is.EqualTo(500_00 - after.CostsCents));
        }

        [Test]
        public void SavesKeepTheOwner()
        {
            SaveSection[] sections = { new BuildingSaveSection() };
            World a = NewWorld();
            EntityManager ea = a.EntityManager;
            Entity e = Block(ea, new float2(0f, 0f), 4);
            var written = new BuildingOwner
            {
                Kind = OwnerKind.Firm, OwnerId = 42, SinceDay = 1234, PriceCents = 9_000_000,
                BalanceCents = -5_000, RentCents = 1, PremisesRentCents = 2, CostsCents = 3,
            };
            ea.AddComponentData(e, written);

            var warnings = new List<string>();
            List<SaveChunk> saved = WorldSaver.Capture(ea, sections, warnings);
            World b = NewWorld();
            EntityManager eb = b.EntityManager;
            WorldSaver.Restore(eb, saved, sections, warnings);
            Assert.That(warnings, Is.Empty);

            using EntityQuery query = eb.CreateEntityQuery(ComponentType.ReadOnly<BuildingOwner>());
            using NativeArray<BuildingOwner> loaded = query.ToComponentDataArray<BuildingOwner>(Allocator.Temp);
            Assert.That(loaded.Length, Is.EqualTo(1));
            Assert.That(loaded[0], Is.EqualTo(written));
        }

        // ---------- Home sales (issue #275) ----------

        [Test]
        public void OwnersPayTheirMortgageAndTenantsOfAFlatTheirRent()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Entity block = Block(em, new float2(0f, 0f), 12);
            em.AddComponentData(block, new BuildingOwner { Kind = OwnerKind.OwnerOccupiers });
            var paid = new Dictionary<Entity, long>();

            var owner = new Household { HomeId = 1, HomeBuilding = block, Tenure = HomeTenure.Owner, HomePriceCents = 10_000_000, MortgageCents = 9_000_000 };
            owner.MortgagePaymentCents = HomeSales.MonthlyPayment(owner.MortgageCents, HomeSaleRules.Current.MortgageRateBp, 360);
            int cost = BuildingOwners.ResidentPays(em, ref owner, 500_00, false, paid);
            Assert.That(cost, Is.EqualTo(BuildingOwnership.HomeUpkeepCents(OwnershipRules.Current) + HomeSales.MonthlyPayment(9_000_000, HomeSaleRules.Current.MortgageRateBp, 360)));
            Assert.That(owner.MortgageCents, Is.LessThan(9_000_000), "the instalment paid some of it off");

            var tenant = new Household { HomeId = 1, HomeBuilding = block, Tenure = HomeTenure.Tenant };
            Assert.That(BuildingOwners.ResidentPays(em, ref tenant, 500_00, false, paid), Is.EqualTo(500_00), "a flat let by its owner");
            Assert.That(paid[block], Is.EqualTo(OwnershipRules.Current.UpkeepPerHomeMonthCents + 500_00));

            var older = new Household { HomeId = 1, HomeBuilding = block };
            Assert.That(BuildingOwners.ResidentPays(em, ref older, 500_00, false, null),
                Is.EqualTo(BuildingOwnership.OwnerOccupierCostCents(OwnershipRules.Current, 500_00)), "no deed (an older save): as before");

            // The block taken into social housing: the owner is bought out and rents from then on.
            long cash = owner.CashCents;
            long equity = HomeSales.Equity(owner.HomePriceCents, owner.MortgageCents);
            BuildingOwners.ResidentPays(em, ref owner, 200_00, true, null);
            Assert.That(owner.Tenure, Is.EqualTo(HomeTenure.Tenant));
            Assert.That(owner.CashCents - cash, Is.EqualTo(equity));
        }

        [Test]
        public void HouseholdsBuyAFlatTheyCanAffordAndSellItWhenTheyMove()
        {
            World w = NewWorld();
            EntityManager em = w.EntityManager;
            Entity block = Block(em, new float2(0f, 0f), 12);
            em.AddComponentData(block, new BuildingOwner { Kind = OwnerKind.OwnerOccupiers });
            Entity let = Block(em, new float2(100f, 0f), 12);
            em.AddComponentData(let, new BuildingOwner { Kind = OwnerKind.Landlord, OwnerId = 1 });
            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            int homeId = HomeIds.ForBuilding(PersistentIds.Of(em, block));
            long price = market.AskingPrice(homeId);
            Assert.That(price, Is.GreaterThan(0));

            Assert.That(market.TryMoveInto(homeId, out HomeOffer home), Is.True);
            var rich = new Household { Id = 1, HomeId = home.HomeId, HomeBuilding = home.Building, CashCents = price, MonthlyIncomeCents = 400_000 };
            Assert.That(HomeSalesOps.Buy(market, ref rich), Is.True);
            Assert.That(rich.Tenure, Is.EqualTo(HomeTenure.Owner));
            Assert.That(rich.HomePriceCents, Is.EqualTo(price));
            long tax = PropertyTransferTax.Due(Core.Economy.EconomySession.Current?.Budget, price, true);
            Assert.That(rich.CashCents + (price - rich.MortgageCents), Is.EqualTo(price - tax), "the deposit and the tax came from its savings");

            var poor = new Household { Id = 2, HomeId = home.HomeId, HomeBuilding = home.Building, CashCents = 1_000_00, MonthlyIncomeCents = 100_000 };
            Assert.That(HomeSalesOps.Buy(market, ref poor), Is.False);
            Assert.That(poor.Tenure, Is.EqualTo(HomeTenure.Tenant), "it rents the flat instead");

            int letId = HomeIds.ForBuilding(PersistentIds.Of(em, let));
            var landlordsTenant = new Household { Id = 3, HomeId = letId, HomeBuilding = let, CashCents = price * 2, MonthlyIncomeCents = 400_000 };
            Assert.That(HomeSalesOps.Buy(market, ref landlordsTenant), Is.False, "a landlord's homes are not for sale");

            // Moving: it sells at the asking price and keeps the price less its mortgage.
            long before = rich.CashCents;
            long owed = rich.MortgageCents;
            Assert.That(HomeSalesOps.Sell(market, ref rich, true), Is.EqualTo(price - owed));
            Assert.That(rich.CashCents - before, Is.EqualTo(price - owed));
            Assert.That(rich.Tenure, Is.EqualTo(HomeTenure.Tenant));
            Assert.That(rich.MortgageCents, Is.EqualTo(0));
        }

        [Test]
        public void SavesKeepTheDeed()
        {
            SaveSection[] sections = { new HouseholdSaveSection() };
            World a = NewWorld();
            EntityManager ea = a.EntityManager;
            Entity e = ea.CreateEntity(typeof(Household));
            PersistentIds.Assign(ea, e);
            ea.SetComponentData(e, new Household
            {
                Id = 7, HomeId = -1, Tenure = HomeTenure.Owner, HomePriceCents = 12_345_678, MortgageCents = 9_876_543, MortgagePaymentCents = 45_678,
            });
            ea.AddBuffer<Person>(e).Add(new Person { Id = 1, JobId = -1 });

            var warnings = new List<string>();
            List<SaveChunk> saved = WorldSaver.Capture(ea, sections, warnings);
            World b = NewWorld();
            EntityManager eb = b.EntityManager;
            WorldSaver.Restore(eb, saved, sections, warnings);
            Assert.That(warnings, Is.Empty);

            using EntityQuery query = eb.CreateEntityQuery(ComponentType.ReadOnly<Household>());
            using NativeArray<Household> loaded = query.ToComponentDataArray<Household>(Allocator.Temp);
            Assert.That(loaded.Length, Is.EqualTo(1));
            Assert.That(loaded[0].Tenure, Is.EqualTo(HomeTenure.Owner));
            Assert.That(loaded[0].HomePriceCents, Is.EqualTo(12_345_678));
            Assert.That(loaded[0].MortgageCents, Is.EqualTo(9_876_543));
            Assert.That(loaded[0].MortgagePaymentCents, Is.EqualTo(45_678));
        }
    }
}
