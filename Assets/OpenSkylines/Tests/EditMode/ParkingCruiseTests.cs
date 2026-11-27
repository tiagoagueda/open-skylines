using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>Cruising for a space (issue #173): how far drivers look, where they loop, when they give up.</summary>
    public class ParkingCruiseTests
    {
        [Test]
        public void TheSearchWidensEachLoopUpToALimit()
        {
            Assert.That(ParkingCruise.SearchMetres(400, 0), Is.EqualTo(400));
            Assert.That(ParkingCruise.SearchMetres(400, 1), Is.EqualTo(500));
            Assert.That(ParkingCruise.SearchMetres(400, 3), Is.EqualTo(700));
            Assert.That(ParkingCruise.SearchMetres(400, 50), Is.EqualTo(ParkingCruise.MaxSearchMetres));
            Assert.That(ParkingCruise.SearchMetres(1000, 2), Is.EqualTo(1000), "never nearer than the walk drivers take anyway");
        }

        [Test]
        public void LoopsGoFurtherOutButNeverBeyondTheSearch()
        {
            double last = 0;
            for (int loop = 0; loop < ParkingCruise.MaxLoops; loop++)
            {
                double r = ParkingCruise.LoopRadius(400, loop);
                Assert.That(r, Is.GreaterThanOrEqualTo(last));
                Assert.That(r, Is.LessThanOrEqualTo(ParkingCruise.SearchMetres(400, loop + 1)));
                last = r;
            }

            Assert.That(ParkingCruise.LoopRadius(400, 0), Is.EqualTo(ParkingCruise.FirstLoopMetres));
        }

        [Test]
        public void LoopsSweepEverySideAndReplayTheSame()
        {
            foreach (ulong trip in new ulong[] { 0, 1, 7, 123456789, ulong.MaxValue })
            {
                var seen = new HashSet<int>();
                for (int loop = 0; loop < 8; loop++)
                {
                    int d = ParkingCruise.Direction(trip, loop, 0);
                    Assert.That(d, Is.InRange(0, 7));
                    Assert.That(ParkingCruise.Direction(trip, loop, 0), Is.EqualTo(d), "the same trip loops the same way");
                    seen.Add(d);
                }

                Assert.That(seen.Count, Is.EqualTo(8), "eight loops pass every compass point");

                // The fallbacks: the opposite side first, then across.
                int first = ParkingCruise.Direction(trip, 0, 0);
                Assert.That(ParkingCruise.Direction(trip, 0, 1), Is.EqualTo((first + 4) & 7));
                Assert.That(ParkingCruise.Direction(trip, 0, 2), Is.EqualTo((first + 2) & 7));
            }
        }

        [Test]
        public void TheLoopTargetIsOnTheRing()
        {
            (double x, double z) = ParkingCruise.LoopTarget(100, -50, 400, 42, 2, 0);
            double dx = x - 100, dz = z + 50;
            Assert.That(System.Math.Sqrt(dx * dx + dz * dz), Is.EqualTo(ParkingCruise.LoopRadius(400, 2)).Within(1e-9));
        }

        [Test]
        public void DriversGiveUpAfterTooManyLoopsOrTooLong()
        {
            Assert.That(ParkingCruise.GivesUp(0, 0), Is.False);
            Assert.That(ParkingCruise.GivesUp(ParkingCruise.MaxLoops - 1, ParkingCruise.MaxSeconds - 1), Is.False);
            Assert.That(ParkingCruise.GivesUp(ParkingCruise.MaxLoops, 0), Is.True);
            Assert.That(ParkingCruise.GivesUp(1, ParkingCruise.MaxSeconds), Is.True);
        }

        [Test]
        public void SharesAndAveragesOfNothingAreZero()
        {
            Assert.That(ParkingCruise.Share(0, 0), Is.EqualTo(0));
            Assert.That(ParkingCruise.Share(5, 20), Is.EqualTo(0.25));
            Assert.That(ParkingCruise.Share(30, 20), Is.EqualTo(1), "trips sent before a load are not counted twice");
            Assert.That(ParkingCruise.Average(600, 0), Is.EqualTo(0));
            Assert.That(ParkingCruise.Average(600, 4), Is.EqualTo(150));
        }
    }
}
