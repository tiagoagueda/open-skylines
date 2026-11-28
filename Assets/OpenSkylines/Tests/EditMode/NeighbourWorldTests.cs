using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// What a neighbour governed by players runs besides its government
    /// (issue #442): its own budget, politics and census, made the same way on
    /// every machine, in force while its commands apply, saved; and the
    /// city-wide commands it may give. Plain C#; runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class NeighbourWorldTests
    {
        const byte Home = LobbyState.GovernedMunicipality;
        const byte North = 2;
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        static GovernanceDefinition Town()
        {
            IReadOnlyDictionary<string, object> Map(params (string key, object value)[] e) => e.ToDictionary(x => x.key, x => x.value);
            IReadOnlyList<object> List(params object[] items) => items;
            return GovernanceReader.Read(new DataTable(Map(
                ("id", "town"),
                ("levels", List(Map(("id", "town"), ("kind", "municipality")))),
                ("bodies", List(Map(("id", "council"), ("level", "town")))),
                ("offices", List(
                    Map(("id", "mayor"), ("level", "town"), ("head", true), ("playable", true), ("body", "council"), ("elected_by", "council"), ("permissions", List("*"))),
                    Map(("id", "treasurer"), ("level", "town"), ("appointed_by", "mayor"), ("playable", true), ("permissions", List("finance.*"))),
                    Map(("id", "props"), ("level", "town"), ("appointed_by", "mayor"), ("playable", true), ("permissions", List("props.place"))),
                    Map(("id", "councillor"), ("level", "town"), ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 9.0),
                        ("permissions", List("politics.vote"))))),
                ("opposition_office", "councillor")), "test"), "test");
        }

        static void Ok(LobbyState s, LobbyChange c) => Assert.That(s.Sequence(c), Is.Null, c.ToString());

        System.Func<IEnumerable<byte>> m_MapNeighbours;

        [SetUp]
        public void SetUp()
        {
            m_MapNeighbours = LobbyStart.MapNeighbours;
            LobbyStart.MapNeighbours = null;
            GovernanceSession.EndGame();
            EconomySession.Prepare(new GoodsCatalog(), new FixedFiscalRules());
            EconomySession.Start(42, Start, false);
            PoliticsSession.Start(new SimpleRules(), 42, Start);
        }

        [TearDown]
        public void TearDown()
        {
            LobbyStart.Disarm();
            LobbyStart.MapNeighbours = m_MapNeighbours;
            GovernanceSession.EndGame();
            GovernanceSession.TerritoryAt = null;
            GovernanceSession.NextVacancies = VacancyPolicy.AppointerActs;
            PoliticsSession.EndGame();
            EconomySession.Reset();
            EconomySession.Prepare(null, null);
        }

        /// <summary>Ana (0) runs the main municipality, Bea (1) is mayor of North, Carl (2) her treasurer.</summary>
        static GovernanceState StartWithNorth()
        {
            LobbyState s = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, "Lisboa") });
            Ok(s, LobbyChange.Join(0, 1, "Bea"));
            Ok(s, LobbyChange.Join(0, 2, "Carl"));
            Ok(s, LobbyChange.ListMunicipality(0, North, "Loures"));
            Ok(s, LobbyChange.Seat(0, 1, North));
            Ok(s, LobbyChange.Seat(0, 2, North, "treasurer"));
            Ok(s, LobbyChange.SetReady(1, true));
            Ok(s, LobbyChange.SetReady(2, true));
            LobbyStart.Arm(LobbyStart.Plan(s, 0));
            GovernanceState home = GovernanceSession.Start(Town(), GovernanceSession.NextVacancies);
            GovernanceSession.EnsureNeighbourWorlds(Start);
            return home;
        }

        static byte[] SaveSection(GovernanceState state)
        {
            using var m = new MemoryStream();
            using (var o = new BinaryWriter(m))
            {
                state.Write(o);
                GovernanceSession.WriteMunicipalities(o);
            }

            return m.ToArray();
        }

        [Test]
        public void SinglePlayerHasNoNeighbourWorldsAndNoScope()
        {
            GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
            GovernanceSession.EnsureNeighbourWorlds(Start);
            MunicipalBudget home = EconomySession.Current.Budget;
            PoliticsWorld politics = PoliticsSession.Current;
            using (GovernanceSession.EnterMunicipality(GovernanceSession.MunicipalityOf(0)))
            {
                Assert.That(EconomySession.Current.Budget, Is.SameAs(home));
                Assert.That(PoliticsSession.Current, Is.SameAs(politics));
            }

            Assert.That(GovernanceSession.BudgetOf(North), Is.Null);
            Assert.That(GovernanceSession.CensusOf(North), Is.Null);
        }

        [Test]
        public void ANeighbourHasItsOwnBudgetAndPoliticsWhileItsCommandsApply()
        {
            StartWithNorth();
            MunicipalBudget home = EconomySession.Current.Budget;
            PoliticsWorld homePolitics = PoliticsSession.Current;
            MunicipalBudget north = GovernanceSession.BudgetOf(North);
            PoliticsWorld northPolitics = GovernanceSession.PoliticsOf(North);
            Assert.That(north, Is.Not.Null.And.Not.SameAs(home));
            Assert.That(northPolitics, Is.Not.Null.And.Not.SameAs(homePolitics));
            Assert.That(GovernanceSession.ElectionPlayerOf(North), Is.EqualTo(1), "its elections are about Bea");

            long homeBefore = home.BalanceCents, northBefore = north.BalanceCents;
            using (GovernanceSession.EnterMunicipality(GovernanceSession.MunicipalityOf(1)))
            {
                Assert.That(EconomySession.Current.Budget, Is.SameAs(north));
                Assert.That(PoliticsSession.Current, Is.SameAs(northPolitics));
                EconomySession.Current.Budget.Pay("construction:roads", 10_000);   // what a road of Bea's costs
            }

            Assert.That(EconomySession.Current.Budget, Is.SameAs(home), "the scope ends with the command");
            Assert.That(PoliticsSession.Current, Is.SameAs(homePolitics));
            Assert.That(north.BalanceCents, Is.EqualTo(northBefore - 10_000), "paid from North's budget");
            Assert.That(home.BalanceCents, Is.EqualTo(homeBefore), "not from the main municipality's");
        }

        [Test]
        public void ANeighboursMonthTakesItsResidentsTaxes()
        {
            StartWithNorth();
            MunicipalBudget north = GovernanceSession.BudgetOf(North);
            int months = north.History.Count;
            GovernanceSession.SetCensus(North, new MunicipalCensus { Day = 20_000, Residents = 120, Households = 50, Workers = 60, JobSeekers = 6, LocalTaxCents = 5_000 });
            Assert.That(GovernanceSession.CensusOf(North).UnemploymentRateBp, Is.EqualTo(909));

            GovernanceSession.CloseNeighbourMonths(GameCalendar.ToMilliseconds(2026, 2, 1));
            Assert.That(north.History.Count, Is.EqualTo(months + 1));
            Assert.That(north.History[north.History.Count - 1].Income["tax:residents"], Is.EqualTo(5_000));

            GovernanceSession.LocalPlayer = 1;
            Assert.That(LocalMunicipality.NeighbourResidents(null), Is.EqualTo(120), "the top bar reads the census");
        }

        [Test]
        public void NeighbourPoliticsStepsAndFollowsItsElections()
        {
            StartWithNorth();
            PoliticsWorld north = GovernanceSession.PoliticsOf(North);
            GovernanceSession.StepNeighbourPolitics(Start, GameCalendar.DayNumber(Start));
            Assert.That(north.Started, Is.True);
            Assert.That(GovernanceSession.For(North).Head, Is.EqualTo(north.PlayerIsMayor ? 1 : GovernanceActors.Ai));
            long next = GameCalendar.DayNumber(Start) + 1;
            GovernanceSession.StepNeighbourPolitics(next * GameCalendar.MsPerDay, next);
            Assert.That(north.Day, Is.EqualTo(next));
        }

        [Test]
        public void TheWorldsSurviveASave()
        {
            GovernanceState home = StartWithNorth();
            GovernanceSession.StepNeighbourPolitics(Start, GameCalendar.DayNumber(Start));
            using (GovernanceSession.EnterMunicipality(North)) EconomySession.Current.Budget.Pay("construction:roads", 7_000);
            GovernanceSession.SetCensus(North, new MunicipalCensus { Day = 20_000, Residents = 77 });
            long balance = GovernanceSession.BudgetOf(North).BalanceCents;
            byte[] saved = SaveSection(home);

            GovernanceSession.EndGame();
            GovernanceSession.PendingLoad = saved;
            GovernanceState loaded = GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
            Assert.That(SaveSection(loaded), Is.EqualTo(saved), "kept as saved until the next tick makes them");
            GovernanceSession.EnsureNeighbourWorlds(Start);
            Assert.That(GovernanceSession.BudgetOf(North).BalanceCents, Is.EqualTo(balance));
            Assert.That(GovernanceSession.PoliticsOf(North).Started, Is.True);
            Assert.That(GovernanceSession.CensusOf(North).Residents, Is.EqualTo(77));
            Assert.That(GovernanceSession.ElectionPlayerOf(North), Is.EqualTo(1));
            Assert.That(SaveSection(loaded), Is.EqualTo(saved), "and saved to the same bytes once made");
        }

        [Test]
        public void AHostileNeighbourBlockIsRefused()
        {
            GovernanceState home = StartWithNorth();
            GovernanceState north = GovernanceSession.For(North);
            byte[] saved = SaveSection(home);

            byte[] With(System.Action<BinaryWriter> world)
            {
                using var m = new MemoryStream();
                using (var o = new BinaryWriter(m))
                {
                    home.Write(o);
                    o.Write((byte)2);   // the municipalities' layout
                    o.Write(1);
                    o.Write(North);
                    north.Write(o);
                    world(o);
                }

                return m.ToArray();
            }

            var hostile = new List<byte[]>
            {
                saved.Take(saved.Length - 20).ToArray(),                                             // cut short
                With(o => o.Write(-7)),                                                              // elections about no actor
                With(o => { o.Write(1); o.Write(true); o.Write(int.MaxValue); }),                   // a huge budget
                With(o => { o.Write(1); o.Write(false); o.Write(99); o.Write(true); o.Write(0); }), // politics of an unknown layout
                With(o => { o.Write(1); o.Write(false); o.Write(0); o.Write(false); o.Write(0L); o.Write(-1); }), // a negative census
            };

            foreach (byte[] bytes in hostile)
            {
                GovernanceSession.EndGame();
                GovernanceSession.PendingLoad = bytes;
                Assert.That(() => GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs),
                    Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<EndOfStreamException>());
            }
        }

        [Test]
        public void ANeighboursPlayersGiveTheirOwnTaxesAndLoans()
        {
            StartWithNorth();
            string[] taxes = { Permissions.FinanceTaxes };
            Assert.That(MunicipalChecks.Check(1, taxes, null, out _), Is.EqualTo(MunicipalRefusal.NotForNeighboursYet), "a service level, a policy: the town's");
            Assert.That(MunicipalChecks.Check(1, taxes, null, out _, worksInNeighbour: true), Is.EqualTo(MunicipalRefusal.None), "its own budget's tax");
            Assert.That(MunicipalChecks.Check(2, new[] { Permissions.FinanceLoans }, null, out _, worksInNeighbour: true), Is.EqualTo(MunicipalRefusal.None), "the treasurer's loan");

            // The game's duties in the office North leaves to it (props nobody holds), done for North.
            string[] props = { Permissions.PropsPlace };
            Assert.That(MunicipalChecks.Check(GovernanceActors.Ai, props, new[] { new MunicipalPlace(North, 0) }, out _, acting: North), Is.EqualTo(MunicipalRefusal.None));
            Assert.That(MunicipalChecks.Check(GovernanceActors.Ai, props, new[] { new MunicipalPlace(Home, 0) }, out _, acting: North), Is.EqualTo(MunicipalRefusal.OtherMunicipality));
        }

        [Test]
        public void ANeighboursElectorateIsTheHouseholdsOnItsLand()
        {
            var all = new StubVoters { Count = () => 200, Seed = 3 };
            var everyone = new List<VoterHousehold>();
            all.GetVoters(everyone);
            GovernanceSession.TerritoryAt = p => p.X < 0 ? North : Home;
            var north = new TerritoryVoters(() => all, North);
            var mine = new List<VoterHousehold>();
            north.GetVoters(mine);
            Assert.That(mine.Count, Is.EqualTo(everyone.Count(h => h.Home.X < 0)));
            Assert.That(mine.All(h => h.Home.X < 0), Is.True);

            GovernanceSession.TerritoryAt = null;
            north.GetVoters(mine);
            Assert.That(mine, Is.Empty, "with no map, nobody lives on a neighbour's land");
        }
    }
}
