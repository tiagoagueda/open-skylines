using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSquare.Core.Saving;

namespace OpenSquare.Tests
{
    /// <summary>
    /// A city's saves (docs/SAVES.md "Saves of a city"): its id and slots
    /// (#797), the header's picture and population read as untrusted, the
    /// saves grouped by city (#799) and the earlier versions kept (#803).
    /// Pure: runs in .NET too.
    /// </summary>
    public class CitySavesTests
    {
        static readonly string Lisbon = new string('a', 32);
        static readonly string Porto = new string('b', 32);

        string m_Folder;

        [SetUp]
        public void SetUp()
        {
            m_Folder = Path.Combine(Path.GetTempPath(), "os-city-saves-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_Folder);
        }

        [TearDown]
        public void TearDown() => Directory.Delete(m_Folder, true);

        static long At(int minute) => new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc).AddMinutes(minute).Ticks;

        static SaveFile CitySave(string city, int minute, string title = "Save", bool auto = false, long population = -1, byte[] picture = null) =>
            new SaveFile
            {
                Header = new SaveHeader
                {
                    Title = title,
                    MapName = city == Porto ? "Porto" : "Lisboa",
                    WorldSeed = 2026,
                    CityId = city,
                    SavedUtcTicks = At(minute),
                    IsAutosave = auto,
                    Population = population,
                    Thumbnail = picture,
                },
            };

        string Write(string name, SaveFile file)
        {
            string path = Path.Combine(m_Folder, name + SaveFile.Extension);
            file.WriteFile(path);
            return path;
        }

        // The start of a JPEG: start of image, then a start-of-frame declaring the size.
        static byte[] Jpeg(int width, int height, int length = 64)
        {
            var bytes = new byte[length];
            byte[] start =
            {
                0xFF, 0xD8, 0xFF, 0xC0, 0, 11, 8,
                (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0,
            };
            Array.Copy(start, bytes, start.Length);
            return bytes;
        }

        static SaveHeader RoundTrip(SaveHeader header)
        {
            var stream = new MemoryStream();
            new SaveFile { Header = header }.Write(stream);
            stream.Position = 0;
            return SaveFile.Read(stream).Header;
        }

        // A save file with the header block given, byte for byte.
        string WriteRawHeader(string name, Action<BinaryWriter> extension)
        {
            var header = new MemoryStream();
            using (var w = new BinaryWriter(header, Encoding.UTF8, leaveOpen: true))
            {
                w.Write("1.0.0");
                w.Write(At(0));
                w.Write("Old save");
                w.Write("Lisboa");
                w.Write(10UL);
                w.Write(0L);
                w.Write(2026u);
                w.Write(string.Empty);
                w.Write(string.Empty);
                w.Write(false);
                w.Write(false);
                extension?.Invoke(w);
            }

            string path = Path.Combine(m_Folder, name + SaveFile.Extension);
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write(SaveFile.Magic);
                w.Write(SaveFile.CurrentFormatVersion);
                w.Write((int)header.Length);
                w.Write(header.ToArray());
            }

            return path;
        }

        [Test]
        public void TheHeaderKeepsTheCityItsPopulationAndPicture()
        {
            byte[] picture = Jpeg(SaveThumbnail.Width, SaveThumbnail.Height);
            SaveHeader read = RoundTrip(CitySave(Lisbon, 0, population: 12345, picture: picture).Header);
            Assert.AreEqual(Lisbon, read.CityId);
            Assert.AreEqual(12345, read.Population);
            CollectionAssert.AreEqual(picture, read.Thumbnail);
        }

        [Test]
        public void TheCitysOwnNameSurvivesASaveAndOlderSavesGoByTheMaps()
        {
            SaveFile named = CitySave(Lisbon, 0);
            named.Header.CityName = "Vila Nova do Carvalhal";
            SaveHeader read = RoundTrip(named.Header);
            Assert.AreEqual("Vila Nova do Carvalhal", read.CityName);
            Assert.AreEqual("Vila Nova do Carvalhal", read.CityOrMapName);
            Assert.AreEqual("Lisboa", read.MapName, "the map keeps its own name");

            // A header with the first extension (#797), and one from before it, have no city name.
            SaveHeader first = SaveFile.ReadHeader(WriteRawHeader("first", w =>
            {
                w.Write((byte)1);
                w.Write(Lisbon);
                w.Write(7L);
                w.Write(0);
            }), out _);
            Assert.AreEqual(7, first.Population);
            Assert.AreEqual(string.Empty, first.CityName);
            Assert.AreEqual("Lisboa", first.CityOrMapName);
            Assert.AreEqual("Lisboa", SaveFile.ReadHeader(WriteRawHeader("older", null), out _).CityOrMapName);

            Assert.AreEqual("Vila Nova do Carvalhal",
                CitySaves.Group(new[] { new SaveListing { Header = read, CityId = Lisbon } })[0].Name, "the load page's city");
        }

