using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Park-and-ride and bike-and-ride (issue #180): combined trips to sites with room, their fees, the way home, the saved vehicles and mode choice.</summary>
    public class ParkAndRideTests
    {
        const float Walk100 = 100f / TravelSearch.WalkSpeed;
        const float Bike100 = 100f / 4.2f;
        const float Drive100 = 10f;

        static TravelGraph Street(float x0, float x1, float per100, bool bothWays = true, TravelGraph g = null)
        {
            g ??= new TravelGraph();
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

        /// <summary>
        /// A suburb with roads and cycle lanes to the station at x = 0 (no footpath
        /// there), a line on to the centre at x = 5000 with streets round its stop.
        /// </summary>
        static RouteNetwork Suburb(bool carBothWays = false)
        {
            TravelGraph car = Street(-3000f, 0f, Drive100, carBothWays);
            TravelGraph bike = Street(-3000f, 0f, Bike100, bothWays: false);
            TravelGraph walk = Street(-100f, 100f, Walk100);
            Street(4900f, 5100f, Walk100, g: walk);
            var lines = new TransitGraph();
            lines.AddStop(1, 0f, 50f);
            lines.AddStop(2, 5000f, 50f);
            var def = new TransitLine { Id = 3, Mode = TransitMode.CommuterRail, Shape = LineShape.TwoWay };
            def.Outbound.AddRange(new long[] { 1, 2 });
            int n = def.RoundStops().Count;
            lines.AddLine(TransitGraph.Line.Of(def, Enumerable.Repeat(300f, n).ToList(), Enumerable.Repeat(5000f, n).ToList(), 600));
            var net = new RouteNetwork();
            net.Update(walk, bike, car, lines);
            return net;
        }

        static ParkAndRideSite CarPark(float x, int capacity = 100, long fee = 0) =>
            new ParkAndRideSite { Kind = ParkAndRideKind.Car, Key = 77, X = x, Z = 0f, Capacity = capacity, FeePerHourCents = fee, Municipal = true };

        static ParkAndRideSites SitesOf(params ParkAndRideSite[] sites)
        {
            var s = new ParkAndRideSites();
            s.Set(sites);
            return s;
        }

        [Test]
        public void DrivesToTheCarParkAndRidesOn()
        {
            RouteNetwork net = Suburb();
            var planner = new ParkAndRidePlanner();
            ParkAndRideSites sites = SitesOf(CarPark(0f));
            ParkAndRideOption o = planner.Plan(net, sites, ParkAndRideKind.Car, -3000, 0, 5000, 0, new RouteCosts(), 9f);
            Assert.That(o.Ok);
            Assert.That(o.Site.Key, Is.EqualTo(77));
            Assert.That(o.Route.Legs.Select(l => l.Kind).Where(k => k != RouteEdgeKind.Walk),
                Is.EqualTo(new[] { RouteEdgeKind.Unpark, RouteEdgeKind.Drive, RouteEdgeKind.Park, RouteEdgeKind.Board, RouteEdgeKind.Ride }));
            Assert.That(o.Journey.Legs.Single().Line, Is.EqualTo(3));
            Assert.That(o.Journey.AccessSeconds, Is.GreaterThan(29 * Drive100), "the drive is the way to the stop");
            Assert.That(o.FeeCents, Is.EqualTo(0));
            Assert.That(planner.CarNodes, Is.GreaterThan(0));

            // No site: the car may not be left by the station (nor at the far door).
            Assert.That(planner.Plan(net, SitesOf(), ParkAndRideKind.Car, -3000, 0, 5000, 0, new RouteCosts(), 9f).Ok, Is.False);
            Assert.That(planner.Plan(net, SitesOf(CarPark(-2000f)), ParkAndRideKind.Car, -3000, 0, 5000, 0, new RouteCosts(), 9f).Ok, Is.False,
                "a car park away from the line: nowhere to walk on to");
            // Short trips are not looked at.
            Assert.That(planner.Plan(net, sites, ParkAndRideKind.Car, -1000, 0, -500, 0, new RouteCosts(), 9f).Ok, Is.False);
        }

        [Test]
        public void AFullCarParkIsNotOffered()
        {
            RouteNetwork net = Suburb();
            var planner = new ParkAndRidePlanner();
            ParkAndRideSite site = CarPark(0f, capacity: 2);
            ParkAndRideSites sites = SitesOf(site);
            Assert.That(planner.Plan(net, sites, ParkAndRideKind.Car, -3000, 0, 5000, 0, new RouteCosts(), 9f).Ok);

            site.Occupied = 1;
            Assert.That(sites.Take(1UL, site, 1, 10), Is.True);
            Assert.That(site.Free, Is.EqualTo(0));
            Assert.That(sites.Take(2UL, site, 1, 10), Is.False, "full");
            Assert.That(planner.Plan(net, sites, ParkAndRideKind.Car, -3000, 0, 5000, 0, new RouteCosts(), 9f).Ok, Is.False);

            Assert.That(sites.Release(1UL, out ParkAndRideHolding h), Is.True);
            Assert.That(h.SiteKey, Is.EqualTo(77));
            Assert.That(site.Used, Is.EqualTo(0));
            Assert.That(planner.Plan(net, sites, ParkAndRideKind.Car, -3000, 0, 5000, 0, new RouteCosts(), 9f).Ok, "room again");
        }

        [Test]
        public void TheFeeWeighsAtTheValueOfTime()
        {
            RouteNetwork net = Suburb();
            var planner = new ParkAndRidePlanner();
            var costs = new RouteCosts { ValueOfTimeCentsPerHour = 1000 };
            ParkAndRideOption free = planner.Plan(net, SitesOf(CarPark(0f)), ParkAndRideKind.Car, -3000, 0, 5000, 0, costs, 9f);
            ParkAndRideOption paid = planner.Plan(net, SitesOf(CarPark(0f, fee: 100)), ParkAndRideKind.Car, -3000, 0, 5000, 0, costs, 9f);
            Assert.That(paid.FeeCents, Is.EqualTo(900), "nine hours at 1 €");
            Assert.That(paid.Route.Cents - free.Route.Cents, Is.EqualTo(900f).Within(1e-2f));
            Assert.That(paid.GeneralisedSeconds - free.GeneralisedSeconds, Is.EqualTo(900f * 3.6f).Within(0.5f));
            Assert.That(paid.Seconds, Is.EqualTo(free.Seconds).Within(1e-2f));
        }

        [Test]
        public void CyclesToTheStationRacks()
        {
            RouteNetwork net = Suburb();
            var planner = new ParkAndRidePlanner();
            var racks = new ParkAndRideSite { Kind = ParkAndRideKind.Bike, Key = 1, X = 0f, Z = 50f, Capacity = ParkAndRideSites.BikeRackSpaces(TransitMode.CommuterRail) };
            ParkAndRideSites sites = SitesOf(racks, CarPark(0f));
            ParkAndRideOption o = planner.Plan(net, sites, ParkAndRideKind.Bike, -3000, 0, 5000, 0, new RouteCosts(), 9f);
            Assert.That(o.Ok);
            Assert.That(o.Site, Is.SameAs(racks));
            Assert.That(o.Route.Legs.Select(l => l.Kind).Where(k => k != RouteEdgeKind.Walk),
                Is.EqualTo(new[] { RouteEdgeKind.UnlockBike, RouteEdgeKind.Bike, RouteEdgeKind.LockBike, RouteEdgeKind.Board, RouteEdgeKind.Ride }));
            Assert.That(o.Route.UsesCar, Is.False);
            Assert.That(ParkAndRideSites.BikeRackSpaces(TransitMode.Bus), Is.EqualTo(0), "no racks at bus stops");
        }

        [Test]
        public void HomeByTheLineThenTheCar()
        {
            RouteNetwork net = Suburb(carBothWays: true);
            var planner = new ParkAndRidePlanner();
            ParkAndRideSite site = CarPark(0f);
            ParkAndRideSites sites = SitesOf(site);
            Assert.That(sites.Take(5UL, site, 3, 10));
            Assert.That(sites.Holds(5UL, out ParkAndRideHolding held));
            ParkAndRideOption back = planner.PlanReturn(net, sites, held, 5000, 0, -3000, 0, new RouteCosts());
            Assert.That(back.Ok);
            Assert.That(back.Site, Is.SameAs(site));
            Assert.That(back.Journey.Legs.Single().Line, Is.EqualTo(3));
            Assert.That(back.Vehicle.UsesCar && !back.Vehicle.UsesTransit);
            Assert.That(back.Vehicle.MetresOf(RouteEdgeKind.Drive), Is.EqualTo(3000f).Within(100.5f));
            Assert.That(back.Seconds, Is.EqualTo(back.Route.Seconds + back.Vehicle.Seconds).Within(1e-2f));
        }

        [Test]
        public void VehiclesLeftAreSavedAndFetchedAfterTwoDays()
        {
            ParkAndRideSite car = CarPark(0f, capacity: 10);
            var bike = new ParkAndRideSite { Kind = ParkAndRideKind.Bike, Key = 77, X = 0f, Z = 50f, Capacity = 20 };
            ParkAndRideSites sites = SitesOf(car, bike);
            Assert.That(sites.Sites.Select(s => s.Kind), Is.EqualTo(new[] { ParkAndRideKind.Car, ParkAndRideKind.Bike }), "kind then key order");
            Assert.That(sites.Take(1UL, car, 2, 10));
            Assert.That(sites.Take(2UL, bike, 1, 11));
            Assert.That(sites.Take(2UL, car, 1, 11), Is.False, "one vehicle left per person");
            sites.Stats.FeesCents = 450;

            var buffer = new MemoryStream();
            using (var w = new BinaryWriter(buffer, System.Text.Encoding.UTF8, true)) sites.Write(w);
            buffer.Position = 0;
            var loaded = new ParkAndRideSites();
            using (var r = new BinaryReader(buffer)) loaded.Read(r, ParkAndRideSites.SaveVersion);
            ParkAndRideSite car2 = CarPark(0f, capacity: 10);
            var bike2 = new ParkAndRideSite { Kind = ParkAndRideKind.Bike, Key = 77, X = 0f, Z = 50f, Capacity = 20 };
            loaded.Set(new[] { bike2, car2 });
            Assert.That(car2.Used, Is.EqualTo(2), "the sites, rebuilt from the world, count what was left");
            Assert.That(bike2.Used, Is.EqualTo(1));
            Assert.That(loaded.Stats.CarTrips, Is.EqualTo(2));
            Assert.That(loaded.Stats.BikeTrips, Is.EqualTo(1));
            Assert.That(loaded.Stats.FeesCents, Is.EqualTo(450));
            Assert.That(loaded.Held.Keys, Is.EqualTo(sites.Held.Keys));

            int revision = loaded.Revision;
            loaded.Set(new[] { car2, bike2 });
            Assert.That(loaded.Revision, Is.EqualTo(revision), "the same sites: nothing to map again");

            Assert.That(loaded.Expire(11), Is.EqualTo(0));
            Assert.That(loaded.Expire(12), Is.EqualTo(1), "the car left on day 10");
            Assert.That(car2.Used, Is.EqualTo(0));
            Assert.That(loaded.Stats.Fetched, Is.EqualTo(2));
            Assert.That(loaded.Holds(2UL, out _));
        }

        [Test]
        public void ModeChoiceWeighsTheCombinedTrips()
        {
            var p = new ModeChoiceParams();
            var o = new TripOptions
            {
                Metres = 8000f,
                CarAvailable = true,
                CarSeconds = 3600f,
                NoOwnBike = true,
                ParkAndRideAvailable = true,
                ParkAndRideGeneralisedSeconds = 1200f,
                ParkAndRideFareCents = 150,
            };
            ModeChoiceResult r = ModeChoice.Choose(o, p, 0.99);
            Assert.That(r.Mode, Is.EqualTo(TripMode.ParkAndRide));
            Assert.That(r.PParkAndRide, Is.GreaterThan(r.PCar));
            Assert.That(r.Probability(TripMode.ParkAndRide), Is.EqualTo(r.PParkAndRide));
            Assert.That(r.PWalk + r.PBike + r.PCar + r.PTransit + r.PTaxi + r.PShared + r.PParkAndRide + r.PBikeAndRide, Is.EqualTo(1f).Within(1e-4f));

            // Without a car of their own nobody parks and rides; without a bike nobody bikes and rides.
            o.CarAvailable = false;
            o.BikeAndRideAvailable = true;
            o.BikeAndRideGeneralisedSeconds = 1500f;
            r = ModeChoice.Choose(o, p, 0.5);
            Assert.That(r.PParkAndRide, Is.EqualTo(0f));
            Assert.That(r.PBikeAndRide, Is.EqualTo(0f));
            o.NoOwnBike = false;
            r = ModeChoice.Choose(o, p, 0.999);
            Assert.That(r.PBikeAndRide, Is.GreaterThan(0f));
            Assert.That(r.Mode, Is.EqualTo(TripMode.BikeAndRide));

            // Not offered: every draw falls as before (shared bikes stay last of the others).
            var shared = new TripOptions { Metres = 2000f, SharedAvailable = true, SharedWalkMetres = 200f, SharedRideSeconds = 600f };
            for (double d = 0.0; d < 1.0; d += 0.05)
            {
                ModeChoiceResult c = ModeChoice.Choose(shared, p, d);
                Assert.That(c.Mode, Is.Not.EqualTo(TripMode.ParkAndRide).And.Not.EqualTo(TripMode.BikeAndRide));
                Assert.That(c.PParkAndRide + c.PBikeAndRide, Is.EqualTo(0f));
            }

            Assert.That(ModeChoice.Choose(shared, p, 0.9999).Mode, Is.EqualTo(TripMode.SharedBike));

            var split = new ModeSplit();
            split.Add(TripMode.ParkAndRide, 3);
            split.Add(TripMode.BikeAndRide, 1);
            Assert.That(split.ParkAndRide, Is.EqualTo(3));
            Assert.That(split.Total, Is.EqualTo(4));
            Assert.That(split.ShareBp(TripMode.BikeAndRide), Is.EqualTo(2500));
        }

        [Test]
        public void PlansAreDeterministic()
        {
            RouteNetwork a = Suburb(), b = Suburb();
            ParkAndRideSites sa = SitesOf(CarPark(0f, fee: 50)), sb = SitesOf(CarPark(0f, fee: 50));
            ParkAndRideOption x = new ParkAndRidePlanner().Plan(a, sa, ParkAndRideKind.Car, -2950, 10, 5020, -5, new RouteCosts(), 4f);
            ParkAndRideOption y = new ParkAndRidePlanner().Plan(b, sb, ParkAndRideKind.Car, -2950, 10, 5020, -5, new RouteCosts(), 4f);
            Assert.That(x.Ok && y.Ok);
            Assert.That(x.GeneralisedSeconds, Is.EqualTo(y.GeneralisedSeconds));
            Assert.That(x.Route.Legs.Select(l => (l.Kind, l.FromNode, l.ToNode)), Is.EqualTo(y.Route.Legs.Select(l => (l.Kind, l.FromNode, l.ToNode))));
        }
    }
}
