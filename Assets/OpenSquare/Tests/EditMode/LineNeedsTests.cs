using System.Collections.Generic;
using NUnit.Framework;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;

namespace OpenSquare.Tests
{
    /// <summary>What a kind of line needs, and whether its depot and stops are ones it can use (issue #829).</summary>
    public class LineNeedsTests
    {
        static TransportFacilityType Of(TransportFacilityKind kind, params string[] yards) =>
            new TransportFacilityType { Id = "t." + kind, Kind = kind, Yards = yards.Length == 0 ? null : yards };

        static readonly TransportFacilityType BusDepot = Of(TransportFacilityKind.BusDepot);
        static readonly TransportFacilityType TramDepot = Of(TransportFacilityKind.TramDepot);
        static readonly TransportFacilityType MetroDepot = Of(TransportFacilityKind.RailDepot, "metro");
        static readonly TransportFacilityType CombinedDepot = Of(TransportFacilityKind.RailDepot, "metro", "tram");
        static readonly TransportFacilityType BusStop = Of(TransportFacilityKind.BusStop);
        static readonly TransportFacilityType Station = Of(TransportFacilityKind.RailStation);

        [Test]
        public void EveryKindTheLineToolMakesNeedsADepotAndStops()
        {
            foreach (TransitMode mode in LineKinds.All)
            {
                Assert.That(LineNeeds.Of(mode), Is.EqualTo(new[] { LineNeeds.Depot, LineNeeds.Stops }), mode.ToString());
                Assert.That(LineNeeds.Hint(mode), Does.StartWith("To work, this needs:"), mode.ToString());
            }

            Assert.That(LineNeeds.Of(TransitMode.Ferry), Is.Empty, "built whole by its own tool");
            Assert.That(LineNeeds.Hint(TransitMode.CableCar), Is.Null);
            Assert.That(LineNeeds.Text(TransitMode.Metro, LineNeeds.Stops), Does.Contain("rail stations"));
            Assert.That(LineNeeds.Text(TransitMode.Bus, LineNeeds.Stops), Does.Not.Contain("rail"));
        }

        [Test]
        public void ATramLineFromABusDepotIsRefused()
        {
            Assert.That(LineNeeds.Problem(TransitMode.Tram, BusDepot, new[] { BusStop, BusStop }), Is.Not.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Tram, TramDepot, new[] { BusStop, BusStop }), Is.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Bus, TramDepot, new[] { BusStop }), Is.Not.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Bus, BusDepot, new[] { BusStop, BusStop }), Is.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Metro, BusDepot, new[] { Station }), Is.Not.Null);
        }

        [Test]
        public void ARoadLineAtAStationOrATrainAtABusStopIsRefused()
        {
            Assert.That(LineNeeds.Problem(TransitMode.Bus, BusDepot, new[] { BusStop, Station }), Is.Not.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Metro, MetroDepot, new[] { Station, BusStop }), Is.Not.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Metro, MetroDepot, new[] { Station, Station }), Is.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Coach, BusDepot, new[] { Of(TransportFacilityKind.CoachTerminal), BusStop }), Is.Null);
        }

        [Test]
        public void ACombinedDepotRunsBothItsSystemsAndAnOldSharedDepotKeepsRunning()
        {
            Assert.That(LineNeeds.Problem(TransitMode.Tram, CombinedDepot, new[] { BusStop, BusStop }), Is.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Metro, CombinedDepot, new[] { Station, Station }), Is.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Tram, MetroDepot, new[] { BusStop, BusStop }), Is.Not.Null, "a metro depot has no tram yard");
            // A commuter line from a depot with yards but none for it: made before depots were per system, so it runs.
            Assert.That(LineNeeds.Problem(TransitMode.CommuterRail, MetroDepot, new[] { Station, Station }), Is.Null);
        }

        [Test]
        public void KindsTheToolDoesNotMakeAreNotChecked()
        {
            Assert.That(LineNeeds.Problem(TransitMode.Ferry, BusDepot, new List<TransportFacilityType> { Station }), Is.Null);
            Assert.That(LineNeeds.Problem(TransitMode.Bus, null, null), Is.Null);
        }
    }
}
