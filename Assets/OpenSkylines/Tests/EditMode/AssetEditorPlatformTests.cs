using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Tests
{
    /// <summary>The asset editor's per-system rules: build paths, Documents, the file browser's folders (issue #369).</summary>
    public class AssetEditorPlatformTests
    {
        [Test]
        public void EachSystemBuildsToItsOwnFolder()
        {
            Assert.AreEqual("Build/AssetEditorWindows64/OpenSkylinesAssetEditor.exe", AssetEditorPlatform.BuildOutput(DesktopPlatform.Windows));
            Assert.AreEqual("Build/AssetEditorLinux64/OpenSkylinesAssetEditor.x86_64", AssetEditorPlatform.BuildOutput(DesktopPlatform.Linux));
            Assert.AreEqual("Build/AssetEditorOSX/OpenSkylinesAssetEditor.app", AssetEditorPlatform.BuildOutput(DesktopPlatform.MacOS));

            // Never in the game's Build/<target>/ folders.
            foreach (DesktopPlatform p in new[] { DesktopPlatform.Windows, DesktopPlatform.Linux, DesktopPlatform.MacOS })
            {
                StringAssert.StartsWith("Build/AssetEditor", AssetEditorPlatform.BuildOutput(p));
            }
        }

        [Test]
        public void TheCurrentSystemIsOneOfTheThree()
        {
            DesktopPlatform current = AssetEditorPlatform.Current;
            Assert.That(current, Is.EqualTo(DesktopPlatform.Windows).Or.EqualTo(DesktopPlatform.Linux).Or.EqualTo(DesktopPlatform.MacOS));
            Assert.IsNotEmpty(AssetEditorPlatform.DocumentsFolder());
        }

        [Test]
        public void WindowsDocumentsIsTheShellFolder()
        {
            Assert.AreEqual(@"D:\OneDrive\Documents", AssetEditorPlatform.DocumentsFolder(DesktopPlatform.Windows, @"C:\Users\ana", @"D:\OneDrive\Documents", "/ignored", null));
        }

        [Test]
        public void MacDocumentsIsUnderHome()
        {
            Assert.AreEqual("/Users/ana/Documents", AssetEditorPlatform.DocumentsFolder(DesktopPlatform.MacOS, "/Users/ana", null, null, null));
            Assert.AreEqual("/Users/ana/Documents", AssetEditorPlatform.DocumentsFolder(DesktopPlatform.MacOS, "/Users/ana/", null, null, null));
        }

        [Test]
        public void LinuxDocumentsFollowsTheXdgUserDirs()
        {
            const string userDirs = "# This file is written by xdg-user-dirs-update\n" +
                                    "XDG_DESKTOP_DIR=\"$HOME/Schreibtisch\"\n" +
                                    "XDG_DOCUMENTS_DIR=\"$HOME/Dokumente\"\n";
            Assert.AreEqual("/home/ana/Dokumente", AssetEditorPlatform.DocumentsFolder(DesktopPlatform.Linux, "/home/ana", null, null, userDirs));

            // The variable wins over the file; ${HOME} and absolute paths work too.
            Assert.AreEqual("/home/ana/Docs", AssetEditorPlatform.DocumentsFolder(DesktopPlatform.Linux, "/home/ana", null, "${HOME}/Docs", userDirs));
            Assert.AreEqual("/data/docs", AssetEditorPlatform.DocumentsFolder(DesktopPlatform.Linux, "/home/ana", null, "/data/docs/", userDirs));

            // Nothing set, or nothing usable: ~/Documents, never the home folder itself.
            Assert.AreEqual("/home/ana/Documents", AssetEditorPlatform.DocumentsFolder(DesktopPlatform.Linux, "/home/ana", null, null, null));
            Assert.AreEqual("/home/ana/Documents", AssetEditorPlatform.DocumentsFolder(DesktopPlatform.Linux, "/home/ana", null, "relative/docs", "XDG_DOCUMENTS_DIR=\"\"\n"));
        }

        [Test]
        public void UserDirsTakesTheLastAssignmentAndSkipsComments()
        {
            const string text = "#XDG_DOCUMENTS_DIR=\"$HOME/no\"\r\nXDG_DOCUMENTS_DIR=\"$HOME/first\"\r\nXDG_DOCUMENTS_DIR=$HOME/last\r\nXDG_MUSIC_DIR=\"$HOME/Music\"\r\n";
            Assert.AreEqual("$HOME/last", AssetEditorPlatform.UserDirsValue(text, "XDG_DOCUMENTS_DIR"));
            Assert.AreEqual("$HOME/Music", AssetEditorPlatform.UserDirsValue(text, "XDG_MUSIC_DIR"));
            Assert.IsNull(AssetEditorPlatform.UserDirsValue(text, "XDG_VIDEOS_DIR"));
            Assert.IsNull(AssetEditorPlatform.UserDirsValue(null, "XDG_DOCUMENTS_DIR"));
        }

        [Test]
        public void ParentFolderStopsAtTheTop()
        {
            Assert.AreEqual(@"C:\Users", AssetEditorPlatform.ParentFolder(DesktopPlatform.Windows, @"C:\Users\ana"));
            Assert.AreEqual(@"C:\Users", AssetEditorPlatform.ParentFolder(DesktopPlatform.Windows, @"C:\Users\ana\"));
            Assert.AreEqual(@"C:\", AssetEditorPlatform.ParentFolder(DesktopPlatform.Windows, @"C:\Users"));
            Assert.AreEqual("C:/", AssetEditorPlatform.ParentFolder(DesktopPlatform.Windows, "C:/Users"));
            Assert.IsNull(AssetEditorPlatform.ParentFolder(DesktopPlatform.Windows, @"C:\"));
            Assert.IsNull(AssetEditorPlatform.ParentFolder(DesktopPlatform.Windows, "C:"));

            foreach (DesktopPlatform unix in new[] { DesktopPlatform.Linux, DesktopPlatform.MacOS })
            {
                Assert.AreEqual("/home", AssetEditorPlatform.ParentFolder(unix, "/home/ana"));
                Assert.AreEqual("/home", AssetEditorPlatform.ParentFolder(unix, "/home/ana/"));
                Assert.AreEqual("/", AssetEditorPlatform.ParentFolder(unix, "/home"));
                Assert.IsNull(AssetEditorPlatform.ParentFolder(unix, "/"));
                Assert.IsNull(AssetEditorPlatform.ParentFolder(unix, string.Empty));

                // A backslash is part of a name there, not a separator.
                Assert.AreEqual("/home", AssetEditorPlatform.ParentFolder(unix, @"/home/a\b"));
            }
        }

        [Test]
        public void WindowsRootsAreTheDrives()
        {
            List<string> roots = AssetEditorPlatform.BrowserRoots(DesktopPlatform.Windows, new[] { @"C:\", @"D:\", @"C:\" }, @"C:\Users\ana");
            CollectionAssert.AreEqual(new[] { @"C:\", @"D:\" }, roots);
        }

        [Test]
        public void LinuxRootsAreRootHomeAndRemovableDisks()
        {
            string[] mounts = { "/", "/proc", "/sys", "/dev", "/run", "/boot/efi", "/media/ana/USB", "/mnt/data", "/run/media/ana/Card", "/snap/core/123", "/home" };
            List<string> roots = AssetEditorPlatform.BrowserRoots(DesktopPlatform.Linux, mounts, "/home/ana");
            CollectionAssert.AreEqual(new[] { "/", "/home/ana", "/media/ana/USB", "/mnt/data", "/run/media/ana/Card" }, roots);
            Assert.That(roots, Has.No.Member("/proc"));
        }

        [Test]
        public void MacRootsAreRootHomeAndVolumes()
        {
            string[] mounts = { "/", "/dev", "/System/Volumes/Data", "/Volumes/Backup", "/Volumes/USB/" };
            List<string> roots = AssetEditorPlatform.BrowserRoots(DesktopPlatform.MacOS, mounts, "/Users/ana");
            CollectionAssert.AreEqual(new[] { "/", "/Users/ana", "/Volumes/Backup", "/Volumes/USB" }, roots);
        }

        [Test]
        public void GameDataFolderIsTheEditorsSibling()
        {
            const string editor = "OpenSkylines Asset Editor";
            Assert.AreEqual("C:/Users/ana/AppData/LocalLow/OpenSkylines/OpenSkylines",
                AssetEditorPlatform.GameDataFolder("C:/Users/ana/AppData/LocalLow/OpenSkylines/OpenSkylines Asset Editor", editor, "OpenSkylines"));
            Assert.AreEqual("/home/ana/.config/unity3d/OpenSkylines/OpenSkylines",
                AssetEditorPlatform.GameDataFolder("/home/ana/.config/unity3d/OpenSkylines/OpenSkylines Asset Editor", editor, "OpenSkylines"));
            Assert.AreEqual("/Users/ana/Library/Application Support/OpenSkylines/OpenSkylines",
                AssetEditorPlatform.GameDataFolder("/Users/ana/Library/Application Support/OpenSkylines/OpenSkylines Asset Editor/", editor, "OpenSkylines"));

            // In the game's own build (or the Unity editor), the folder is already the game's.
            Assert.AreEqual("/home/ana/.config/unity3d/OpenSkylines/OpenSkylines",
                AssetEditorPlatform.GameDataFolder("/home/ana/.config/unity3d/OpenSkylines/OpenSkylines", "OpenSkylines", "OpenSkylines"));
        }
    }
}
