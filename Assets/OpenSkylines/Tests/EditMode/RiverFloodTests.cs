using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>River floods (issue #344, <see cref="RiverFloods"/>) and the flood depth raster (issue #123, <see cref="FloodDepth"/>).</summary>
    public class RiverFloodTests
    {
        const float Side = 2000f;
        const float Cell = 16f;
        const int Samples = (int)(Side / Cell) + 1;

        // A valley along z = 1000 falling gently towards +x, its sides rising 1 m in 100.
        static float Ground(float x, float z) => 0.002f * (Side - x) + 0.01f * Math.Abs(z - 1000f) + 1f;

        static float GroundAt(int i, int j) => Ground(Math.Clamp(i, 0, Samples - 1) * Cell, Math.Clamp(j, 0, Samples - 1) * Cell);

        /// <summary>The valley's ground as the works dig it, with its play-time water.</summary>
        sealed class Grid : IPitGround
        {
            readonly float[] m_Delta = new float[Samples * Samples];

            public Grid() => Water = new PlayWater(Samples, Samples, 0f, 0f, Cell, (i, j) => OriginalY(i, j) + Delta(i, j));

            public int SamplesX => Samples;
            public int SamplesZ => Samples;
            public float MinX => 0f;
            public float MinZ => 0f;
            public float CellSize => Cell;
            public float OriginalY(int i, int j) => GroundAt(i, j);
            public float Delta(int i, int j) => m_Delta[Math.Clamp(j, 0, Samples - 1) * Samples + Math.Clamp(i, 0, Samples - 1)];
            public void SetDelta(int i, int j, float value) => m_Delta[j * Samples + i] = value;
            public void Commit(float minX, float minZ, float maxX, float maxZ) => Water.GroundChanged(minX, minZ, maxX, maxZ);
            public PlayWater Water { get; }
            public float Y(int i, int j) => OriginalY(i, j) + Delta(i, j);
        }

        sealed class Soil : IGroundModel
        {
            public DigClass DigClassAt(float x, float z, float depthBelowSurface) => DigClass.Soil;
            public float WaterTableDepth(float x, float z) => 10f;
        }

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

        /// <summary>One river rising on the map at x = <paramref name="startX"/> (0: coming in across the edge) and leaving it at the far side.</summary>
        static RiverFlow Valley(float startX = 200f, float width = 25f) =>
            new RiverFlow(new List<RiverLine> { Line(width, startX, 1000f, Side, 1000f) }, 0f, 0f, Side, Side, -100f, Ground);

        static RiverWeather Weather(double hours, double mmPerHour, double temperatureC)
        {
            var w = new RiverWeather();
            w.Add(hours, mmPerHour, temperatureC);
            return w;
        }

        /// <summary>Moves the rivers on a moment, then sets every stretch's flow (and inflow) by hand.</summary>
        static void Flows(RiverFlow flow, double m3s)
        {
            flow.Step(Weather(0.001, 0, 10), 1000, null, 2030);
            foreach (RiverReach r in flow.Reaches)
            {
                r.FlowM3s = m3s;
                r.InflowM3s = m3s;
            }
        }

        const long Hour = 3_600_000L;

        static void Look(RiverFloods floods, RiverFlow flow, Grid g, long nowMs, Waterworks works = null) =>
            floods.Step(flow, nowMs, g.Water, null, g.Y, works);

        static int FloodBodies(PlayWater water) => water.Bodies.Count(b => b.Kind == WaterBodyKind.Flood);

        // ------------------------------------------------------------------ the model's numbers

        [Test]
        public void BankfullIsTheTwoYearFloodAndTheRiseGrowsWithTheFlow()
        {
            double small = RiverFloodDesign.BankfullM3s(1, 10e6), large = RiverFloodDesign.BankfullM3s(100, 10_000e6);
            Assert.That(large, Is.GreaterThan(small));
            Assert.That(small, Is.EqualTo(DamFloodDesign.PeakM3s(1, 10e6, 2)).Within(1e-9), "the 2-year flood");
            Assert.That(small / 1.0, Is.GreaterThan(large / 100.0), "a small catchment is flashier");

            float depth = RiverFloodDesign.BankfullDepthM(300);
            Assert.That(depth, Is.InRange(1f, 3f));
            Assert.That(RiverFloodDesign.RiseM(299, 300, depth), Is.EqualTo(0f), "within the banks");
            float twice = RiverFloodDesign.RiseM(600, 300, depth), thrice = RiverFloodDesign.RiseM(900, 300, depth);
            Assert.That(twice, Is.GreaterThan(0f));
            Assert.That(thrice, Is.GreaterThan(twice));
            Assert.That(RiverFloodDesign.RiseM(1e9, 300, depth), Is.EqualTo(RiverFloodDesign.MaxRise(depth)), "capped");
        }

        // ------------------------------------------------------------------ the flood depth raster

        [Test]
        public void TheRasterHoldsEachFloodBodysDepthOverTheGroundButNotTheMapsOwnWater()
        {
            var water = new PlayWater(64, 64, 0f, 0f, 8f, (i, j) => i < 8 ? -2f : 1f);
            var layers = new NumberLayerSet(0f, 0f, 63 * 8f, 63 * 8f, 8f);
            NumberLayer layer = FloodDepth.Layer(layers);
            Assert.That(layer.Name, Is.EqualTo(FloodDepth.LayerName));
            Assert.That(layer.CellSize, Is.EqualTo(8f));
            Assert.That(FloodDepth.FloodKey(water), Is.EqualTo(0UL), "no floods");

            water.Add(WaterBodyKind.Reservoir, 40, 40, 36, 36, 44, 44, 0.5f, 0.5f);   // not a flood: no water above the ground here
            WaterBody flood = water.Add(WaterBodyKind.Flood, 2, 30, 0, 0, 30, 63, 3f, 2.5f);
            ulong key = FloodDepth.FloodKey(water);
            Assert.That(key, Is.Not.EqualTo(0UL));

            // The sea in the first columns is the map's own water: left out.
            int written = FloodDepth.FromWater(layer, water, (i, j) => i < 8 ? -2f : 1f, (i, j) => i < 8 ? 0f : float.NaN);
            Assert.That(written, Is.GreaterThan(0));
            Assert.That(FloodDepth.DepthAt(layer, 20 * 8f, 30 * 8f), Is.EqualTo(1.5f).Within(1e-4f), "the level over the ground");
            Assert.That(FloodDepth.DepthMmAt(layer, 20 * 8f, 30 * 8f), Is.EqualTo(1500));
            Assert.That(FloodDepth.DepthAt(layer, 3 * 8f, 30 * 8f), Is.EqualTo(0f), "the sea itself is not a flood");
            Assert.That(FloodDepth.DepthAt(layer, 50 * 8f, 30 * 8f), Is.EqualTo(0f), "beyond the flood's extent");

            water.SetLevel(flood.Id, 2f);
            Assert.That(FloodDepth.FloodKey(water), Is.Not.EqualTo(key), "a level moved");
        }

        [Test]
        public void RaiseKeepsTheDeepestAndCoversASquareOfGround()
        {
            var layer = new NumberLayer(FloodDepth.LayerName, NumberLayerKind.Derived, 0f, 0f, 400f, 400f, 8f, 0, 0f, 0f, FloodDepth.MaxDepthM);
            FloodDepth.Raise(layer, 100f, 100f, 0.5f);
            FloodDepth.Raise(layer, 100f, 100f, 0.2f);
            Assert.That(FloodDepth.DepthAt(layer, 100f, 100f), Is.EqualTo(0.5f), "the deeper water stays");
            FloodDepth.Raise(layer, 100f, 100f, 0.005f);
            Assert.That(FloodDepth.DepthAt(layer, 100f, 100f), Is.EqualTo(0.5f));

            FloodDepth.Raise(layer, 200f, 200f, 32f, 1f);
            Assert.That(FloodDepth.DepthAt(layer, 188f, 188f), Is.EqualTo(1f), "a terrain cell 32 m wide covers four raster cells a side");
            Assert.That(FloodDepth.DepthAt(layer, 216f, 216f), Is.EqualTo(0f));
            Assert.That(FloodDepth.DepthAt(null, 0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void RemoveManyTakesSeveralBodiesAndLetsTheOthersSpread()
        {
            var water = new PlayWater(64, 64, 0f, 0f, 8f, (i, j) => 1f);
            WaterBody a = water.Add(WaterBodyKind.Flood, 10, 10, 0, 0, 30, 30, 3f, 2f);
            WaterBody b = water.Add(WaterBodyKind.Flood, 40, 40, 20, 20, 63, 63, 3f, 2f);
            WaterBody c = water.Add(WaterBodyKind.Flood, 25, 25, 15, 15, 35, 35, 3f, 2f);
            Assert.That(water.BodyAt(25, 25), Is.EqualTo(a.Id), "the lower id has it");
            Assert.That(water.RemoveMany(new[] { a.Id, b.Id, 999 }), Is.EqualTo(2));
            Assert.That(water.Count, Is.EqualTo(1));
            Assert.That(water.BodyAt(25, 25), Is.EqualTo(c.Id), "the last spreads where the others were");
            Assert.That(water.BodyAt(5, 5), Is.EqualTo(0));
        }

        // ------------------------------------------------------------------ floods

        [Test]
        public void ARiverOverItsBanksFloodsThePlainAndGoesBack()
        {
            var g = new Grid();
            RiverFlow flow = Valley();
            Assert.That(flow.Count, Is.EqualTo(1));
            var floods = new RiverFloods();
            floods.Attach(flow);
            RiverFloodReach s = floods.Of(0);
            double bankfull = s.BankfullM3s;
            Assert.That(bankfull, Is.GreaterThan(s.MeanM3s * 5), "a channel holds many times its mean flow");

            Flows(flow, 0.5 * bankfull);
            Look(floods, flow, g, 0);
            Assert.That(s.Stage, Is.EqualTo(RiverFloodStage.Normal));
            Assert.That(floods.Active, Is.False);

            // Rising past 80 % of bankfull: a warning, with the hours expected.
            Flows(flow, 0.85 * bankfull);
            Look(floods, flow, g, 3 * Hour);
            Assert.That(s.Stage, Is.EqualTo(RiverFloodStage.Warning));
            Assert.That(floods.Active, Is.True);
            RiverFloodEvent warning = floods.TakeEvents().Single(e => e.Kind == RiverFloodEventKind.Warning);
            Assert.That(warning.LeadHours, Is.GreaterThan(0));
            Assert.That(FloodBodies(g.Water), Is.Zero, "nothing floods yet");

            // Over the banks.
            Flows(flow, 4 * bankfull);
            Look(floods, flow, g, 6 * Hour);
            Assert.That(s.Stage, Is.EqualTo(RiverFloodStage.Flooding));
            Assert.That(s.RiseM, Is.GreaterThan(RiverFloodDesign.MinRiseM));
            Assert.That(s.Stations.Count, Is.GreaterThanOrEqualTo(4), "a station every 400 m of the stretch");
            Assert.That(FloodBodies(g.Water), Is.EqualTo(s.Stations.Count));
            Assert.That(floods.TakeEvents().Any(e => e.Kind == RiverFloodEventKind.Flooding), Is.True);
            RiverFloodStation mid = s.Stations[s.Stations.Count / 2];
            Assert.That(g.Water.Get(mid.BodyId).Level, Is.EqualTo(mid.BaseLevel + s.RiseM).Within(1e-4f));

            // The raster has it: on the plain beside the river, not up the valley's side.
            var layers = new NumberLayerSet(0f, 0f, Side, Side, Cell);
            NumberLayer layer = FloodDepth.Layer(layers);
            FloodDepth.FromWater(layer, g.Water, g.Y);
            Assert.That(FloodDepth.DepthAt(layer, mid.X, 1024f), Is.GreaterThan(0f), "the plain beside the river");
            foreach (RiverFloodStation st in s.Stations)
            {
                Assert.That(g.Water.Get(st.BodyId).FullCells, Is.GreaterThan(0), "each station floods its own stretch of the plain");
            }
            Assert.That(FloodDepth.DepthAt(layer, mid.X, 1000f + 600f), Is.EqualTo(0f), "high on the valley's side");

            // Back within its banks: the water goes, the flood is over.
            Flows(flow, 0.3 * bankfull);
            Look(floods, flow, g, 9 * Hour);
            Assert.That(s.Stage, Is.EqualTo(RiverFloodStage.Normal));
            Assert.That(FloodBodies(g.Water), Is.Zero);
            List<RiverFloodEvent> events = floods.TakeEvents();
            Assert.That(events.Any(e => e.Kind == RiverFloodEventKind.Receded), Is.True);
            RiverFloodEvent over = events.Single(e => e.Kind == RiverFloodEventKind.Over);
            Assert.That(over.Count, Is.EqualTo(1));
            Assert.That(over.RiseM, Is.GreaterThan(0f));
            Assert.That(floods.Active, Is.False);
        }

        [Test]
        public void HeavyRainOnTheMapFloodsItsRiverAndADrySpellEndsIt()
        {
            var g = new Grid();
            RiverFlow flow = Valley();
            var floods = new RiverFloods();
            long now = 0;
            int flooded = 0;
            for (int k = 0; k < 4; k++)
            {
                flow.Step(Weather(3, 30, 15), 1000, null, 2030);
                now += 3 * Hour;
                Look(floods, flow, g, now);
                flooded = Math.Max(flooded, floods.Flooding);
            }

            Assert.That(flooded, Is.GreaterThan(0), "a day's storm sends the river over its banks");
            Assert.That(floods.Of(0).PeakRiseM, Is.GreaterThan(0f));

            for (int k = 0; k < 80 && floods.Active; k++)
            {
                flow.Step(Weather(3, 0, 20), 1000, null, 2030);
                now += 3 * Hour;
                Look(floods, flow, g, now);
            }

            Assert.That(floods.Active, Is.False, "it goes down in dry weather");
            Assert.That(FloodBodies(g.Water), Is.Zero);
        }

        [Test]
        public void TheGatesAreClosedOnTheWarningAndOpenedWhenItIsOver()
        {
            var g = new Grid();
            var works = new Waterworks();
            WallPlan plan = Waterworks.PlanWall(g, new Soil(), WallKind.FloodWall, null, new[] { -2 * Cell, Side + 2 * Cell }, new[] { 1300f, 1300f }, 11f);
            Assert.That(plan.Reason, Is.Null);
            WaterWall wall = works.BuildWall(plan, g, 0, false);
            int gate = works.AddGate(wall.Id, 1000f, 1300f, 10f, g.Water);
            Assert.That(gate, Is.GreaterThanOrEqualTo(0));

            RiverFlow flow = Valley();
            var floods = new RiverFloods();
            floods.Attach(flow);
            double bankfull = floods.Of(0).BankfullM3s;
            Flows(flow, 0.5 * bankfull);
            Look(floods, flow, g, 0, works);
            Flows(flow, 0.9 * bankfull);
            Look(floods, flow, g, 3 * Hour, works);
            Assert.That(wall.Gates[gate].Closed, Is.True, "shut on the warning");
            Assert.That(floods.ClosedGates.Count, Is.EqualTo(1));
            Assert.That(floods.TakeEvents().Any(e => e.Kind == RiverFloodEventKind.GatesClosed && e.Count == 1), Is.True);

            Flows(flow, 0.2 * bankfull);
            Look(floods, flow, g, 6 * Hour, works);
            Assert.That(floods.Active, Is.False);
            Assert.That(wall.Gates[gate].Closed, Is.False, "opened again after");
            Assert.That(floods.TakeEvents().Any(e => e.Kind == RiverFloodEventKind.GatesOpened), Is.True);

            // Without the response the gates stay as they are.
            floods.CloseGates = false;
            Flows(flow, 0.9 * bankfull);
            Look(floods, flow, g, 9 * Hour, works);
            Assert.That(floods.Active, Is.True);
            Assert.That(wall.Gates[gate].Closed, Is.False);
        }

        [Test]
        public void AFloodFromUpstreamComesInAtTheEdgeAndFloodsTheRiver()
        {
            var g = new Grid();
            RiverFlow flow = Valley(startX: 0f);
            Assert.That(flow.Reach(0).EdgeMeanM3s, Is.GreaterThan(0), "the river comes in across the map's edge");
            Assert.That(RiverFloods.SurgeReach(flow), Is.EqualTo(0));

            var floods = new RiverFloods();
            RiverFloodSurge surge = floods.Trigger(flow, -1, 100, 24, 0);
            Assert.That(surge, Is.Not.Null);
            Assert.That(surge.Reach, Is.EqualTo(0));
            Assert.That(surge.PeakM3s, Is.GreaterThan(floods.Of(0).BankfullM3s - floods.Of(0).MeanM3s), "the 100-year flood is over the banks");
            Assert.That(floods.TakeEvents().Single().Kind, Is.EqualTo(RiverFloodEventKind.Surge));

            long peak = (long)(surge.RiseS * 1000);
            var exchanges = new List<RiverExchange>();
            floods.AddExchanges(exchanges, peak);
            Assert.That(exchanges.Single().M3PerS, Is.EqualTo(surge.PeakM3s).Within(1e-6));

            flow.Step(Weather(3, 0, 15), 1000, exchanges, 2030);
            Look(floods, flow, g, peak);
            Assert.That(floods.Of(0).Stage, Is.EqualTo(RiverFloodStage.Flooding));

            // Past its end it adds nothing and is dropped.
            exchanges.Clear();
            long after = (long)((surge.RiseS + surge.RecedeS) * 1000) + Hour;
            floods.AddExchanges(exchanges, after);
            Assert.That(exchanges, Is.Empty);
            Look(floods, flow, g, after);
            Assert.That(floods.Surges, Is.Empty);
        }

        [Test]
        public void AFloodIsSavedWithItsStationsAndReadBack()
        {
            var g = new Grid();
            RiverFlow flow = Valley();
            var floods = new RiverFloods();
            floods.Attach(flow);
            double bankfull = floods.Of(0).BankfullM3s;
            Flows(flow, 4 * bankfull);
            Look(floods, flow, g, 0);
            floods.Trigger(flow, 0, 10, 12, 0);
            RiverFloodReach s = floods.Of(0);
            int[] bodies = s.Stations.Select(st => st.BodyId).ToArray();

            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms)) floods.Write(w);
                bytes = ms.ToArray();
            }

            var loaded = new RiverFloods();
            using (var r = new BinaryReader(new MemoryStream(bytes))) loaded.Read(r);
            Assert.That(loaded.Active, Is.True);
            Assert.That(loaded.Surges.Count, Is.EqualTo(1));
            loaded.Attach(flow);
            RiverFloodReach t = loaded.Of(0);
            Assert.That(t.Stage, Is.EqualTo(RiverFloodStage.Flooding));
            Assert.That(t.MeanM3s, Is.EqualTo(s.MeanM3s));
            Assert.That(t.Stations.Select(st => st.BodyId), Is.EqualTo(bodies));
            Assert.That(t.BankfullM3s, Is.EqualTo(s.BankfullM3s).Within(1e-9));

            // Read for other rivers (the map's lines changed): its water goes at the next step.
            var other = new RiverFloods();
            using (var r = new BinaryReader(new MemoryStream(bytes))) other.Read(r);
            RiverFlow elsewhere = new RiverFlow(new List<RiverLine> { Line(10f, 1000f, 200f, 1000f, Side) }, 0f, 0f, Side, Side, -100f, Ground);
            other.Step(elsewhere, Hour, g.Water, null, g.Y);
            Assert.That(FloodBodies(g.Water), Is.Zero, "the old flood's bodies are taken away");
            Assert.That(other.Of(0).Stage, Is.Not.EqualTo(RiverFloodStage.Flooding));
        }

        [Test]
        public void ClearEndsTheFloodAtOnce()
        {
            var g = new Grid();
            RiverFlow flow = Valley();
            var floods = new RiverFloods();
            floods.Attach(flow);
            Flows(flow, 4 * floods.Of(0).BankfullM3s);
            Look(floods, flow, g, 0);
            Assert.That(FloodBodies(g.Water), Is.GreaterThan(0));
            floods.Clear(g.Water);
            Assert.That(FloodBodies(g.Water), Is.Zero);
            Assert.That(floods.Active, Is.False);
            Assert.That(floods.Of(0).Stage, Is.EqualTo(RiverFloodStage.Normal));
        }
    }
}
