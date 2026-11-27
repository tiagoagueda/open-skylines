using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;
using TravelMode = OpenSkylines.Core.Traffic.TravelMode;

namespace OpenSkylines.Tests
{
    /// <summary>Snow on a lane slows road users there (Unity-only: the traffic engine uses Unity.Mathematics).</summary>
    public class RoadSnowTrafficTests
    {
        // 3 by 3 grid. Node id = x * 3 + z.
        const int South = 3, Centre = 4, North = 5;

        static TrafficNetwork LongGrid() =>
            GridNetwork.Build(new GridNetwork.Options { BlockSize = 400f, FourWayControl = IntersectionControl.Uncontrolled });

        [Test]
        public void SnowLossSlowsRoadVehiclesAllAndWalkersHalf()
        {
            TrafficNetwork network = LongGrid();
            int lane = GridNetwork.DrivingLane(network, Centre, North);
            Assert.That(network.SnowSpeedOf(lane, TravelMode.Car), Is.EqualTo(1f));

            uint before = network.SnowRevision;
            network.SetSnowLoss(lane, 400);
            Assert.That(network.SnowRevision, Is.Not.EqualTo(before));
            Assert.That(network.SnowSpeedOf(lane, TravelMode.Car), Is.EqualTo(0.6f).Within(1e-5f));
            Assert.That(network.SnowSpeedOf(lane, TravelMode.Walk), Is.EqualTo(0.8f).Within(1e-5f));
            Assert.That(network.SnowSpeedOf(lane, TravelMode.Tram), Is.EqualTo(1f), "rails are not ploughed by cars' snow");
            Assert.That(network.SnowSpeedOf(network.TurnTraversable(0), TravelMode.Car), Is.EqualTo(1f), "junctions stay clear");

            network.SetSnowLoss(lane, 0);
            Assert.That(network.SnowLossOn(lane), Is.Zero);
        }

        [Test]
        public void RoadWearSlowsCarsAndBikesNotWalkers()
        {
            TrafficNetwork network = LongGrid();
            int lane = GridNetwork.DrivingLane(network, Centre, North);
            Assert.That(network.WearSpeedOf(lane, TravelMode.Car), Is.EqualTo(1f));

            network.SetWearLoss(lane, 200);
            Assert.That(network.WearLossOn(lane), Is.EqualTo(200));
            Assert.That(network.WearSpeedOf(lane, TravelMode.Car), Is.EqualTo(0.8f).Within(1e-5f));
            Assert.That(network.WearSpeedOf(lane, TravelMode.Bike), Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(network.WearSpeedOf(lane, TravelMode.Walk), Is.EqualTo(1f));
            Assert.That(network.WearSpeedOf(network.TurnTraversable(0), TravelMode.Car), Is.EqualTo(1f), "junctions are not worn");

            network.SetWearLoss(lane, 0);
            Assert.That(network.WearSpeedOf(lane, TravelMode.Car), Is.EqualTo(1f));
        }

        [Test]
        public void ACarKeepsUnderTheSpeedTheSnowLeavesIt()
        {
            float Drive(int lossPermille)
            {
                TrafficNetwork network = LongGrid();
                int start = GridNetwork.DrivingLane(network, South, Centre);
                int end = GridNetwork.DrivingLane(network, Centre, North);
                network.SetSnowLoss(start, lossPermille);
                var sim = new TrafficSim(network);
                int id = sim.AddTrip(TravelMode.Car, start, 0f, end, 80f, 0);
                float top = 0f;
                ulong tick = 0;
                for (int i = 0; i < 20 * SimConstants.TicksPerSecond; i++)
                {
                    sim.Step(++tick);
                    TrafficAgent car = sim.Agents[id];
                    if (!car.Finished && car.Route != null && car.Step < car.Route.Steps.Count
                        && car.CurrentStep.Traversable == network.LaneTraversable(start))
                    {
                        top = math.max(top, sim.Agents[id].Speed);
                    }
                }

                return top;
            }

            TrafficNetwork reference = LongGrid();
            float limit = reference.SpeedLimitOf(GridNetwork.DrivingLane(reference, South, Centre), TravelMode.Car);
            float clear = Drive(0);
            float snowy = Drive(500);
            Assert.That(clear, Is.GreaterThan(limit * 0.5f + 0.5f));
            Assert.That(snowy, Is.LessThanOrEqualTo(limit * 0.5f + 0.01f));
        }
    }
}
