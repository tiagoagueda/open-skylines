using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using Debug = UnityEngine.Debug;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// After a Windows player build, replaces Unity's player executable with
    /// one built from Unity's own entry point plus
    /// Tools/windows-player/ShortcutLaunchFix.cpp, so the game starts when it
    /// is launched from a shortcut (.lnk) instead of hanging (issue #1). The
    /// icon, version information and manifest are copied over from Unity's
    /// executable.
    /// <para>
    /// Needs Visual Studio (or the Build Tools) with the C++ x64 tools. Without
    /// them the build keeps Unity's executable and logs a warning.
    /// </para>
    /// </summary>
    public sealed class WindowsPlayerExecutable : IPostprocessBuildWithReport
    {
        public const string FixSource = "Tools/windows-player/ShortcutLaunchFix.cpp";

        public int callbackOrder => 100;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.StandaloneWindows64)
            {
                return;
            }

            string exe = report.summary.outputPath;
            try
            {
                string built = Compile(Path.Combine(Path.GetFullPath("Temp"), "OpenSkylinesPlayerExe"));
                CopyResources(exe, built);
                File.Copy(built, exe, true);
                Debug.Log($"OpenSkylines: {Path.GetFileName(exe)} replaced with the shortcut-launch fix ({FixSource}).");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"OpenSkylines: kept Unity's player executable, which hangs when started from a shortcut (issue #1): {e.Message}");
            }
        }

        /// <summary>Compiles the player executable in <paramref name="workFolder"/> and returns its path.</summary>
        static string Compile(string workFolder)
        {
            string vcvars = FindVcVars64()
                ?? throw new InvalidOperationException("no Visual Studio C++ x64 tools found (vcvars64.bat)");
            string unitySource = Path.Combine(
                BuildPipeline.GetPlaybackEngineDirectory(BuildTarget.StandaloneWindows64, BuildOptions.None),
                "Source", "WindowsPlayer", "WindowsPlayer", "Main.cpp");
            if (!File.Exists(unitySource))
            {
                throw new FileNotFoundException($"Unity's player source is missing: {unitySource}");
            }

            string fixSource = Path.GetFullPath(FixSource);
            if (Directory.Exists(workFolder))
            {
                Directory.Delete(workFolder, true);
            }
            Directory.CreateDirectory(workFolder);

            // The player only imports UnityMain/UnityMain2 from UnityPlayer.dll.
            File.WriteAllText(Path.Combine(workFolder, "UnityPlayer.def"), "LIBRARY UnityPlayer\r\nEXPORTS\r\n  UnityMain\r\n  UnityMain2\r\n");
            var script = new StringBuilder();
            script.AppendLine("@echo off");
            script.AppendLine($"call \"{vcvars}\" >nul || exit /b 1");
            script.AppendLine("lib /nologo /machine:x64 /def:UnityPlayer.def /out:UnityPlayer.lib || exit /b 1");
            script.AppendLine($"cl /nologo /c /O2 /MT /EHsc /W3 /DwWinMain=UnityWindowsPlayerMain /FoUnityMain.obj \"{unitySource}\" || exit /b 1");
            script.AppendLine($"cl /nologo /c /O2 /MT /EHsc /W3 /FoShortcutLaunchFix.obj \"{fixSource}\" || exit /b 1");
            script.AppendLine("link /nologo /SUBSYSTEM:WINDOWS /MANIFEST:NO /OUT:Player.exe ShortcutLaunchFix.obj UnityMain.obj UnityPlayer.lib || exit /b 1");
            File.WriteAllText(Path.Combine(workFolder, "build.cmd"), script.ToString());

            // By full path: cmd does not look in the working folder when
            // NoDefaultCurrentDirectoryInExePath is set.
            string command = Path.Combine(workFolder, "build.cmd");
            var start = new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{command}\"\"")
            {
                WorkingDirectory = workFolder,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using (Process process = Process.Start(start))
            {
                var output = new StringBuilder();
                process.OutputDataReceived += (_, e) => output.AppendLine(e.Data);
                process.ErrorDataReceived += (_, e) => output.AppendLine(e.Data);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                string exe = Path.Combine(workFolder, "Player.exe");
                if (process.ExitCode != 0 || !File.Exists(exe))
                {
                    throw new InvalidOperationException($"compiling the player executable failed (exit {process.ExitCode}):\n{output}");
                }
                return exe;
            }
        }

        static string FindVcVars64()
        {
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string vswhere = Path.Combine(programFilesX86, "Microsoft Visual Studio", "Installer", "vswhere.exe");
            if (File.Exists(vswhere))
            {
                var start = new ProcessStartInfo(vswhere,
                    "-latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                };
                using (Process process = Process.Start(start))
                {
                    string installation = process.StandardOutput.ReadToEnd().Trim();
                    process.WaitForExit();
                    string vcvars = Path.Combine(installation, "VC", "Auxiliary", "Build", "vcvars64.bat");
                    if (installation.Length > 0 && File.Exists(vcvars))
                    {
                        return vcvars;
                    }
                }
            }
            return null;
        }

        // ---- Resources: icon, version information, manifest ----

        sealed class Resource
        {
            public IntPtr Type;
            public IntPtr Name;
            public ushort Language;
            public byte[] Data;
        }

        /// <summary>Copies every resource of <paramref name="from"/> into <paramref name="to"/>.</summary>
        static void CopyResources(string from, string to)
        {
            var resources = new List<Resource>();
            var strings = new List<IntPtr>();
            IntPtr module = LoadLibraryExW(from, IntPtr.Zero, LoadLibraryAsDatafile | LoadLibraryAsImageResource);
            if (module == IntPtr.Zero)
            {
                throw new InvalidOperationException($"cannot read the resources of {from} (error {Marshal.GetLastWin32Error()})");
            }
            try
            {
                EnumResourceTypesW(module, (m, type, _) =>
                {
                    IntPtr typeId = Keep(type, strings);
                    EnumResourceNamesW(m, type, (m2, t2, name, __) =>
                    {
                        IntPtr nameId = Keep(name, strings);
                        EnumResourceLanguagesW(m2, t2, name, (m3, t3, n3, language, ___) =>
                        {
                            IntPtr found = FindResourceExW(m3, t3, n3, language);
                            int size = (int)SizeofResource(m3, found);
                            var data = new byte[size];
                            Marshal.Copy(LockResource(LoadResource(m3, found)), data, 0, size);
                            resources.Add(new Resource { Type = typeId, Name = nameId, Language = language, Data = data });
                            return true;
                        }, IntPtr.Zero);
                        return true;
                    }, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
            }
            finally
            {
                FreeLibrary(module);
            }

            try
            {
                IntPtr update = BeginUpdateResourceW(to, false);
                if (update == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"cannot write resources to {to} (error {Marshal.GetLastWin32Error()})");
                }
                foreach (Resource resource in resources)
                {
                    if (!UpdateResourceW(update, resource.Type, resource.Name, resource.Language, resource.Data, (uint)resource.Data.Length))
                    {
                        int error = Marshal.GetLastWin32Error();
                        EndUpdateResourceW(update, true);
                        throw new InvalidOperationException($"cannot copy a resource to {to} (error {error})");
                    }
                }
                if (!EndUpdateResourceW(update, false))
                {
                    throw new InvalidOperationException($"cannot save resources to {to} (error {Marshal.GetLastWin32Error()})");
                }
            }
            finally
            {
                foreach (IntPtr s in strings)
                {
                    Marshal.FreeHGlobal(s);
                }
            }
        }

        /// <summary>Resource types and names are small integers or strings that only live during enumeration.</summary>
        static IntPtr Keep(IntPtr id, List<IntPtr> strings)
        {
            if (((ulong)id.ToInt64() >> 16) == 0)
            {
                return id;
            }
            IntPtr copy = Marshal.StringToHGlobalUni(Marshal.PtrToStringUni(id));
            strings.Add(copy);
            return copy;
        }

        const uint LoadLibraryAsDatafile = 0x2;
        const uint LoadLibraryAsImageResource = 0x20;

        delegate bool EnumTypes(IntPtr module, IntPtr type, IntPtr param);
        delegate bool EnumNames(IntPtr module, IntPtr type, IntPtr name, IntPtr param);
        delegate bool EnumLanguages(IntPtr module, IntPtr type, IntPtr name, ushort language, IntPtr param);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll")]
        static extern bool FreeLibrary(IntPtr module);

        [DllImport("kernel32.dll")]
        static extern bool EnumResourceTypesW(IntPtr module, EnumTypes callback, IntPtr param);

        [DllImport("kernel32.dll")]
        static extern bool EnumResourceNamesW(IntPtr module, IntPtr type, EnumNames callback, IntPtr param);

        [DllImport("kernel32.dll")]
        static extern bool EnumResourceLanguagesW(IntPtr module, IntPtr type, IntPtr name, EnumLanguages callback, IntPtr param);

        [DllImport("kernel32.dll")]
        static extern IntPtr FindResourceExW(IntPtr module, IntPtr type, IntPtr name, ushort language);

        [DllImport("kernel32.dll")]
        static extern uint SizeofResource(IntPtr module, IntPtr resource);

        [DllImport("kernel32.dll")]
        static extern IntPtr LoadResource(IntPtr module, IntPtr resource);

        [DllImport("kernel32.dll")]
        static extern IntPtr LockResource(IntPtr data);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr BeginUpdateResourceW(string file, bool deleteExisting);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool UpdateResourceW(IntPtr update, IntPtr type, IntPtr name, ushort language, byte[] data, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool EndUpdateResourceW(IntPtr update, bool discard);
    }
}
