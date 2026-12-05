using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Modding;

namespace OpenSquare.Sign
{
    /// <summary>
    /// <c>ossign check PACKAGE [--git] [--require-signature] [--trusted FILE]</c>:
    /// the game's own checks on a package folder or <c>.osmod</c>, for authors
    /// and for CI in content repositories (docs/MODDING.md "Checking a package").
    /// <list type="bullet">
    /// <item>the package opens as the game opens it (manifest, paths);</item>
    /// <item>with <c>--git</c>, what "Add from git" checks (<see cref="GitPackageCheck"/>:
    /// no symbolic links, no Git LFS pointers, at most 1 GB);</item>
    /// <item>when it has an <c>assets/</c> folder, the asset editor's checks of
    /// the manifest and every asset (<see cref="AssetPackageFolder.CheckAll"/>);
    /// otherwise the thumbnail check;</item>
    /// <item>its texts are English and its <c>languages/*.po</c> files are
    /// sound (<see cref="PackageTranslations"/>, #821): not English is an
    /// error, a broken translation entry a warning;</item>
    /// <item>its signature: broken is an error; unsigned a warning, or an error
    /// with <c>--require-signature</c>.</item>
    /// </list>
    /// Prints one line per finding ("error", "warning" or "info") and returns
    /// 1 when there is an error, else 0.
    /// </summary>
    public static class PackageCheck
    {
        public static int Run(string path, bool git, bool requireSignature, string trustedFile)
        {
            var errors = new List<string>();
            var warnings = new List<string>();
            var infos = new List<string>();
            string extracted = null;
            try
            {
                string folder = path;
                if (git)
                {
                    if (!Directory.Exists(path))
                    {
                        errors.Add("--git checks a folder (a clone of the repository)");
                        return Report(path, errors, warnings, infos);
                    }

                    string problem = GitPackageCheck.Check(path, out _);
                    if (problem != null) errors.Add("git install: " + problem);
                }

                ModPackage package;
                try
                {
                    package = ModPackage.Open(path);
                }
                catch (ModException e)
                {
                    errors.Add(e.Message);
                    return Report(path, errors, warnings, infos);
                }

                using (package)
                {
                    infos.Add($"{package.Manifest.Id} {package.Manifest.Version}");
                    if (!Directory.Exists(path))
                    {
                        extracted = Path.Combine(Path.GetTempPath(), "ossign-check-" + Guid.NewGuid().ToString("N"));
                        // ExtractToDirectory refuses entries that would land outside the folder.
                        ZipFile.ExtractToDirectory(path, extracted);
                        folder = extracted;
                    }

                    IEnumerable<CheckResult> results;
                    if (Directory.Exists(Path.Combine(folder, "assets")))
                    {
                        results = AssetPackageFolder.CheckAll(folder).SelectMany(kv =>
                            kv.Value.Select(r => new CheckResult(r.Severity, r.Code, kv.Key.Length == 0 ? r.Message : $"{kv.Key}: {r.Message}")));
                    }
                    else
                    {
                        // The asset checks above refuse core.* ids themselves.
                        if (package.Manifest.Id.StartsWith("core.", StringComparison.Ordinal))
                        {
                            errors.Add("manifest: core.* ids belong to the game's own packages");
                        }

                        results = AssetPackageFolder.CheckThumbnail(folder, package.Manifest.Thumbnail);
                    }

                    foreach (CheckResult r in results)
                    {
                        string line = $"{r.Code}: {r.Message}";
                        switch (r.Severity)
                        {
                            case CheckSeverity.Error: errors.Add(line); break;
                            case CheckSeverity.Warning: warnings.Add(line); break;
                            default: infos.Add(line); break;
                        }
                    }

                    // The game's verification on this build (#409): manifest, listed files, presets, assets, Lua plugins' game API.
                    ModVerificationResult verified = ModVerification.Verify(package);
                    foreach (string f in verified.Failures) errors.Add("verify: " + f);
                    foreach (string l in verified.Log)
                    {
                        // Broken translation entries warn (#821): the game leaves them out.
                        if (l.StartsWith("warning: ", StringComparison.Ordinal)) warnings.Add("verify: " + l.Substring("warning: ".Length));
                        else infos.Add("verify: " + l);
                    }

                    ModTrust trust = trustedFile != null ? ModTrust.Load(trustedFile) : ModTrust.GameOnly();
                    ModSignatureReport report = ModSigning.Verify(package, trust);
                    switch (report.Status)
                    {
                        case ModSignatureStatus.Trusted:
                            infos.Add($"signed by a trusted key ({report.TrustedAs}), signer \"{report.Signer}\", key {report.Fingerprint}");
                            break;
                        case ModSignatureStatus.UnknownKey:
                            infos.Add($"signed, signer \"{report.Signer}\", key {report.Fingerprint}");
                            break;
                        case ModSignatureStatus.Unsigned:
                            (requireSignature ? errors : warnings).Add("unsigned");
                            break;
                        default:
                            errors.Add("signature broken: " + report.Problem);
                            break;
                    }
                }

                return Report(path, errors, warnings, infos);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                errors.Add(e.Message);
                return Report(path, errors, warnings, infos);
            }
            finally
            {
                if (extracted != null && Directory.Exists(extracted))
                {
                    try
                    {
                        Directory.Delete(extracted, true);
                    }
                    catch (IOException)
                    {
                    }
                }
            }
        }

        static int Report(string path, List<string> errors, List<string> warnings, List<string> infos)
        {
            foreach (string i in infos) Console.WriteLine($"{path}: info: {i}");
            foreach (string w in warnings) Console.WriteLine($"{path}: warning: {w}");
            foreach (string e in errors) Console.WriteLine($"{path}: error: {e}");
            Console.WriteLine(errors.Count == 0 ? $"{path}: ok" : $"{path}: {errors.Count} error(s)");
            return errors.Count == 0 ? 0 : 1;
        }
    }
}
