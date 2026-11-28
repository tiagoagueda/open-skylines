using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #376: AI cover for players who drop out of a live game. The
    /// dropped player keeps their offices, the game acts in them, and the
    /// player takes them back on return. Plain C#; runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class GovernanceCoverTests
    {
        const int Me = 0, Friend = 1;
        const int Ai = GovernanceActors.Ai;

        static IReadOnlyDictionary<string, object> Map(params (string key, object value)[] entries) =>
            entries.ToDictionary(e => e.key, e => e.value);

        static IReadOnlyList<object> List(params object[] items) => items;

        static IReadOnlyDictionary<string, object> Office(string id, params (string key, object value)[] extra)
        {
            var d = new Dictionary<string, object> { ["id"] = id, ["level"] = "town" };
            foreach ((string key, object value) in extra)
            {
                d[key] = value;
            }

            return d;
        }

        /// <summary>A mayor, a treasurer, a transport manager, councillors, a state.</summary>
        static GovernanceDefinition Town() =>
            GovernanceReader.Read(new DataTable(Map(
                ("id", "town"),
                ("levels", List(Map(("id", "nation"), ("kind", "state")), Map(("id", "town"), ("kind", "municipality"), ("parent", "nation")))),
                ("bodies", List(Map(("id", "council"), ("level", "town")))),
                ("offices", List(
                    Office("pm", ("level", "nation"), ("head", true), ("playable", "god_mode"), ("permissions", List("state.*"))),
                    Office("mayor", ("head", true), ("playable", true), ("body", "council"), ("elected_by", "council"),
                        ("permissions", List("politics.*", "team.*", "finance.budget"))),
                    Office("treasurer", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("finance.*", "politics.vote"))),
                    Office("transport", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("transport.*"))),
                    Office("councillor", ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 21.0),
                        ("permissions", List("politics.vote", "politics.petition", "politics.motion"))))),
                ("opposition_office", "councillor")), "test"), "test");

        /// <summary>Co-op: Me the mayor, Friend the treasurer, the transport office vacant.</summary>
        static GovernanceState CoOp(VacancyPolicy policy = VacancyPolicy.Ai)
        {
            var s = new GovernanceState(Town(), policy);
            s.SyncElection(Me, true);
            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            return s;
        }

        static TreasuryView Overdrawn() => new TreasuryView
        {
            BalanceCents = -5_500_000,
            DebtLimitCents = 100_000_000,
            MonthlyExpensesCents = 2_000_000,
            MaxLoanYears = 20,
            Loans = new List<LoanView>(),
        };

        static GovernanceState RoundTrip(GovernanceState s)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                s.Write(w);
            }

            stream.Position = 0;
            using var r = new BinaryReader(stream);
            return GovernanceState.Read(r, s.Definition);
        }

        [Test]
        public void ADroppedTreasurerKeepsTheOfficeWhileTheGameRunsIt()
        {
            GovernanceState s = CoOp();
            var events = new List<GovernanceEvent>();
            s.Changed += events.Add;
            Assert.That(s.RunByAi("treasurer"), Is.False);
            Assert.That(OfficeAi.OfficeFor(s, Permissions.FinanceLoans), Is.Null, "a person runs the treasury");

            Assert.That(s.Drop(Friend), Is.True);
            Assert.That(s.IsDropped(Friend), Is.True);
            Assert.That(s.Holds(Friend, "treasurer"), Is.True, "they keep the office");
            Assert.That(s.RunByAi("treasurer"), Is.True);
            Assert.That(s.Allows(Friend, Permissions.FinanceLoans), Is.False, "a dropped player does nothing");
            Assert.That(s.ActsAs(Friend, "treasurer"), Is.False);
            Assert.That(s.Allows(Ai, Permissions.FinanceLoans), Is.True, "the game acts with their seat's powers");
            Assert.That(s.HeadCovered, Is.False, "the mayor is still here");
            Assert.That(events.Select(e => (e.Kind, e.Office, e.Player)).ToList(),
                Is.EqualTo(new[] { (GovernanceEventKind.CoveredByAi, "treasurer", Friend) }), "the notification says who covers what");
            Assert.That(s.CoveredOffices(Friend).Select(o => o.Id), Is.EqualTo(new[] { "treasurer" }));
            Assert.That(s.Drop(Friend), Is.False, "dropping twice changes nothing");
        }

        [Test]
        public void TheOfficeAiDoesTheDroppedTreasurersDuties()
        {
            GovernanceState s = CoOp();
            s.Drop(Friend);
            Assert.That(OfficeAi.OfficeFor(s, Permissions.FinanceLoans), Is.EqualTo("treasurer"));
            List<OfficeAiAction> plan = OfficeAi.Plan(s, Overdrawn());
            Assert.That(plan.Count, Is.EqualTo(1));
            Assert.That(plan[0].Office, Is.EqualTo("treasurer"));
            Assert.That(plan[0].Duty, Is.EqualTo(OfficeDuty.TakeLoan));
        }

        [Test]
        public void AReturningPlayerTakesBackWhatTheyHeld()
        {
            GovernanceState s = CoOp();
            s.Drop(Friend);
            var events = new List<GovernanceEvent>();
            s.Changed += events.Add;

            Assert.That(s.Return(Friend), Is.True);
            Assert.That(s.IsDropped(Friend), Is.False);
            Assert.That(s.Holds(Friend, "treasurer"), Is.True);
            Assert.That(s.RunByAi("treasurer"), Is.False);
            Assert.That(s.Allows(Friend, Permissions.FinanceLoans), Is.True);
            Assert.That(s.Allows(Ai, Permissions.FinanceLoans), Is.False, "the game hands the treasury back");
            Assert.That(events.Select(e => (e.Kind, e.Office, e.Player)).ToList(),
                Is.EqualTo(new[] { (GovernanceEventKind.Returned, "treasurer", Friend) }));
            Assert.That(s.Return(Friend), Is.False, "they are already back");
        }

        [Test]
        public void ADroppedMayorsMunicipalityIsTheAiMayorsUntilTheyReturn()
        {
            // Single-player-style vacancies: the mayor runs the vacant transport office, so the AI must take it too.
            GovernanceState s = CoOp(VacancyPolicy.AppointerActs);
            Assert.That(s.ActingPlayers("transport"), Has.Member(Me));
            Assert.That(s.Drop(Me), Is.True);

            Assert.That(s.HeadCovered, Is.True);
            Assert.That(s.Head, Is.EqualTo(Me), "the mayor keeps the office");
            Assert.That(s.Allows(Me, Permissions.PoliticsDecide), Is.False);
            Assert.That(s.Allows(Ai, Permissions.PoliticsDecide), Is.True, "the AI mayor decides the mayor's matters");
            Assert.That(s.RunByAi("transport"), Is.True, "the vacant office the mayor ran is the game's now");
            Assert.That(s.Allows(Ai, Permissions.TransportLines), Is.True);
            Assert.That(s.CoveredOffices(Me).Select(o => o.Id), Is.EqualTo(new[] { "mayor", "transport" }));
            Assert.That(s.Appoint(Ai, "transport", Ai).IsDone, Is.False, "the AI does not reshuffle the team in the mayor's name");
            Assert.That(s.Allows(Friend, Permissions.FinanceLoans), Is.True, "the treasurer, still here, is untouched");

            s.Return(Me);
            Assert.That(s.HeadCovered, Is.False);
            Assert.That(s.ActingPlayers("transport"), Has.Member(Me));
            Assert.That(s.Allows(Ai, Permissions.TransportLines), Is.False);
        }

        [Test]
        public void ASaveMidDropKeepsTheCover()
        {
            GovernanceState s = CoOp();
            s.Drop(Friend);
            GovernanceState loaded = RoundTrip(s);
            Assert.That(loaded.IsDropped(Friend), Is.True);
            Assert.That(loaded.DroppedPlayers, Is.EqualTo(new[] { Friend }));
            Assert.That(loaded.Holds(Friend, "treasurer"), Is.True);
            Assert.That(loaded.Allows(Ai, Permissions.FinanceLoans), Is.True);
            Assert.That(loaded.Return(Friend), Is.True);
            Assert.That(loaded.Allows(Friend, Permissions.FinanceLoans), Is.True);
        }

        [Test]
        public void AVersion3SaveReadsWithNobodyDropped()
        {
            GovernanceState s = CoOp();
            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream))
                {
                    s.Write(w);
                }

                bytes = stream.ToArray();
            }

            // Version 3 ended after the team: drop the trailing count of dropped players (0) and mark it 3.
            Assert.That(System.BitConverter.ToInt32(bytes, bytes.Length - 4), Is.EqualTo(0));
            byte[] old = bytes.Take(bytes.Length - 4).ToArray();
            System.BitConverter.GetBytes(3).CopyTo(old, 0);
            using var r = new BinaryReader(new MemoryStream(old));
            GovernanceState loaded = GovernanceState.Read(r, s.Definition);
            Assert.That(loaded.DroppedPlayers, Is.Empty);
            Assert.That(loaded.Holds(Friend, "treasurer"), Is.True);
            Assert.That(loaded.Allows(Friend, Permissions.FinanceLoans), Is.True);
        }

        sealed class City : ICityReadings
        {
            public long MoneyCents => 0;
            public long DebtCents => 0;
            public int UnemploymentRateBp => 700;
            public int TaxRateBp(string taxId) => 0;
        }

        static int MayorsTaxProposals(bool covered)
        {
            long start = OpenSkylines.Core.Calendar.GameCalendar.ToMilliseconds(2026, 1, 1);
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 }, City = new City() };
            // A party far to the right: its line cuts taxes.
            var w = new PoliticsWorld(new SimpleRules(), services, 3, start, new PoliticsSetup { PlayerIdeology = new Ideology(100, 0, 0, 0) });
            w.StepDay(start);
            try
            {
                GovernanceState s = GovernanceSession.Start(Town(), VacancyPolicy.Ai);
                s.SyncElection(Me, true);
                if (covered)
                {
                    s.Drop(Me);
                }

                long end = OpenSkylines.Core.Calendar.GameCalendar.DaysFromCivil(2027, 1, 3);
                while (w.Day < end)
                {
                    w.StepDay((w.Day + 1) * OpenSkylines.Core.Calendar.GameCalendar.MsPerDay);
                }

                Assert.That(w.PlayerIsMayor, Is.True, "the player's party still governs");
                return w.Proposals.Count(p => p.SponsorParty == w.PlayerPartyId && p.Effect.Kind == Decisions.TaxRate);
            }
            finally
            {
                GovernanceSession.EndGame();
            }
        }

        [Test]
        public void TheAiMayorMovesTaxesForADroppedMayor()
        {
            Assert.That(MayorsTaxProposals(covered: false), Is.Zero, "a mayor who is here sets taxes themselves");
            Assert.That(MayorsTaxProposals(covered: true), Is.GreaterThan(0), "in January the AI mayor moves them by the party's line");
        }

        [Test]
        public void SinglePlayerIsUntouched()
        {
            var s = new GovernanceState(Town());
            s.SyncElection(Me, true);
            Assert.That(s.DroppedPlayers, Is.Empty);
            Assert.That(s.HeadCovered, Is.False);
            Assert.That(s.Allows(Me, Permissions.FinanceLoans), Is.True, "the mayor runs the vacant treasurer");
            Assert.That(s.Allows(Ai, Permissions.FinanceLoans), Is.False);
            Assert.That(s.Drop(Ai), Is.False, "only a person drops out");
            Assert.That(s.Drop(GovernanceActors.Rules), Is.False);
            Assert.That(s.Return(Me), Is.False, "nobody dropped");
            Assert.That(RoundTrip(s).DroppedPlayers, Is.Empty);
        }
    }
}
