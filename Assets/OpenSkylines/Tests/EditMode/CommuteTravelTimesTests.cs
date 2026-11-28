using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The economy's commute times with the congestion commuters expect and public transport (issue #179). Unity-only: it needs the traffic simulation.</summary>
    public class CommuteTravelTimesTests
    {
        static TrafficNetwork Grid() => GridNetwork.Build(new GridNetwork.Options());

        static byte[] Bytes(TrafficSim s, int layout = TrafficSim.StateVersion)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                s.WriteState(w, layout);
            }

            return stream.ToArray();
        }

        [Test]
        public void ExpectedCongestionSlowsTheDrive()
        {
            var sim = new TrafficSim(Grid());
            var times = new TrafficTravelTimes(() => sim);
            MapPoint from = new MapPoint(3, 30), to = new MapPoint(197, 170);
            int free = times.DriveSeconds(from, to);
            Assert.That(free, Is.GreaterThan(0));
            Assert.That(times.DriveSeconds(from, to), Is.EqualTo(free));
            int searches = times.Searches;
            Assert.That(times.DriveSeconds(new MapPoint(4, 31), new MapPoint(196, 171)), Is.GreaterThan(0));
            Assert.That(times.Searches, Is.EqualTo(searches), "doors in the same stretches of the same lanes share a cached drive");

            // A jam right now changes nothing: commuters go by what they expect.
            for (int l = 0; l < sim.Network.Lanes.Count; l++)
            {
                sim.Congestion.SetShare(l, 0.2f);
            }

            Assert.That(times.DriveSeconds(from, to), Is.EqualTo(free));

            // The roads they have learnt to be slow do.
            for (int l = 0; l < sim.Network.Lanes.Count; l++)
            {
                sim.CommuteCongestion.SetShare(l, 0.25f);
            }

            int jammed = times.DriveSeconds(from, to);
            Assert.That(jammed, Is.GreaterThan(free));
            Assert.That(new TrafficTravelTimes(() => sim).DriveSeconds(from, to), Is.EqualTo(jammed), "a fresh cache gives the same time");
        }

        /// <summary>
        /// Issue #550: commutes route at the traffic's daily copy of the expected
        /// congestion, so the folds every five minutes keep the cached drives; the
        /// next day's copy routes again. The copy is saved and read back.
        /// </summary>
        [Test]
        public void CachedDrivesLastTheDay()
        {
            var sim = new TrafficSim(Grid());
            var times = new TrafficTravelTimes(() => sim);
            MapPoint from = new MapPoint(3, 30), to = new MapPoint(197, 170);
            void All(float share)
            {
                for (int l = 0; l < sim.Network.Lanes.Count; l++)
                {
                    sim.CommuteCongestion.SetShare(l, share);
                }
            }

            All(0.9f);
            sim.TakeDailyCommuteCongestion();
            int slowed = times.DriveSeconds(from, to);
            int searches = times.Searches;
            All(0.3f); // the folds of the day move it
            Assert.That(times.DriveSeconds(from, to), Is.EqualTo(slowed));
            Assert.That(times.Searches, Is.EqualTo(searches), "the cached drive is kept all day");

            sim.TakeDailyCommuteCongestion(); // the next day
            int jammed = times.DriveSeconds(from, to);
            Assert.That(times.Searches, Is.GreaterThan(searches), "routed again");
            Assert.That(jammed, Is.GreaterThan(slowed));
            Assert.That(new TrafficTravelTimes(() => sim).DriveSeconds(from, to), Is.EqualTo(jammed), "a fresh cache gives the same time");

            // Saved and read back: a loaded game routes at the same day's copy, not at the expected congestion now.
            All(1f);
            byte[] saved = Bytes(sim);
            using var r = new BinaryReader(new MemoryStream(saved));
            TrafficSim back = TrafficSim.ReadState(r, sim.Network);
            Assert.That(back.DailyCommuteCongestion.ShareOf(0), Is.EqualTo(0.3f).Within(1e-6f));
            Assert.That(new TrafficTravelTimes(() => back).DriveSeconds(from, to), Is.EqualTo(jammed));
            Assert.That(Bytes(back), Is.EqualTo(saved), "read back, it writes the same bytes");
        }

        /// <summary>Issue #441: a drive between roads not joined to each other at all is no way, answered without a search.</summary>
        [Test]
        public void RoadsNotJoinedAreNoWayWithoutASearch()
        {
            (TrafficNetwork network, _, _) = Island();
            var sim = new TrafficSim(network);
            var times = new TrafficTravelTimes(() => sim);
            MapPoint inTown = new MapPoint(-100, 2), onTheIsland = new MapPoint(1050, 2);
            Assert.That(times.DriveSeconds(inTown, new MapPoint(300, 2)), Is.GreaterThan(0), "the town's own drives still go");
            int searches = times.Searches;
            Assert.That(times.DriveSeconds(inTown, onTheIsland), Is.EqualTo(-1));
            Assert.That(times.DriveSeconds(onTheIsland, inTown), Is.EqualTo(-1));
            Assert.That(times.Searches, Is.EqualTo(searches), "no search");
            Assert.That(times.Unjoined, Is.EqualTo(2));
        }

        /// <summary>
        /// A street of two lanes west to east (an approach, then a street on), and
        /// a lane of its own far to the east that no turn joins: an island.
        /// </summary>
        static (TrafficNetwork network, int approach, int street) Island()
        {
            var b = new TrafficNetworkBuilder();
            int w = b.AddIntersection(new float3(-200, 0, 0));
            int a = b.AddIntersection(new float3(0, 0, 0));
            int c = b.AddIntersection(new float3(400, 0, 0));
            int approach = b.AddLane(LaneKind.Driving, w, a, new Polyline(new float3(-200, 0, 0), new float3(-5, 0, 0)), 14f, 1);
            int street = b.AddLane(LaneKind.Driving, a, c, new Polyline(new float3(5, 0, 0), new float3(395, 0, 0)), 14f, 2);
            b.AddTurn(approach, street);
            int i0 = b.AddIntersection(new float3(1000, 0, 0));
            int i1 = b.AddIntersection(new float3(1100, 0, 0));
            b.AddLane(LaneKind.Driving, i0, i1, new Polyline(new float3(1000, 0, 0), new float3(1100, 0, 0)), 14f, 3);
            return (b.Build(), approach, street);
        }

        /// <summary>
        /// Issue #550: many commutes to one place in one search backwards from it
        /// give the times one search a home gives (the plain search's: the network
        /// is too small for the route hierarchy), and no way to the island.
        /// </summary>
        [Test]
        public void ManyCommutesToOnePlaceInOneSearchAreTheOneByOneTimes()
        {
            var sim = new TrafficSim(Grid());
            var times = new TrafficTravelTimes(() => sim);
            MapPoint work = new MapPoint(197, 170);
            var homes = new List<MapPoint> { new MapPoint(3, 30), new MapPoint(100, 3), new MapPoint(30, 197), new MapPoint(150, 100), new MapPoint(50000, 0) };
            var many = new int[homes.Count];
            times.CommuteSecondsTo(work, homes, 3600, many);
            Assert.That(times.ReachSearches, Is.EqualTo(1));
            for (int i = 0; i < homes.Count; i++)
            {
                int one = new TrafficTravelTimes(() => sim).CommuteSeconds(homes[i], work);
                Assert.That(many[i], Is.EqualTo(one).Within(1), $"home {i}");
            }

            Assert.That(many[0], Is.GreaterThan(0));
            Assert.That(many[4], Is.EqualTo(-1), "too far from any road");

            (TrafficNetwork island, _, _) = Island();
            var islandSim = new TrafficSim(island);
            var islandTimes = new TrafficTravelTimes(() => islandSim);
            var seconds = new int[2];
            islandTimes.CommuteSecondsTo(new MapPoint(300, 2), new List<MapPoint> { new MapPoint(-100, 2), new MapPoint(1050, 2) }, 3600, seconds);
            Assert.That(seconds[0], Is.GreaterThan(0), "along the street");
            Assert.That(seconds[1], Is.EqualTo(-1), "the island is no way");
        }

        [Test]
        public void CommuteIsTheBetterOfDrivingAndPublicTransport()
        {
            var sim = new TrafficSim(Grid());
            var times = new TrafficTravelTimes(() => sim);
            MapPoint from = new MapPoint(3, 30), to = new MapPoint(197, 170);
            int drive = times.DriveSeconds(from, to);
            Assert.That(times.CommuteSeconds(from, to), Is.EqualTo(drive), "no public transport");

            // The grid is small (a drive of half a minute or so): compare against the drive, not a fixed time.
            Assert.That(drive, Is.GreaterThan(1));
            times.TransitSeconds = (a, b) => drive - 1;
            Assert.That(times.CommuteSeconds(from, to), Is.EqualTo(drive - 1), "the bus is quicker");
            times.TransitSeconds = (a, b) => drive + 100;
            Assert.That(times.CommuteSeconds(from, to), Is.EqualTo(drive), "the car is quicker");
            times.TransitSeconds = (a, b) => -1;
            Assert.That(times.CommuteSeconds(from, to), Is.EqualTo(drive));
            times.TransitSeconds = (a, b) => 1234;
            Assert.That(times.CommuteSeconds(new MapPoint(50000, 0), from), Is.EqualTo(1234), "too far from a road to drive, but a bus goes");

            Assert.That(TrafficTravelTimes.Best(-1, -1), Is.EqualTo(-1));
            Assert.That(TrafficTravelTimes.Best(5, -1), Is.EqualTo(5));
            Assert.That(TrafficTravelTimes.Best(-1, 7), Is.EqualTo(7));
            Assert.That(TrafficTravelTimes.Best(9, 7), Is.EqualTo(7));
        }

        [Test]
        public void ExpectedCongestionIsSavedAndOlderSavesStartFromTheMeasure()
        {
            TrafficNetwork network = Grid();
            var sim = new TrafficSim(network);
            sim.CommuteCongestion.SetShare(2, 0.4f);
            sim.Congestion.SetShare(3, 0.6f);

            byte[] saved = Bytes(sim);
            using (var r = new BinaryReader(new MemoryStream(saved)))
            {
                TrafficSim back = TrafficSim.ReadState(r, network);
                Assert.That(back.CommuteCongestion.ShareOf(2), Is.EqualTo(0.4f));
                Assert.That(back.CommuteCongestion.ShareOf(3), Is.EqualTo(1f));
                Assert.That(Bytes(back), Is.EqualTo(saved), "read back, it writes the same bytes");
            }

            // A version 7 save had none: it starts from the measured lane speeds.
            using (var r = new BinaryReader(new MemoryStream(Bytes(sim, 7))))
            {
                TrafficSim old = TrafficSim.ReadState(r, network, 7);
                Assert.That(old.CommuteCongestion.ShareOf(2), Is.EqualTo(1f));
                Assert.That(old.CommuteCongestion.ShareOf(3), Is.EqualTo(0.6f));
            }
        }
    }
}
