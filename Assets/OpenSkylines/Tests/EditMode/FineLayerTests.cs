using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Layers finer than the terrain, stored sparsely (issue #107): the signed
    /// cell factor, sparse tiles, the map file and saved changes (Unity).
    /// </summary>
    public class FineLayerTests
    {
        const string Name = "test-fine";
        const byte Background = 3;

        static MapDefinition Definition() => MapDefinition.Create(4000f, 2000f, 8f);

        static CategoryLayer FineLayer(MapDefinition d) => new CategoryLayer(Name, d, -4, new UniformCategorySource(Background));

        [Test]
        public void TheCellFactorIsASignedPowerOfTwo()
        {
            Assert.That(LayerGrid.IsValidFactor(1), Is.True);
            Assert.That(LayerGrid.IsValidFactor(8), Is.True);
            Assert.That(LayerGrid.IsValidFactor(-2), Is.True);
            Assert.That(LayerGrid.IsValidFactor(-8), Is.True);
            Assert.That(LayerGrid.IsValidFactor(0), Is.False);
            Assert.That(LayerGrid.IsValidFactor(-1), Is.False, "1 is the terrain's own cell");
            Assert.That(LayerGrid.IsValidFactor(3), Is.False);
            Assert.That(LayerGrid.IsValidFactor(-6), Is.False);

            Assert.That(LayerGrid.FactorFor(8f, 2f), Is.EqualTo(-4));
            Assert.That(LayerGrid.FactorFor(8f, 64f), Is.EqualTo(8));
            Assert.That(LayerGrid.FactorFor(8f, 8f), Is.EqualTo(1));
            Assert.That(LayerGrid.FactorFor(8f, 0.25f), Is.EqualTo(-8), "never finer than 1 m");

            var grid = new LayerGrid(Definition(), -4);
            Assert.That(grid.CellSize, Is.EqualTo(2f));
            Assert.That(grid.CellShift, Is.EqualTo(-2));
            Assert.That(grid.IsFine, Is.True);
            Assert.That(grid.CellsX(0), Is.EqualTo(2001));
            Assert.That(grid.CellsZ(0), Is.EqualTo(1001));
            Assert.That(grid.TilesX(grid.LevelCount - 1), Is.EqualTo(1));
            Assert.That(grid.TilesZ(grid.LevelCount - 1), Is.EqualTo(1));
            Assert.That(new LayerGrid(Definition(), 8).CellShift, Is.EqualTo(3));
            Assert.That(LayerGrid.FactorOfShift(-2), Is.EqualTo(-4));
            Assert.That(LayerGrid.FactorOfShift(0), Is.EqualTo(1));
            Assert.That(LayerGrid.FactorOfShift(3), Is.EqualTo(8));

            Assert.Throws<ArgumentException>(() => new LayerGrid(Definition(), 3));
            Assert.Throws<ArgumentException>(() => new LayerGrid(Definition(), -16), "0.5 m is finer than 1 m");
        }

        [Test]
        public void CoarseLayersKeepTheirCells()
        {
            // The grid must not move existing layers' cells (saves key them by tile).
            var layer = new CategoryLayer("coarse", Definition(), 2, null);
            Assert.That(layer.CellSize, Is.EqualTo(16f));
            Assert.That(layer.CellsX(0), Is.EqualTo(251));
            Assert.That(layer.CellsZ(0), Is.EqualTo(126));
            Assert.That(layer.LevelCount, Is.EqualTo(1));
        }

        [Test]
        public void AFineLayerHoldsTilesOnlyWhereItWasChanged()
        {
            using CategoryLayer layer = FineLayer(Definition());
            Assert.That(layer.IsSparse, Is.True);
            Assert.That(layer.Background, Is.EqualTo(Background));
            Assert.That(layer.TilesWithContent(0), Is.Empty);
            Assert.That(layer.At(float2.zero), Is.EqualTo(Background));

            int changed = layer.Paint(new float2(100f, 50f), 3f, 9);
            Assert.That(changed, Is.GreaterThan(4).And.LessThan(20), "a 3 m circle on 2 m cells");
            Assert.That(layer.At(new float2(100f, 50f)), Is.EqualTo(9));
            Assert.That(layer.At(new float2(106f, 50f)), Is.EqualTo(Background), "6 m away is outside, which an 8 m cell could not tell");
            Assert.That(layer.OverrideTileCount, Is.EqualTo(1));
            Assert.That(layer.TilesWithContent(0).Count, Is.EqualTo(1));
            for (int level = 1; level < layer.LevelCount; level++)
            {
                Assert.That(layer.TilesWithContent(level).Count, Is.GreaterThanOrEqualTo(1));
            }
        }

        [Test]
        public void AFineLayerIsWrittenSparselyIntoTheMapFileAndReadBack()
        {
            string folder = Path.Combine(Path.GetTempPath(), "os_finelayer_" + Guid.NewGuid().ToString("N"));
            try
            {
                MapDefinition d = Definition();
                var map = new TerrainMap(d, new FlatHeightSource(10f));
                CategoryLayer layer = FineLayer(d);
                map.AddLayer(layer);
                layer.Paint(new float2(-1500f, 700f), 5f, 7);
                layer.Paint(new float2(1200f, -600f), 3f, 8);

                MapStorage.WriteEdited(folder, map, "Fine", null);

                string level0 = Path.Combine(folder, MapStorage.LayersFolder, Name, "L0");
                Assert.That(Directory.GetFiles(level0, "*.bin").Length, Is.EqualTo(2), "only the two tiles that hold something");

                TerrainMap loaded = MapStorage.Load(folder, out _);
                CategoryLayer read = loaded.Layer(Name);
                Assert.That(read, Is.Not.Null);
                Assert.That(read.CellFactor, Is.EqualTo(-4));
                Assert.That(read.IsSparse, Is.True);
                Assert.That(read.Background, Is.EqualTo(Background));
                Assert.That(read.At(new float2(-1500f, 700f)), Is.EqualTo(7));
                Assert.That(read.At(new float2(1200f, -600f)), Is.EqualTo(8));
                Assert.That(read.At(new float2(1206f, -600f)), Is.EqualTo(Background));
                Assert.That(read.At(float2.zero), Is.EqualTo(Background));
                Assert.That(read.OverrideTileCount, Is.EqualTo(0), "baked into the map's originals");
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void AFineLayersChangesAreSaved()
        {
            MapDefinition d = Definition();
            var map = new TerrainMap(d, new FlatHeightSource(10f));
            CategoryLayer layer = FineLayer(d);
            map.AddLayer(layer);
            layer.Paint(new float2(10f, 10f), 2f, 5);

            var stream = new MemoryStream();
            MapStorage.WriteLayerChanges(layer, new BinaryWriter(stream));
            stream.Position = 0;
            var other = new TerrainMap(d, new FlatHeightSource(10f));
            other.AddLayer(FineLayer(d));
            MapStorage.ReadLayerChanges(other, new BinaryReader(stream));
            Assert.That(other.Layer(Name).At(new float2(10f, 10f)), Is.EqualTo(5));
            Assert.That(other.Layer(Name).At(new float2(16f, 10f)), Is.EqualTo(Background));
        }
    }
}
