using NUnit.Framework;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>The traffic map mode's reading of the lanes: speed against free speed, levels, blending between looks.</summary>
    public class TrafficFlowMapTests
    {
        static TrafficFlowMap Map(int lanes)
        {
            var map = new TrafficFlowMap();
            map.Reset(lanes);
            return map;
        }

        [Test]
        public void LanesStartEmpty()
        {
            TrafficFlowMap map = Map(3);
            Assert.That(map.Lanes, Is.EqualTo(3));
            Assert.That(map.LevelOf(1), Is.EqualTo(TrafficFlowLevel.Empty));
            Assert.That(map.RatioOf(1), Is.EqualTo(1f));
            Assert.That(map.LanesAt(TrafficFlowLevel.Empty), Is.EqualTo(3));
            Assert.That(map.MeanRatio, Is.EqualTo(1f), "no vehicles: nothing is slow");
        }

        [Test]
        public void ClassifiesByShareOfFreeSpeed()
        {
            Assert.That(TrafficFlowMap.Classify(1f), Is.EqualTo(TrafficFlowLevel.Free));
            Assert.That(TrafficFlowMap.Classify(TrafficFlowMap.FreeFrom), Is.EqualTo(TrafficFlowLevel.Free));
            Assert.That(TrafficFlowMap.Classify(0.6f), Is.EqualTo(TrafficFlowLevel.Busy));
            Assert.That(TrafficFlowMap.Classify(0.3f), Is.EqualTo(TrafficFlowLevel.Slow));
            Assert.That(TrafficFlowMap.Classify(0.1f), Is.EqualTo(TrafficFlowLevel.Jammed));
            Assert.That(TrafficFlowMap.Classify(0f), Is.EqualTo(TrafficFlowLevel.Jammed));
        }

        [Test]
        public void ALaneShowsTheAverageOfItsVehicles()
        {
            TrafficFlowMap map = Map(2);
            map.Begin();
            map.Add(0, 14f, 14f);   // at the limit
            map.Add(0, 0f, 14f);    // standing
            map.Add(1, 20f, 14f);   // over the limit counts as free, no more
            Assert.That(map.End(), Is.EqualTo(2), "both lanes left Empty");
            Assert.That(map.RatioOf(0), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(map.LevelOf(0), Is.EqualTo(TrafficFlowLevel.Busy));
            Assert.That(map.VehiclesOn(0), Is.EqualTo(2));
            Assert.That(map.RatioOf(1), Is.EqualTo(1f));
            Assert.That(map.LevelOf(1), Is.EqualTo(TrafficFlowLevel.Free));
            Assert.That(map.Vehicles, Is.EqualTo(3));
            Assert.That(map.MeanRatio, Is.EqualTo(2f / 3f).Within(1e-5f), "per vehicle: 1, 0 and 1 (capped)");
        }

        [Test]
        public void ALookIsBlendedWithTheOneBefore()
        {
            TrafficFlowMap map = Map(1);
            map.Begin();
            map.Add(0, 10f, 10f);
            map.End();
            Assert.That(map.LevelOf(0), Is.EqualTo(TrafficFlowLevel.Free));

            // Stopped at a red light: one look only halves the share, the lane is not jammed at once.
            map.Begin();
            map.Add(0, 0f, 10f);
            Assert.That(map.End(), Is.EqualTo(1));
            Assert.That(map.RatioOf(0), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(map.LevelOf(0), Is.EqualTo(TrafficFlowLevel.Busy));

            map.Begin();
            map.Add(0, 0f, 10f);
            map.End();
            Assert.That(map.LevelOf(0), Is.EqualTo(TrafficFlowLevel.Slow), "a quarter");

            map.Begin();
            map.Add(0, 0f, 10f);
            map.End();
            Assert.That(map.LevelOf(0), Is.EqualTo(TrafficFlowLevel.Jammed), "still standing: an eighth");
        }

        [Test]
        public void ALaneItsVehiclesLeftIsEmptyAgain()
        {
            TrafficFlowMap map = Map(1);
            map.Begin();
            map.Add(0, 0f, 10f);
            map.End();
            Assert.That(map.LevelOf(0), Is.EqualTo(TrafficFlowLevel.Jammed));

            map.Begin();
            Assert.That(map.End(), Is.EqualTo(1));
            Assert.That(map.LevelOf(0), Is.EqualTo(TrafficFlowLevel.Empty));
            Assert.That(map.RatioOf(0), Is.EqualTo(1f));
            Assert.That(map.Vehicles, Is.Zero);
        }

        [Test]
        public void UnknownLanesAndNoFreeSpeedAreIgnored()
        {
            TrafficFlowMap map = Map(1);
            map.Begin();
            map.Add(-1, 5f, 10f);
            map.Add(1, 5f, 10f);
            map.Add(0, 5f, 0f);
            Assert.That(map.End(), Is.Zero);
            Assert.That(map.Vehicles, Is.Zero);
        }

        [Test]
        public void NothingChangesWhenTheLevelsHold()
        {
            TrafficFlowMap map = Map(2);
            for (int look = 0; look < 3; look++)
            {
                map.Begin();
                map.Add(0, 9f, 10f);
                int changed = map.End();
                Assert.That(changed, Is.EqualTo(look == 0 ? 1 : 0), "the view re-sorts its ribbons only when a level changes");
            }

            Assert.That(map.LanesAt(TrafficFlowLevel.Free), Is.EqualTo(1));
            Assert.That(map.LanesAt(TrafficFlowLevel.Empty), Is.EqualTo(1));
        }
    }
}
