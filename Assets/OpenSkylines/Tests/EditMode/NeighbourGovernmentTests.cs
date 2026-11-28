using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Players governing a neighbouring municipality with a government of its
    /// own (issue #442): one government per governed municipality, saved;
    /// commands checked against the government of the municipality they act
    /// on; the lobby listing neighbours one by one and seating players in
    /// them; and single player unchanged. Plain C#; runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class NeighbourGovernmentTests
    {
        const byte Home = LobbyState.GovernedMunicipality;
        const byte North = 2, South = 3;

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
        }

        [TearDown]
        public void TearDown()
        {
            LobbyStart.Disarm();
            LobbyStart.MapNeighbours = m_MapNeighbours;
            GovernanceSession.EndGame();
            GovernanceSession.NextVacancies = VacancyPolicy.AppointerActs;
        }

        /// <summary>Ana (0) runs the main municipality, Bea (1) is mayor of North, Carl (2) Bea's treasurer, Dan (3) watches.</summary>
        static LobbyState Lobby()
        {
            LobbyState s = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, "Lisboa") });
            Ok(s, LobbyChange.Join(0, 1, "Bea"));
            Ok(s, LobbyChange.Join(0, 2, "Carl"));
            Ok(s, LobbyChange.Join(0, 3, "Dan"));
            Ok(s, LobbyChange.ListMunicipality(0, North, "Loures"));
            Ok(s, LobbyChange.ListMunicipality(0, South, "Almada"));
            Ok(s, LobbyChange.Seat(0, 1, North));
            Ok(s, LobbyChange.Seat(0, 2, North, "treasurer"));
            for (int p = 1; p <= 3; p++) Ok(s, LobbyChange.SetReady(p, true));
            return s;
        }

        static GovernanceState StartFrom(LobbyState lobby, int localPlayer)
        {
            LobbyStart.Arm(LobbyStart.Plan(lobby, localPlayer));
            return GovernanceSession.Start(Town(), GovernanceSession.NextVacancies);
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

        // ---- single player and one-municipality games ------------------------------

        [Test]
        public void SinglePlayerHasOneGovernmentForEveryone()
        {
            GovernanceState home = GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
            home.SetElected("mayor", 0);
            Assert.That(GovernanceSession.HasNeighbourGovernments, Is.False);
            Assert.That(GovernanceSession.MunicipalityOf(0), Is.EqualTo(Home));
            Assert.That(GovernanceSession.GovernmentOf(0), Is.SameAs(home));
            Assert.That(GovernanceSession.GovernmentOf(GovernanceActors.Ai), Is.SameAs(home));
            Assert.That(GovernanceSession.Local, Is.SameAs(home));
            Assert.That(LocalMunicipality.IsNeighbour, Is.False);
            Assert.That(GovernanceSession.LocalMay(Permissions.FinanceTaxes), Is.True);
            Assert.That(GovernanceSession.Allows(1, Permissions.FinanceTaxes), Is.False, "someone with no office");

            // The check for neighbours' governments gives the same answers on the main municipality's land.
            Assert.That(MunicipalChecks.Check(0, new[] { Permissions.FinanceTaxes }, null, out _), Is.EqualTo(MunicipalRefusal.None));
            Assert.That(MunicipalChecks.Check(1, new[] { Permissions.FinanceTaxes }, null, out string refused), Is.EqualTo(MunicipalRefusal.Missing));
            Assert.That(refused, Is.EqualTo(Permissions.FinanceTaxes));
            Assert.That(MunicipalChecks.Check(1, new[] { Permissions.PropsPlace }, new[] { new MunicipalPlace(South, 0) }, out _),
                Is.EqualTo(MunicipalRefusal.Missing), "a neighbour nobody governs as a player is checked as the main municipality's");
        }

        [Test]
        public void ASinglePlayerSaveRoundTripsWithNoNeighbourGovernments()
        {
            GovernanceState home = GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
            home.SetElected("mayor", 0);
            byte[] saved = SaveSection(home);
            GovernanceSession.PendingLoad = saved;
            GovernanceState loaded = GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
            Assert.That(loaded.Head, Is.EqualTo(0));
            Assert.That(GovernanceSession.HasNeighbourGovernments, Is.False);
            Assert.That(SaveSection(loaded), Is.EqualTo(saved));
        }

        [Test]
        public void ASaveFromBeforeNeighbourGovernmentsLoads()
        {
            var old = new GovernanceState(Town());
            old.SetElected("mayor", 0);
            using var m = new MemoryStream();
            using (var o = new BinaryWriter(m)) old.Write(o);   // layout 4: the main municipality's government alone
            GovernanceSession.PendingLoad = m.ToArray();
            GovernanceState loaded = GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
            Assert.That(loaded.Head, Is.EqualTo(0));
            Assert.That(GovernanceSession.NeighbourGovernments, Is.Empty);
        }

        [Test]
        public void AOneMunicipalityLobbyStartsNoNeighbourGovernment()
        {
            LobbyState s = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, "Lisboa"), (North, "Loures") });
            Ok(s, LobbyChange.Join(0, 1, "Bea"));
            Ok(s, LobbyChange.Seat(0, 1, Home, "treasurer"));
            Ok(s, LobbyChange.SetFallback(0, North, MunicipalityRunner.AiMayor));
            Ok(s, LobbyChange.SetReady(1, true));
            Assert.That(LobbyStart.Plan(s, 0).NeighbourSeats, Is.Empty);
            GovernanceState home = StartFrom(s, 1);
            Assert.That(GovernanceSession.HasNeighbourGovernments, Is.False, "an AI mayor's neighbour has no government of players");
            Assert.That(GovernanceSession.GovernmentOf(1), Is.SameAs(home));
            Assert.That(home.Holds(1, "treasurer"), Is.True);
        }

        // ---- the lobby -------------------------------------------------------------

        [Test]
        public void TheLobbyListsNeighboursOneByOneAndSeatsPlayersInThem()
        {
            LobbyState s = Lobby();
            Assert.That(s.Municipality(North).Name, Is.EqualTo("Loures"));
            Assert.That(s.RunnerOf(North), Is.EqualTo(MunicipalityRunner.Humans));
            Assert.That(s.RunnerOf(South), Is.EqualTo(MunicipalityRunner.Static), "listed as the unlisted ones run");
            Assert.That(s.StartProblems(Town()), Is.Empty, "players may govern a neighbour");

            Ok(s, LobbyChange.ListMunicipality(0, North, "Loures (renamed)"));
            Assert.That(s.Municipality(North).Name, Is.EqualTo("Loures (renamed)"));
            Assert.That(s.Sequence(LobbyChange.ListMunicipality(1, 9, "Nope")), Is.Not.Null, "only the coordinator lists");
            Assert.That(s.Sequence(LobbyChange.ListMunicipality(0, Home, "Home")), Is.Not.Null, "the main municipality is always there");
            Assert.That(s.Sequence(LobbyChange.ListMunicipality(0, 255, "Outside")), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.ListMunicipality(0, 9, new string('x', LobbyState.MaxMunicipalityNameChars + 1))), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.ListMunicipality(0, 9, "Bad\u0001name")), Is.Not.Null);

            // Over the wire, and the whole lobby for a joiner.
            using (var m = new MemoryStream())
            {
                LobbyChange.ListMunicipality(0, 7, "Odivelas").Write(new BinaryWriter(m));
                m.Position = 0;
                LobbyChange back = LobbyChange.Read(new BinaryReader(m));
                Assert.That(back.Kind, Is.EqualTo(LobbyChangeKind.ListMunicipality));
                Assert.That(back.Municipality, Is.EqualTo(7));
                Assert.That(back.Name, Is.EqualTo("Odivelas"));
            }
        }

        [Test]
        public void AStartedGameGivesTheNeighbourAGovernmentOfItsOwn()
        {
            LobbyState s = Lobby();
            LobbyStartPlan plan = LobbyStart.Plan(s, 1);
            Assert.That(plan.NeighbourSeats.Select(x => (x.Player, x.Municipality)), Is.EqualTo(new[] { (1, North), (2, North) }));
            Assert.That(plan.GovernedNeighbours, Is.EqualTo(new[] { North }), "its land is simulated in full");

            GovernanceState home = StartFrom(s, 1);
            GovernanceState north = GovernanceSession.For(North);
            Assert.That(north, Is.Not.Null);
            Assert.That(north, Is.Not.SameAs(home));
            Assert.That(home.Head, Is.EqualTo(0));
            Assert.That(north.Head, Is.EqualTo(1));
            Assert.That(north.Holds(2, "treasurer"), Is.True);
            Assert.That(north.Vacancies, Is.EqualTo(VacancyPolicy.Ai), "a shared neighbour: the game runs its empty offices");
            Assert.That(home.OfficesOf(1), Is.Empty);
            Assert.That(GovernanceSession.For(South), Is.Null);

            Assert.That(GovernanceSession.MunicipalityOf(0), Is.EqualTo(Home));
            Assert.That(GovernanceSession.MunicipalityOf(1), Is.EqualTo(North));
            Assert.That(GovernanceSession.MunicipalityOf(2), Is.EqualTo(North));
            Assert.That(GovernanceSession.MunicipalityOf(3), Is.EqualTo(Home), "a watcher belongs to the main municipality");
            Assert.That(GovernanceSession.Local, Is.SameAs(north), "this machine's player is Bea");
            Assert.That(LocalMunicipality.IsNeighbour, Is.True);
            Assert.That(GovernanceSession.LocalMay(Permissions.FinanceTaxes), Is.True, "Bea is North's mayor");
            Assert.That(GovernanceSession.Allows(2, Permissions.FinanceTaxes), Is.True, "Carl is North's treasurer");
            Assert.That(GovernanceSession.Allows(2, Permissions.PropsPlace), Is.False);
            Assert.That(GovernanceSession.Allows(0, Permissions.FinanceTaxes), Is.True, "Ana in her own government");
            Assert.That(north.Host, Is.EqualTo(home.Host), "the game's host hosts every government");
        }

        [Test]
        public void ANeighbourTheMapDoesNotHaveIsSkipped()
        {
            LobbyState s = Lobby();
            GovernanceState home = GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
            List<string> skipped = LobbyStart.ApplyToNeighbourGovernments(home.Definition, LobbyStart.Plan(s, 0), new byte[] { South });
            Assert.That(skipped, Is.EqualTo(new[] { "1:@2", "2:@2" }));
            Assert.That(GovernanceSession.HasNeighbourGovernments, Is.False);
            Assert.That(GovernanceSession.MunicipalityOf(1), Is.EqualTo(Home));
        }

        // ---- commands are checked against the government of the municipality acted on ----

        [Test]
        public void CommandsAreCheckedInTheMunicipalityTheyActOn()
        {
            StartFrom(Lobby(), 0);
            string[] props = { Permissions.PropsPlace };
            string[] taxes = { Permissions.FinanceTaxes };
            MunicipalPlace[] inHome = { new MunicipalPlace(Home, 0) };
            MunicipalPlace[] inNorth = { new MunicipalPlace(North, 0) };
            MunicipalPlace[] inSouth = { new MunicipalPlace(South, 0) };

            // Bea, North's mayor, on her own land; on the main municipality's or a static neighbour's, never.
            Assert.That(MunicipalChecks.Check(1, props, inNorth, out _), Is.EqualTo(MunicipalRefusal.None));
            Assert.That(MunicipalChecks.Check(1, props, inHome, out _), Is.EqualTo(MunicipalRefusal.OtherMunicipality));
            Assert.That(MunicipalChecks.Check(1, props, inSouth, out _), Is.EqualTo(MunicipalRefusal.OtherMunicipality));
            Assert.That(MunicipalChecks.Check(1, props, new[] { inNorth[0], inHome[0] }, out _), Is.EqualTo(MunicipalRefusal.OtherMunicipality), "every place counts");

            // Ana, the main municipality's mayor: not on North's land, which has a government of its own; a static neighbour's as before.
            Assert.That(MunicipalChecks.Check(0, props, inNorth, out _), Is.EqualTo(MunicipalRefusal.OtherMunicipality));
            Assert.That(MunicipalChecks.Check(0, props, inHome, out _), Is.EqualTo(MunicipalRefusal.None));
            Assert.That(MunicipalChecks.Check(0, props, inSouth, out _), Is.EqualTo(MunicipalRefusal.None));
            Assert.That(MunicipalChecks.Check(0, taxes, null, out _), Is.EqualTo(MunicipalRefusal.None));

            // Carl, North's treasurer: North's offices decide what he may do there.
            Assert.That(MunicipalChecks.Check(2, props, inNorth, out string refused), Is.EqualTo(MunicipalRefusal.Missing));
            Assert.That(refused, Is.EqualTo(Permissions.PropsPlace));

            // A whole-municipality act by a neighbour's player: only the main municipality's budget is simulated yet.
            Assert.That(MunicipalChecks.Check(1, taxes, null, out _), Is.EqualTo(MunicipalRefusal.NotForNeighboursYet));
            Assert.That(MunicipalChecks.Check(2, new[] { Permissions.GamePace }, null, out _), Is.EqualTo(MunicipalRefusal.Missing),
                "the game's own permissions are checked in their government, where only the host has them");
            GovernanceSession.For(North).Host = 2;
            Assert.That(MunicipalChecks.Check(2, new[] { Permissions.GamePace }, null, out _), Is.EqualTo(MunicipalRefusal.None), "the host, wherever they play");
            Assert.That(MunicipalChecks.Check(0, new[] { Permissions.GamePace }, null, out _), Is.EqualTo(MunicipalRefusal.None), "Ana hosts");

            // The rules are never refused; a command that needs nothing neither.
            Assert.That(MunicipalChecks.Check(GovernanceActors.Rules, props, inHome, out _), Is.EqualTo(MunicipalRefusal.None));
            Assert.That(MunicipalChecks.Check(1, new string[0], inHome, out _), Is.EqualTo(MunicipalRefusal.None));
            Assert.That(MunicipalChecks.Explain(MunicipalRefusal.OtherMunicipality, Permissions.PropsPlace), Is.Not.Empty);
        }

        [Test]
        public void ADroppedNeighbourPlayerIsCoveredInTheirOwnGovernment()
        {
            StartFrom(Lobby(), 0);
            GovernanceState north = GovernanceSession.GovernmentOf(2);
            Assert.That(north.Drop(2), Is.True);
            Assert.That(north.IsDropped(2), Is.True);
            Assert.That(GovernanceSession.Current.IsDropped(2), Is.False, "the main municipality's government is not theirs");
            Assert.That(GovernanceSession.Allows(2, Permissions.FinanceTaxes), Is.False);
        }

        // ---- saves -----------------------------------------------------------------

        [Test]
        public void NeighbourGovernmentsSurviveASave()
        {
            GovernanceState home = StartFrom(Lobby(), 1);
            byte[] saved = SaveSection(home);

            GovernanceSession.EndGame();
            GovernanceSession.LocalPlayer = 2;
            GovernanceSession.PendingLoad = saved;
            GovernanceState loaded = GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
            Assert.That(loaded.Head, Is.EqualTo(0));
            Assert.That(GovernanceSession.For(North)?.Head, Is.EqualTo(1));
            Assert.That(GovernanceSession.MunicipalityOf(2), Is.EqualTo(North));
            Assert.That(GovernanceSession.Local.Holds(2, "treasurer"), Is.True, "a joiner from the save is in their own government");
            Assert.That(SaveSection(loaded), Is.EqualTo(saved), "a loaded game saves to the same bytes");
        }

        [Test]
        public void HostileMunicipalityBytesAreRefused()
        {
            GovernanceState home = StartFrom(Lobby(), 0);
            byte[] state;
            using (var m = new MemoryStream())
            {
                using (var o = new BinaryWriter(m)) home.Write(o);
                state = m.ToArray();
            }

            byte[] With(System.Action<BinaryWriter> block)
            {
                using var m = new MemoryStream();
                using (var o = new BinaryWriter(m))
                {
                    o.Write(state);
                    block(o);
                }

                return m.ToArray();
            }

            var hostile = new List<byte[]>
            {
                With(o => o.Write((byte)99)),                                                      // unknown layout
                With(o => { o.Write((byte)1); o.Write(int.MaxValue); }),                           // too many neighbours
                With(o => { o.Write((byte)1); o.Write(1); o.Write(Home); home.Write(o); }),          // the main municipality as a neighbour
                With(o => { o.Write((byte)1); o.Write(0); o.Write(1); o.Write(5); o.Write(North); }), // a seat in a neighbour with no government
                With(o => { o.Write((byte)1); o.Write(0); o.Write(int.MaxValue); }),               // too many seats
                With(o => { o.Write((byte)1); o.Write(0); }),                                      // cut short
            };

            foreach (byte[] bytes in hostile)
            {
                GovernanceSession.EndGame();
                GovernanceSession.PendingLoad = bytes;
                Assert.That(() => GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs), Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<EndOfStreamException>());
            }
        }

        // ---- the top bar ---------------------------------------------------------------

        [Test]
        public void TheTopBarFollowsTheLocalPlayersMunicipality()
        {
            NeighbourSet neighbours = NeighbourSet.Seed(TerritorySet.Default(8000, 8000), 7);
            byte first = neighbours.At(0).Number;
            LobbyState s = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, "") });
            Ok(s, LobbyChange.Join(0, 1, "Bea"));
            Ok(s, LobbyChange.ListMunicipality(0, first, neighbours.At(0).Name));
            Ok(s, LobbyChange.Seat(0, 1, first));
            Ok(s, LobbyChange.SetReady(1, true));

            StartFrom(s, 0);
            Assert.That(LocalMunicipality.IsNeighbour, Is.False, "Ana's machine");
            Assert.That(LocalMunicipality.NeighbourResidents(neighbours), Is.EqualTo(-1));

            GovernanceSession.LocalPlayer = 1;
            Assert.That(LocalMunicipality.IsNeighbour, Is.True, "Bea's machine");
            Assert.That(LocalMunicipality.Number, Is.EqualTo(first));
            Assert.That(LocalMunicipality.NeighbourResidents(neighbours), Is.EqualTo(neighbours.At(0).Population));
            Assert.That(LocalMunicipality.NeighbourName(neighbours), Is.EqualTo(string.IsNullOrEmpty(neighbours.At(0).Name) ? null : neighbours.At(0).Name));
        }
    }
}
