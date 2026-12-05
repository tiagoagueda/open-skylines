using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;

namespace OpenSquare.Core.Assets
{
    /// <summary>
    /// An asset package being made: a plain folder with the layout of a
    /// package, which the game can also load as it is during development.
    /// <code>
    /// manifest.toml
    /// assets/&lt;asset id&gt;/asset.toml
    /// assets/&lt;asset id&gt;/model.glb      (or .gltf with its .bin and textures)
    /// </code>
    /// The asset editor works on one of these and packs it into a
    /// <c>.osmod</c> with <see cref="Pack"/>.
    /// </summary>
    public static class AssetPackageFolder
    {
        public static string ManifestPath(string folder) => Path.Combine(folder, ModManifest.FileName);
        public static string AssetFolder(string folder, string assetId) => Path.Combine(folder, AssetDefinition.Folder, assetId);

        public static bool IsPackageFolder(string folder) => File.Exists(ManifestPath(folder));

        public static ModManifestDraft ReadManifest(string folder) =>
            ModManifestDraft.From(ModManifest.Parse(File.ReadAllText(ManifestPath(folder), Encoding.UTF8)));

        public static void WriteManifest(string folder, ModManifestDraft manifest)
        {
            Directory.CreateDirectory(folder);
            WriteText(ManifestPath(folder), manifest.ToToml());
        }

        public static void WriteAsset(string folder, AssetDefinition asset)
        {
            string dir = AssetFolder(folder, asset.Id);
            Directory.CreateDirectory(dir);
            WriteText(Path.Combine(dir, AssetDefinition.FileName), asset.ToToml());
        }

        /// <summary>Every asset in the folder, in id order.</summary>
        public static List<AssetDefinition> ReadAssets(string folder, List<string> errors = null)
        {
            if (!IsPackageFolder(folder))
            {
                return new List<AssetDefinition>();
            }

            using ModPackage package = ModPackage.Open(folder);
            return AssetDefinition.ReadAll(package, errors);
        }

        /// <summary>
        /// Copies a glTF model, and every file it refers to, into the asset's
        /// folder. A .glb is stored as model.glb; a .gltf keeps its name and
        /// its files keep their paths relative to it. Returns the model's path
        /// relative to the asset folder and lists files it needs but that are
        /// not next to it in <paramref name="missing"/>.
        /// </summary>
        public static string ImportModel(string folder, string assetId, string sourceModel, List<string> missing = null)
        {
            if (!GltfInfo.IsModelFile(sourceModel))
            {
                throw new ModException($"{Path.GetFileName(sourceModel)} is not a glTF model (.glb or .gltf)");
            }

            GltfInfo info;
            try
            {
                info = GltfInfo.ReadFile(sourceModel);
            }
            catch (Exception e) when (e is FormatException || e is IOException || e is UnauthorizedAccessException)
            {
                throw new ModException($"{Path.GetFileName(sourceModel)}: {e.Message}", e);
            }

            string dir = AssetFolder(folder, assetId);
            Directory.CreateDirectory(dir);
            bool binary = Path.GetExtension(sourceModel).Equals(".glb", StringComparison.OrdinalIgnoreCase);
            string name = binary ? "model.glb" : SafeName(Path.GetFileName(sourceModel));

            // Replacing the model: drop the previous model files, keep asset.toml.
            string sourceDirFull = Path.GetDirectoryName(Path.GetFullPath(sourceModel)) ?? ".";
            bool insideAssetFolder = Path.GetFullPath(sourceDirFull).StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase);
            foreach (string old in insideAssetFolder ? Array.Empty<string>() : Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (!Path.GetFileName(old).Equals(AssetDefinition.FileName, StringComparison.Ordinal))
                {
                    File.Delete(old);
                }
            }

            string target = Path.Combine(dir, name);
            if (!SamePath(target, sourceModel))
            {
                File.Copy(sourceModel, target, overwrite: true);
            }

