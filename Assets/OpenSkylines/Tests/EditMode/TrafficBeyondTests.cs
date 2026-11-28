using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Traffic beyond the governed municipality runs as summed flows (issue #158):
    /// vehicles are handed over at the boundary, counted on the outside lanes, and
    /// come back as agents at the next governed lane, or arrive out there.
    /// </summary>
    public class TrafficBeyondTests
    {
        // 3 by 3 grid, 100 m blocks. Node id = x * 3 + z, at (x * 100, 0, z * 100).
        const int West = 1;    // (0, 100)
        const int Centre = 4;  // (100, 100)
        const int East = 7;    // (200, 100)
        const int NorthEast = 8; // (200, 200)

        // A strip of neighbour 2 between x 120 and 180: the road from the centre to the east lies in it.
        static byte Strip(float x, float z) => x > 120f && x < 180f ? (byte)2 : (byte)1;

        static TrafficSim Sim(DetailMode detail = DetailMode.Everything)
        {
            var sim = new TrafficSim(GridNetwork.Build());
            sim.SetDetail(detail, default);
            sim.SetTerritory(Strip);
            return sim;
        }

        static ulong Run(TrafficSim sim, ulong from, int maxTicks)
        {
            ulong tick = from;
            for (int i = 0; i < maxTicks; i++)
            {
                sim.Step(++tick);
                if (sim.ActiveCount == 0 && sim.PendingCount == 0)
                {
                    break;
                }
            }

            return tick;
        }

        [Test]
        public void LanesInTheStripAreOutside()
        {
            TrafficSim sim = Sim();
            TrafficNetwork network = sim.Network;
            Assert.That(sim.Outside.IsOutside(GridNetwork.DrivingLane(network, Centre, East)), Is.True);
            Assert.That(sim.Outside.IsOutside(GridNetwork.DrivingLane(network, West, Centre)), Is.False);
            Assert.That(sim.Outside.TerritoryOf(GridNetwork.DrivingLane(network, Centre, East)), Is.EqualTo(2));
        }

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        public void ATripThroughTheStripIsSummedThereAndComesBack(DetailMode detail)
        {
            TrafficSim sim = Sim(detail);
            TrafficNetwork network = sim.Network;
            int start = GridNetwork.DrivingLane(network, West, Centre);
            int outside = GridNetwork.DrivingLane(network, Centre, East);
            int end = GridNetwork.DrivingLane(network, East, NorthEast);
            int id = sim.AddTrip(TravelMode.Car, start, 0f, end, 60f, 0);
            Assert.That(id, Is.GreaterThanOrEqualTo(0));

            bool sawBeyond = false;
            ulong tick = 0;
            for (int i = 0; i < 300 * SimConstants.TicksPerSecond && !sim.Agents[id].Finished; i++)
            {
                sim.Step(++tick);
                TrafficAgent agent = sim.Agents[id];
                if (agent.Beyond)
                {
                    sawBeyond = true;
                    Assert.That(sim.Active, Has.No.Member(id), "summed, not an agent");
                    Assert.That(sim.QueueOf(outside), Has.No.Member(id));
                }
            }

            TrafficAgent done = sim.Agents[id];
            Assert.That(sawBeyond, Is.True);
            Assert.That(done.Arrived, Is.True);
            Assert.That(done.HandOvers, Is.EqualTo(1));
            Assert.That(sim.Stats.HandedOut, Is.EqualTo(1));
            Assert.That(sim.Stats.HandedIn, Is.EqualTo(1));
            Assert.That(sim.Stats.ArrivedBeyond, Is.EqualTo(0));
            Assert.That(sim.Stats.Spawned, Is.EqualTo(1), "coming back is the same trip");
            Assert.That(sim.Outside.FlowVph(outside), Is.EqualTo(1), "counted on the outside lane");
            Assert.That(sim.ReservedOn(outside), Is.EqualTo(0f), "no room left taken out there");
        }

        [Test]
        public void AnEmergencyRunStaysAnAgentOnANeighboursLand()
        {
            // #579: blue lights keep their priority beyond the municipality; the car behind them is summed as before.
            TrafficSim sim = Sim();
            TrafficNetwork network = sim.Network;
            int start = GridNetwork.DrivingLane(network, West, Centre);
            int outside = GridNetwork.DrivingLane(network, Centre, East);
            int end = GridNetwork.DrivingLane(network, East, NorthEast);
            int ambulance = sim.AddTrip(TravelMode.Car, start, 0f, end, 60f, 0);
            int car = sim.AddTrip(TravelMode.Car, start, 0f, end, 60f, 3 * SimConstants.TicksPerSecond);
            sim.IsEmergency = id => id == ambulance;

            bool ambulanceOutside = false;
            ulong tick = 0;
            for (int i = 0; i < 300 * SimConstants.TicksPerSecond && !(sim.Agents[ambulance].Finished && sim.Agents[car].Finished); i++)
            {
                sim.Step(++tick);
                TrafficAgent a = sim.Agents[ambulance];
                Assert.That(a.Beyond, Is.False, $"the ambulance is never handed over (tick {tick})");
                ambulanceOutside |= !a.Finished && a.Spawned && a.CurrentStep.Traversable == outside;
            }

            Assert.That(ambulanceOutside, Is.True, "it drove the neighbour's lane as an agent");
            Assert.That(sim.Agents[ambulance].Arrived, Is.True);
            Assert.That(sim.Agents[ambulance].HandOvers, Is.Zero);
            Assert.That(sim.Agents[car].Arrived, Is.True);
            Assert.That(sim.Agents[car].HandOvers, Is.EqualTo(1), "an ordinary car is summed out there");
            Assert.That(sim.Stats.HandedOut, Is.EqualTo(1));
        }

        [Test]
        public void ATripEndingOutsideArrivesThere()
        {
            TrafficSim sim = Sim();
            TrafficNetwork network = sim.Network;
            int start = GridNetwork.DrivingLane(network, West, Centre);
            int end = GridNetwork.DrivingLane(network, Centre, East);
            int id = sim.AddTrip(TravelMode.Car, start, 0f, end, 50f, 0);
            Run(sim, 0, 300 * SimConstants.TicksPerSecond);
            Assert.That(sim.Agents[id].Arrived, Is.True);
            Assert.That(sim.Stats.ArrivedBeyond, Is.EqualTo(1));
            Assert.That(sim.Stats.Arrived, Is.EqualTo(1));
            Assert.That(sim.Stats.HandedIn, Is.EqualTo(0));
        }

        [Test]
        public void BusyOutsideLanesAreSlowerAndRouteCostsSeeIt()
        {
            TrafficSim sim = Sim();
            int outside = GridNetwork.DrivingLane(sim.Network, Centre, East);
            sim.Outside.SetBackground(outside, 3 * sim.Outside.CapacityOf(outside));
            Assert.That(sim.Outside.SlowdownOf(outside), Is.GreaterThan(5f));
            for (ulong tick = 1; tick <= (ulong)LaneCongestion.IntervalTicks; tick++)
            {
                sim.Step(tick); // no vehicles: the measure at the interval sees only the summed flow
            }

            Assert.That(sim.Congestion.ShareOf(outside), Is.LessThan(1f), "the summed flow is measured like a queue");
        }

        [Test]
        public void WithoutTerritoryNothingIsHandedOver()
        {
            var sim = new TrafficSim(GridNetwork.Build());
            TrafficNetwork network = sim.Network;
            int id = sim.AddTrip(TravelMode.Car, GridNetwork.DrivingLane(network, West, Centre), 0f, GridNetwork.DrivingLane(network, East, NorthEast), 60f, 0);
            Run(sim, 0, 300 * SimConstants.TicksPerSecond);
            Assert.That(sim.Agents[id].Arrived, Is.True);
            Assert.That(sim.Stats.HandedOut, Is.EqualTo(0));
        }

        [Test]
        public void ATripBeyondSurvivesASaveAndARoadEdit()
        {
            TrafficSim sim = Sim();
            TrafficNetwork network = sim.Network;
            int start = GridNetwork.DrivingLane(network, West, Centre);
            int end = GridNetwork.DrivingLane(network, East, NorthEast);
            int id = sim.AddTrip(TravelMode.Car, start, 0f, end, 60f, 0);
            ulong tick = 0;
            while (!sim.Agents[id].Beyond && tick < 300UL * (ulong)SimConstants.TicksPerSecond)
            {
                sim.Step(++tick);
            }

            Assert.That(sim.Agents[id].Beyond, Is.True);
            using var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                sim.WriteState(w);
            }

            stream.Position = 0;
            using var r = new System.IO.BinaryReader(stream);
            TrafficSim back = TrafficSim.ReadState(r, network);
            Assert.That(r.BaseStream.Position, Is.EqualTo(stream.Length));
            back.SetTerritory(Strip);
            Assert.That(back.Agents[id].Beyond, Is.True);
            Assert.That(back.Agents[id].HandOvers, Is.EqualTo(1));
            Assert.That(back.Stats.HandedOut, Is.EqualTo(1));
            Assert.That(back.Outside.FlowVph(GridNetwork.DrivingLane(network, Centre, East)), Is.EqualTo(1));

            // A road edit (the same roads rebuilt) keeps it beyond, with its counts.
            TrafficSim rebuilt = TrafficSim.Rebuild(back, GridNetwork.Build());
            Assert.That(rebuilt.Agents[id].Beyond, Is.True);
            Assert.That(rebuilt.Outside.AnyOutside, Is.True);
            Run(rebuilt, tick, 300 * SimConstants.TicksPerSecond);
            Assert.That(rebuilt.Agents[id].Arrived, Is.True);
            Assert.That(rebuilt.Stats.HandedIn, Is.EqualTo(1));
        }
    }
}
