using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Licences;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The licence files a build ships (issue #105): the game's LICENSE first,
    /// then CREDITS.md, then every third-party licence and notice in its
    /// project's folder; and a copy reads back the same.
    /// </summary>
    public class LicenceFilesTests
    {
        static string RepositoryRoot()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    if (File.Exists(Path.Combine(d, LicenceFiles.GameLicence)) && Directory.Exists(Path.Combine(d, LicenceFiles.ThirdPartyFolder)))
                    {
                        return d;
                    }
                }
            }

            Assert.Fail("Repository root not found.");
            return null;
        }

        [Test]
        public void RepositoryHasTheGameLicenceCreditsAndThirdPartyNotices()
        {
            List<string> names = LicenceFiles.InRepository(RepositoryRoot()).Select(e => e.Name).ToList();

            Assert.That(names[0], Is.EqualTo(LicenceFiles.GameLicence));
            Assert.That(names[1], Is.EqualTo(LicenceFiles.Credits));
            Assert.That(names, Does.Contain("ABStreet/LICENSE.txt"));
            Assert.That(names, Does.Contain("ABStreet/NOTICE.txt"));
            Assert.That(names, Does.Contain("Lucide/LICENSE.txt"));
            Assert.That(names, Does.Contain("LuaCSharp/LICENSES.txt"));
            Assert.That(names.Where(n => n.EndsWith(".meta")), Is.Empty);
        }

        [Test]
        public void CopyReadsBackInTheSameOrder()
        {
            List<LicenceFiles.Entry> files = LicenceFiles.InRepository(RepositoryRoot());
            string folder = Path.Combine(Path.GetTempPath(), "OpenSkylinesLicences" + System.Guid.NewGuid().ToString("N"));
            try
            {
                LicenceFiles.CopyTo(files, folder);
                List<LicenceFiles.Entry> copied = LicenceFiles.InFolder(folder);

                Assert.That(copied.Select(e => e.Name), Is.EqualTo(files.Select(e => e.Name)));
                Assert.That(File.ReadAllText(copied[0].Path), Is.EqualTo(File.ReadAllText(files[0].Path)));
                Assert.That(copied.Count(e => !e.IsThirdParty), Is.EqualTo(2));
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        }

        [Test]
        public void ParagraphsSplitAtBlankLines()
        {
            List<string> paragraphs = LicenceFiles.Paragraphs("MIT License\r\n\r\nCopyright\nline two  \n\n\n\nEnd");

            Assert.That(paragraphs, Is.EqualTo(new[] { "MIT License", "Copyright\nline two", "End" }));
        }

        [Test]
        public void NoticesAreKnownByName()
        {
            Assert.That(LicenceFiles.IsNotice("LICENSE"), Is.True);
            Assert.That(LicenceFiles.IsNotice("licence.md"), Is.True);
            Assert.That(LicenceFiles.IsNotice("NOTICE.txt"), Is.True);
            Assert.That(LicenceFiles.IsNotice("LICENSE.txt.meta"), Is.False);
            Assert.That(LicenceFiles.IsNotice("Lua.dll"), Is.False);
        }
    }
}
