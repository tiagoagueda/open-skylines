using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Trips taken off in gridlocks: when they go again, and the spots the player is shown.</summary>
    public class GridlockLogTests
    {
        const ulong Minute = 60UL * SimConstants.TicksPerSecond;

        [Test]
        public void RetriesWaitLongerEachTimeAndAreLimited()
        {
            Assert.That(GridlockLog.RetryDelay(1), Is.EqualTo(Minute));
            Assert.That(GridlockLog.RetryDelay(2), Is.EqualTo(2 * Minute));
            Assert.That(GridlockLog.RetryDelay(3), Is.EqualTo(3 * Minute));
            Assert.That(GridlockLog.MayRetry(0), Is.True);
            Assert.That(GridlockLog.MayRetry(GridlockLog.MaxRetries - 1), Is.True);
            Assert.That(GridlockLog.MayRetry(GridlockLog.MaxRetries), Is.False);
        }

        [Test]
        public void RemovalsAtOneJunctionAreOneSpot()
        {
            var log = new GridlockLog();
            log.Record(100f, 2f, 100f, false, 10);
            log.Record(101f, 2f, 102f, false, 20); // the same junction's other corner
            log.Record(300f, 0f, -50f, true, 30);
            Assert.That(log.Count, Is.EqualTo(2));
            GridlockSpot first = log.Spots.Single(s => s.Key == GridlockLog.KeyOf(100f, 100f));
            Assert.That(first.TakenOff, Is.EqualTo(2));
            Assert.That(first.GivenUp, Is.EqualTo(0));
            Assert.That(first.X, Is.EqualTo(100f), "where the first removal was");
            Assert.That(first.FirstTick, Is.EqualTo(10UL));
            Assert.That(first.LastTick, Is.EqualTo(20UL));
            GridlockSpot other = log.Spots.Single(s => s.Key == GridlockLog.KeyOf(300f, -50f));
            Assert.That(other.GivenUp, Is.EqualTo(1));
        }

        [Test]
        public void KeysTellNegativeAndPositiveSquaresApart()
        {
            Assert.That(GridlockLog.KeyOf(-1f, 1f), Is.Not.EqualTo(GridlockLog.KeyOf(1f, 1f)));
            Assert.That(GridlockLog.KeyOf(1f, -1f), Is.Not.EqualTo(GridlockLog.KeyOf(1f, 1f)));
            Assert.That(GridlockLog.KeyOf(-1f, -1f), Is.Not.EqualTo(GridlockLog.KeyOf(-1f, 1f)));
        }

        [Test]
        public void QuietSpotsAreForgottenAfterAnHour()
        {
            var log = new GridlockLog();
            log.Record(0f, 0f, 0f, false, 100);
            int revision = log.Revision;
            log.Forget(100 + GridlockLog.MemoryTicks);
            Assert.That(log.Count, Is.EqualTo(1));
            Assert.That(log.Revision, Is.EqualTo(revision), "nothing changed");
            log.Forget(101 + GridlockLog.MemoryTicks);
            Assert.That(log.Count, Is.EqualTo(0));
            Assert.That(log.Revision, Is.GreaterThan(revision));
        }

        [Test]
        public void AReportCoversOnlyWhatIsNewAndPointsAtTheWorstPlace()
        {
            var log = new GridlockLog();
            var reported = new Dictionary<long, (int takenOff, int givenUp, ulong since)>();
            Assert.That(log.Report(reported).TakenOff, Is.EqualTo(0));

            log.Record(0f, 0f, 0f, false, 1);
            log.Record(500f, 0f, 500f, false, 2);
            log.Record(500f, 0f, 500f, true, 3);
            GridlockReport first = log.Report(reported);
            Assert.That(first.TakenOff, Is.EqualTo(3));
            Assert.That(first.GivenUp, Is.EqualTo(1));
            Assert.That(first.Places, Is.EqualTo(2));
            Assert.That(first.AtWorst, Is.EqualTo(2));
            Assert.That(first.Worst.X, Is.EqualTo(500f));

            Assert.That(log.Report(reported).TakenOff, Is.EqualTo(0), "told once");

            log.Record(0f, 0f, 0f, false, 4);
            GridlockReport second = log.Report(reported);
            Assert.That(second.TakenOff, Is.EqualTo(1));
            Assert.That(second.Places, Is.EqualTo(1));
            Assert.That(second.Worst.X, Is.EqualTo(0f));
            Assert.That(second.GivenUp, Is.EqualTo(0));
        }

        [Test]
        public void AfterALoadOldRemovalsAreNotNews()
        {
            var log = new GridlockLog();
            log.Record(0f, 0f, 0f, false, 1);
            var reported = new Dictionary<long, (int takenOff, int givenUp, ulong since)>();
            log.MarkReported(reported);
            Assert.That(log.Report(reported).TakenOff, Is.EqualTo(0));

            // A forgotten spot leaves the reported list too, so a new one there is news again.
            log.Forget(2 + GridlockLog.MemoryTicks);
            log.Record(0f, 0f, 0f, false, 3 + GridlockLog.MemoryTicks);
            Assert.That(log.Report(reported).TakenOff, Is.EqualTo(1));
        }

        [Test]
        public void TheSameLogGivesTheSameBytesAndReadsBack()
        {
            GridlockLog Build(bool reversed)
            {
                var log = new GridlockLog();
                var removals = new List<(float x, float z, bool givenUp, ulong tick)>
                {
                    (10f, 10f, false, 5), (-200f, 40f, true, 6), (900f, -900f, false, 7),
                };
                if (reversed)
                {
                    removals.Reverse();
                }

                foreach ((float x, float z, bool givenUp, ulong tick) in removals)
                {
                    log.Record(x, 1f, z, givenUp, tick);
                }

                return log;
            }

            byte[] Bytes(GridlockLog log)
            {
                using var stream = new MemoryStream();
                using (var w = new BinaryWriter(stream))
                {
                    log.Write(w);
                }

                return stream.ToArray();
            }

            byte[] a = Bytes(Build(false));
            byte[] b = Bytes(Build(true));
            Assert.That(b, Is.EqualTo(a), "the order removals came in does not matter");
            GridlockLog back = GridlockLog.Read(new BinaryReader(new MemoryStream(a)));
            Assert.That(Bytes(back), Is.EqualTo(a));
            Assert.That(back.Count, Is.EqualTo(3));
            Assert.That(back.Spots.Select(s => s.Key), Is.Ordered, "in key order, whatever order they came in");
            Assert.That(Bytes(Build(false).Clone()), Is.EqualTo(a));
        }
    }
}
