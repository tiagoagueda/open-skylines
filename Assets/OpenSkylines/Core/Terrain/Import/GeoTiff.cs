using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>
    /// Minimal reader for single-band elevation GeoTIFFs in geographic
    /// coordinates (longitude/latitude, WGS 84), such as the Copernicus DEM
    /// GLO-30 tiles. Supports little- and big-endian files, tiled or stripped
    /// layout, 32-bit float or 16-bit integer samples, no compression or
    /// deflate, and predictors 1 (none), 2 (horizontal) and 3 (floating point).
    /// Blocks are decoded lazily and cached.
    /// </summary>
    public sealed class GeoTiff : IDisposable
    {
        public readonly string Path;
        public readonly int Width;
        public readonly int Height;

        /// <summary>Longitude and latitude of the outer corner of pixel (0, 0), and degrees per pixel.</summary>
        public readonly double OriginLon, OriginLat, PixelLon, PixelLat;

        public readonly float NoData;

        readonly FileStream m_File;
        readonly bool m_BigEndian;
        readonly int m_BlockWidth, m_BlockHeight, m_BlocksAcross;
        readonly long[] m_Offsets;
        readonly long[] m_ByteCounts;
        readonly int m_Compression, m_Predictor, m_BitsPerSample, m_SampleFormat;
        readonly Dictionary<int, float[]> m_Blocks = new Dictionary<int, float[]>();
        readonly LinkedList<int> m_BlockOrder = new LinkedList<int>();
        const int MaxCachedBlocks = 24;

        public double MinLon => OriginLon;
        public double MaxLon => OriginLon + Width * PixelLon;
        public double MaxLat => OriginLat;
        public double MinLat => OriginLat - Height * PixelLat;

        public GeoTiff(string path)
        {
            Path = path;
            m_File = File.OpenRead(path);
            var header = new byte[8];
            ReadExactly(header, 0, 8);
            if (header[0] == 'I' && header[1] == 'I') m_BigEndian = false;
            else if (header[0] == 'M' && header[1] == 'M') m_BigEndian = true;
            else throw new InvalidDataException($"{path} is not a TIFF file.");

            if (U16(header, 2) != 42)
            {
                throw new InvalidDataException($"{path} is a BigTIFF or not a TIFF; only classic TIFF is supported.");
            }

            var tags = ReadDirectory(U32(header, 4));

            Width = (int)Scalar(tags, 256);
            Height = (int)Scalar(tags, 257);
            m_BitsPerSample = (int)Scalar(tags, 258, 16);
            m_Compression = (int)Scalar(tags, 259, 1);
            m_Predictor = (int)Scalar(tags, 317, 1);
            m_SampleFormat = (int)Scalar(tags, 339, 1);
            if ((int)Scalar(tags, 277, 1) != 1)
            {
                throw new InvalidDataException($"{path} has more than one band.");
            }

            if (m_Compression != 1 && m_Compression != 8 && m_Compression != 32946)
            {
                throw new InvalidDataException($"{path} uses TIFF compression {m_Compression}; only none and deflate are supported.");
            }

            if (tags.ContainsKey(322))
            {
                m_BlockWidth = (int)Scalar(tags, 322);
                m_BlockHeight = (int)Scalar(tags, 323);
                m_Offsets = Array(tags, 324);
                m_ByteCounts = Array(tags, 325);
            }
            else
            {
                m_BlockWidth = Width;
                m_BlockHeight = (int)Scalar(tags, 278, (uint)Height);
                m_Offsets = Array(tags, 273);
                m_ByteCounts = Array(tags, 279);
            }

            m_BlocksAcross = (Width + m_BlockWidth - 1) / m_BlockWidth;

            double[] scale = Doubles(tags, 33550);
            double[] tie = Doubles(tags, 33922);
            if (scale == null || tie == null || scale.Length < 2 || tie.Length < 6)
            {
                throw new InvalidDataException($"{path} has no georeference (ModelPixelScale and ModelTiepoint).");
            }

            PixelLon = scale[0];
            PixelLat = scale[1];
            OriginLon = tie[3] - tie[0] * PixelLon;
            OriginLat = tie[4] + tie[1] * PixelLat;

            // GDAL_NODATA is stored as ASCII.
            NoData = float.NaN;
            if (tags.TryGetValue(42113, out Tag noData))
            {
                string text = System.Text.Encoding.ASCII.GetString(Bytes(noData)).Trim('\0', ' ');
                if (float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
                {
                    NoData = v;
                }
            }
        }

        public bool Covers(double lon, double lat) => lon >= MinLon && lon <= MaxLon && lat >= MinLat && lat <= MaxLat;

        /// <summary>The value of pixel (x, y), NaN where there is no data. Coordinates are clamped to the image.</summary>
        public float Pixel(int x, int y)
        {
            x = Math.Clamp(x, 0, Width - 1);
            y = Math.Clamp(y, 0, Height - 1);
            int bx = x / m_BlockWidth, by = y / m_BlockHeight;
            float[] block = Block(by * m_BlocksAcross + bx);
            float v = block[(y - by * m_BlockHeight) * m_BlockWidth + (x - bx * m_BlockWidth)];
            return v == NoData ? float.NaN : v;
        }

        /// <summary>
        /// Elevation at a longitude and latitude, interpolated with a Catmull-Rom
        /// spline over the 4x4 nearest pixels so upsampled terrain stays smooth.
        /// </summary>
        public float Sample(double lon, double lat)
        {
            // Pixel centres sit half a pixel in from the corner.
            double fx = (lon - OriginLon) / PixelLon - 0.5;
            double fy = (OriginLat - lat) / PixelLat - 0.5;
            int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
            float tx = (float)(fx - x0), ty = (float)(fy - y0);

            Span<float> rows = stackalloc float[4];
            for (int j = 0; j < 4; j++)
            {
                rows[j] = CatmullRom(Pixel(x0 - 1, y0 - 1 + j), Pixel(x0, y0 - 1 + j), Pixel(x0 + 1, y0 - 1 + j), Pixel(x0 + 2, y0 - 1 + j), tx);
            }

            return CatmullRom(rows[0], rows[1], rows[2], rows[3], ty);
        }

        static float CatmullRom(float p0, float p1, float p2, float p3, float t)
        {
            // Fall back to the nearest valid neighbours at data holes.
            if (float.IsNaN(p1)) p1 = !float.IsNaN(p2) ? p2 : p0;
            if (float.IsNaN(p2)) p2 = p1;
            if (float.IsNaN(p0)) p0 = p1;
            if (float.IsNaN(p3)) p3 = p2;
            return 0.5f * (2f * p1 + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t * t + (-p0 + 3f * p1 - 3f * p2 + p3) * t * t * t);
        }

        float[] Block(int index)
        {
            if (m_Blocks.TryGetValue(index, out float[] cached))
            {
                return cached;
            }

            float[] block = DecodeBlock(index);
            m_Blocks[index] = block;
            m_BlockOrder.AddLast(index);
            if (m_BlockOrder.Count > MaxCachedBlocks)
            {
                m_Blocks.Remove(m_BlockOrder.First.Value);
                m_BlockOrder.RemoveFirst();
            }

            return block;
        }

        float[] DecodeBlock(int index)
        {
            int bytesPerSample = m_BitsPerSample / 8;
            int rowBytes = m_BlockWidth * bytesPerSample;
            var raw = new byte[rowBytes * m_BlockHeight];
            var result = new float[m_BlockWidth * m_BlockHeight];
            if (index >= m_Offsets.Length || m_ByteCounts[index] == 0)
            {
                System.Array.Fill(result, float.NaN);
                return result;
            }

            var compressed = new byte[m_ByteCounts[index]];
            m_File.Position = m_Offsets[index];
            ReadExactly(compressed, 0, compressed.Length);

            if (m_Compression == 1)
            {
                Buffer.BlockCopy(compressed, 0, raw, 0, Math.Min(raw.Length, compressed.Length));
            }
            else
            {
                // Deflate in TIFF is a zlib stream: skip the 2-byte header.
                using var input = new MemoryStream(compressed, 2, compressed.Length - 2);
                using var inflate = new DeflateStream(input, CompressionMode.Decompress);
                int read = 0;
                while (read < raw.Length)
                {
                    int n = inflate.Read(raw, read, raw.Length - read);
                    if (n == 0) break;
                    read += n;
                }
            }

            var sample = new byte[4];
            for (int row = 0; row < m_BlockHeight; row++)
            {
                int start = row * rowBytes;
                if (m_Predictor == 3)
                {
                    UndoFloatPredictor(raw, start, m_BlockWidth, bytesPerSample, sample, result, row * m_BlockWidth);
                    continue;
                }

                if (m_Predictor == 2)
                {
                    UndoHorizontalPredictor(raw, start, m_BlockWidth, bytesPerSample);
                }

                for (int x = 0; x < m_BlockWidth; x++)
                {
                    result[row * m_BlockWidth + x] = Decode(raw, start + x * bytesPerSample);
                }
            }

            return result;
        }

        /// <summary>Predictor 3: bytes are differenced along the row, then split into byte planes, most significant first.</summary>
        void UndoFloatPredictor(byte[] raw, int start, int width, int bytesPerSample, byte[] sample, float[] result, int resultStart)
        {
            int count = width * bytesPerSample;
            for (int i = 1; i < count; i++)
            {
                raw[start + i] = (byte)(raw[start + i] + raw[start + i - 1]);
            }

            for (int x = 0; x < width; x++)
            {
                for (int b = 0; b < bytesPerSample; b++)
                {
                    // Plane 0 holds the most significant bytes.
                    sample[bytesPerSample - 1 - b] = raw[start + b * width + x];
                }

                result[resultStart + x] = bytesPerSample == 4
                    ? BitConverter.ToSingle(sample, 0)
                    : (float)BitConverter.ToDouble(sample, 0);
            }
        }

        void UndoHorizontalPredictor(byte[] raw, int start, int width, int bytesPerSample)
        {
            if (bytesPerSample == 2)
            {
                for (int x = 1; x < width; x++)
                {
                    int i = start + 2 * x;
                    ushort value = (ushort)(U16(raw, i) + U16(raw, i - 2));
                    WriteU16(raw, i, value);
                }
            }
            else
            {
                for (int x = 1; x < width; x++)
                {
                    int i = start + bytesPerSample * x;
                    for (int b = 0; b < bytesPerSample; b++)
                    {
                        raw[i + b] = (byte)(raw[i + b] + raw[i + b - bytesPerSample]);
                    }
                }
            }
        }

        float Decode(byte[] raw, int i)
        {
            switch (m_BitsPerSample)
            {
                case 32 when m_SampleFormat == 3:
                    return BitConverter.ToSingle(Ordered(raw, i, 4), 0);
                case 16 when m_SampleFormat == 2:
                    return (short)U16(raw, i);
                case 16:
                    return U16(raw, i);
                case 32 when m_SampleFormat == 2:
                    return (int)U32(raw, i);
                default:
                    throw new InvalidDataException($"{Path}: {m_BitsPerSample}-bit samples of format {m_SampleFormat} are not supported.");
            }
        }

        readonly byte[] m_Scratch = new byte[8];

        byte[] Ordered(byte[] raw, int i, int size)
        {
            for (int b = 0; b < size; b++)
            {
                m_Scratch[b] = raw[i + (m_BigEndian ? size - 1 - b : b)];
            }

            return m_Scratch;
        }

        // ------------------------------------------------------------------ directory

        struct Tag
        {
            public ushort Type;
            public uint Count;
            public byte[] Entry;
        }

        Dictionary<ushort, Tag> ReadDirectory(uint offset)
        {
            var tags = new Dictionary<ushort, Tag>();
            var countBytes = new byte[2];
            m_File.Position = offset;
            ReadExactly(countBytes, 0, 2);
            int count = U16(countBytes, 0);
            var entries = new byte[count * 12];
            ReadExactly(entries, 0, entries.Length);
            for (int i = 0; i < count; i++)
            {
                var entry = new byte[12];
                Buffer.BlockCopy(entries, i * 12, entry, 0, 12);
                tags[U16(entry, 0)] = new Tag { Type = U16(entry, 2), Count = U32(entry, 4), Entry = entry };
            }

            return tags;
        }

        static int TypeSize(ushort type) => type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 => 4,
            5 or 10 or 12 => 8,
            _ => 1,
        };

        byte[] Bytes(Tag tag)
        {
            int size = TypeSize(tag.Type) * (int)tag.Count;
            var data = new byte[size];
            if (size <= 4)
            {
                Buffer.BlockCopy(tag.Entry, 8, data, 0, size);
            }
            else
            {
                m_File.Position = U32(tag.Entry, 8);
                ReadExactly(data, 0, size);
            }

            return data;
        }

        long[] Array(Dictionary<ushort, Tag> tags, ushort id)
        {
            Tag tag = tags[id];
            byte[] data = Bytes(tag);
            var values = new long[tag.Count];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = tag.Type == 3 ? U16(data, i * 2) : U32(data, i * 4);
            }

            return values;
        }

        uint Scalar(Dictionary<ushort, Tag> tags, ushort id, uint fallback = 0)
        {
            if (!tags.TryGetValue(id, out Tag tag))
            {
                return fallback;
            }

            return tag.Type == 3 ? U16(tag.Entry, 8) : U32(tag.Entry, 8);
        }

        double[] Doubles(Dictionary<ushort, Tag> tags, ushort id)
        {
            if (!tags.TryGetValue(id, out Tag tag))
            {
                return null;
            }

            byte[] data = Bytes(tag);
            var values = new double[tag.Count];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = BitConverter.ToDouble(Ordered(data, i * 8, 8), 0);
            }

            return values;
        }

        ushort U16(byte[] b, int i) => m_BigEndian ? (ushort)((b[i] << 8) | b[i + 1]) : (ushort)(b[i] | (b[i + 1] << 8));

        uint U32(byte[] b, int i) => m_BigEndian
            ? (uint)((b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3])
            : (uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24));

        void WriteU16(byte[] b, int i, ushort v)
        {
            if (m_BigEndian) { b[i] = (byte)(v >> 8); b[i + 1] = (byte)v; }
            else { b[i] = (byte)v; b[i + 1] = (byte)(v >> 8); }
        }

        void ReadExactly(byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int n = m_File.Read(buffer, offset, count);
                if (n == 0) throw new EndOfStreamException($"{Path} ended early.");
                offset += n;
                count -= n;
            }
        }

        public void Dispose() => m_File.Dispose();
    }
}
