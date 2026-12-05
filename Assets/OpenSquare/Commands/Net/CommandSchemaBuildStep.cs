#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace OpenSquare.Commands.Net
{
    /// <summary>
    /// After every player build, writes the editor's command manifest
    /// (<see cref="CommandCodec.GameManifest"/>) into the player's
    /// StreamingAssets. The player compares it with its own at the codec's
    /// first use and refuses to send or read commands when code stripping took
    /// a command or a field (docs/ARCHITECTURE.md, "Commands on the wire").
    /// Editor-only; it lives here, not in OpenSquare.Editor, because that
    /// assembly does not reference the commands.
    /// </summary>
    sealed class CommandSchemaBuildStep : IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPostprocessBuild(BuildReport report)
        {
            string streaming = StreamingAssetsFolder(report);
            if (streaming == null)
            {
                Debug.LogWarning($"OpenSquare: {report.summary.platform} is not a desktop player; no {CommandCodec.ManifestFileName} written.");
                return;
            }

            Directory.CreateDirectory(streaming);
            File.WriteAllText(Path.Combine(streaming, CommandCodec.ManifestFileName), CommandCodec.GameManifest());
            Debug.Log($"OpenSquare: wrote {CommandCodec.ManifestFileName} ({CommandCodec.Schema.CommandTypes.Count} commands) into the build.");
        }

        // As PackBasePackages.StreamingAssetsFolder (OpenSquare.Editor), which this assembly cannot see.
        static string StreamingAssetsFolder(BuildReport report)
        {
            string output = report.summary.outputPath;
            switch (report.summary.platform)
            {
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                case BuildTarget.StandaloneLinux64:
                    return Path.Combine(Path.GetDirectoryName(output), Path.GetFileNameWithoutExtension(output) + "_Data", "StreamingAssets");
                case BuildTarget.StandaloneOSX:
                    return Path.Combine(output, "Contents", "Resources", "Data", "StreamingAssets");
                default:
                    return null;
            }
        }
    }
}
#endif
