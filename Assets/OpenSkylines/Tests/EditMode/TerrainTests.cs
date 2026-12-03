using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class TerrainTests
    {
        [Test]
        public void PlayWaterUsesDetailHeightsAtItsSamples()
        {
            using var map = Flat(256, 256, 4f);
            map.Detail.SetResidual(1, 128, 128, 3f);
            map.CommitDeltas(new float4(-2, -2, 2, 2));
            map.PlayWater.Add(WaterBodyKind.Basin, 15, 16, 0, 0, 32, 32, 5f, 5f);
            Assert.That(map.PlayWater.BodyAt(15, 16), Is.GreaterThan(0));
            Assert.That(map.PlayWater.BodyAt(16, 16), Is.EqualTo(0), "The finer ground at seven metres stays above the five-metre lake.");
        }

        [Test]
        public void ALeveesFineEarthOpensWithItsGateAndBreach()
        {
            using var map = Flat(256, 256, 1f);
            var ground = new TerrainPitGround(map);
            var works = new Waterworks();
            var plan = Waterworks.PlanWall(ground, null, WallKind.Levee, null,
                new[] { 0f, 0f }, new[] { -128f, 128f }, 3f);
            var wall = works.BuildWall(plan, ground, 0, false);
            var flood = map.PlayWater.Add(WaterBodyKind.Flood, 5, 16, 0, 0, 32, 32, 5f, 2f);
            Assert.That(map.PlayWater.BodyAt(25, 16), Is.Not.EqualTo(flood.Id));
            int gate = works.AddGate(wall.Id, 0, 0, 16, map.PlayWater);
            Assert.That(map.HeightAt(float2.zero), Is.EqualTo(1f).Within(.0001));
            Assert.That(map.PlayWater.BodyAt(25, 16), Is.EqualTo(flood.Id));
            works.SetGate(wall.Id, gate, true, map.PlayWater);
            Assert.That(map.HeightAt(float2.zero), Is.EqualTo(3f).Within(.0001));
            map.PlayWater.SetLevel(flood.Id, 3.6f);
            works.Step(1000, 60, map.PlayWater);
            Assert.That(wall.Breached, Is.True);
            map.PlayWater.SetLevel(flood.Id, 2f);
            Assert.That(map.PlayWater.BodyAt(25, 16), Is.EqualTo(flood.Id));
            works.RepairBreach(wall.Id, map.PlayWater);
            Assert.That(map.PlayWater.BodyAt(25, 16), Is.Not.EqualTo(flood.Id));
        }

        static TerrainMap Flat(float width = 2048f, float length = 1024f, float height = 10f) =>
            new TerrainMap(MapDefinition.Create(width, length, 8f), new FlatHeightSource(height));

        [Test]
        public void DefinitionRoundsToWholeCellsAndAllowsAnyRatio()
        {
            MapDefinition d = MapDefinition.Create(50_003f, 3_000f, 8f);
            Assert.That(d.Width, Is.EqualTo(50_000f));
            Assert.That(d.Length, Is.EqualTo(3_000f));
            Assert.That(d.SamplesX, Is.EqualTo(6251));
            Assert.That(d.SamplesZ, Is.EqualTo(376));
            Assert.That(d.Contains(new float2(24_999f, -1_499f)), Is.True);
            Assert.That(d.Contains(new float2(0f, 1_600f)), Is.False);
        }

        [Test]
        public void DefinitionIsCappedAt200Kilometres()
        {
            MapDefinition d = MapDefinition.Create(500_000f, 1_000f, 8f);
            Assert.That(d.Width, Is.EqualTo(MapDefinition.MaxSide));
        }

        [Test]
        public void PyramidEndsInOneTileForTheLargestMap()
        {
            var map = new TerrainMap(MapDefinition.Create(200_000f, 200_000f, 8f), new FlatHeightSource());
            int top = map.LevelCount - 1;
            Assert.That(map.TilesX(top), Is.EqualTo(1));
            Assert.That(map.TilesZ(top), Is.EqualTo(1));
            Assert.That(map.TilesX(0), Is.EqualTo(98)); // 25001 samples
        }

        [Test]
        public void LevelSamplesIncludeTheFarEdge()
        {
            var map = Flat(2056f, 1024f); // 258 samples: 257 cells, not a multiple of 2
            Assert.That(map.SamplesX(0), Is.EqualTo(258));
            Assert.That(map.SamplesX(1), Is.EqualTo(130)); // 0,2,...,256 then the edge at 257
            Assert.That(map.SamplePosition(1, 129, 0).x, Is.EqualTo(map.Definition.Max.x));
        }

        [Test]
        public void ProceduralTerrainIsDeterministicAndHasSeaAndHills()
        {
            MapDefinition d = MapDefinition.Create(20_000f, 12_000f, 8f);
            var a = new TerrainMap(d, new ProceduralHeightSource(ProceduralSettings.Default(42)));
            var b = new TerrainMap(d, new ProceduralHeightSource(ProceduralSettings.Default(42)));
            var other = new TerrainMap(d, new ProceduralHeightSource(ProceduralSettings.Default(7)));

            int top = a.LevelCount - 1;
            HeightTile ta = a.GetBaseTile(top, 0, 0);
            HeightTile tb = b.GetBaseTile(top, 0, 0);
            CollectionAssert.AreEqual(ta.Heights, tb.Heights);
            CollectionAssert.AreNotEqual(ta.Heights, other.GetBaseTile(top, 0, 0).Heights);

            Assert.That(ta.MaxHeight - ta.MinHeight, Is.GreaterThan(20f), "terrain should not be flat");
        }

        [Test]
        public void CoarseLevelsArePointSamplesOfTheFineSurface()
        {
            MapDefinition d = MapDefinition.Create(4096f, 4096f, 8f);
            var map = new TerrainMap(d, new ProceduralHeightSource(ProceduralSettings.Default(3)));
            for (int k = 0; k < 20; k++)
            {
                int i = k * 13, j = k * 7;
                Assert.That(map.BaseSample(2, i, j), Is.EqualTo(map.BaseSample(0, i * 4, j * 4)).Within(1e-3f));
            }
        }

        [Test]
        public void TileCacheStaysBounded()
        {
            var map = new TerrainMap(MapDefinition.Create(20_000f, 20_000f, 8f), new FlatHeightSource()) { MaxCachedTiles = 5 };
            for (int x = 0; x < 9; x++)
            {
                map.GetBaseTile(0, x, 0);
            }

            Assert.That(map.CachedTileCount, Is.EqualTo(5));
        }

        [Test]
        public void HeightIsBilinearBetweenSamples()
        {
            var map = Flat();
            Assert.That(map.HeightAt(new float2(3f, -5f)), Is.EqualTo(10f).Within(1e-4f));
        }

        [Test]
        public void RaycastFindsTheGround()
        {
            var map = Flat(height: 25f);
            Assert.That(map.Raycast(new float3(0, 500, -300), math.normalize(new float3(0, -1, 1)), 5000f, out float3 hit), Is.True);
            Assert.That(hit.y, Is.EqualTo(25f).Within(0.05f));
            Assert.That(hit.z, Is.EqualTo(175f).Within(0.1f));
        }

        [Test]
        public void TerraformingChangesLayer1OnlyAndCanBeRestored()
        {
            var map = Flat();
            var brush = new TerraformBrush { Centre = new float2(100f, 100f), Radius = 40f, Strength = 3f, Operation = TerraformOperation.Raise };
            TerraformResult result = Terraformer.Apply(map, brush, TerraformContext.ScenarioEditor);

            Assert.That(result.Applied, Is.True);
            Assert.That(result.Cost, Is.EqualTo(0.0));
            Assert.That(result.Volume, Is.GreaterThan(0.0));
            Assert.That(map.HeightAt(new float2(100f, 100f)), Is.EqualTo(13f).Within(1e-3f));
            Assert.That(map.BaseHeightAt(new float2(100f, 100f)), Is.EqualTo(10f), "layer 0 must not change");
            Assert.That(map.HeightAt(new float2(300f, 100f)), Is.EqualTo(10f));

            brush.Operation = TerraformOperation.Restore;
            brush.Strength = 1f;
            brush.Radius = 80f;
            Terraformer.Apply(map, brush, TerraformContext.ScenarioEditor);
            Assert.That(map.HeightAt(new float2(100f, 100f)), Is.EqualTo(10f).Within(1e-3f));
            Assert.That(map.DeltaTileCount, Is.EqualTo(0), "empty delta tiles are dropped");
        }

        [Test]
        public void TerraformingInAGameIsPricedAndRefusedOverBudget()
        {
            var map = Flat();
            var brush = new TerraformBrush { Centre = float2.zero, Radius = 30f, Strength = 2f, Operation = TerraformOperation.Lower };
            TerraformResult estimate = Terraformer.Estimate(map, brush, TerraformContext.Game);
            Assert.That(estimate.Applied, Is.False);
            Assert.That(estimate.Cost, Is.EqualTo(estimate.Volume * Terraformer.GameCostPerCubicMetre).Within(1e-6));

            TerraformResult refused = Terraformer.Apply(map, brush, TerraformContext.Game, budget: estimate.Cost * 0.5);
            Assert.That(refused.Applied, Is.False);
            Assert.That(map.HeightAt(float2.zero), Is.EqualTo(10f));

            TerraformResult done = Terraformer.Apply(map, brush, TerraformContext.Game, budget: estimate.Cost);
            Assert.That(done.Applied, Is.True);
            Assert.That(map.HeightAt(float2.zero), Is.EqualTo(8f).Within(1e-3f));
        }

        /// <summary>
        /// Issue #547: the terraform command checks the city can afford the
        /// stroke, as every other build does: with no money nothing moves; with
        /// money it is applied (and charged through the construction spending).
        /// It acts at its brush's places, so territorial offices are checked there.
        /// </summary>
        [Test]
        public void ATerraformStrokeTheCityCannotAffordMovesNothing()
        {
            MapSession.Open(Flat(), "Flat");
            OpenSkylines.Core.Economy.EconomySession.Prepare(new OpenSkylines.Core.Economy.GoodsCatalog(), new OpenSkylines.Core.Economy.FixedFiscalRules());
            double spent = OpenSkylines.Core.GameSession.TerraformSpent;
            using var world = new Unity.Entities.World("terraform budget");
            try
            {
                var budget = OpenSkylines.Core.Economy.EconomySession.Start(42, OpenSkylines.Core.Calendar.GameCalendar.DefaultStartMs, false).Budget;
                var brush = new TerraformBrush { Centre = float2.zero, Radius = 30f, Strength = 2f, Operation = TerraformOperation.Lower };
                long cents = (long)math.round(Terraformer.Estimate(MapSession.Current, brush, TerraformContext.Game).Cost * 100.0);
                Assert.That(cents, Is.GreaterThan(0));
                budget.Pay("construction:ground", budget.BalanceCents + budget.MinimumDebtLimitCents + 1_000_000_00); // overdrawn past any allowance

                var broke = new OpenSkylines.Commands.TerraformCommand(brush, TerraformContext.Game);
                broke.Apply(world.EntityManager, 1);
                Assert.That(broke.Result.Applied, Is.False);
                Assert.That(broke.Reason, Is.Not.Null);
                Assert.That(MapSession.Current.HeightAt(float2.zero), Is.EqualTo(10f), "nothing moved");
                Assert.That(OpenSkylines.Core.GameSession.TerraformSpent, Is.EqualTo(spent), "nothing charged");

                budget.UnlimitedMoney = true;
                var paid = new OpenSkylines.Commands.TerraformCommand(brush, TerraformContext.Game);
                paid.Apply(world.EntityManager, 2);
                Assert.That(paid.Result.Applied, Is.True);
                Assert.That(MapSession.Current.HeightAt(float2.zero), Is.EqualTo(8f).Within(1e-3f));

                // The scenario editor is free, whatever the budget.
                budget.UnlimitedMoney = false;
                var editor = new OpenSkylines.Commands.TerraformCommand(brush, TerraformContext.ScenarioEditor);
                editor.Apply(world.EntityManager, 3);
                Assert.That(editor.Result.Applied, Is.True);

                Assert.That(paid, Is.InstanceOf<OpenSkylines.Commands.IPlacedCommand>(), "checked where the brush acts");
            }
            finally
            {
                OpenSkylines.Core.GameSession.TerraformSpent = spent;
                OpenSkylines.Core.Economy.EconomySession.Reset();
                MapSession.Close();
            }
        }

        [Test]
        public void Layer1SurvivesASaveRoundTrip()
        {
            var map = Flat();
            Terraformer.Apply(map, new TerraformBrush { Centre = new float2(-500f, 200f), Radius = 50f, Strength = 4f, Operation = TerraformOperation.Raise },
                TerraformContext.ScenarioEditor);
            float raised = map.HeightAt(new float2(-500f, 200f));

            var stream = new MemoryStream();
            MapStorage.WriteLayer1(map, new BinaryWriter(stream));
            stream.Position = 0;

            var loaded = Flat();
            MapStorage.ReadLayer1(loaded, new BinaryReader(stream));
            Assert.That(loaded.HeightAt(new float2(-500f, 200f)), Is.EqualTo(raised));
            Assert.That(loaded.DeltaTileCount, Is.EqualTo(map.DeltaTileCount));
        }

        // A 2 m pad 32 m square at 1 m detail, on the flat 10 m map.
        static TerraformResult GradeDetailPad(TerrainMap map, TerraformContext context = TerraformContext.ScenarioEditor, double budget = double.PositiveInfinity) =>
            Terraformer.GradeDetail(map, new float4(0f, 0f, 32f, 32f), 1, (p, h) => 12f, context, budget);

        [Test]
        public void DetailKeepsAStepSharpThatTheMapsCellsWouldBlur()
        {
            var map = Flat();
            uint revision = map.DeltaRevision;
            TerraformResult done = GradeDetailPad(map);
            Assert.That(done.Applied, Is.True);
            Assert.That(done.Volume, Is.EqualTo(33 * 33 * 2.0).Within(1e-3), "33 by 33 samples, 2 m each, 1 m² apiece");
            Assert.That(map.DeltaRevision, Is.GreaterThan(revision));
            Assert.That(map.DeltaTileCount, Is.EqualTo(0), "layer 1 is not touched");
            Assert.That(map.DetailTileCount, Is.EqualTo(4), "the pad's corner sits on a corner of four 64 m tiles");

            Assert.That(map.HeightAt(new float2(16f, 16f)), Is.EqualTo(12f).Within(1e-4f));
            Assert.That(map.HeightAt(new float2(32f, 16f)), Is.EqualTo(12f).Within(1e-4f));
            Assert.That(map.HeightAt(new float2(32.5f, 16f)), Is.EqualTo(11f).Within(1e-4f));
            Assert.That(map.HeightAt(new float2(33f, 16f)), Is.EqualTo(10f).Within(1e-4f), "down to the old ground within a metre");
            Assert.That(map.CoarseHeightAt(new float2(16f, 16f)), Is.EqualTo(10f).Within(1e-4f));
            Assert.That(map.Detail.SpacingAt(16f, 16f), Is.EqualTo(1));
            Assert.That(map.NormalAt(new float2(16f, 16f)).y, Is.EqualTo(1f).Within(1e-4f), "the top of the pad is level");
        }

        [Test]
        public void CoarseTerraformingShowsThroughTheDetail()
        {
            var map = Flat();
            GradeDetailPad(map);
            Terraformer.Apply(map, new TerraformBrush { Centre = new float2(16f, 16f), Radius = 200f, Strength = 1f, Operation = TerraformOperation.Raise },
                TerraformContext.ScenarioEditor);
            Assert.That(map.HeightAt(new float2(16f, 16f)), Is.EqualTo(13f).Within(1e-3f));
            Assert.That(map.HeightAt(new float2(40f, 16f)), Is.EqualTo(11f).Within(1e-3f));
        }

        [Test]
        public void DetailIsPricedAndRefusedOverBudget()
        {
            var map = Flat();
            TerraformResult refused = GradeDetailPad(map, TerraformContext.Game, budget: 1000.0);
            Assert.That(refused.Applied, Is.False);
            Assert.That(refused.Cost, Is.EqualTo(refused.Volume * Terraformer.GameCostPerCubicMetre).Within(1e-6));
            Assert.That(map.DetailTileCount, Is.EqualTo(0));
            Assert.That(map.HeightAt(new float2(16f, 16f)), Is.EqualTo(10f));

            Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                Terraformer.GradeDetail(map, new float4(0f, 0f, 32f, 32f), 8, (p, h) => h, TerraformContext.ScenarioEditor));
        }

        [Test]
        public void DetailSurvivesASaveRoundTrip()
        {
            var map = Flat();
            GradeDetailPad(map);
            var stream = new MemoryStream();
            MapStorage.WriteDetail(map, new BinaryWriter(stream));
            stream.Position = 0;

            var loaded = Flat();
            MapStorage.ReadDetail(loaded, new BinaryReader(stream));
            Assert.That(loaded.DetailTileCount, Is.EqualTo(map.DetailTileCount));
            Assert.That(loaded.HeightAt(new float2(32.5f, 16f)), Is.EqualTo(map.HeightAt(new float2(32.5f, 16f))));

            MapStorage.ClearDetail(loaded);
            Assert.That(loaded.DetailTileCount, Is.EqualTo(0));
            Assert.That(loaded.HeightAt(new float2(16f, 16f)), Is.EqualTo(10f));
        }

        [Test]
        public void ASmallBrushShapesTheDetailLayerAndRestoreClearsBoth()
        {
            var map = Flat();
            var centre = new float2(100f, 100f);
            Assert.That(map.Detail.SpacingForBrush(16f), Is.EqualTo(2));
            Terraformer.Apply(map, new TerraformBrush { Centre = centre, Radius = 40f, Strength = 3f, Operation = TerraformOperation.Raise },
                TerraformContext.ScenarioEditor);
            Assert.That(map.DetailTileCount, Is.EqualTo(0), "a brush with no detail spacing paints layer 1");
            int layer1Tiles = map.DeltaTileCount;

            var small = new TerraformBrush { Centre = centre, Radius = 16f, Strength = 1f, Operation = TerraformOperation.Raise, DetailSpacing = 2 };
            TerraformResult estimate = Terraformer.Estimate(map, small, TerraformContext.Game);
            Assert.That(estimate.Volume, Is.GreaterThan(0.0));
            Assert.That(estimate.Cost, Is.EqualTo(estimate.Volume * Terraformer.GameCostPerCubicMetre).Within(1e-6));
            Assert.That(Terraformer.Apply(map, small, TerraformContext.Game, budget: estimate.Cost * 0.5).Applied, Is.False);
            Assert.That(map.DetailTileCount, Is.EqualTo(0));

            TerraformResult done = Terraformer.Apply(map, small, TerraformContext.ScenarioEditor);
            Assert.That(done.Applied, Is.True);
            Assert.That(done.Volume, Is.EqualTo(estimate.Volume).Within(1e-6));
            Assert.That(map.DetailTileCount, Is.GreaterThan(0));
            Assert.That(map.Detail.SpacingAt(100f, 100f), Is.EqualTo(2));
            Assert.That(map.DeltaTileCount, Is.EqualTo(layer1Tiles), "layer 1 is not touched");
            Assert.That(map.HeightAt(centre), Is.EqualTo(14f).Within(1e-3f));
            Assert.That(map.CoarseHeightAt(centre), Is.EqualTo(13f).Within(1e-3f));
            Assert.That(map.HeightAt(centre + new float2(17f, 0f)), Is.EqualTo(map.CoarseHeightAt(centre + new float2(17f, 0f))).Within(1e-3f),
                "nothing changes beyond the brush");

            var restore = new TerraformBrush { Centre = centre, Radius = 80f, Strength = 1f, Operation = TerraformOperation.Restore, DetailSpacing = 4 };
            TerraformResult refused = Terraformer.Apply(map, restore, TerraformContext.Game, budget: 1.0);
            Assert.That(refused.Applied, Is.False);
            Assert.That(map.DetailTileCount, Is.GreaterThan(0));

            Assert.That(Terraformer.Apply(map, restore, TerraformContext.ScenarioEditor).Applied, Is.True);
            Assert.That(map.HeightAt(centre), Is.EqualTo(10f).Within(1e-3f));
            Assert.That(map.DetailTileCount, Is.EqualTo(0), "restore clears the detail layer too");
            Assert.That(map.DeltaTileCount, Is.EqualTo(0));
        }

        [Test]
        public void TileMapsAndProceduralMapsSaveAndLoad()
        {
            string folder = Path.Combine(Path.GetTempPath(), "OpenSkylinesMapTest_" + System.Guid.NewGuid().ToString("N"));
            try
            {
                MapDefinition d = MapDefinition.Create(3000f, 1500f, 8f);
                var source = new ProceduralHeightSource(ProceduralSettings.Default(11));
                var original = new TerrainMap(d, source);

                MapStorage.WriteTiles(Path.Combine(folder, "tiles"), "Baked", d, source, "test data");
                TerrainMap baked = MapStorage.Load(Path.Combine(folder, "tiles"), out string bakedName);
                Assert.That(bakedName, Is.EqualTo("Baked"));
                Assert.That(baked.Definition.Width, Is.EqualTo(3000f));
                Assert.That(baked.Definition.IsGeographic, Is.False);
                for (int k = 0; k < 10; k++)
                {
                    float2 p = new float2(-1400f + k * 280f, -700f + k * 140f);
                    // Stored with 0.1 m steps; Burst and managed noise may also differ by a few centimetres.
                    Assert.That(baked.BaseHeightAt(p), Is.EqualTo(original.BaseHeightAt(p)).Within(0.1f));
                }

                MapStorage.WriteProcedural(Path.Combine(folder, "proc"), "Invented", d, ProceduralSettings.Default(11));
                TerrainMap proc = MapStorage.Load(Path.Combine(folder, "proc"), out _);
                Assert.That(proc.BaseHeightAt(new float2(100f, 100f)), Is.EqualTo(original.BaseHeightAt(new float2(100f, 100f))).Within(0.05f));
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        }
    }
}
