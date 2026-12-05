using System.Collections.Generic;
using NUnit.Framework;
using OpenSquare.Core.Accessibility;
using OpenSquare.Core.Services;
using OpenSquare.Core.Transit;

namespace OpenSquare.Tests.EditMode
{
    /// <summary>Stop catchments along the streets instead of straight lines (issue #829).</summary>
    public class StopWalksTests
    {
        static ServiceSite Home(float x, float z, int households = 1, int residents = 2) =>
            new ServiceSite { Key = ServiceSite.KeyOf(x, z), X = x, Z = z, Households = households, Residents = residents };

        /// <summary>
        /// A street on each bank of a river 200 m wide (z = 0 and z = 200, from
        /// x = -1000 to 1000, a node every 100 m), and one bridge at <paramref name="bridgeX"/>.
        /// </summary>
        static TravelGraph Banks(float bridgeX)
        {
            var g = new TravelGraph();
            var south = new int[21];
            var north = new int[21];
            for (int i = 0; i <= 20; i++)
            {
                south[i] = g.AddNode(-1000f + 100f * i, 0f);
                north[i] = g.AddNode(-1000f + 100f * i, 200f);
            }

            float block = 100f / TravelSearch.WalkSpeed;
            for (int i = 0; i < 20; i++)
            {
                g.AddBothWays(south[i], south[i + 1], block);
                g.AddBothWays(north[i], north[i + 1], block);
            }

            int b = (int)System.Math.Round((bridgeX + 1000f) / 100f);
            g.AddBothWays(south[b], north[b], 200f / TravelSearch.WalkSpeed);
            return g;
        }

        static readonly List<(float x, float z)> StopOnSouthBank = new List<(float x, float z)> { (0f, -10f) };

        [Test]
        public void AHomeAcrossTheRiverIsOutWhenTheBridgeIsFar()
        {
            var across = Home(0f, 210f, 3, 7);
            var along = Home(300f, 10f);
            var sites = new List<ServiceSite> { across, along };
            float reach = TransitModes.WalkReachMetres(TransitMode.Bus);

            var straight = new StopCatchment();
            straight.Count(StopOnSouthBank, reach, null, sites);
            Assert.That(straight.Households, Is.EqualTo(4), "in a straight line both homes are within 500 m");

            var streets = new StopCatchment();
            streets.Count(StopOnSouthBank, reach, null, sites, new StopWalks(Banks(900f)));
            Assert.That(streets.AlongStreets(0), Is.True);
            Assert.That(streets.Households, Is.EqualTo(1), "on foot the home across is 2 km away by the bridge");
            Assert.That(streets.Newly, Has.Count.EqualTo(1));
            Assert.That(streets.Newly[0].X, Is.EqualTo(300f));
        }

        [Test]
        public void ANearBridgeBringsTheHomeAcrossIn()
        {
            var sites = new List<ServiceSite> { Home(0f, 210f, 3, 7), Home(300f, 10f) };
            var catchment = new StopCatchment();
            catchment.Count(StopOnSouthBank, TransitModes.WalkReachMetres(TransitMode.Bus), null, sites, new StopWalks(Banks(100f)));
            Assert.That(catchment.Households, Is.EqualTo(4), "100 m along, over the bridge and 100 m back: about 420 m");
            Assert.That(catchment.Residents, Is.EqualTo(9));
        }

        [Test]
        public void AStopAcrossTheRiverDoesNotServeThisBank()
        {
            var sites = new List<ServiceSite> { Home(300f, 10f) };
            var served = new List<StopCatchment.Served> { new StopCatchment.Served(300f, 215f, 500f) };

            var straight = new StopCatchment();
            straight.Count(StopOnSouthBank, 500f, served, sites);
            Assert.That(straight.NewHouseholds, Is.Zero, "205 m in a straight line from the open line's stop");

            var streets = new StopCatchment();
            streets.Count(StopOnSouthBank, 500f, served, sites, new StopWalks(Banks(900f)));
            Assert.That(streets.Households, Is.EqualTo(1));
            Assert.That(streets.NewHouseholds, Is.EqualTo(1), "on foot the open line's stop is across the river");
        }

        [Test]
        public void WalksAreKeptPerStopUntilTheGraphChanges()
        {
            var sites = new List<ServiceSite> { Home(300f, 10f) };
            var walks = new StopWalks(Banks(900f));
            var catchment = new StopCatchment();
            var stops = new List<(float x, float z)> { (0f, -10f), (500f, -10f) };
            catchment.Count(stops, 500f, null, sites, walks);
            Assert.That(walks.Searches, Is.EqualTo(2));
            catchment.Count(stops, 500f, null, sites, walks);
            Assert.That(walks.Searches, Is.EqualTo(2), "the same stops walk nothing again");
            stops.Add((-300f, -10f));
            catchment.Count(stops, 500f, null, sites, walks);
            Assert.That(walks.Searches, Is.EqualTo(3), "only the new stop is walked");
            catchment.Count(stops, 900f, null, sites, walks);
            Assert.That(walks.Searches, Is.EqualTo(6), "a farther walk is another walk");
            Assert.That(catchment.Households, Is.EqualTo(1), "a home near several stops counts once");
        }

        [Test]
        public void WithoutAStreetNearTheStraightLineStands()
        {
            var sites = new List<ServiceSite> { Home(0f, -700f), Home(0f, 210f) };
            var stops = new List<(float x, float z)> { (0f, -600f) };
            var catchment = new StopCatchment();
            catchment.Count(stops, 500f, null, sites, new StopWalks(Banks(900f)));
            Assert.That(catchment.AlongStreets(0), Is.False, "no street within 250 m of the stop");
            Assert.That(catchment.Households, Is.EqualTo(1), "the home 100 m away, in a straight line");
            Assert.That(catchment.Streets, Is.Empty);
        }

        [Test]
        public void AHomeFarFromAnyStreetIsMeasuredInAStraightLine()
        {
            var sites = new List<ServiceSite> { Home(0f, -300f) };
            var catchment = new StopCatchment();
            catchment.Count(StopOnSouthBank, 500f, null, sites, new StopWalks(Banks(900f)));
            Assert.That(catchment.AlongStreets(0), Is.True);
            Assert.That(catchment.Households, Is.EqualTo(1), "no street within 100 m of the home: 290 m in a straight line");
        }

        [Test]
        public void TheStreetsWalkedAreDrawnOnceAndOnlyWithinTheWalk()
        {
            var catchment = new StopCatchment();
            catchment.Count(StopOnSouthBank, 500f, null, new List<ServiceSite>(), new StopWalks(Banks(900f)));

            // 500 s at 1.3 m/s, less the 10 m to the street: the nodes out to 600 m each way, so twelve pieces.
            Assert.That(catchment.Streets, Has.Count.EqualTo(12));
            foreach ((float x0, float z0, float x1, float z1) in catchment.Streets)
            {
                Assert.That(z0, Is.Zero, "nothing over the river");
                Assert.That(z1, Is.Zero);
                Assert.That(System.Math.Abs(x0), Is.LessThanOrEqualTo(600f));
                Assert.That(System.Math.Abs(x1), Is.LessThanOrEqualTo(600f));
            }
        }
    }
}
