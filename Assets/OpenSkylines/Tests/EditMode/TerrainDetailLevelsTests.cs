using NUnit.Framework;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Tests
{
    /// <summary>The terrain renderer's detail levels (issue #128): which levels exist, when a chunk enters them, and the residuals its vertices get.</summary>
    public class TerrainDetailLevelsTests
    {
        // The same 1000 m by 600 m map as TerrainDetailTests, 8 m cells, centred on the origin.
        static TerrainDetail Detail(float cell = 8f) => new TerrainDetail(-500f, -300f, 1000f, 600f, cell);

        [Test]
        public void LevelsGoDownToOneMetre()
        {
            Assert.That(TerrainDetailLevels.FineLevelCount(8f), Is.EqualTo(3), "4, 2 and 1 m");
            Assert.That(TerrainDetailLevels.FineLevelCount(4f), Is.EqualTo(2), "2 and 1 m");
            Assert.That(TerrainDetailLevels.FineLevelCount(16f), Is.EqualTo(4), "8, 4, 2 and 1 m");
            Assert.That(TerrainDetailLevels.Spacing(8f, 0), Is.EqualTo(8f));
            Assert.That(TerrainDetailLevels.Spacing(8f, 2), Is.EqualTo(32f));
            Assert.That(TerrainDetailLevels.Spacing(8f, -1), Is.EqualTo(4f));
            Assert.That(TerrainDetailLevels.Spacing(8f, -3), Is.EqualTo(1f));
            // 126 level-0 samples are 125 cells; each splits into 8 at 1 m and 2 at 4 m.
            Assert.That(TerrainDetailLevels.FineSamples(126, -3), Is.EqualTo(125 * 8 + 1));
            Assert.That(TerrainDetailLevels.FineSamples(126, -1), Is.EqualTo(125 * 2 + 1));
        }

        [Test]
        public void ChunksSplitOnlyWhereThereIsFinerDetail()
        {
            TerrainDetail d = Detail();
            Assert.That(TerrainDetailLevels.HasFinerDetail(d, 8f, -500f, -300f, 500f, 300f), Is.False, "no detail, no fine levels");

            // A 2 m tile at world (10, 10).
            d.SetResidual(2, 255, 155, 1f);
            d.Commit();
            Assert.That(TerrainDetailLevels.HasFinerDetail(d, 8f, -12f, -12f, 500f, 300f), Is.True);
            Assert.That(TerrainDetailLevels.HasFinerDetail(d, 4f, 0f, 0f, 64f, 64f), Is.True, "4 m chunk over 2 m detail");
            Assert.That(TerrainDetailLevels.HasFinerDetail(d, 2f, 0f, 0f, 64f, 64f), Is.False, "already as fine as the detail");
            Assert.That(TerrainDetailLevels.HasFinerDetail(d, 8f, 200f, 100f, 400f, 250f), Is.False, "far from the tile");
        }

        [Test]
        public void ResidualsMatchTheLayerAtEveryVertex()
        {
            TerrainDetail d = Detail();
            d.SetResidual(1, 510, 310, 2f);   // world (10, 10)
            d.SetResidual(1, 512, 300, -1.5f); // world (12, 0): on a tile edge, so in two tiles
            d.SetResidual(4, 140, 80, 3f);    // world (60, 20)
            d.Commit();

            // A 1 m grid with a border around world (0..70, -5..25), and a 4 m one off the map's edge.
            foreach ((float x0, float z0, float spacing, int w, int h) in new[] { (-1f, -6f, 1f, 73, 33), (-12f, -308f, 4f, 30, 20), (440f, 250f, 8f, 12, 10) })
            {
                var heights = new float[w * h];
                for (int k = 0; k < heights.Length; k++) heights[k] = 100f;
                float largest = TerrainDetailLevels.AddResiduals(d, x0, z0, spacing, w, h, heights);
                float expectedLargest = 0f;
                for (int j = 0; j < h; j++)
                {
                    for (int i = 0; i < w; i++)
                    {
                        float r = d.ResidualAt(x0 + i * spacing, z0 + j * spacing);
                        expectedLargest = System.Math.Max(expectedLargest, System.Math.Abs(r));
                        Assert.That(heights[j * w + i], Is.EqualTo(100f + r).Within(1e-5f), $"vertex {i},{j} of the {spacing} m grid");
                    }
                }

                Assert.That(largest, Is.EqualTo(expectedLargest).Within(1e-6f));
            }
        }

        [Test]
        public void SharedVerticesAgreeAcrossLevels()
        {
            TerrainDetail d = Detail();
            d.SetResidual(1, 503, 303, 2.5f); // world (3, 3)
            d.SetResidual(2, 252, 150, -1f);  // world (4, 0)
            d.Commit();

            // A 1 m chunk and the 8 m chunk beside it share the vertices every 8 m along x = 0.
            var fine = new float[1 * 65];
            var coarse = new float[1 * 9];
            TerrainDetailLevels.AddResiduals(d, 0f, -32f, 1f, 1, 65, fine);
            TerrainDetailLevels.AddResiduals(d, 0f, -32f, 8f, 1, 9, coarse);
            for (int k = 0; k < 9; k++)
            {
                Assert.That(fine[k * 8], Is.EqualTo(coarse[k]), $"shared vertex {k}");
            }
        }

        [Test]
        public void NoDetailAddsNothing()
        {
            var heights = new float[] { 1f, 2f, 3f, 4f };
            Assert.That(TerrainDetailLevels.AddResiduals(Detail(), 0f, 0f, 1f, 2, 2, heights), Is.EqualTo(0f));
            Assert.That(heights, Is.EqualTo(new[] { 1f, 2f, 3f, 4f }));
            Assert.That(TerrainDetailLevels.AddResiduals(null, 0f, 0f, 1f, 2, 2, heights), Is.EqualTo(0f));
        }
    }
}
