using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Route estimates that know the vehicle and the weather (#563: heavy-vehicle limits, the
    /// weather's speed), and trains and emergency vehicles due at a movable bridge (#564).
    /// </summary>
    public class RouteEstimateTests
    {
        /// <summary>
        /// From a lane west of S to a lane east of E: straight along a fast road (30 m/s, 10 for
        /// heavy vehicles, 1 km), or round by M on two ordinary roads (20 m/s, about 1.17 km).
        /// </summary>
        static TrafficNetwork TwoWays(out int from, out int to, out int direct)
        {
            var b = new TrafficNetworkBuilder();
            int w = b.AddIntersection(new float3(-100f, 0f, 0f));
            int s = b.AddIntersection(float3.zero);
            int m = b.AddIntersection(new float3(500f, 0f, 300f));
            int e = b.AddIntersection(new float3(1000f, 0f, 0f));
            int x = b.AddIntersection(new float3(1100f, 0f, 0f));
            from = b.AddLane(LaneKind.Driving, w, s, new Polyline(new float3(-100f, 0f, 0f), new float3(-5f, 0f, 0f)), 20f, 1);
            direct = b.AddLane(LaneKind.Driving, s, e, new Polyline(new float3(5f, 0f, 0f), new float3(995f, 0f, 0f)), 30f, 2);
            b.SetHeavySpeedLimit(direct, 10f);
            int sm = b.AddLane(LaneKind.Driving, s, m, new Polyline(new float3(4f, 0f, 3f), new float3(496f, 0f, 297f)), 20f, 3);
            int me = b.AddLane(LaneKind.Driving, m, e, new Polyline(new float3(504f, 0f, 297f), new float3(996f, 0f, 3f)), 20f, 4);
            to = b.AddLane(LaneKind.Driving, e, x, new Polyline(new float3(1005f, 0f, 0f), new float3(1100f, 0f, 0f)), 20f, 5);
            b.AddTurn(from, direct);
            b.AddTurn(from, sm);
            b.AddTurn(sm, me);
            b.AddTurn(direct, to);
            b.AddTurn(me, to);
            return b.Build();
        }

        static bool Uses(Route route, int lane)
        {
            foreach (RouteStep step in route.Steps)
            {
                if (step.Traversable == lane) return true;
            }

            return false;
        }

        [Test]
        public void LorriesAndBusesAreRoutedAtTheirOwnLimits()
        {
            TrafficNetwork network = TwoWays(out int from, out int to, out int direct);
            var finder = new Pathfinder(network);
            Route car = finder.Find(TravelMode.Car, 33f, from, 10f, to, 50f);
            Route lorry = finder.Find(TravelMode.Car, 33f, from, 10f, to, 50f, null, null, VehicleClasses.Lorry);
            Route bus = finder.Find(TravelMode.Bus, 33f, from, 10f, to, 50f);
            Assert.That(Uses(car, direct), Is.True, "a car takes the fast road");
            Assert.That(Uses(lorry, direct), Is.False, "a lorry, held to 10 m/s on it, goes round");
            Assert.That(Uses(bus, direct), Is.False, "so does a bus");

            // Along the fast road anyway, a lorry's estimate is at its own limit.
            float carAhead = finder.SecondsAhead(TravelMode.Car, 33f, car, 0, 10f);
            float lorryAhead = finder.SecondsAhead(TravelMode.Car, 33f, car, 0, 10f, VehicleClasses.Lorry);
            Assert.That(lorryAhead, Is.GreaterThan(carAhead + 60f));
        }

        [Test]
        public void EstimatesKnowTheWeatherButTheWayIsTheSame()
        {
            TrafficNetwork network = TwoWays(out int from, out int to, out _);
            var finder = new Pathfinder(network);
            Route dry = finder.Find(TravelMode.Car, 33f, from, 10f, to, 50f);
            finder.WeatherSpeedFactor = 0.5f;
            Route snowy = finder.Find(TravelMode.Car, 33f, from, 10f, to, 50f);
            Assert.That(snowy.Seconds, Is.EqualTo(dry.Seconds * 2f).Within(dry.Seconds * 1e-4f), "half the speed, twice the time");
            Assert.That(snowy.Steps.Count, Is.EqualTo(dry.Steps.Count));
            for (int i = 0; i < dry.Steps.Count; i++)
            {
                Assert.That(snowy.Steps[i].Traversable, Is.EqualTo(dry.Steps[i].Traversable), "the same way");
            }

            Assert.That(finder.SecondsAhead(TravelMode.Car, 33f, dry, 0, 10f), Is.EqualTo(snowy.Seconds).Within(snowy.Seconds * 1e-4f));
            Assert.That(finder.WeatherShareOf(TravelMode.Walk), Is.EqualTo(0.75f).Within(1e-6f), "people on foot lose half as much");
            Assert.That(finder.WeatherShareOf(TravelMode.Tram), Is.EqualTo(1f), "trams keep to their timetable speeds");

            // The traffic passes its weather on.
            var sim = new TrafficSim(network);
            sim.SetWeather(0.6f, 1.5f);
            Assert.That(sim.Pathfinder.WeatherSpeedFactor, Is.EqualTo(0.6f).Within(1e-6f));
        }

        [Test]
        public void AnEmergencyVehicleOnItsWayIsDueAtALaneAhead()
        {
            TrafficNetwork network = TwoWays(out int from, out int to, out int direct);
            var sim = new TrafficSim(network) { IsEmergency = id => true };
            int ambulance = sim.AddTrip(TravelMode.Car, from, 10f, to, 50f, 0);
            Assert.That(ambulance, Is.GreaterThanOrEqualTo(0));
            sim.Step(1);
            sim.DueAt(direct, out bool train, out bool emergency);
            Assert.That(emergency, Is.True, "the fast road is just ahead on its way");
            Assert.That(train, Is.False);

            sim.DueAt(from, out _, out emergency);
            Assert.That(emergency, Is.False, "the lane it is on is not ahead of it");

            var quiet = new TrafficSim(TwoWays(out from, out to, out direct));
            quiet.AddTrip(TravelMode.Car, from, 10f, to, 50f, 0);
            quiet.Step(1);
            quiet.DueAt(direct, out _, out emergency);
            Assert.That(emergency, Is.False, "an ordinary car holds no bridge back");
        }
    }
}