        [Test]
        public void AHeaderFromBeforeStillReadsAndItsCityComesFromMapAndSeed()
        {
            SaveHeader old = SaveFile.ReadHeader(WriteRawHeader("old", null), out _);
            Assert.AreEqual("Old save", old.Title);
            Assert.AreEqual(string.Empty, old.CityId);
            Assert.AreEqual(-1, old.Population);
            Assert.IsNull(old.Thumbnail);

            string id = CitySaves.CityIdOf(old);
            Assert.IsTrue(CitySaves.IsCityId(id));
            Assert.AreEqual(id, CitySaves.CityIdOf(new SaveHeader { MapName = "Lisboa", WorldSeed = 2026 }));
            Assert.AreNotEqual(id, CitySaves.CityIdOf(new SaveHeader { MapName = "Lisboa", WorldSeed = 2027 }));
            Assert.AreNotEqual(id, CitySaves.CityIdOf(new SaveHeader { MapName = "Porto", WorldSeed = 2026 }));
        }

        [TestCase("../../../../etc/passwd")]
        [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        [TestCase("abc")]
        public void ACityIdThatIsNotOneIsDropped(string id) => Assert.AreEqual(string.Empty, RoundTrip(CitySave(id, 0).Header).CityId);

        [Test]
        public void APictureTooLargeOnDiskOrOnceDecodedIsNotKept()
        {
            Assert.IsTrue(SaveThumbnail.IsUsable(Jpeg(640, 360)));
            Assert.IsFalse(SaveThumbnail.IsUsable(Jpeg(65535, 65535)), "a few bytes that decode to gigabytes");
            Assert.IsFalse(SaveThumbnail.IsUsable(Jpeg(320, 180, SaveThumbnail.MaxBytes + 1)));
            Assert.IsFalse(SaveThumbnail.IsUsable(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }));
            Assert.IsNull(RoundTrip(CitySave(Lisbon, 0, picture: Jpeg(65535, 65535)).Header).Thumbnail, "not written");
        }

        [TestCase(-5)]
        [TestCase(int.MaxValue)]
        [TestCase(SaveThumbnail.MaxBytes)]
        public void AHostilePictureLengthLeavesTheSaveListed(int length)
        {
            string path = WriteRawHeader("hostile", w =>
            {
                w.Write((byte)1);
                w.Write(Lisbon);
                w.Write(7L);
                w.Write(length);
                w.Write(new byte[] { 0xFF, 0xD8 });
            });
            SaveHeader header = SaveFile.ReadHeader(path, out _);
            Assert.AreEqual(Lisbon, header.CityId);
            Assert.AreEqual(7, header.Population);
            Assert.IsNull(header.Thumbnail);
        }

        [Test]
        public void ACutOffOrOversizedExtensionIsDroppedAndAHostileDateIsClamped()
        {
            string path = WriteRawHeader("cut", w =>
            {
                w.Write((byte)1);
                w.Write(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x07 }); // a text of 2 GB
            });
            Assert.AreEqual("Old save", SaveFile.ReadHeader(path, out _).Title);
            Assert.DoesNotThrow(() => new SaveHeader { SavedUtcTicks = long.MaxValue }.SavedUtc.ToString("o"));
            Assert.DoesNotThrow(() => new SaveHeader { SavedUtcTicks = long.MinValue }.SavedUtc.ToString("o"));
        }

        [TestCase("quicksave", "Quicksave")]
        [TestCase(" Autosave 2 ", "Autosave 2")]
        [TestCase("Autosave", null)]
        [TestCase("Autosave 0", null)]
        [TestCase("Autosave -1", null)]
        [TestCase("My quicksave", null)]
        public void SlotTitlesAreKnown(string title, string slot) => Assert.AreEqual(slot, CitySaves.SlotName(title));

