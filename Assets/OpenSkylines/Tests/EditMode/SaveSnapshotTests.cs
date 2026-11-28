using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The bytes of a multiplayer snapshot (issue #373, <see cref="SaveSnapshot"/>):
    /// a save that round-trips, is refused when damaged, too big, of another
    /// tick or format, and never lets the sender pick a path on the receiver.
    /// Pure: runs in .NET too.
    /// </summary>
    public class SaveSnapshotTests
    {
        static readonly string Base = Path.Combine(Path.GetTempPath(), "os-snapshot-test");
        static readonly string MapsRoot = Path.Combine(Base, "Maps");
        static readonly string PackagesRoot = Path.Combine(Base, "StreamingAssets", "Packages");

        static IReadOnlyList<KeyValuePair<string, string>> Roots => new[]
        {
            new KeyValuePair<string, string>("maps", MapsRoot),
            new KeyValuePair<string, string>("packages", PackagesRoot),
        };

        /// <summary>A save of tick <paramref name="tick"/>: the entity table, the clock, a map in <paramref name="folder"/> and one more section.</summary>
        static SaveFile Save(ulong tick, string folder = null, byte[] mapRest = null)
        {
            var file = new SaveFile { Header = new SaveHeader { Title = "Test", Tick = tick, MapName = "Hills" } };
            file.Chunks.Add(new SaveChunk(SaveSnapshot.EntitiesChunk, 1, Bytes(w => { w.Write(1UL); w.Write(0); })));
            file.Chunks.Add(new SaveChunk(SaveSnapshot.ClockChunk, 1, Bytes(w => { w.Write(tick); w.Write(7u); w.Write(1000L); w.Write(900L); w.Write((byte)0); })));
            file.Chunks.Add(new SaveChunk(SaveSnapshot.MapChunk, 2, MapChunk(folder, mapRest ?? new byte[] { 1, 2, 3, 4, 5 })));
            file.Chunks.Add(new SaveChunk("test.other", 3, new byte[] { 9, 8, 7 }));
            return file;
        }

        static byte[] MapChunk(string folder, byte[] rest) => Bytes(w =>
        {
            w.Write(true);
            w.Write("Hills");
            w.Write(folder != null);
            if (folder != null) w.Write(folder);
            w.Write("{\"Generator\":\"hills\"}");
            w.Write(0x1234_5678_9ABC_DEF0UL);
            w.Write(rest);
        });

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
        public void ASnapshotRoundTripsAtItsTick()
        {
            SaveFile save = Save(42);
            byte[] bytes = SaveSnapshot.ToBytes(save);

            Assert.That(SaveSnapshot.TryRead(bytes, out SaveFile back, out string problem), Is.True, problem);
            Assert.That(back.Header.Tick, Is.EqualTo(42UL));
            Assert.That(back.Chunks.Select(c => c.Id), Is.EqualTo(save.Chunks.Select(c => c.Id)));
            Assert.That(back.ContentHash(), Is.EqualTo(save.ContentHash()), "the same state");
            Assert.That(SaveSnapshot.TryClockTick(back, out ulong tick) && tick == 42, "the clock's tick");
        }

        [Test]
        public void ASnapshotWhoseHeaderAndClockDisagreeIsRefused()
        {
            SaveFile lying = Save(42);
            lying.Header.Tick = 43;
            Assert.That(SaveSnapshot.TryRead(SaveSnapshot.ToBytes(lying), out SaveFile file, out string problem), Is.False);
            Assert.That(file, Is.Null);
            Assert.That(problem, Does.Contain("tick"));
        }

        [Test]
        public void DamagedIncompleteOrNewerSnapshotsAreRefusedWithoutThrowing()
        {
            byte[] good = SaveSnapshot.ToBytes(Save(5));
            var cases = new List<byte[]>
            {
                null,
                new byte[0],
                new byte[] { 1, 2, 3 },
                Encoding.ASCII.GetBytes("OSSV and then nothing sensible at all"),
                good.Take(good.Length / 2).ToArray(),
                good.Take(good.Length - 16).ToArray(),
            };

            byte[] flipped = (byte[])good.Clone();
            flipped[flipped.Length - 3] ^= 0x55;
            cases.Add(flipped);

            foreach (byte[] bytes in cases)
            {
                Assert.That(SaveSnapshot.TryRead(bytes, out SaveFile file, out string problem), Is.False, "refused: " + (bytes?.Length ?? -1));
                Assert.That(file, Is.Null);
                Assert.That(problem, Is.Not.Null.And.Not.Empty);
            }

            SaveFile noClock = Save(5);
            noClock.Remove(SaveSnapshot.ClockChunk);
            Assert.That(SaveSnapshot.TryRead(SaveSnapshot.ToBytes(noClock), out _, out string why), Is.False);
            Assert.That(why, Does.Contain("clock"));

            SaveFile noTable = Save(5);
            noTable.Remove(SaveSnapshot.EntitiesChunk);
            Assert.That(SaveSnapshot.TryRead(SaveSnapshot.ToBytes(noTable), out _, out _), Is.False);

            SaveFile twice = Save(5);
            twice.Chunks.Add(new SaveChunk("test.other", 3, new byte[] { 1 }));
            Assert.That(SaveSnapshot.TryRead(SaveSnapshot.ToBytes(twice), out _, out _), Is.False);

            SaveFile newer = Save(5);
            newer.FormatVersion = SaveFile.CurrentFormatVersion + 1;
            Assert.That(SaveSnapshot.TryRead(SaveSnapshot.ToBytes(newer), out _, out string format), Is.False);
            Assert.That(format, Does.Contain("format"));
        }

        [Test]
        public void ASnapshotThatUnpacksTooBigIsRefusedBeforeItIsRead()
        {
            // Four megabytes of zeros pack into a few kilobytes.
            SaveFile big = Save(9);
            big.Chunks.Add(new SaveChunk("test.big", 1, new byte[4 * 1024 * 1024]));
            byte[] bytes = SaveSnapshot.ToBytes(big);
            Assert.That(bytes.Length, Is.LessThan(256 * 1024), "it packs small");

            Assert.That(SaveSnapshot.TryRead(bytes, out SaveFile file, out string problem, maxContentBytes: 1024 * 1024), Is.False);
            Assert.That(file, Is.Null);
            Assert.That(problem, Does.Contain("bigger"));
            Assert.That(SaveSnapshot.TryRead(bytes, out file, out problem), Is.True, problem);
        }

        [Test]
        public void TheMapFolderTravelsAsAPortableNameAndComesBackUnderTheReceiversRoots()
        {
            string lisboa = Path.Combine(MapsRoot, "Lisboa");
            string scenario = Path.Combine(PackagesRoot, "core.scenarios", "maps", "porto");
            Assert.That(SaveSnapshot.Portable(lisboa, Roots), Is.EqualTo("maps:Lisboa"));
            Assert.That(SaveSnapshot.Portable(scenario, Roots), Is.EqualTo("packages:core.scenarios/maps/porto"));
            Assert.That(SaveSnapshot.Local("maps:Lisboa", Roots), Is.EqualTo(Path.GetFullPath(lisboa)));
            Assert.That(SaveSnapshot.Local("packages:core.scenarios/maps/porto", Roots), Is.EqualTo(Path.GetFullPath(scenario)));

            // Somewhere else on the sender's disk: not sent at all.
            Assert.That(SaveSnapshot.Portable(Path.Combine(Base, "Elsewhere", "Map"), Roots), Is.Null);
            Assert.That(SaveSnapshot.Portable(MapsRoot, Roots), Is.Null, "the root itself is no map");

            // The same map kept in another place on the receiver.
            var theirs = new[] { new KeyValuePair<string, string>("maps", Path.Combine(Base, "Other user", "Maps")) };
            Assert.That(SaveSnapshot.Local("maps:Lisboa", theirs), Is.EqualTo(Path.GetFullPath(Path.Combine(Base, "Other user", "Maps", "Lisboa"))));
        }

        [Test]
        public void APortableNameNeverLeavesItsRoot()
        {
            string[] hostile =
            {
                null, "", "Lisboa", ":Lisboa", "maps:", "maps:/", "maps:../Lisboa", "maps:a/../../b", "maps:a/./b", "maps:a//b",
                "maps:C:/Windows", "maps:/etc/passwd", "maps:a\\..\\..\\b", "maps:\\\\server\\share", "nope:Lisboa", "MAPS:Lisboa",
                "maps:a/ b", "maps:a/b.", "maps:" + new string('x', SaveSnapshot.MaxPortableLength),
            };

            foreach (string name in hostile)
            {
                Assert.That(SaveSnapshot.Local(name, Roots), Is.Null, name ?? "null");
            }
        }

        [Test]
        public void ReplacingTheMapFolderKeepsTheRestOfTheMapSection()
        {
            byte[] rest = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
            string lisboa = Path.Combine(MapsRoot, "Lisboa");
            SaveFile save = Save(3, lisboa, rest);
            byte[] before = save.Find(SaveSnapshot.MapChunk).Data;

            SaveSnapshot.MakeMapFolderPortable(save, Roots);
            Assert.That(SaveSnapshot.TryMapFolder(save, out string portable) && portable == "maps:Lisboa", portable);
            byte[] data = save.Find(SaveSnapshot.MapChunk).Data;
            Assert.That(data.Skip(data.Length - rest.Length), Is.EqualTo(rest), "layer 1 and the rest unchanged");
            Assert.That(save.Find(SaveSnapshot.MapChunk).Version, Is.EqualTo(2));

            SaveSnapshot.MakeMapFolderLocal(save, Roots);
            Assert.That(save.Find(SaveSnapshot.MapChunk).Data, Is.EqualTo(before), "back to the same bytes on a machine with the same roots");

            // A folder outside the roots goes, and so does a hostile one received.
            SaveFile elsewhere = Save(3, Path.Combine(Base, "Elsewhere"), rest);
            SaveSnapshot.MakeMapFolderPortable(elsewhere, Roots);
            Assert.That(SaveSnapshot.TryMapFolder(elsewhere, out string none) && none == null);
            Assert.That(elsewhere.Find(SaveSnapshot.MapChunk).Data, Is.EqualTo(MapChunk(null, rest)));

            SaveFile hostile = Save(3, "maps:../../secrets", rest);
            SaveSnapshot.MakeMapFolderLocal(hostile, Roots);
            Assert.That(SaveSnapshot.TryMapFolder(hostile, out string dropped) && dropped == null);

            // A map that needs no folder stays without one.
            SaveFile invented = Save(3, null, rest);
            SaveSnapshot.MakeMapFolderPortable(invented, Roots);
            Assert.That(invented.Find(SaveSnapshot.MapChunk).Data, Is.EqualTo(MapChunk(null, rest)));
        }
    }
}
