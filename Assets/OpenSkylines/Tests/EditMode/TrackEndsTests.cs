using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Rail;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Open track ends (#417): a track that ends with nothing beyond it gets a
    /// buffer stop, one per track end, and no main signal at the lane leaving
    /// it; a joined end gets neither; track leaving the map is not an end; a
    /// dead-end siding gets a shunting signal where it meets the network (#436).
    /// </summary>
    public class TrackEndsTests
    {
        [TearDown]
        public void ResetPieces() => TrackEnds.ResetEndPieces();

        /// <summary>The two lanes of a track running both ways along +X from x0 to x1: their ends at x1 (in) and starts at x1 (out), as the network has them.</summary>
        static IEnumerable<TrackEnds.LaneEnd> Track(int laneOut, int laneBack, double x0, double x1, double z, bool joinedAtX0, bool joinedAtX1)
        {
            // laneOut runs x0 -> x1, laneBack x1 -> x0.
            yield return new TrackEnds.LaneEnd { Lane = laneOut, AtStart = true, X = x0, Z = z, OutX = -1, Joined = joinedAtX0, RailKind = (byte)(RailKind.Heavy + 1) };
            yield return new TrackEnds.LaneEnd { Lane = laneOut, AtStart = false, X = x1, Z = z, OutX = 1, Joined = joinedAtX1, RailKind = (byte)(RailKind.Heavy + 1) };
            yield return new TrackEnds.LaneEnd { Lane = laneBack, AtStart = true, X = x1, Z = z, OutX = 1, Joined = joinedAtX1, RailKind = (byte)(RailKind.Heavy + 1) };
            yield return new TrackEnds.LaneEnd { Lane = laneBack, AtStart = false, X = x0, Z = z, OutX = -1, Joined = joinedAtX0, RailKind = (byte)(RailKind.Heavy + 1) };
        }

        [Test]
        public void OpenEndGetsOneBufferStopPerTrack()
        {
            var ends = new List<TrackEnds.LaneEnd>(Track(4, 5, 0, 300, 0, joinedAtX0: true, joinedAtX1: false));
            List<TrackEnds.Stop> stops = TrackEnds.Find(ends);
            Assert.AreEqual(1, stops.Count, "one buffer stop for the track's two lanes");
            Assert.AreEqual(300.0, stops[0].X, 1e-9);
            Assert.AreEqual(1.0, stops[0].OutX, 1e-9, "pointing out of the track, the way a train runs into it");
            Assert.AreEqual(4, stops[0].Lane);
        }

        [Test]
        public void JoinedTrackHasNoBufferStop()
        {
            var ends = new List<TrackEnds.LaneEnd>(Track(4, 5, 0, 300, 0, joinedAtX0: true, joinedAtX1: true));
            Assert.AreEqual(0, TrackEnds.Find(ends).Count);
        }

        [Test]
        public void EndWhereOneDirectionRunsOnIsNotOpen()
        {
            var ends = new List<TrackEnds.LaneEnd>(Track(4, 5, 0, 300, 0, joinedAtX0: true, joinedAtX1: false));
            // The lane back is joined at x1 (a one-way connection from elsewhere): trains pass, no buffer stop.
            for (int i = 0; i < ends.Count; i++)
            {
                if (ends[i].Lane == 5 && ends[i].AtStart)
                {
                    TrackEnds.LaneEnd e = ends[i];
                    e.Joined = true;
                    ends[i] = e;
                }
            }

            Assert.AreEqual(0, TrackEnds.Find(ends).Count);
        }

        [Test]
        public void EachTrackOfADoubleTrackEndsInItsOwnStop()
        {
            var ends = new List<TrackEnds.LaneEnd>();
            ends.AddRange(Track(10, 11, 0, 200, -2.25, true, false));
            ends.AddRange(Track(12, 13, 0, 200, 2.25, true, false));
            List<TrackEnds.Stop> stops = TrackEnds.Find(ends);
            Assert.AreEqual(2, stops.Count);
            Assert.AreEqual(-2.25, stops[0].Z, 1e-9);
            Assert.AreEqual(2.25, stops[1].Z, 1e-9);
        }

        [Test]
        public void BothEndsOfALoneTrackAreClosed()
        {
            var ends = new List<TrackEnds.LaneEnd>(Track(1, 2, -50, 50, 0, false, false));
            List<TrackEnds.Stop> stops = TrackEnds.Find(ends);
            Assert.AreEqual(2, stops.Count);
            Assert.AreEqual(0.0, stops[0].OutX + stops[1].OutX, 1e-9, "the two stops face each other");
        }

        [Test]
        public void TrackLeavingTheMapIsNotAnEnd()
        {
            // A 2 km map: the track runs off its east edge at x = 1000.
            var ends = new List<TrackEnds.LaneEnd>(Track(4, 5, 0, 990, 0, true, false));
            Assert.AreEqual(0, TrackEnds.Find(ends, 1000, 1000).Count);
            Assert.AreEqual(1, TrackEnds.Find(ends).Count, "without a map edge the same end is open");
        }

        [Test]
        public void TheSameStopsWhateverTheOrder()
        {
            var ends = new List<TrackEnds.LaneEnd>();
            ends.AddRange(Track(10, 11, 0, 200, -2.25, false, false));
            ends.AddRange(Track(12, 13, 0, 200, 2.25, false, false));
            List<TrackEnds.Stop> a = TrackEnds.Find(ends);
            ends.Reverse();
            List<TrackEnds.Stop> b = TrackEnds.Find(ends);
            Assert.AreEqual(a.Count, b.Count);
            for (int i = 0; i < a.Count; i++)
            {
                Assert.AreEqual(a[i].Lane, b[i].Lane);
                Assert.AreEqual(a[i].X, b[i].X, 1e-12);
                Assert.AreEqual(a[i].Z, b[i].Z, 1e-12);
            }
        }

        [Test]
        public void ACrossingTrackIsAnotherEnd()
        {
            // Two tracks ending at the same point at right angles (a turntable, say) stay two ends.
            var ends = new List<TrackEnds.LaneEnd>
            {
                new TrackEnds.LaneEnd { Lane = 1, X = 0, Z = 0, OutX = 1, OutZ = 0 },
                new TrackEnds.LaneEnd { Lane = 2, X = 0, Z = 0, OutX = 0, OutZ = 1 },
            };
            Assert.AreEqual(2, TrackEnds.Find(ends).Count);
        }

        [Test]
        public void SignalsOnlyWhereTrainsComeIn()
        {
            Assert.IsFalse(TrackEnds.SignalAtEntrance(railTurnIn: false), "the lane leaving an open end");
            Assert.IsTrue(TrackEnds.SignalAtEntrance(railTurnIn: true), "after a junction or a block boundary");
            Assert.IsTrue(TrackEnds.ShuntingSignalAtExit(false, true, 300), "a siding's way out to the points");
            Assert.IsFalse(TrackEnds.ShuntingSignalAtExit(true, true, 300), "a through track");
            Assert.IsFalse(TrackEnds.ShuntingSignalAtExit(false, false, 300), "a track joined to nothing");
            Assert.IsFalse(TrackEnds.ShuntingSignalAtExit(false, true, 5000), "a long branch is not a siding");
        }

        [Test]
        public void OneSignalBoxPerJunctionArea()
        {
            // Two junctions of a station throat 200 m apart, and one 3 km down the line.
            var junctions = new List<(int id, double x, double z)> { (9, 3000, 0), (4, 200, 0), (2, 0, 0) };
            Assert.That(TrackEnds.JunctionAreas(junctions), Is.EqualTo(new List<int> { 2, 9 }), "the area's first junction by id, in id order");
            Assert.That(TrackEnds.JunctionAreas(junctions, 100), Is.EqualTo(new List<int> { 2, 4, 9 }), "closer areas split the throat");
            Assert.That(TrackEnds.JunctionAreas(new List<(int, double, double)>()), Is.Empty);
        }

        [Test]
        public void EndPiecesByKindOfRailway()
        {
            Assert.AreEqual(TrackEnds.BufferStop, TrackEnds.EndPieceFor((byte)(RailKind.Heavy + 1)));
            Assert.AreEqual(TrackEnds.BufferStop, TrackEnds.EndPieceFor((byte)(RailKind.Metro + 1)), "metro uses the same buffer stop");
            Assert.AreEqual(TrackEnds.BufferStop, TrackEnds.EndPieceFor(0));
            TrackEnds.SetEndPiece(RailKind.LightRail, null);
            TrackEnds.SetEndPiece(RailKind.Metro, "mod.metro/tunnel-buffer");
            Assert.IsNull(TrackEnds.EndPieceFor((byte)(RailKind.LightRail + 1)));
            Assert.AreEqual("mod.metro/tunnel-buffer", TrackEnds.EndPieceFor((byte)(RailKind.Metro + 1)));
            TrackEnds.ResetEndPieces();
            Assert.AreEqual(TrackEnds.BufferStop, TrackEnds.EndPieceFor((byte)(RailKind.LightRail + 1)));
        }
    }
}