        [Test]
        public void TwoCitiesHaveTheirOwnSlots()
        {
            string lisbon = CitySaves.SlotPath(m_Folder, "Lisboa", Lisbon, "Autosave 1");
            string porto = CitySaves.SlotPath(m_Folder, "Porto", Porto, "Autosave 1");
            Assert.AreNotEqual(lisbon, porto);
            Assert.AreNotEqual(lisbon, CitySaves.SlotPath(m_Folder, "Lisboa", Porto, "Autosave 1"), "same map, another city");
            CitySave(Lisbon, 0).WriteFile(lisbon);
            Assert.AreEqual(lisbon, CitySaves.SlotPath(m_Folder, "Lisbon", Lisbon, "Autosave 1"), "found by id when the map is named otherwise");
        }

        [Test]
        public void ALongOrOddMapNameStillMakesAFileName()
        {
            string path = CitySaves.SlotPath(m_Folder, new string('x', 5000) + "/..", Lisbon, "Quicksave");
            Assert.AreEqual(m_Folder, Path.GetDirectoryName(path));
            Assert.Less(Path.GetFileName(path).Length, 80);
        }

        [Test]
        public void TheOldestSlotIsWrittenNextAndEmptyOnesFirst()
        {
            string[] slots = { Write("one", CitySave(Lisbon, 0)), Path.Combine(m_Folder, "two.ossave"), Write("three", CitySave(Lisbon, 0)) };
            Assert.AreEqual(1, CitySaves.OldestSlot(slots));
            Write("two", CitySave(Lisbon, 0));
            File.SetLastWriteTimeUtc(slots[0], new DateTime(2026, 1, 3));
            File.SetLastWriteTimeUtc(slots[1], new DateTime(2026, 1, 2));
            File.SetLastWriteTimeUtc(slots[2], new DateTime(2026, 1, 1));
            Assert.AreEqual(2, CitySaves.OldestSlot(slots));
        }

        [Test]
        public void TheOldSharedQuicksaveOpensOnlyInItsOwnCity()
        {
            string shared = WriteRawHeader("Quicksave", null);
            string own = CitySaves.CityIdOf(SaveFile.ReadHeader(shared, out _));
            Assert.AreEqual(shared, CitySaves.QuickloadPath(m_Folder, "Lisboa", own));
            Assert.IsNull(CitySaves.QuickloadPath(m_Folder, "Porto", Porto));

            string slot = CitySaves.SlotPath(m_Folder, "Lisboa", own, "Quicksave");
            CitySave(own, 1).WriteFile(slot);
            Assert.AreEqual(slot, CitySaves.QuickloadPath(m_Folder, "Lisboa", own), "the city's own wins");
        }

        [Test]
        public void SavesAreGroupedByCityNewestFirst()
        {
            byte[] older = Jpeg(320, 180, 70), newer = Jpeg(320, 180, 80);
            Write("a", CitySave(Lisbon, 1, "first", population: 10, picture: older));
            Write("b", CitySave(Porto, 2, "porto", population: 500));
            Write("c", CitySave(Lisbon, 3, "second", population: 20, picture: newer));
            Write("d", CitySave(Lisbon, 4, "no picture"));
            File.WriteAllText(Path.Combine(m_Folder, "junk.ossave"), "not a save");

            int skipped = 0;
            var groups = CitySaves.Group(CitySaves.Scan(m_Folder, true, (path, e) => skipped++));
            Assert.AreEqual(1, skipped);
            CollectionAssert.AreEqual(new[] { Lisbon, Porto }, groups.Select(g => g.CityId).ToArray());
            CollectionAssert.AreEqual(new[] { "no picture", "second", "first" }, groups[0].Saves.Select(s => s.Header.Title).ToArray());
            Assert.AreEqual(20, groups[0].Population, "from the newest save that records it");
            CollectionAssert.AreEqual(newer, groups[0].Thumbnail);
            Assert.AreEqual("Lisboa", groups[0].Name);
            Assert.IsNull(groups[1].Thumbnail);
        }

        [Test]
        public void TheNewestSaveSkipsEarlierVersionsAndNewerFormats()
        {
            Write("a", CitySave(Lisbon, 1, "old"));
            Write("b", CitySave(Porto, 2, "newest readable"));
            SaveFile future = CitySave(Lisbon, 9, "from the future");
            future.FormatVersion = SaveFile.CurrentFormatVersion + 1;
            Write("c", future);
            string history = CitySaves.HistoryFolder(m_Folder, Lisbon);
            CitySave(Lisbon, 20, "earlier").WriteFile(Path.Combine(history, "x.ossave"));

            Assert.AreEqual("newest readable", CitySaves.Newest(CitySaves.Scan(m_Folder, true)).Header.Title);
            Assert.IsNull(CitySaves.Newest(CitySaves.Scan(Path.Combine(m_Folder, "none"), true)));
        }

