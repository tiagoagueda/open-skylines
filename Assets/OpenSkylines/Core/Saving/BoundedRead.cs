using System;
using System.IO;
using System.Text;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// Reading a save section's bytes as if they were hostile, which they are
    /// when a joiner loads the save another player sent (docs/SAVES.md
    /// "Reading untrusted saves", #444). The rule: never allocate or loop by a
    /// number the bytes give before checking that the bytes can hold it. A
    /// count of items that take at least <c>n</c> bytes each can be no more
    /// than the bytes left divided by <c>n</c>, and no more than a cap per
    /// section. Breaking the rule throws <see cref="InvalidDataException"/>,
    /// which the load turns into "this save cannot be read".
    /// </summary>
    public static class BoundedRead
    {
        /// <summary>The most items of one kind any section may hold (well above any real city).</summary>
        public const int MaxItems = 1 << 24;

        /// <summary>
        /// The longest string a section may hold, in UTF-8 bytes: generous (a
        /// map's description, a scenario's source), since every string is also
        /// checked against the bytes left.
        /// </summary>
        public const int MaxStringBytes = 1 << 26;

        /// <summary>Bytes left in the reader's stream, or <see cref="long.MaxValue"/> when it cannot tell.</summary>
        public static long Remaining(BinaryReader r)
        {
            Stream s = r.BaseStream;
            return s.CanSeek ? Math.Max(0, s.Length - s.Position) : long.MaxValue;
        }

        /// <summary>
        /// Reads an int32 count of items that each take at least
        /// <paramref name="minBytesEach"/> bytes in what follows, and refuses
        /// a negative one, one above <paramref name="max"/>, or one the bytes
        /// left cannot hold.
        /// </summary>
        public static int Count(BinaryReader r, int minBytesEach, int max = MaxItems, string what = "a list")
        {
            int count = r.ReadInt32();
            Check(r, count, minBytesEach, max, what);
            return count;
        }

        /// <summary>Checks a count read some other way (an int16, a product of two numbers...) as <see cref="Count"/> does.</summary>
        public static void Check(BinaryReader r, long count, int minBytesEach, int max = MaxItems, string what = "a list")
        {
            if (count < 0 || count > max)
            {
                throw new InvalidDataException($"The save is damaged ({what} has {count} items).");
            }

            if (minBytesEach > 0 && count * minBytesEach > Remaining(r))
            {
                throw new InvalidDataException($"The save is damaged ({what} is longer than its data).");
            }
        }

        /// <summary>
        /// Reads a string written by <see cref="BinaryWriter.Write(string)"/>
        /// (7-bit length prefix, UTF-8) whose length is checked against
        /// <paramref name="maxBytes"/> and the bytes left before anything is
        /// allocated. Same bytes as <see cref="BinaryReader.ReadString"/>.
        /// </summary>
        public static string String(BinaryReader r, int maxBytes = MaxStringBytes)
        {
            int length = Read7BitLength(r);
            if (length > maxBytes || length > Remaining(r))
            {
                throw new InvalidDataException($"The save is damaged (a text of {length} bytes).");
            }

            if (length == 0)
            {
                return string.Empty;
            }

            byte[] bytes = Bytes(r, length, maxBytes);
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>Reads exactly <paramref name="count"/> bytes, refusing more than <paramref name="max"/> or than are left.</summary>
        public static byte[] Bytes(BinaryReader r, int count, int max = int.MaxValue)
        {
            if (count < 0 || count > max || count > Remaining(r))
            {
                throw new InvalidDataException($"The save is damaged (a block of {count} bytes).");
            }

            if (!r.BaseStream.CanSeek)
            {
                // The length cannot be checked: grow with what really arrives.
                using var grown = new MemoryStream();
                var block = new byte[Math.Min(count, 1 << 16)];
                int left = count;
                while (left > 0)
                {
                    int n = r.BaseStream.Read(block, 0, Math.Min(left, block.Length));
                    if (n <= 0)
                    {
                        throw new EndOfStreamException();
                    }

                    grown.Write(block, 0, n);
                    left -= n;
                }

                return grown.ToArray();
            }

            var bytes = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = r.BaseStream.Read(bytes, read, count - read);
                if (n <= 0)
                {
                    throw new EndOfStreamException();
                }

                read += n;
            }

            return bytes;
        }

        static int Read7BitLength(BinaryReader r)
        {
            int value = 0;
            for (int shift = 0; shift < 35; shift += 7)
            {
                byte b = r.ReadByte();
                if (shift == 28 && b > 0x07)
                {
                    throw new InvalidDataException("The save is damaged (a bad text length).");
                }

                value |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    return value;
                }
            }

            throw new InvalidDataException("The save is damaged (a bad text length).");
        }
    }

    /// <summary>
    /// A <see cref="BinaryReader"/> whose strings and byte blocks are bounded
    /// by <see cref="BoundedRead"/>: what <see cref="SaveReader.In"/> is, so
    /// every section's <c>In.ReadString()</c> and <c>In.ReadBytes(n)</c> is
    /// safe on hostile bytes without changing the section.
    /// </summary>
    public sealed class BoundedBinaryReader : BinaryReader
    {
        readonly int m_MaxStringBytes;

        public BoundedBinaryReader(Stream input, int maxStringBytes = BoundedRead.MaxStringBytes)
            : base(input, new UTF8Encoding(false, false), leaveOpen: true)
        {
            m_MaxStringBytes = maxStringBytes;
        }

        public override string ReadString() => BoundedRead.String(this, m_MaxStringBytes);

        public override byte[] ReadBytes(int count) => BoundedRead.Bytes(this, count);

        public override char[] ReadChars(int count)
        {
            BoundedRead.Check(this, count, 1, BoundedRead.MaxStringBytes, "a text");
            return base.ReadChars(count);
        }
    }
}
