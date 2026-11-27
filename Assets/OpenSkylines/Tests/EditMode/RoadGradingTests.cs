using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class RoadGradingTests
    {
        /// <summary>Flat ground at 20 m with a 40 m hill centred on the origin.</summary>
        sealed class Hill : IHeightSource
        {
            public void FillTile(in MapDefinition map, TileKey key, float[] heights)
            {
                int step = 1 << key.Level;
                for (int j = 0; j < HeightTile.Size; j++)
                for (int i = 0; i < HeightTile.Size; i++)
                {
                    int gi = math.min(((key.X << HeightTile.Shift) + i) * step, map.SamplesX - 1);
                    int gj = math.min(((key.Z << HeightTile.Shift) + j) * step, map.SamplesZ - 1);
                    float2 p = map.Min + new float2(gi, gj) * map.CellSize;
                    heights[(j << HeightTile.Shift) + i] = 20f + 40f * math.exp(-math.lengthsq(p) / (120f * 120f));
                }
            }

            public void Dispose()
            {
            }
        }

        World m_World;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Grading Test World");
            MapSession.Open(new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Hill()), "Hill");
        }

        [TearDown]
        public void TearDown()
        {
            MapSession.Close();
            m_World.Dispose();
        }

        static TerrainMap Map => MapSession.Current;

        /// <summary>
        /// What earthworks cost now that cuttings are priced by the ground they go through (issue #233):
        /// terraforming's rate for the volume, with the cut repriced at <paramref name="digCostBp"/>, the
        /// dig cost of the ground along the profile (<see cref="RoadGrading.CuttingDigCostBp"/>), which
        /// must be read before grading, as the game does: afterwards the cuttings are gone and only
        /// shallow topsoil is left to read. The volume, cut and fill come from the detail samples (issue #129).
        /// </summary>
        static double GeologyPriced(TerraformResult r, int digCostBp) =>
            OpenSkylines.Core.Geology.Trenches.EarthworksCost(r.Volume * Terraformer.GameCostPerCubicMetre, r.Cut, r.Fill, digCostBp);

        [Test]
        public void ARoadOverAHillCutsItWithinTheGradeLimit()
        {
            // The profile it is graded to, one piece, read before the hill is cut.
            Bezier3 line = Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0));
            RoadPlan plan = RoadNetworkEditor.Plan(m_World.EntityManager, line, null, RoadVerticalMode.FollowTerrain, TerraformContext.Game);
            Assert.That(plan.PieceStarts.Count, Is.EqualTo(1));
            int dig = RoadGrading.CuttingDigCostBp(Map, plan.Profile.ToArray(), null, 0f);
            int created = RoadNetworkEditor.BuildRoad(m_World.EntityManager, line, TerraformContext.Game, out TerraformResult grading);

            Assert.That(created, Is.EqualTo(1));
            Assert.That(grading.Applied, Is.True);
            Assert.That(grading.Volume, Is.GreaterThan(1000.0));
            Assert.That(grading.Cut + grading.Fill, Is.EqualTo(grading.Volume).Within(1e-6));
            Assert.That(grading.Cost, Is.EqualTo(GeologyPriced(grading, dig)).Within(0.5).Percent);

            // The hilltop is cut down; layer 0 is untouched.
            Assert.That(Map.HeightAt(float2.zero), Is.LessThan(55f));
            Assert.That(Map.BaseHeightAt(float2.zero), Is.EqualTo(60f).Within(0.01f));

            // Flat across the road, and never steeper than the limit along it.
            Assert.That(Map.HeightAt(new float2(100f, 5f)), Is.EqualTo(Map.HeightAt(new float2(100f, -5f))).Within(0.3f));
            for (float x = -380f; x < 380f; x += 20f)
            {
                float rise = math.abs(Map.HeightAt(new float2(x + 20f, 0f)) - Map.HeightAt(new float2(x, 0f)));
                Assert.That(rise, Is.LessThanOrEqualTo(20f * RoadGrading.MaxGrade + 0.5f), $"too steep at x = {x}");
            }

            // Far from the road the hill is as it was.
            Assert.That(Map.HeightAt(new float2(0f, 150f)), Is.EqualTo(Map.BaseHeightAt(new float2(0f, 150f))).Within(0.01f));
        }

        [Test]
        public void GradingIsFreeInTheScenarioEditor()
        {
            RoadNetworkEditor.BuildRoad(m_World.EntityManager,
                Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0)), TerraformContext.ScenarioEditor, out TerraformResult grading);
            Assert.That(grading.Volume, Is.GreaterThan(0.0));
            Assert.That(grading.Cost, Is.EqualTo(0.0));
        }

        [Test]
        public void JunctionsSitOnTheGroundAndRoadsMeetThere()
        {
            EntityManager em = m_World.EntityManager;
            RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(-400, 0, 300), new float3(400, 0, 300)), TerraformContext.Game, out _);
            RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, 500), new float3(0, 0, 100)), TerraformContext.Game, out _);

            Entity junction = RoadNetworkEditor.FindNode(em, new float3(0, 0, 300), 1f);
            float height = em.GetComponentData<RoadNode>(junction).Position.y;
            Assert.That(height, Is.EqualTo(Map.HeightAt(new float2(0f, 300f))).Within(0.3f));
        }

        // A level road at 50 m along the x axis through the hilltop: a cutting either side.
        static readonly float3[] LevelRoad = { new float3(-100f, 50f, 0f), new float3(100f, 50f, 0f) };
        const float KerbHalfWidth = 6f;

        [Test]
        public void TheRoadBedIsGradedInTheDetailLayer()
        {
            Assert.That(Terraformer.GradingSpacing(Map), Is.EqualTo(2), "2 m detail on an 8 m map");
            TerraformResult estimate = Terraformer.GradeRoadBed(Map, LevelRoad, null, 0f, KerbHalfWidth, TerraformContext.Game, apply: false);
            Assert.That(Map.DetailTileCount, Is.EqualTo(0), "an estimate changes nothing");
            Assert.That(Map.DeltaTileCount, Is.EqualTo(0));

            TerraformResult cut = Terraformer.GradeRoadBed(Map, LevelRoad, null, 0f, KerbHalfWidth, TerraformContext.Game);
            Assert.That(cut.Applied, Is.True);
            Assert.That(cut.Volume, Is.EqualTo(estimate.Volume).Within(1e-6), "the estimate is what it moves");
            Assert.That(cut.Cut, Is.GreaterThan(1000.0), "a cutting");
            Assert.That(cut.Cut + cut.Fill, Is.EqualTo(cut.Volume).Within(1e-6));
            Assert.That(cut.Cost, Is.EqualTo(cut.Volume * Terraformer.GameCostPerCubicMetre).Within(1.0));
            Assert.That(Map.DeltaTileCount, Is.GreaterThan(0), "layer 1 still has the coarse outline");
            Assert.That(Map.DetailTileCount, Is.GreaterThan(0));
            Assert.That(Map.Detail.SpacingAt(0f, 0f), Is.EqualTo(2));

            // Level to the kerb, then the cutting climbs 1:1.5 from half a detail sample beyond it, back to the
            // natural ground, which is pinned beyond: on the 8 m cells alone the road bed would run 4 m past the kerb.
            float flat = KerbHalfWidth + 1f;
            Assert.That(Map.HeightAt(new float2(0f, 0f)), Is.EqualTo(50f).Within(1e-3f));
            Assert.That(Map.HeightAt(new float2(0f, KerbHalfWidth)), Is.EqualTo(50f).Within(1e-3f));
            Assert.That(Map.CoarseHeightAt(new float2(0f, 8f)), Is.EqualTo(50f).Within(1e-3f), "the cells' flat strip");
            for (float z = 8f; z <= 40f; z += 2f)
            {
                float natural = Map.BaseHeightAt(new float2(0f, z));
                float expected = math.min(natural, 50f + (z - flat) * Terraformer.EmbankmentSlope);
                Assert.That(Map.HeightAt(new float2(0f, z)), Is.EqualTo(expected).Within(1e-3f), $"z = {z}");
                float naturalSouth = Map.BaseHeightAt(new float2(0f, -z));
                Assert.That(Map.HeightAt(new float2(0f, -z)), Is.EqualTo(math.min(naturalSouth, 50f + (z - flat) * Terraformer.EmbankmentSlope)).Within(1e-3f), $"z = -{z}");
            }
        }

        [Test]
        public void TheSameRoadGradesTheSameDetail()
        {
            Terraformer.GradeRoadBed(Map, LevelRoad, null, 0f, KerbHalfWidth, TerraformContext.Game);
            var other = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Hill());
            Terraformer.GradeRoadBed(other, LevelRoad, null, 0f, KerbHalfWidth, TerraformContext.Game);
            Assert.That(Bytes(other), Is.EqualTo(Bytes(Map)));

            // And a save of it brings the same ground back (core.map version 2).
            var loaded = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Hill());
            var stream = new System.IO.MemoryStream(Bytes(Map));
            MapStorage.ReadLayer1(loaded, new System.IO.BinaryReader(stream));
            MapStorage.ReadDetail(loaded, new System.IO.BinaryReader(stream));
            Assert.That(loaded.HeightAt(new float2(3f, 13f)), Is.EqualTo(Map.HeightAt(new float2(3f, 13f))));

            static byte[] Bytes(TerrainMap map)
            {
                var buffer = new System.IO.MemoryStream();
                var writer = new System.IO.BinaryWriter(buffer);
                MapStorage.WriteLayer1(map, writer);
                MapStorage.WriteDetail(map, writer);
                writer.Flush();
                return buffer.ToArray();
            }
        }
    }
}
