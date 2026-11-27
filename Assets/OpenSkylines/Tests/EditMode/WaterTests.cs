using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class WaterTests
    {
        /// <summary>Ground that falls 1 m per 100 m towards +X, 50 m high at the centre.</summary>
        sealed class Slope : IElevation
        {
            public float HeightAt(in MapDefinition map, float2 xz) => 50f - xz.x * 0.01f;
        }

        static MapDefinition Map()
        {
            MapDefinition d = MapDefinition.Create(4000f, 2000f, 8f);
            d.CentreLatitude = 38.7;
            d.CentreLongitude = -9.1;
            return d;
        }

        static string Osm(string body) =>
            "<?xml version=\"1.0\"?><osm version=\"0.6\">" + body + "</osm>";

        /// <summary>A way from (x0, z0) to (x1, z1) in map metres, written as OSM lon/lat.</summary>
        static string Way(MapDefinition d, string tags, params float2[] points)
        {
            var text = "<way id=\"1\">";
            foreach (float2 p in points)
            {
                double lat = d.CentreLatitude + p.y / GeoElevationSource.MetresPerDegree;
                double lon = d.CentreLongitude + p.x / (GeoElevationSource.MetresPerDegree * Math.Cos(lat * Math.PI / 180.0));
                text += $"<nd lat=\"{lat.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}\" lon=\"{lon.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}\"/>";
            }

            return text + tags + "</way>";
        }

        static WaterFeatures Load(MapDefinition d, string osm)
        {
            string path = Path.Combine(Path.GetTempPath(), "os_water_" + Guid.NewGuid().ToString("N") + ".osm");
            File.WriteAllText(path, osm);
            try
            {
                WaterFeatures features = WaterFeatures.LoadOsm(path, d);
                features.ComputeLevels(new Slope(), d);
                return features;
            }
            finally
            {
                File.Delete(path);
            }
        }

        static (float ground, float surface) At(WaterFeatures features, float2 p)
        {
            var lines = new List<WaterLine>();
            var areas = new List<WaterArea>();
            features.Gather(new float4(p - 1f, p + 1f), lines, areas);
            float ground = new Slope().HeightAt(default, p);
            WaterFeatures.Evaluate(p, ref ground, out float surface, lines, areas);
            return (ground, surface);
        }

        [Test]
        public void RiverIsCarvedAtItsRealWidthAndFlowsDownhill()
        {
            MapDefinition d = Map();
            WaterFeatures features = Load(d, Osm(Way(d, "<tag k=\"waterway\" v=\"river\"/><tag k=\"width\" v=\"30\"/>",
                new float2(-1500f, 0f), new float2(1500f, 0f))));

            Assert.That(features.Lines.Count, Is.EqualTo(1));
            Assert.That(features.Lines[0].Width, Is.EqualTo(30f));

            (float ground, float surface) middle = At(features, new float2(0f, 0f));
            Assert.That(float.IsNaN(middle.surface), Is.False, "the river centre is wet");
            Assert.That(middle.ground, Is.LessThan(middle.surface - 1f), "the bed is below the water");

            // 14 m from the centre is inside a 30 m river; 16 m is the bank.
            Assert.That(float.IsNaN(At(features, new float2(0f, 14f)).surface), Is.False);
            Assert.That(float.IsNaN(At(features, new float2(0f, 16f)).surface), Is.True);
            Assert.That(float.IsNaN(At(features, new float2(0f, 300f)).surface), Is.True);

            // Downstream (+X, downhill) the water is lower.
            Assert.That(At(features, new float2(1000f, 0f)).surface, Is.LessThan(At(features, new float2(-1000f, 0f)).surface));
        }

        [Test]
        public void ARiverDrawnUphillStaysFlatRatherThanClimbing()
        {
            MapDefinition d = Map();
            // OSM direction is the flow direction; drawn against the slope, the level may not rise.
            WaterFeatures features = Load(d, Osm(Way(d, "<tag k=\"waterway\" v=\"stream\"/>",
                new float2(1500f, 0f), new float2(-1500f, 0f))));
            float[] surface = features.Lines[0].Surface;
            for (int i = 1; i < surface.Length; i++)
            {
                Assert.That(surface[i], Is.LessThanOrEqualTo(surface[i - 1]));
            }
        }

        [Test]
        public void LakeIsFlatAndUndergroundWaterIsIgnored()
        {
            MapDefinition d = Map();
            string lake = Way(d, "<tag k=\"natural\" v=\"water\"/><tag k=\"water\" v=\"reservoir\"/>",
                new float2(-100f, -100f), new float2(100f, -100f), new float2(100f, 100f), new float2(-100f, 100f), new float2(-100f, -100f));
            string culvert = Way(d, "<tag k=\"waterway\" v=\"stream\"/><tag k=\"tunnel\" v=\"culvert\"/>",
                new float2(500f, -500f), new float2(500f, 500f));
            string fountain = Way(d, "<tag k=\"natural\" v=\"water\"/><tag k=\"water\" v=\"fountain\"/>",
                new float2(800f, 0f), new float2(810f, 0f), new float2(810f, 10f), new float2(800f, 0f));
            WaterFeatures features = Load(d, Osm(lake + culvert + fountain));

            Assert.That(features.Areas.Count, Is.EqualTo(1));
            Assert.That(features.Lines.Count, Is.EqualTo(0));

            float west = At(features, new float2(-90f, 0f)).surface;
            float east = At(features, new float2(90f, 0f)).surface;
            Assert.That(west, Is.EqualTo(east), "a lake is level");
            Assert.That(At(features, new float2(0f, 0f)).ground, Is.LessThan(west));
        }

        [Test]
        public void NarrowStreamsAreCarvedButLeftOutOfTheRaster()
        {
            MapDefinition d = Map();
            WaterFeatures features = Load(d, Osm(Way(d, "<tag k=\"waterway\" v=\"stream\"/>",
                new float2(-1500f, 0f), new float2(1500f, 0f))));
            Assert.That(features.Lines[0].Width, Is.LessThan(WaterFeatures.RibbonBelowWidth(8f)));

            (float ground, float surface) centre = At(features, new float2(0f, 0f));
            Assert.That(float.IsNaN(centre.surface), Is.True, "drawn as a ribbon, not wet samples");
            Assert.That(centre.ground, Is.LessThan(features.Lines[0].Surface[features.Lines[0].Surface.Length / 2]));

            // A sample 4 m away, between grid points, is still dipped under the water.
            Assert.That(At(features, new float2(0f, 4f)).ground, Is.LessThan(At(features, new float2(0f, 60f)).ground - 0.5f));
        }

        [Test]
        public void TheTideRisesAndFallsTwiceADayAndSwellsAtSpringTides()
        {
            Tide tide = Tide.WithRange(4f);
            Assert.That(tide.Offset(0.0), Is.EqualTo(2f).Within(1e-3f), "spring high water at hour 0");
            Assert.That(tide.Offset(Tide.LunarPeriodHours / 2), Is.EqualTo(-2f).Within(0.01f), "low water half a period later");
            Assert.That(tide.Offset(Tide.LunarPeriodHours), Is.EqualTo(2f).Within(0.02f));

            // A week later (neaps), high water only reaches about half as high.
            double neapHigh = Math.Round(Tide.SpringNeapPeriodHours / 2 / Tide.LunarPeriodHours) * Tide.LunarPeriodHours;
            Assert.That(tide.Offset(neapHigh), Is.EqualTo(1f).Within(0.1f));
            Assert.That(Tide.None.Offset(5.0), Is.EqualTo(0f));
        }

        [Test]
        public void HarmonicTidesFollowTheMoon()
        {
            var m2 = new Tide { M2Amplitude = 1f };
            Assert.That(m2.IsHarmonic, Is.True);
            Assert.That(m2.MaxRise, Is.EqualTo(1f));

            // Find a high water, then check it comes back one M2 period later and is low half way.
            double start = 24.0 * 365 * 56; // some time in 2026
            double best = start;
            for (double t = start; t < start + 13; t += 0.01)
                if (m2.Offset(t) > m2.Offset(best)) best = t;
            Assert.That(m2.Offset(best), Is.EqualTo(1f).Within(0.01f));
            Assert.That(m2.Offset(best + 12.4206), Is.EqualTo(1f).Within(0.01f));
            Assert.That(m2.Offset(best + 6.2103), Is.EqualTo(-1f).Within(0.01f));

            // M2 plus S2: springs and neaps about a week apart.
            var both = new Tide { M2Amplitude = 1f, S2Amplitude = 0.4f };
            float maxDay(double t0) { float m = 0f; for (double t = t0; t < t0 + 25; t += 0.05) m = System.Math.Max(m, both.Offset(t)); return m; }
            float a = maxDay(start), b = maxDay(start + 24 * 7.4);
            Assert.That(System.Math.Abs(a - b), Is.GreaterThan(0.4f), "spring and neap high waters differ by about 2 x S2");
        }

        [Test]
        public void TheShippedTableKnowsLisbonAndNotTheSahara()
        {
            TideTable table = TideTable.Shipped;
            Assert.That(table, Is.Not.Null);
            Assert.That(table.Count, Is.GreaterThan(10_000));

            Assert.That(table.TryGet(38.72, -9.14, 150, out Tide lisbon, out _), Is.True);
            Assert.That(lisbon.M2Amplitude, Is.InRange(0.7f, 1.4f));
            Assert.That(lisbon.TypicalSpringRange, Is.InRange(2f, 4.5f));

            Assert.That(table.TryGet(23.0, 10.0, 150, out _, out _), Is.False, "the middle of the Sahara has no tide");
        }

        /// <summary>Sea in the west (x below -1000), a low marsh beside it, and a low hollow behind a ridge.</summary>
        sealed class Coast : IElevation
        {
            public float HeightAt(in MapDefinition map, float2 p)
            {
                if (p.x < -1000f) return -5f;               // sea
                if (p.x < -500f) return 1f;                 // marsh, open to the sea, below high water
                if (p.x < -300f) return 10f;                // ridge
                if (p.x < 0f) return 0.8f;                  // hollow behind the ridge, also below high water
                return 15f;
            }
        }

        [Test]
        public void HighWaterFloodsLowLandOpenToTheSeaButNotHollowsBehindRidges()
        {
            MapDefinition d = Map();
            d.Tide = Tide.WithRange(3f);
            TidalMask mask = TidalMask.Build(new Coast(), d);
            Assert.That(mask.Reaches(new float2(-1500f, 0f)), Is.True);
            Assert.That(mask.Reaches(new float2(-750f, 0f)), Is.True, "marsh");
            Assert.That(mask.Reaches(new float2(-150f, 0f)), Is.False, "hollow");
            Assert.That(mask.Reaches(new float2(500f, 0f)), Is.False);
        }

        [Test]
        public void TheSeaFollowsTheTideAndIntertidalLandIsNotBuildable()
        {
            string folder = Path.Combine(Path.GetTempPath(), "os_tide_" + Guid.NewGuid().ToString("N"));
            try
            {
                MapDefinition d = Map();
                d.Tide = Tide.WithRange(3f);
                using (var terrain = new ImportedTerrain(new Coast(), new WaterFeatures()))
                {
                    terrain.PrepareTide(d);
                    MapStorage.WriteTiles(folder, "Coast", d, terrain, "test", null, terrain);
                }

                TerrainMap map = MapStorage.Load(folder, out _);
                Assert.That(map.Definition.Tide.SpringRange, Is.EqualTo(3f));
                Assert.That(map.Definition.IsTidal(map.WaterSurfaceAt(new float2(-1500f, 0f))), Is.True);
                Assert.That(map.IsWater(new float2(-750f, 0f)), Is.True, "the marsh floods at high water");
                Assert.That(map.IsWater(new float2(-150f, 0f)), Is.False, "the hollow stays dry");
                Assert.That(map.IsWater(new float2(500f, 0f)), Is.False);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void ACoastlineSetsTheShoreWhereOsmDrawsIt()
        {
            MapDefinition d = Map();
            d.Tide = Tide.WithRange(2f);
            // Running north along x = 0: land on the left (west), sea on the right (east).
            WaterFeatures features = Load(d, Osm(Way(d, "<tag k=\"natural\" v=\"coastline\"/>",
                new float2(0f, -900f), new float2(0f, 900f))));
            Assert.That(features.Coastlines.Count, Is.EqualTo(1));
            features.SeaLevel = 0f;
            features.TideRise = 1f;

            // Flat ground at 0.5 m everywhere: the elevation data cannot tell land from sea.
            const int size = 16;
            var ground = new float[size * size];
            var surface = new float[size * size];
            for (int k = 0; k < ground.Length; k++) ground[k] = 0.5f;
            float2 origin = new float2(-64f, 0f);
            features.FillTile(origin, 8f, size, ground, surface, (i, j) => origin + new float2(i, j) * 8f, 8f);

            float west = ground[2 * size + 4];   // x = -32
            float east = ground[2 * size + 12];  // x = +32
            Assert.That(west, Is.GreaterThan(1f), "land side is above high water");
            Assert.That(east, Is.LessThan(1f), "sea side is below high water");
        }

        [Test]
        public void InventedMapsHaveTheSeaWhereTheGroundIsBelowIt()
        {
            var map = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(-3f));
            Assert.That(map.WaterSurfaceAt(float2.zero), Is.EqualTo(0f));
            Assert.That(map.IsWater(float2.zero), Is.True);

            var dry = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(5f));
            Assert.That(float.IsNaN(dry.WaterSurfaceAt(float2.zero)), Is.True);
            Assert.That(dry.IsWater(float2.zero), Is.False);
        }

        [Test]
        public void PlayTimeWaterWinsOverTheMapsWater()
        {
            // Issue #392: a basin over dry ground, then over the sea.
            var dry = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(5f));
            var redraws = new List<float4>();
            dry.WaterChanged += redraws.Add;
            uint revision = dry.WaterRevision;
            WaterBody basin = dry.PlayWater.Add(WaterBodyKind.Basin, 128, 128, 120, 120, 136, 136, fullLevel: 8f, level: 6f);
            Assert.That(dry.WaterSurfaceAt(float2.zero), Is.EqualTo(6f));
            Assert.That(dry.WaterSample(0, 128, 128), Is.EqualTo(6f));
            Assert.That(dry.IsWater(float2.zero), Is.True);
            Assert.That(dry.WaterDepthAt(float2.zero), Is.EqualTo(1f).Within(1e-4f));
            Assert.That(dry.IsWater(new float2(200f, 0f)), Is.False, "outside its extent");
            Assert.That(redraws.Count, Is.EqualTo(1));
            Assert.That(dry.WaterRevision, Is.Not.EqualTo(revision));

            dry.PlayWater.SetLevel(basin.Id, 4f);
            Assert.That(dry.IsWater(float2.zero), Is.False, "drawn down to the bottom");
            Assert.That(dry.BankSample(0, 128, 128), Is.GreaterThan(0f), "bare bank where it was");

            var sea = new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(-3f));
            sea.PlayWater.Add(WaterBodyKind.Flood, 128, 128, 120, 120, 136, 136, 2f, 1.5f);
            Assert.That(sea.WaterSurfaceAt(float2.zero), Is.EqualTo(1.5f), "the play-time level wins");
            Assert.That(sea.FixedWaterSample(0, 128, 128), Is.EqualTo(0f), "the map's water is still there under it");
            Assert.That(sea.WaterSurfaceAt(new float2(400f, 0f)), Is.EqualTo(0f));
            Assert.That(sea.BankSample(0, 128, 128), Is.EqualTo(0f));
        }

        [Test]
        public void ImportedWaterIsSavedAndLoaded()
        {
            string folder = Path.Combine(Path.GetTempPath(), "os_watermap_" + Guid.NewGuid().ToString("N"));
            try
            {
                MapDefinition d = Map();
                WaterFeatures features = Load(d, Osm(Way(d, "<tag k=\"waterway\" v=\"river\"/>",
                    new float2(-1500f, 0f), new float2(1500f, 0f))));
                using (var terrain = new ImportedTerrain(new Slope(), features))
                {
                    MapStorage.WriteTiles(folder, "River", d, terrain, "test", null, terrain);
                }

                MapStorage.WriteWaterLines(folder, features.Lines);
                TerrainMap map = MapStorage.Load(folder, out _);
                Assert.That(map.WaterLines.Count, Is.EqualTo(1));
                Assert.That(map.WaterLines[0].Width, Is.EqualTo(25f));
                Assert.That(map.IsWater(new float2(0f, 0f)), Is.True);
                Assert.That(map.IsWater(new float2(0f, 200f)), Is.False);
                Assert.That(map.WaterSurfaceAt(new float2(0f, 0f)), Is.EqualTo(At(features, float2.zero).surface).Within(0.1f));
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
    }
}
