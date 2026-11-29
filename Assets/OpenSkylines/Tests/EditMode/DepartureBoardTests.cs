using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>A stop's departure board (#676), the fleet summed by type (#613), and a helicopter line's name and colour (#828).</summary>
    public class DepartureBoardTests
    {
        // A loop of four places, two minutes a leg; vehicles rest 60 s at place 0.
        static readonly float[] Legs = { 120f, 120f, 120f, 120f };
        static readonly int[] Termini = { 0 };

        static List<BoardDeparture> Board(int headway, List<BoardVehicle> vehicles, int[] places, int each = 2, float since = -1f) =>
            DepartureBoard.Estimate(7, Legs, Termini, 60f, headway, _ => since, vehicles, places, each);

        [Test]
        public void AVehicleOnItsWayCountsDownTheLegsBetween()
        {
            var vehicles = new List<BoardVehicle> { new BoardVehicle { At = 1, OnLeg = true, LegElapsedSeconds = 30f } };
            List<BoardDeparture> board = Board(600, vehicles, new[] { 3 });
            // 90 s to place 2, a leg to place 3; the round after: three more legs, the layover, and the leg back to 3.
            Assert.That(board.Select(d => d.Seconds), Is.EqualTo(new[] { 210f, 210f + 480f + 60f }));
            Assert.That(board.All(d => d.Line == 7 && d.Place == 3 && d.Vehicle == 0), Is.True);
        }

        [Test]
        public void AStandingVehicleLeavesWhenReadyAndATerminusKeepsTheHeadway()
        {
            var vehicles = new List<BoardVehicle>
            {
                new BoardVehicle { At = 0, WaitSeconds = 10f },
                new BoardVehicle { At = 0, WaitSeconds = 20f },
            };
            List<BoardDeparture> board = Board(300, vehicles, new[] { 0 }, 2, since: 100f);
            Assert.That(board.Select(d => d.Seconds), Is.EqualTo(new[] { 200f, 500f }), "200 s after the last one left, then the headway apart");
            Assert.That(board[0].Vehicle, Is.Not.EqualTo(board[1].Vehicle));
            Assert.That(Board(0, vehicles, new[] { 0 }), Is.Empty, "nothing leaves a terminus while the line does not run");
        }

        [Test]
        public void WhileNotRunningAVehicleStillOnTheWayRunsOnToTheTerminus()
        {
            var vehicles = new List<BoardVehicle> { new BoardVehicle { At = 1, OnLeg = true } };
            Assert.That(Board(0, vehicles, new[] { 3 }).Select(d => d.Seconds), Is.EqualTo(new[] { 240f }));
        }

        [Test]
        public void DeparturesComeSoonestFirstFromEveryPlaceOfTheStopAndTheDepotsVehiclesWait()
        {
            var vehicles = new List<BoardVehicle>
            {
                new BoardVehicle { At = -1 },
                new BoardVehicle { At = 2, WaitSeconds = 5f },
            };
            List<BoardDeparture> board = Board(600, vehicles, new[] { 1, 3 }, 1);
            Assert.That(board.Select(d => d.Place), Is.EqualTo(new[] { 3, 1 }));
            Assert.That(board.Select(d => d.Seconds), Is.EqualTo(board.Select(d => d.Seconds).OrderBy(s => s)));
            Assert.That(board.All(d => d.Vehicle == 1), Is.True, "the one at the depot is not on the board yet");
            Assert.That(Board(600, new List<BoardVehicle>(), new[] { 1 }), Is.Empty);
        }

        [Test]
        public void ServiceFromGivesNowALaterStartOrNone()
        {
            var t = new Timetable();
            t.SetPeriods(ServiceDay.Weekday, new[] { new ServicePeriod(7 * 60, 9 * 60, 600), new ServicePeriod(16 * 60, 18 * 60, 600) });
            Assert.That(DepartureBoard.ServiceFrom(t, ServiceDay.Weekday, 8 * 60), Is.EqualTo(8 * 60));
            Assert.That(DepartureBoard.ServiceFrom(t, ServiceDay.Weekday, 12 * 60), Is.EqualTo(16 * 60));
            Assert.That(DepartureBoard.ServiceFrom(t, ServiceDay.Weekday, 20 * 60), Is.EqualTo(-1));
            Assert.That(DepartureBoard.ServiceFrom(t, ServiceDay.Sunday, 8 * 60), Is.EqualTo(-1));
        }

        [Test]
        public void TheFleetSumsByTypeAndPicksWhatToSell()
        {
            FleetVehicle V(int id, string type, FleetVehicleState state, long bought, string op = "city") =>
                new FleetVehicle { Id = id, TypeId = type, OperatorId = op, State = state, BoughtDay = bought, PriceCents = 100_000 };

            var vehicles = new[]
            {
                V(1, "bus.city", FleetVehicleState.InService, 100),
                V(2, "bus.city", FleetVehicleState.Idle, 300),
                V(3, "bus.city", FleetVehicleState.Idle, 200),
                V(4, "bus.city", FleetVehicleState.Workshop, 400),
                V(5, "bus.midi", FleetVehicleState.Spare, 400),
                V(6, "bus.city", FleetVehicleState.Idle, 0, "other"),
            };
            List<FleetTypeSummary> fleet = FleetSummary.ByType(vehicles, 1_000, op => op == "city");
            Assert.That(fleet.Select(s => s.TypeId), Is.EqualTo(new[] { "bus.city", "bus.midi" }));
            FleetTypeSummary city = fleet[0];
            Assert.That((city.Owned, city.InService, city.Idle, city.Held, city.Spare), Is.EqualTo((4, 1, 2, 1, 0)));
            Assert.That(city.IdleToSell, Is.EqualTo(3), "the older of the idle two");
            Assert.That(city.Oldest, Is.EqualTo(1));
            Assert.That(fleet[1].IdleToSell, Is.EqualTo(0));
        }

        [Test]
        public void AHelicopterLinesNameAndColourAreKeptInTheSave()
        {
            var set = new HeliLineSet();
            var a = new HeliPad { Id = 1, X = 0f, Z = 0f, Passengers = true };
            var b = new HeliPad { Id = 2, X = 20_000f, Z = 0f, Passengers = true };
            var type = new HelicopterServiceType { Id = "t.heli", Name = "Shuttle", Seats = 6, CruiseSpeedMs = 60f };
            int n = set.Add("t.heli", a, b, type, out string why);
            Assert.That(n, Is.EqualTo(1), why);
            Assert.That(set.Line(n).ColourRgb, Is.EqualTo(LineColours.ByNumber(n)));
            uint before = set.Version;
            Assert.That(set.SetName(n, "  Airport\n\tshuttle  "), Is.True);
            Assert.That(set.SetColour(n, 0x123456), Is.True);
            Assert.That(set.Version, Is.Not.EqualTo(before));
            Assert.That(set.SetName(99, "x"), Is.False);
            Assert.That(set.SetColour(99, 1), Is.False);
            Assert.That(set.Line(n).Name, Is.EqualTo("Airport shuttle"));

            var ms = new MemoryStream();
            set.Write(new BinaryWriter(ms));
            var back = new HeliLineSet();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            Assert.That(back.Line(n).Name, Is.EqualTo("Airport shuttle"));
            Assert.That(back.Line(n).Colour, Is.EqualTo(0x123456));
        }
    }
}
