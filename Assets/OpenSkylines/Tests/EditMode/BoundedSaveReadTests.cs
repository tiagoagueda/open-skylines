using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Save bytes read as hostile (#444): <see cref="BoundedRead"/> refuses
    /// counts, strings and blocks the bytes cannot hold before allocating;
    /// <see cref="BoundedBinaryReader"/> reads what BinaryWriter wrote, the
    /// same; the save container refuses a hostile section id; and a save file
    /// is swapped in whole (#548). Pure: runs in .NET too.
    /// </summary>
    public class BoundedSaveReadTests
    {
        static BinaryReader Over(byte[] bytes) => new BoundedBinaryReader(new MemoryStream(bytes, writable: false));

        static byte[] Bytes(Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                write(w);
            }

            return stream.ToArray();
        }

        [Test]
        public void ACountTheBytesCanHoldIsRead()
        {
            BinaryReader r = Over(Bytes(w => { w.Write(3); w.Write(1); w.Write(2); w.Write(3); }));
            Assert.AreEqual(3, BoundedRead.Count(r, sizeof(int)));
        }

        [TestCase(-1)]
        [TestCase(int.MaxValue)]
        [TestCase(4)]
        public void ACountTheBytesCannotHoldIsRefused(int count)
        {
            BinaryReader r = Over(Bytes(w => { w.Write(count); w.Write(1); w.Write(2); w.Write(3); }));
            Assert.Throws<InvalidDataException>(() => BoundedRead.Count(r, sizeof(int)));
        }

        [Test]
        public void ACountAboveTheCapIsRefusedEvenWhenTheBytesHoldIt()
        {
            BinaryReader r = Over(Bytes(w => { w.Write(3); w.Write(new byte[3]); }));
            Assert.Throws<InvalidDataException>(() => BoundedRead.Count(r, 1, max: 2));
        }

        [TestCase("")]
        [TestCase("Lisboa")]
        [TestCase("Ponte é ü 日本 🙂")]
        public void StringsReadAsBinaryReaderReadsThem(string text)
        {
            byte[] bytes = Bytes(w => { w.Write(text); w.Write(new string('x', 300)); w.Write(42); });
            BinaryReader r = Over(bytes);
            Assert.AreEqual(text, r.ReadString());
            Assert.AreEqual(new string('x', 300), r.ReadString());
            Assert.AreEqual(42, r.ReadInt32());
            Assert.AreEqual(bytes.Length, r.BaseStream.Position);
        }

        [Test]
        public void AStringLongerThanItsBytesIsRefusedBeforeItIsBuilt()
        {
            // 7-bit prefix for 2^31 - 1 bytes, then three bytes of "text".
            byte[] bytes = { 0xFF, 0xFF, 0xFF, 0xFF, 0x07, (byte)'a', (byte)'b', (byte)'c' };
            Assert.Throws<InvalidDataException>(() => Over(bytes).ReadString());
        }

        [Test]
        public void AStringAboveItsCapIsRefused()
        {
            byte[] bytes = Bytes(w => w.Write(new string('y', 100)));
            Assert.Throws<InvalidDataException>(() => BoundedRead.String(Over(bytes), maxBytes: 99));
            Assert.AreEqual(new string('y', 100), BoundedRead.String(Over(bytes), maxBytes: 100));
        }

        [Test]
        public void ABadLengthPrefixIsRefused()
        {
            Assert.Throws<InvalidDataException>(() => Over(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 }).ReadString());
        }

        [Test]
        public void ABlockLongerThanItsBytesIsRefused()
        {
            BinaryReader r = Over(new byte[] { 1, 2, 3 });
            Assert.Throws<InvalidDataException>(() => r.ReadBytes(int.MaxValue));
            Assert.Throws<InvalidDataException>(() => r.ReadBytes(-1));
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, r.ReadBytes(3));
        }

        [Test]
        public void ABlockFromAStreamThatCannotTellItsLengthGrowsWithWhatArrives()
        {
            var r = new BinaryReader(new OneWayStream(new byte[] { 5, 6 }));
            Assert.Throws<EndOfStreamException>(() => BoundedRead.Bytes(r, int.MaxValue));
        }

        /// <summary>Random bytes through every bounded read: only "damaged" or "ends too early", never anything else, never a huge allocation.</summary>
        [Test]
        public void RandomBytesAreRefusedCleanly()
        {
            var random = new Random(444);
            for (int round = 0; round < 2000; round++)
            {
                var bytes = new byte[random.Next(0, 64)];
                random.NextBytes(bytes);
                BinaryReader r = Over(bytes);
                try
                {
                    while (true)
                    {
                        switch (random.Next(4))
                        {
                            case 0: BoundedRead.Count(r, random.Next(1, 16)); break;
                            case 1: r.ReadString(); break;
                            case 2: r.ReadBytes(r.ReadInt32()); break;
                            default: PoliticsWorld.ReadInts(r); break;
                        }
                    }
                }
                catch (InvalidDataException)
                {
                }
                catch (EndOfStreamException)
                {
                }
            }
        }

        [Test]
        public void PoliticsListsAreBoundedByTheirBytes()
        {
            byte[] bytes = Bytes(w => { w.Write(int.MaxValue); w.Write(1); });
            Assert.Throws<InvalidDataException>(() => PoliticsWorld.ReadInts(Over(bytes)));
            Assert.Throws<InvalidDataException>(() => PoliticsWorld.ReadArgs(Over(bytes)));
        }

        [Test]
        public void ASaveWithAHostileSectionIdIsRefused()
        {
            var file = new SaveFile();
            file.Chunks.Add(new SaveChunk(new string('z', SaveFile.MaxChunkIdBytes + 1), 1, new byte[] { 1 }));
            using var stream = new MemoryStream();
            file.Write(stream);
            stream.Position = 0;
            Assert.Throws<InvalidDataException>(() => SaveFile.Read(stream, 1 << 20));
        }

        [Test]
        public void ASavedFileIsReplacedWholeAndLeavesNoTemporaryFile()
        {
            string folder = Path.Combine(Path.GetTempPath(), "os-atomic-save-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, "city" + SaveFile.Extension);
            try
            {
                var first = new SaveFile { Header = new SaveHeader { Title = "First" } };
                first.WriteFile(path);
                var second = new SaveFile { Header = new SaveHeader { Title = "Second" } };
                second.Chunks.Add(new SaveChunk("test.more", 1, new byte[] { 1, 2, 3 }));
                second.WriteFile(path);

                Assert.AreEqual("Second", SaveFile.ReadHeader(path, out _).Title);
                Assert.AreEqual(1, SaveFile.ReadFile(path).Chunks.Count);
                Assert.IsFalse(File.Exists(path + ".tmp"));
                Assert.AreEqual(1, Directory.GetFiles(folder).Length, "no backup or temporary file is left");
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        sealed class OneWayStream : Stream
        {
            readonly MemoryStream m_Inner;
            public OneWayStream(byte[] bytes) => m_Inner = new MemoryStream(bytes);
            public override int Read(byte[] buffer, int offset, int count) => m_Inner.Read(buffer, offset, count);
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
