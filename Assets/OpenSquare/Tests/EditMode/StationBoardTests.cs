using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Transit;

namespace OpenSquare.Tests
{
    /// <summary>The departure boards of ferry piers, monorail and funicular stations and helipads, and the lines overlay's shapes for them (#829).</summary>
    public class StationBoardTests
    {
        // Three stations, sections of 100 s and 200 s, 30 s at each station on the way, 60 s turning at each end.
        static readonly double[] Sections = { 100, 200 };

        [Test]
        public void ARoundOfAnOutAndBackLineLeavesEachStationEachWay()
        {
            List<CycleDeparture> cycle = StationBoard.OutAndBack(Sections, 30, 60);
            double length = StationBoard.OutAndBackCycle(Sections, 30, 60);
            Assert.That(length, Is.EqualTo(2 * 300 + 2 * 30 + 2 * 60));
            Assert.That(cycle.Select(d => (d.Station, d.Return)), Is.EqualTo(new[] { (0, false), (1, false), (2, true), (1, true) }));
            // Out: leaves 0 at once, station 1 after the section and a dwell; the turn, then back from 2, then 1 after a section and a dwell.
            Assert.That(cycle.Select(d => d.Offset), Is.EqualTo(new[] { 0.0, 130.0, 130.0 + 200 + 60, 130.0 + 200 + 60 + 200 + 30 }));
            Assert.That(cycle.Last().Offset + 100 + 60, Is.EqualTo(length), "the cycle ends when the last section and the turn at the first station are done");
        }

        [Test]
        public void OneVehicleCountsDownToItsNextDepartureAndTheOneAfter()
        {
            List<CycleDeparture> cycle = StationBoard.OutAndBack(Sections, 30, 60);
            double length = StationBoard.OutAndBackCycle(Sections, 30, 60);
            List<BoardDeparture> board = StationBoard.Cyclic(3, length, 1, 50, cycle, 1, 1);
            // At 50 s into the cycle, station 1 is left outbound at 130 s and on the way back at 620 s.
            Assert.That(board.Select(d => d.Seconds), Is.EqualTo(new[] { 80f, 570f }));
            Assert.That(board.Select(d => d.Place), Is.EqualTo(new[] { 1, 3 }));
            Assert.That(board.All(d => d.Line == 3), Is.True);
        }

        [Test]
        public void VehiclesSpreadEvenlyRoundTheCycleLeaveAHeadwayApart()
        {
            // One departure a cycle of 600 s, three vehicles a third of a cycle apart.
            var cycle = new List<CycleDeparture> { new CycleDeparture(0, false, 0) };
            List<BoardDeparture> board = StationBoard.Cyclic(1, 600, 3, 0, cycle, 0, 3);
            Assert.That(board.Select(d => d.Seconds), Is.EqualTo(new[] { 0f, 200f, 400f }));
            Assert.That(board.Select(d => d.Vehicle).Distinct().Count(), Is.EqualTo(3));
            List<BoardDeparture> later = StationBoard.Cyclic(1, 600, 3, 100, cycle, 0, 1);
            Assert.That(later[0].Seconds, Is.EqualTo(100f).Within(0.01f));
        }

        [Test]
        public void AFunicularsBothEndsDepartAfterTheDwell()
        {
            List<CycleDeparture> cycle = StationBoard.Shuttle(20);
            // Trips run 20 s dwell + 60 s run = 80 s; 30 s after the cars arrived, the next leave in 20 + 80 - 30... counted in the cycle.
            List<BoardDeparture> bottom = StationBoard.Cyclic(2, 80, 1, 30, cycle, 0, 2);
            List<BoardDeparture> top = StationBoard.Cyclic(2, 80, 1, 30, cycle, 1, 1);
            Assert.That(bottom.Select(d => d.Seconds), Is.EqualTo(new[] { 70f, 150f }));
            Assert.That(top.Select(d => d.Seconds), Is.EqualTo(new[] { 70f }));
        }

        [Test]
        public void ACycleWorkedOutFromTheCentreLineIsFittedToTheRealOne()
        {
            List<CycleDeparture> cycle = StationBoard.OutAndBack(Sections, 30, 60);
            double length = StationBoard.OutAndBackCycle(Sections, 30, 60);
            List<CycleDeparture> fitted = StationBoard.Scale(cycle, length, length * 1.5);
            Assert.That(fitted.Select(d => d.Offset), Is.EqualTo(cycle.Select(d => d.Offset * 1.5)));
            Assert.That(fitted.Select(d => d.Station), Is.EqualTo(cycle.Select(d => d.Station)));
            Assert.That(StationBoard.Scale(cycle, 0, 10).Select(d => d.Offset), Is.EqualTo(cycle.Select(d => d.Offset)));
        }

