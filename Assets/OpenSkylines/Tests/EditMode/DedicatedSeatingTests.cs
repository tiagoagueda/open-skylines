using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Multiplayer;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// A dedicated server's seating plan (#448, <c>-osroles</c>; docs/MULTIPLAYER.md
    /// "Lobby"): reading it, hostile or wrong text refused, and the lobby
    /// seating the players it names as they come.
    /// </summary>
    public class DedicatedSeatingTests
    {
        const byte Home = LobbyState.GovernedMunicipality;

        /// <summary>The dedicated server's side of the session: the roster is set by the test, sends go nowhere.</summary>
        sealed class ServerLink : ILobbyLink
        {
            public readonly List<LobbyMember> Roster = new List<LobbyMember>();
            public LobbySessionKind Kind => LobbySessionKind.Server;
            public int LocalPlayer => LobbyState.DedicatedServer;
            public int Coordinator => LobbyState.DedicatedServer;
            public IReadOnlyList<LobbyMember> Members => Roster;
            public void Send(byte[] data) { }
            public event Action<int, byte[]> Received { add { } remove { } }

            public void Come(int number, string name) => Roster.Add(new LobbyMember { Number = number, Name = name, Connected = true });
            public void Go(int number) => Roster.RemoveAll(m => m.Number == number);
        }

        static LobbyController Server(ServerLink link, DedicatedSeating plan) =>
            new LobbyController(link, LobbyState.Create(LobbySessionKind.Server, null, new[] { (Home, "") }, dedicated: true)) { Seating = plan };

        static DedicatedSeating Plan(string text)
        {
            var errors = new List<string>();
            DedicatedSeating plan = DedicatedSeating.Parse(text, errors);
            Assert.That(plan, Is.Not.Null, string.Join("; ", errors));
            return plan;
        }

        [Test]
        public void ReadsNamesSlotsOfficesAndComments()
        {
            DedicatedSeating plan = Plan("# who does what\r\nAna = MAYOR\nRui=treasurer, #3=watch; Eva=transport\n#\n");
            Assert.That(plan.Seats.Count, Is.EqualTo(4));
            Assert.That(plan.NamesAMayor, Is.True);
            Assert.That(plan.Seats[0].Name, Is.EqualTo("Ana"));
            Assert.That(plan.Seats[0].IsHead, Is.True);
            Assert.That(plan.Seats[1].Office, Is.EqualTo("treasurer"));
            Assert.That(plan.Seats[2].Player, Is.EqualTo(2));
            Assert.That(plan.Seats[2].Watch, Is.True);
            Assert.That(plan.Seats[3].Office, Is.EqualTo("transport"));
        }

        [Test]
        public void RefusesTwoMayorsAndWrongEntries()
        {
            foreach (string bad in new[]
                     {
                         "Ana=mayor,Eva=head", "Ana", "=mayor", "Ana=", "#0=mayor", "#17=mayor", "#x=mayor", "Ana=Treasurer!", "Ana=fin*",
                         "Ana=mayor,ana=watch", "\u0001bad=mayor", new string('a', 40) + "=mayor", "Ana=" + new string('a', 80),
                     })
            {
                var errors = new List<string>();
                Assert.That(DedicatedSeating.Parse(bad, errors), Is.Null, bad);
                Assert.That(errors, Is.Not.Empty, bad);
            }
        }

        [Test]
        public void BoundsTheTextAndTheEntries()
        {
            var errors = new List<string>();
            Assert.That(DedicatedSeating.Parse(new string(' ', DedicatedSeating.MaxTextChars + 1), errors), Is.Null);
            Assert.That(DedicatedSeating.Parse(null, errors), Is.Null);

            var many = new List<string>();
            for (int i = 0; i < DedicatedSeating.MaxEntries + 1; i++) many.Add("p" + i + "=watch");
            errors.Clear();
            Assert.That(DedicatedSeating.Parse(string.Join(",", many), errors), Is.Null);
            Assert.That(errors, Is.Not.Empty);
        }

        [Test]
        public void ReadsTheSwitchInlineOrFromAFile()
        {
            var errors = new List<string>();
            Assert.That(DedicatedSeating.FromSwitch("Ana=mayor", errors).NamesAMayor, Is.True);
            string path = Path.Combine(Path.GetTempPath(), "osroles-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                File.WriteAllText(path, "# roles\nRui=treasurer\n");
                DedicatedSeating plan = DedicatedSeating.FromSwitch(path, errors);
                Assert.That(errors, Is.Empty);
                Assert.That(plan.Seats.Count, Is.EqualTo(1));
                Assert.That(plan.NamesAMayor, Is.False);
            }
            finally
            {
                File.Delete(path);
            }

            Assert.That(DedicatedSeating.FromSwitch(path, errors), Is.Null, "a missing file");
            Assert.That(DedicatedSeating.FromSwitch("", errors), Is.Null);
        }

        [Test]
        public void SeatsThePlayersThePlanNamesAsTheyCome()
        {
            var link = new ServerLink();
            LobbyController s = Server(link, Plan("Ana=mayor, rui=treasurer, #2=watch"));

            link.Come(0, "Eva");   // no entry: watches, since the plan names a mayor
            s.Poll();
            Assert.That(s.State.SeatOf(0), Is.Null);
            Assert.That(s.Seating.StartProblem(s.State), Is.Not.Null, "waits for the planned mayor");

            link.Come(1, "Rui");   // by name, ignoring case; slot #2 is player 1, and a slot comes first: watches
            s.Poll();
            Assert.That(s.State.SeatOf(1), Is.Null, "#2=watch wins over the name");

            link.Come(2, "Rui");
            link.Come(3, "ANA");
            s.Poll();
            Assert.That(s.State.SeatOf(2).Office, Is.EqualTo("treasurer"));
            Assert.That(s.State.HeadOf(Home), Is.EqualTo(3));
            Assert.That(s.Seating.StartProblem(s.State), Is.Null);
            Assert.That(s.State.StartProblems(), Is.Empty);

            // The mayor leaves before the start: unseated, nobody else takes it, and back on return.
            link.Go(3);
            s.Poll();
            Assert.That(s.State.HeadOf(Home), Is.EqualTo(-1));
            Assert.That(s.Seating.StartProblem(s.State), Is.Not.Null);
            link.Come(3, "Ana");
            s.Poll();
            Assert.That(s.State.HeadOf(Home), Is.EqualTo(3));

            // Settled: another poll changes nothing.
            uint revision = s.State.Revision;
            s.Poll();
            Assert.That(s.State.Revision, Is.EqualTo(revision));
        }

        [Test]
        public void WithoutAMayorInThePlanTheFirstPlayerWithNoEntryIsMayor()
        {
            var link = new ServerLink();
            LobbyController s = Server(link, Plan("Rui=treasurer, Eva=watch"));
            link.Come(0, "Rui");
            link.Come(1, "Eva");
            link.Come(2, "Ana");
            s.Poll();
            Assert.That(s.State.SeatOf(0).Office, Is.EqualTo("treasurer"));
            Assert.That(s.State.SeatOf(1), Is.Null);
            Assert.That(s.State.HeadOf(Home), Is.EqualTo(2));
            Assert.That(s.Seating.StartProblem(s.State), Is.Null);
        }

        [Test]
        public void WithoutAPlanTheFirstPlayerIsMayorAsBefore()
        {
            var link = new ServerLink();
            LobbyController s = Server(link, null);
            link.Come(0, "Rui");
            link.Come(1, "Ana");
            s.Poll();
            Assert.That(s.State.HeadOf(Home), Is.EqualTo(0));
            Assert.That(s.State.SeatOf(1), Is.Null);
        }
    }
}
