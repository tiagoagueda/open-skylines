using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Politics;

namespace OpenSquare.Tests
{
    /// <summary>The politics model on its own: parties, opinion, proposals, elections, promises and scandals.</summary>
    public class PoliticsModelTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        sealed class Taxes : ICityReadings
        {
            public readonly Dictionary<string, int> Rates = new Dictionary<string, int>();
            public long Debt;
            public int Unemployment = 700;
            public long MoneyCents => 0;
            public long DebtCents => Debt;
            public int UnemploymentRateBp => Unemployment;
            public int TaxRateBp(string taxId) => Rates.TryGetValue(taxId, out int r) ? r : 40;
        }

        static PoliticsWorld World(out Taxes city, int households = 600, uint seed = 3, SimpleRules rules = null, Ideology? player = null)
        {
            city = new Taxes();
            var services = new PoliticsServices
            {
                Voters = new StubVoters { Count = () => households, Seed = seed },
                City = city,
            };
            var w = new PoliticsWorld(rules ?? new SimpleRules(), services, seed, Start, new PoliticsSetup { PlayerIdeology = player });
            w.StepDay(Start);
            return w;
        }

        static long DayMs(long day) => day * GameCalendar.MsPerDay;

        static void RunDays(PoliticsWorld w, int days)
        {
            for (int i = 0; i < days; i++)
            {
                w.StepDay(DayMs(w.Day + 1));
            }
        }

        static void RunUntil(PoliticsWorld w, long day)
        {
            while (w.Day < day) w.StepDay(DayMs(w.Day + 1));
        }

        /// <summary>Gives the player's party every seat's worth of partners, so its votes pass.</summary>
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

        [Test]
        public void PartiesAreGeneratedTheSameWayFromTheSameSeed()
        {
            List<Party> a = PartyGenerator.Generate(42, 5);
            List<Party> b = PartyGenerator.Generate(42, 5);
            Assert.AreEqual(5, a.Count);
            Assert.IsTrue(a[0].IsPlayer);
            Assert.IsFalse(a.Skip(1).Any(p => p.IsPlayer));
            CollectionAssert.AreEqual(a.Select(p => p.Name), b.Select(p => p.Name));
            CollectionAssert.AreEqual(a.Select(p => p.Ideology), b.Select(p => p.Ideology));
            Assert.AreEqual(5, a.Select(p => p.Name).Distinct().Count(), "every party has its own name");
            Assert.AreEqual(5, a.Select(p => p.Colour).Distinct().Count(), "every party has its own colour");
            Assert.IsTrue(a.All(p => p.ShortName.Length >= 2));

            // Spread out: no two parties stand on top of each other.
            for (int i = 0; i < a.Count; i++)
                for (int j = i + 1; j < a.Count; j++)
                    Assert.Greater(a[i].Ideology.DistanceTo(a[j].Ideology), 60);
        }

        [Test]
        public void ThePlayerStartsAsMayorOfAFullAssembly()
        {
            PoliticsWorld w = World(out _);
            Assert.IsTrue(w.PlayerIsMayor);
            Assert.AreEqual(21, w.TotalSeats("assembly"));
            Assert.Greater(w.SeatsIn("assembly")[0], 0);
            Assert.AreEqual(w.SeatsIn("assembly").Max(), w.SeatsIn("assembly")[0], "the player's party is the largest");
            Assert.Greater(w.Electorate.Electors, 0);
        }

        [Test]
        public void OpinionFollowsLivedExperience()
        {
            var good = new VoterHousehold { Electors = 2, CommuteMinutes = 15, HousingCostShareBp = 2_000, ServiceAccessBp = 8_000, MonthlyIncomeCents = 300_000, LocalTaxCents = 3_000 };
            VoterHousehold bad = good;
            bad.CommuteMinutes = 85;
            bad.HousingCostShareBp = 5_500;
            bad.PollutionBp = 6_000;
            bad.CrimeBp = 4_000;
            bad.Unemployed = 2;
            foreach (Topic t in Topics.All)
            {
                Assert.GreaterOrEqual(Electorate.Target(t, good), Electorate.Target(t, bad), t.ToString());
            }

            Assert.Greater(Electorate.Target(Topic.Commute, good), 7_000);
            Assert.Less(Electorate.Target(Topic.Commute, bad), 2_000);
        }

        [Test]
        public void TheSameSeedGivesTheSameYear()
        {
            PoliticsWorld a = World(out _, seed: 9), b = World(out _, seed: 9);
            RunDays(a, 200);
            RunDays(b, 200);
            Assert.AreEqual(a.ApprovalBp, b.ApprovalBp);
            for (int i = 0; i < a.Parties.Count; i++)
            {
                Assert.AreEqual(a.PollBp(i), b.PollBp(i));
                Assert.AreEqual(a.Parties[i].FundsCents, b.Parties[i].FundsCents);
            }

            CollectionAssert.AreEqual(a.News.Items.Select(n => n.Text()), b.News.Items.Select(n => n.Text()));
            Assert.That(a.ApprovalBp, Is.InRange(1, 9_999));
        }

        [Test]
        public void TheMayorsOwnDecisionsAreEnactedAtOnce()
        {
            PoliticsWorld w = World(out _);
            Assert.IsTrue(PoliticsSessionGate(w, new ProposalRequest { Kind = Decisions.ServiceLevel, Title = "More buses", SponsorParty = w.PlayerPartyId }));
            Proposal p = w.Proposals.Last();
            Assert.AreEqual(ProposalStage.Enacted, p.Stage);
        }

        static bool PoliticsSessionGate(PoliticsWorld w, ProposalRequest r) => w.Submit(r).Stage == ProposalStage.Enacted;

        [Test]
        public void ATaxChangeGoesToTheAssemblyAndPassesWithACoalition()
        {
            PoliticsWorld w = World(out _);
            GoverningMajority(w);
            Assert.IsTrue(w.CoalitionHasMajority);
            var enacted = new List<Proposal>();
            w.Enacted += enacted.Add;
            Proposal p = w.Submit(new ProposalRequest
            {
                Kind = Decisions.TaxRate, Title = "Cut property tax", SponsorParty = w.PlayerPartyId,
                Effect = new ProposalEffect { Kind = Decisions.TaxRate, Target = "property_residential", Value = 30 },
            });
            Assert.AreEqual(ProposalStage.AwaitingVote, p.Stage);
            RunDays(w, PoliticsWorld.VoteNoticeDays + 1);
            Assert.IsNotNull(p.Vote);
            Assert.AreEqual(Vote.For, p.Vote.ByParty[w.PlayerPartyId]);
            foreach (int partner in w.Coalition) Assert.AreEqual(Vote.For, p.Vote.ByParty[partner], "coalition partners back the mayor");
            Assert.IsTrue(p.Vote.Passed);
            Assert.AreEqual(ProposalStage.Enacted, p.Stage);
            CollectionAssert.Contains(enacted, p);
            Assert.AreEqual(w.TotalSeats("assembly"), p.Vote.For + p.Vote.Against + p.Vote.Abstain);
        }

