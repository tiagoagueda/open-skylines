using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Tests
{
    /// <summary>The river flow map mode, rivers through reservoirs and real mean flows (issue #581).</summary>
    public class RiverMapTests
    {
        const float Side = 4000f;

        static float Ground(float x, float z) => 0.01f * (Side - x) + 0.02f * Math.Abs(z - 2000f) + 1f;

        static RiverLine Line(float width, float x0, float z0, float x1, float z1)
        {
            float length = (float)Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
            int points = Math.Max(2, (int)(length / 100f) + 1);
            var xs = new float[points];
            var zs = new float[points];
            for (int p = 0; p < points; p++)
            {
                float t = p / (float)(points - 1);
                xs[p] = x0 + (x1 - x0) * t;
                zs[p] = z0 + (z1 - z0) * t;
            }

            return new RiverLine(width, xs, zs);
        }

        // A main river along z = 2000 (from the map's west edge when mainStartX is 0), and a stream rising on the map.
        static RiverFlow Valley(float mainStartX, IReadOnlyList<RiverMeanFlow> means = null) => new RiverFlow(
            new List<RiverLine> { Line(25f, mainStartX, 2000f, Side, 2000f), Line(3f, 2000f, 3800f, 2000f, 2000f) },
            0f, 0f, Side, Side, -100f, Ground, means);

        static void Run(RiverFlow flow, int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                var w = new RiverWeather();
                w.Add(3d, 0.5d, 12d);
                flow.Step(w, 1000, null, 2030);
            }
        }

        [Test]
        public void TheBandComesFromTheFlowAgainstItsMean()
        {
            Assert.That(RiverMap.Band(1d, 10d), Is.EqualTo(RiverFlowBand.VeryLow));
            Assert.That(RiverMap.Band(4d, 10d), Is.EqualTo(RiverFlowBand.Low));
            Assert.That(RiverMap.Band(10d, 10d), Is.EqualTo(RiverFlowBand.Normal));
            Assert.That(RiverMap.Band(30d, 10d), Is.EqualTo(RiverFlowBand.High));
            Assert.That(RiverMap.Band(50d, 10d), Is.EqualTo(RiverFlowBand.Flood));
            Assert.That(RiverMap.Band(5d, 0d), Is.EqualTo(RiverFlowBand.Normal), "no mean yet");
        }

        [Test]
        public void TheDrawnWidthGrowsWithTheFlowWithinItsLimits()
        {
            Assert.That(RiverMap.HalfWidthM(0d), Is.EqualTo(RiverMap.MinHalfWidthM));
            Assert.That(RiverMap.HalfWidthM(10d), Is.GreaterThan(RiverMap.HalfWidthM(1d)));
            Assert.That(RiverMap.HalfWidthM(1000d), Is.GreaterThan(RiverMap.HalfWidthM(10d)));
            Assert.That(RiverMap.HalfWidthM(1e9), Is.EqualTo(RiverMap.MaxHalfWidthM));
        }

        // A lake (body 7, level 105) over x from 300 to 600.
        static (int, float) Lake(float x, float z) => x >= 300f && x <= 600f ? (7, 105f) : (0, float.NaN);

        [Test]
        public void AReservoirDrownsThePointsUnderItAndTheLineCarriesOnPastIt()
        {
            float[] xs = { 0f, 100f, 200f, 300f, 400f, 500f, 600f, 700f, 800f };
            var zs = new float[xs.Length];
            int[] drowned = RiverMap.Drowned(xs, zs, Lake);
            Assert.That(drowned, Is.EqualTo(new[] { 0, 0, 0, 7, 7, 7, 7, 0, 0 }));
            Assert.That(RiverMap.DryRuns(drowned), Is.EqualTo(new List<(int, int)> { (0, 2), (7, 8) }));
            Assert.That(RiverMap.BodiesCrossed(drowned), Is.EqualTo(new[] { 7 }));
        }

        [Test]
        public void WaterBarelyOverTheRiversOwnDoesNotDrownIt()
        {
            float[] xs = { 300f, 400f, 500f };
            float[] zs = { 0f, 0f, 0f };
            Assert.That(RiverMap.Drowned(xs, zs, Lake, new[] { 104.9f, 100f, 90f }), Is.EqualTo(new[] { 0, 7, 7 }));
        }

        [Test]
        public void ADryRunNeedsTwoPoints()
        {
            Assert.That(RiverMap.DryRuns(new[] { 0, 7, 0, 7 }), Is.Empty);
            Assert.That(RiverMap.DryRuns(new int[0]), Is.Empty);
        }

        [Test]
        public void TaggedMeanFlowsRead()
        {
            Assert.That(RiverMap.MeanFromTags(new Dictionary<string, string> { ["discharge"] = "450" }), Is.EqualTo(450d));
            Assert.That(RiverMap.MeanFromTags(new Dictionary<string, string> { ["discharge"] = "12,5 m³/s" }), Is.EqualTo(12.5d));
            Assert.That(RiverMap.MeanFromTags(new Dictionary<string, string> { ["flow_rate"] = "800 l/s" }), Is.EqualTo(0.8d).Within(1e-9));
            Assert.That(double.IsNaN(RiverMap.MeanFromTags(new Dictionary<string, string> { ["discharge"] = "big" })), Is.True);
            Assert.That(double.IsNaN(RiverMap.MeanFromTags(new Dictionary<string, string> { ["name"] = "Tejo" })), Is.True);
            Assert.That(double.IsNaN(RiverMap.MeanFromTags(null)), Is.True);
        }

        [Test]
        public void ARiverFromBeyondTheMapTakesItsRealMeanAsItsInflow()
        {
            RiverFlow estimated = Valley(0f);
            Assert.That(estimated.Reach(0).MeanSource, Is.EqualTo(RiverMeanSource.Width));
            Assert.That(estimated.Reach(0).EdgeMeanM3s, Is.EqualTo(RiverFlow.EdgeMeanFromWidth(25f)).Within(1e-9));

            RiverFlow real = Valley(0f, new[] { new RiverMeanFlow(3000f, 2010f, 300d, "Tejo") });
            RiverReach top = real.Reach(0);
            Assert.That(top.MeanSource, Is.EqualTo(RiverMeanSource.MapData));
            Assert.That(top.EdgeMeanM3s, Is.EqualTo(300d));
            Assert.That(real.Reach(1).KnownMeanM3s, Is.EqualTo(300d), "every stretch of the line knows it");
            Assert.That(real.Reach(1).KnownName, Is.EqualTo("Tejo"));
            Assert.That(real.LineSource(1), Is.EqualTo(RiverMeanSource.MapData));
            Assert.That(real.LineSource(2), Is.EqualTo(RiverMeanSource.Catchment), "the stream rises on the map");
            Assert.That(double.IsNaN(real.Reach(2).KnownMeanM3s), Is.True);

            Run(estimated, 40);
            Run(real, 40);
            Assert.That(real.Reach(1).FlowM3s, Is.GreaterThan(estimated.Reach(1).FlowM3s * 2d), "300 m³/s comes in rather than about 31");
        }

        [Test]
        public void ARiverRisingOnTheMapKeepsTheModelsFlowAndShowsTheRealMean()
        {
            RiverFlow model = Valley(400f);
            RiverFlow known = Valley(400f, new[] { new RiverMeanFlow(2000f, 3000f, 0.4d) });
            Assert.That(known.Reach(2).KnownMeanM3s, Is.EqualTo(0.4d));
            Assert.That(known.LineSource(2), Is.EqualTo(RiverMeanSource.Catchment));
            Run(model, 20);
            Run(known, 20);
            Assert.That(known.Reach(2).FlowM3s, Is.EqualTo(model.Reach(2).FlowM3s), "the model's flow is unchanged");
        }

        [Test]
        public void AMeanFarFromAnyRiverIsLeftOutAndBadOnesAreSkipped()
        {
            RiverFlow flow = Valley(0f, new[]
            {
                new RiverMeanFlow(3000f, 500f, 100d), new RiverMeanFlow(3000f, 2000f, double.NaN), new RiverMeanFlow(3000f, 2000f, -5d),
            });
            Assert.That(flow.Reach(0).MeanSource, Is.EqualTo(RiverMeanSource.Width));
            Assert.That(double.IsNaN(flow.Reach(0).KnownMeanM3s), Is.True);
        }

        [Test]
        public void TheSameMapAndMeansGiveTheSameFlows()
        {
            var means = new[] { new RiverMeanFlow(3000f, 2000f, 120d, "A"), new RiverMeanFlow(1000f, 2000f, 150d, "B") };
            RiverFlow a = Valley(0f, means), b = Valley(0f, means);
            Run(a, 30);
            Run(b, 30);
            for (int r = 0; r < a.Count; r++) Assert.That(a.Reach(r).FlowM3s, Is.EqualTo(b.Reach(r).FlowM3s));
            Assert.That(a.Reach(0).EdgeMeanM3s, Is.EqualTo(150d), "a later entry for the same river wins");
            Assert.That(a.Reach(0).KnownName, Is.EqualTo("B"));
        }
    }
}
