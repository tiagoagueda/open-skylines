using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Long-distance coaches (issue #185): the coach terminal, and coach lines
    /// that leave the map through a road at its edge, run there and back, and
    /// spend their time beyond the map away.
    /// </summary>
    public class CoachLinesTests
    {
        [Test]
        public void TheCoachTerminalIsADepotAndAStop()
        {
            TransportFacilityType terminal = TransportCatalog.Type("coach.terminal");
            Assert.That(terminal, Is.Not.Null);
            Assert.That(terminal.Kind, Is.EqualTo(TransportFacilityKind.CoachTerminal));
            Assert.That(terminal.IsDepot, Is.True);
            Assert.That(terminal.IsStop, Is.True);
            Assert.That(terminal.IsRail, Is.False);
            Assert.That(terminal.LineBays, Is.EqualTo(12));
            Assert.That(terminal.StopBays, Is.EqualTo(3));
        }

        [Test]
        public void TheCoachTerminalIsTheBusOperatorsAndCostsItsCoachBays()
        {
            TransportRules rules = TransportRules.Default();
            rules.BusOwner = TransportOwner.Regional;
            Assert.That(rules.OwnerOf(TransportFacilityKind.CoachTerminal), Is.EqualTo(TransportOwner.Regional));
            Assert.That(TransportRules.RulesetPart(TransportFacilityKind.CoachTerminal), Is.EqualTo(("transit", "bus")));

            TransportFacilityType terminal = TransportCatalog.Type("coach.terminal");
            Assert.That(rules.BuildCostCents(terminal, 0), Is.EqualTo(150_000_000L + 12 * 5_000_000L));
            Assert.That(rules.MonthlyUpkeepCents(terminal, 0), Is.EqualTo((4_000_000L + 12 * 200_000L) / 12));
        }

        [Test]
        public void ACoachTerminalRunsCoachesOnly()
        {
            Assert.That(LineKinds.DefaultFor(TransportFacilityKind.CoachTerminal), Is.EqualTo(TransitMode.Coach));
            Assert.That(LineKinds.RunsFrom(TransitMode.Coach, TransportFacilityKind.CoachTerminal), Is.True);
            Assert.That(LineKinds.RunsFrom(TransitMode.Bus, TransportFacilityKind.CoachTerminal), Is.False);
            Assert.That(LineKinds.DepotReason(TransitMode.Bus, TransportFacilityKind.CoachTerminal), Is.Not.Null);
            Assert.That(LineKinds.RunsFrom(TransitMode.Coach, TransportFacilityKind.BusDepot), Is.True, "a bus depot may still run coaches");
        }

        [Test]
        public void EdgeKeysAreTheLinesOwnAndNeverAStop()
        {
            long one = CoachLinks.EdgeKey(1), two = CoachLinks.EdgeKey(2);
            Assert.That(one, Is.Not.EqualTo(two));
            Assert.That(CoachLinks.EdgeKey(1), Is.EqualTo(one), "the same every time, so saves and road edits keep the round");
            Assert.That(CoachLinks.IsEdgeKey(one), Is.True);
            Assert.That(CoachLinks.IsEdgeKey(CoachLinks.EdgeKey(0)), Is.True);
            Assert.That(CoachLinks.IsEdgeKey(0), Is.False);
            Assert.That(CoachLinks.IsEdgeKey(123_456_789L), Is.False);
            Assert.That(CoachLinks.IsEdgeKey(-1), Is.False);
        }

        [Test]
        public void TheTripBeyondTheMapTakesTimeAndKilometres()
        {
            // 60 km out and 60 back at 75 km/h is 96 minutes, plus 20 at the far town.
            Assert.That(CoachLinks.OutsideMetres(60), Is.EqualTo(120_000f));
            Assert.That(CoachLinks.OutsideSeconds(60), Is.EqualTo(96 * 60 + 20 * 60));
            Assert.That(CoachLinks.OutsideSeconds(200), Is.GreaterThan(CoachLinks.OutsideSeconds(60)));
            Assert.That(CoachLinks.ClampKm(1), Is.EqualTo(CoachLinks.MinDistanceKm));
            Assert.That(CoachLinks.ClampKm(5_000), Is.EqualTo(CoachLinks.MaxDistanceKm));
        }

        [Test]
        public void TheNearestRoadEndWithinReachIsTheWayOut()
        {
            var ends = new List<(long id, float x, float z)> { (7, -2000f, 100f), (3, -2000f, -100f), (9, 0f, 2000f) };
            Assert.That(CoachLinks.Nearest(ends, -1990f, 90f), Is.EqualTo(0));
            Assert.That(CoachLinks.Nearest(ends, 10f, 1950f), Is.EqualTo(2));
            Assert.That(CoachLinks.Nearest(ends, 0f, 0f), Is.EqualTo(-1), "nothing within reach");
            Assert.That(CoachLinks.Nearest(ends, -2000f, 0f), Is.EqualTo(1), "a tie goes to the lower id");
            Assert.That(CoachLinks.Nearest(new List<(long, float, float)>(), 0f, 0f), Is.EqualTo(-1));
        }

        [Test]
        public void ALineThatLeavesTheMapRunsThereAndBack()
        {
            long edge = CoachLinks.EdgeKey(4);
            var line = new TransitLine { Id = 4, Mode = TransitMode.Coach, Shape = LineShape.Loop };
            line.Outbound.AddRange(new long[] { 10, 11 });
            CoachLinks.LeaveFrom(line, edge);
            CoachLinks.LeaveFrom(line, edge);

            Assert.That(line.Shape, Is.EqualTo(LineShape.TwoWay));
            Assert.That(line.RoundStops(), Is.EqualTo(new long[] { 10, 11, edge, 11 }), "terminal, stop, the edge, the stop again on the way back");
            Assert.That(line.TerminusIndices(), Is.EqualTo(new[] { 0, 2 }), "the edge is the far terminus");

            // Riders ride no further than the edge one way, and back to the terminal the other.
            int[] ends = line.SegmentEnds();
            Assert.That(ends[0], Is.EqualTo(2));
            Assert.That(ends[2], Is.EqualTo(4));
        }

        [Test]
        public void TheTimeAwayNeedsMoreCoaches()
        {
            var line = new TransitLine { Id = 1, Mode = TransitMode.Coach };
            line.Outbound.AddRange(new long[] { 10, 11 });
            CoachLinks.LeaveFrom(line, CoachLinks.EdgeKey(1));
            var inTown = new List<float> { 300f, 600f, 600f, 300f };
            var withTrip = new List<float>(inTown);
            withTrip[2] += CoachLinks.OutsideSeconds(60);

            ServicePlan town = ServicePlan.Of(line, inTown, 0f);
            ServicePlan away = ServicePlan.Of(line, withTrip, 0f);
            Assert.That(away.CycleSeconds, Is.GreaterThan(town.CycleSeconds + CoachLinks.OutsideSeconds(60) - 1));
            Assert.That(away.VehiclesFor(3600), Is.GreaterThanOrEqualTo(3), "hourly coaches to a town 60 km away need three or more");
            Assert.That(town.VehiclesFor(3600), Is.EqualTo(1));
        }
    }
}
