using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace OpenSkylines.Core.Assets
{
    /// <summary>The desktop systems the asset editor is built for (docs/ASSETS.md, "Builds").</summary>
    public enum DesktopPlatform
    {
        Windows,
        Linux,
        MacOS,
    }

    /// <summary>
    /// What differs between the asset editor on Windows, Linux and macOS:
    /// where its player build goes, which folder is "Documents", and which
    /// folders its file browser starts from and climbs to. Kept free of
    /// Unity so the rules are tested in plain .NET; the editor build
    /// (<c>AssetEditorBuild</c>) and the program (<c>AssetEditorApp</c>,
    /// <c>FileBrowser</c>) call it.
    /// </summary>
    public static class AssetEditorPlatform
    {
        public const string ExecutableName = "OpenSkylinesAssetEditor";

        /// <summary>The system this process runs on.</summary>
        public static DesktopPlatform Current =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? DesktopPlatform.Windows
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? DesktopPlatform.MacOS
            : DesktopPlatform.Linux;

        /// <summary>
        /// Default path of the asset editor's player, relative to the project:
        /// the executable on Windows and Linux, the .app bundle on macOS. Each
        /// platform has its own folder, apart from the game's Build/&lt;target&gt;/.
        /// </summary>
        public static string BuildOutput(DesktopPlatform platform)
        {
            switch (platform)
            {
                case DesktopPlatform.Windows: return $"Build/AssetEditorWindows64/{ExecutableName}.exe";
                case DesktopPlatform.Linux: return $"Build/AssetEditorLinux64/{ExecutableName}.x86_64";
                case DesktopPlatform.MacOS: return $"Build/AssetEditorOSX/{ExecutableName}.app";
                default: throw new ArgumentOutOfRangeException(nameof(platform), platform, null);
            }
        }

        /// <summary>
        /// The user's Documents folder on this machine. Windows: the shell's
        /// Documents (which may be redirected, e.g. to OneDrive). macOS:
        /// ~/Documents. Linux: XDG_DOCUMENTS_DIR from the environment or from
        /// ~/.config/user-dirs.dirs, else ~/Documents. (.NET's MyDocuments
        /// is the home folder itself on Linux, which would put the asset
        /// workspace straight into ~.)
        /// </summary>
        public static string DocumentsFolder()
        {
            DesktopPlatform platform = Current;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
            {
                home = Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
            }

            string userDirs = null;
            if (platform == DesktopPlatform.Linux)
            {
                string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                if (string.IsNullOrEmpty(config))
                {
                    config = Path.Combine(home, ".config");
                }

                try
                {
                    string file = Path.Combine(config, "user-dirs.dirs");
                    userDirs = File.Exists(file) ? File.ReadAllText(file) : null;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    userDirs = null;
                }
            }

            return DocumentsFolder(
                platform,
                home,
                platform == DesktopPlatform.Windows ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : null,
                Environment.GetEnvironmentVariable("XDG_DOCUMENTS_DIR"),
                userDirs);
        }

        /// <summary>
        /// <see cref="DocumentsFolder()"/> from given values: <paramref name="windowsDocuments"/>
        /// is the shell's Documents folder (Windows only), <paramref name="xdgDocumentsVariable"/>
        /// the XDG_DOCUMENTS_DIR variable and <paramref name="userDirsFile"/> the text of
        /// user-dirs.dirs (Linux only; either may be null).
        /// </summary>
        public static string DocumentsFolder(DesktopPlatform platform, string home, string windowsDocuments, string xdgDocumentsVariable, string userDirsFile)
        {
            switch (platform)
            {
                case DesktopPlatform.Windows:
                    return string.IsNullOrEmpty(windowsDocuments) ? Path.Combine(home ?? string.Empty, "Documents") : windowsDocuments;
                case DesktopPlatform.Linux:
                    string xdg = ExpandHome(xdgDocumentsVariable, home) ?? ExpandHome(UserDirsValue(userDirsFile, "XDG_DOCUMENTS_DIR"), home);
                    return xdg ?? JoinUnix(home, "Documents");
                default:
                    return JoinUnix(home, "Documents");
            }
        }

        /// <summary>
        /// The value of <paramref name="key"/> in a user-dirs.dirs file
        /// (lines such as <c>XDG_DOCUMENTS_DIR="$HOME/Dokumente"</c>); null if absent.
        /// </summary>
        public static string UserDirsValue(string userDirsFile, string key)
        {
            if (string.IsNullOrEmpty(userDirsFile))
            {
                return null;
            }

            string found = null;
            foreach (string raw in userDirsFile.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || !line.StartsWith(key + "=", StringComparison.Ordinal))
                {
                    continue;
                }

                string value = line.Substring(key.Length + 1).Trim();
                if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                {
                    value = value.Substring(1, value.Length - 2);
                }

                // The last assignment wins, as when the shell sources the file.
                found = value.Length == 0 ? null : value;
            }

            return found;
        }

        /// <summary>
        /// Expands a leading <c>$HOME</c> or <c>${HOME}</c>. Only absolute
        /// results count (the XDG rule): anything else gives null.
        /// </summary>
        static string ExpandHome(string value, string home)
        {
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            foreach (string token in new[] { "${HOME}", "$HOME" })
            {
                if (value.StartsWith(token, StringComparison.Ordinal))
                {
                    value = (home ?? string.Empty).TrimEnd('/') + value.Substring(token.Length);
                    break;
                }
            }

            value = value.Length > 1 ? value.TrimEnd('/') : value;
            return value.StartsWith("/", StringComparison.Ordinal) ? value : null;
        }

        static string JoinUnix(string home, string name) => (home ?? string.Empty).TrimEnd('/') + "/" + name;

        /// <summary>
        /// The folder above <paramref name="path"/>, or null at the top
        /// (a drive such as <c>C:\</c>, or <c>/</c>). On Linux and macOS only
        /// '/' separates folders; a backslash is part of a name there.
        /// </summary>
        public static string ParentFolder(DesktopPlatform platform, string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            char[] separators = platform == DesktopPlatform.Windows ? new[] { '\\', '/' } : new[] { '/' };
            string trimmed = path.TrimEnd(separators);
            if (trimmed.Length == 0)
            {
                // "/" (or only separators): the root.
                return null;
            }

            if (platform == DesktopPlatform.Windows && trimmed.Length == 2 && trimmed[1] == ':')
            {
                // A drive.
                return null;
            }

            int cut = trimmed.LastIndexOfAny(separators);
            if (cut < 0)
            {
                return null;
            }

            if (cut == 0)
            {
                // "/home" -> "/", "\Users" -> "\".
                return trimmed.Substring(0, 1);
            }

            string parent = trimmed.Substring(0, cut);
            if (platform == DesktopPlatform.Windows && parent.Length == 2 && parent[1] == ':')
            {
                // "C:\Users" -> "C:\", not "C:" (which means the drive's current folder).
                return parent + trimmed[cut];
            }

            return parent.TrimEnd(separators).Length == 0 ? parent.Substring(0, 1) : parent;
        }

        /// <summary>
        /// The places the file browser lists above every folder. Windows: the
        /// drives. Linux and macOS: <c>/</c>, the home folder, then the
        /// mounted disks a person would look in (/media, /run/media and /mnt
        /// on Linux, /Volumes on macOS), out of <paramref name="mounts"/>
        /// (Directory.GetLogicalDrives, which there lists every mount point,
        /// /proc and /sys included).
        /// </summary>
        public static List<string> BrowserRoots(DesktopPlatform platform, IEnumerable<string> mounts, string home)
        {
            var roots = new List<string>();
            if (platform == DesktopPlatform.Windows)
            {
                foreach (string drive in mounts ?? Array.Empty<string>())
                {
                    if (!string.IsNullOrEmpty(drive) && !roots.Contains(drive))
                    {
                        roots.Add(drive);
                    }
                }

                return roots;
            }

            roots.Add("/");
            string h = string.IsNullOrEmpty(home) ? null : (home.Length > 1 ? home.TrimEnd('/') : home);
            if (h != null && !roots.Contains(h))
            {
                roots.Add(h);
            }

            string[] places = platform == DesktopPlatform.MacOS
                ? new[] { "/Volumes/" }
                : new[] { "/media/", "/run/media/", "/mnt/" };
            var disks = new List<string>();
            foreach (string mount in mounts ?? Array.Empty<string>())
            {
                if (string.IsNullOrEmpty(mount))
                {
                    continue;
                }

                string m = mount.Length > 1 ? mount.TrimEnd('/') : mount;
                foreach (string place in places)
                {
                    if (m.Length > place.Length && m.StartsWith(place, StringComparison.Ordinal) && !roots.Contains(m) && !disks.Contains(m))
                    {
                        disks.Add(m);
                    }
                }
            }

            disks.Sort(StringComparer.Ordinal);
            roots.AddRange(disks);
            return roots;
        }

        /// <summary>
        /// The game's data folder, from the asset editor's own
        /// (Application.persistentDataPath): the same company folder, the
        /// game's product name. Windows %USERPROFILE%\AppData\LocalLow\&lt;company&gt;\&lt;product&gt;,
        /// Linux ~/.config/unity3d/&lt;company&gt;/&lt;product&gt;, macOS
        /// ~/Library/Application Support/&lt;company&gt;/&lt;product&gt;: the
        /// product is the last folder on all three.
        /// </summary>
        public static string GameDataFolder(string editorDataFolder, string editorProduct, string gameProduct)
        {
            if (string.IsNullOrEmpty(editorDataFolder) || editorProduct == gameProduct)
            {
                return editorDataFolder;
            }

            string trimmed = editorDataFolder.TrimEnd('/', '\\');
            int cut = trimmed.LastIndexOfAny(new[] { '/', '\\' });
            if (cut < 0)
            {
                return gameProduct;
            }

            return trimmed.Substring(0, cut + 1) + gameProduct;
        }
    }
}
