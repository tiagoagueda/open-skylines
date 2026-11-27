using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Urban heat island (issue #116): what warms and cools the city, the weather's part, determinism.</summary>
    public class HeatIslandTests
    {
        // A 2000 m square map with 8 m terrain cells, its minimum corner at the origin.
        static NumberLayerSet Set() => new NumberLayerSet(0f, 0f, 2000f, 2000f, 8f);

        /// <summary>A dense downtown from 800 to 1200 m each way: 30 m blocks of four storeys every 40 m, streets between.</summary>
        static void Downtown(List<HeatIsland.Surface> surfaces, List<HeatIsland.Floors> floors)
        {
            for (int j = 0; j < 10; j++)
            {
                for (int i = 0; i < 10; i++)
                {
                    float x = 820f + i * 40f, z = 820f + j * 40f;
                    surfaces.Add(new HeatIsland.Surface(x, z, 0f, 1f, 15f, 15f, 1f));
                    floors.Add(new HeatIsland.Floors(x, z, 30f * 30f * 4f));
                }
            }

            for (int k = 0; k <= 10; k++)
            {
                float c = 800f + k * 40f;
                surfaces.Add(HeatIsland.Surface.Strip(800f, c, 1200f, c, 5f));
                surfaces.Add(HeatIsland.Surface.Strip(c, 800f, c, 1200f, 5f));
            }
        }

        static NumberLayer Build(NumberLayerSet set, System.Func<float, float, bool> isWater = null)
        {
            var surfaces = new List<HeatIsland.Surface>();
            var floors = new List<HeatIsland.Floors>();
            Downtown(surfaces, floors);
            NumberLayer heat = HeatIsland.Layer(set);
            HeatIsland.Rebuild(heat, GreenCover.TreeCover(set), GreenCover.GreenSpace(set), isWater, surfaces, floors);
            return heat;
        }

        [Test]
        public void LayerHasTheDocumentedNameSizeAndRange()
        {
            NumberLayerSet set = Set();
            NumberLayer heat = HeatIsland.Layer(set);
            Assert.That(heat.Name, Is.EqualTo("heat-island"));
            Assert.That(heat.CellSize, Is.EqualTo(32f));
            Assert.That(heat.Kind, Is.EqualTo(NumberLayerKind.Derived));
            Assert.That(heat.Min, Is.EqualTo(0f));
            Assert.That(heat.Max, Is.EqualTo(HeatIsland.MaxDegrees));
            Assert.That(HeatIsland.Layer(set), Is.SameAs(heat));
        }

        [Test]
        public void AnEmptyMapHasNoIsland()
        {
            NumberLayerSet set = Set();
            NumberLayer heat = HeatIsland.Layer(set);
            HeatIsland.Rebuild(heat, null, null, (x, z) => false, null, null);
            Assert.That(heat.IsEmpty);
        }

        [Test]
        public void ADenseCentreIsSeveralDegreesWarmerAndTheCountryIsNot()
        {
            NumberLayer heat = Build(Set());
            float centre = heat.Sample(1000f, 1000f);
            Assert.That(centre, Is.InRange(4f, 9f), "a dense, treeless downtown on a still, clear day");
            Assert.That(heat.Sample(860f, 1000f), Is.LessThan(centre + 0.5f));
            Assert.That(heat.Sample(1700f, 1700f), Is.EqualTo(0f), "open country far off");
            Assert.That(heat.Sample(1260f, 1000f), Is.GreaterThan(0f).And.LessThan(centre), "the edge of town: the neighbourhood's heat reaches it, less");
        }

        [Test]
        public void TreesAndParksCool()
        {
            float bare = Build(Set()).Sample(1000f, 1000f);

            NumberLayerSet set = Set();
            GreenCover.TreeCover(set).Fill((x, z) => 0.5f);
            GreenCover.GreenSpace(set).Fill((x, z) => 0.7f);
            float leafy = Build(set).Sample(1000f, 1000f);
            Assert.That(leafy, Is.LessThan(bare - 1.5f), "half the ground under canopy, more of it green");
            Assert.That(leafy, Is.GreaterThanOrEqualTo(0f));
        }

        [Test]
        public void WaterNearbyCoolsAndWaterItselfStaysCool()
        {
            float dry = Build(Set()).Sample(1180f, 1000f);
            NumberLayer wet = Build(Set(), (x, z) => x > 1240f);
            Assert.That(wet.Sample(1180f, 1000f), Is.LessThan(dry), "a quay by a river");
            Assert.That(wet.Sample(1400f, 1000f), Is.EqualTo(0f), "the river itself");
        }

        [Test]
        public void ARoadStripSealsItsShareOfTheCells()
        {
            NumberLayerSet set = Set();
            NumberLayer layer = new NumberLayer("t", NumberLayerKind.Derived, 0f, 0f, 2000f, 2000f, 8f, 2, 0f, 0f, 1f);
            // 10 m wide, along a row of cell centres (z = 512 is cell row 16).
            HeatIsland.Stamp(layer, HeatIsland.Surface.Strip(200f, 512f, 600f, 512f, 5f));
            layer.Flush();
            Assert.That(layer.Get(12, 16), Is.EqualTo(2f / 8f).Within(1e-6), "two of eight rows of sample points 4 m apart");
            Assert.That(layer.Get(12, 18), Is.EqualTo(0f));
            Assert.That(HeatIsland.Layer(set).IsEmpty);
        }

        [Test]
        public void WeatherScalesTheIsland()
        {
            Assert.That(HeatIsland.WeatherFactor(0f, 1f, false), Is.EqualTo(1f), "still and clear");
            Assert.That(HeatIsland.WeatherFactor(1f, 1f, false), Is.EqualTo(0.4f).Within(1e-6), "overcast");
            Assert.That(HeatIsland.WeatherFactor(0f, 12f, false), Is.EqualTo(0.2f).Within(1e-6), "a gale mixes it away");
            Assert.That(HeatIsland.WeatherFactor(1f, 15f, true), Is.EqualTo(0.1f).Within(1e-6), "never quite none");

            NumberLayer heat = Build(Set());
            Assert.That(HeatIsland.DegreesAt(heat, 1000f, 1000f, 0.5f), Is.EqualTo(heat.Sample(1000f, 1000f) * 0.5f).Within(1e-6));
            Assert.That(HeatIsland.DegreesAt(null, 1000f, 1000f, 1f), Is.EqualTo(0f));

            var w = new WeatherState { Temperature = 31f };
            Assert.That(HeatIsland.Warmer(w, 3f).Temperature, Is.EqualTo(34f));
            Assert.That(WeatherEffects.HeatColdMortalityPercent(HeatIsland.Warmer(w, 3f)), Is.GreaterThan(WeatherEffects.HeatColdMortalityPercent(w)),
                "a heat wave kills more in the island");
        }

        [Test]
        public void HomesFeelTheMeanWhereTheyAre()
        {
            NumberLayer heat = Build(Set());
            var homes = new List<HeatIsland.Floors>
            {
                new HeatIsland.Floors(1000f, 1000f, 30f),
                new HeatIsland.Floors(1700f, 1700f, 10f),
            };
            Assert.That(HeatIsland.MeanAtHomes(heat, homes), Is.EqualTo(heat.Sample(1000f, 1000f) * 0.75f).Within(1e-4));
            Assert.That(HeatIsland.MeanAtHomes(heat, new List<HeatIsland.Floors>()), Is.EqualTo(0f));
        }

        [Test]
        public void RebuildIsRepeatableAndOrderFree()
        {
            var surfaces = new List<HeatIsland.Surface>();
            var floors = new List<HeatIsland.Floors>();
            Downtown(surfaces, floors);
            byte[] first = Bytes(surfaces, floors);
            surfaces.Reverse();
            floors.Reverse();
            Assert.That(Bytes(surfaces, floors), Is.EqualTo(first));
        }

        static byte[] Bytes(List<HeatIsland.Surface> surfaces, List<HeatIsland.Floors> floors)
        {
            NumberLayerSet set = Set();
            GreenCover.TreeCover(set).Fill((x, z) => x < 1000f ? 0.3f : 0f);
            NumberLayer heat = HeatIsland.Layer(set);
            HeatIsland.Rebuild(heat, GreenCover.TreeCover(set), GreenCover.GreenSpace(set), (x, z) => z < 300f, surfaces, floors);
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            heat.Write(w);
            w.Flush();
            return ms.ToArray();
        }
    }
}
