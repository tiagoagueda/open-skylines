using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>The ruleset's <c>works</c> cost tiers applied to what the city builds (issue #323).</summary>
    public class PublicWorksTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        /// <summary>The default ruleset's works: the mayor alone up to 5 M€, then the assembly.</summary>
        static SimpleRules DefaultWorks()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.Works] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            rules.TiersByCost[Decisions.Works] = new[] { (5_000_000_00L, ApprovalRule.MayorAlone) };
            return rules;
        }

        static PoliticsWorld World(SimpleRules rules)
        {
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 } };
            var w = new PoliticsWorld(rules, services, 3, Start);
            w.StepDay(Start);
            return w;
        }

        [Test]
        public void TheTierGoesByWhatTheWorksCost()
        {
            PoliticsWorld w = World(DefaultWorks());
            Assert.That(PublicWorks.MayorsOwn(w, w.PlayerPartyId, 1_000_000_00), Is.True, "1 M€: the mayor's own");
            Assert.That(PublicWorks.MayorsOwn(w, w.PlayerPartyId, 5_000_000_00), Is.True, "up to the limit itself");
            Assert.That(PublicWorks.MayorsOwn(w, w.PlayerPartyId, 5_000_000_01), Is.False, "over it: the assembly");
            Assert.That(PublicWorks.MayorsOwn(w, w.PlayerPartyId, 0), Is.True, "nothing to pay, nothing to ask");
        }

        [Test]
        public void SmallWorksGoAheadWithoutAProposalAndBigOnesGoToTheVote()
        {
            PoliticsWorld w = World(DefaultWorks());
            PoliticsSession.Use(w);
            try
            {
                int before = w.Proposals.Count();
                bool asked = false;
                Assert.That(PublicWorks.Consent(2_000_000_00, () => { asked = true; return default; }, out Proposal none), Is.True);
                Assert.That(asked, Is.False, "the request is not even built");
                Assert.That(none, Is.Null);
                Assert.That(w.Proposals.Count(), Is.EqualTo(before), "the mayor's own works leave no proposal behind");

                object build = "build the hospital";
                Assert.That(PublicWorks.Consent(12_000_000_00,
                    () => PublicWorks.Request(PoliticsSession.PlayerSponsor, "Hospital", 12_000_000_00, 100f, 200f, 300, build), out Proposal vote), Is.False);
                Assert.That(vote.Kind, Is.EqualTo(Decisions.Works));
                Assert.That(vote.Stage, Is.EqualTo(ProposalStage.AwaitingVote));
                Assert.That(vote.Rule.BodyId, Is.EqualTo("assembly"));
                Assert.That(vote.CostCents, Is.EqualTo(12_000_000_00L));
                Assert.That(vote.Payload, Is.SameAs(build), "the command that builds it once enacted");
                Assert.That(vote.HasLocation, Is.True);
                Assert.That((vote.Location.X, vote.Location.Z), Is.EqualTo((100, 200)));
            }
            finally
            {
                PoliticsSession.Reset();
            }
        }

        [Test]
        public void WithoutPoliticsEverythingGoesAhead()
        {
            PoliticsSession.Reset();
            Assert.That(PublicWorks.MayorsOwn(50_000_000_00), Is.True);
            Assert.That(PublicWorks.Consent(50_000_000_00, () => PublicWorks.Request(-1, "Hospital", 50_000_000_00, 0f, 0f, 0, null), out Proposal p), Is.True);
            Assert.That(p, Is.Null);
        }

        [Test]
        public void BiggerBillsWeighMoreOnTheTaxes()
        {
            ProposalRequest small = PublicWorks.Request(1, "School", 1_000_000_00, 0f, 0f, 300, null);
            ProposalRequest big = PublicWorks.Request(1, "Hospital", 20_000_000_00, 0f, 0f, 300, null);
            Assert.That(big.CityImpactBp[(int)Topic.Taxes], Is.LessThan(small.CityImpactBp[(int)Topic.Taxes]));
            Assert.That(small.CityImpactBp[(int)Topic.Services], Is.GreaterThan(0));
            Assert.That(big.Kind, Is.EqualTo(Decisions.Works));
            Assert.That(big.Contested, Is.False, "plain works are not contested projects");
        }
    }
}