        [Test]
        public void DeletingACityTakesAllItsSavesAndNothingElse()
        {
            // #828: the city's saves, slots and earlier versions; another city's and other files stay.
            Write("a", CitySave(Lisbon, 1, "first"));
            Write("Lisboa aaaaaaaa - Quicksave", CitySave(Lisbon, 2, "Quicksave"));
            string porto = Write("b", CitySave(Porto, 3, "porto"));
            string junk = Path.Combine(m_Folder, "junk.ossave");
            File.WriteAllText(junk, "not a save");
            string notes = Path.Combine(m_Folder, "notes.txt");
            File.WriteAllText(notes, "mine");
            string history = CitySaves.HistoryFolder(m_Folder, Lisbon);
            CitySave(Lisbon, 0, "earlier").WriteFile(Path.Combine(history, "20261129-120000-0000000-manual.ossave"));
            string portoHistory = CitySaves.HistoryFolder(m_Folder, Porto);
            CitySave(Porto, 0, "earlier").WriteFile(Path.Combine(portoHistory, "20261129-120000-0000000-manual.ossave"));

            int failed = 0;
            Assert.AreEqual(3, CitySaves.DeleteCity(m_Folder, Lisbon, (path, e) => failed++));
            Assert.AreEqual(1, failed, "the unreadable file is reported and left");
            Assert.IsFalse(Directory.Exists(history), "the emptied history folder goes too");
            Assert.IsTrue(File.Exists(porto) && File.Exists(junk) && File.Exists(notes));
            CollectionAssert.AreEqual(new[] { Porto }, CitySaves.Group(CitySaves.Scan(m_Folder, true)).Select(g => g.CityId).ToArray());
            Assert.AreEqual(2, CitySaves.Scan(m_Folder, true).Count);

            Assert.AreEqual(0, CitySaves.DeleteCity(m_Folder, "../" + Porto.Substring(3)), "only a city id names a folder");
            Assert.AreEqual(0, CitySaves.DeleteCity(Path.Combine(m_Folder, "none"), Porto));
        }

        [Test]
        public void AReplacedSaveIsKeptWithItsDateInItsOwnCitysHistory()
        {
            string path = Write("My city", CitySave(Porto, 5, "before"));
            string folder = CitySaves.KeepEarlier(m_Folder, path);
            CitySave(Lisbon, 6, "after").WriteFile(path);
            CitySaves.Prune(folder);

            Assert.AreEqual(CitySaves.HistoryFolder(m_Folder, Porto), folder, "the city of the file replaced");
            var all = CitySaves.Scan(m_Folder, true);
            Assert.AreEqual(2, all.Count);
            Assert.IsTrue(all[1].Earlier);
            Assert.AreEqual("before", all[1].Header.Title);
            Assert.AreEqual(At(5), all[1].Header.SavedUtcTicks);
            StringAssert.StartsWith("20261129-120500", Path.GetFileName(all[1].Path));
            Assert.AreEqual(1, CitySaves.Scan(m_Folder, false).Count, "the plain list leaves history out");
        }

        [Test]
        public void NothingIsKeptWhenThereIsNoSaveToReplace()
        {
            Assert.IsNull(CitySaves.KeepEarlier(m_Folder, Path.Combine(m_Folder, "none.ossave")));
            string junk = Path.Combine(m_Folder, "junk.ossave");
            File.WriteAllText(junk, "not a save");
            Assert.IsNull(CitySaves.KeepEarlier(m_Folder, junk));
        }

