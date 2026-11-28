using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issues #576 and #579, the pure parts: the neighbours' own say on their
    /// boundary and what they propose, land ceded to a neighbour, firms for a
    /// governed neighbour's summed jobs, the state's own projects and the
    /// city's objection, the state's real spending, grid lobbying, waste sent
    /// out and transit shared by the lines that serve a partner. Plain C#;
    /// runs in Unity and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class BoundaryAndStateTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        sealed class City : ICityReadings
        {
            public long MoneyCents => 1_000_000_000_00;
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

        static void RunDays(PoliticsWorld w, int days)
        {
            for (int i = 0; i < days; i++) w.StepDay((w.Day + 1) * GameCalendar.MsPerDay);
        }

        // ---- the neighbours' say (#576) ----------------------------------------------

        [Test]
        public void ANeighbourCedesALittleLandMoreReadilyThanALotAndToFriendsMoreThanFoes()
        {
            int small = 0, large = 0, friends = 0, foes = 0;
            for (long day = 0; day < 400; day++)
            {
                if (BoundaryVotes.AgreesToCede(7, 3, day, 50, 10, 1_000, 50)) small++;
                if (BoundaryVotes.AgreesToCede(7, 3, day, 50, 900, 1_000, 5_000)) large++;
                if (BoundaryVotes.AgreesToCede(7, 3, day, 90, 300, 1_000, 500)) friends++;
                if (BoundaryVotes.AgreesToCede(7, 3, day, 10, 300, 1_000, 500)) foes++;
            }

            Assert.That(small, Is.GreaterThan(large));
            Assert.That(friends, Is.GreaterThan(foes));
            Assert.That(BoundaryVotes.AgreesToCede(7, 3, 12, 50, 10, 1_000, 50), Is.EqualTo(BoundaryVotes.AgreesToCede(7, 3, 12, 50, 10, 1_000, 50)), "the same on every machine");
        }

        [Test]
        public void SmallTownsOfferLandAndGrowingOnesAskForIt()
        {
            var towns = new[] { ((byte)2, 3_000, 0), ((byte)3, 60_000, 30), ((byte)4, 60_000, 0) };
            int offers = 0, asks = 0;
            for (long month = 0; month < 2_000; month++)
            {
                if (!(BoundaryVotes.Plan(11, month, towns) is BoundaryProposal p)) continue;
                Assert.That(p.Neighbour, Is.Not.EqualTo((byte)4), "a large town that does not grow proposes nothing");
                if (p.Offer == BoundaryOffer.Cede) { offers++; Assert.That(p.Neighbour, Is.EqualTo((byte)2)); }
                else { asks++; Assert.That(p.Neighbour, Is.EqualTo((byte)3)); }
            }

            Assert.That(offers, Is.GreaterThan(0));
            Assert.That(asks, Is.GreaterThan(0));
            Assert.That(offers + asks, Is.LessThan(2_000 / 10), "about once in five years each");
        }

        [Test]
        public void LandCededToANeighbourBringsItsPeople()
        {
            NeighbourSet set = NeighbourSet.Seed(TerritorySet.Default(8000, 8000), 7);
            NeighbourMunicipality n = set.At(0);
            int before = n.Population, jobs = n.Jobs;
            Assert.That(set.Gain(n.Number, 120, 40), Is.True);
            Assert.That(n.Population, Is.EqualTo(before + 120));
            Assert.That(n.Jobs, Is.EqualTo(jobs + 40));
            Assert.That(set.Gain(n.Number, 0, 0), Is.False);
            Assert.That(set.Gain(250, 10, 0), Is.False, "no such neighbour");
        }

        [Test]
        public void AGovernedNeighboursJobsBecomeFirmsOnItsLand()
        {
            var catalog = new GoodsCatalog();
            catalog.Add(new GoodDef { Id = "bread", Cargo = CargoClass.General, WorldPriceCents = 3000_00, HouseholdMicroPerPersonDay = 1000, IncomeElasticityMilli = 300, Necessity = 5 });
            var shop = new IndustryDef { Id = "shop", Kind = IndustryKind.Retail, LandUse = "commercial", SkillMixMilli = new[] { 1000, 0, 0, 0 }, SalesCentsPerWorkerDay = 600_00, StartWorkers = 3 };
            shop.Sells.Add(0);
            catalog.Add(shop);
            var services = new EconomyServices { Households = new SyntheticHouseholds(400, new MapPoint(0, 0), 1500, 7), Sites = new VirtualSites() };
            var economy = new EconomyWorld(catalog, new FixedFiscalRules(), services, 7, Start);

            int placed = NeighbourFirms.Found(economy, p => true, new MapPoint(3_000, 0), 60, out int firms);
            Assert.That(placed, Is.EqualTo(60));
            Assert.That(firms, Is.GreaterThan(0));
            Assert.That(economy.Firms.Count, Is.EqualTo(firms));
            Assert.That(economy.Firms.Sum(f => f.TargetWorkers), Is.GreaterThanOrEqualTo(60));

            Assert.That(NeighbourFirms.Found(economy, p => false, new MapPoint(3_000, 0), 60, out int none), Is.Zero, "no site on its land");
            Assert.That(none, Is.Zero);
        }

        // ---- the state (#579) -------------------------------------------------------

        [Test]
        public void AStateProjectGoesAheadUnlessTheCityObjectsAndWins()
        {
            PoliticsWorld w = World();
            var granted = new List<LobbyRequest>();
            w.LobbyGranted += granted.Add;
            LobbyRequest quiet = w.AnnounceStateProject(new LobbySpec { Kind = LobbyKind.Service, Target = "prisons", CostCents = 1_000_000_00 });
            Assert.That(quiet, Is.Not.Null);
            Assert.That(quiet.Stage, Is.EqualTo(LobbyStage.Announced));
            Assert.That(quiet.FromState, Is.True);
            Assert.That(w.AnnounceStateProject(new LobbySpec { Kind = LobbyKind.Service, Target = "prisons", CostCents = 1_000_000_00 }), Is.Null, "one at a time of a kind");

            LobbyRequest fought = w.AnnounceStateProject(new LobbySpec { Kind = LobbyKind.Service, Target = "courts", CostCents = 1_000_000_00 });
            Assert.That(w.ObjectToStateProject(fought.Id, out string refusal), Is.True, refusal);
            Assert.That(w.ObjectToStateProject(fought.Id, out _), Is.False, "once");
            Assert.That(w.StateProjectScore(fought), Is.LessThan(w.StateProjectScore(quiet)), "an objection weighs against it");

            RunDays(w, PoliticsWorld.StateProjectNoticeDays + 1);
            Assert.That(quiet.Stage, Is.EqualTo(LobbyStage.Granted), "unopposed, it goes ahead");
            Assert.That(granted, Has.Member(quiet));
            Assert.That(fought.Stage, Is.EqualTo(fought.LastScore < 0 ? LobbyStage.Withdrawn : LobbyStage.Granted), "decided on its score");
        }

        [Test]
        public void TheStatePaysWhatTheWorksReallyCost()
        {
            PoliticsWorld w = World();
            w.PlayerActsAsState = true;   // granted at once
            LobbyRequest r = w.RequestFromState(new LobbySpec { Kind = LobbyKind.Grid, Target = "power.transmission", CostCents = 1_000_000_00, CityShareBp = 2_000 }, out string refusal);
            Assert.That(r, Is.Not.Null, refusal);
            Assert.That(r.Stage, Is.EqualTo(LobbyStage.Granted));
            long before = w.National.Budget.GrantedCents;

            long city = w.SettleStateCost(r.Id, 1_500_000_00);   // half as much again
            Assert.That(city, Is.EqualTo(100_000_00), "the city's fifth of the overrun");
            Assert.That(w.National.Budget.GrantedCents - before, Is.EqualTo(400_000_00), "the state's four fifths");
            Assert.That(r.SpentCents, Is.EqualTo(1_500_000_00));
            Assert.That(w.SettleStateCost(r.Id, 2_000_000_00), Is.Zero, "settled once");
        }

        [Test]
        public void TheStatesProjectsAndSpendingSurviveASave()
        {
            PoliticsWorld w = World();
            LobbyRequest r = w.AnnounceStateProject(new LobbySpec { Kind = LobbyKind.Service, Target = "prisons", CostCents = 1_000_000_00 });
            w.ObjectToStateProject(r.Id, out _);
            byte[] saved;
            using (var m = new System.IO.MemoryStream())
            {
                using (var o = new System.IO.BinaryWriter(m)) w.Write(o);
                saved = m.ToArray();
            }

            PoliticsWorld back;
            using (var i = new System.IO.BinaryReader(new System.IO.MemoryStream(saved)))
            {
                back = PoliticsWorld.Read(i, new SimpleRules(), new PoliticsServices { Voters = new StubVoters { Count = () => 60, Seed = 5 }, City = new City() });
            }

            LobbyRequest b = back.Lobbies.Single(x => x.Id == r.Id);
            Assert.That(b.Stage, Is.EqualTo(LobbyStage.Announced));
            Assert.That(b.FromState && b.Objected, Is.True);
        }

        // ---- agreements that act (#579) -----------------------------------------------

        [Test]
        public void WasteSentAwayLightensTheCitysLandfills()
        {
            const long Tonne = 1_000_000;
            var f = new WasteFacilities();
            f.SetSites(new[]
            {
                new WasteFacilitySite { Key = 1, Kind = WasteFacilityKind.Landfill, Working = true, CapacityGrams = 1_000 * Tonne },
                new WasteFacilitySite { Key = 2, Kind = WasteFacilityKind.Landfill, Working = true, CapacityGrams = 1_000 * Tonne, X = 100 },
            });
            f.Accept(new WasteLoad { Depot = 1, Grams = 300 * Tonne });
            long filled = f.Filled(1) + f.Filled(2);
            Assert.That(filled, Is.GreaterThan(0));
            long sent = f.SendAway(100 * Tonne);
            Assert.That(sent, Is.EqualTo(System.Math.Min(100 * Tonne, filled)));
            Assert.That(f.Filled(1) + f.Filled(2), Is.EqualTo(filled - sent));
            Assert.That(f.SendAway(10_000 * Tonne), Is.EqualTo(filled - sent), "never below empty");
        }

        [Test]
        public void ASharedTransitPartnerPaysForTheLinesThatServeIt()
        {
            var book = new AgreementBook(7);
            var town = new AgreementPartner { Number = 2, Population = 20_000 };
            var terms = new AgreementTerms { Kind = AgreementKind.SharedTransit, Partner = 2, Side = AgreementSide.CityProvides, SharePermille = 100, Months = 24 };
            Agreement a = book.Sign(terms, town, 50_000, 0, out string reason);
            Assert.That(a, Is.Not.Null, reason);
            var expenses = new SortedDictionary<string, long> { ["transit:operations"] = 1_000_000 };
            List<AgreementPayment> paid = book.Settle(0, expenses, partner => 250);   // a quarter of the lines reach it
            Assert.That(paid.Single().Cents, Is.EqualTo(1_000_000 / 4 / 10));
        }
    }
}
