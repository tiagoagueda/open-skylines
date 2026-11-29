using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>An even slope graded between two points (issue #699).</summary>
    public class GroundSlopeTests
    {
        // Flat at 10 m, with a mound to start the slope on.
        static TerrainMap Hill()
        {
            var map = new TerrainMap(MapDefinition.Create(1024f, 1024f, 8f), new FlatHeightSource(10f));
            for (int i = 0; i < 4; i++)
            {
                Terraformer.Apply(map, new TerraformBrush { Centre = new float2(-100f, 0f), Radius = 96f, Strength = 5f, Operation = TerraformOperation.Raise },
                    TerraformContext.ScenarioEditor);
            }

            return map;
        }

        [Test]
        public void TheGroundBetweenTheEndsRisesEvenly()
        {
            TerrainMap map = Hill();
            float2 from = new float2(-100f, 0f), to = new float2(200f, 0f);
            float y0 = map.HeightAt(from), y1 = map.HeightAt(to);
            Assert.That(y0 - y1, Is.GreaterThan(10f), "the scene has a height to slope from");

            TerraformResult quote = Terraformer.GradeSlope(map, from, to, 24f, TerraformContext.Game, apply: false);
            Assert.That(quote.Volume, Is.GreaterThan(0));
            Assert.That(map.HeightAt(math.lerp(from, to, 0.5f)), Is.EqualTo(10f).Within(0.1f), "an estimate moves nothing");

            Assert.That(Terraformer.GradeSlope(map, from, to, 24f, TerraformContext.ScenarioEditor).Applied, Is.True);
            for (int k = 1; k < 10; k++)
            {
                float t = k / 10f;
                float2 p = math.lerp(from, to, t);
                Assert.That(map.HeightAt(p), Is.EqualTo(math.lerp(y0, y1, t)).Within(0.2f), "on the line at " + t);
                Assert.That(map.HeightAt(p + new float2(0f, 16f)), Is.EqualTo(math.lerp(y0, y1, t)).Within(0.2f), "across the strip at " + t);
            }
        }

        [Test]
        public void ASlopeOverTheBudgetMovesNothing()
        {
            TerrainMap map = Hill();
            float2 from = new float2(-100f, 0f), to = new float2(200f, 0f);
            float before = map.HeightAt(new float2(50f, 0f));
            Assert.That(Terraformer.GradeSlope(map, from, to, 24f, TerraformContext.Game, budget: 1.0).Applied, Is.False);
            Assert.That(map.HeightAt(new float2(50f, 0f)), Is.EqualTo(before));
        }

        [Test]
        public void TheCommandKeepsToItsLimits()
        {
            Assert.That(new TerraformSlopeCommand(float2.zero, new float2(100f, 0f), 24f, TerraformContext.Game).Validate(), Is.Null);
            Assert.That(new TerraformSlopeCommand(float2.zero, float2.zero, 24f, TerraformContext.Game).Validate(), Is.Not.Null);
            Assert.That(new TerraformSlopeCommand(float2.zero, new float2(SlopeRun.MaxLength + 10f, 0f), 24f, TerraformContext.Game).Validate(), Is.Not.Null);
            Assert.That(new TerraformSlopeCommand(float2.zero, new float2(100f, 0f), float.NaN, TerraformContext.Game).Validate(), Is.Not.Null);
        }
    }
}
