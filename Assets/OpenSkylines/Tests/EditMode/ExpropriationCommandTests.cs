using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Expropriation and heritage demolition in the world (issue #324): the
    /// commands go to politics, their approved copies take the building or
    /// pull it down, and the copies survive a save.
    /// </summary>
    public class ExpropriationCommandTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        [SetUp]
        public void SetUp()
        {
            GameSetup.Current = new GameSetup();
            CommandQueue.Clear();
            CityMarkets.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            PoliticsSession.Reset();
            CommandQueue.Clear();
            CityMarkets.Reset();
            MapSession.Close();
        }

        static PoliticsWorld StartPolitics(string kind)
        {
            var rules = new SimpleRules();
            rules.Approvals[kind] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            var w = new PoliticsWorld(rules, new PoliticsServices { Voters = new StubVoters { Count = () => 400, Seed = 5 } }, 42, Start);
            w.StepDay(Start);
            PoliticsSession.Use(w);
            return w;
        }

        static Entity Block(EntityManager em, float2 at, OwnerKind owner)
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
                HousingArea = 4 * 85f,
                Homes = 4,
                BuiltYear = 1890,
            });
            em.AddComponentData(e, new BuildingOwner { Kind = owner, OwnerId = owner == OwnerKind.Landlord ? 7 : 0, BalanceCents = 12_000_00 });
            return e;
        }

        static World NewWorld()
        {
            var world = new World("Expropriation test");
            EntityManager em = world.EntityManager;
            Entity clock = em.CreateEntity(typeof(SimClock));
            em.SetComponentData(clock, SimClock.Create(42, Start));
            return world;
        }

        [Test]
        public void AnExpropriationIsProposedAndItsApprovedCopyTakesTheBuilding()
        {
            using World world = NewWorld();
            EntityManager em = world.EntityManager;
            var at = new float2(0f, 0f);
            Entity building = Block(em, at, OwnerKind.OwnerOccupiers);
            Entity owner = em.CreateEntity(typeof(Household));
            em.SetComponentData(owner, new Household { Id = 1, HomeBuilding = building, Tenure = HomeTenure.Owner, HomePriceCents = 200_000_00, MortgageCents = 80_000_00, CashCents = 5_000_00 });
            Entity tenant = em.CreateEntity(typeof(Household));
            em.SetComponentData(tenant, new Household { Id = 2, HomeBuilding = building, Tenure = HomeTenure.Tenant, CashCents = 1_000_00 });
            PoliticsWorld w = StartPolitics(Decisions.Expropriation);

            var expropriate = new ExpropriateBuildingCommand(at, demolish: false, editor: false);
            expropriate.Apply(em, 1);
            Assert.That(expropriate.Proposed, Is.True);
            Assert.That(expropriate.Expropriated, Is.False);
            Assert.That(em.GetComponentData<BuildingOwner>(building).Kind, Is.EqualTo(OwnerKind.OwnerOccupiers), "nothing changes before the vote");
            Proposal p = w.Proposals.Single();
            Assert.That(p.Kind, Is.EqualTo(Decisions.Expropriation));
            Assert.That(p.Contested, Is.True, "people live there");
            Assert.That(p.CostCents, Is.EqualTo(Expropriation.CompensationCents(4 * 85f, 400f)));

            // Asking again while it is open makes no second proposal.
            var twice = new ExpropriateBuildingCommand(at, demolish: false, editor: false);
            twice.Apply(em, 1);
            Assert.That(twice.Proposed, Is.True);
            Assert.That(w.Proposals.Count, Is.EqualTo(1));

            // The approved copy survives a save while the proposal is open.
            var approved = (ExpropriateBuildingCommand)p.Payload;
            Assert.That(approved.Approved, Is.True);
            Assert.That(approved.BuildingId, Is.EqualTo(PersistentIds.Of(em, building)));
            var bytes = new MemoryStream();
            approved.WritePayload(new BinaryWriter(bytes));
            bytes.Position = 0;
            var read = (ExpropriateBuildingCommand)ProposalPayloads.Reader(approved.PayloadId)(new BinaryReader(bytes));
            Assert.That(read.BuildingId, Is.EqualTo(approved.BuildingId));
            Assert.That(read.Point, Is.EqualTo(at));
            Assert.That(read.Approved, Is.True);

            // Enacted: the municipality owns it, the owner-occupier is bought out and rents, the tenant stays.
            read.Apply(em, 2);
            Assert.That(read.Reason, Is.Null);
            Assert.That(read.Expropriated, Is.True);
            BuildingOwner now = em.GetComponentData<BuildingOwner>(building);
            Assert.That(now.Kind, Is.EqualTo(OwnerKind.Municipality));
            Assert.That(now.OwnerId, Is.EqualTo(Expropriation.MunicipalPropertyId));
            Assert.That(now.PriceCents, Is.EqualTo(read.CostCents));
            Assert.That(now.BalanceCents, Is.Zero, "a fresh account");
            Household bought = em.GetComponentData<Household>(owner);
            Assert.That(bought.Tenure, Is.EqualTo(HomeTenure.Tenant));
            Assert.That(bought.CashCents, Is.EqualTo(5_000_00 + 120_000_00), "the price less the mortgage");
            Assert.That(bought.MortgageCents, Is.Zero);
            Assert.That(em.GetComponentData<Household>(tenant).CashCents, Is.EqualTo(1_000_00));

            // The ownership system keeps it the municipality's; a second expropriation is refused.
            BuildingOwnershipSystem.Sync(em, SimClock.Create(42, Start), monthly: true);
            Assert.That(em.GetComponentData<BuildingOwner>(building).OwnerId, Is.EqualTo(Expropriation.MunicipalPropertyId));
            var again = new ExpropriateBuildingCommand(at, demolish: false, editor: false);
            again.Apply(em, 3);
            Assert.That(again.Reason, Is.Not.Null);
            Assert.That(again.Proposed, Is.False);
        }

        [Test]
        public void AnApprovedCopyDoesNotTakeABuildingPutUpSince()
        {
            using World world = NewWorld();
            EntityManager em = world.EntityManager;
            Block(em, float2.zero, OwnerKind.Landlord);
            var stale = new ExpropriateBuildingCommand(float2.zero, false, false, approved: true, buildingId: 999_999);
            stale.Apply(em, 1);
            Assert.That(stale.Expropriated, Is.False);
            Assert.That(stale.Reason, Is.Not.Null);
        }

        [Test]
        public void PublicBuildingsAreNotExpropriated()
        {
            using World world = NewWorld();
            EntityManager em = world.EntityManager;
            Block(em, float2.zero, OwnerKind.State);
            var take = new ExpropriateBuildingCommand(float2.zero, false, false);
            take.Apply(em, 1);
            Assert.That(take.Reason, Is.EqualTo(Expropriation.Refusal(OwnerKind.State)));
        }

        [Test]
        public void AProtectedBuildingComesDownOnlyOncePoliticsApproves()
        {
            using World world = NewWorld();
            EntityManager em = world.EntityManager;
            var map = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(10f));
            MapSession.Open(map, "Heritage");
            var at = new float2(0f, 0f);
            Entity old = Block(em, at, OwnerKind.Landlord);
            Entity plain = Block(em, new float2(400f, 0f), OwnerKind.Landlord);
            Assert.That(ProtectedAreas.Paint(map, at, 40f, ProtectedKind.Heritage, true, inScenarioEditor: true), Is.GreaterThan(0));
            Assert.That(ExpropriationOps.IsProtectedHeritage(em, old), Is.True);
            Assert.That(ExpropriationOps.IsProtectedHeritage(em, plain), Is.False);
            PoliticsWorld w = StartPolitics(Decisions.HeritageDemolition);

            // Another building comes down at once, as ever.
            var ordinary = new DemolishBuildingCommand(new float2(400f, 0f), editor: false);
            ordinary.Apply(em, 1);
            Assert.That(ordinary.Removed, Is.True);
            Assert.That(ordinary.CostCents, Is.Zero);
            Assert.That(w.Proposals, Is.Empty);

            var demolish = new DemolishBuildingCommand(at, editor: false);
            demolish.Apply(em, 1);
            Assert.That(demolish.Removed, Is.False);
            Assert.That(demolish.Proposed, Is.True);
            Assert.That(em.HasComponent<UnderDemolition>(old), Is.False);
            Proposal p = w.Proposals.Single();
            Assert.That(p.Kind, Is.EqualTo(Decisions.HeritageDemolition));
            Assert.That(p.CostCents, Is.EqualTo(HeritageDemolition.CostCents(4 * 85f)));

            var again = new DemolishBuildingCommand(at, editor: false);
            again.Apply(em, 1);
            Assert.That(again.Proposed, Is.True);
            Assert.That(w.Proposals.Count, Is.EqualTo(1), "one proposal per building");

            var approved = (DemolishBuildingCommand)p.Payload;
            var bytes = new MemoryStream();
            approved.WritePayload(new BinaryWriter(bytes));
            bytes.Position = 0;
            var read = (DemolishBuildingCommand)ProposalPayloads.Reader(approved.PayloadId)(new BinaryReader(bytes));
            Assert.That(read.Approved, Is.True);
            Assert.That(read.BuildingId, Is.EqualTo(PersistentIds.Of(em, old)));
            read.Apply(em, 2);
            Assert.That(read.Removed, Is.True);
            Assert.That(read.CostCents, Is.EqualTo(HeritageDemolition.CostCents(4 * 85f)));
            Assert.That(em.HasComponent<UnderDemolition>(old), Is.True);

            // The scenario editor pulls protected buildings down freely.
            Entity another = Block(em, new float2(20f, 0f), OwnerKind.Landlord);
            Assert.That(ExpropriationOps.IsProtectedHeritage(em, another), Is.True);
            var editor = new DemolishBuildingCommand(new float2(20f, 0f), editor: true);
            editor.Apply(em, 3);
            Assert.That(editor.Removed, Is.True);
            Assert.That(w.Proposals.Count, Is.EqualTo(1));
        }
    }
}
