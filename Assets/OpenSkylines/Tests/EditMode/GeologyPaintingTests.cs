using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Painting the geology layer with undo records (the scenario editor's geology tool), Unity only.</summary>
    public class GeologyPaintingTests
    {
        static CategoryLayer Layer(byte value = (byte)GeologyUnit.Chalk) =>
            new CategoryLayer(GeologyLayer.LayerName, MapDefinition.Create(4000f, 2000f, 8f), GeologyLayer.CellFactor, new UniformCategorySource(value));

        [Test]
        public void PaintingRecordsWhatChangedAndUndoPutsItBack()
        {
            using CategoryLayer layer = Layer();
            var stroke = new GeologyStroke();
            int changed = GeologyPainting.Paint(layer, float2.zero, 200f, GeologyUnit.Granite, stroke);
            Assert.That(changed, Is.GreaterThan(0));
            Assert.That(stroke.Count, Is.EqualTo(changed));
            Assert.That((GeologyUnit)layer.At(float2.zero), Is.EqualTo(GeologyUnit.Granite));
            Assert.That((GeologyUnit)layer.At(new float2(600f, 0f)), Is.EqualTo(GeologyUnit.Chalk), "outside the brush");

            // A second dab of the same stroke over the first: the first value is kept.
            var second = new GeologyStroke();
            GeologyPainting.Paint(layer, new float2(100f, 0f), 200f, GeologyUnit.Volcanic, second);
            stroke.Merge(second);
            foreach (GeologyCell c in stroke.Before) Assert.That(c.Unit, Is.EqualTo(GeologyUnit.Chalk));

            Assert.That(GeologyPainting.Set(layer, stroke.Before), Is.GreaterThan(0));
            Assert.That((GeologyUnit)layer.At(float2.zero), Is.EqualTo(GeologyUnit.Chalk));
            Assert.That((GeologyUnit)layer.At(new float2(100f, 0f)), Is.EqualTo(GeologyUnit.Chalk));
            foreach (KeyValuePair<int2, byte[]> tile in layer.Overrides)
            {
                foreach (byte v in tile.Value) Assert.That(v, Is.EqualTo(CategoryLayer.NotOverridden), "undo back to the map clears the overrides");
            }
        }

        [Test]
        public void PaintingTheSameUnitChangesNothing()
        {
            using CategoryLayer layer = Layer();
            var stroke = new GeologyStroke();
            Assert.That(GeologyPainting.Paint(layer, float2.zero, 300f, GeologyUnit.Chalk, stroke), Is.EqualTo(0));
            Assert.That(stroke.Count, Is.EqualTo(0));
            Assert.That(GeologyPainting.Paint(layer, float2.zero, 300f, GeologyUnit.Unknown, stroke), Is.EqualTo(0), "no data is not paintable");
        }

        [Test]
        public void NoDataIsPutBackOnlyWhereTheMapHasIt()
        {
            using CategoryLayer layer = Layer(0);
            var stroke = new GeologyStroke();
            Assert.That(GeologyPainting.Paint(layer, float2.zero, 100f, GeologyUnit.Alluvium, stroke), Is.GreaterThan(0));
            Assert.That(GeologyPainting.Set(layer, stroke.Before), Is.EqualTo(stroke.Count));
            Assert.That(layer.At(float2.zero), Is.EqualTo(0));

            using CategoryLayer chalk = Layer();
            Assert.That(GeologyPainting.Set(chalk, new[] { new GeologyCell(1, 1, GeologyUnit.Unknown) }), Is.EqualTo(0));
            Assert.That(GeologyPainting.Set(chalk, new[] { new GeologyCell(-1, 1, GeologyUnit.Granite), new GeologyCell(1, 100000, GeologyUnit.Granite) }), Is.EqualTo(0));
        }
    }
}
