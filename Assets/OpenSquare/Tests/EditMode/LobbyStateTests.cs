using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Multiplayer;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Territory;

namespace OpenSquare.Tests
{
    /// <summary>
    /// The multiplayer lobby (issues #374, #338): assignments and their rules,
    /// who may change what, the coordinator and its hand-over, the wire format
    /// and malformed bytes, and applying a finished lobby to the game start.
    /// Plain C#; runs in Unity and with <c>dotnet test DotNet/OpenSquare.Pure.sln</c>.
    /// </summary>
    public class LobbyStateTests
    {
        const byte Home = LobbyState.GovernedMunicipality;
        const byte North = 2, South = 3;

        static LobbyState Mesh() => LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, "Lisboa"), (North, "Loures"), (South, "Almada") });

        static void Ok(LobbyState s, LobbyChange c) => Assert.That(s.Sequence(c), Is.Null, c.ToString());

        static LobbyState WithPlayers(int count)
        {
            LobbyState s = Mesh();
            for (int n = 1; n < count; n++) Ok(s, LobbyChange.Join(0, n, "P" + n));
            return s;
        }

        /// <summary>The governed one: a mayor and two appointed roles, one territorial.</summary>
        static GovernanceDefinition Town()
        {
            IReadOnlyDictionary<string, object> Map(params (string key, object value)[] e) => e.ToDictionary(x => x.key, x => x.value);
            IReadOnlyList<object> List(params object[] items) => items;
            return GovernanceReader.Read(new DataTable(Map(
                ("id", "town"),
                ("levels", List(Map(("id", "town"), ("kind", "municipality")), Map(("id", "parish"), ("kind", "sub_municipal"), ("parent", "town")))),
                ("bodies", List(Map(("id", "council"), ("level", "town")))),
                ("offices", List(
                    Map(("id", "mayor"), ("level", "town"), ("head", true), ("playable", true), ("body", "council"), ("elected_by", "council"), ("permissions", List("*"))),
                    Map(("id", "treasurer"), ("level", "town"), ("appointed_by", "mayor"), ("playable", true), ("permissions", List("finance.*"))),
                    Map(("id", "transport"), ("level", "town"), ("appointed_by", "mayor"), ("playable", true), ("permissions", List("transport.*"))),
                    Map(("id", "clerk"), ("level", "town"), ("appointed_by", "mayor"), ("playable", false), ("permissions", List("finance.fees"))),
                    Map(("id", "parish_head"), ("level", "parish"), ("appointed_by", "mayor"), ("playable", true), ("permissions", List("roads.build"))),
                    Map(("id", "councillor"), ("level", "town"), ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 9.0),
                        ("permissions", List("politics.vote"))))),
                ("opposition_office", "councillor")), "test"), "test");
        }

        // ---- the model and its rules ---------------------------------------------

        [Test]
        public void ANewLobbySeatsTheCreatorAsMayorAndLeavesNeighboursStatic()
        {
            LobbyState s = Mesh();
            Assert.That(s.Coordinator, Is.EqualTo(0));
            Assert.That(s.Player(0).Creator, Is.True);
            Assert.That(s.HeadOf(Home), Is.EqualTo(0));
            Assert.That(s.RunnerOf(Home), Is.EqualTo(MunicipalityRunner.Humans));
            Assert.That(s.RunnerOf(North), Is.EqualTo(MunicipalityRunner.Static));
            Assert.That(s.CanStart(Town()), Is.True);
        }

        [Test]
        public void APlayerHoldsOneSeatAndSeatingMovesThem()
        {
            LobbyState s = WithPlayers(2);
            Ok(s, LobbyChange.Seat(0, 1, Home, "treasurer"));
            Ok(s, LobbyChange.Seat(0, 1, Home, "transport"));
            Assert.That(s.Seats.Count(x => x.Player == 1), Is.EqualTo(1));
            Assert.That(s.SeatOf(1).Office, Is.EqualTo("transport"));
            Ok(s, LobbyChange.Seat(0, 1, North));
            Assert.That(s.SeatsIn(Home).Any(x => x.Player == 1), Is.False);
            Assert.That(s.HeadOf(North), Is.EqualTo(1));
        }

        [Test]
        public void AMunicipalityHasOneHead()
        {
            LobbyState s = WithPlayers(2);
            Assert.That(s.Sequence(LobbyChange.Seat(0, 1, Home)), Is.Not.Null);
            Ok(s, LobbyChange.Unseat(0, 0));
            Ok(s, LobbyChange.Seat(0, 1, Home));
            Assert.That(s.HeadOf(Home), Is.EqualTo(1));
        }

        [Test]
        public void OnlyTheCoordinatorAssigns()
        {
            LobbyState s = WithPlayers(3);
            uint before = s.Revision;
            Assert.That(s.Sequence(LobbyChange.Seat(1, 2, Home, "treasurer")), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.SetFallback(1, North, MunicipalityRunner.AiMayor)), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.Remove(1, 2)), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.Join(1, 5, "X")), Is.Not.Null);
            Assert.That(s.Revision, Is.EqualTo(before), "refused changes leave the lobby as it was");
            Assert.That(s.SeatOf(2), Is.Null);
        }

        [Test]
        public void PlayersSetTheirOwnReadyAndName()
        {
            LobbyState s = WithPlayers(3);
            Assert.That(s.Sequence(new LobbyChange { Kind = LobbyChangeKind.Ready, Issuer = 1, Player = 2, Flag = true }), Is.Not.Null);
            Ok(s, LobbyChange.SetReady(2, true));
            Ok(s, LobbyChange.Rename(2, 2, "  Rita "));
            Assert.That(s.Player(2).Name, Is.EqualTo("Rita"));
            Assert.That(s.Sequence(LobbyChange.Rename(1, 2, "Not yours")), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.Rename(2, 2, "bad\u0001name")), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.Rename(2, 2, new string('a', 33))), Is.Not.Null);
        }

        [Test]
        public void ChangingAssignmentsClearsReady()
        {
            LobbyState s = WithPlayers(3);
            Ok(s, LobbyChange.SetReady(1, true));
            Ok(s, LobbyChange.SetReady(2, true));
            Ok(s, LobbyChange.Rename(0, 0, "Ana Maria"));
            Assert.That(s.Player(1).Ready, Is.True, "a name is not an assignment");
            Ok(s, LobbyChange.SetFallback(0, North, MunicipalityRunner.AiMayor));
            Assert.That(s.Players.Any(p => p.Ready), Is.False);
            Ok(s, LobbyChange.SetReady(1, true));
            Ok(s, LobbyChange.Seat(0, 2, Home, "treasurer"));
            Assert.That(s.Player(1).Ready, Is.False);
        }

        [Test]
        public void TheMainMunicipalityIsNeverStatic()
        {
            LobbyState s = Mesh();
            Assert.That(s.Sequence(LobbyChange.SetFallback(0, Home, MunicipalityRunner.Static)), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.SetFallback(0, North, MunicipalityRunner.Humans)), Is.Not.Null);
            Assert.That(s.Sequence(LobbyChange.SetFallback(0, 77, MunicipalityRunner.AiMayor)), Is.Not.Null);
        }

        [Test]
        public void AChangeOnAnOlderLobbyIsNotApplied()
        {
            LobbyState s = WithPlayers(2);
            LobbyChange c = LobbyChange.SetReady(1, true);
            c.Revision = s.Revision - 1;
            Assert.That(s.Apply(c), Is.Not.Null);
            c.Revision = s.Revision;
            Assert.That(s.Apply(c), Is.Null);
        }

        [Test]
        public void StartNeedsEveryoneReadySeatedPlayersConnectedAndTheCoordinatorSeated()
        {
            LobbyState s = WithPlayers(3);
            Ok(s, LobbyChange.Seat(0, 1, Home, "treasurer"));
            Assert.That(s.CanStart(), Is.False, "nobody else is ready");
            Ok(s, LobbyChange.SetReady(1, true));
            Ok(s, LobbyChange.SetReady(2, true));
            Assert.That(s.StartProblems(Town()), Is.Empty, "an unseated spectator may be in the lobby");

            Ok(s, LobbyChange.Leave(1, 1));
            Assert.That(s.CanStart(), Is.False, "a seated player left");
            Ok(s, LobbyChange.Join(0, 1, "P1"));
            Ok(s, LobbyChange.SetReady(1, true));
            Assert.That(s.CanStart(), Is.True, "they came back to their seat");

            Ok(s, LobbyChange.Unseat(0, 0));
            Ok(s, LobbyChange.SetReady(1, true));
            Ok(s, LobbyChange.SetReady(2, true));
            Assert.That(s.CanStart(), Is.False, "the coordinator must run something");
        }

        [Test]
        public void SeatsAreCheckedAgainstTheHierarchy()
        {
            GovernanceDefinition town = Town();
            LobbyState s = WithPlayers(3);
            Ok(s, LobbyChange.Seat(0, 1, Home, "clerk"));
            Assert.That(s.CanStart(town), Is.False, "not playable");
            Ok(s, LobbyChange.Seat(0, 1, Home, "nonsense"));
            Assert.That(s.CanStart(town), Is.False, "no such office");
            Ok(s, LobbyChange.Seat(0, 1, Home, "parish_head"));
            Assert.That(s.SeatProblem(town, Home, "parish_head", 0, 1), Is.Not.Null, "a territorial office needs a district");
            Ok(s, LobbyChange.Seat(0, 1, Home, "treasurer"));
            Assert.That(s.SeatProblem(town, Home, "treasurer", 0, 2), Is.Not.Null, "one treasurer");
            Assert.That(s.SeatProblem(town, Home, "mayor", 0, 2), Is.Not.Null, "the head is seated as the head");
            Assert.That(s.Sequence(LobbyChange.Seat(0, 2, Home, "Bad Id")), Is.Not.Null);
        }

        [Test]
        public void PlayersMayGovernANeighbour()
        {
            // Issue #442: a neighbour the lobby lists gets a government of its own (NeighbourGovernmentTests).
            LobbyState s = WithPlayers(2);
            Ok(s, LobbyChange.Seat(0, 1, North));
            Ok(s, LobbyChange.SetReady(1, true));
            Assert.That(s.CanStart(Town()), Is.True);
        }

        // ---- the coordinator -------------------------------------------------------

        [Test]
        public void AMeshCoordinatorHandsOverToTheLowestConnectedPlayer()
        {
            LobbyState s = WithPlayers(3);
            Assert.That(s.Sequence(LobbyChange.Leave(2, 0)), Is.Not.Null, "player 2 is not who coordinates after 0");
            Ok(s, LobbyChange.Leave(1, 0));
            Assert.That(s.Coordinator, Is.EqualTo(1));
            Ok(s, LobbyChange.Seat(1, 2, Home, "treasurer"));
            Assert.That(s.Sequence(LobbyChange.Seat(0, 2, Home, "transport")), Is.Not.Null, "the old coordinator is gone");
            Ok(s, LobbyChange.Join(1, 0, "Ana"));
            Assert.That(s.Coordinator, Is.EqualTo(0), "the lowest connected number coordinates again");
        }

        [Test]
        public void AServerAlwaysCoordinates()
        {
            LobbyState s = LobbyState.Create(LobbySessionKind.Server, "Host", new[] { (Home, "") });
            Ok(s, LobbyChange.Join(0, 1, "P1"));
            Assert.That(s.Coordinator, Is.EqualTo(0));
            Ok(s, LobbyChange.Leave(0, 0));
            Assert.That(s.Coordinator, Is.EqualTo(0), "a server never hands over");
            Assert.That(s.CanStart(), Is.False, "nobody is coordinating");
        }

        [Test]
        public void ADedicatedServerCoordinatesWithoutAMunicipality()
        {
            LobbyState s = LobbyState.Create(LobbySessionKind.Server, null, new[] { (Home, ""), (North, "") }, dedicated: true);
            int server = LobbyState.DedicatedServer;
            Assert.That(s.Players, Is.Empty);
            Assert.That(s.Coordinator, Is.EqualTo(server));
            Assert.That(s.CanStart(), Is.False, "nobody runs anything");
            Ok(s, LobbyChange.Join(server, 0, "Ana"));
            Ok(s, LobbyChange.Join(server, 1, "Rui"));
            Ok(s, LobbyChange.Seat(server, 0, Home));
            Ok(s, LobbyChange.Seat(server, 1, Home, "treasurer"));
            Ok(s, LobbyChange.SetFallback(server, North, MunicipalityRunner.AiMayor));
            Ok(s, LobbyChange.SetReady(0, true));
            Ok(s, LobbyChange.SetReady(1, true));
            Assert.That(s.StartProblems(Town()), Is.Empty);
            Assert.That(s.Sequence(LobbyChange.Seat(0, 1, Home, "transport")), Is.Not.Null, "players do not assign");
            Ok(s, LobbyChange.Leave(server, 1));
            Assert.That(s.Player(1).Connected, Is.False);
        }

        [Test]
        public void EveryPeerApplyingTheSameChangesEndsTheSame()
        {
            LobbyState coordinator = Mesh();
            LobbyState peer = coordinator.Clone();
            var sent = new List<byte[]>();
            void Send(LobbyChange c)
            {
                Assert.That(coordinator.Sequence(c), Is.Null);
                using (var ms = new MemoryStream())
                using (var w = new BinaryWriter(ms))
                {
                    c.Write(w);
                    sent.Add(ms.ToArray());
                }
            }

            Send(LobbyChange.Join(0, 1, "Rui"));
            Send(LobbyChange.Seat(0, 1, Home, "transport"));
            Send(LobbyChange.SetReady(1, true));
            foreach (byte[] b in sent)
            {
                using (var r = new BinaryReader(new MemoryStream(b)))
                {
                    Assert.That(peer.Apply(LobbyChange.Read(r)), Is.Null);
                }
            }

            Assert.That(peer.ToBytes(), Is.EqualTo(coordinator.ToBytes()));
        }

        // ---- bytes -----------------------------------------------------------------

        [Test]
        public void WriteAndReadRoundTrip()
        {
            LobbyState s = WithPlayers(4);
            Ok(s, LobbyChange.Seat(0, 1, Home, "treasurer"));
            Ok(s, LobbyChange.Seat(0, 2, Home, "parish_head", 3));
            Ok(s, LobbyChange.SetFallback(0, South, MunicipalityRunner.AiMayor));
            Ok(s, LobbyChange.Leave(3, 3));
            Ok(s, LobbyChange.SetReady(1, true));
            byte[] bytes = s.ToBytes();
            LobbyState back = LobbyState.TryRead(bytes, out string error);
            Assert.That(error, Is.Null);
            Assert.That(back.ToBytes(), Is.EqualTo(bytes));
            Assert.That(back.ToString(), Is.EqualTo(s.ToString()));
            Assert.That(back.Municipality(North).Name, Is.EqualTo("Loures"));
            Assert.That(back.SeatOf(2).Territory, Is.EqualTo(3));
            Assert.That(back.Player(3).Connected, Is.False);
            Assert.That(back.Player(1).Ready, Is.True);

            LobbyState server = LobbyState.Create(LobbySessionKind.Server, null, new[] { (Home, "") }, dedicated: true);
            LobbyState serverBack = LobbyState.TryRead(server.ToBytes(), out error);
            Assert.That(serverBack.Coordinator, Is.EqualTo(LobbyState.DedicatedServer));
        }

        [Test]
        public void TheCityNameIsKeptOnTheWireAndTheLobbyShowsIt()
        {
            LobbyState named = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, "Lisboa") }, cityName: " Nova Lisboa ");
            Assert.That(named.CityName, Is.EqualTo("Nova Lisboa"));
            Assert.That(named.CityLabel, Is.EqualTo("Nova Lisboa"));

            LobbyState back = LobbyState.TryRead(named.ToBytes(), out string error);
            Assert.That(error, Is.Null);
            Assert.That(back.CityName, Is.EqualTo("Nova Lisboa"), "a joiner gets the name");
            Assert.That(back.Clone().CityName, Is.EqualTo("Nova Lisboa"));

            LobbyState unnamed = Mesh();
            Assert.That(unnamed.CityName, Is.Empty);
            Assert.That(unnamed.CityLabel, Is.EqualTo("Lisboa"), "the municipality's name when the city has none");

            Assert.That(LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, "") }, cityName: new string('x', 300)).CityName, Is.Empty, "too long: none");
        }

        [Test]
        public void MalformedBytesAreRefused()
        {
            byte[] good = WithPlayers(3).ToBytes();
            Assert.That(LobbyState.TryRead(null, out _), Is.Null);
            Assert.That(LobbyState.TryRead(new byte[0], out _), Is.Null);
            for (int cut = 0; cut < good.Length; cut++)
            {
                Assert.That(LobbyState.TryRead(good.Take(cut).ToArray(), out string error), Is.Null, "cut at " + cut);
                Assert.That(error, Is.Not.Null);
            }

            // Every single-byte corruption either reads as a sound lobby or is refused: never throws anything else.
            for (int k = 0; k < good.Length; k++)
            {
                foreach (byte v in new byte[] { 0x00, 0x7F, 0xFF })
                {
                    byte[] bad = (byte[])good.Clone();
                    bad[k] = v;
                    LobbyState read = LobbyState.TryRead(bad, out _);
                    if (read != null) Assert.That(read.Players.Count(), Is.LessThanOrEqualTo(LobbyState.MaxPlayers));
                }
            }

            // A huge count is refused before anything is allocated for it.
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(0x424C534Fu);
                w.Write((byte)LobbyState.WireVersion);
                w.Write((byte)0);
                w.Write(LobbyState.NoCoordinator);
                w.Write(0u);
                w.Write((byte)0);
                w.Write((ushort)0);   // the city's name (version 3): none
                w.Write((byte)200);
                Assert.That(LobbyState.TryRead(ms.ToArray(), out string error), Is.Null);
                Assert.That(error, Does.Contain("too many"));
            }

            // A long string length.
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(0x424C534Fu);
                w.Write((byte)LobbyState.WireVersion);
                w.Write((byte)0);
                w.Write(LobbyState.NoCoordinator);
                w.Write(0u);
                w.Write((byte)0);
                w.Write((ushort)0);   // the city's name (version 3): none
                w.Write((byte)1);
                w.Write((byte)0);
                w.Write((ushort)60000);
                Assert.That(LobbyState.TryRead(ms.ToArray(), out _), Is.Null);
            }

            // Two heads in one municipality.
            LobbyState two = WithPlayers(2);
            byte[] b = two.ToBytes();
            using (var r = new BinaryReader(new MemoryStream(b)))
            {
                Assert.That(LobbyState.Read(r).HeadOf(Home), Is.EqualTo(0));
            }

            Ok(two, LobbyChange.Seat(0, 1, North));
            byte[] withNorth = two.ToBytes();
            withNorth[withNorth.Length - 4] = Home;   // the second seat's municipality: now a second head at home
            Assert.That(LobbyState.TryRead(withNorth, out _), Is.Null);
        }

        [Test]
        public void MalformedChangesAreRefused()
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            LobbyChange.Seat(0, 1, Home, "treasurer").Write(w);
            byte[] good = ms.ToArray();
            for (int cut = 0; cut < good.Length; cut++)
            {
                using (var r = new BinaryReader(new MemoryStream(good.Take(cut).ToArray())))
                {
                    Assert.Throws<InvalidDataException>(() => LobbyChange.Read(r), "cut at " + cut);
                }
            }

            byte[] badKind = (byte[])good.Clone();
            badKind[1] = 99;
            using (var r = new BinaryReader(new MemoryStream(badKind)))
            {
                Assert.Throws<InvalidDataException>(() => LobbyChange.Read(r));
            }
        }

        // ---- applying to the game --------------------------------------------------

        [Test]
        public void SinglePlayerIsTheDefault()
        {
            LobbyStartPlan plan = LobbyStart.Plan(LobbyState.SinglePlayer("Ana"), 0);
            Assert.That(plan.LocalPlayer, Is.EqualTo(GovernanceActors.LocalPlayer));
            Assert.That(plan.Vacancies, Is.EqualTo(VacancyPolicy.AppointerActs));
            Assert.That(plan.Head, Is.EqualTo(0));
            Assert.That(plan.Roles, Is.Empty);
            Assert.That(plan.GovernedNeighbours, Is.Empty);
            Assert.That(plan.Multiplayer, Is.False);

            var state = new GovernanceState(Town(), plan.Vacancies);
            Assert.That(LobbyStart.ApplyToGovernance(state, plan), Is.Empty);
            Assert.That(state.Head, Is.EqualTo(0));
            Assert.That(state.Allows(0, Permissions.FinanceTaxes), Is.True, "the mayor runs every vacant office");
        }

        [Test]
        public void CoOpSeatsTheTeamAndLetsTheAiRunTheRest()
        {
            LobbyState s = WithPlayers(3);
            Ok(s, LobbyChange.Seat(0, 1, Home, "treasurer"));
            Ok(s, LobbyChange.Seat(0, 2, Home, "parish_head", 4));
            Ok(s, LobbyChange.SetFallback(0, South, MunicipalityRunner.AiMayor));

            LobbyStartPlan mine = LobbyStart.Plan(s, 1), theirs = LobbyStart.Plan(s, 2);
            Assert.That(mine.LocalPlayer, Is.EqualTo(1));
            Assert.That(mine.Vacancies, Is.EqualTo(VacancyPolicy.Ai));
            Assert.That(mine.GovernedNeighbours, Is.EqualTo(new byte[] { South }));
            Assert.That(mine.Multiplayer, Is.True);

            var a = new GovernanceState(Town(), mine.Vacancies);
            var b = new GovernanceState(Town(), theirs.Vacancies);
            Assert.That(LobbyStart.ApplyToGovernance(a, mine), Is.Empty);
            LobbyStart.ApplyToGovernance(b, theirs);
            Assert.That(a.Head, Is.EqualTo(0));
            Assert.That(a.Holds(1, "treasurer"), Is.True);
            Assert.That(a.TerritoryOf(2, "parish_head"), Is.EqualTo(4));
            Assert.That(a.Allows(0, Permissions.TransportLines), Is.True, "the mayor's own grants");
            Assert.That(a.Allows(1, Permissions.TransportLines), Is.False, "the treasurer has only their office's tools");
            Assert.That(a.RunByAi("transport"), Is.True, "nobody took transport: the AI runs it");
            Assert.That(a.Host, Is.EqualTo(0));

            using (var ma = new MemoryStream())
            using (var mb = new MemoryStream())
            {
                a.Write(new BinaryWriter(ma));
                b.Write(new BinaryWriter(mb));
                Assert.That(ma.ToArray(), Is.EqualTo(mb.ToArray()), "every machine seats the same government");
            }
        }

        [Test]
        public void AnAiMayorWithHumanRoles()
        {
            LobbyState s = WithPlayers(2);
            Ok(s, LobbyChange.Seat(0, 0, Home, "treasurer"));
            Ok(s, LobbyChange.Seat(0, 1, Home, "transport"));
            LobbyStartPlan plan = LobbyStart.Plan(s, 0);
            Assert.That(plan.Head, Is.EqualTo(GovernanceActors.Ai));
            var state = new GovernanceState(Town(), plan.Vacancies);
            LobbyStart.ApplyToGovernance(state, plan);
            Assert.That(state.Head, Is.EqualTo(GovernanceActors.Ai));
            Assert.That(state.Holds(0, "treasurer") && state.Holds(1, "transport"), Is.True);
        }

        [Test]
        public void SeatsTheHierarchyRefusesAreSkipped()
        {
            LobbyState s = WithPlayers(3);
            Ok(s, LobbyChange.Seat(0, 1, Home, "clerk"));
            Ok(s, LobbyChange.Seat(0, 2, Home, "nonsense"));
            var state = new GovernanceState(Town(), VacancyPolicy.Ai);
            List<string> skipped = LobbyStart.ApplyToGovernance(state, LobbyStart.Plan(s, 0));
            Assert.That(skipped, Is.EqualTo(new[] { "1:clerk", "2:nonsense" }));
            Assert.That(state.OfficesOf(1), Is.Empty);
        }

        [Test]
        public void AiMayorNeighboursBecomeFullySimulated()
        {
            NeighbourSet set = NeighbourSet.Seed(TerritorySet.Default(8000, 8000), 7);
            Assert.That(set.Count, Is.GreaterThan(0), "the default territory has neighbours");
            byte first = set.At(0).Number;
            LobbyState s = LobbyState.Create(LobbySessionKind.Mesh, "Ana", new[] { (Home, ""), (first, set.At(0).Name) });
            Ok(s, LobbyChange.SetFallback(0, first, MunicipalityRunner.AiMayor));
            LobbyStartPlan plan = LobbyStart.Plan(s, 0);
            Assert.That(LobbyStart.ApplyToNeighbours(set, plan), Is.EqualTo(1));
            Assert.That(set.IsGoverned(first), Is.True);
            Assert.That(set.Summed.Any(n => n.Number == first), Is.False);
        }

        [Test]
        public void ArmingSetsTheSessionAndSeatsTheNextGovernment()
        {
            LobbyState s = WithPlayers(2);
            Ok(s, LobbyChange.Seat(0, 1, Home, "treasurer"));
            try
            {
                LobbyStart.Arm(LobbyStart.Plan(s, 1));
                Assert.That(GovernanceSession.LocalPlayer, Is.EqualTo(1));
                Assert.That(GovernanceSession.NextVacancies, Is.EqualTo(VacancyPolicy.Ai));
                GovernanceState state = GovernanceSession.Start(Town(), GovernanceSession.NextVacancies);
                Assert.That(state.Holds(1, "treasurer"), Is.True);
                Assert.That(state.Head, Is.EqualTo(0));
                GovernanceState next = GovernanceSession.Start(Town(), VacancyPolicy.AppointerActs);
                Assert.That(next.Holds(1, "treasurer"), Is.False, "applied once");
            }
            finally
            {
                LobbyStart.Disarm();
                GovernanceSession.EndGame();
                GovernanceSession.NextVacancies = VacancyPolicy.AppointerActs;
            }
        }
    }
}
