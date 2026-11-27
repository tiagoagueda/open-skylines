using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Traffic beyond the governed municipality as summed flows (issue #158): territory, counts, BPR slowdown, hand-back step, saving.</summary>
    public class OutsideFlowsTests
    {
        // Lanes 0 and 1 governed, 2 and 3 a neighbour (2), 4 past every boundary (0).
        static OutsideFlows Flows()
        {
            var flows = new OutsideFlows();
            flows.SetLanes(new byte[] { 1, 1, 2, 2, 0 }, new[] { 1200, 1200, 600, 0, 1900 });
            return flows;
        }

        static ulong Ticks(int seconds) => (ulong)seconds * (ulong)SimConstants.TicksPerSecond;

        [Test]
        public void OnlyLanesOutsideTheGovernedMunicipalityAreOutside()
        {
            OutsideFlows flows = Flows();
            Assert.That(flows.OutsideLanes, Is.EqualTo(3));
            Assert.That(flows.AnyOutside, Is.True);
            Assert.That(flows.IsOutside(0), Is.False);
            Assert.That(flows.IsOutside(2), Is.True);
            Assert.That(flows.IsOutside(4), Is.True, "past every boundary is outside too");
            Assert.That(flows.IsOutside(99), Is.False, "an unknown lane counts as governed");
            Assert.That(new OutsideFlows().AnyOutside, Is.False, "no territory: everything is governed");
        }

        [Test]
        public void CapacityFollowsTheSpeedLimit()
        {
            Assert.That(OutsideFlows.CapacityVph(33f), Is.EqualTo(1900));
            Assert.That(OutsideFlows.CapacityVph(22.2f), Is.EqualTo(1500));
            Assert.That(OutsideFlows.CapacityVph(13.9f), Is.EqualTo(1200));
            Assert.That(OutsideFlows.CapacityVph(8.4f), Is.EqualTo(900));
            Assert.That(OutsideFlows.CapacityVph(5f), Is.EqualTo(600));
        }

        [Test]
        public void SlowdownFollowsTheBprCurve()
        {
            Assert.That(OutsideFlows.Slowdown(0, 1000), Is.EqualTo(1f));
            Assert.That(OutsideFlows.Slowdown(500, 0), Is.EqualTo(1f), "no capacity: never slows");
            Assert.That(OutsideFlows.Slowdown(1000, 1000), Is.EqualTo(1.15f).Within(1e-5f), "at capacity: 15 % slower");
            Assert.That(OutsideFlows.Slowdown(2000, 1000), Is.EqualTo(1f + 0.15f * 16f).Within(1e-4f));
            Assert.That(OutsideFlows.Slowdown(100000, 1000), Is.EqualTo(OutsideFlows.MaxSlowdown), "capped");
        }

        [Test]
        public void CountsAddUpOverTheLastHourAndThenFade()
        {
            OutsideFlows flows = Flows();
            for (int i = 0; i < 600; i++)
            {
                flows.Count(2, Ticks(i));
            }

            Assert.That(flows.FlowVph(2), Is.EqualTo(600));
            Assert.That(flows.SlowdownOf(2), Is.EqualTo(1.15f).Within(1e-5f), "600 an hour on a lane that takes 600");
            Assert.That(flows.ShareOf(2), Is.EqualTo(1f / 1.15f).Within(1e-5f));

            // An hour and five minutes on, the first ten minutes' counts (two buckets) are over an hour old and go.
            flows.Advance(Ticks(3600 + 300));
            Assert.That(flows.FlowVph(2), Is.EqualTo(0), "all were counted in the first ten minutes");

            flows.Count(2, Ticks(3600 + 400));
            Assert.That(flows.FlowVph(2), Is.EqualTo(1));
            flows.Advance(Ticks(3 * 3600));
            Assert.That(flows.FlowVph(2), Is.EqualTo(0));
            Assert.That(new List<int>(flows.CountedLanes), Is.Empty, "empty lanes are forgotten");
        }

        [Test]
        public void BackgroundAddsToTheFlowAndToItsTerritory()
        {
            OutsideFlows flows = Flows();
            flows.SetBackground(2, 300);
            flows.SetBackground(4, 1000);
            flows.Count(3, 0);
            flows.Count(2, 0);
            Assert.That(flows.FlowVph(2), Is.EqualTo(301));
            Assert.That(flows.FlowIn(2), Is.EqualTo(302), "both lanes of neighbour 2");
            Assert.That(flows.FlowIn(0), Is.EqualTo(1000));
            flows.SetBackground(2, 0);
            Assert.That(flows.FlowVph(2), Is.EqualTo(1));
            flows.ClearBackground();
            Assert.That(flows.FlowIn(0), Is.EqualTo(0));
        }

        [Test]
        public void ANeighboursOwnTrafficLoadsItsLanes()
        {
            OutsideFlows flows = Flows();
            // 3 000 people and jobs: 300 an hour, on lane 2 only (lane 3 has no capacity, a footway).
            Assert.That(flows.SetNeighbourBackground(2, 2000, 1000), Is.EqualTo(300));
            Assert.That(flows.BackgroundOn(2), Is.EqualTo(300));
            Assert.That(flows.BackgroundOn(3), Is.EqualTo(0));

            // A large neighbour fills the lane to four fifths of its capacity, no more.
            flows.SetNeighbourBackground(2, 100000, 50000);
            Assert.That(flows.BackgroundOn(2), Is.EqualTo(480));
            Assert.That(flows.SlowdownOf(2), Is.LessThan(1.1f));

            Assert.That(flows.SetNeighbourBackground(2, 0, 0), Is.EqualTo(0));
            Assert.That(flows.BackgroundOn(2), Is.EqualTo(0), "replaced");
            Assert.That(flows.SetNeighbourBackground(1, 5000, 0), Is.EqualTo(0), "the governed municipality is never background");
            Assert.That(flows.SetNeighbourBackground(9, 5000, 0), Is.EqualTo(0), "no lanes on the map");
        }

        [Test]
        public void ComesBackAtTheFirstGovernedLaneAfterTheStretch()
        {
            OutsideFlows flows = Flows();
            // Steps: lane 0, turn, lane 2, turn, lane 3, turn, lane 1, turn, lane 4.
            int[] steps = { 0, -1, 2, -1, 3, -1, 1, -1, 4 };
            Assert.That(flows.ResumeStep(steps.Length, 2, s => steps[s]), Is.EqualTo(6), "back on lane 1");
            Assert.That(flows.ResumeStep(steps.Length, 8, s => steps[s]), Is.EqualTo(-1), "ends outside");
            int[] endsOutside = { 2, -1, 3, -1, 4 };
            Assert.That(flows.ResumeStep(endsOutside.Length, 0, s => endsOutside[s]), Is.EqualTo(-1));
        }

        [Test]
        public void SavedCountsComeBackByLaneOrByKey()
        {
            OutsideFlows flows = Flows();
            flows.Count(2, Ticks(10));
            flows.Count(2, Ticks(400));
            flows.Count(4, Ticks(400));

            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream))
                {
                    flows.Write(w, lane => 1000 + lane);
                }

                bytes = stream.ToArray();
            }

            OutsideFlows.Saved saved;
            using (var r = new BinaryReader(new MemoryStream(bytes)))
            {
                saved = OutsideFlows.Read(r);
            }

            OutsideFlows same = Flows();
            same.Restore(saved, true, key => -1);
            Assert.That(same.FlowVph(2), Is.EqualTo(2));
            Assert.That(same.FlowVph(4), Is.EqualTo(1));
            Assert.That(same.Serial, Is.EqualTo(flows.Serial));

            // Different roads: lane 2 (key 1002) is now lane 3, lane 4 (key 1004) has gone.
            OutsideFlows moved = Flows();
            moved.Restore(saved, false, key => key == 1002 ? 3 : -1);
            Assert.That(moved.FlowVph(3), Is.EqualTo(2));
            Assert.That(moved.FlowVph(2), Is.EqualTo(0));
            Assert.That(moved.FlowVph(4), Is.EqualTo(0));

            // Same bytes from the same state.
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream))
                {
                    same.Write(w, lane => 1000 + lane);
                }

                Assert.That(stream.ToArray(), Is.EqualTo(bytes));
            }
        }

        [Test]
        public void CountsFollowTheirLanesAcrossARoadEdit()
        {
            OutsideFlows old = Flows();
            old.Count(2, 0);
            old.Count(3, 0);
            OutsideFlows rebuilt = Flows();
            rebuilt.CarryFrom(old, lane => lane == 2 ? 4 : -1);
            Assert.That(rebuilt.FlowVph(4), Is.EqualTo(1));
            Assert.That(rebuilt.FlowVph(3), Is.EqualTo(0));
            Assert.That(rebuilt.Serial, Is.EqualTo(old.Serial));
        }
    }
}
