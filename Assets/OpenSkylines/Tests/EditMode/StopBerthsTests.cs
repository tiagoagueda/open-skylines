using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Stops with several bays, and bays off the carriageway (#194): the pure rules.</summary>
    public class StopBerthsTests
    {
        [Test]
        public void StopsTakeTheirBaysAndOtherFacilitiesAnyNumber()
        {
            StopBerths pole = StopBerths.Of(TransportCatalog.Type("bus.stop"));
            Assert.That((pole.Bays, pole.OffStreet), Is.EqualTo((1, false)), "a pole at the kerb, one bus at a time");

            StopBerths layby = StopBerths.Of(TransportCatalog.Type("bus.layby"));
            Assert.That((layby.Bays, layby.OffStreet), Is.EqualTo((1, true)), "a lay-by takes its bus out of the lane");

            StopBerths interchange = StopBerths.Of(TransportCatalog.Type("bus.interchange"));
            Assert.That((interchange.Bays, interchange.OffStreet), Is.EqualTo((3, true)), "three bays off the street");

            Assert.That(StopBerths.Of(TransportCatalog.Type("rail.station")).Limited, Is.False, "trains keep to their blocks");
            Assert.That(StopBerths.Of(TransportCatalog.Type("bus.depot")).Limited, Is.False);
            Assert.That(StopBerths.Of(null).Limited, Is.False);
            Assert.That(StopBerths.Unlimited.Limited, Is.False);
        }

        [Test]
        public void TheInterchangeIsAFacilityOnItsModel()
        {
            TransportFacilityType t = TransportCatalog.Type("bus.interchange");
            Assert.That(t, Is.Not.Null);
            Assert.That(t.Kind, Is.EqualTo(TransportFacilityKind.BusStop), "lines call there like at any stop");
            Assert.That(t.IsStop, Is.True);
            Assert.That(t.AssetId, Is.EqualTo(TransportCatalog.TransitPack + "/bus-interchange"));
            TransportRules rules = TransportRules.Default();
            Assert.That(rules.BuildCostCents(t, 0), Is.GreaterThan(rules.BuildCostCents(TransportCatalog.Type("bus.layby"), 0)));
            Assert.That(rules.BuildCostCents(TransportCatalog.Type("bus.layby"), 0), Is.GreaterThan(rules.BuildCostCents(TransportCatalog.Type("bus.shelter"), 0)),
                "a lay-by costs the kerb works on top of the shelter");
        }

        [Test]
        public void BusesTakeTheLowestFreeBay()
        {
            Assert.That(StopBerths.FreeBay(3, new List<int>()), Is.EqualTo(0));
            Assert.That(StopBerths.FreeBay(3, new List<int> { 0, 2 }), Is.EqualTo(1));
            Assert.That(StopBerths.FreeBay(3, new List<int> { 1, 0, 2 }), Is.EqualTo(-1), "all taken: wait");
            Assert.That(StopBerths.FreeBay(1, new List<int> { 0 }), Is.EqualTo(-1));
        }

        [Test]
        public void TheFirstToComeIsLetInFirstThenByLineAndBus()
        {
            var waiting = new List<(ulong since, int line, int run)> { (50, 2, 0), (40, 7, 1), (50, 1, 3), (50, 1, 2) };
            waiting.Sort(StopBerths.CompareWaiting);
            Assert.That(waiting, Is.EqualTo(new List<(ulong, int, int)> { (40, 7, 1), (50, 1, 2), (50, 1, 3), (50, 2, 0) }));
        }

        [Test]
        public void BusesStandInARowAndQueueBehindIt()
        {
            Assert.That(StopBerths.StandBack(0, 3, 0, 12f), Is.EqualTo(0f), "the first bay at the stop");
            Assert.That(StopBerths.StandBack(2, 3, 0, 12f), Is.EqualTo(2 * (12f + StopBerths.GapMetres)));
            Assert.That(StopBerths.StandBack(-1, 3, 0, 12f), Is.EqualTo(3 * (12f + StopBerths.GapMetres)), "the first in the queue behind the last bay");
            Assert.That(StopBerths.StandBack(-1, 1, 1, 12f), Is.EqualTo(2 * (12f + StopBerths.GapMetres)), "the second in the queue");
        }
    }
}
