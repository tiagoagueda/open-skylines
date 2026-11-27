using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Tolls and parking charges in the car's cost and in mode choice (issue #176).</summary>
    public class CarChargesTests
    {
        const float Walk100 = 100f / TravelSearch.WalkSpeed;
        const float Drive100 = 10f;

        static TravelGraph Street(float x0, float x1, float per100, bool bothWays)
        {
            var g = new TravelGraph();
            int previous = -1;
            for (float x = x0; x <= x1 + 0.5f; x += 100f)
            {
                int n = g.AddNode(x, 0f);
                if (previous >= 0)
                {
                    if (bothWays) g.AddBothWays(previous, n, per100);
                    else g.AddEdge(previous, n, per100);
                }

                previous = n;
            }

            return g;
        }

        static RouteResult Drive(RouteGraph g, float fx, float tx, RouteCosts costs) =>
            new RouteSearch(g).Find(new RouteQuery(fx, 0f, tx, 0f, RouteModes.Walk | RouteModes.Car), costs);

        /// <summary>A road from x = -1000 to 1000 with a toll at x = 0 (node 10), and a bypass twice as slow.</summary>
        static RouteGraph TollRoad(float toll)
        {
            TravelGraph walk = Street(-1000f, 1000f, Walk100, bothWays: true);
            TravelGraph car = Street(-1000f, 1000f, Drive100, bothWays: false);
            car.AddEdge(0, 20, 20 * Drive100 * 2f);
            var tolls = new float[car.NodeCount];
            tolls[10] = toll;
            return RouteGraphBuilder.Build(walk, null, car, null, null, tolls);
        }

        [Test]
        public void TollsAreChargedOnTheRouteOrDrivenRound()
        {
            var costs = new RouteCosts();
            RouteResult cheap = Drive(TollRoad(10f), -1000f, 1000f, costs);
            Assert.That(cheap.UsesCar);
            Assert.That(cheap.SecondsOf(RouteEdgeKind.Drive), Is.EqualTo(20 * Drive100).Within(1e-3f), "a small toll: the fast road");
            Assert.That(CarCharges.Of(cheap, costs), Is.EqualTo(10L));

            RouteResult dear = Drive(TollRoad(100f), -1000f, 1000f, costs);
            Assert.That(dear.SecondsOf(RouteEdgeKind.Drive), Is.EqualTo(40 * Drive100).Within(1e-3f), "a dear toll (6 min at 10 €/h): the bypass");
            Assert.That(CarCharges.Of(dear, costs), Is.EqualTo(0L));
        }

        [Test]
        public void RouteNetworkRebuildsOnlyWhenTheTollsChange()
        {
            TravelGraph walk = Street(-1000f, 1000f, Walk100, bothWays: true);
            TravelGraph car = Street(-1000f, 1000f, Drive100, bothWays: false);
            var net = new RouteNetwork();
            Assert.That(net.Update(walk, null, car, null), Is.True);
            Assert.That(net.Update(walk, null, car, null), Is.False);

            var tolls = new float[car.NodeCount];
            tolls[10] = 250f;
            net.SetCarTolls(tolls);
            Assert.That(net.Update(walk, null, car, null), Is.True, "new tolls");
            net.SetCarTolls((float[])tolls.Clone());
            Assert.That(net.Update(walk, null, car, null), Is.False, "the same tolls");

            var costs = new RouteCosts();
            Assert.That(CarCharges.Of(net.Find(new RouteQuery(-1000f, 0f, 1000f, 0f, RouteModes.Walk | RouteModes.Car), costs), costs), Is.EqualTo(250L));
            net.SetCarTolls(null);
            Assert.That(net.Update(walk, null, car, null), Is.True, "tolls lifted");
            Assert.That(CarCharges.Of(net.Find(new RouteQuery(-1000f, 0f, 1000f, 0f, RouteModes.Walk | RouteModes.Car), costs), costs), Is.EqualTo(0L));
        }

        /// <summary>A free kerb at x = 300 and a car park at the destination, x = 1000, charging <paramref name="fee"/> an hour.</summary>
        static ParkingPrices Parking(long fee)
        {
            var supply = new ParkingSupply();
            ParkingPlace kerb = supply.Add(ParkingPlaceKind.Kerb, ParkingSupply.KerbKey(1, 0), 300, 0, 10);
            kerb.DriveLane = 0;
            ParkingPlace carPark = supply.Add(ParkingPlaceKind.CarPark, 7, 1000, 0, 100);
            carPark.DriveLane = 0;
            carPark.FeePerHourCents = fee;
            return new ParkingPrices(supply);
        }

        [Test]
        public void ParkingIsPaidWhereTheCarIsLeftUnlessWalkingOnIsCheaper()
        {
            TravelGraph walk = Street(-1000f, 2000f, Walk100, bothWays: true);
            TravelGraph car = Street(-1000f, 2000f, Drive100, bothWays: false);
            RouteGraph g = RouteGraphBuilder.Build(walk, null, car, null);

            var costs = new RouteCosts { Parking = Parking(20), ParkingHours = 2f };
            Assert.That(costs.Parking.AnyCharge);
            RouteResult r = Drive(g, -1000f, 1000f, costs);
            Assert.That(r.UsesCar);
            Assert.That(CarCharges.Of(r, costs), Is.EqualTo(40L), "2 h at 0.20 €: parks at the door");

            costs.Parking = Parking(300);
            r = Drive(g, -1000f, 1000f, costs);
            Assert.That(r.UsesCar);
            Assert.That(CarCharges.Of(r, costs), Is.EqualTo(0L), "6 € is worth walking 400 m from the free kerb");
            Assert.That(r.MetresOf(RouteEdgeKind.Walk), Is.GreaterThan(300f));

            costs.FreeParking = true;
            r = Drive(g, -1000f, 1000f, costs);
            Assert.That(CarCharges.Of(r, costs), Is.EqualTo(0L));
            Assert.That(r.MetresOf(RouteEdgeKind.Walk), Is.LessThan(1f), "own bays at the destination: parks at the door");
        }

        [Test]
        public void WithoutADriveTheCarStillPaysAtTheDoor()
        {
            var costs = new RouteCosts { Parking = Parking(150), ParkingHours = 2f };
            Assert.That(CarCharges.ParkingAt(costs, 1000f, 0f), Is.EqualTo(300f));
            Assert.That(CarCharges.Of(null, costs, CarCharges.ParkingAt(costs, 1000f, 0f)), Is.EqualTo(300L));
            Assert.That(new ParkingPrices(null).AnyCharge, Is.False);
            Assert.That(Parking(0).AnyCharge, Is.False, "free car park and free kerbs");
        }

        [Test]
        public void ModeChoiceWeighsTheCharges()
        {
            var p = new ModeChoiceParams();
            var o = new TripOptions { Metres = 5000f, CarAvailable = true };
            float free = ModeChoice.Choose(o, p, 0.5).PCar;
            o.CarChargesCents = 600;
            float charged = ModeChoice.Choose(o, p, 0.5).PCar;
            Assert.That(charged, Is.LessThan(free));
        }
    }
}
