using System;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>Contested projects (issue #315): the ruleset's list and the consent they go through.</summary>
    public class ContestedProjectsTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        [TearDown]
        public void TearDown() => PoliticsSession.Reset();

        static PoliticsWorld Running(SimpleRules rules)
        {
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 } };
            var w = new PoliticsWorld(rules, services, 3, Start);
            w.StepDay(Start);
            PoliticsSession.Use(w);
            return w;
        }

        static ProposalRequest Landfill(object payload) =>
            ContestedProjects.Request(PoliticsSession.PlayerSponsor, "service:garbage.landfill", "Landfill", 800_000_000, 1_200f, -300f, 1_000, payload);

        [Test]
        public void AListMatchesNamesExactlyOrByATrailingStar()
        {
            string[] list = { "service:garbage.landfill", "utility:power.gas_*" };
            Assert.IsTrue(ContestedProjects.Matches(list, "service:garbage.landfill"));
            Assert.IsFalse(ContestedProjects.Matches(list, "service:garbage.landfill_small"), "exact names only");
            Assert.IsFalse(ContestedProjects.Matches(list, "service:garbage.depot"));
            Assert.IsTrue(ContestedProjects.Matches(list, "utility:power.gas_ccgt"));
            Assert.IsTrue(ContestedProjects.Matches(list, "utility:power.gas_peaker"));
            Assert.IsFalse(ContestedProjects.Matches(list, "utility:power.coal"));
            Assert.IsFalse(ContestedProjects.Matches(list, null));
            Assert.IsFalse(ContestedProjects.Matches(null, "utility:power.coal"));
            Assert.IsFalse(ContestedProjects.Matches(Array.Empty<string>(), "utility:power.coal"));
        }

        [Test]
        public void ProjectNamesComeFromTheTypeIds()
        {
            Assert.AreEqual("service:garbage.landfill", ContestedProjects.OfService("garbage.landfill"));
            Assert.AreEqual("utility:power.coal", ContestedProjects.OfUtility("power.coal"));
            Assert.AreEqual("utility:power.coal", ContestedProjects.OfUtility("a.mod/power.coal"), "a package prefix is dropped");
            Assert.IsTrue(ContestedProjects.Matches(ContestedProjects.Defaults, ContestedProjects.OfUtility("power.nuclear")));
            Assert.IsTrue(ContestedProjects.Matches(ContestedProjects.Defaults, ContestedProjects.OfService("garbage.landfill")));
            Assert.IsFalse(ContestedProjects.Matches(ContestedProjects.Defaults, ContestedProjects.OfUtility("power.solar")), "a solar farm is not contested");
        }

        [Test]
        public void WithoutPoliticsNothingNeedsConsent()
        {
            bool asked = false;
            Assert.IsFalse(ContestedProjects.Listed("service:garbage.landfill"));
            Assert.IsTrue(ContestedProjects.Consent("service:garbage.landfill", () => { asked = true; return Landfill("build"); }, out Proposal p));
            Assert.IsNull(p);
            Assert.IsFalse(asked, "no proposal is made");
        }

        [Test]
        public void ALandfillGoesToConsultationAndTheVoteWithItsCommand()
        {
            PoliticsWorld w = Running(new SimpleRules());
            object command = "build the landfill";
            Assert.IsTrue(ContestedProjects.Listed("service:garbage.landfill"));
            Assert.IsFalse(ContestedProjects.Consent("service:garbage.landfill", () => Landfill(command), out Proposal p), "not built yet");
            Assert.IsNotNull(p);
            Assert.AreEqual(Decisions.ContestedProject, p.Kind);
            Assert.IsTrue(p.Contested);
            Assert.AreEqual(ProposalStage.Consultation, p.Stage, "SimpleRules: 30 days of consultation, then the assembly");
            Assert.AreEqual("assembly", p.Rule.BodyId);
            Assert.AreSame(command, p.Payload, "carried out once enacted");
            Assert.AreEqual(800_000_000, p.CostCents);
            Assert.IsTrue(p.HasLocation);
            Assert.AreEqual(1_200, p.Location.X);
            Assert.AreEqual(-300, p.Location.Z);
            Assert.AreEqual(1_000, p.RadiusM);
            Assert.Less(p.LocalImpactBp[(int)Topic.Pollution], 0, "the neighbours lose clean air");
            Assert.Greater(p.CityImpactBp[(int)Topic.Services], 0, "the town gets its waste taken");
            StringAssert.Contains("Landfill", p.Title.ToString());
            Assert.That(w.Proposals, Has.Member(p));
        }

        [Test]
        public void ProjectsOffTheListAreBuiltAtOnce()
        {
            Running(new SimpleRules());
            bool asked = false;
            Assert.IsTrue(ContestedProjects.Consent("service:parks.small", () => { asked = true; return Landfill("park"); }, out Proposal p));
            Assert.IsNull(p);
            Assert.IsFalse(asked);
        }

        [Test]
        public void TheRulesetDecidesWhatIsContested()
        {
            var rules = new SimpleRules { ContestedProjects = new[] { "utility:power.*" } };
            Running(rules);
            Assert.IsTrue(ContestedProjects.Listed("utility:power.solar"));
            Assert.IsFalse(ContestedProjects.Listed("service:garbage.landfill"), "the ruleset left the landfill out");

            rules.ContestedProjects = Array.Empty<string>();
            Assert.IsFalse(ContestedProjects.Listed("utility:power.coal"), "an empty list: nothing is contested");
        }

        [Test]
        public void AContestedProjectLeftToTheMayorIsApprovedAtOnce()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.ContestedProject] = ApprovalRule.MayorAlone;
            Running(rules);
            Assert.IsTrue(ContestedProjects.Consent("service:garbage.landfill", () => Landfill("now"), out Proposal p));
            Assert.AreEqual(ProposalStage.Enacted, p.Stage);
        }

        [Test]
        public void TheSidesFollowWhatTheProjectIs()
        {
            ContestedProjects.Profile("utility:power.nuclear", out Ideology nuclear, out int[] nuclearCity, out int[] nuclearLocal);
            Assert.Less(nuclearLocal[(int)Topic.Safety], 0);
            Assert.Greater(nuclearCity[(int)Topic.Services], 0);
            Assert.Greater(nuclear.Growth, 0);

            ContestedProjects.Profile("utility:power.coal", out Ideology coal, out _, out int[] coalLocal);
            Assert.Less(coalLocal[(int)Topic.Pollution], nuclearLocal[(int)Topic.Pollution], "coal is dirtier next door");
            Assert.Less(coal.Environment, 0);

            ContestedProjects.Profile("utility:sewage.treatment_large", out _, out int[] sewageCity, out int[] sewageLocal);
            Assert.Greater(sewageCity[(int)Topic.Pollution], 0, "cleaner rivers for the town");
            Assert.Less(sewageLocal[(int)Topic.Pollution], 0, "the smell next door");

            ContestedProjects.Profile("mod:something", out _, out int[] otherCity, out int[] otherLocal);
            Assert.AreEqual(Topics.Count, otherCity.Length);
            Assert.Less(otherLocal[(int)Topic.Pollution], 0);
        }
    }
}
