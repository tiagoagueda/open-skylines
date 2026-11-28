using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using System.Collections.Generic;
using OpenSkylines.Scripting;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>Politics in the game: over the shipped rulesets, behind the tax command, and the player's commands.</summary>
    public class PoliticsIntegrationTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        static Ruleset LoadShipped(string packageId)
        {
            using ModPackage package = ModPackage.Open(Path.Combine(Application.streamingAssetsPath, "Packages", packageId));
            return Ruleset.Load(package, package.Manifest.Rulesets[0], SimClock.Create(42, Start));
        }

        [TearDown]
        public void TearDown()
        {
            PoliticsSession.Reset();
            CommandQueue.Clear();
        }

        static PoliticsServices Voters(int households) =>
            new PoliticsServices { Voters = new StubVoters { Count = () => households, Seed = 5 } };

        [Test]
        public void PortugueseRulesGiveACamaraAndAnAssembleia()
        {
            using Ruleset pt = LoadShipped("core.rules-portugal");
            var rules = new RulesetPolitics(pt) { Clock = SimClock.Create(42, Start), Municipality = "Tomar" };
            Assert.That(rules.Bodies.Select(b => b.Id), Is.EqualTo(new[] { "camara", "assembleia" }));
            Assert.That(rules.MayorFrom, Is.EqualTo("camara"));
            Assert.That(rules.MaxConsecutiveTerms, Is.EqualTo(3));
            Assert.That(rules.ApprovalFor(Decisions.Works, 20_000_000).By, Is.EqualTo(Approver.Body));
            Assert.That(rules.ApprovalFor(Decisions.Works, 20_000_000).BodyId, Is.EqualTo("camara"));
            Assert.That(rules.ApprovalFor(Decisions.LandUsePlanChange, 0).StateOpinion, Is.True);
            Assert.That(rules.ApprovalFor(Decisions.Merger, 0).By, Is.EqualTo(Approver.State));
            Assert.That(rules.MunicipalTaxes.Any(t => t.Id == "imi_urban"), Is.True);

            var w = new PoliticsWorld(rules, Voters(800), 42, Start);
            w.StepDay(Start);
            Assert.That(w.TotalSeats("assembleia"), Is.EqualTo(3 * w.TotalSeats("camara")));
            Assert.That(w.PlayerIsMayor, Is.True);
            GameCalendar.CivilFromDays(w.NextElectionDay, out int year, out int month, out _);
            Assert.That((year, month), Is.EqualTo((2029, 9)).Or.EqualTo((2029, 10)), "four years after the 2025 local elections");
        }

        [Test]
        public void APlayersTaxChangeWaitsForTheAssembly()
        {
            using var world = new World("Politics test world");
            EntityManager em = world.EntityManager;
            Entity clock = em.CreateEntity(typeof(SimClock));
            em.SetComponentData(clock, SimClock.Create(42, Start));

            var rules = new SimpleRules();
            PoliticsWorld w = new PoliticsWorld(rules, Voters(400), 42, Start);
            w.StepDay(Start);
            PoliticsSession.Use(w);

            new SetTaxRateCommand("property_residential", 60, 10, 200).Apply(em, 1);
            Assert.That(RulesStateAccess.TaxRateBp(em, "property_residential", 40), Is.EqualTo(40), "not before the vote");
            Proposal p = w.Proposals.Single();
            Assert.That(p.Kind, Is.EqualTo(Decisions.TaxRate));
            Assert.That(p.Stage, Is.EqualTo(ProposalStage.AwaitingVote));
            Assert.That(p.Payload, Is.InstanceOf<SetTaxRateCommand>());

            // Once enacted, the approved copy applies without asking again.
            ((SetTaxRateCommand)p.Payload).Apply(em, 2);
            Assert.That(RulesStateAccess.TaxRateBp(em, "property_residential", 40), Is.EqualTo(60));
        }

        [Test]
        public void APlayersLoanAndFeeWaitForTheAssemblyWhereTheRulesetSaysSo()
        {
            using var world = new World("Politics test world");
            EntityManager em = world.EntityManager;
            Entity clock = em.CreateEntity(typeof(SimClock));
            em.SetComponentData(clock, SimClock.Create(42, Start));
            EconomySession.Prepare(new GoodsCatalog(), new FixedFiscalRules());
            try
            {
                MunicipalBudget budget = EconomySession.Start(42, Start, false).Budget;
                budget.MinimumDebtLimitCents = 2_000_000_00;
                long feeBefore = budget.FeeCents("waste");

                var rules = new SimpleRules();
                rules.Approvals[Decisions.Loan] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
                rules.Approvals[Decisions.Fees] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
                PoliticsWorld w = new PoliticsWorld(rules, Voters(400), 42, Start);
                w.StepDay(Start);
                PoliticsSession.Use(w);

                var loan = new TakeLoanCommand(1_000_000_00, 10, approved: false);
                loan.Apply(em, 1);
                Assert.That(loan.Proposed, Is.True);
                Assert.That(loan.Error, Is.Null);
                Assert.That(budget.DebtCents, Is.EqualTo(0), "not before the vote");

                var fee = new SetFeeCommand("waste", feeBefore + 2_00, approved: false);
                fee.Apply(em, 2);
                Assert.That(fee.Proposed, Is.True);
                Assert.That(budget.FeeCents("waste"), Is.EqualTo(feeBefore), "not before the vote");

                // What the rules would refuse anyway is refused at once, with no proposal.
                var overLimit = new TakeLoanCommand(3_000_000_00, 10, approved: false);
                overLimit.Apply(em, 3);
                Assert.That(overLimit.Proposed, Is.False);
                Assert.That(overLimit.Error, Is.Not.Null);
                var outOfRange = new SetFeeCommand("waste", 1_000_000_00, approved: false);
                outOfRange.Apply(em, 3);
                Assert.That(outOfRange.Proposed, Is.False);
                Assert.That(outOfRange.Error, Is.Not.Null);

                Proposal borrow = w.Proposals.Single(p => p.Kind == Decisions.Loan);
                Proposal charge = w.Proposals.Single(p => p.Kind == Decisions.Fees);
                Assert.That(borrow.Stage, Is.EqualTo(ProposalStage.AwaitingVote));
                Assert.That(borrow.CostCents, Is.EqualTo(1_000_000_00));
                Assert.That(charge.Stage, Is.EqualTo(ProposalStage.AwaitingVote));

                // Once enacted, the approved copies apply without asking again.
                ((TakeLoanCommand)borrow.Payload).Apply(em, 4);
                Assert.That(budget.DebtCents, Is.EqualTo(1_000_000_00));
                ((SetFeeCommand)charge.Payload).Apply(em, 5);
                Assert.That(budget.FeeCents("waste"), Is.EqualTo(feeBefore + 2_00));

                // Where the mayor decides alone (the default ruleset's small loans, fees), it is done at once.
                rules.Approvals.Remove(Decisions.Loan);
                var small = new TakeLoanCommand(100_000_00, 5, approved: false);
                small.Apply(em, 6);
                Assert.That(small.Proposed, Is.False);
                Assert.That(budget.DebtCents, Is.EqualTo(1_100_000_00));
            }
            finally
            {
                EconomySession.Reset();
                EconomySession.Prepare(null, null);
            }
        }

        [Test]
        public void APlayersTransitLineWaitsForTheCamaraButNotInTheScenarioEditor()
        {
            using var world = new World("Politics test world");
            EntityManager em = world.EntityManager;
            Entity clock = em.CreateEntity(typeof(SimClock));
            em.SetComponentData(clock, SimClock.Create(42, Start));
            var rules = new SimpleRules();
            rules.Approvals[Decisions.TransitLine] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            PoliticsWorld w = new PoliticsWorld(rules, Voters(400), 42, Start);
            w.StepDay(Start);
            PoliticsSession.Use(w);
            var stops = new[] { new Unity.Mathematics.float3(100, 0, 0), new Unity.Mathematics.float3(200, 0, 0) };

            var line = new AddBusLineCommand(Unity.Mathematics.float3.zero, stops, 2, 5f, editor: false);
            line.Apply(em, 1);
            Assert.That(line.Proposed, Is.True);
            Assert.That(line.Line, Is.EqualTo(Entity.Null));
            Proposal p = w.Proposals.Single();
            Assert.That(p.Kind, Is.EqualTo(Decisions.TransitLine));
            Assert.That(p.Stage, Is.EqualTo(ProposalStage.AwaitingVote));
            Assert.That(p.Payload, Is.InstanceOf<AddBusLineCommand>());
            Assert.That(((AddBusLineCommand)p.Payload).Approved, Is.True);

            // The scenario editor builds without asking (here it then finds no depot).
            var edited = new AddBusLineCommand(Unity.Mathematics.float3.zero, stops, 2, 5f, editor: true);
            edited.Apply(em, 2);
            Assert.That(edited.Proposed, Is.False);
            Assert.That(w.Proposals.Count, Is.EqualTo(1));
        }

        [Test]
        public void APlayersLandUsePlanStrokeIsProposedAndItsApprovedCopyChangesThePlan()
        {
            using var world = new World("Politics test world");
            EntityManager em = world.EntityManager;
            Entity clock = em.CreateEntity(typeof(SimClock));
            em.SetComponentData(clock, SimClock.Create(42, Start));
            var map = new Core.Terrain.TerrainMap(Core.Terrain.MapDefinition.Create(2048f, 2048f, 8f), new Core.Terrain.FlatHeightSource(10f));
            Core.Terrain.MapSession.Open(map, "Plan");
            try
            {
                var rules = new SimpleRules();
                rules.Approvals[Decisions.LandUsePlanChange] = new ApprovalRule { By = Approver.Body, BodyId = "assembly", ConsultationDays = 30 };
                PoliticsWorld w = new PoliticsWorld(rules, Voters(400), 42, Start);
                w.StepDay(Start);
                PoliticsSession.Use(w);
                var stroke = new[] { new Unity.Mathematics.float2(0f, 0f), new Unity.Mathematics.float2(50f, 0f) };

                var paint = new ChangeLandUsePlanCommand(stroke, 40f, Core.Terrain.Layers.LandUse.IndustrialHeavy, Core.Zoning.PlanAuthority.Player, false);
                paint.Apply(em, 1);
                Assert.That(paint.Proposed, Is.True);
                Assert.That(paint.CellsChanged, Is.EqualTo(0));
                Assert.That(paint.Before, Is.Empty);
                Assert.That((Core.Terrain.Layers.LandUse)map.LandUsePlan.At(Unity.Mathematics.float2.zero), Is.EqualTo(Core.Terrain.Layers.LandUse.Unplanned));
                Proposal p = w.Proposals.Single();
                Assert.That(p.Kind, Is.EqualTo(Decisions.LandUsePlanChange));
                Assert.That(p.Stage, Is.EqualTo(ProposalStage.Consultation));
                Assert.That(p.Contested, Is.True, "heavy industry next door is always contested");

                // While it is open the overlay shows what it would change.
                Assert.That(PendingLandUsePlan.Count(w.Proposals), Is.EqualTo(1));
                List<Core.Zoning.PlanCell> pending = PendingLandUsePlan.Cells(w.Proposals, map);
                List<Core.Zoning.PlanCell> wouldChange = Core.Zoning.LandUsePlanning.CellsToChange(map, stroke, 40f, Core.Terrain.Layers.LandUse.IndustrialHeavy, governedOnly: true);
                Assert.That(pending.Count, Is.GreaterThan(0));
                Assert.That(pending.Select(c => c.Cell), Is.EquivalentTo(wouldChange.Select(c => c.Cell)));
                Assert.That(pending.All(c => c.Use == Core.Terrain.Layers.LandUse.IndustrialHeavy), Is.True);

                // Enacted: politics hands back the approved copy, which changes the plan.
                var approved = (ChangeLandUsePlanCommand)p.Payload;
                Assert.That(approved.Authority, Is.EqualTo(Core.Zoning.PlanAuthority.Politics));
                Assert.That(approved.Centres, Is.EqualTo(stroke));
                approved.Apply(em, 2);
                Assert.That(approved.CellsChanged, Is.GreaterThan(0));
                Assert.That((Core.Terrain.Layers.LandUse)map.LandUsePlan.At(new Unity.Mathematics.float2(50f, 0f)), Is.EqualTo(Core.Terrain.Layers.LandUse.IndustrialHeavy));
                Assert.That(PendingLandUsePlan.Cells(w.Proposals, map), Is.Empty, "once carried out, nothing of it is pending on the map");

                // The approved copy survives a save while the proposal is open.
                var bytes = new MemoryStream();
                approved.WritePayload(new BinaryWriter(bytes));
                bytes.Position = 0;
                object read = ProposalPayloads.Reader(approved.PayloadId)(new BinaryReader(bytes));
                Assert.That(read, Is.InstanceOf<ChangeLandUsePlanCommand>());
                Assert.That(((ChangeLandUsePlanCommand)read).Centres, Is.EqualTo(stroke));
                Assert.That(((ChangeLandUsePlanCommand)read).Use, Is.EqualTo(Core.Terrain.Layers.LandUse.IndustrialHeavy));

                // Undo in the scenario editor puts it back at once, with no proposal.
                var undo = new RestoreLandUsePlanCommand(approved.Before, Core.Zoning.PlanAuthority.Player, inScenarioEditor: true);
                undo.Apply(em, 3);
                Assert.That(undo.Proposed, Is.False);
                Assert.That(undo.CellsChanged, Is.EqualTo(approved.CellsChanged));
                Assert.That((Core.Terrain.Layers.LandUse)map.LandUsePlan.At(new Unity.Mathematics.float2(50f, 0f)), Is.EqualTo(Core.Terrain.Layers.LandUse.Unplanned));
                Assert.That(w.Proposals.Count, Is.EqualTo(1));

                // Without politics running (no ruleset), a game's stroke is carried out at once.
                PoliticsSession.Reset();
                var free = new ChangeLandUsePlanCommand(stroke, 40f, Core.Terrain.Layers.LandUse.Park, Core.Zoning.PlanAuthority.Player, false);
                free.Apply(em, 4);
                Assert.That(free.Proposed, Is.False);
                Assert.That(free.CellsChanged, Is.GreaterThan(0));
                Assert.That(free.Before.Count, Is.EqualTo(free.CellsChanged));
            }
            finally
            {
                Core.Terrain.MapSession.Close();
            }
        }

        [Test]
        public void PendingPlanChangesAreTheOpenProposalsWithTheNewestWinning()
        {
            var map = new Core.Terrain.TerrainMap(Core.Terrain.MapDefinition.Create(2048f, 2048f, 8f), new Core.Terrain.FlatHeightSource(10f));
            try
            {
                var stroke = new[] { new Unity.Mathematics.float2(0f, 0f) };
                var park = new ChangeLandUsePlanCommand(stroke, 40f, Core.Terrain.Layers.LandUse.Park, Core.Zoning.PlanAuthority.Politics, false);
                List<Core.Zoning.PlanCell> parkCells = Core.Zoning.LandUsePlanning.CellsToChange(map, stroke, 40f, Core.Terrain.Layers.LandUse.Park, governedOnly: true);
                Assert.That(parkCells.Count, Is.GreaterThan(1));

                // A newer proposal puts one of those cells back to what it is now, another makes one commercial.
                Core.Zoning.PlanCell kept = parkCells[0];
                Core.Zoning.PlanCell other = parkCells[1];
                var restore = new RestoreLandUsePlanCommand(new[]
                {
                    new Core.Zoning.PlanCell(kept.Cell, Core.Terrain.Layers.LandUse.Unplanned),
                    new Core.Zoning.PlanCell(other.Cell, Core.Terrain.Layers.LandUse.Commercial),
                }, Core.Zoning.PlanAuthority.Politics, false);
                var enacted = new ChangeLandUsePlanCommand(new[] { new Unity.Mathematics.float2(400f, 400f) }, 40f, Core.Terrain.Layers.LandUse.Residential,
                    Core.Zoning.PlanAuthority.Politics, false);
                var proposals = new List<Proposal>
                {
                    new Proposal { Id = 1, Kind = Decisions.LandUsePlanChange, Stage = ProposalStage.Consultation, Payload = park },
                    new Proposal { Id = 2, Kind = Decisions.LandUsePlanChange, Stage = ProposalStage.Enacted, Payload = enacted },
                    new Proposal { Id = 3, Kind = Decisions.TaxRate, Stage = ProposalStage.AwaitingVote, Payload = null },
                    new Proposal { Id = 4, Kind = Decisions.LandUsePlanChange, Stage = ProposalStage.AwaitingVote, Payload = restore },
                };

                Assert.That(PendingLandUsePlan.Count(proposals), Is.EqualTo(2), "the enacted one and the tax change are not pending plan changes");
                List<Core.Zoning.PlanCell> pending = PendingLandUsePlan.Cells(proposals, map);
                Assert.That(pending.Count, Is.EqualTo(parkCells.Count - 1), "the cell put back has nothing pending");
                Assert.That(pending.Select(c => c.Cell), Has.No.Member(kept.Cell));
                Assert.That(pending.Single(c => c.Cell.Equals(other.Cell)).Use, Is.EqualTo(Core.Terrain.Layers.LandUse.Commercial), "the newest proposal wins");
                Assert.That(pending.Count(c => c.Use == Core.Terrain.Layers.LandUse.Park), Is.EqualTo(parkCells.Count - 2));
                Assert.That(PendingLandUsePlan.Cells(null, map), Is.Empty);
            }
            finally
            {
                map.Dispose();
            }
        }

        [Test]
        public void ThePlayersCommandsReachPolitics()
        {
            using var world = new World("Politics test world");
            EntityManager em = world.EntityManager;
            em.CreateEntity(typeof(SimClock));
            PoliticsWorld w = new PoliticsWorld(new SimpleRules(), Voters(300), 42, Start);
            w.StepDay(Start);
            PoliticsSession.Use(w);
            int ai = w.Parties.First(p => !p.IsPlayer).Id;
            Proposal motion = w.Submit(new ProposalRequest { Kind = Decisions.TaxRate, Title = "Raise {0}", TitleArgs = new object[] { "tax" }, SponsorParty = ai });

            new SetPartyVoteCommand(motion.Id, Vote.Against).Apply(em, 1);
            Assert.That(motion.PlayerVote, Is.EqualTo(Vote.Against));
            new StartPetitionCommand(motion.Id).Apply(em, 2);
            Assert.That(motion.Petition, Is.Not.Null);
            Assert.That(motion.Petition.ByPlayer, Is.True);
            new SetCampaignSpendingCommand(w.PlayerParty.FundsCents + 1).Apply(em, 3);
            Assert.That(w.PlayerParty.CampaignCents, Is.EqualTo(0), "not more than the party has");
        }

        [Test]
        public void PoliticsIsInSavedGames()
        {
            using var world = new World("Politics save world");
            EntityManager em = world.EntityManager;
            em.CreateEntity(typeof(SimClock));
            SaveSection section = SaveRegistry.Find("politics");
            Assert.That(section, Is.Not.Null, "the section registers itself");
            var sections = new[] { section };
            var warnings = new List<string>();

            PoliticsWorld w = new PoliticsWorld(new SimpleRules(), Voters(300), 42, Start);
            w.StepDay(Start);
            for (int d = 1; d <= 120; d++) w.StepDay(Start + d * GameCalendar.MsPerDay);
            w.Submit(new ProposalRequest { Kind = Decisions.TaxRate, Title = "Cut {0}", TitleArgs = new object[] { "tax" }, SponsorParty = w.PlayerPartyId });
            PoliticsSession.Use(w);
            ulong hash = WorldSaver.StateHash(em, sections);
            List<SaveChunk> chunks = WorldSaver.Capture(em, sections, warnings);

            // A new game, then the load: politics waits for the first tick, and saves the same meanwhile.
            PoliticsSession.EndGame();
            WorldSaver.Restore(em, chunks, sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(PoliticsSession.PendingLoad, Is.Not.Null);
            Assert.That(WorldSaver.StateHash(em, sections), Is.EqualTo(hash));

            PoliticsWorld loaded = PoliticsSession.Start(new SimpleRules(), 42, Start);
            Assert.That(PoliticsSession.PendingLoad, Is.Null);
            Assert.That(loaded.Day, Is.EqualTo(w.Day));
            Assert.That(loaded.Proposals.Select(p => p.Title.ToString()), Is.EqualTo(w.Proposals.Select(p => p.Title.ToString())));
            Assert.That(loaded.Parties.Select(p => p.Name), Is.EqualTo(w.Parties.Select(p => p.Name)));
            Assert.That(WorldSaver.StateHash(em, sections), Is.EqualTo(hash), "the rebuilt politics saves to the same bytes");
        }
    }
}
