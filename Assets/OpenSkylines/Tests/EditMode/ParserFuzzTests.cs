using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain.Import;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Hostile and corrupt input for the file parsers (issues #515, #532, #533):
    /// the glTF reader and the GeoTIFF reader only ever throw their documented
    /// exception, stay bounded, and close what they open; place names become
    /// safe folder names. Pure: runs in .NET and in Unity.
    /// </summary>
    public class ParserFuzzTests
    {
        string m_Folder;

        [SetUp]
        public void SetUp()
        {
            m_Folder = Path.Combine(Path.GetTempPath(), "os-parser-fuzz-" + Guid.NewGuid().ToString("N"));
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

        // ------------------------------------------------------------------ glTF

        static byte[] Glb(string json, uint? chunkLength = null)
        {
            byte[] j = Encoding.UTF8.GetBytes(json);
            int jl = (j.Length + 3) / 4 * 4;
            var o = new List<byte>();
            o.AddRange(Encoding.ASCII.GetBytes("glTF"));
            o.AddRange(BitConverter.GetBytes(2u));
            o.AddRange(BitConverter.GetBytes((uint)(12 + 8 + jl)));
            o.AddRange(BitConverter.GetBytes(chunkLength ?? (uint)jl));
            o.AddRange(BitConverter.GetBytes(0x4E4F534Au));
            o.AddRange(j);
            for (int i = j.Length; i < jl; i++) o.Add((byte)' ');
            return o.ToArray();
        }

        const string BoxMesh =
            "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}]," +
            "\"accessors\":[{\"count\":3,\"componentType\":5126,\"type\":\"VEC3\",\"min\":[-1,0,-1],\"max\":[1,2,1]}]";

        static string Gltf(string nodes, string scenes = "\"scenes\":[{\"nodes\":[0]}],\"scene\":0") =>
            "{\"asset\":{\"version\":\"2.0\"}," + scenes + ",\"nodes\":" + nodes + "," + BoxMesh + "}";

        [Test]
        public void GlbChunkLengthsThatOverflowAreRefused()
        {
            string json = Gltf("[{\"mesh\":0}]");
            // 20 + 0x7FFFFFF0 overflowed to a negative int and passed the old check.
            Assert.Throws<FormatException>(() => GltfInfo.Read(Glb(json, 0x7FFFFFF0u)));
            Assert.Throws<FormatException>(() => GltfInfo.Read(Glb(json, 0xFFFFFFFFu)));
            Assert.Throws<FormatException>(() => GltfInfo.Read(Glb(json, (uint)json.Length + 64)));
            Assert.That(GltfInfo.Read(Glb(json)).MeshCount, Is.EqualTo(1));
        }

        [Test]
        public void RepeatedChildrenStopAtTheVisitBudget()
        {
            // Each of 30 levels lists the next node 8 times: 8^30 paths.
            var nodes = new List<string>();
            for (int i = 0; i < 30; i++)
            {
                nodes.Add(i == 29 ? "{\"mesh\":0}" : "{\"children\":[" + string.Join(",", Enumerable.Repeat(i + 1, 8)) + "]}");
            }

            var watch = Stopwatch.StartNew();
            GltfInfo info = GltfInfo.Read(Encoding.UTF8.GetBytes(Gltf("[" + string.Join(",", nodes) + "]")));
            Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(10));
            Assert.That(info.Problems.Any(p => p.Contains(GltfInfo.MaxVisits.ToString())), Is.True, string.Join("; ", info.Problems));
            Assert.That(info.Bounds.IsEmpty, Is.False);
        }

        [Test]
        public void AHundredThousandNodeChainDoesNotOverflowTheStack()
        {
            const int count = 100_000;
            var json = new StringBuilder("[");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) json.Append(',');
                json.Append(i == count - 1 ? "{\"name\":\"n\",\"mesh\":0}" : "{\"name\":\"n\",\"children\":[" + (i + 1) + "]}");
            }

            json.Append(']');
            GltfInfo info = GltfInfo.Read(Encoding.UTF8.GetBytes(Gltf(json.ToString())));
            Assert.That(info.NodeNames.Count, Is.EqualTo(count));
            Assert.That(info.MeshCount, Is.EqualTo(1));
            Assert.That(info.Problems, Is.Empty);
        }

        [Test]
        public void CyclesAndShortArraysAreProblemsNotCrashes()
        {
            // Node 1 is its own grandchild; node 0 has a two-number rotation and scale and an empty translation.
            string nodes = "[{\"children\":[1],\"rotation\":[0,1],\"scale\":[2],\"translation\":[]},{\"children\":[2],\"mesh\":0},{\"children\":[1,7]}]";
            GltfInfo info = GltfInfo.Read(Encoding.UTF8.GetBytes(Gltf(nodes)));
            Assert.That(info.Problems.Any(p => p.Contains("ancestor")), Is.True);
            Assert.That(info.Problems.Any(p => p.Contains("7")), Is.True);
            Assert.That(info.Bounds.Height, Is.EqualTo(2).Within(1e-9));
        }

        [Test]
        public void MutatedGltfOnlyEverThrowsFormatException()
        {
            string json = Gltf("[{\"name\":\"a\",\"children\":[1,2],\"rotation\":[0,0,0,1]},{\"mesh\":0,\"translation\":[1,2,3]},{\"matrix\":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1],\"mesh\":0}]");
            byte[][] seeds = { Encoding.UTF8.GetBytes(json), Glb(json) };
            var random = new Random(515);
            const string alphabet = "[]{},:\"0123456789-.eE ntrufals";
            for (int round = 0; round < 3000; round++)
            {
                byte[] bytes = (byte[])seeds[round % 2].Clone();
                int edits = 1 + random.Next(6);
                for (int e = 0; e < edits; e++)
                {
                    int at = random.Next(bytes.Length);
                    bytes[at] = random.Next(3) == 0 ? (byte)random.Next(256) : (byte)alphabet[random.Next(alphabet.Length)];
                }

                if (random.Next(8) == 0)
                {
                    bytes = bytes.Take(random.Next(bytes.Length)).ToArray();
                }

                try
                {
                    GltfInfo.Read(bytes);
                }
                catch (FormatException)
                {
                }
                catch (Exception e)
                {
                    Assert.Fail($"round {round}: {e.GetType().Name}: {e.Message}\n{Encoding.UTF8.GetString(bytes)}");
                }
            }
        }

        // ------------------------------------------------------------------ GeoTIFF

        static byte[] U16(int v) => BitConverter.GetBytes((ushort)v);
        static byte[] U32(long v) => BitConverter.GetBytes((uint)v);

        static byte[] DoubleBytes(params double[] values)
        {
            var b = new List<byte>();
            foreach (double v in values) b.AddRange(BitConverter.GetBytes(v));
            return b.ToArray();
        }

        /// <summary>
        /// A little-endian, single-strip 32-bit float GeoTIFF of a ramp, size x
        /// size pixels covering one degree from (lon0, lat0). <paramref name="edit"/>
        /// may change the directory entries (tag, type, count, value bytes); the
        /// strip offset (273) is filled in afterwards.
        /// </summary>
        static byte[] Tiff(int size, bool deflate, Action<List<(ushort tag, ushort type, uint count, byte[] data)>> edit = null)
        {
            var pixels = new List<byte>();
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    pixels.AddRange(BitConverter.GetBytes((float)(x + y)));
                }
            }

            byte[] stored = pixels.ToArray();
            if (deflate)
            {
                using var output = new MemoryStream();
                output.WriteByte(0x78);
                output.WriteByte(0x9C);
                using (var d = new DeflateStream(output, CompressionMode.Compress, leaveOpen: true))
                {
                    d.Write(stored, 0, stored.Length);
                }

                stored = output.ToArray();
            }

            var entries = new List<(ushort tag, ushort type, uint count, byte[] data)>
            {
                (256, 3, 1, U16(size)),
                (257, 3, 1, U16(size)),
                (258, 3, 1, U16(32)),
                (259, 3, 1, U16(deflate ? 8 : 1)),
                (273, 4, 1, U32(0)),
                (277, 3, 1, U16(1)),
                (278, 3, 1, U16(size)),
                (279, 4, 1, U32(stored.Length)),
                (339, 3, 1, U16(3)),
                (33550, 12, 3, DoubleBytes(1.0 / size, 1.0 / size, 0.0)),
                (33922, 12, 6, DoubleBytes(0, 0, 0, -10.0, 39.0, 0)),
                (42113, 2, 6, Encoding.ASCII.GetBytes("-9999\0")),
            };
            edit?.Invoke(entries);

            int ifdSize = 2 + entries.Count * 12 + 4;
            int extraOffset = 8 + ifdSize;
            int extraSize = entries.Where(e => e.data.Length > 4).Sum(e => e.data.Length);
            int pixelOffset = extraOffset + extraSize;
            var extra = new List<byte>();
            var file = new List<byte> { (byte)'I', (byte)'I', 42, 0 };
            file.AddRange(U32(8));
            file.AddRange(U16(entries.Count));
            foreach (var e in entries)
            {
                byte[] data = e.tag == 273 && e.data.Length == 4 && BitConverter.ToUInt32(e.data, 0) == 0 ? U32(pixelOffset) : e.data;
                file.AddRange(U16(e.tag));
                file.AddRange(U16(e.type));
                file.AddRange(BitConverter.GetBytes(e.count));
                if (data.Length <= 4)
                {
                    var inline = new byte[4];
                    Array.Copy(data, inline, data.Length);
                    file.AddRange(inline);
                }
                else
                {
                    file.AddRange(U32(extraOffset + extra.Count));
                    extra.AddRange(data);
                }
            }

            file.AddRange(U32(0));
            file.AddRange(extra);
            file.AddRange(stored);
            return file.ToArray();
        }

        static void Replace(List<(ushort tag, ushort type, uint count, byte[] data)> entries, ushort tag, ushort type, uint count, byte[] data)
        {
            int i = entries.FindIndex(e => e.tag == tag);
            if (i >= 0) entries[i] = (tag, type, count, data);
            else entries.Add((tag, type, count, data));
            entries.Sort((a, b) => a.tag.CompareTo(b.tag));
        }

        string WriteTiff(byte[] bytes, string name = "test.tif")
        {
            string path = Path.Combine(m_Folder, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        [Test]
        public void ACorrectTiffStillReads([Values(false, true)] bool deflate)
        {
            using var tiff = new GeoTiff(WriteTiff(Tiff(32, deflate)));
            Assert.That(tiff.Width, Is.EqualTo(32));
            Assert.That(tiff.Pixel(3, 4), Is.EqualTo(7f));
            Assert.That(tiff.NoData, Is.EqualTo(-9999f));
            Assert.That(tiff.CorruptBlocks, Is.EqualTo(0));
        }

        static IEnumerable<TestCaseData> HostileTiffs()
        {
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 256, 3, 1, U16(0)))).SetName("WidthZero");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 256, 4, 1, U32(0xFFFFFFFF)))).SetName("WidthHuge");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 258, 3, 1, U16(64)))).SetName("UnsupportedSampleBits");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e =>
            {
                // Tiles of width 0 divided by zero.
                Replace(e, 322, 3, 1, U16(0));
                Replace(e, 323, 3, 1, U16(16));
                Replace(e, 324, 4, 1, U32(0));
                Replace(e, 325, 4, 1, U32(16));
            })).SetName("TileWidthZero");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e =>
            {
                // 65535 x 65535 tiles: rowBytes * height overflowed int.
                Replace(e, 322, 3, 1, U16(65535));
                Replace(e, 323, 3, 1, U16(65535));
                Replace(e, 324, 4, 1, U32(0));
                Replace(e, 325, 4, 1, U32(16));
            })).SetName("TileTooLarge");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 279, 4, 1, U32(0xF0000000)))).SetName("ByteCountPastTheFile");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 273, 4, 1, U32(0x7FFFFFF0)))).SetName("OffsetPastTheFile");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 279, 4, 0x40000000, U32(8)))).SetName("CountAsksForGigabytes");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 33550, 1, 3, new byte[] { 1, 2, 3 }))).SetName("PixelScaleNotDouble");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 33550, 12, 3, DoubleBytes(0, 0, 0)))).SetName("PixelScaleZero");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => e.RemoveAll(t => t.Item1 == 279))).SetName("NoByteCounts");
            yield return new TestCaseData((Action<List<(ushort, ushort, uint, byte[])>>)(e => Replace(e, 273, 12, 1, DoubleBytes(1)))).SetName("OffsetsOfTheWrongType");
        }

        [TestCaseSource(nameof(HostileTiffs))]
        public void HostileTiffsAreRefusedAndClosed(Action<List<(ushort, ushort, uint, byte[])>> edit)
        {
            string path = WriteTiff(Tiff(32, false, entries => edit(entries)));
            Assert.Throws<InvalidDataException>(() => new GeoTiff(path).Dispose());
            // The constructor closed the file: on Windows a leaked handle would keep it locked.
            File.Delete(path);
            Assert.That(File.Exists(path), Is.False);
        }

        [Test]
        public void CutShortDeflateIsAHoleNotACrash()
        {
            byte[] good = Tiff(32, true);
            // Garble the deflate stream after its zlib header.
            byte[] bytes = (byte[])good.Clone();
            int strip = bytes.Length - 40;
            for (int i = strip; i < bytes.Length; i++) bytes[i] = 0xFF;
            using var tiff = new GeoTiff(WriteTiff(bytes));
            float v = tiff.Pixel(31, 31);
            Assert.That(float.IsNaN(v) || !float.IsInfinity(v), Is.True);
        }

        [Test]
        public void MutatedTiffsOnlyEverThrowInvalidData()
        {
            byte[][] seeds = { Tiff(16, false), Tiff(16, true) };
            var random = new Random(532);
            for (int round = 0; round < 600; round++)
            {
                byte[] bytes = (byte[])seeds[round % 2].Clone();
                int edits = 1 + random.Next(4);
                int directoryEnd = Math.Min(bytes.Length, 8 + 2 + 12 * 12 + 4 + 80);
                for (int e = 0; e < edits; e++)
                {
                    // Mostly the header and directory, where the sizes are.
                    int at = random.Next(4) == 0 ? random.Next(bytes.Length) : random.Next(directoryEnd);
                    bytes[at] = random.Next(2) == 0 ? (byte)random.Next(256) : (byte)(random.Next(2) == 0 ? 0 : 0xFF);
                }

                if (random.Next(10) == 0)
                {
                    bytes = bytes.Take(random.Next(bytes.Length)).ToArray();
                }

                string path = WriteTiff(bytes, $"fuzz{round % 4}.tif");
                try
                {
                    using var tiff = new GeoTiff(path);
                    for (int s = 0; s < 4; s++)
                    {
                        tiff.Pixel(random.Next(-2, tiff.Width + 2), random.Next(-2, tiff.Height + 2));
                    }

                    tiff.Sample(tiff.MinLon + (tiff.MaxLon - tiff.MinLon) * random.NextDouble(), tiff.MinLat + (tiff.MaxLat - tiff.MinLat) * random.NextDouble());
                }
                catch (InvalidDataException)
                {
                }
                catch (Exception e)
                {
                    Assert.Fail($"round {round}: {e.GetType().Name}: {e.Message}");
                }

                File.Delete(path);
            }
        }

        // ------------------------------------------------------------------ map folder names

        [TestCase(".", GridSpacing.FallbackPlaceName)]
        [TestCase("..", GridSpacing.FallbackPlaceName)]
        [TestCase(" ... ", GridSpacing.FallbackPlaceName)]
        [TestCase("", GridSpacing.FallbackPlaceName)]
        [TestCase(null, GridSpacing.FallbackPlaceName)]
        [TestCase("CON", "_CON")]
        [TestCase("nul.txt", "_nul.txt")]
        [TestCase("Com1", "_Com1")]
        [TestCase("lpt9 .x", "_lpt9 .x")]
        [TestCase("Lisboa.", "Lisboa")]
        [TestCase("../../evil", ".._.._evil")]
        [TestCase("a\\b:c*d?e\"f<g>h|i\tj", "a_b_c_d_e_f_g_h_i_j")]
        [TestCase("Lisboa, Portugal", "Lisboa, Portugal")]
        [TestCase("Console", "Console")]
        [TestCase("COM10", "COM10")]
        public void PlaceNamesBecomeSafeFolderNames(string name, string expected)
        {
            string safe = GridSpacing.SafeFolderName(name);
            Assert.That(safe, Is.EqualTo(expected));
            Assert.That(GridSpacing.StaysInside(m_Folder, safe), Is.True);
            Assert.That(GridSpacing.StaysInside(m_Folder, GridSpacing.FolderName(safe, 4f)), Is.True);
        }

        [Test]
        public void LongPlaceNamesAreCut()
        {
            string safe = GridSpacing.SafeFolderName(new string('a', 99) + "\U0001F600" + new string('b', 50));
            Assert.That(safe.Length, Is.LessThanOrEqualTo(GridSpacing.MaxPlaceNameLength));
            Assert.That(char.IsHighSurrogate(safe[safe.Length - 1]), Is.False);
        }

        [Test]
        public void DotNamesLeaveTheFolder()
        {
            Assert.That(GridSpacing.StaysInside(m_Folder, ".."), Is.False);
            Assert.That(GridSpacing.StaysInside(m_Folder, "."), Is.False);
            Assert.That(GridSpacing.StaysInside(m_Folder, "a/../.."), Is.False);
            Assert.That(GridSpacing.StaysInside(m_Folder, "Lisboa"), Is.True);
        }
    }
}