        /// <summary>SimpleRules with loans tiered by amount, as the default ruleset has them: the mayor up to 1 000 000, the assembly above.</summary>
        sealed class TieredLoans : IPoliticalRules
        {
            public readonly SimpleRules Inner = new SimpleRules();
            public string Id => Inner.Id;
            public IReadOnlyList<BodyView> Bodies => Inner.Bodies;
            public string MayorFrom => Inner.MayorFrom;
            public int MaxConsecutiveTerms => Inner.MaxConsecutiveTerms;
            public int TermYears => Inner.TermYears;
            public IReadOnlyList<TaxView> MunicipalTaxes => Inner.MunicipalTaxes;
            public IReadOnlyList<string> ContestedProjects => Inner.ContestedProjects;
            public CalendarDate NextElection(CalendarDate from, int gameStartYear) => Inner.NextElection(from, gameStartYear);
            public int SeatsFor(string bodyId, long electors) => Inner.SeatsFor(bodyId, electors);
            public int[] AllocateSeats(string bodyId, long[] votes, int seats, uint seed) => Inner.AllocateSeats(bodyId, votes, seats, seed);

            public ApprovalRule ApprovalFor(string kind, long cents) =>
                kind == Decisions.Loan && cents > 100_000_000 ? new ApprovalRule { By = Approver.Body, BodyId = "assembly" } : Inner.ApprovalFor(kind, cents);
        }

