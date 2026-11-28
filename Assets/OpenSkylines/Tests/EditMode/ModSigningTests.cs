using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>Package signing (#361): signatures in packages, verification, trust, and what loads.</summary>
    public class ModSigningTests
    {
        const string Manifest = "id = \"tiago.signed-props\"\nname = \"Signed props\"\nversion = \"1.0.0\"\n";

        static ModSigningKey s_Key;
        static ModSigningKey s_Other;

        // Keys are made fresh for the run (2048 bits, the smallest accepted, to keep the tests quick); no private key lives in the repository.
        static ModSigningKey Key => s_Key ??= ModSigningKey.Generate("Tiago", 2048);
        static ModSigningKey Other => s_Other ??= ModSigningKey.Generate("Someone else", 2048);

        static Dictionary<string, byte[]> Files(params (string Path, string Text)[] files)
        {
            var d = new Dictionary<string, byte[]>();
            foreach ((string path, string text) in files) d[path] = Encoding.UTF8.GetBytes(text);
            return d;
        }

        static Dictionary<string, byte[]> BaseFiles() => Files(("assets/bench/asset.toml", "type = \"prop\"\n"), ("thumbnail.png", "not really a picture"));

        /// <summary>A package with its files plus a signature made over exactly those files.</summary>
        static ModPackage Signed(ModSigningKey key, Dictionary<string, byte[]> files, Action<Dictionary<string, byte[]>> tamper = null)
        {
            string signature;
            using (ModPackage unsigned = ModPackage.FromMemoryBinary(Manifest, files))
            {
                signature = ModSigning.CreateSignature(unsigned, key);
            }

            var withSignature = new Dictionary<string, byte[]>(files) { [ModSigning.FileName] = Encoding.UTF8.GetBytes(signature) };
            tamper?.Invoke(withSignature);
            return ModPackage.FromMemoryBinary(Manifest, withSignature);
        }

        static ModTrust Trusting(ModSigningKey key, string name = "Tiago (checked)")
        {
            ModTrust trust = ModTrust.GameOnly();
            trust.Trust(key.PublicKey.Fingerprint, name);
            return trust;
        }

        [Test]
        public void UnsignedPackagesSayUnsigned()
        {
            using ModPackage package = ModPackage.FromMemoryBinary(Manifest, BaseFiles());
            ModSignatureReport report = ModSigning.Verify(package, ModTrust.GameOnly());
            Assert.That(report.Status, Is.EqualTo(ModSignatureStatus.Unsigned));
            Assert.That(report.IsValid, Is.False);
        }

        [Test]
        public void ASignedPackageVerifiesAndShowsWhetherItsKeyIsTrusted()
        {
            using ModPackage package = Signed(Key, BaseFiles());

            ModSignatureReport unknown = ModSigning.Verify(package, ModTrust.GameOnly());
            Assert.That(unknown.Status, Is.EqualTo(ModSignatureStatus.UnknownKey), unknown.ToString());
            Assert.That(unknown.Signer, Is.EqualTo("Tiago"));
            Assert.That(unknown.Fingerprint, Is.EqualTo(Key.PublicKey.Fingerprint));
            Assert.That(unknown.Fingerprint.Length, Is.EqualTo(64));

            ModSignatureReport trusted = ModSigning.Verify(package, Trusting(Key));
            Assert.That(trusted.Status, Is.EqualTo(ModSignatureStatus.Trusted), trusted.ToString());
            Assert.That(trusted.TrustedAs, Is.EqualTo("Tiago (checked)"));

            Assert.That(ModSigning.Verify(package, Trusting(Other)).Status, Is.EqualTo(ModSignatureStatus.UnknownKey));
        }

        [Test]
        public void ChangingAddingOrRemovingAFileBreaksTheSignature()
        {
            var tampers = new List<Action<Dictionary<string, byte[]>>>
            {
                f => f["assets/bench/asset.toml"] = Encoding.UTF8.GetBytes("type = \"building\"\n"),
                f => f["plugins/evil.lua"] = Encoding.UTF8.GetBytes("os.exit()"),
                f => f.Remove("thumbnail.png"),
                f => f["Assets/bench/asset.toml"] = f["assets/bench/asset.toml"],
            };

            foreach (Action<Dictionary<string, byte[]>> tamper in tampers)
            {
                using ModPackage package = Signed(Key, BaseFiles(), tamper);
                ModSignatureReport report = ModSigning.Verify(package, Trusting(Key));
                Assert.That(report.Status, Is.EqualTo(ModSignatureStatus.Invalid), report.ToString());
                Assert.That(report.Problem, Does.Contain("changed after it was signed"));
            }
        }

        [Test]
        public void TheManifestAndTheSignerNameAreCovered()
        {
            // A changed manifest (another package's id) is a changed file.
            string signature;
            using (ModPackage original = ModPackage.FromMemoryBinary(Manifest, BaseFiles()))
            {
                signature = ModSigning.CreateSignature(original, Key);
            }

            var files = BaseFiles();
            files[ModSigning.FileName] = Encoding.UTF8.GetBytes(signature);
            using (ModPackage renamed = ModPackage.FromMemoryBinary(Manifest.Replace("1.0.0", "9.0.0"), files))
            {
                Assert.That(ModSigning.Verify(renamed, ModTrust.GameOnly()).Status, Is.EqualTo(ModSignatureStatus.Invalid));
            }

            // Claiming another signer name breaks it too.
            files[ModSigning.FileName] = Encoding.UTF8.GetBytes(signature.Replace("signer = \"Tiago\"", "signer = \"Open Skylines\""));
            using ModPackage impostor = ModPackage.FromMemoryBinary(Manifest, files);
            Assert.That(ModSigning.Verify(impostor, ModTrust.GameOnly()).Status, Is.EqualTo(ModSignatureStatus.Invalid));
        }

        [Test]
        public void ASignatureWithAnotherKeySwappedInFails()
        {
            // Replacing the key with a trusted one, keeping the signature, does not make it trusted.
            using ModPackage package = Signed(Other, BaseFiles(), f =>
            {
                string text = Encoding.UTF8.GetString(f[ModSigning.FileName]);
                text = text.Replace(Other.PublicKey.Text, Key.PublicKey.Text);
                f[ModSigning.FileName] = Encoding.UTF8.GetBytes(text);
            });
            Assert.That(ModSigning.Verify(package, Trusting(Key)).Status, Is.EqualTo(ModSignatureStatus.Invalid));
        }

        [Test]
        public void MalformedSignatureFilesAreInvalidNotErrors()
        {
            string[] broken =
            {
                "this is not toml = = =",
                "format = 2\n",
                "format = 1\nalgorithm = \"md5\"\n",
                "format = 1\nalgorithm = \"rsa-pkcs1-sha256\"\nsigner = \"x\"\nkey = \"rsa:AQAB:AAAA\"\nsignature = \"AAAA\"\n",
                $"format = 1\nalgorithm = \"rsa-pkcs1-sha256\"\nsigner = \"x\"\nkey = \"{Key.PublicKey.Text}\"\nsignature = \"not base64!\"\n",
                $"format = 1\nalgorithm = \"rsa-pkcs1-sha256\"\nsigner = \"x\"\nkey = \"{Key.PublicKey.Text}\"\nsignature = \"AAAA\"\n",
                $"format = 1\nalgorithm = \"rsa-pkcs1-sha256\"\nkey = \"{Key.PublicKey.Text}\"\nsignature = \"AAAA\"\n",
            };

            foreach (string text in broken)
            {
                var files = BaseFiles();
                files[ModSigning.FileName] = Encoding.UTF8.GetBytes(text);
                using ModPackage package = ModPackage.FromMemoryBinary(Manifest, files);
                Assert.That(ModSigning.Verify(package, ModTrust.GameOnly()).Status, Is.EqualTo(ModSignatureStatus.Invalid), text);
            }
        }

        [Test]
        public void SigningRefusesAPackageCarryingAPrivateKey()
        {
            var files = BaseFiles();
            files["notes/key.txt"] = Encoding.UTF8.GetBytes(Key.ToFileText());
            using ModPackage package = ModPackage.FromMemoryBinary(Manifest, files);
            Assert.Throws<ModException>(() => ModSigning.CreateSignature(package, Key));

            var named = BaseFiles();
            named["me.oskey"] = Encoding.UTF8.GetBytes("anything");
            using ModPackage second = ModPackage.FromMemoryBinary(Manifest, named);
            Assert.Throws<ModException>(() => ModSigning.CreateSignature(second, Key));
        }

        [Test]
        public void KeyFilesRoundTripAndKeepTheirFingerprint()
        {
            string text = Key.ToFileText();
            Assert.That(text, Does.StartWith(ModSigningKey.FileMarker));
            Assert.That(text, Does.Contain(Key.PublicKey.Fingerprint));
            ModSigningKey back = ModSigningKey.Parse(text);
            Assert.That(back.Signer, Is.EqualTo("Tiago"));
            Assert.That(back.PublicKey.Fingerprint, Is.EqualTo(Key.PublicKey.Fingerprint));

            // A key read back signs packages the original's fingerprint verifies.
            using ModPackage package = Signed(back, BaseFiles());
            Assert.That(ModSigning.Verify(package, Trusting(Key)).Status, Is.EqualTo(ModSignatureStatus.Trusted));

            // Mismatched halves are refused.
            string otherModulus = Convert.ToBase64String(Other.PublicKey.Modulus);
            string mine = Convert.ToBase64String(Key.PublicKey.Modulus);
            Assert.Throws<ModException>(() => ModSigningKey.Parse(text.Replace(mine, otherModulus)));
            Assert.Throws<ModException>(() => ModSigningKey.Parse("format = 1\nsigner = \"x\"\n"));
        }

        [Test]
        public void PublicKeysParseCanonicallyAndRejectWeakOnes()
        {
            Assert.That(ModPublicKey.TryParse(Key.PublicKey.Text, out ModPublicKey parsed, out _), Is.True);
            Assert.That(parsed.Fingerprint, Is.EqualTo(Key.PublicKey.Fingerprint));
            Assert.That(parsed.Bits, Is.EqualTo(2048));

            Assert.That(ModPublicKey.TryParse("ecdsa:abc", out _, out _), Is.False);
            Assert.That(ModPublicKey.TryParse("rsa:AQAB:" + Convert.ToBase64String(new byte[128]), out _, out string weak), Is.False);
            Assert.That(weak, Does.Contain("bits"));
            Assert.That(ModPublicKey.ShortFingerprint("0123456789abcdef0123"), Is.EqualTo("0123 4567 89ab cdef"));
        }

        [Test]
        public void TrustedKeysFileRoundTripsAndSkipsBadEntries()
        {
            ModTrust trust = Trusting(Key, "Tiago, met at the meetup");
            string toml = trust.ToToml();

            ModTrust back = ModTrust.GameOnly();
            back.Read(toml + "\n[not-a-fingerprint]\nname = \"x\"\n");
            Assert.That(back.IsTrusted(Key.PublicKey.Fingerprint), Is.True);
            Assert.That(back.NameOf(Key.PublicKey.Fingerprint), Is.EqualTo("Tiago, met at the meetup"));
            Assert.That(back.PlayerKeys.Count(), Is.EqualTo(1));

            Assert.That(back.Forget(Key.PublicKey.Fingerprint), Is.True);
            Assert.That(back.IsTrusted(Key.PublicKey.Fingerprint), Is.False);
            Assert.Throws<ModException>(() => back.Trust("abc", "x"));

            string folder = Path.Combine(Path.GetTempPath(), "os-trust-" + Guid.NewGuid().ToString("N"));
            try
            {
                string file = Path.Combine(folder, ModTrust.FileName);
                trust.Save(file);
                Assert.That(ModTrust.Load(file).IsTrusted(Key.PublicKey.Fingerprint), Is.True);
                File.WriteAllText(file, "[[broken");
                Assert.That(ModTrust.Load(file).IsTrusted(Key.PublicKey.Fingerprint), Is.False);
                Assert.That(ModTrust.Load(Path.Combine(folder, "missing.toml")).PlayerKeys, Is.Empty);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void TrustingAfterAVerifyIsSeen()
        {
            using ModPackage package = Signed(Key, BaseFiles());
            ModTrust trust = ModTrust.GameOnly();
            Assert.That(ModSigning.Verify(package, trust).Status, Is.EqualTo(ModSignatureStatus.UnknownKey));
            trust.Trust(Key.PublicKey.Fingerprint, "Tiago");
            Assert.That(ModSigning.Verify(package, trust).Status, Is.EqualTo(ModSignatureStatus.Trusted));
            trust.Forget(Key.PublicKey.Fingerprint);
            Assert.That(ModSigning.Verify(package, trust).Status, Is.EqualTo(ModSignatureStatus.UnknownKey));
        }

        [Test]
        public void BrokenPackagesAreLeftOutOfTheInstalledSet()
        {
            var packages = new List<ModPackage>
            {
                ModPackage.FromMemoryBinary(Manifest.Replace("signed-props", "plain"), BaseFiles()),
                Signed(Key, BaseFiles()),
                Signed(Key, BaseFiles(), f => f["thumbnail.png"] = new byte[] { 1, 2, 3 }),
            };
            var errors = new List<string>();
            List<ModPackage> kept = ModSigning.DropInvalid(packages, ModTrust.GameOnly(), errors);
            Assert.That(kept.Count, Is.EqualTo(2));
            Assert.That(errors.Count, Is.EqualTo(1));
            Assert.That(errors[0], Does.Contain("signature is broken"));
            foreach (ModPackage p in kept) p.Dispose();
        }

        [Test]
        public void CSharpRunsOnlyFromTrustedSigners()
        {
            string csharp = Manifest + "kind = [\"assets\", \"csharp\"]\n";
            string signature;
            using (ModPackage unsigned = ModPackage.FromMemoryBinary(csharp, BaseFiles()))
            {
                Assert.That(ModSigning.MayRunCSharp(unsigned, Trusting(Key)), Is.False);
                signature = ModSigning.CreateSignature(unsigned, Key);
            }

            var files = BaseFiles();
            files[ModSigning.FileName] = Encoding.UTF8.GetBytes(signature);
            using ModPackage signed = ModPackage.FromMemoryBinary(csharp, files);
            Assert.That(ModSigning.MayRunCSharp(signed, ModTrust.GameOnly()), Is.False);
            Assert.That(ModSigning.MayRunCSharp(signed, Trusting(Key)), Is.True);
        }

        [Test]
        public void SigningAFolderSurvivesPacking()
        {
            string root = Path.Combine(Path.GetTempPath(), "os-sign-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(root, "pkg");
            try
            {
                Directory.CreateDirectory(Path.Combine(folder, "assets", "bench"));
                File.WriteAllText(Path.Combine(folder, ModManifest.FileName), Manifest);
                File.WriteAllText(Path.Combine(folder, "assets", "bench", "asset.toml"), "type = \"prop\"\n");
                File.WriteAllText(Path.Combine(folder, "assets", "bench", "asset.toml.meta"), "unity: ignored");
                string osmod = Path.Combine(root, "tiago.signed-props-1.0.0" + ModPaths.Extension);
                ModSigning.SignAndPack(folder, osmod, Key);

                using (ModPackage fromFolder = ModPackage.Open(folder))
                {
                    Assert.That(ModSigning.Verify(fromFolder, Trusting(Key)).Status, Is.EqualTo(ModSignatureStatus.Trusted));
                }

                using (ModPackage packed = ModPackage.Open(osmod))
                {
                    Assert.That(packed.Exists(ModSigning.FileName), Is.True);
                    Assert.That(ModSigning.Verify(packed, Trusting(Key)).Status, Is.EqualTo(ModSignatureStatus.Trusted));
                }

                // Re-signing after a change replaces the old signature.
                File.WriteAllText(Path.Combine(folder, "assets", "bench", "asset.toml"), "type = \"tree\"\n");
                using (ModPackage changed = ModPackage.Open(folder))
                {
                    Assert.That(ModSigning.Verify(changed, ModTrust.GameOnly()).Status, Is.EqualTo(ModSignatureStatus.Invalid));
                }

                ModSigning.SignFolder(folder, Other);
                using ModPackage resigned = ModPackage.Open(folder);
                ModSignatureReport report = ModSigning.Verify(resigned, ModTrust.GameOnly());
                Assert.That(report.Status, Is.EqualTo(ModSignatureStatus.UnknownKey));
                Assert.That(report.Signer, Is.EqualTo("Someone else"));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Test]
        public void ASignedFolderIsReadOnceSoLaterChangesDoNotSlipIn()
        {
            // #517: folder files were read lazily after the check, so a git update running meanwhile
            // could swap a signed file for an unsigned one under a "trusted" package.
            string folder = Path.Combine(Path.GetTempPath(), "os-sign-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(folder, "assets", "bench"));
                File.WriteAllText(Path.Combine(folder, ModManifest.FileName), Manifest);
                File.WriteAllText(Path.Combine(folder, "assets", "bench", "asset.toml"), "type = \"prop\"\n");
                ModSigning.SignFolder(folder, Key);

                using ModPackage package = ModPackage.Open(folder);
                Assert.That(ModSigning.Verify(package, Trusting(Key)).Status, Is.EqualTo(ModSignatureStatus.Trusted));
                File.WriteAllText(Path.Combine(folder, "assets", "bench", "asset.toml"), "type = \"swapped\"\n");
                File.WriteAllText(Path.Combine(folder, "assets", "bench", "extra.lua"), "return 'added later'");
                Assert.That(package.ReadText("assets/bench/asset.toml"), Is.EqualTo("type = \"prop\"\n"), "the bytes the check hashed");
                Assert.That(package.Exists("assets/bench/extra.lua"), Is.False);
                Assert.That(ModSigning.Verify(package, Trusting(Key)).Status, Is.EqualTo(ModSignatureStatus.Trusted));

                using ModPackage reopened = ModPackage.Open(folder);
                Assert.That(ModSigning.Verify(reopened, Trusting(Key)).Status, Is.EqualTo(ModSignatureStatus.Invalid), "a fresh look sees the change");
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void KeyFilesAreReadableOnlyByTheirOwner()
        {
            // #519: the private key was written with default permissions, readable by other users.
            string folder = Path.Combine(Path.GetTempPath(), "os-key-" + Guid.NewGuid().ToString("N"));
            try
            {
                string file = Path.Combine(folder, "me" + ModSigningKey.Extension);
                Key.Save(file);
                Assert.That(ModSigningKey.Load(file).PublicKey.Fingerprint, Is.EqualTo(Key.PublicKey.Fingerprint));
                Assert.Throws<ModException>(() => Key.Save(file), "never overwritten");

                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    string acl = RunForOutput("icacls", "\"" + file + "\"");
                    Assert.That(acl, Does.Contain(Environment.UserName), acl);
                    Assert.That(acl, Does.Not.Contain("(I)"), "no inherited entries: " + acl);
                    Assert.That(acl, Does.Not.Contain("BUILTIN\\Users"), acl);
                    Assert.That(acl, Does.Not.Contain("Everyone"), acl);
                }
                else
                {
                    string mode = RunForOutput("ls", "-l \"" + file + "\"");
                    Assert.That(mode, Does.StartWith("-rw-------"), mode);
                }
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        static string RunForOutput(string tool, string arguments)
        {
            var info = new System.Diagnostics.ProcessStartInfo(tool, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            ChildProcess.Outcome run = ChildProcess.Run(info, TimeSpan.FromSeconds(30));
            return run.Output + run.Error;
        }

        [Test]
        public void SignerNamesAreOneShortLine()
        {
            Assert.That(ModSigning.IsValidSigner("Tiago Águeda"), Is.True);
            Assert.That(ModSigning.IsValidSigner(""), Is.False);
            Assert.That(ModSigning.IsValidSigner("two\nlines"), Is.False);
            Assert.That(ModSigning.IsValidSigner(" padded"), Is.False);
            Assert.That(ModSigning.IsValidSigner(new string('x', 101)), Is.False);
            Assert.Throws<ModException>(() => ModSigningKey.Generate("bad\nname", 2048));
        }
    }
}
