using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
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
