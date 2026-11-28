using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Settled proposals are kept for a window, then in a capped history, and
    /// the open ones are indexed (issue #560). Plain C#; runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class ProposalRetentionTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        sealed class City : ICityReadings
        {
            public long MoneyCents => 0;
            public long DebtCents => 0;
            public int UnemploymentRateBp => 700;
            public int TaxRateBp(string taxId) => 40;
        }

        static PoliticsServices Services() => new PoliticsServices { Voters = new StubVoters { Count = () => 40, Seed = 5 }, City = new City() };

        static PoliticsWorld World(SimpleRules rules)
        {
            var w = new PoliticsWorld(rules, Services(), 5, Start);
            w.StepDay(Start);
            return w;
        }

        static void RunDays(PoliticsWorld w, int days)
        {
            for (int i = 0; i < days; i++) w.StepDay((w.Day + 1) * GameCalendar.MsPerDay);
        }

        // A fee change the mayor decides alone: enacted, so settled, the day it is submitted.
        static Proposal Enacted(PoliticsWorld w, int n) =>
            w.Submit(PlayerRequests.Fee(w.PlayerPartyId, "waste", "Waste collection", 1_000, 1_000 + n, null));

        // A tax change goes to the assembly: open for a while.
        static Proposal Open(PoliticsWorld w) =>
            w.Submit(new ProposalRequest { Kind = Decisions.TaxRate, Title = "Tax", SponsorParty = w.PlayerPartyId });

        static byte[] Save(PoliticsWorld w)
        {
            using var m = new MemoryStream();
            using (var o = new BinaryWriter(m)) w.Write(o);
            return m.ToArray();
        }

        [Test]
        public void SettledProposalsLeaveTheListAfterTheWindowButCanStillBeFound()
        {
            PoliticsWorld w = World(new SimpleRules());
            Proposal old = Enacted(w, 1);
            Assert.That(old.IsOpen, Is.False, "the mayor decided it at once");
            RunDays(w, PoliticsWorld.SettledWindowDays);
            Assert.That(w.Proposals, Has.Member(old), "still inside the window");

            RunDays(w, 2);
            Assert.That(w.Proposals, Has.No.Member(old), "past the window");
            Assert.That(w.SettledHistory, Has.Member(old));
            Assert.That(w.Proposal(old.Id), Is.SameAs(old), "found by id in the history");
        }

        [Test]
        public void TheHistoryKeepsOnlyTheLatestSettledProposals()
        {
            PoliticsWorld w = World(new SimpleRules());
            int first = Enacted(w, 0).Id;
            for (int n = 1; n < PoliticsWorld.MaxSettledHistory + 20; n++) Enacted(w, n);
            RunDays(w, PoliticsWorld.SettledWindowDays + 2);

            Assert.That(w.SettledHistory.Count, Is.EqualTo(PoliticsWorld.MaxSettledHistory));
            Assert.That(w.Proposal(first), Is.Null, "the oldest are forgotten");
            Assert.That(w.SettledHistory.Select(p => p.Id), Is.Ordered, "oldest first");
            Assert.That(w.Proposals.Any(p => !p.IsOpen && w.Day - p.SettledDay > PoliticsWorld.SettledWindowDays), Is.False);
        }

        [Test]
        public void OpenProposalsAreIndexedAndSettledOnesLeaveTheIndex()
        {
            PoliticsWorld w = World(new SimpleRules());
            Proposal open = Open(w);
            Proposal done = Enacted(w, 1);
            Assert.That(open.IsOpen, Is.True);
            Assert.That(w.Proposal(open.Id), Is.SameAs(open));
            RunDays(w, 1);
            Assert.That(w.OpenProposals, Has.Member(open));
            Assert.That(w.OpenProposals, Has.No.Member(done), "settled the day it was submitted");

            Assert.That(w.Withdraw(open.Id, w.PlayerPartyId), Is.True);
            RunDays(w, 1);
            Assert.That(w.OpenProposals, Has.No.Member(open));
            Assert.That(w.Proposal(open.Id), Is.SameAs(open), "settled, but still in the list");
        }

        [Test]
        public void TheHistorySurvivesASaveAndSavesToTheSameBytes()
        {
            var rules = new SimpleRules();
            PoliticsWorld a = World(rules);
            Proposal old = Enacted(a, 1);
            RunDays(a, PoliticsWorld.SettledWindowDays + 2);
            Proposal open = Open(a);
            byte[] saved = Save(a);

            PoliticsWorld b;
            using (var r = new BinaryReader(new MemoryStream(saved)))
            {
                b = PoliticsWorld.Read(r, rules, Services());
            }

            Assert.That(a.SettledHistory.Select(p => p.Id), Has.Member(old.Id));
            Assert.That(b.SettledHistory.Select(p => p.Id), Is.EqualTo(a.SettledHistory.Select(p => p.Id)));
            Assert.That(b.Proposal(open.Id)?.IsOpen, Is.True);
            Assert.That(b.OpenProposals.Select(p => p.Id), Has.Member(open.Id));
            Assert.That(Save(b), Is.EqualTo(saved));
        }

        [Test]
        public void AHostileHistoryCountIsRefused()
        {
            var rules = new SimpleRules();
            byte[] saved = Save(World(rules));
            // The history's count is the last int written (none kept): make it huge.
            byte[] bad = (byte[])saved.Clone();
            bad[bad.Length - 4] = 0xFF;
            bad[bad.Length - 3] = 0xFF;
            bad[bad.Length - 2] = 0xFF;
            bad[bad.Length - 1] = 0x7F;
            using var r = new BinaryReader(new MemoryStream(bad));
            Assert.Throws<InvalidDataException>(() => PoliticsWorld.Read(r, rules, Services()));
        }
    }
}