        [Test]
        public void HistoryIsBoundedForAutosavesAndOthersApart()
        {
            string path = Path.Combine(m_Folder, "slot.ossave");
            string folder = null;
            CitySave(Lisbon, 0, "manual").WriteFile(path);
            folder = CitySaves.KeepEarlier(m_Folder, path);
            for (int i = 1; i <= 12; i++)
            {
                CitySave(Lisbon, i, "auto " + i, auto: true).WriteFile(path);
                CitySaves.KeepEarlier(m_Folder, path);
                CitySaves.Prune(folder);
            }

            string stray = Path.Combine(folder, "mine.ossave");
            File.WriteAllText(stray, "the player's own file");
            CitySaves.Prune(folder);

            var titles = CitySaves.Scan(m_Folder, true).Where(l => l.Earlier).Select(l => l.Header.Title).ToArray();
            CollectionAssert.AreEqual(new[] { "auto 12", "auto 11", "auto 10", "auto 9", "auto 8", "manual" }, titles,
                "autosaves do not push the manual save out");
            Assert.IsTrue(File.Exists(stray), "only the game's own names are deleted");
        }

        [Test]
        public void HistoryStaysUnderItsBytesButKeepsTheNewest()
        {
            string path = Path.Combine(m_Folder, "slot.ossave");
            string folder = null;
            for (int i = 1; i <= 3; i++)
            {
                CitySave(Lisbon, i, "v" + i).WriteFile(path);
                folder = CitySaves.KeepEarlier(m_Folder, path);
            }

            CitySaves.Prune(folder, maxBytes: 1);
            Assert.AreEqual("v3", CitySaves.Scan(m_Folder, true).Single(l => l.Earlier).Header.Title);
        }

        [Test]
        public void AGroupCanBeRenamedWithoutChangingItsSavesAndTakenBackAgain()
        {
            Write("a", CitySave(Lisbon, 1, "first"));
            Write("b", CitySave(Porto, 2, "porto"));

            Assert.AreEqual("Mar Alto", CitySaves.RenameGroup(m_Folder, Lisbon, "  Mar Alto  "));
            Assert.IsNull(CitySaves.RenameGroup(m_Folder, Porto, "\t"), "a name with no letters is no name");
            Assert.AreEqual(new string('x', CitySaves.MaxGroupNameChars), CitySaves.CleanGroupName(new string('x', 150)));

            var names = CitySaves.ReadNames(m_Folder);
            Assert.AreEqual(1, names.Count);
            var groups = CitySaves.Group(CitySaves.Scan(m_Folder, true), names);
            Assert.AreEqual("Mar Alto", groups.Single(g => g.CityId == Lisbon).Name);
            Assert.AreEqual("Porto", groups.Single(g => g.CityId == Porto).Name, "the other group keeps its name");
            Assert.AreEqual("first", groups.Single(g => g.CityId == Lisbon).Saves.Single().Header.Title, "the save itself is untouched");

            Assert.IsNull(CitySaves.RenameGroup(m_Folder, Lisbon, string.Empty), "back to the city's own name");
            Assert.AreEqual(0, CitySaves.ReadNames(m_Folder).Count);
            Assert.Throws<ArgumentException>(() => CitySaves.RenameGroup(m_Folder, "not an id", "x"));
        }

        [Test]
        public void AllOfACitysSavesCanBeDeletedAtOnceAndOnlyTheirs()
        {
            Write("a", CitySave(Lisbon, 1, "first"));
            Write("b", CitySave(Lisbon, 2, "second", auto: true));
            Write("c", CitySave(Porto, 3, "porto"));
            string slot = Path.Combine(m_Folder, "replaced.ossave");
            CitySave(Lisbon, 4, "old").WriteFile(slot);
            CitySaves.KeepEarlier(m_Folder, slot);
            CitySaves.RenameGroup(m_Folder, Lisbon, "Mar Alto");
            Assert.AreEqual(3, CitySaves.Scan(m_Folder, true).Count(l => l.CityId == Lisbon && !l.Earlier), "a, b and the slot, whose copy went to the history");

            int failed = CitySaves.DeleteCity(m_Folder, Lisbon, p => { File.Delete(p); return true; });
            Assert.AreEqual(0, failed);
            List<SaveListing> left = CitySaves.Scan(m_Folder, true);
            CollectionAssert.AreEqual(new[] { Porto }, left.Select(l => l.CityId).Distinct().ToArray(), "Porto's save stays");
            Assert.IsFalse(Directory.Exists(CitySaves.HistoryFolder(m_Folder, Lisbon)), "its history goes with it");
            Assert.AreEqual(0, CitySaves.ReadNames(m_Folder).Count, "and its name");

            int refused = CitySaves.DeleteCity(m_Folder, Porto, _ => false);
            Assert.AreEqual(1, refused, "a file that will not go is counted");
            Assert.AreEqual(1, CitySaves.Scan(m_Folder, true).Count);
        }
    }
}