            string sourceDir = Path.GetDirectoryName(Path.GetFullPath(sourceModel)) ?? ".";
            foreach (string file in info.ExternalFiles)
            {
                string from = Path.Combine(sourceDir, file.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(from))
                {
                    missing?.Add(file);
                    continue;
                }

                string to = Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to) ?? dir);
                if (!SamePath(from, to))
                {
                    File.Copy(from, to, overwrite: true);
                }
            }

            return name;
        }

        /// <summary>The model of an asset in this folder, and files it needs that are missing.</summary>
        public static GltfInfo ReadModel(string folder, AssetDefinition asset, List<string> missing)
        {
            string path = Path.Combine(AssetFolder(folder, asset.Id), asset.Model.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                return null;
            }

            GltfInfo info;
            try
            {
                info = GltfInfo.ReadFile(path);
            }
            catch (Exception e) when (e is FormatException || e is IOException || e is UnauthorizedAccessException)
            {
                // AssetChecks reports a model it cannot read.
                return null;
            }

            string modelDir = Path.GetDirectoryName(path) ?? ".";
            missing.AddRange(info.ExternalFiles.Where(f => !File.Exists(Path.Combine(modelDir, f.Replace('/', Path.DirectorySeparatorChar)))));
            return info;
        }

        /// <summary>Checks the manifest and every asset; the key "" holds the manifest's problems.</summary>
        public static Dictionary<string, List<CheckResult>> CheckAll(string folder)
        {
            var results = new Dictionary<string, List<CheckResult>>(StringComparer.Ordinal);
            var manifestProblems = new List<CheckResult>();
            results[string.Empty] = manifestProblems;
            if (!IsPackageFolder(folder))
            {
                manifestProblems.Add(new CheckResult(CheckSeverity.Error, "manifest", Translations.T("The package has no manifest.")));
                return results;
            }

            try
            {
                ModManifestDraft manifest = ReadManifest(folder);
                manifestProblems.AddRange(manifest.Validate().Select(p => new CheckResult(CheckSeverity.Error, "manifest", p)));
                if ((manifest.Kind & ModKind.Assets) == 0)
                {
                    manifestProblems.Add(new CheckResult(CheckSeverity.Error, "manifest", Translations.T("An asset package must have the kind \"assets\".")));
                }

                manifestProblems.AddRange(CheckThumbnail(folder, manifest.Thumbnail));
            }
            catch (ModException e)
            {
                manifestProblems.Add(new CheckResult(CheckSeverity.Error, "manifest", e.Message));
            }

            var errors = new List<string>();
            List<AssetDefinition> assets = ReadAssets(folder, errors);
            manifestProblems.AddRange(errors.Select(e => new CheckResult(CheckSeverity.Error, "asset", e)));
            if (assets.Count == 0 && errors.Count == 0)
            {
                manifestProblems.Add(new CheckResult(CheckSeverity.Error, "assets", Translations.T("The package has no assets yet.")));
            }

            // Its texts are English; its translations are checked (#821). Not English stops packing.
            try
            {
                using ModPackage package = ModPackage.Open(folder);
                PackageTranslationReport languages = PackageTranslations.CheckFiles(package);
                manifestProblems.AddRange(languages.Errors.Select(e => new CheckResult(CheckSeverity.Error, "languages", e)));
                manifestProblems.AddRange(languages.Warnings.Select(w => new CheckResult(CheckSeverity.Warning, "languages", w)));
            }
            catch (ModException)
            {
                // the manifest check above reports a package that cannot be opened
            }

            foreach (AssetDefinition asset in assets)
            {
                var missing = new List<string>();
                GltfInfo model = ReadModel(folder, asset, missing);
                results[asset.Id] = AssetChecks.Run(asset, model, missing);
            }

            return results;
        }

        /// <summary>
        /// The listing picture named in the manifest (#404): none is fine
        /// (players see a placeholder, and the asset editor renders one when
        /// it packs); one that is named must exist and follow
        /// <see cref="ModThumbnail.Problems"/>.
        /// </summary>
        public static List<CheckResult> CheckThumbnail(string folder, string thumbnail)
        {
            var results = new List<CheckResult>();
            if (string.IsNullOrWhiteSpace(thumbnail))
            {
                results.Add(new CheckResult(CheckSeverity.Info, "thumbnail", Translations.T("The package has no thumbnail; the game shows a placeholder.")));
                return results;
            }

            string path = Path.Combine(folder, ModPaths.Normalise(thumbnail).Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                results.Add(new CheckResult(CheckSeverity.Error, "thumbnail", Translations.T("The thumbnail {0} is missing.", thumbnail)));
                return results;
            }

            results.AddRange(ModThumbnail.Problems(File.ReadAllBytes(path)).Select(p => new CheckResult(CheckSeverity.Error, "thumbnail", p)));
            return results;
        }

        /// <summary>
        /// Writes a rendered thumbnail as <see cref="ModThumbnail.GeneratedFileName"/>
        /// and names it in <paramref name="manifest"/>, when the manifest names
        /// no picture of its own (<see cref="ModThumbnail.ShouldGenerate"/>).
        /// The caller saves the manifest. Returns whether it wrote one.
        /// </summary>
        public static bool WriteGeneratedThumbnail(string folder, ModManifestDraft manifest, byte[] png)
        {
            if (png == null || !ModThumbnail.ShouldGenerate(manifest.Thumbnail))
            {
                return false;
            }

            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, ModThumbnail.GeneratedFileName), png);
            manifest.Thumbnail = ModThumbnail.GeneratedFileName;
            return true;
        }

        /// <summary>
        /// Packs the folder into &lt;id&gt;-&lt;version&gt;.osmod in
        /// <paramref name="outputFolder"/>, after checking it. Throws
        /// <see cref="ModException"/> listing the errors when a check fails.
        /// The packed file is opened again and read back as the game would.
        /// </summary>
        public static string Pack(string folder, string outputFolder)
        {
            Dictionary<string, List<CheckResult>> checks = CheckAll(folder);
            var errors = checks.SelectMany(c => c.Value.Where(r => r.Severity == CheckSeverity.Error).Select(r => c.Key.Length == 0 ? r.Message : $"{c.Key}: {r.Message}")).ToList();
            if (errors.Count > 0)
            {
                throw new ModException("The package is not ready:\n" + string.Join("\n", errors));
            }

            ModManifestDraft manifest = ReadManifest(folder);
            string output = Path.Combine(outputFolder, manifest.PackageFileName);
            ModPackage.Pack(folder, output);

            using ModPackage packed = ModPackage.Open(output);
            var readErrors = new List<string>();
            List<AssetDefinition> assets = AssetDefinition.ReadAll(packed, readErrors);
            if (readErrors.Count > 0 || assets.Count == 0)
            {
                throw new ModException("The packed file does not read back: " + string.Join("; ", readErrors));
            }

            return output;
        }

        static string SafeName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
            {
                sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_');
            }

            return sb.ToString();
        }

        static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        static void WriteText(string path, string text) => File.WriteAllText(path, text.Replace("\r\n", "\n"), new UTF8Encoding(false));
    }
}
