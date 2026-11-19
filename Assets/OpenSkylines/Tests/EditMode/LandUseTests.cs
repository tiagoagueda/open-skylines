using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class LandUseTests
    {
        static MapDefinition Map()
        {
            MapDefinition d = MapDefinition.Create(4000f, 2000f, 8f);
            d.CentreLatitude = 38.7;
            d.CentreLongitude = -9.1;
            return d;
        }

        static string Square(MapDefinition d, float2 centre, float half, string tags)
        {
            var corners = new[] { centre + new float2(-half, -half), centre + new float2(half, -half), centre + new float2(half, half), centre + new float2(-half, half), centre + new float2(-half, -half) };
            var text = "<way id=\"1\">";
            foreach (float2 p in corners)
            {
                double lat = d.CentreLatitude + p.y / GeoElevationSource.MetresPerDegree;
                double lon = d.CentreLongitude + p.x / (GeoElevationSource.MetresPerDegree * Math.Cos(lat * Math.PI / 180.0));
                text += $"<nd lat=\"{lat.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}\" lon=\"{lon.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}\"/>";
            }

            return text + tags + "</way>";
        }

        static LandUseFeatures Load(MapDefinition d, string body)
        {
            string path = Path.Combine(Path.GetTempPath(), "os_landuse_" + Guid.NewGuid().ToString("N") + ".osm");
            File.WriteAllText(path, "<?xml version=\"1.0\"?><osm>" + body + "</osm>");
            try { return LandUseFeatures.LoadOsm(path, d); }
            finally { File.Delete(path); }
        }

        [Test]
        public void ClassifiesOsmTags()
        {
            Assert.That(LandUseFeatures.Classify(new Dictionary<string, string> { { "landuse", "residential" } }), Is.EqualTo(LandUse.Residential));
            Assert.That(LandUseFeatures.Classify(new Dictionary<string, string> { { "landuse", "landfill" } }), Is.EqualTo(LandUse.IndustrialHeavy));
            Assert.That(LandUseFeatures.Classify(new Dictionary<string, string> { { "natural", "wood" } }), Is.EqualTo(LandUse.Natural));
            Assert.That(LandUseFeatures.Classify(new Dictionary<string, string> { { "leisure", "park" } }), Is.EqualTo(LandUse.Park));
            Assert.That(LandUseFeatures.Classify(new Dictionary<string, string> { { "boundary", "protected_area" }, { "landuse", "forest" } }), Is.EqualTo(LandUse.Protected));
            Assert.That(LandUseFeatures.Classify(new Dictionary<string, string> { { "highway", "primary" } }), Is.Null);
        }

        [Test]
        public void SmallerAreasWinAndProtectedAreasWinOverAll()
        {
            MapDefinition d = Map();
            LandUseFeatures features = Load(d,
                Square(d, float2.zero, 600f, "<tag k=\"landuse\" v=\"residential\"/>") +
                Square(d, float2.zero, 100f, "<tag k=\"leisure\" v=\"park\"/>") +
                Square(d, new float2(400f, 0f), 150f, "<tag k=\"leisure\" v=\"nature_reserve\"/>"));

            var plan = new CategoryLayer(LandUsePlan.LayerName, d, LandUsePlan.CellFactor, features);
            Assert.That((LandUse)plan.At(new float2(-300f, 0f)), Is.EqualTo(LandUse.Residential));
            Assert.That((LandUse)plan.At(float2.zero), Is.EqualTo(LandUse.Park));
            Assert.That((LandUse)plan.At(new float2(400f, 0f)), Is.EqualTo(LandUse.Protected));
            Assert.That((LandUse)plan.At(new float2(1500f, 800f)), Is.EqualTo(LandUse.Unplanned));
        }

        [Test]
        public void PaintingIsKeptApartAndCanBeUndone()
        {
            var map = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(5f));
            CategoryLayer plan = map.LandUsePlan;
            Assert.That((LandUse)plan.At(float2.zero), Is.EqualTo(LandUse.Unplanned));

            Assert.That(plan.Paint(float2.zero, 50f, (byte)LandUse.IndustrialHeavy), Is.GreaterThan(0));
            Assert.That((LandUse)plan.At(float2.zero), Is.EqualTo(LandUse.IndustrialHeavy));
            Assert.That((LandUse)plan.Original(0, plan.CellsX(0) / 2, plan.CellsZ(0) / 2), Is.EqualTo(LandUse.Unplanned));
            Assert.That(plan.OverrideTileCount, Is.EqualTo(1));

            var stream = new MemoryStream();
            MapStorage.WriteLayerChanges(plan, new BinaryWriter(stream));
            stream.Position = 0;
            var other = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(5f));
            MapStorage.ReadLayerChanges(other, new BinaryReader(stream));
            Assert.That((LandUse)other.LandUsePlan.At(float2.zero), Is.EqualTo(LandUse.IndustrialHeavy));

            plan.Paint(float2.zero, 60f, (byte)LandUse.Unplanned);
            Assert.That((LandUse)plan.At(float2.zero), Is.EqualTo(LandUse.Unplanned));
            Assert.That(LandUsePlan.AllowsPollutingIndustry(LandUse.Protected), Is.False);
        }

        [Test]
        public void ThePlanIsSavedWithTheMap()
        {
            string folder = Path.Combine(Path.GetTempPath(), "os_planmap_" + Guid.NewGuid().ToString("N"));
            try
            {
                MapDefinition d = Map();
                LandUseFeatures features = Load(d, Square(d, float2.zero, 300f, "<tag k=\"landuse\" v=\"industrial\"/>"));
                MapStorage.WriteTiles(folder, "Plan", d, new FlatHeightSource(10f));
                using (var plan = new CategoryLayer(LandUsePlan.LayerName, d, LandUsePlan.CellFactor, features))
                {
                    MapStorage.WriteCategoryLayer(folder, plan, LandUseFeatures.Attribution);
                }

                TerrainMap map = MapStorage.Load(folder, out _);
                Assert.That((LandUse)map.LandUsePlan.At(float2.zero), Is.EqualTo(LandUse.IndustrialLight));
                Assert.That((LandUse)map.LandUsePlan.At(new float2(1000f, 0f)), Is.EqualTo(LandUse.Unplanned));
                // Coarse levels are point samples of the same cells.
                Assert.That((LandUse)map.LandUsePlan.At(new float2(0f, 0f), 3), Is.EqualTo(LandUse.IndustrialLight));
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
    }
}
