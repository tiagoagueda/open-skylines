using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transport;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using Lanes = OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// What is pending when a game is saved comes back with it: the scenario's
    /// unlocks, objectives and tax rates (<see cref="RulesSaveSection"/>), and
    /// the commands proposals carry out once approved (<see cref="IProposalPayload"/>).
    /// </summary>
    public class PendingDecisionsSaveTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        World m_World;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            PoliticsSession.Reset();
            GovernanceSession.EndGame();
            TransportRules.Current = null;
            m_World = new World("Pending decisions test");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(42, Start));
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            CommandQueue.Clear();
            PoliticsSession.Reset();
            GovernanceSession.EndGame();
            TransportRules.Current = null;
            NotificationFeed.Clear();
        }

        /// <summary>Applies a command; roads it builds open at once (their works, #152, are not what these tests are about).</summary>
        void Apply(ISimCommand command)
        {
            command.Apply(Em, 0);
            OpenSkylines.Simulation.Roads.RoadWorksSystem.FinishAll(Em);
        }

        static List<SaveChunk> Capture(EntityManager em, params SaveSection[] sections)
        {
            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(em, sections, warnings);
            Assert.That(warnings, Is.Empty);
            return chunks;
        }

        static void Restore(EntityManager em, List<SaveChunk> chunks, params SaveSection[] sections)
        {
            var warnings = new List<string>();
            WorldSaver.Restore(em, chunks, sections, warnings);
            Assert.That(warnings, Is.Empty);
        }

        // ---------- #68: rule state ----------

        [Test]
        public void UnlockedFeaturesMetObjectivesAndTaxRatesStaySoAfterALoad()
        {
            Apply(new BeginRulesCommand(UnlockMode.ScenarioUnlocks, new[] { Features.Metro, Features.Rail }));
            Apply(new UnlockFeatureCommand(Features.Metro, "Metro unlocked"));
            Apply(new ObjectiveResultCommand("population_5000", false, ScenarioOutcome.Running, "Met"));
            Apply(new ObjectiveResultCommand("no_debt", true, ScenarioOutcome.Lost, "Failed"));
            Apply(new SetTaxRateCommand("property_residential", 55, 10, 200, approved: true));
            Assert.That(RulesStateAccess.IsUnlocked(Em, Features.Metro), Is.True);
            Assert.That(RulesStateAccess.IsUnlocked(Em, Features.Rail), Is.False);

            List<SaveChunk> chunks = Capture(Em, new RulesSaveSection());
            using var loaded = new World("Loaded rules");
            EntityManager em = loaded.EntityManager;
            Restore(em, chunks, new RulesSaveSection());

            Assert.That(RulesStateAccess.State(em).Mode, Is.EqualTo(UnlockMode.ScenarioUnlocks));
            Assert.That(RulesStateAccess.State(em).Outcome, Is.EqualTo(RulesStateAccess.State(Em).Outcome));
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Metro), Is.True, "unlocked before the save");
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Rail), Is.False, "still locked");
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Bus), Is.True, "never locked");
            Assert.That(RulesStateAccess.HasObjective(em, "population_5000", out bool failed) && !failed, Is.True, "met");
            Assert.That(RulesStateAccess.HasObjective(em, "no_debt", out failed) && failed, Is.True, "failed");
            Assert.That(RulesStateAccess.HasObjective(em, "other", out _), Is.False);
            Assert.That(RulesStateAccess.TaxRateBp(em, "property_residential", 40), Is.EqualTo(55));
            CollectionAssert.AreEqual(RulesBytes(Em), RulesBytes(em), "a loaded game saves the same rule state");

            // #86: a lost game not yet answered is asked again after a load; once the player plays on, it stays so.
            Assert.That(RulesStateAccess.State(em).PlayingOn, Is.False);
            Apply(new PlayOnAfterScenarioCommand(UnlockMode.AllUnlocked));
            Restore(em, Capture(Em, new RulesSaveSection()), new RulesSaveSection());
            Assert.That(RulesStateAccess.State(em).PlayingOn, Is.True);
            Assert.That(RulesStateAccess.State(em).Mode, Is.EqualTo(UnlockMode.AllUnlocked));

            // A save from before rule state was saved: no singleton, everything open, as it was then.
            chunks.RemoveAll(c => c.Id == "rules.state");
            Restore(em, chunks, new RulesSaveSection());
            Assert.That(RulesStateAccess.TryGet(em, out _), Is.False);
            Assert.That(RulesStateAccess.IsUnlocked(em, Features.Rail), Is.True);
        }

        static byte[] RulesBytes(EntityManager em) => Capture(em, new RulesSaveSection()).Single(c => c.Id == "rules.state").Data;

        // ---------- #69: proposals' payloads ----------

        static PoliticsWorld StartPolitics(SimpleRules rules)
        {
            PoliticsSession.Services.Voters = new StubVoters { Count = () => 400, Seed = 5 };
            PoliticsWorld w = PoliticsSession.Start(rules, 42, Start);
            w.StepDay(Start);
            return w;
        }

        /// <summary>Gives the player's party partners until its votes pass (as in PoliticsModelTests).</summary>
        static void GoverningMajority(PoliticsWorld w)
        {
            foreach (Party p in w.Parties.OrderBy(p => p.Ideology.DistanceTo(w.PlayerParty.Ideology)))
            {
                if (w.CoalitionHasMajority) break;
                if (!p.IsPlayer)
                {
                    p.TrustBp = 5_000;
                    w.PlayerParty.TrustBp = 9_500;
                    w.ProposeCoalition(p.Id, out _);
                }
            }
        }

        /// <summary>Plays days until the proposal is decided, carrying out what is enacted as <see cref="PoliticsSystem"/> does.</summary>
        void RunUntilDecided(PoliticsWorld w, Proposal p)
        {
            w.Enacted += enacted =>
            {
                if (enacted.Payload is ISimCommand command)
                {
                    Apply(command);
                }
            };

            for (int i = 0; i < 60 && p.IsOpen; i++)
            {
                w.StepDay((w.Day + 1) * GameCalendar.MsPerDay);
            }

            Assert.That(p.Stage, Is.EqualTo(ProposalStage.Enacted));
        }

        [Test]
        public void ATransitLineProposedBeforeASaveOpensWhenApprovedAfterTheLoad()
        {
            Apply(new BuildRoadCommand(Bezier3.Line(new float3(-300, 0, 0), new float3(300, 0, 0)),
                Lanes.RoadPresets.Get(Lanes.RoadPresets.LocalStreetParking)));
            float3 Placed(string type, float3 at, float yaw = 0f)
            {
                var c = new PlaceTransportFacilityCommand(type, at, yaw, 0, editor: false);
                Apply(c);
                Assert.That(c.Placed, Is.Not.EqualTo(Entity.Null), c.Reason);
                return Em.GetComponentData<TransportFacility>(c.Placed).Position;
            }

            float3 depot = Placed("bus.depot", new float3(0, 0, 60), math.PI);
            float3 a = Placed("bus.stop", new float3(-150, 0, 15));
            float3 b = Placed("bus.stop", new float3(150, 0, -15));

            var rules = new SimpleRules();
            rules.Approvals[Decisions.TransitLine] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            PoliticsWorld w = StartPolitics(rules);
            GoverningMajority(w);
            var line = new AddBusLineCommand(depot, new[] { a, b }, 2, 15f, editor: false, kind: Core.Transit.TransitMode.Bus);
            Apply(line);
            Assert.That(line.Proposed, Is.True);
            int proposalId = w.Proposals.Single(p => p.Kind == Decisions.TransitLine).Id;

            // Saved and loaded: the payload comes back through the politics section. (The
            // roads, depot and stops stay in this world; their own sections save them.)
            List<SaveChunk> chunks = Capture(Em, new PoliticsSaveSection());
            PoliticsSession.EndGame();
            using (var scratch = new World("Loaded politics"))
            {
                Restore(scratch.EntityManager, chunks, new PoliticsSaveSection());
            }

            PoliticsWorld loaded = PoliticsSession.Start(rules, 42, Start);
            Assert.That(loaded, Is.Not.SameAs(w));
            Assert.That(loaded.LoadWarnings, Is.Empty);
            Proposal p = loaded.Proposal(proposalId);
            var kept = p.Payload as AddBusLineCommand;
            Assert.That(kept, Is.Not.Null, "the line's command was saved");
            Assert.That(kept.Approved, Is.True);
            Assert.That(kept.Depot, Is.EqualTo(depot));
            Assert.That(kept.Stops, Is.EqualTo(new[] { a, b }));
            Assert.That(kept.Buses, Is.EqualTo(2));
            Assert.That(kept.Kind, Is.EqualTo(Core.Transit.TransitMode.Bus), "the kind chosen in the line tool is kept");
            Assert.That(TransportEditor.Lines(Em), Is.Empty, "nothing opens before the vote");

            RunUntilDecided(loaded, p);
            Assert.That(kept.Line, Is.Not.EqualTo(Entity.Null), kept.Reason);
            Assert.That(TransportEditor.Lines(Em).Count, Is.EqualTo(1), "approved after the load, the line opens");
        }

        [Test]
        public void ALineProposalSavedBeforeLineKindsLoadsAsAutomatic()
        {
            // Layout 1 of "transport.line": depot, stops, buses, radius, editor, approved; no kind byte.
            var bytes = new System.IO.MemoryStream();
            using (var o = new System.IO.BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
            {
                foreach (float v in new[] { 1f, 0f, 2f }) o.Write(v);
                o.Write(2);
                foreach (float v in new[] { 10f, 0f, 0f, 20f, 0f, 0f }) o.Write(v);
                o.Write(3);
                o.Write(15f);
                o.Write(false);
                o.Write(true);
            }

            bytes.Position = 0;
            var old = (AddBusLineCommand)ProposalPayloads.Reader("transport.line")(new System.IO.BinaryReader(bytes));
            Assert.That(old.Buses, Is.EqualTo(3));
            Assert.That(old.Approved, Is.True);
            Assert.That(old.Kind, Is.Null);

            // Layout 2 keeps a chosen kind.
            var metro = new AddBusLineCommand(new float3(1, 0, 2), new[] { new float3(10, 0, 0), new float3(20, 0, 0) }, 3, 15f, false, kind: Core.Transit.TransitMode.Metro);
            var written = new System.IO.MemoryStream();
            using (var o = new System.IO.BinaryWriter(written, System.Text.Encoding.UTF8, true))
            {
                metro.WritePayload(o);
            }

            written.Position = 0;
            var back = (AddBusLineCommand)ProposalPayloads.Reader("transport.line")(new System.IO.BinaryReader(written));
            Assert.That(back.Kind, Is.EqualTo(Core.Transit.TransitMode.Metro));
            Assert.That(back.Stops, Is.EqualTo(metro.Stops));
        }

        static GovernanceDefinition TownWithAVotedAdjoint()
        {
            static IReadOnlyDictionary<string, object> Map(params (string key, object value)[] entries) => entries.ToDictionary(e => e.key, e => e.value);
            static IReadOnlyList<object> List(params object[] items) => items;
            return GovernanceReader.Read(new DataTable(Map(
                ("id", "town"),
                ("levels", List(Map(("id", "nation"), ("kind", "state")), Map(("id", "town"), ("kind", "municipality"), ("parent", "nation")))),
                ("bodies", List(Map(("id", "council"), ("level", "town")))),
                ("offices", List(
                    Map(("id", "pm"), ("level", "nation"), ("head", true), ("playable", "god_mode"), ("permissions", List("state.*"))),
                    Map(("id", "mayor"), ("level", "town"), ("head", true), ("playable", true), ("body", "council"), ("elected_by", "council"),
                        ("permissions", List("politics.*", "team.*", "finance.budget"))),
                    Map(("id", "adjoint"), ("level", "town"), ("appointed_by", "mayor"), ("playable", true), ("appointment_vote", true),
                        ("permissions", List("politics.vote"))),
                    Map(("id", "councillor"), ("level", "town"), ("body", "council"), ("elected_by", "council"), ("playable", true),
                        ("max_holders", 21.0), ("permissions", List("politics.vote"))))),
                ("opposition_office", "councillor")), "test"), "test");
        }

        [Test]
        public void AnAppointmentPutToTheVoteBeforeASaveIsMadeWhenApprovedAfterTheLoad()
        {
            const int Friend = 1;
            GovernanceDefinition town = TownWithAVotedAdjoint();
            GovernanceSession.Start(town, VacancyPolicy.AppointerActs).SyncElection(GovernanceActors.LocalPlayer, true);
            var rules = new SimpleRules();
            rules.Approvals[GovernanceDecisions.Appointment] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            PoliticsWorld w = StartPolitics(rules);
            GoverningMajority(w);

            var appoint = new AppointCommand("adjoint", Friend);
            Apply(appoint);
            Assert.That(appoint.Error, Is.Null);
            Assert.That(GovernanceSession.Current.IsVacant("adjoint"), Is.True, "nothing changes before the vote");
            int proposalId = w.Proposals.Single(p => p.Kind == GovernanceDecisions.Appointment).Id;

            List<SaveChunk> chunks = Capture(Em, new PoliticsSaveSection(), new GovernanceSaveSection());
            PoliticsSession.EndGame();
            GovernanceSession.EndGame();
            using (var scratch = new World("Loaded politics"))
            {
                Restore(scratch.EntityManager, chunks, new PoliticsSaveSection(), new GovernanceSaveSection());
            }

            GovernanceState government = GovernanceSession.Start(town, VacancyPolicy.AppointerActs);
            PoliticsWorld loaded = PoliticsSession.Start(rules, 42, Start);
            Proposal p = loaded.Proposal(proposalId);
            var kept = p.Payload as AppointCommand;
            Assert.That(kept, Is.Not.Null, "the appointment was saved");
            Assert.That(kept.Approved, Is.True);
            Assert.That(kept.Issuer, Is.EqualTo(GovernanceActors.LocalPlayer));
            Assert.That(kept.Office, Is.EqualTo("adjoint"));
            Assert.That(kept.Target, Is.EqualTo(Friend));

            RunUntilDecided(loaded, p);
            Assert.That(kept.Error, Is.Null);
            Assert.That(government.Holds(Friend, "adjoint"), Is.True, "approved after the load, the adjoint takes office");
        }
    }
}
