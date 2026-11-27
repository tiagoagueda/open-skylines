using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Painting per-cell strata depths and the water table on a map (issue #132), with undo and saving; Unity only.</summary>
    public class GeologyOverridePaintingTests
    {
        static TerrainMap Map() => new TerrainMap(MapDefinition.Create(4096f, 4096f, 8f), new FlatHeightSource(40f));

        [Test]
        public void WaterTablePaintingFeedsTheModelUndoesAndSaves()
        {
            TerrainMap map = Map();
            GeologyModel model = GeologyLayer.ModelFor(map);
            float natural = model.ColumnAt(0f, 0f).WaterTableY;

            CategoryLayer water = GeologyLayer.OverridesFor(map, GeologyEdit.WaterTable);
            Assert.That(water, Is.SameAs(map.Layer(GeologyOverrides.WaterTableLayerName)));
            var stroke = new GeologyStroke();
            int changed = GeologyPainting.PaintCode(water, float2.zero, 150f, GeologyOverrides.WaterTableCode(1f), stroke);
            Assert.That(changed, Is.GreaterThan(0));
            Assert.That(stroke.Count, Is.EqualTo(changed));
            Assert.That(model.ColumnAt(0f, 0f).WaterTableY, Is.EqualTo(39f).Within(1e-3f), "the model reads the layer live");
            Assert.That(model.ColumnAt(1500f, 0f).WaterTableY, Is.Not.EqualTo(39f), "outside the brush");

            // Saved like the land-use plan: only the changed tiles.
            var stream = new MemoryStream();
            MapStorage.WriteLayerChanges(water, new BinaryWriter(stream));
            stream.Position = 0;
            TerrainMap other = Map();
            MapStorage.ReadLayerChanges(other, new BinaryReader(stream));
            Assert.That(GeologyLayer.ModelFor(other).ColumnAt(0f, 0f).WaterTableY, Is.EqualTo(39f).Within(1e-3f));

            Assert.That(GeologyPainting.SetCodes(water, stroke.Before), Is.EqualTo(changed));
            Assert.That(model.ColumnAt(0f, 0f).WaterTableY, Is.EqualTo(natural));
            foreach (var tile in water.Overrides)
            {
                foreach (byte v in tile.Value) Assert.That(v, Is.EqualTo(CategoryLayer.NotOverridden), "undo back to natural clears the overrides");
            }
        }

        [Test]
        public void StrataPaintingThickensTheLayersAndNaturalClearsIt()
        {
            TerrainMap map = Map();
            GeologyModel model = GeologyLayer.ModelFor(map);
            float rock = model.ColumnAt(0f, 0f).DepthToRock();
            CategoryLayer strata = GeologyLayer.OverridesFor(map, GeologyEdit.Strata);

            Assert.That(GeologyPainting.PaintCode(strata, float2.zero, 100f, GeologyOverrides.StrataCode(5f)), Is.GreaterThan(0));
            Assert.That(model.ColumnAt(0f, 0f).DepthToRock(), Is.GreaterThan(rock));
            Assert.That(GeologyPainting.PaintCode(strata, float2.zero, 100f, GeologyOverrides.StrataCode(5f)), Is.EqualTo(0), "already so");
            Assert.That(GeologyPainting.PaintCode(strata, float2.zero, 100f, 255), Is.EqualTo(0), "255 is not a code");

            Assert.That(GeologyPainting.PaintCode(strata, float2.zero, 100f, GeologyOverrides.Natural), Is.GreaterThan(0));
            Assert.That(model.ColumnAt(0f, 0f).DepthToRock(), Is.EqualTo(rock));
            Assert.That(GeologyLayer.OverridesFor(map, GeologyEdit.Unit), Is.Null);
        }
    }
}
