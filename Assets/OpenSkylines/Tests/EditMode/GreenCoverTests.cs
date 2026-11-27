using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Tree cover and green space (issue #115): land cover, tree canopies, green props, headings, determinism.</summary>
    public class GreenCoverTests
    {
        // A 1000 m square map with 8 m cells, its minimum corner at the origin.
        static NumberLayerSet Set() => new NumberLayerSet(0f, 0f, 1000f, 1000f, 8f);

        const byte Residential = 1, Natural = 6, Park = 8;

        static AssetDefinition Prop(string id, double width, double depth, string icon = "") =>
            new AssetDefinition { Id = id, Type = BuildingType.Prop, WidthMetres = width, DepthMetres = depth, Icon = icon };

        static GreenCover.Source Tree(float x, float z, float crown = 10f) =>
            GreenCover.SourceOf(Prop("tree-plane", crown, crown, "trees"), x, z, 0f).Value;

        [Test]
        public void LayersHaveTheDocumentedNamesSizesAndRange()
        {
            NumberLayerSet set = Set();
            NumberLayer trees = GreenCover.TreeCover(set);
            NumberLayer green = GreenCover.GreenSpace(set);
            Assert.That(trees.Name, Is.EqualTo("tree-cover"));
            Assert.That(green.Name, Is.EqualTo("green-space"));
            Assert.That(trees.CellSize, Is.EqualTo(8f));
            Assert.That(green.CellSize, Is.EqualTo(16f));
            Assert.That(trees.Kind, Is.EqualTo(NumberLayerKind.Derived));
            Assert.That(trees.Min, Is.EqualTo(0f));
            Assert.That(trees.Max, Is.EqualTo(1f));
            Assert.That(GreenCover.TreeCover(set), Is.SameAs(trees), "asked again with the same settings");
        }

        [Test]
        public void TreesAndGreenPropsAreRecognised()
        {
            Assert.That(GreenCover.IsTree(Prop("tree-lime", 8, 8)));
            Assert.That(GreenCover.IsTree(Prop("tree-fan-palm", 4, 4)));
            Assert.That(GreenCover.IsTree(Prop("cedar", 6, 6, "trees")));
            Assert.That(GreenCover.IsTree(Prop("park-bench", 2, 1)), Is.False);
            Assert.That(GreenCover.IsTree(new AssetDefinition { Id = "tree-house", Type = BuildingType.Residential }), Is.False, "only props");
            Assert.That(GreenCover.GreenShareOf(Prop("allotments", 36, 55)), Is.EqualTo(1f));
            Assert.That(GreenCover.GreenShareOf(Prop("football-pitch", 111, 74)), Is.EqualTo(1f));
            Assert.That(GreenCover.GreenShareOf(Prop("hedge", 4, 0.8)), Is.EqualTo(1f));
            Assert.That(GreenCover.GreenShareOf(Prop("tennis-court", 36, 18)), Is.EqualTo(0f));
            Assert.That(GreenCover.GreenShareOf(Prop("tree-lime", 8, 8)), Is.EqualTo(0f), "trees count as canopy, not as a green prop");
            Assert.That(GreenCover.SourceOf(Prop("litter-bin", 0.5, 0.5), 0, 0, 0), Is.Null);
        }

        [Test]
        public void EmptyCityHasNoCover()
        {
            NumberLayerSet set = Set();
            NumberLayer trees = GreenCover.TreeCover(set), green = GreenCover.GreenSpace(set);
            GreenCover.Rebuild(trees, green, (x, z) => Residential, new List<GreenCover.Source>());
            Assert.That(trees.IsEmpty);
            Assert.That(green.IsEmpty);
        }

        [Test]
        public void LandCoverSetsTheBackground()
        {
            NumberLayerSet set = Set();
            NumberLayer trees = GreenCover.TreeCover(set), green = GreenCover.GreenSpace(set);
            // Woods in the west half, a park in the north-east, houses elsewhere.
            GreenCover.Rebuild(trees, green, (x, z) => x < 500f ? Natural : z > 700f ? Park : Residential, null);
            Assert.That(trees.Sample(200f, 200f), Is.EqualTo(GreenCover.LandTreeCover(Natural)).Within(1e-6));
            Assert.That(green.Sample(200f, 200f), Is.EqualTo(GreenCover.LandGreenSpace(Natural)).Within(1e-6));
            Assert.That(trees.Sample(800f, 850f), Is.EqualTo(GreenCover.LandTreeCover(Park)).Within(1e-6));
            Assert.That(green.Sample(800f, 850f), Is.EqualTo(GreenCover.LandGreenSpace(Park)).Within(1e-6));
            Assert.That(trees.Sample(800f, 200f), Is.EqualTo(0f));
            Assert.That(green.Sample(800f, 200f), Is.EqualTo(0f));
        }

        [Test]
        public void ATreeCoversAboutItsCrown()
        {
            NumberLayerSet set = Set();
            NumberLayer trees = GreenCover.TreeCover(set), green = GreenCover.GreenSpace(set);
            GreenCover.Rebuild(trees, green, (x, z) => Residential, new[] { Tree(504f, 504f, 10f) });
            double total = 0;
            for (int j = 0; j < trees.CellsZ; j++)
            {
                for (int i = 0; i < trees.CellsX; i++) total += trees.Get(i, j);
            }

            double crown = System.Math.PI * 5 * 5 / (8 * 8);
            Assert.That(total, Is.EqualTo(crown).Within(0.25), "the canopy's area, in cells");
            Assert.That(trees.Nearest(504f, 504f), Is.EqualTo(1f).Within(1e-6), "under the crown's middle");
            Assert.That(trees.Nearest(540f, 504f), Is.EqualTo(0f), "well away");
            Assert.That(green.Mean(new LayerArea(480f, 480f, 528f, 528f)), Is.GreaterThan(0f), "canopy is green too");
        }

        [Test]
        public void OverlappingCrownsNeverPassTheWholeCell()
        {
            NumberLayerSet set = Set();
            NumberLayer trees = GreenCover.TreeCover(set), green = GreenCover.GreenSpace(set);
            var sources = new List<GreenCover.Source>();
            for (int k = 0; k < 5; k++) sources.Add(Tree(504f, 504f, 12f));
            GreenCover.Rebuild(trees, green, (x, z) => Natural, sources);
            trees.Range(out float low, out float high);
            Assert.That(high, Is.LessThanOrEqualTo(1f));
            green.Range(out low, out high);
            Assert.That(high, Is.LessThanOrEqualTo(1f));
        }

        [Test]
        public void AGreenPropFollowsItsHeading()
        {
            AssetDefinition strip = Prop("lawn-strip", 80, 8);
            NumberLayerSet set = Set();
            NumberLayer trees = GreenCover.TreeCover(set), green = GreenCover.GreenSpace(set);
            // Long side east-west at heading 0 (width along X)...
            GreenCover.Rebuild(trees, green, null, new[] { GreenCover.SourceOf(strip, 504f, 504f, 0f).Value });
            Assert.That(green.Nearest(536f, 504f), Is.GreaterThan(0f));
            Assert.That(green.Nearest(504f, 536f), Is.EqualTo(0f));
            Assert.That(trees.IsEmpty, "a lawn is not a tree");

            // ...north-south when turned a quarter.
            GreenCover.Rebuild(trees, green, null, new[] { GreenCover.SourceOf(strip, 504f, 504f, 90f).Value });
            Assert.That(green.Nearest(536f, 504f), Is.EqualTo(0f));
            Assert.That(green.Nearest(504f, 536f), Is.GreaterThan(0f));
        }

        [Test]
        public void SineAndCosineMatchTheLibrary()
        {
            for (float d = -720f; d <= 720f; d += 7.3f)
            {
                GreenCover.SinCosDegrees(d, out float s, out float c);
                double r = d * System.Math.PI / 180.0;
                Assert.That(s, Is.EqualTo(System.Math.Sin(r)).Within(1e-5), $"sin {d}");
                Assert.That(c, Is.EqualTo(System.Math.Cos(r)).Within(1e-5), $"cos {d}");
            }
        }

        [Test]
        public void RebuildIsRepeatableBitForBit()
        {
            var sources = new List<GreenCover.Source>();
            for (int k = 0; k < 40; k++)
            {
                sources.Add(GreenCover.SourceOf(Prop("tree-oak", 6 + k % 5, 7 + k % 3, "trees"), 100f + k * 17.3f, 300f + (k * 31) % 200, k * 33.7f).Value);
            }

            sources.Add(GreenCover.SourceOf(Prop("allotments", 36.8, 55.3), 700f, 700f, 12.5f).Value);
            byte[] first = Build(sources), second = Build(sources);
            Assert.That(second, Is.EqualTo(first));
        }

        static byte[] Build(IReadOnlyList<GreenCover.Source> sources)
        {
            NumberLayerSet set = Set();
            NumberLayer trees = GreenCover.TreeCover(set), green = GreenCover.GreenSpace(set);
            GreenCover.Rebuild(trees, green, (x, z) => x < 200f ? Park : Residential, sources);
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            trees.Write(w);
            green.Write(w);
            w.Flush();
            return ms.ToArray();
        }
    }
}
