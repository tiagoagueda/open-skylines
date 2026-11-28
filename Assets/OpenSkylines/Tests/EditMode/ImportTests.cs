using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class ImportTests
    {
        string m_Folder;

        [SetUp]
        public void SetUp()
        {
            m_Folder = Path.Combine(Path.GetTempPath(), "OpenSkylinesImportTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_Folder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_Folder))
            {
                Directory.Delete(m_Folder, true);
            }
        }

        /// <summary>
        /// Writes an uncompressed float32 GeoTIFF of a plane rising 1 m per pixel
        /// eastwards, covering one degree from (lon0, lat0 + 1) to (lon0 + 1, lat0).
        /// </summary>
        static void WritePlaneTiff(string path, int size, double lon0, double lat0)
        {
            var pixels = new List<byte>();
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    pixels.AddRange(BitConverter.GetBytes((float)x));
                }
            }

            var entries = new List<(ushort tag, ushort type, uint count, byte[] data)>
            {
                (256, 3, 1, U16(size)),
                (257, 3, 1, U16(size)),
                (258, 3, 1, U16(32)),
                (259, 3, 1, U16(1)),
                (273, 4, 1, null), // strip offset, filled below
                (277, 3, 1, U16(1)),
                (278, 3, 1, U16(size)),
                (279, 4, 1, BitConverter.GetBytes((uint)pixels.Count)),
                (339, 3, 1, U16(3)),
                (33550, 12, 3, Doubles(1.0 / size, 1.0 / size, 0.0)),
                (33922, 12, 6, Doubles(0, 0, 0, lon0, lat0 + 1.0, 0)),
            };

            // Layout: header (8) | IFD | out-of-line values | pixels.
            int ifdSize = 2 + entries.Count * 12 + 4;
            int extraOffset = 8 + ifdSize;
            var extra = new List<byte>();
            var ifd = new List<byte>();
            ifd.AddRange(U16(entries.Count));
            int pixelOffset = extraOffset + 48 + 24; // the two double arrays
            foreach (var e in entries)
            {
                byte[] data = e.tag == 273 ? BitConverter.GetBytes((uint)pixelOffset) : e.data;
                ifd.AddRange(U16(e.tag));
                ifd.AddRange(U16(e.type));
                ifd.AddRange(BitConverter.GetBytes(e.count));
                if (data.Length <= 4)
                {
                    var inline = new byte[4];
                    Array.Copy(data, inline, data.Length);
                    ifd.AddRange(inline);
                }
                else
                {
                    ifd.AddRange(BitConverter.GetBytes((uint)(extraOffset + extra.Count)));
                    extra.AddRange(data);
                }
            }

            ifd.AddRange(BitConverter.GetBytes(0u));

            var file = new List<byte> { (byte)'I', (byte)'I', 42, 0 };
            file.AddRange(BitConverter.GetBytes(8u));
            file.AddRange(ifd);
            file.AddRange(extra);
            Assert.That(file.Count, Is.EqualTo(pixelOffset));
            file.AddRange(pixels);
            File.WriteAllBytes(path, file.ToArray());
        }

        static byte[] U16(int v) => BitConverter.GetBytes((ushort)v);

        static byte[] Doubles(params double[] values)
        {
            var bytes = new List<byte>();
            foreach (double v in values)
            {
                bytes.AddRange(BitConverter.GetBytes(v));
            }

            return bytes.ToArray();
        }

        [Test]
        public void RealWorldAssetsUseTheImportersProjection()
        {
            // Landmarks with a [location] land on the terrain and OSM features around them only if both agree.
            Assert.That(OpenSkylines.Core.Assets.AssetLocation.MetresPerDegree, Is.EqualTo(GeoElevationSource.MetresPerDegree));
            MapDefinition map = MapDefinition.Create(40_000, 30_000);
            map.CentreLatitude = 38.711;
            map.CentreLongitude = -9.137;
            var monsanto = new OpenSkylines.Core.Assets.AssetLocation { Latitude = 38.7272065, Longitude = -9.1890835 };
            (double x, double z) = monsanto.ToMap(map.CentreLatitude, map.CentreLongitude);
            double2 back = GeoElevationSource.ToGeographic(map, new float2((float)x, (float)z));
            Assert.That(back.y, Is.EqualTo(monsanto.Latitude).Within(1e-6));
            Assert.That(back.x, Is.EqualTo(monsanto.Longitude).Within(1e-6));
        }

        [Test]
        public void FindsTheElevationTilesAPlaceNeeds()
        {
            MapDefinition lisbon = MapDefinition.Create(40_000f, 30_000f);
            lisbon.CentreLatitude = 38.72;
            lisbon.CentreLongitude = -9.14;
            CollectionAssert.AreEquivalent(new[]
            {
                "Copernicus_DSM_COG_10_N38_00_W010_00_DEM",
                "Copernicus_DSM_COG_10_N38_00_W009_00_DEM",
            }, RealMapBuilder.CopernicusTiles(RealMapBuilder.GeographicBounds(lisbon)));

            MapDefinition sydney = MapDefinition.Create(10_000f, 10_000f);
            sydney.CentreLatitude = -33.87;
            sydney.CentreLongitude = 151.21;
            CollectionAssert.AreEquivalent(new[] { "Copernicus_DSM_COG_10_S34_00_E151_00_DEM" },
                RealMapBuilder.CopernicusTiles(RealMapBuilder.GeographicBounds(sydney)));

            StringAssert.Contains("(38.", RealMapBuilder.OverpassWaterQuery(RealMapBuilder.GeographicBounds(lisbon)));
        }

        [Test]
        public void ReadsGeoreferenceAndInterpolates()
        {
            string path = Path.Combine(m_Folder, "plane.tif");
            WritePlaneTiff(path, 64, -10.0, 38.0);
            using var tiff = new GeoTiff(path);

            Assert.That(tiff.Width, Is.EqualTo(64));
            Assert.That(tiff.MinLon, Is.EqualTo(-10.0).Within(1e-9));
            Assert.That(tiff.MaxLat, Is.EqualTo(39.0).Within(1e-9));
            Assert.That(tiff.Covers(-9.5, 38.5), Is.True);
            Assert.That(tiff.Covers(-8.5, 38.5), Is.False);

            // Centre of pixel 10 is at lon0 + 10.5 pixels.
            Assert.That(tiff.Sample(-10.0 + 10.5 / 64.0, 38.5), Is.EqualTo(10f).Within(1e-3f));
            // Halfway between pixel centres 20 and 21: the spline of a straight line stays on it.
            Assert.That(tiff.Sample(-10.0 + 21.0 / 64.0, 38.5), Is.EqualTo(20.5f).Within(1e-3f));
        }

        [Test]
        public void ABadElevationFileClosesTheTilesOpenedBeforeIt()
        {
            // Issue #532: the tiles already opened stayed open (locked on Windows) when a later one threw.
            string good = Path.Combine(m_Folder, "a.tif");
            string bad = Path.Combine(m_Folder, "b.tif");
            WritePlaneTiff(good, 16, -10.0, 38.0);
            File.WriteAllBytes(bad, new byte[] { (byte)'I', (byte)'I', 42, 0, 0xF0, 0xFF, 0xFF, 0xFF });
            Assert.Throws<InvalidDataException>(() => new GeoElevationSource(new[] { good, bad }).Dispose());
            File.Delete(good);
            Assert.That(File.Exists(good), Is.False);
        }

        [Test]
        public void ImportedMapIsCentredOnTheRequestedPlace()
        {
            WritePlaneTiff(Path.Combine(m_Folder, "plane.tif"), 64, -10.0, 38.0);
            string output = Path.Combine(m_Folder, "map");
            MapImporter.Import(m_Folder, output, "Plane", 38.5, -9.5, 4000f, 2000f, 8f);

            TerrainMap map = MapStorage.Load(output, out string name);
            Assert.That(name, Is.EqualTo("Plane"));
            Assert.That(map.Definition.IsGeographic, Is.True);
            Assert.That(map.Definition.CentreLatitude, Is.EqualTo(38.5));

            // At the centre, longitude -9.5 is pixel 32 of 64: the plane's height there is 31.5.
            Assert.That(map.BaseHeightAt(float2.zero), Is.EqualTo(31.5f).Within(0.1f));

            // 1 km east is 1000 / (111320 * cos 38.5) degrees, about 0.71 pixels of 1/64 degree.
            double pixels = 1000.0 / (GeoElevationSource.MetresPerDegree * Math.Cos(38.5 * Math.PI / 180.0)) * 64.0;
            Assert.That(map.BaseHeightAt(new float2(1000f, 0f)), Is.EqualTo(31.5f + (float)pixels).Within(0.1f));
        }
    }
}
