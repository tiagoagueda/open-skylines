using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// What issues #576 and #579 add to the pure model: selling municipal
    /// property (<c>sell_land</c>), lobbying the state for a service it runs,
    /// the AI mayor's office lobbying, and electorates kept per municipality.
    /// Plain C#; runs in Unity and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class CityActionsTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        sealed class City : ICityReadings
        {
            public long MoneyCents => 100_000_000_00;
            public long DebtCents => 0;
            public int UnemploymentRateBp => 700;
            public int TaxRateBp(string taxId) => 40;
        }

        static PoliticsWorld World()
        {
            var w = new PoliticsWorld(new SimpleRules(), new PoliticsServices { Voters = new StubVoters { Count = () => 60, Seed = 5 }, City = new City() }, 5, Start);
            w.StepDay(Start);
            return w;
        }

        [Test]
        public void ABuildingSellsForItsFloorAndPlot()
        {
            long price = LandSale.PriceCents(1_000f, 500f);
            Assert.That(price, Is.EqualTo(Expropriation.CompensationCents(1_000f, 500f) - Expropriation.ProcedureCents));
            Assert.That(LandSale.PriceCents(0f, 0f), Is.EqualTo(0), "never a negative price");

            ProposalRequest r = LandSale.Request(0, 12, price, new MapPoint(10, 20), "payload");
            Assert.That(r.Kind, Is.EqualTo(Decisions.SellLand));
            Assert.That(r.CostCents, Is.EqualTo(price), "its price picks the ruleset's tier");
            Assert.That(r.Payload, Is.EqualTo("payload"));
        }

        [Test]
        public void ALandSaleGoesThroughTheRulesetsApprovals()
        {
            var rules = new SimpleRules();
            rules.Approvals[Decisions.SellLand] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            var w = new PoliticsWorld(rules, new PoliticsServices { Voters = new StubVoters { Count = () => 60, Seed = 5 }, City = new City() }, 5, Start);
            w.StepDay(Start);
            Proposal p = w.Submit(LandSale.Request(w.PlayerPartyId, 0, 1_000_000_00, new MapPoint(0, 0), null));
            Assert.That(p.IsOpen, Is.True, "the assembly votes on it");

            Proposal small = World().Submit(LandSale.Request(0, 0, 1_000_00, new MapPoint(0, 0), null));
            Assert.That(small.Stage, Is.EqualTo(ProposalStage.Enacted), "without an approval entry the mayor decides alone");
        }

        [Test]
        public void TheMayorAsksTheStateForAServiceItRuns()
        {
            PoliticsWorld w = World();
            var spec = new LobbySpec { Kind = LobbyKind.Service, Target = "health", CostCents = 2_000_000_00, HasLocation = true, Location = new MapPoint(5, 5) };
            LobbyRequest r = w.RequestFromState(spec, out string refusal);
            Assert.That(r, Is.Not.Null, refusal);
            Assert.That(r.Kind, Is.EqualTo(LobbyKind.Service));
            Assert.That(r.Stance, Is.EqualTo(PoliticsWorld.LobbyStance(LobbyKind.Service, "health")));
            Assert.That(r.Title.IsEmpty, Is.False);
        }

        [Test]
        public void TheAiMayorsOfficeLobbiesOnlyWhileTheAiIsMayor()
        {
            PoliticsWorld w = World();
            Assert.That(w.PlayerIsMayor, Is.True, "a new game: the player is mayor");
            var spec = new LobbySpec { Kind = LobbyKind.Service, Target = "police", CostCents = 1_000_000_00 };
            Assert.That(w.RequestFromState(spec, true, out string refusal), Is.Null, "the player holds the mayor's office");
            Assert.That(refusal, Is.Not.Null);
        }

        [Test]
        public void AMunicipalDirectoryGivesANeighbourItsOwnHouseholds()
        {
            var directory = new Directory();
            var north = new TerritoryVoters(() => directory, 2);
            var into = new List<VoterHousehold>();
            north.GetVoters(into);
            Assert.That(directory.AskedFor, Is.EqualTo(2), "asked for that neighbour's households, not all of them");
            Assert.That(into.Select(h => h.Id), Is.EqualTo(new[] { 7 }));
        }

        sealed class Directory : IVoterDirectory, IMunicipalVoters
        {
            public byte AskedFor;

            public void GetVoters(List<VoterHousehold> into)
            {
                into.Clear();
                into.Add(new VoterHousehold { Id = 1 });
            }

            public void GetVotersIn(byte municipality, List<VoterHousehold> into)
            {
                AskedFor = municipality;
                into.Clear();
                into.Add(new VoterHousehold { Id = 7 });
            }
        }
    }
}
