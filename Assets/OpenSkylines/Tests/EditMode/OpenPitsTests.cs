using System;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Open pits lower the ground as they dig and can be restored (issue #135, <see cref="OpenPits"/>).</summary>
    public class OpenPitsTests
    {
        const float Ground = 120f;

        /// <summary>A flat map's layer 1 on a plain grid, like the terrain's.</summary>
        sealed class Grid : IPitGround
        {
            readonly float[] m_Delta;
            public int Commits;

            public Grid(int samples, float cell, float minX = 0f, float minZ = 0f)
            {
                SamplesX = SamplesZ = samples;
                CellSize = cell;
                MinX = minX;
                MinZ = minZ;
                m_Delta = new float[samples * samples];
                Water = new PlayWater(samples, samples, minX, minZ, cell, (i, j) => OriginalY(i, j) + Delta(i, j));
            }

            public int SamplesX { get; }
            public int SamplesZ { get; }
            public float MinX { get; }
            public float MinZ { get; }
            public float CellSize { get; }
            public float OriginalY(int i, int j) => Ground;
            public float Delta(int i, int j) => m_Delta[Math.Clamp(j, 0, SamplesZ - 1) * SamplesX + Math.Clamp(i, 0, SamplesX - 1)];
            public void SetDelta(int i, int j, float value) => m_Delta[j * SamplesX + i] = value;

            public void Commit(float minX, float minZ, float maxX, float maxZ)
            {
                Commits++;
                Water.GroundChanged(minX, minZ, maxX, maxZ);
            }

            public PlayWater Water { get; }

            /// <summary>Earth taken out below the original ground, cubic metres.</summary>
            public double Dug()
            {
                double v = 0;
                foreach (float d in m_Delta) v += Math.Max(0f, -d);
                return v * CellSize * CellSize;
            }

            public float Lowest()
            {
                float low = 0f;
                foreach (float d in m_Delta) low = Math.Min(low, d);
                return low;
            }
        }

        [Test]
        public void TheWallsStepDownInBenches()
        {
            Assert.That(OpenPits.WallDepth("aggregates", 0f), Is.EqualTo(0f), "nothing at the rim");
            Assert.That(OpenPits.WallDepth("aggregates", 5f), Is.EqualTo(10f).Within(1e-4f), "a face rises over half the bench");
            Assert.That(OpenPits.WallDepth("aggregates", 8f), Is.EqualTo(10f).Within(1e-4f), "then the bench is flat");
            Assert.That(OpenPits.WallDepth("aggregates", 40f), Is.EqualTo(40f).Within(1e-3f), "1:1 overall");
            Assert.That(OpenPits.WallDepth("clay", 40f), Is.EqualTo(20f).Within(1e-3f), "clay stands at 2:1");
            float last = 0f;
            for (float inset = 0f; inset < 100f; inset += 0.7f)
            {
                float d = OpenPits.WallDepth("aggregates", inset);
                Assert.That(d, Is.GreaterThanOrEqualTo(last));
                last = d;
            }

            Assert.That(OpenPits.IsOpenPit("aggregates") && OpenPits.IsOpenPit("clay"));
            Assert.That(OpenPits.IsOpenPit("metal_ore") || OpenPits.IsOpenPit("oil_gas"), Is.False, "mines and wells leave the ground alone");
        }

        [Test]
        public void APitDeepensByTheVolumeDugAndNoFurtherThanItsFloor()
        {
            var g = new Grid(101, 8f);
            const float cx = 400f, cz = 400f, radius = 100f;
            double before = 0;
            float lastDepth = 0f;
            foreach (double volume in new[] { 20_000.0, 80_000.0, 300_000.0, 900_000.0 })
            {
                float depth = OpenPits.Dig(g, "aggregates", cx, cz, radius, volume);
                Assert.That(depth, Is.GreaterThan(lastDepth), "deeper as more is taken");
                double dug = g.Dug();
                Assert.That(dug, Is.GreaterThan(before));
                Assert.That(dug, Is.LessThanOrEqualTo(volume + 1.0), "never more than was taken");
                Assert.That(dug, Is.GreaterThan(volume - Math.PI * radius * radius * OpenPits.DepthStep - 1.0), "within a step of it");
                Assert.That(g.Lowest(), Is.EqualTo(-depth).Within(1e-4f), "the floor is at the pit's depth");
                before = dug;
                lastDepth = depth;
            }

            Assert.That(g.Delta(0, 0), Is.EqualTo(0f), "outside the premises the ground is untouched");
            float full = OpenPits.Dig(g, "aggregates", cx, cz, radius, 1e12);
            Assert.That(full, Is.EqualTo(ExtractionReach.Depth("aggregates")), "the quarry's floor is 80 m down");
            Assert.That(-g.Lowest(), Is.LessThanOrEqualTo(ExtractionReach.Depth("aggregates") + 1e-3f));

            int commits = g.Commits;
            OpenPits.Dig(g, "aggregates", cx, cz, radius, 1e12);
            Assert.That(g.Commits, Is.EqualTo(commits), "digging what is already dug changes nothing");
            OpenPits.Dig(g, "aggregates", cx, cz, radius, 10.0);
            Assert.That(-g.Lowest(), Is.EqualTo(ExtractionReach.Depth("aggregates")).Within(1e-3f), "the ground never comes back up by itself");
        }

        [Test]
        public void ExtractingFromAQuarryLowersTheGround()
        {
            const float size = 8_000f;
            var deposits = new ResourceDeposits(new GeologyModel(3, 0f, (x, z) => GeologyUnit.Alluvium, (x, z) => Ground), new NumberLayerSet(0f, 0f, size, size, 8f));
            var g = new Grid(1001, 8f);
            var sites = new ExtractionSites(deposits, g);
            // The quarry goes on the richest gravel (a cell scanned every fifth cell).
            MapPoint at = default;
            float richest = 0f;
            NumberLayer grid = deposits.Grid;
            for (int j = 8; j < grid.CellsZ - 8; j += 5)
            {
                for (int i = 8; i < grid.CellsX - 8; i += 5)
                {
                    float tonnes = deposits.Original(ResourceKind.SandGravel, i, j);
                    if (tonnes > richest)
                    {
                        richest = tonnes;
                        at = new MapPoint((int)grid.CellX(i), (int)grid.CellZ(j));
                    }
                }
            }

            Assert.That(richest, Is.GreaterThan(10_000f), $"rich gravel in the test geology (richest cell {richest:0} t)");
            const int area = 20_000;
            for (int day = 0; day < 30; day++)
            {
                sites.RemainingTonnes("aggregates", "aggregates", at, area);
                sites.Extract("aggregates", "aggregates", at, area, 5_000.0);
            }

            double excavated = OpenPits.ExcavatedCubicMetres(deposits, "aggregates", at, area);
            Assert.That(excavated, Is.GreaterThan(150_000.0 / 1.9 - 1.0), "at least the material itself");
            Assert.That(g.Dug(), Is.GreaterThan(0.0), "the pit is dug");
            Assert.That(g.Dug(), Is.LessThanOrEqualTo(excavated + 1.0));
            Assert.That(g.Delta((int)(at.X / 8f), (int)(at.Z / 8f)), Is.LessThan(0f), "the ground under the premises went down");

            // Mines leave the ground alone.
            var untouched = new Grid(1001, 8f);
            var mines = new ExtractionSites(deposits, untouched);
            mines.Extract("metal_ore", "metal_ore", at, area, 1_000.0);
            Assert.That(untouched.Commits, Is.EqualTo(0));
        }

        [Test]
        public void AWorkedOutPitIsFilledLandscapedOrFlooded()
        {
            const float cx = 400f, cz = 400f, radius = 100f;

            var nothing = new Grid(101, 8f);
            Assert.That(OpenPits.PlanRestoration(nothing, cx, cz, radius, PitRestoration.Fill, float.NaN).Refusal, Is.Not.Null, "nothing was dug");

            var fill = new Grid(101, 8f);
            OpenPits.Dig(fill, "aggregates", cx, cz, radius, 600_000.0);
            double dug = fill.Dug();
            PitRestorationPlan plan = OpenPits.PlanRestoration(fill, cx, cz, radius, PitRestoration.Fill, float.NaN);
            Assert.That(plan.Refusal, Is.Null);
            Assert.That(plan.FillCubicMetres, Is.EqualTo(dug).Within(1.0));
            Assert.That(plan.CostCents, Is.GreaterThan(OpenPits.RestorationSetUpCents + (long)(dug * OpenPits.FillCentsPerCubicMetre) - 100));
            Assert.That(OpenPits.PlanRestoration(fill, cx, cz, radius, PitRestoration.Fill, float.NaN, free: true).CostCents, Is.EqualTo(0L));
            OpenPits.ApplyRestoration(fill, plan);
            Assert.That(fill.Dug(), Is.EqualTo(0.0), "back to the original ground");

            var landscape = new Grid(101, 8f);
            OpenPits.Dig(landscape, "aggregates", cx, cz, radius, 600_000.0);
            PitRestorationPlan soft = OpenPits.PlanRestoration(landscape, cx, cz, radius, PitRestoration.Landscape, float.NaN);
            Assert.That(soft.FillCubicMetres, Is.GreaterThan(0.0).And.LessThan(dug));
            Assert.That(soft.CostCents, Is.LessThan(plan.CostCents), "cheaper than backfilling");
            OpenPits.ApplyRestoration(landscape, soft);
            Assert.That(landscape.Dug(), Is.GreaterThan(0.0), "a hollow is left");
            Assert.That(-landscape.Lowest(), Is.LessThanOrEqualTo(radius / OpenPits.RestoredBatter + 1e-3f), "walls at 1:3");

            var lake = new Grid(101, 8f);
            float depth = OpenPits.Dig(lake, "aggregates", cx, cz, radius, 600_000.0);
            float floor = Ground - depth;
            Assert.That(OpenPits.PlanRestoration(lake, cx, cz, radius, PitRestoration.Lake, floor - 5f).Refusal, Is.Not.Null, "a pit above the water table stays dry");
            PitRestorationPlan wet = OpenPits.PlanRestoration(lake, cx, cz, radius, PitRestoration.Lake, floor + 10f);
            Assert.That(wet.Refusal, Is.Null);
            Assert.That(wet.LakeLevel, Is.EqualTo(floor + 10f));
            Assert.That(OpenPits.PlanRestoration(lake, cx, cz, radius, PitRestoration.Lake, Ground + 50f).LakeLevel,
                Is.EqualTo(Ground - OpenPits.LakeFreeboard), "it never overtops the rim");
            int id = OpenPits.ApplyRestoration(lake, wet);
            Assert.That(id, Is.GreaterThan(0));
            WaterBody body = lake.Water.Get(id);
            Assert.That(body.Kind, Is.EqualTo(WaterBodyKind.Basin));
            int ci = (int)(cx / 8f), cj = (int)(cz / 8f);
            Assert.That(lake.Water.SurfaceAt(ci, cj), Is.EqualTo(floor + 10f).Within(1e-3f), "the pit floods to the table");
        }

        [Test]
        public void TheSamePitIsDugOnEveryRun()
        {
            float[] Run()
            {
                var g = new Grid(61, 8f);
                for (int day = 1; day <= 40; day++) OpenPits.Dig(g, "clay", 240f, 240f, 90f, day * 3_000.0);
                var heights = new float[61 * 61];
                for (int j = 0; j < 61; j++)
                for (int i = 0; i < 61; i++)
                    heights[j * 61 + i] = g.Delta(i, j);
                return heights;
            }

            Assert.That(Run(), Is.EqualTo(Run()));
        }
    }
}