        [Test]
        public void NoCycleNoVehiclesOrNoStationGivesNothing()
        {
            List<CycleDeparture> cycle = StationBoard.OutAndBack(Sections, 30, 60);
            Assert.That(StationBoard.Cyclic(1, 0, 1, 0, cycle, 0, 1), Is.Empty);
            Assert.That(StationBoard.Cyclic(1, 100, 0, 0, cycle, 0, 1), Is.Empty);
            Assert.That(StationBoard.Cyclic(1, 100, 1, 0, cycle, 9, 1), Is.Empty);
            Assert.That(StationBoard.OutAndBack(new double[0], 30, 60), Is.Empty);
            Assert.That(StationBoard.OutAndBackCycle(null, 30, 60), Is.EqualTo(0));
        }

        [Test]
        public void AHelicopterShuttleLeavesOnTheHeadwayFromOpeningToClosing()
        {
            // 07:00 to 09:00, every 30 minutes: 07:00, 07:30, 08:00, 08:30.
            List<BoardDeparture> board = StationBoard.Helicopter(4, 1, 7 * 60, 9 * 60, 30, 7 * 60 + 10, 3);
            Assert.That(board.Select(d => d.Seconds), Is.EqualTo(new[] { 20 * 60f, 50 * 60f, 80 * 60f }));
            Assert.That(board.All(d => d.Line == 4 && d.Place == 1), Is.True);
            Assert.That(StationBoard.Helicopter(4, 0, 7 * 60, 9 * 60, 30, 8 * 60 + 31, 3), Is.Empty, "none after the last");
            Assert.That(StationBoard.Helicopter(4, 0, 7 * 60, 9 * 60, 0, 0, 3), Is.Empty);
            Assert.That(StationBoard.OpensAt(7 * 60, 21 * 60, 5 * 60), Is.EqualTo(7 * 60));
            Assert.That(StationBoard.OpensAt(7 * 60, 21 * 60, 22 * 60), Is.EqualTo(-1));
        }

        [Test]
        public void AChainDrawsEveryPointAndStopsAtTheStationsLeavingOutRepeats()
        {
            MapShape shape = LineMapShapes.Chain(new[]
            {
                (0f, 1f, 0f, true), (0f, 1f, 0f, true), (50f, 1f, 0f, false), (100f, 2f, 0f, true),
            });
            Assert.That(shape.Path.Count, Is.EqualTo(3));
            Assert.That(shape.Stops, Is.EqualTo(new[] { (0f, 1f, 0f), (100f, 2f, 0f) }));
            Assert.That(LineMapShapes.Chain(null).Path, Is.Empty);
        }

        [Test]
        public void TwoStopsJoinedAreAStraightLine()
        {
            MapShape shape = LineMapShapes.Between((0f, 0f, 0f), (30f, 5f, 40f));
            Assert.That(shape.Stops.Count, Is.EqualTo(2));
            Assert.That(LineMapShapes.Ground(shape), Is.EqualTo(new[] { (0f, 0f), (30f, 40f) }));
        }

        [Test]
        public void ClickingNearALinePicksItByKindAndNumberWhateverTheKind()
        {
            var lines = new List<(NamedLineKind, int, IReadOnlyList<(float x, float z)>)>
            {
                (NamedLineKind.Ferry, 2, new List<(float x, float z)> { (0f, 0f), (100f, 0f) }),
                (NamedLineKind.Funicular, 2, new List<(float x, float z)> { (0f, 5f), (100f, 5f) }),
                (NamedLineKind.Monorail, 1, new List<(float x, float z)> { (0f, 300f), (100f, 300f) }),
            };
            Assert.That(LineMapShapes.Nearest(lines, 50, 1, 12, out NamedLineKind kind, out int number), Is.True);
            Assert.That((kind, number), Is.EqualTo((NamedLineKind.Ferry, 2)));
            Assert.That(LineMapShapes.Nearest(lines, 50, 4, 12, out kind, out number), Is.True);
            Assert.That((kind, number), Is.EqualTo((NamedLineKind.Funicular, 2)));
            Assert.That(LineMapShapes.Nearest(lines, 50, 150, 12, out _, out _), Is.False);
            // Level: the lower kind wins.
            Assert.That(LineMapShapes.Nearest(lines, 50, 2.5f, 12, out kind, out _), Is.True);
            Assert.That(kind, Is.EqualTo(NamedLineKind.Ferry));
        }
    }
}
