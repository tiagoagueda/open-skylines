using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;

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
