using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Tests
{
    /// <summary>Which save the main menu's Continue opens (issue #640): <see cref="CitySaves.Newest"/> over the saves folder.</summary>
    public class ContinueSaveTests
    {
        string m_Folder;

        [SetUp]
        public void MakeFolder() => m_Folder = Path.Combine(Path.GetTempPath(), "os-continue-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void DeleteFolder()
        {
            if (Directory.Exists(m_Folder)) Directory.Delete(m_Folder, true);
        }

        string Write(string folder, string name, int day, bool autosave = false, int format = SaveFile.CurrentFormatVersion)
        {
            string path = Path.Combine(folder, name + SaveFile.Extension);
            var file = new SaveFile
            {
                FormatVersion = format,
                Header = new SaveHeader
                {
                    Title = name,
                    MapName = name,
                    IsAutosave = autosave,
                    SavedUtcTicks = new DateTime(2026, 11, day, 12, 0, 0, DateTimeKind.Utc).Ticks,
                },
            };
            file.WriteFile(path);
            return path;
        }

        SaveListing Newest() => CitySaves.Newest(CitySaves.Scan(m_Folder, withEarlier: true));

        [Test]
        public void ThereIsNothingToContinueWithoutSaves()
        {
            Assert.That(Newest(), Is.Null, "no saves folder yet");
            Directory.CreateDirectory(m_Folder);
            Assert.That(Newest(), Is.Null, "an empty one");
        }

        [Test]
        public void ContinueTakesTheLastSavedCityAutosavesIncluded()
        {
            // Written newest first, so the files' own times say the opposite of their headers.
            string autosave = Write(m_Folder, "Second city", 20, autosave: true);
            Write(m_Folder, "First city", 10);
            Assert.That(Newest().Path, Is.EqualTo(autosave));
        }

        [Test]
        public void ContinuePassesOverWhatItCannotOpen()
        {
            string readable = Write(m_Folder, "Readable", 10);
            Write(m_Folder, "From a newer game", 20, format: SaveFile.CurrentFormatVersion + 1);
            File.WriteAllText(Path.Combine(m_Folder, "Damaged" + SaveFile.Extension), "not a save");
            Write(CitySaves.HistoryFolder(m_Folder, CitySaves.NewCityId()), "An earlier version", 25);
            Assert.That(Newest().Path, Is.EqualTo(readable));
        }
    }
}
