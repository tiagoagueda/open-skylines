using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Measured lane speeds the route costs use: measuring, blending, rerouting rule, saving.</summary>
    public class LaneCongestionTests
    {
        [Test]
        public void StartsFreeAndMeasuresAtFixedTicks()
        {
            var c = new LaneCongestion(3);
            Assert.That(c.SlowedLanes, Is.EqualTo(0));
            Assert.That(c.ShareOf(1), Is.EqualTo(1f));
            Assert.That(c.ShareOf(-1), Is.EqualTo(1f), "an unknown lane is free");
            Assert.That(c.ShareOf(9), Is.EqualTo(1f));
            Assert.That(LaneCongestion.IsDue(0), Is.True);
            Assert.That(LaneCongestion.IsDue((ulong)LaneCongestion.IntervalTicks), Is.True);
            Assert.That(LaneCongestion.IsDue((ulong)LaneCongestion.IntervalTicks + 1), Is.False);
            Assert.That(LaneCongestion.IntervalTicks, Is.EqualTo(LaneCongestion.IntervalSeconds * SimConstants.TicksPerSecond));
        }

        [Test]
        public void BlendsSlowLanesAndFreesEmptyOnes()
        {
            var c = new LaneCongestion(3);
            c.Begin();
            c.Add(0, 0f, 10f);
            c.Add(0, 2f, 10f);   // mean share 0.1
            c.Add(1, 20f, 10f);  // faster than free counts as free
            c.Add(2, 5f, 0f);    // no free speed: ignored
            c.Add(7, 1f, 10f);   // no such lane: ignored
            Assert.That(c.End(300), Is.EqualTo(1));
            Assert.That(c.MeasuredTick, Is.EqualTo(300ul));
            Assert.That(c.ShareOf(0), Is.EqualTo(0.55f).Within(1e-5f), "halfway from free to the measure");
            Assert.That(c.ShareOf(1), Is.EqualTo(1f));
            Assert.That(c.ShareOf(2), Is.EqualTo(1f));

            c.Begin();
            c.Add(0, 1f, 10f);
            c.End(600);
            Assert.That(c.ShareOf(0), Is.EqualTo(0.325f).Within(1e-5f));
            Assert.That(c.CostShareOf(0), Is.EqualTo(0.325f).Within(1e-5f));

            c.Begin();
            c.End(900);
            Assert.That(c.ShareOf(0), Is.EqualTo(1f), "a lane with nobody on it is free again");
        }

        [Test]
        public void CostsNeverFallBelowTheFloor()
        {
            var c = new LaneCongestion(1);
            c.SetShare(0, 0f);
            Assert.That(c.ShareOf(0), Is.EqualTo(0f));
            Assert.That(c.CostShareOf(0), Is.EqualTo(LaneCongestion.MinShare));
            c.SetShare(0, 3f);
            Assert.That(c.ShareOf(0), Is.EqualTo(1f));
        }

        [Test]
        public void DriversSwapOnlyForAClearGain()
        {
            Assert.That(LaneCongestion.WorthRerouting(200f, 150f), Is.True);
            Assert.That(LaneCongestion.WorthRerouting(200f, 185f), Is.False, "under 20 seconds saved");
            Assert.That(LaneCongestion.WorthRerouting(60f, 45f), Is.False, "saves 15 s only");
            Assert.That(LaneCongestion.WorthRerouting(1000f, 960f), Is.False, "under 15 % quicker");
            Assert.That(LaneCongestion.WorthRerouting(1000f, 840f), Is.True);
        }

        [Test]
        public void CarriesSharesToTheLanesStillThere()
        {
            var old = new LaneCongestion(3);
            old.Begin();
            old.Add(0, 0f, 10f);
            old.Add(2, 0f, 10f);
            old.End(300);
            var next = new LaneCongestion(2);
            next.CarryFrom(old, l => l == 2 ? 0 : -1);
            Assert.That(next.MeasuredTick, Is.EqualTo(300ul));
            Assert.That(next.ShareOf(0), Is.EqualTo(0.5f), "old lane 2 is new lane 0");
            Assert.That(next.ShareOf(1), Is.EqualTo(1f));
        }

        [Test]
        public void SavesTheSameBytesAndReadsBackByLaneOrKey()
        {
            var c = new LaneCongestion(4);
            c.Begin();
            c.Add(1, 2f, 10f);
            c.Add(3, 0f, 10f);
            c.End(600);
            long[] keys = { 100, 101, 102, 103 };

            byte[] Bytes(LaneCongestion x)
            {
                using var stream = new MemoryStream();
                using (var w = new BinaryWriter(stream))
                {
                    x.Write(w, l => keys[l]);
                }

                return stream.ToArray();
            }

            byte[] saved = Bytes(c);
            Assert.That(saved.Length, Is.EqualTo(8 + 4 + 2 * 16));

            LaneCongestion.Saved read;
            using (var r = new BinaryReader(new MemoryStream(saved)))
            {
                read = LaneCongestion.Read(r);
            }

            var same = new LaneCongestion(4);
            same.Restore(read, true, _ => -1);
            Assert.That(Bytes(same), Is.EqualTo(saved));

            // The roads changed: lane keys 103 and 101 are now lanes 0 and 1.
            var keyed = new LaneCongestion(2);
            var laneOf = new Dictionary<long, int> { [103] = 0, [101] = 1 };
            keyed.Restore(read, false, k => laneOf.TryGetValue(k, out int l) ? l : -1);
            Assert.That(keyed.ShareOf(0), Is.EqualTo(c.ShareOf(3)));
            Assert.That(keyed.ShareOf(1), Is.EqualTo(c.ShareOf(1)));
            Assert.That(keyed.MeasuredTick, Is.EqualTo(600ul));

            var none = new LaneCongestion(2);
            none.Restore(default, true, _ => -1);
            Assert.That(none.SlowedLanes, Is.EqualTo(0));
        }
    }
}
