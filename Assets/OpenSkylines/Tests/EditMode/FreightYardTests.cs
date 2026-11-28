using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Freight yards and sidings (issue #208): the yards in the catalogue, the
    /// trains their sidings hold, how long they take to work a train, the order
    /// a freight service tries them in, and their lorry gates in the book.
    /// </summary>
    public class FreightYardTests
    {
        [Test]
        public void YardsAreRailFacilitiesThatAreNeitherStopsNorDepots()
        {
            foreach (string id in new[] { "rail.freight.sidings", "rail.goods.shed" })
            {
                TransportFacilityType t = TransportCatalog.Type(id);
                Assert.That(t, Is.Not.Null, id);
                Assert.That(t.IsFreightYard && t.IsRail, Is.True, id + ": its front faces the railway");
                Assert.That(t.IsStop || t.IsDepot || t.IsParking, Is.False, id + ": no line calls there and no car parks");
                Assert.That(t.LorryGates, Is.GreaterThan(0), id);
                Assert.That(t.SecondsPerWagon, Is.GreaterThan(0), id);
                Assert.That(TransportRules.Default().BuildCostCents(t, 0), Is.GreaterThan(0), id + " is priced");
                Assert.That(TransportRules.Default().MonthlyUpkeepCents(t, 0), Is.GreaterThan(0), id + " costs to run");
                Assert.That(TransportRules.Default().OwnerOf(t.Kind), Is.EqualTo(TransportRules.Default().RailOwner));
                Assert.That(TransportRules.RulesetPart(t.Kind), Is.EqualTo(("rail", "commuter")));
            }
        }

        [Test]
        public void TheSidingsHoldAWholeTrainAndTheGoodsShedDoesNot()
        {
            float train = RailFreight.Train.LengthMetres;
            Assert.That(train, Is.GreaterThan(300f).And.LessThan(400f));
            var gate = new MapPoint(3, 4);

            FreightYard sidings = FreightYard.Of(TransportCatalog.Type("rail.freight.sidings"), gate);
            Assert.That(sidings.TrainsHeld, Is.EqualTo(1), "four 120 m roads, the train split over them");
            Assert.That(sidings.LorryGates, Is.EqualTo(4));
            Assert.That(sidings.Gate, Is.EqualTo(gate));

            FreightYard shed = FreightYard.Of(TransportCatalog.Type("rail.goods.shed"), gate);
            Assert.That(shed.TrainsHeld, Is.EqualTo(0), "its one short siding: the train stands on the line");
            Assert.That(shed.SecondsPerWagon, Is.GreaterThan(sidings.SecondsPerWagon), "forklifts through the doors are slower than reach stackers");

            Assert.That(FreightYard.Hold(8, 120f, train), Is.EqualTo(2));
            Assert.That(FreightYard.Hold(0, 500f, train), Is.EqualTo(0));
            Assert.That(FreightYard.Hold(1, train + FreightYard.ClearanceMetres, train), Is.EqualTo(1), "a road just long enough");
            Assert.That(FreightYard.Hold(1, train + FreightYard.ClearanceMetres - 1f, train), Is.EqualTo(0));
        }

        [Test]
        public void HandlingIsAtTheYardsRate()
        {
            long full = RailFreight.TrainKg;
            Assert.That(RailFreight.HandlingSeconds(full, RailFreight.SecondsPerWagon), Is.EqualTo(RailFreight.HandlingSeconds(full)), "a station works at the old rate");
            Assert.That(RailFreight.HandlingSeconds(full, 90), Is.EqualTo(RailFreight.ShuntMinutes * 60 + 90 * RailFreight.Wagons));
            Assert.That(RailFreight.HandlingSeconds(0, 90), Is.EqualTo(0), "nothing to handle takes no time");
            Assert.That(RailFreight.HandlingSeconds(1, 90), Is.EqualTo(RailFreight.ShuntMinutes * 60 + 90), "one wagon");
        }

        [Test]
        public void AServiceTriesTheYardNearestItsRailwayEndFirst()
        {
            var yards = new List<(long key, MapPoint at)>
            {
                (30, new MapPoint(0, 0)),
                (10, new MapPoint(900, 0)),
                (20, new MapPoint(-900, 0)),
                (5, new MapPoint(0, 900)),
            };
            Assert.That(RailFreight.NearestFirst(yards, new MapPoint(1000, 0)), Is.EqualTo(new[] { 1, 0, 3, 2 }));
            Assert.That(RailFreight.NearestFirst(yards, new MapPoint(-1000, 0)), Is.EqualTo(new[] { 2, 0, 3, 1 }));
            // Ties go to the lower key, whatever order the yards came in.
            Assert.That(RailFreight.NearestFirst(yards, new MapPoint(0, 450)), Is.EqualTo(new[] { 3, 0, 1, 2 }));
            Assert.That(RailFreight.NearestFirst(new List<(long, MapPoint)>(), new MapPoint(0, 0)), Is.Empty);
        }

        [Test]
        public void TheBookKnowsEachYardsLorryGates()
        {
            var book = new RailFreightBook();
            var gate = new MapPoint(120, -40);
            book.SetRoutes(new[]
            {
                new FreightRoute { Line = RailFreight.LineNumberBase + 1, YardKey = 7, Yard = gate, EdgeKey = -1, Edge = new MapPoint(5000, 0), Trains = 2, LorryGates = 4 },
                new FreightRoute { Line = RailFreight.LineNumberBase + 2, YardKey = 8, Yard = new MapPoint(0, 0), EdgeKey = -2, Edge = new MapPoint(-5000, 0), Trains = 2 },
            });
            Assert.That(book.LorryGatesAt(gate), Is.EqualTo(4));
            Assert.That(book.LorryGatesAt(new MapPoint(0, 0)), Is.EqualTo(0), "a rail station standing in for a yard: the link's docks");
            Assert.That(book.LorryGatesAt(new MapPoint(1, 1)), Is.EqualTo(0));
        }
    }
}
