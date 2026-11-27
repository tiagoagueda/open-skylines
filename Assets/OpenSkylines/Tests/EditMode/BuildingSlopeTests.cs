using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Buildings on slopes in the world (issue #262): the survey of a footprint and the pad graded into layer 1.</summary>
    public class BuildingSlopeTests
    {
        /// <summary>Ground at 20 m on the line z = 0, rising 20 % towards +z.</summary>
        sealed class Ramp : IHeightSource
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
                    heights[(j << HeightTile.Shift) + i] = 20f + 0.2f * p.y;
                }
            }

            public void Dispose()
            {
            }
        }

        static TerrainMap RampMap() => new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new Ramp());

        [Test]
        public void TheSurveyReadsTheSlopeInTheFootprintsAxes()
        {
            TerrainMap map = RampMap();
            // The street is to the south (-z): the ground rises behind the building.
            var footprint = new Rect2(new float2(0f, 20f), new float2(0f, -1f), new float2(6f, 8f));
            SlopeSurvey s = BuildingPlacement.Survey(map, footprint);
            Assert.That(s.Slope, Is.EqualTo(0.2f).Within(0.01f));
            Assert.That(s.GradientAlong, Is.LessThan(0f), "falls towards the street");
            Assert.That(s.Front, Is.EqualTo(20f + 0.2f * 12f).Within(0.05f));
            Assert.That(BuildingPlacement.GroundLevel(map, footprint), Is.EqualTo(SlopedSite.GroundLevel(s)));
        }

        [Test]
        public void APadLevelsThePlotAndLeavesTheGroundOutsideAlone()
        {
            TerrainMap map = RampMap();
            var plot = new Rect2(new float2(0f, 40f), new float2(0f, -1f), new float2(16f, 24f));
            var footprint = new Rect2(new float2(0f, 36f), new float2(0f, -1f), new float2(10f, 12f));
            float level = SlopedSite.GroundLevel(BuildingPlacement.Survey(map, footprint));
            float outsideBefore = map.HeightAt(new float2(40f, 40f));
            float backBefore = map.HeightAt(new float2(0f, 44f));

            TerraformResult pad = Terraformer.GradePad(map, plot, footprint, level, TerraformContext.Game);
            Assert.That(pad.Applied, Is.True);
            Assert.That(pad.Volume, Is.GreaterThan(0.0));
            Assert.That(map.HeightAt(new float2(40f, 40f)), Is.EqualTo(outsideBefore).Within(1e-4f), "outside the plot");
            float backAfter = map.HeightAt(new float2(0f, 44f));
            Assert.That(backAfter, Is.LessThan(backBefore), "the hill behind is cut");
            Assert.That(backAfter, Is.GreaterThanOrEqualTo(backBefore - SlopedSite.MaxCut - 0.01f));
            Assert.That(SlopedSite.EarthworksDays(pad.Volume), Is.GreaterThan(0));
        }

        [Test]
        public void APadIsGradedInTheDetailLayerWithSharpBatters()
        {
            TerrainMap map = RampMap();
            var plot = new Rect2(new float2(0f, 40f), new float2(0f, -1f), new float2(16f, 24f));
            var footprint = new Rect2(new float2(0f, 36f), new float2(0f, -1f), new float2(10f, 12f));
            float level = SlopedSite.GroundLevel(BuildingPlacement.Survey(map, footprint));

            TerraformResult pad = Terraformer.GradePad(map, plot, footprint, level, TerraformContext.Game);
            Assert.That(pad.Applied, Is.True);
            Assert.That(map.DetailTileCount, Is.GreaterThan(0), "issue #129: the pad is in the detail layer");
            Assert.That(map.Detail.SpacingAt(0f, 36f), Is.EqualTo(Terraformer.GradingDetailSpacing));
            Assert.That(pad.Cut, Is.GreaterThan(0.0), "the hill behind is cut");
            Assert.That(pad.Fill, Is.GreaterThan(0.0), "the front is filled");
            Assert.That(pad.Cut + pad.Fill, Is.EqualTo(pad.Volume).Within(1e-6));

            // Every 2 m sample is where the pad's profile puts it: level under the footprint, battered beyond.
            foreach (float2 p in new[] { new float2(0f, 36f), new float2(8f, 30f), new float2(12f, 36f), new float2(14f, 46f), new float2(-12f, 50f) })
            {
                float2 local = p - footprint.Centre;
                float outside = math.length(math.max(math.abs(local) - footprint.HalfSize, 0f));
                float expected = SlopedSite.PadHeight(map.BaseHeightAt(p), level, outside, true);
                Assert.That(map.HeightAt(p), Is.EqualTo(expected).Within(1e-3f), $"at {p}");
            }

            // Next to the plot, where layer 1's change under the cells would show through, the ground is pinned.
            Assert.That(map.HeightAt(new float2(20f, 36f)), Is.EqualTo(map.BaseHeightAt(new float2(20f, 36f))).Within(1e-3f));
            Assert.That(map.HeightAt(new float2(-18f, 44f)), Is.EqualTo(map.BaseHeightAt(new float2(-18f, 44f))).Within(1e-3f));
        }
    }
}
