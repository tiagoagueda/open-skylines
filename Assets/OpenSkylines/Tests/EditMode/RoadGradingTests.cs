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

        [Test]
        public void ARoadOverAHillCutsItWithinTheGradeLimit()
        {
            int created = RoadNetworkEditor.BuildRoad(m_World.EntityManager,
                Bezier3.Line(new float3(-400, 0, 0), new float3(400, 0, 0)), TerraformContext.Game, out TerraformResult grading);

            Assert.That(created, Is.EqualTo(1));
            Assert.That(grading.Applied, Is.True);
            Assert.That(grading.Volume, Is.GreaterThan(1000.0));
            Assert.That(grading.Cost, Is.EqualTo(grading.Volume * Terraformer.GameCostPerCubicMetre).Within(1.0));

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
    }
}
