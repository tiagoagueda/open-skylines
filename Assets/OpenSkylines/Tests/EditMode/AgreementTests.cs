using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Tests
{
    /// <summary>Agreements with the neighbours and the region (issue #336): kinds, negotiation, relations, money, approaches, approval and saving.</summary>
    public class AgreementTests
    {
        const int City = 30_000;

        static AgreementPartner Town(byte number, int population = 20_000) =>
            new AgreementPartner { Number = number, Name = "Town " + number, Population = population };

        static AgreementPartner Region => new AgreementPartner { Number = AgreementBook.Region, Population = 200_000 };

        static AgreementTerms Waste(byte partner, AgreementSide side, long tonnes, long priceCents, int months = 24) =>
            new AgreementTerms { Kind = AgreementKind.WasteDisposal, Partner = partner, Side = side, Quantity = tonnes, PriceCents = priceCents, Months = months };

        static AgreementTerms Cover(byte partner, AgreementSide side, long feeCents, int months = 24) =>
            new AgreementTerms { Kind = AgreementKind.EmergencyCover, Partner = partner, Side = side, PriceCents = feeCents, Months = months };

        static AgreementTerms Funding(AgreementKind kind, byte partner, string tag, int sharePermille, long ceilingCents, int months = 36) =>
            new AgreementTerms { Kind = kind, Partner = partner, Side = AgreementSide.CityProvides, Tag = tag, SharePermille = sharePermille, Quantity = ceilingCents, Months = months };

        [Test]
        public void APartnerAcceptsTermsWithinItsLimitAndSignsThem()
        {
            var book = new AgreementBook(7);
            AgreementPartner town = Town(3);
            AgreementTerms ask = Waste(3, AgreementSide.CityProvides, 100, 0);
            long limit = book.Limit(ask, town, City);
            Assert.That(limit, Is.InRange(Agreements.WasteGateFeeCents * 800 / 1000, Agreements.WasteGateFeeCents * 1200 / 1000));

            NegotiationReply reply = book.Negotiate(Agreements.WithFigure(ask, limit), town, City, 10);
            Assert.AreEqual(NegotiationOutcome.Accepted, reply.Outcome);
            int before = book.Relations(3);
            Agreement a = book.Sign(reply.Terms, town, City, 10, out string reason);
            Assert.IsNull(reason);
            Assert.IsNotNull(a);
            Assert.AreEqual(10, a.StartMonth);
            Assert.AreEqual(before + AgreementBook.SignedRelations, book.Relations(3));
            Assert.AreEqual(100, book.WasteTonnes(AgreementSide.CityProvides, 10));
            Assert.That(book.Negotiate(reply.Terms, town, City, 11).Outcome, Is.EqualTo(NegotiationOutcome.Refused), "one agreement of a kind with a partner at a time");
        }

        [Test]
        public void APartnerCountersCloserEachRoundThenBreaksOff()
        {
            var book = new AgreementBook(11);
            AgreementPartner town = Town(4);
            AgreementTerms greedy = Cover(4, AgreementSide.CityProvides, 10_000_000);   // far more than it would pay
            long limit = book.Limit(greedy, town, City), opening = book.Opening(greedy, town, City);
            Assert.Less(opening, limit, "it opens below what it would pay at most");

            long last = 0;
            for (int round = 1; round <= AgreementBook.CounterRounds; round++)
            {
                NegotiationReply r = book.Negotiate(greedy, town, City, 5);
                Assert.AreEqual(NegotiationOutcome.Countered, r.Outcome);
                Assert.AreEqual(round, r.Round);
                Assert.Greater(r.Terms.PriceCents, last, "each counter is better for the city");
                Assert.LessOrEqual(r.Terms.PriceCents, limit);
                last = r.Terms.PriceCents;
            }

            Assert.AreEqual(limit, last, "the last counter is the partner's limit");
            int before = book.Relations(4);
            NegotiationReply off = book.Negotiate(greedy, town, City, 5);
            Assert.AreEqual(NegotiationOutcome.BrokenOff, off.Outcome);
            Assert.AreEqual(before + AgreementBook.BrokenOffRelations, book.Relations(4));
            Assert.AreEqual(NegotiationOutcome.Refused, book.Negotiate(Agreements.WithFigure(greedy, limit), town, City, 6).Outcome, "it stays away a while");
            Assert.That(book.Negotiate(Agreements.WithFigure(greedy, opening), town, City, 5 + AgreementBook.CooldownMonths).Outcome,
                Is.EqualTo(NegotiationOutcome.Accepted), "and comes back after the cooldown");
        }

        [Test]
        public void TakingTheCounterProposalIsAccepting()
        {
            var book = new AgreementBook(5);
            AgreementPartner town = Town(2);
            NegotiationReply counter = book.Negotiate(Waste(2, AgreementSide.PartnerProvides, 50, 1), town, City, 0);   // a cent a tonne: too cheap
            Assert.AreEqual(NegotiationOutcome.Countered, counter.Outcome);
            Assert.Greater(counter.Terms.PriceCents, 1, "it asks more for taking the city's waste");
            Assert.AreEqual(NegotiationOutcome.Accepted, book.Negotiate(counter.Terms, town, City, 0).Outcome);
        }

        [Test]
        public void TooMuchIsCounteredWithWhatThePartnerCanTake()
        {
            var book = new AgreementBook(5);
            AgreementPartner town = Town(2, 10_000);
            long most = book.MaxQuantity(AgreementKind.WasteDisposal, AgreementSide.CityProvides, town, City, 0);
            Assert.AreEqual(Agreements.WasteTonnesPerMonth(10_000), most);
            Assert.That(most, Is.InRange(380, 400), "about 390 t a month for 10 000 residents");
            NegotiationReply r = book.Negotiate(Waste(2, AgreementSide.CityProvides, most * 3, 1), town, City, 0);
            Assert.AreEqual(NegotiationOutcome.Countered, r.Outcome);
            Assert.AreEqual(most, r.Terms.Quantity);
            Assert.AreEqual(1, r.Terms.PriceCents, "a price it can pay is kept");
        }

        [Test]
        public void ImpossibleTermsAreRefusedWithoutSpendingARound()
        {
            var book = new AgreementBook(5);
            AgreementPartner town = Town(2);
            Assert.AreEqual(NegotiationOutcome.Refused, book.Negotiate(Cover(2, AgreementSide.CityProvides, 100, months: 3), town, City, 0).Outcome);
            Assert.AreEqual(NegotiationOutcome.Refused, book.Negotiate(Funding(AgreementKind.RegionalFunding, 2, "roads", 300, 1_000_00), town, City, 0).Outcome,
                "only the region co-funds");
            Assert.AreEqual(NegotiationOutcome.Refused, book.Negotiate(Funding(AgreementKind.CostSharing, AgreementBook.Region, "roads", 300, 1_000_00), Region, City, 0).Outcome,
                "the region only co-funds");
            Assert.AreEqual(NegotiationOutcome.Refused, book.Negotiate(Funding(AgreementKind.CostSharing, 2, "parks", 300, 1_000_00), town, City, 0).Outcome);
            var transit = new AgreementTerms { Kind = AgreementKind.SharedTransit, Partner = 2, Side = AgreementSide.PartnerProvides, SharePermille = 100, Months = 12 };
            Assert.AreEqual(NegotiationOutcome.Refused, book.Negotiate(transit, town, City, 0).Outcome, "only the city runs a shared service of its transit");
            var governed = new AgreementPartner { Number = 2, Population = 20_000, Governed = true };
            Assert.AreEqual(NegotiationOutcome.Refused, book.Negotiate(Cover(2, AgreementSide.CityProvides, 1), governed, City, 0).Outcome);
            Assert.That(book.Talks, Is.Empty);
        }

        [Test]
        public void BetterRelationsGiveBetterTerms()
        {
            var book = new AgreementBook(9);
            AgreementPartner town = Town(6);
            AgreementTerms t = Cover(6, AgreementSide.CityProvides, 1);
            long before = book.Limit(t, town, City);
            book.ChangeRelations(6, 20);
            Assert.Greater(book.Limit(t, town, City), before);
            book.ChangeRelations(6, -60);
            Assert.Less(book.Limit(t, town, City), before);
            Assert.That(book.Relations(6), Is.InRange(0, 100));
            Assert.That(new AgreementBook(9).StartingRelations(6), Is.InRange(40, 60));
        }

        [Test]
        public void MoneyMovesEachMonthOnTheAgreementsLines()
        {
            var book = new AgreementBook(1);
            AgreementPartner a = Town(2), b = Town(3);
            Agreement waste = book.Sign(Waste(2, AgreementSide.CityProvides, 100, 1), a, City, 0, out _);
            Agreement cover = book.Sign(Cover(3, AgreementSide.PartnerProvides, 1_000_000), b, City, 0, out _);
            var transitTerms = new AgreementTerms { Kind = AgreementKind.SharedTransit, Partner = 2, Side = AgreementSide.CityProvides, SharePermille = 1, Months = 24 };
            Agreement transit = book.Sign(transitTerms, a, City, 0, out _);
            Assert.IsNotNull(waste);
            Assert.IsNotNull(cover);
            Assert.IsNotNull(transit);

            var expenses = new SortedDictionary<string, long> { ["transit:operations"] = 900_000, ["transit:concessions"] = 100_000 };
            List<AgreementPayment> paid = book.Settle(0, expenses);
            Assert.AreEqual(3, paid.Count);
            Assert.AreEqual(100, paid.Find(p => p.AgreementId == waste.Id).Cents, "100 t at a cent");
            Assert.AreEqual("agreement:waste", paid.Find(p => p.AgreementId == waste.Id).Line);
            Assert.AreEqual(-1_000_000, paid.Find(p => p.AgreementId == cover.Id).Cents, "the city pays for being covered");
            Assert.AreEqual(1_000, paid.Find(p => p.AgreementId == transit.Id).Cents, "a thousandth of the running costs");
            Assert.That(book.Settle(0, expenses), Is.Empty, "a month is settled once");
            Assert.AreEqual(0, book.SettledThrough);
        }

        [Test]
        public void SharesOfConstructionStopAtTheCeilingAndNeverExceedTheWhole()
        {
            var book = new AgreementBook(1);
            Agreement region = book.Sign(Funding(AgreementKind.RegionalFunding, AgreementBook.Region, "roads", 1, 150_000), Region, City, 0, out string why);
            Assert.IsNull(why);
            Agreement town = book.Sign(Funding(AgreementKind.CostSharing, 2, "roads", 1, 10_000_000), Town(2), City, 0, out why);
            Assert.IsNull(why);
            // Force big shares to see the pool shared out: 70 % + 70 % of the same roads.
            region.Terms.SharePermille = 700;
            town.Terms.SharePermille = 700;
            var month = new SortedDictionary<string, long> { ["construction:roads"] = 100_000 };
            List<AgreementPayment> paid = book.Settle(0, month);
            Assert.AreEqual(70_000, paid.Find(p => p.AgreementId == region.Id).Cents);
            Assert.AreEqual(30_000, paid.Find(p => p.AgreementId == town.Id).Cents, "only what is left of the whole");
            paid = book.Settle(1, month);
            Assert.AreEqual(70_000, paid.Find(p => p.AgreementId == region.Id).Cents);
            paid = book.Settle(2, month);
            Assert.AreEqual(10_000, paid.Find(p => p.AgreementId == region.Id).Cents, "up to the ceiling");
            Assert.AreEqual(150_000, region.PaidCents);
            Assert.That(book.Settle(3, month).Exists(p => p.AgreementId == region.Id), Is.False, "nothing once the ceiling is reached");
        }

        [Test]
        public void TheRegionsFundsAreSharedOverItsAgreements()
        {
            var book = new AgreementBook(1);
            long all = book.MaxQuantity(AgreementKind.RegionalFunding, AgreementSide.CityProvides, Region, City, 0);
            Assert.AreEqual(City * Agreements.RegionalCentsPerResident, all);
            Assert.IsNotNull(book.Sign(Funding(AgreementKind.RegionalFunding, AgreementBook.Region, "roads", 1, all / 2), Region, City, 0, out _));
            Assert.AreEqual(all - all / 2, book.MaxQuantity(AgreementKind.RegionalFunding, AgreementSide.CityProvides, Region, City, 0));
            Assert.IsNull(book.Sign(Funding(AgreementKind.RegionalFunding, AgreementBook.Region, "transport", 1, all), Region, City, 0, out string why));
            Assert.IsNotNull(why);
        }

        [Test]
        public void ATermServedImprovesRelationsAndEndingEarlyHurts()
        {
            var book = new AgreementBook(2);
            AgreementPartner town = Town(5);
            Agreement a = book.Sign(Cover(5, AgreementSide.CityProvides, 1, months: 6), town, City, 0, out _);
            int signed = book.Relations(5);
            Assert.That(book.Expire(5), Is.Empty);
            Assert.AreEqual(1, book.Expire(6).Count);
            Assert.AreEqual(signed + AgreementBook.ServedRelations, book.Relations(5));
            Assert.IsNull(book.Find(a.Id));

            Agreement b = book.Sign(Cover(5, AgreementSide.CityProvides, 1), town, City, 7, out _);
            int now = book.Relations(5);
            Assert.IsTrue(book.End(b.Id));
            Assert.AreEqual(now + AgreementBook.EndedEarlyRelations, book.Relations(5));
            Assert.IsFalse(book.End(b.Id));
        }

        [Test]
        public void ThePartnerNoLongerSignsWhenRelationsFellDuringTheVote()
        {
            var book = new AgreementBook(3);
            AgreementPartner town = Town(2);
            AgreementTerms t = Cover(2, AgreementSide.CityProvides, 1);
            t = Agreements.WithFigure(t, book.Limit(t, town, City));
            Assert.AreEqual(NegotiationOutcome.Accepted, book.Negotiate(t, town, City, 0).Outcome);
            book.ChangeRelations(2, -30);
            Assert.IsNull(book.Sign(t, town, City, 1, out string reason));
            Assert.IsNotNull(reason);
        }

        [Test]
        public void NeighboursComeWithOffersOfTheirOwnThatTheCityCanTake()
        {
            var book = new AgreementBook(4);
            var towns = new List<AgreementPartner>();
            for (byte n = 2; n < 22; n++) towns.Add(Town(n));
            var made = new List<AgreementTerms>();
            for (long month = 0; month < 36; month++) made.AddRange(book.Approach(month, towns, City));
            Assert.That(made.Count, Is.InRange(6, 36), "about three in ten neighbours a year");
            foreach (AgreementTerms t in made) Assert.AreEqual(24, t.Months);

            // The same seed approaches the same way; an offer taken is signed at once.
            var again = new AgreementBook(4);
            var first = new List<AgreementTerms>();
            for (long month = 0; month < 36; month++) first.AddRange(again.Approach(month, towns, City));
            Assert.AreEqual(made.Count, first.Count);
            for (int i = 0; i < made.Count; i++) Assert.IsTrue(made[i].SameAs(first[i]));

            var fresh = new AgreementBook(4);
            for (long month = 0; month < 36; month++)
            {
                List<AgreementTerms> offers = fresh.Approach(month, towns, City);
                if (offers.Count == 0) continue;
                AgreementTerms o = offers[0];
                AgreementPartner p = towns.Find(x => x.Number == o.Partner);
                Assert.AreEqual(NegotiationOutcome.Accepted, fresh.Negotiate(o, p, City, month).Outcome);
                Assert.IsNotNull(fresh.Sign(o, p, City, month, out _));
                return;
            }

            Assert.Fail("no neighbour approached the city in three years");
        }

        [Test]
        public void PartnersComeFromTheNeighbourSet()
        {
            NeighbourSet set = NeighbourSet.Seed(TerritorySet.Default(8000, 8000), 7);
            Assert.That(set.Count, Is.GreaterThan(0));
            NeighbourMunicipality first = set.At(0);
            Assert.IsTrue(Agreements.Partner(set, first.Number, City, out AgreementPartner p));
            Assert.AreEqual(first.Population, p.Population);
            Assert.IsTrue(Agreements.Partner(set, AgreementBook.Region, City, out AgreementPartner region));
            Assert.IsTrue(region.IsRegion);
            Assert.AreEqual(City + set.TotalPopulation, region.Population);
            Assert.IsFalse(Agreements.Partner(set, 1, City, out _), "1 is the governed municipality's own number");
            Assert.AreEqual(set.Summed.Count, Agreements.Neighbours(set).Count);
        }

        [Test]
        public void AgreementsWithANeighbourMergedIntoTheCityEndCleanlyAfterALoad()
        {
            NeighbourSet set = NeighbourSet.Seed(TerritorySet.Default(8000, 8000), 7);
            Assert.That(set.Count, Is.GreaterThan(1));
            byte merged = set.At(0).Number, kept = set.At(1).Number;
            var book = new AgreementBook(7);
            Assert.IsTrue(Agreements.Partner(set, merged, City, out AgreementPartner gone));
            Assert.IsTrue(Agreements.Partner(set, kept, City, out AgreementPartner stays));
            Agreement withGone = book.Sign(Cover(merged, AgreementSide.CityProvides, 1), gone, City, 0, out _);
            Agreement withKept = book.Sign(Cover(kept, AgreementSide.CityProvides, 1), stays, City, 0, out _);
            Agreement withRegion = book.Sign(Funding(AgreementKind.RegionalFunding, AgreementBook.Region, "roads", 1, 100_000), Region, City, 0, out _);
            Assert.IsNotNull(withGone);
            Assert.IsNotNull(withKept);
            Assert.IsNotNull(withRegion);
            book.Negotiate(Waste(merged, AgreementSide.CityProvides, 10, 100_000_000), gone, City, 0);   // talks on the table
            Assert.IsNotNull(set.Merge(merged));
            Assert.IsNull(set.Find(merged));

            // The game is saved and loaded with the agreement still on the books: it reads back and ends then.
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) book.Write(w);
            stream.Position = 0;
            AgreementBook read;
            using (var r = new BinaryReader(stream)) read = AgreementBook.Read(r);
            Assert.AreEqual(3, read.All.Count);

            List<Agreement> ended = read.ForgetPartnersGone(n => set.Find(n) != null);
            Assert.AreEqual(1, ended.Count);
            Assert.AreEqual(withGone.Id, ended[0].Id);
            Assert.IsNull(read.Find(withGone.Id));
            Assert.IsNotNull(read.Find(withKept.Id));
            Assert.IsNotNull(read.Find(withRegion.Id), "the region stays");
            Assert.That(read.Talks.Count(t => t.Partner == merged), Is.EqualTo(0));
            Assert.That(read.Settle(0, new SortedDictionary<string, long>()).Exists(p => p.AgreementId == withGone.Id), Is.False);
            Assert.IsFalse(Agreements.Partner(set, merged, City, out _), "nothing new can be agreed with it");
        }

        [Test]
        public void AnAgreementGoesToTheVoteWhereTheRulesetSaysSo()
        {
            var rules = new SimpleRules();
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 } };
            long start = GameCalendar.ToMilliseconds(2026, 1, 1);
            var w = new PoliticsWorld(rules, services, 3, start);
            w.StepDay(start);
            AgreementTerms t = Waste(2, AgreementSide.CityProvides, 100, 5_000, 24);
            ProposalRequest request = Agreements.Request(w.PlayerPartyId, t, "Oeiras", "sign");
            Assert.AreEqual(Decisions.Agreement, request.Kind);
            Assert.AreEqual(100L * 5_000 * 24, request.CostCents, "worth what it brings in over its term");
            Assert.AreEqual(ProposalStage.Enacted, w.Submit(request).Stage, "without an approval entry the mayor decides");

            rules.Approvals[Decisions.Agreement] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            Proposal p = w.Submit(request);
            Assert.AreEqual(ProposalStage.AwaitingVote, p.Stage);
            StringAssert.Contains("Oeiras", p.Title.ToString());
            Assert.AreEqual("2", p.Effect.Target);
        }

        [Test]
        public void AgreementsAndTalksSurviveSaveAndLoad()
        {
            var book = new AgreementBook(42);
            AgreementPartner town = Town(3);
            Agreement a = book.Sign(Funding(AgreementKind.CostSharing, 3, "transport", 1, 500_000), town, City, 4, out _);
            book.Settle(4, new SortedDictionary<string, long> { ["construction:transport"] = 100_000 });
            book.Negotiate(Cover(3, AgreementSide.CityProvides, 100_000_000), town, City, 5);   // a counter on the table
            book.ChangeRelations(7, -9);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) book.Write(w);
            stream.Position = 0;
            AgreementBook read;
            using (var r = new BinaryReader(stream)) read = AgreementBook.Read(r);

            Assert.AreEqual(42u, read.Seed);
            Assert.AreEqual(book.NextId, read.NextId);
            Assert.AreEqual(4, read.SettledThrough);
            Assert.AreEqual(1, read.All.Count);
            Assert.IsTrue(read.All[0].Terms.SameAs(a.Terms));
            Assert.AreEqual("transport", read.All[0].Terms.Tag);
            Assert.AreEqual(a.PaidCents, read.All[0].PaidCents);
            Assert.AreEqual(1, read.Talks.Count);
            Assert.IsTrue(read.Talks[0].HasOffer);
            Assert.IsTrue(read.Talks[0].Offer.SameAs(book.Talks[0].Offer));
            Assert.AreEqual(book.Relations(3), read.Relations(3));
            Assert.AreEqual(book.Relations(7), read.Relations(7));
            Assert.Throws<InvalidDataException>(() => AgreementBook.Read(new BinaryReader(new MemoryStream()), AgreementBook.SaveVersion + 1));
        }
    }
}