        [Test]
        public void ALoanIsDecidedByTheTierForItsAmount()
        {
            var rules = new TieredLoans();
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 } };
            var w = new PoliticsWorld(rules, services, 3, Start);
            w.StepDay(Start);
            PoliticsSession.Use(w);
            try
            {
                object small = "small loan";
                Assert.IsTrue(PoliticsSession.Gate(PlayerRequests.Loan(PoliticsSession.PlayerSponsor, 50_000_000, 20, small), out Proposal now),
                    "500 000 is the mayor's alone: taken at once");
                Assert.AreEqual(Decisions.Loan, now.Kind);
                Assert.AreEqual(ProposalStage.Enacted, now.Stage);

                object big = "big loan";
                Assert.IsFalse(PoliticsSession.Gate(PlayerRequests.Loan(PoliticsSession.PlayerSponsor, 500_000_000, 20, big), out Proposal vote),
                    "5 000 000 goes to the assembly");
                Assert.AreEqual(ProposalStage.AwaitingVote, vote.Stage);
                Assert.AreEqual("assembly", vote.Rule.BodyId);
                Assert.AreEqual(500_000_000, vote.CostCents, "the tier goes by the amount borrowed");
                Assert.AreSame(big, vote.Payload, "the command to carry out on enactment");
                Assert.AreEqual(Decisions.Loan, vote.Effect.Kind, "a saved game can still carry it out");
                Assert.AreEqual(500_000_000, vote.Effect.Value);
                Assert.AreEqual("20", vote.Effect.Target);
            }
            finally
            {
                PoliticsSession.Reset();
            }
        }

        [Test]
        public void FeesAndTransitLinesGoToTheVoteWhereTheRulesetSaysSo()
        {
            var rules = new SimpleRules();
            PoliticsWorld w = World(out _, rules: rules);
            ProposalRequest fee = PlayerRequests.Fee(w.PlayerPartyId, "waste", "Waste collection", 1_000, 1_500, "fee");
            ProposalRequest line = PlayerRequests.TransitLine(w.PlayerPartyId, 4, new MapPoint(100, 200), "line");
            Assert.AreEqual(ProposalStage.Enacted, w.Submit(fee).Stage, "without an approval entry the mayor decides");
            Assert.AreEqual(ProposalStage.Enacted, w.Submit(line).Stage);

            // As in Portugal: fees go to the assembleia, new lines to the câmara.
            rules.Approvals[Decisions.Fees] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            rules.Approvals[Decisions.TransitLine] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            GoverningMajority(w);
            var enacted = new List<Proposal>();
            w.Enacted += enacted.Add;
            Proposal f = w.Submit(fee), l = w.Submit(line);
            Assert.AreEqual(ProposalStage.AwaitingVote, f.Stage);
            Assert.AreEqual(ProposalStage.AwaitingVote, l.Stage);
            Assert.AreEqual(Decisions.Fees, f.Kind);
            Assert.AreEqual(Decisions.TransitLine, l.Kind);
            StringAssert.Contains("Waste collection", f.Title.ToString());
            Assert.AreEqual("waste", f.Effect.Target);
            Assert.AreEqual(1_500, f.Effect.Value);
            Assert.IsNull(l.Effect.Kind, "a line is carried out from its command only");
            Assert.IsTrue(l.HasLocation);

            RunDays(w, PoliticsWorld.VoteNoticeDays + 1);
            Assert.AreEqual(ProposalStage.Enacted, f.Stage);
            Assert.AreEqual(ProposalStage.Enacted, l.Stage);
            CollectionAssert.AreEquivalent(new object[] { "fee", "line" }, enacted.Select(p => p.Payload));
        }

        [Test]
        public void ALandUsePlanChangeGoesToConsultationWhereTheRulesetSaysSo()
        {
            var rules = new SimpleRules();
            PoliticsWorld w = World(out _, rules: rules);
            var city = new int[Topics.Count];
            city[(int)Topic.Jobs] = 1_000;
            ProposalRequest Request(object payload) => PlayerRequests.LandUsePlanChange(w.PlayerPartyId, "Heavy industry", 2.56, new MapPoint(300, -40), 120,
                new Ideology(0, -40, 40, 0), city, null, contested: true, payload);

            rules.Approvals.Remove(Decisions.LandUsePlanChange);
            Assert.AreEqual(ProposalStage.Enacted, w.Submit(Request("now")).Stage, "without an approval entry the mayor decides");

            // As in Portugal: a PDM change has a public discussion, then the assembleia votes.
            rules.Approvals[Decisions.LandUsePlanChange] = new ApprovalRule { By = Approver.Body, BodyId = "assembly", ConsultationDays = 30 };
            Proposal p = w.Submit(Request("stroke"));
            Assert.AreEqual(Decisions.LandUsePlanChange, p.Kind);
            Assert.AreEqual(ProposalStage.Consultation, p.Stage);
            Assert.IsTrue(p.HasLocation);
            Assert.AreEqual(new MapPoint(300, -40), p.Location);
            Assert.AreEqual(120, p.RadiusM);
            Assert.AreEqual("stroke", p.Payload, "the command to carry out on enactment");
            Assert.IsNull(p.Effect.Kind, "a plan change is carried out from its command only");
            StringAssert.Contains("Heavy industry", p.Title.ToString());
            StringAssert.Contains("2.6", p.Title.ToString().Replace(',', '.'));
            Assert.IsTrue(Decisions.Challengeable(p.Kind), "courts can hear a challenge against a plan change");

            Proposal undo = w.Submit(PlayerRequests.LandUsePlanChange(w.PlayerPartyId, null, 0.01, new MapPoint(0, 0), 20, default, null, null, false, "undo"));
            Assert.AreEqual(Decisions.LandUsePlanChange, undo.Kind, "putting the plan back is a plan change too");
            StringAssert.Contains("0.1", undo.Title.ToString().Replace(',', '.'), "a tiny area still reads as an area");
        }

        [Test]
        public void InGodModeTheStatesSayOnALoanIsThePlayers()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.Loan] = new ApprovalRule { By = Approver.State };
            PoliticsWorld w = World(out _, rules: rules);
            Assert.AreNotEqual(ProposalStage.Enacted, w.Submit(PlayerRequests.Loan(w.PlayerPartyId, 10_000, 5, null)).Stage, "the state decides");
            w.PlayerActsAsState = true;
            Assert.AreEqual(ProposalStage.Enacted, w.Submit(PlayerRequests.Loan(w.PlayerPartyId, 10_000, 5, null)).Stage, "god mode: the player is the state");
        }

        [Test]
        public void InGodModeThePlayerDecidesWhatTheStateDecides()
        {
            // Issue #329 (state.oversight): another party's proposal that the state decides.
            var rules = new SimpleRules();
            rules.Approvals[Decisions.Merger] = new ApprovalRule { By = Approver.State };
            PoliticsWorld w = World(out _, rules: rules);
            int ai = w.Parties.First(p => !p.IsPlayer).Id;
            Proposal p = w.Submit(new ProposalRequest { Kind = Decisions.Merger, Title = "Merge with the next town", SponsorParty = ai });
            Assert.AreEqual(ProposalStage.AwaitingDecision, p.Stage, "waiting for the state");
            Assert.IsFalse(w.DecideAsState(p.Id, false), "outside god mode the game's state decides");

            w.PlayerActsAsState = true;
            Assert.IsFalse(w.DecideAsMayor(p.Id, false), "not the mayor's to decide");
            Assert.IsTrue(w.DecideAsState(p.Id, false));
            Assert.AreEqual(ProposalStage.Rejected, p.Stage);
            Assert.IsFalse(w.DecideAsState(p.Id, true), "decided already");
        }

        [Test]
        public void InGodModeThePlayerGivesTheStatesOpinion()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.LandUsePlanChange] = new ApprovalRule { By = Approver.Mayor, StateOpinion = true };
            PoliticsWorld w = World(out _, rules: rules);
            Proposal p = w.Submit(new ProposalRequest { Kind = Decisions.LandUsePlanChange, Title = "Rezone the riverside", SponsorParty = w.PlayerPartyId });
            Assert.AreEqual(ProposalStage.StateOpinion, p.Stage);
            Assert.IsFalse(w.GiveStateOpinion(p.Id, false), "outside god mode the game's state gives it");

            w.PlayerActsAsState = true;
            Assert.IsTrue(w.GiveStateOpinion(p.Id, false));
            Assert.AreEqual(-1, p.StateOpinion, "the state objects");
            Assert.AreNotEqual(ProposalStage.StateOpinion, p.Stage, "the proposal moves on");
            Assert.IsFalse(w.GiveStateOpinion(p.Id, true), "given already");
        }

        [Test]
        public void WithoutPoliticsEverythingGoesAhead()
        {
            PoliticsSession.Reset();
            Assert.IsTrue(PoliticsSession.Gate(PlayerRequests.Loan(PoliticsSession.PlayerSponsor, 900_000_000, 30, null), out Proposal p));
            Assert.IsNull(p);
        }

        [Test]
        public void MajoritiesFollowTheRuleset()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.Annexation] = new ApprovalRule { By = Approver.Body, BodyId = "assembly", Majority = VoteMajority.TwoThirds };
            PoliticsWorld w = World(out _, rules: rules);
            Proposal p = w.Submit(new ProposalRequest { Kind = Decisions.Annexation, Title = "Annex the valley", SponsorParty = w.PlayerPartyId });
            RunDays(w, PoliticsWorld.VoteNoticeDays + 1);
            VoteRecord v = p.Vote;
            Assert.IsNotNull(v);
            Assert.AreEqual(v.For > 0 && v.For * 3 >= (v.For + v.Against) * 2, v.Passed);
        }

        [Test]
        public void NeighboursOpposeALandfillMoreThanTheRestOfTown()
        {
            PoliticsWorld w = World(out _, households: 1_500);
            var site = new MapPoint(2_000, 2_000);
            var local = new int[Topics.Count];
            local[(int)Topic.Pollution] = -8_000;
            local[(int)Topic.Noise] = -4_000;
            var p = new Proposal { HasLocation = true, Location = site, RadiusM = 800, Kind = Decisions.ContestedProject };
            local.CopyTo(p.LocalImpactBp, 0);
            long nearAgainst = 0, near = 0, farAgainst = 0, far = 0;
            for (int i = 0; i < w.Electorate.Voters.Count; i++)
            {
                VoterHousehold v = w.Electorate.Voters[i];
                int s = Electorate.Stance(w.Electorate.Opinions[i], v, p);
                bool isNear = v.Home.DistanceTo(site) < 400;
                if (isNear) { near++; if (s < -1_500) nearAgainst++; }
                else if (v.Home.DistanceTo(site) > 1_000) { far++; if (s < -1_500) farAgainst++; }
            }

            Assert.Greater(near, 0);
            Assert.Greater(nearAgainst * 10_000 / near, farAgainst * 10_000 / far + 3_000);
        }

        [Test]
        public void AContestedProjectGoesThroughConsultationPetitionsAndMaybeCourt()
        {
            PoliticsWorld w = World(out _, households: 2_000);
            GoverningMajority(w);
            var local = new int[Topics.Count];
            local[(int)Topic.Pollution] = -9_000;
            local[(int)Topic.Noise] = -6_000;
            Proposal p = w.Submit(new ProposalRequest
            {
                Kind = Decisions.ContestedProject, Title = "Landfill", SponsorParty = w.PlayerPartyId,
                HasLocation = true, Location = new MapPoint(2_000, 2_000), RadiusM = 1_200, LocalImpactBp = local,
                Stance = new Ideology(0, -60, 30, 0),
            });
            Assert.AreEqual(ProposalStage.Consultation, p.Stage);
            Assert.AreEqual(w.Day + 30, p.StageEndsDay);
            RunDays(w, 10);
            Assert.Greater(p.LocalOppositionBp, 3_000, "neighbours are against it");
            Assert.IsNotNull(p.Petition, "they start a petition");
            Assert.Greater(p.Petition.Signatures, 0);
            Assert.IsTrue(w.News.Items.Any(n => n.Kind == NewsKind.Petition));

            RunDays(w, 900);
            Assert.IsTrue(p.Settled, p.Stage.ToString());
            Assert.IsNotNull(p.Vote);
            if (p.Stage == ProposalStage.StruckDown || p.DelayDays > 100)
            {
                Assert.IsTrue(w.News.Items.Any(n => n.Kind == NewsKind.Court));
            }
        }

        [Test]
        public void TheMayorCanCallAReferendum()
        {
            PoliticsWorld w = World(out _);
            Proposal p = w.Submit(new ProposalRequest { Kind = Decisions.ContestedProject, Title = "Tower by the river", SponsorParty = w.PlayerPartyId, Stance = new Ideology(0, 0, 50, 0) });
            Assert.IsTrue(w.CallReferendum(p.Id));
            RunDays(w, 30);
            Assert.AreEqual(ProposalStage.Referendum, p.Stage);
            RunDays(w, PoliticsWorld.ReferendumDays + 1);
            Assert.IsNotNull(p.Vote);
            Assert.IsTrue(p.Vote.Referendum);
            Assert.Greater(p.Vote.For + p.Vote.Against, 0);
            Assert.AreEqual(p.Vote.Total, p.Vote.For + p.Vote.Against + p.Vote.Abstain);
        }

        [Test]
        public void AReferendumSaysWhatMovedItsVoters()
        {
            var rules = new SimpleRules();
            PoliticsWorld w = World(out _, rules: rules);
            var request = new ProposalRequest
            {
                Kind = Decisions.ContestedProject, Title = "Incinerator by the river", SponsorParty = w.PlayerPartyId, Stance = new Ideology(0, 0, 0, 0),
                HasLocation = true, Location = new MapPoint(0, 0), RadiusM = 100_000,
                CityImpactBp = new int[Topics.Count], LocalImpactBp = new int[Topics.Count],
            };
            request.CityImpactBp[(int)Topic.Pollution] = -8_000;
            request.LocalImpactBp[(int)Topic.Noise] = -6_000;
            Proposal p = w.Submit(request);
            Assert.IsTrue(w.CallReferendum(p.Id));
            // A petition against it may hold the consultation up first.
            for (int day = 0; day < 400 && p.Vote == null; day++) RunDays(w, 1);
            Assert.IsNotNull(p.Vote, "voted on within 400 days");
            Assert.IsTrue(p.Vote.Referendum);
            Assert.IsFalse(p.Vote.Passed, "everyone near it and the whole town are against it");

            ReferendumReasons r = p.Vote.Reasons;
            Assert.IsNotNull(r);
            Assert.Less(r.Town, 0);
            Assert.Less(r.Street, 0);
            Assert.That(r.Topic, Is.EqualTo((int)Topic.Pollution).Or.EqualTo((int)Topic.Noise));
            Assert.AreEqual(p.Vote.For + p.Vote.Against, r.NearVoted, "the whole town lives within its reach");
            Assert.AreEqual(p.Vote.For, r.NearFor);
            StringAssert.StartsWith("What weighed most: ", ReferendumExplanation.Why(p.Vote));
            Assert.IsNotNull(ReferendumExplanation.Near(p.Vote));

            // Saved with it (version 9); a body's vote has none.
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 }, City = new Taxes() };
            using var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(Save(w)));
            ReferendumReasons back = PoliticsWorld.Read(reader, rules, services).Proposal(p.Id).Vote.Reasons;
            Assert.AreEqual(r.Views, back.Views);
            Assert.AreEqual(r.Town, back.Town);
            Assert.AreEqual(r.Street, back.Street);
            Assert.AreEqual(r.Topic, back.Topic);
            Assert.AreEqual(r.NearVoted, back.NearVoted);
            Assert.AreEqual(r.NearFor, back.NearFor);
            Assert.IsNull(ReferendumExplanation.Why(new VoteRecord()));
        }

        [Test]
        public void ElectionsAreHeldOnTimeAndFillTheSeats()
        {
            PoliticsWorld w = World(out _);
            long election = w.NextElectionDay;
            GameCalendar.CivilFromDays(election, out int y, out int m, out int d);
            Assert.AreEqual(2030, y);
            var held = new List<ElectionResult>();
            w.ElectionHeld += held.Add;
            RunUntil(w, election);
            Assert.AreEqual(1, held.Count);
            ElectionResult r = held[0];
            Assert.AreEqual(election, r.Day);
            Assert.AreEqual(21, r.Seats["assembly"].Sum());
            Assert.Greater(r.Turnout, w.Electorate.Electors / 3);
            Assert.LessOrEqual(r.Turnout, w.Electorate.Electors);
            Assert.AreEqual(r.MayorParty, w.MayorPartyId);
            Assert.Greater(w.NextElectionDay, election + 4 * 365 - 10);
            Assert.IsTrue(w.Coalition.Contains(w.MayorPartyId));
        }

        [Test]
        public void LosingIsNotGameOverAndTheAiMayorGovernsByItsLine()
        {
            // The player's party stands far from everyone and has lost all trust.
            PoliticsWorld w = World(out Taxes city, player: new Ideology(100, -100, 100, -100));
            w.PlayerParty.TrustBp = 500;
            RunUntil(w, w.NextElectionDay);
            Assert.IsFalse(w.PlayerIsMayor, "the player lost");
            Assert.IsTrue(w.News.Items.Any(n => n.Headline.Contains("opposition")));

            // In January the AI mayor moves taxes towards its party's line, through the assembly.
            GameCalendar.CivilFromDays(w.Day, out int y, out _, out _);
            RunUntil(w, GameCalendar.DaysFromCivil(y + 1, 1, 2));
            Party mayor = w.MayorParty;
            bool wantsChange = mayor.Ideology.Economy != 0;
            if (wantsChange)
            {
                Assert.IsTrue(w.Proposals.Any(p => p.SponsorParty == mayor.Id && p.Effect.Kind == Decisions.TaxRate));
            }

            Assert.IsTrue(w.MayorAgenda.Any(a => a.StartsWith("stance:economy:")));

            // In opposition the player can still table motions.
            Proposal motion = w.Submit(new ProposalRequest { Kind = Decisions.TaxRate, Title = "Cut property tax", SponsorParty = w.PlayerPartyId });
            Assert.AreEqual(ProposalStage.AwaitingVote, motion.Stage);
            Proposal mayorOnly = w.Submit(new ProposalRequest { Kind = Decisions.ServiceLevel, Title = "More buses", SponsorParty = w.PlayerPartyId });
            Assert.AreEqual(ProposalStage.AwaitingDecision, mayorOnly.Stage, "the player cannot decide alone in opposition");
        }

        [Test]
        public void BrokenPromisesCostTrustAndKeptOnesEarnIt()
        {
            PoliticsWorld w = World(out Taxes city);
            RunUntil(w, w.CampaignStartDay);
            Assert.IsTrue(w.InCampaign);
            PromiseSpec freeze = w.PromiseOptions().First(s => s.Kind == PromiseKind.FreezeTax);
            PromiseSpec park = w.PromiseOptions().First(s => s.Kind == PromiseKind.Build && s.Target == "park");
            Assert.IsTrue(w.MakePromise(freeze, out _));
            Assert.IsTrue(w.MakePromise(park, out _));
            Assert.IsFalse(w.MakePromise(freeze, out _), "no promising twice");
            Assert.IsTrue(w.SetCampaignSpending(w.PlayerParty.FundsCents / 2));
            Assert.Greater(w.CampaignReachBp(w.PlayerParty), 3_000);

            // Force a win so the promises are tested.
            foreach (Party p in w.Parties) p.TrustBp = p.IsPlayer ? 9_000 : 1_000;
            RunUntil(w, w.NextElectionDay);
            Assume.That(w.PlayerIsMayor, "the player won");
            int trust = w.PlayerParty.TrustBp;

            w.ReportBuilt("park");
            RunDays(w, 1);
            Assert.AreEqual(PromiseStatus.Kept, w.Promises.First(p => p.Spec.Equals(park)).Status);
            Assert.Greater(w.PlayerParty.TrustBp, trust);

            trust = w.PlayerParty.TrustBp;
            city.Rates[freeze.Target] = 999;
            RunDays(w, 1);
            Assert.AreEqual(PromiseStatus.Broken, w.Promises.First(p => p.Spec.Equals(freeze)).Status);
            Assert.Less(w.PlayerParty.TrustBp, trust);
            Assert.IsTrue(w.News.Items.Any(n => n.Kind == NewsKind.Scandal && n.Text().Contains("broken")));
        }

        [Test]
        public void ScandalsComeOnlyFromRealFailures()
        {
            PoliticsWorld w = World(out _);
            int trust = w.MayorParty.TrustBp;
            w.ReportFailure(FailureKind.CostOverrun, "the bridge", 1_000_000, 1_100_000);
            Assert.AreEqual(trust, w.MayorParty.TrustBp, "a 10 % overrun is not a scandal");
            Assert.AreEqual(0, w.Scandals);

            w.ReportFailure(FailureKind.CostOverrun, "the bridge", 1_000_000, 1_800_000);
            Assert.Less(w.MayorParty.TrustBp, trust);
            Assert.AreEqual(1, w.Scandals);
            Assert.IsTrue(w.News.Items.Any(n => n.Kind == NewsKind.Scandal && n.Sentiment < 0));
        }

        [Test]
        public void ACloseKindredPartyJoinsACoalitionForItsGoal()
        {
            PoliticsWorld w = World(out _);
            Party nearest = w.Parties.Where(p => !p.IsPlayer).OrderBy(p => p.Ideology.DistanceTo(w.PlayerParty.Ideology)).First();
            Party farthest = w.Parties.Where(p => !p.IsPlayer).OrderBy(p => p.Ideology.DistanceTo(w.PlayerParty.Ideology)).Last();
            bool joined = w.ProposeCoalition(nearest.Id, out _);
            if (joined)
            {
                Assert.IsTrue(w.Coalition.Contains(nearest.Id));
                Assert.IsTrue(w.Promises.Any(p => p.CoalitionTerm && p.WithParty == nearest.Id), "its price is a coalition term");
            }

            if (farthest.Ideology.DistanceTo(w.PlayerParty.Ideology) > 450)
            {
                Assert.IsFalse(w.ProposeCoalition(farthest.Id, out string reason));
                Assert.IsNotNull(reason);
            }

            Assert.IsTrue(!joined || w.EndCoalition(nearest.Id));
        }

        [Test]
        public void ThePlayersPartyVotesAsTheyChoose()
        {
            PoliticsWorld w = World(out _);
            int ai = w.Parties.First(p => !p.IsPlayer).Id;
            Proposal p = w.Submit(new ProposalRequest { Kind = Decisions.TaxRate, Title = "Raise property tax", SponsorParty = ai, Stance = new Ideology(-50, 0, 0, 0) });
            Assert.IsTrue(w.SetPlayerVote(p.Id, Vote.Against));
            RunDays(w, PoliticsWorld.VoteNoticeDays + 1);
            Assert.AreEqual(Vote.Against, p.Vote.ByParty[w.PlayerPartyId]);
            Assert.AreEqual(Vote.For, p.Vote.ByParty[ai], "a party backs its own motion");
        }

        [Test]
        public void CheatsLetThePlayerKeepTheOfficeAndActAsTheState()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.Merger] = new ApprovalRule { By = Approver.State };
            PoliticsWorld w = World(out _, rules: rules, player: new Ideology(100, -100, 100, -100));
            w.PlayerKeepsOffice = true;
            w.PlayerActsAsState = true;
            w.PlayerParty.TrustBp = 500;
            Assert.AreEqual(ProposalStage.Enacted, w.Submit(new ProposalRequest { Kind = Decisions.Merger, Title = "Merge with the next town", SponsorParty = w.PlayerPartyId }).Stage);
            RunUntil(w, w.NextElectionDay);
            Assert.IsTrue(w.PlayerIsMayor);
        }

        static byte[] Save(PoliticsWorld w)
        {
            using var stream = new System.IO.MemoryStream();
            using (var o = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, true)) w.Write(o);
            return stream.ToArray();
        }

        [Test]
        public void ASavedGamePlaysOnExactlyLikeTheOriginal()
        {
            PoliticsWorld a = World(out _, households: 500, seed: 21);
            GoverningMajority(a);
            var local = new int[Topics.Count];
            local[(int)Topic.Pollution] = -9_000;
            a.Submit(new ProposalRequest
            {
                Kind = Decisions.ContestedProject, Title = "Landfill at {0}", TitleArgs = new object[] { "the quarry" }, SponsorParty = a.PlayerPartyId,
                HasLocation = true, Location = new MapPoint(2_000, 2_000), RadiusM = 1_200, LocalImpactBp = local,
            });
            a.Submit(new ProposalRequest { Kind = Decisions.TaxRate, Title = "Cut {0}", TitleArgs = new object[] { "tax" }, SponsorParty = a.PlayerPartyId,
                Effect = new ProposalEffect { Kind = Decisions.TaxRate, Target = "property_residential", Value = 30 } });
            RunDays(a, 300);
            a.ReportFailure(FailureKind.Delay, new LocalText("the bridge over {0}", "the river"), 100, 300);

            byte[] saved = Save(a);
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 500, Seed = 21 }, City = new Taxes() };
            PoliticsWorld b;
            using (var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(saved)))
            {
                b = PoliticsWorld.Read(reader, new SimpleRules(), services);
            }

            CollectionAssert.AreEqual(saved, Save(b), "a loaded game saves to the same bytes");
            Assert.AreEqual(a.Proposals.Count, b.Proposals.Count);
            Assert.AreEqual(a.Proposals[0].Title.ToString(), b.Proposals[0].Title.ToString());

            // Both play on through an election and stay identical.
            RunUntil(a, a.NextElectionDay + 30);
            RunUntil(b, b.NextElectionDay + 30);
            Assert.AreEqual(1, a.Elections.Count);
            CollectionAssert.AreEqual(Save(a), Save(b));
        }

        sealed class LinePayload : IProposalPayload
        {
            public int Stops;
            public string Name;
            public string PayloadId => "test.line";

            public void WritePayload(System.IO.BinaryWriter o)
            {
                o.Write(Stops);
                o.Write(Name);
            }

            public static object Read(System.IO.BinaryReader i) => new LinePayload { Stops = i.ReadInt32(), Name = i.ReadString() };
        }

        sealed class ModPayload : IProposalPayload
        {
            public string PayloadId => "test.removed_mod";
            public void WritePayload(System.IO.BinaryWriter o) => o.Write(7L);
            public static object Read(System.IO.BinaryReader i) => i.ReadInt64() == 7L ? new ModPayload() : null;
        }

        [Test]
        public void OpenProposalsKeepTheirPayloadsAndAnUnknownOneFallsBackToItsEffect()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.TransitLine] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            rules.Approvals[Decisions.Fees] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            PoliticsWorld a = World(out _, rules: rules);
            GoverningMajority(a);
            Proposal line = a.Submit(PlayerRequests.TransitLine(a.PlayerPartyId, 3, new MapPoint(100, 200), new LinePayload { Stops = 3, Name = "Harbour" }));
            Proposal fee = a.Submit(PlayerRequests.Fee(a.PlayerPartyId, "waste", "Waste collection", 1_000, 1_500, new ModPayload()));
            Proposal plain = a.Submit(PlayerRequests.Fee(a.PlayerPartyId, "water", "Water", 1_000, 1_200, "not savable"));
            Assert.AreEqual(ProposalStage.AwaitingVote, line.Stage);
            byte[] saved = Save(a);
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 }, City = new Taxes() };

            PoliticsWorld Load(byte[] bytes, int version = PoliticsWorld.SaveVersion)
            {
                using var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(bytes));
                return PoliticsWorld.Read(reader, rules, services, version);
            }

            // With every reader there, a loaded game saves to the same bytes.
            using (ProposalPayloads.Register("test.line", LinePayload.Read))
            using (ProposalPayloads.Register("test.removed_mod", ModPayload.Read))
            {
                CollectionAssert.AreEqual(saved, Save(Load(saved)));
            }

            // The mod that made the fee's payload is gone: it loads as null, with a warning, and its effect stays.
            PoliticsWorld b;
            using (ProposalPayloads.Register("test.line", LinePayload.Read))
            {
                b = Load(saved);
            }

            var kept = b.Proposal(line.Id).Payload as LinePayload;
            Assert.IsNotNull(kept, "the line's command comes back");
            Assert.AreEqual(3, kept.Stops);
            Assert.AreEqual("Harbour", kept.Name);
            Proposal lostFee = b.Proposal(fee.Id);
            Assert.IsNull(lostFee.Payload);
            Assert.AreEqual(Decisions.Fees, lostFee.Effect.Kind, "carried out from its effect instead");
            Assert.AreEqual("waste", lostFee.Effect.Target);
            Assert.AreEqual(1_500, lostFee.Effect.Value);
            Assert.IsNull(b.Proposal(plain.Id).Payload, "a payload that is not an IProposalPayload is not saved");
            Assert.AreEqual(1, b.LoadWarnings.Count);
            StringAssert.Contains("test.removed_mod", b.LoadWarnings[0]);

            // Approved after the load: enacted with the command that was saved.
            var enacted = new List<Proposal>();
            b.Enacted += enacted.Add;
            RunDays(b, PoliticsWorld.VoteNoticeDays + 1);
            Assert.AreEqual(ProposalStage.Enacted, b.Proposal(line.Id).Stage);
            Assert.AreSame(kept, enacted.Single(p => p.Id == line.Id).Payload);

            // Settled proposals keep no payload. Older saves still open: version 3 (no opinions flag
            // at the end), 2 (no outages either) and 1 (no payloads either). Saves from before
            // version 4 drop the households' opinions (issue #314): what they load to is a current
            // save whose last byte, the opinions flag, is false. Version 5 adds the state's budget
            // and lobbying after the flag (issue #325): a version 4 save is a current one without it.
            // Version 6 adds the settled proposals' history at the very end (issue #560): a version 5 save is a current one without its count.
            // Version 7 then adds the state's projects and spending (issue #579): a version 6 save is a current one without that count.
            // Version 8 then adds the monthly polls and the votes' reasons (issues #755 and #763): a version 7 save is a current one without them.
            // Version 9 then adds what moved a referendum's voters (#829): a version 8 save is a current one without its count.
            // Version 10 then adds the state's works under way (#829): a version 9 save is a current one without its count.
            byte[] settled = Save(b);
            byte[] version9 = settled.Take(settled.Length - LobbyWorksBytes(b)).ToArray();
            CollectionAssert.AreEqual(settled, Save(Load(version9, 9)), "no works under way: an empty count");
            byte[] version8 = version9.Take(version9.Length - ReferendumBytes(b)).ToArray();
            CollectionAssert.AreEqual(settled, Save(Load(version8.Concat(new byte[4]).ToArray(), 9)), "no referendum: an empty count");
            byte[] version7 = version8.Take(version8.Length - PollAndReasonBytes(b)).ToArray();
            CollectionAssert.AreEqual(new byte[8], version7.Skip(version7.Length - 8).ToArray(), "nothing settled long enough for the history, no state projects");
            byte[] emptied = version7.Concat(new byte[16]).ToArray(); // what a version 7 save reads as: no polls, no reasons, no referendums, no works
            CollectionAssert.AreEqual(emptied, Save(Load(version7, 7)));
            byte[] version6 = version7.Take(version7.Length - 4).ToArray();
            CollectionAssert.AreEqual(emptied, Save(Load(version6, 6)));
            byte[] version5 = version6.Take(version6.Length - 4).ToArray();
            CollectionAssert.AreEqual(emptied, Save(Load(version5, 5)));
            byte[] version4 = version5.Take(version5.Length - LobbyBytes).ToArray();
            Assert.AreEqual(1, version4[version4.Length - 1], "version 4 ends with the opinions flag, true");
            byte[] forgotten = (byte[])version4.Clone();
            forgotten[forgotten.Length - 1] = 0;
            byte[] expected = Save(Load(forgotten, 4));
            byte[] version3 = version4.Take(version4.Length - 1).ToArray();
            CollectionAssert.AreEqual(expected, Save(Load(version3, 3)));
            byte[] version2 = version3.Take(version3.Length - OutageBytes).ToArray();
            CollectionAssert.AreEqual(new byte[4], version2.Skip(version2.Length - 4).ToArray(), "no payloads written once all are decided");
            CollectionAssert.AreEqual(expected, Save(Load(version2, 2)));
            byte[] version1 = version2.Take(version2.Length - 4).ToArray();
            CollectionAssert.AreEqual(expected, Save(Load(version1, 1)));
        }

        /// <summary>The version 10 block at the end of a save: each lobbying request whose works are under way (#829).</summary>
        static int LobbyWorksBytes(PoliticsWorld w) => 4 + w.Lobbies.Count(r => r.WorksUnderWay) * (4 + 8);

        /// <summary>The version 9 block at the end of a save: each referendum's reasons (#829).</summary>
        static int ReferendumBytes(PoliticsWorld w) =>
            4 + w.Proposals.Concat(w.SettledHistory).Count(p => p.Vote != null && p.Vote.Reasons != null) * (4 + 3 * 8 + 4 + 2 * 8);

        /// <summary>The version 8 blocks at the end of a save: each monthly poll, then each explained vote's reasons.</summary>
        static int PollAndReasonBytes(PoliticsWorld w) =>
            4 + w.TopicPolls.Count * (8 + 4 + 4 + Topics.Count * 4)
            + 4 + w.Proposals.Concat(w.SettledHistory).Where(p => p.Vote != null && p.Vote.Ballots.Length > 0).Sum(p => 4 + 4 + p.Vote.Ballots.Length * 22);

        [Test]
        public void OpinionByTopicIsPolledOnTheFirstDayThenMonthlyAndSaved()
        {
            PoliticsWorld w = World(out _);
            Assert.AreEqual(1, w.TopicPolls.Count, "the first day with electors");
            RunUntil(w, GameCalendar.DaysFromCivil(2026, 4, 15));
            Assert.AreEqual(4, w.TopicPolls.Count, "then the first of February, March and April");
            Assert.AreEqual(GameCalendar.DaysFromCivil(2026, 4, 1), w.TopicPolls[3].Day);
            RunUntil(w, GameCalendar.DaysFromCivil(2026, 5, 1));
            CollectionAssert.AreEqual(w.Electorate.TopicSatisfaction, w.TopicPolls.Last().SatisfactionBp);
            Assert.AreEqual(w.ApprovalBp, w.TopicPolls.Last().ApprovalBp);

            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 }, City = new Taxes() };
            using var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(Save(w)));
            PoliticsWorld loaded = PoliticsWorld.Read(reader, new SimpleRules(), services);
            CollectionAssert.AreEqual(w.TopicPolls.Select(t => t.Day), loaded.TopicPolls.Select(t => t.Day));
            CollectionAssert.AreEqual(w.TopicPolls.SelectMany(t => t.SatisfactionBp), loaded.TopicPolls.SelectMany(t => t.SatisfactionBp));
        }

        [Test]
        public void ATownWithNoElectorsHasNoPoll()
        {
            PoliticsWorld w = World(out _, households: 0);
            RunDays(w, 70);
            Assert.AreEqual(0, w.TopicPolls.Count);
        }

        [Test]
        public void TheEnvironmentLineIsTheAirAndTheNoiseTogether()
        {
            var poll = new TopicPoll();
            poll.SatisfactionBp[(int)Topic.Pollution] = 8_000;
            poll.SatisfactionBp[(int)Topic.Noise] = 4_000;
            poll.SatisfactionBp[(int)Topic.Commute] = 7_000;
            poll.SatisfactionBp[(int)Topic.Housing] = 3_000;
            poll.SatisfactionBp[(int)Topic.Safety] = 5_500;
            Assert.AreEqual(6_000, PollThemes.Value(poll, PollTheme.Environment));
            Assert.AreEqual(7_000, PollThemes.Value(poll, PollTheme.Traffic));
            Assert.AreEqual(3_000, PollThemes.Value(poll, PollTheme.Housing));
            Assert.AreEqual(5_500, PollThemes.Value(poll, PollTheme.Safety));
        }

        [Test]
        public void ACouncilVoteSaysWhoVotedHowAndWhyAndKeepsItThroughASave()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.TransitLine] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            PoliticsWorld w = World(out _, rules: rules);
            GoverningMajority(w);
            Proposal p = w.Submit(PlayerRequests.TransitLine(-1, 3, new MapPoint(100, 200), null));
            Assert.IsTrue(w.SetPlayerVote(p.Id, Vote.Against));
            RunDays(w, PoliticsWorld.VoteNoticeDays + 1);

            VoteRecord vote = p.Vote;
            Assert.IsNotNull(vote);
            Assert.AreEqual(w.Parties.Count, vote.Ballots.Length);
            Assert.AreEqual(vote.Total, vote.Ballots.Sum(x => (long)x.Seats));
            Assert.AreEqual(vote.For, Enumerable.Range(0, vote.Ballots.Length).Where(i => vote.ByParty[i] == Vote.For).Sum(i => (long)vote.Ballots[i].Seats));
            Assert.AreEqual(VoteBasis.PlayersChoice, vote.Ballots[w.PlayerPartyId].Basis);
            for (int i = 0; i < vote.Ballots.Length; i++)
            {
                PartyBallot ballot = vote.Ballots[i];
                Assert.IsNotEmpty(VoteExplanation.Why(ballot, vote.ByParty[i]));
                if (ballot.Basis != VoteBasis.Weighed) continue;
                Vote expected = ballot.Score > 30 ? Vote.For : ballot.Score < -30 ? Vote.Against : Vote.Abstain;
                Assert.AreEqual(expected, vote.ByParty[i], "the points shown are the ones that decided the vote");
                Assert.AreEqual(w.InCoalition(i) ? VoteLoyalty.Partner : VoteLoyalty.Opposition, ballot.Loyalty, "the mayor's proposal");
            }

            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 }, City = new Taxes() };
            byte[] saved = Save(w);
            using var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(saved));
            PoliticsWorld loaded = PoliticsWorld.Read(reader, rules, services);
            CollectionAssert.AreEqual(vote.Ballots, loaded.Proposal(p.Id).Vote.Ballots);
            CollectionAssert.AreEqual(saved, Save(loaded));
        }

        [Test]
        public void AReasonNamesWhatSpokeForTheVoteHeaviestFirst()
        {
            var ballot = new PartyBallot { Programme = -50, Voters = -20, Government = 120, Loyalty = VoteLoyalty.Partner };
            Assert.AreEqual("They govern with the mayor", VoteExplanation.Why(ballot, Vote.For), "only what spoke for it");
            Assert.AreEqual("It goes against their programme; more residents are against it than for", VoteExplanation.Why(ballot, Vote.Against));
            Assert.AreEqual("Not enough either way: they govern with the mayor; it goes against their programme", VoteExplanation.Why(ballot, Vote.Abstain));
            Assert.AreEqual("Nothing moved them either way", VoteExplanation.Why(default, Vote.Abstain));
            Assert.AreEqual("You chose this vote", VoteExplanation.Why(new PartyBallot { Basis = VoteBasis.PlayersChoice }, Vote.For));
        }

        [Test]
        public void PromisesShowTheirProgressAsGoals()
        {
            PoliticsWorld w = World(out Taxes city);
            w.PlayerKeepsOffice = true;
            RunUntil(w, w.CampaignStartDay);
            List<PromiseSpec> options = w.PromiseOptions();
            Assert.IsTrue(w.MakePromise(options.First(s => s.Kind == PromiseKind.Build && s.Target == PromiseTags.Park), out _));
            Assert.IsTrue(w.MakePromise(options.First(s => s.Kind == PromiseKind.CutTax), out _));
            Assert.IsTrue(w.MakePromise(options.First(s => s.Kind == PromiseKind.NoNewDebt), out _));
            List<Promise> open = w.OpenPlayerPromises();
            Assert.AreEqual(3, open.Count);
            Promise park = open[0], cut = open[1], debt = open[2];

            Assert.AreEqual(0, w.ProgressOf(park).Bp);
            Assert.IsFalse(w.ProgressOf(park).Met);
            Assert.IsFalse(w.ProgressOf(cut).Met);
            Assert.IsTrue(w.ProgressOf(debt).Holding);
            Assert.IsTrue(w.ProgressOf(debt).Met);
            Assert.IsNotEmpty(w.ProgressOf(debt).Detail);

            city.Rates[cut.Spec.Target] = (int)cut.Baseline - 1;
            Assert.AreEqual(10_000, w.ProgressOf(cut).Bp);
            Assert.IsTrue(w.ProgressOf(cut).Met);

            int held = w.ProgressOf(debt).Bp;
            RunDays(w, 30);
            Assert.Greater(w.ProgressOf(debt).Bp, held, "a promise not to do something fills as time passes");
            city.Debt = 1_000_000_000_00;
            Assert.AreEqual(0, w.ProgressOf(debt).Bp);
            Assert.IsFalse(w.ProgressOf(debt).Met);

            w.ReportBuilt(PromiseTags.Park);
            Assert.AreEqual(10_000, w.ProgressOf(park).Bp);
        }

        [Test]
        public void AnImprovePromiseFillsTowardsItsTarget()
        {
            PoliticsWorld w = World(out _);
            RunUntil(w, w.CampaignStartDay);
            Assert.IsTrue(w.MakePromise(w.PromiseOptions().First(s => s.Kind == PromiseKind.Improve && s.Topic == Topic.Safety), out _));
            Promise safer = w.OpenPlayerPromises().Single();
            safer.Baseline = w.Electorate.TopicSatisfaction[(int)Topic.Safety] - PoliticsWorld.ImproveTargetBp / 2;
            Assert.AreEqual(5_000, w.ProgressOf(safer).Bp);
            safer.Baseline -= PoliticsWorld.ImproveTargetBp;
            Assert.AreEqual(10_000, w.ProgressOf(safer).Bp);
            Assert.IsTrue(w.ProgressOf(safer).Met);
        }

        /// <summary>The outages block of a version 3 save, after the payloads: a count, then power and water (start, peak, reported, last scandal).</summary>
        const int OutageBytes = 4 + 2 * (8 + 4 + 1 + 8);

        /// <summary>The lobbying block of a version 5 save with no requests: the state's year, its money, granted this year and in all, the next id, the count (issue #325).</summary>
        const int LobbyBytes = 4 + 3 * 8 + 4 + 4;

        [Test]
        public void BuildsReportedFromTheCityKeepPromises()
        {
            // The tags the building commands report are the ones promises are about.
            foreach (PromiseSpec s in PromiseCatalog.General.Where(s => s.Kind == PromiseKind.Build))
            {
                Assert.That(PromiseTags.All, Has.Member(s.Target), s.Target);
            }

            Assert.AreEqual(PromiseTags.Park, PromiseTags.ForService("parks"));
            Assert.AreEqual(PromiseTags.School, PromiseTags.ForService("education.primary"));
            Assert.AreEqual(PromiseTags.School, PromiseTags.ForService("education.secondary"));
            Assert.IsNull(PromiseTags.ForService("education.daycare"), "day care is not a school");
            Assert.IsNull(PromiseTags.ForService("education.higher"), "nor is a university");
            Assert.IsNull(PromiseTags.ForService("fire"));
            Assert.IsNull(PromiseTags.ForService(null));
            Assert.AreEqual(PromiseTags.Road, PromiseTags.ForRoad(driving: true, municipal: true));
            Assert.IsNull(PromiseTags.ForRoad(driving: false, municipal: true), "track alone is not a road");
            Assert.IsNull(PromiseTags.ForRoad(driving: true, municipal: false), "the state's motorway is not the mayor's road");

            // A school promise is kept by the school the city really builds.
            PoliticsWorld w = World(out _);
            w.PlayerKeepsOffice = true; // the player governs after the election, so the promise is theirs to keep
            RunUntil(w, w.CampaignStartDay);
            PromiseSpec school = w.PromiseOptions().First(s => s.Kind == PromiseKind.Build && s.Target == PromiseTags.School);
            Assert.IsTrue(w.MakePromise(school, out _));
            RunUntil(w, w.NextElectionDay);
            Assert.IsTrue(w.PlayerIsMayor);
            Promise made = w.Promises.First(p => p.Spec.Equals(school));
            Assert.AreEqual(PromiseStatus.Open, made.Status);
            w.ReportBuilt(PromiseTags.ForService("fire"));
            RunDays(w, 1);
            Assert.AreEqual(PromiseStatus.Open, made.Status, "a fire station is no school");
            w.ReportBuilt(PromiseTags.ForService("education.primary"));
            RunDays(w, 1);
            Assert.AreEqual(PromiseStatus.Kept, made.Status);
        }

        [Test]
        public void AnOutageThatDragsOnIsAScandalOnce()
        {
            PoliticsWorld w = World(out _);
            int trust = w.MayorParty.TrustBp;

            // A trip that leaves a few buildings dark, or a big one fixed by the next day, is no scandal.
            w.ReportOutage(OutageKind.Power, 5, 1_000);
            Assert.IsFalse(w.OutageOngoing(OutageKind.Power), "half a percent is not a serious outage");
            w.ReportOutage(OutageKind.Power, 400, 1_000);
            Assert.AreEqual(w.Day, w.OutageSince(OutageKind.Power));
            RunDays(w, 1);
            w.ReportOutage(OutageKind.Power, 0, 1_000);
            RunDays(w, 5);
            Assert.AreEqual(0, w.Scandals);
            Assert.AreEqual(trust, w.MayorParty.TrustBp);

            // Taps dry in a fifth of the city for days: one scandal, however long it lasts.
            w.ReportOutage(OutageKind.Water, 200, 1_000);
            RunDays(w, PoliticsWorld.OutageGraceDays - 1);
            Assert.AreEqual(0, w.Scandals, "still within the grace days");
            RunDays(w, 1);
            Assert.AreEqual(1, w.Scandals);
            Assert.Less(w.MayorParty.TrustBp, trust);
            Assert.IsTrue(w.News.Items.Any(n => n.Kind == NewsKind.Scandal && n.Text().Contains("water outage")));
            for (int d = 0; d < 10; d++)
            {
                w.ReportOutage(OutageKind.Water, 300, 1_000);
                RunDays(w, 1);
            }

            Assert.AreEqual(1, w.Scandals, "one outage, one scandal");

            // Over, and back within the month: not another scandal yet; after it, yes.
            w.ReportOutage(OutageKind.Water, 0, 1_000);
            w.ReportOutage(OutageKind.Water, 300, 1_000);
            RunDays(w, PoliticsWorld.OutageGraceDays + 1);
            Assert.AreEqual(1, w.Scandals, "the cooldown");
            RunDays(w, PoliticsWorld.OutageCooldownDays);
            Assert.AreEqual(2, w.Scandals);

            // A power outage is its own: saved and loaded mid-outage, it plays on the same.
            w.ReportOutage(OutageKind.Power, 600, 1_000);
            RunDays(w, 1);
            byte[] saved = Save(w);
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 }, City = new Taxes() };
            PoliticsWorld b;
            using (var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(saved)))
            {
                b = PoliticsWorld.Read(reader, new SimpleRules(), services);
            }

            CollectionAssert.AreEqual(saved, Save(b));
            Assert.AreEqual(w.OutageSince(OutageKind.Power), b.OutageSince(OutageKind.Power));
            RunDays(w, PoliticsWorld.OutageGraceDays);
            RunDays(b, PoliticsWorld.OutageGraceDays);
            Assert.AreEqual(3, w.Scandals);
            Assert.AreEqual(w.Scandals, b.Scandals);
            CollectionAssert.AreEqual(Save(w), Save(b));
        }
    }
}
