using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The gate in front of trusted C# plugins (#368, docs/MODDING.md "Trusted
    /// C# plugins"): the manifest's assemblies, signing (#361) and the
    /// player's explicit permission for exactly this code from this key.
    /// </summary>
    public class TrustedCodeTests
    {
        static readonly string KeyA = new string('a', 64);
        static readonly string KeyB = new string('b', 64);

        static ModSigningKey s_Key;
        static ModSigningKey Key => s_Key ??= ModSigningKey.Generate("Tester", 2048);

        /// <summary>A minimal "assembly": what the gate checks is the MZ header and the bytes.</summary>
        static byte[] Dll(string body) => Encoding.ASCII.GetBytes("MZ" + body);

        const string Manifest = "id = \"someone.heavy\"\nversion = \"1.0.0\"\nassemblies = [\"bin/Heavy.dll\"]\n";

        static ModPackage Package(byte[] dll, string manifest = Manifest, Dictionary<string, byte[]> more = null)
        {
            var files = new Dictionary<string, byte[]> { ["bin/Heavy.dll"] = dll };
            foreach (var f in more ?? new Dictionary<string, byte[]>()) files[f.Key] = f.Value;
            return ModPackage.FromMemoryBinary(manifest, files);
        }

        /// <summary>The package as it would be shipped: signed with <see cref="Key"/>.</summary>
        static ModPackage Signed(byte[] dll)
        {
            using ModPackage unsigned = Package(dll);
            string signature = ModSigning.CreateSignature(unsigned, Key);
            return Package(dll, more: new Dictionary<string, byte[]> { [ModSigning.FileName] = Encoding.UTF8.GetBytes(signature) });
        }

        static ModTrust TrustingKey()
        {
            ModTrust trust = ModTrust.GameOnly();
            trust.Trust(Key.PublicKey.Fingerprint, "Tester");
            return trust;
        }

        [Test]
        public void ListingAssembliesMakesItACSharpPackage()
        {
            ModManifest m = ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nkind = [\"assets\"]\nassemblies = [\"bin/A.dll\", \"./bin/A.dll\", \"B.DLL\"]\n");
            Assert.That(m.Assemblies, Is.EqualTo(new[] { "bin/A.dll", "B.DLL" }));
            Assert.That(m.Kind & ModKind.CSharp, Is.EqualTo(ModKind.CSharp), "the mod manager must always mark it");
            Assert.That(m.Kind & ModKind.Assets, Is.EqualTo(ModKind.Assets));
            Assert.That(ModCategories.Of(ModPackage.FromMemory("id = \"a.b\"\nversion = \"1.0.0\"\nassemblies = [\"bin/A.dll\"]\n")), Has.Member(ModCategory.Plugins));
        }

        [Test]
        public void AssembliesMustBeDllsInsideThePackage()
        {
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nassemblies = [\"bin/A.exe\"]\n"));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nassemblies = [\"../A.dll\"]\n"));
            Assert.Throws<ModException>(() => ModManifest.Parse("id = \"a.b\"\nversion = \"1.0.0\"\nassemblies = [\"C:/A.dll\"]\n"));
        }

        [Test]
        public void APackageWithoutAssembliesHasNoCode()
        {
            TrustedCodeCheck plain = TrustedCode.Check(ModPackage.FromMemory("id = \"a.b\"\nversion = \"1.0.0\"\n"), new TrustedCodeConsents(), CodeSignature.None);
            Assert.That(plain.Verdict, Is.EqualTo(TrustedCodeVerdict.NoCode));
            Assert.That(plain.Reasons, Is.Empty);

            TrustedCodeCheck empty = TrustedCode.Check(ModPackage.FromMemory("id = \"a.b\"\nversion = \"1.0.0\"\nkind = [\"csharp\"]\n"), new TrustedCodeConsents(), CodeSignature.None);
            Assert.That(empty.Verdict, Is.EqualTo(TrustedCodeVerdict.NoCode));
            Assert.That(empty.Reasons.Single(), Does.Contain("lists no assemblies"));
            Assert.That(empty.CanLoad, Is.False);
        }

        [Test]
        public void UnsignedCodeIsBlockedEvenWithAPermissionOnRecord()
        {
            using ModPackage p = Package(Dll("one"));
            string hash = TrustedCode.Check(p, null, CodeSignature.Trusted(KeyA)).CodeHash;
            TrustedCodeConsents forged = TrustedCodeConsents.Parse($"[\"someone.heavy\"]\nversion = \"1.0.0\"\ncode = \"{hash}\"\nsigner = \"{KeyA}\"\n");
            Assert.That(forged.Find("someone.heavy"), Is.Not.Null, "the entry itself is well formed");

            TrustedCodeCheck check = TrustedCode.Check(p, forged, CodeSignature.None);
            Assert.That(check.Verdict, Is.EqualTo(TrustedCodeVerdict.Blocked));
            Assert.That(check.Reasons.Single(), Does.Contain("not signed"));
            Assert.That(forged.Grant(check), Is.False, "blocked code cannot be allowed");
        }

        [Test]
        public void UntrustedKeysAndBrokenSignaturesBlockTheCode()
        {
            using ModPackage p = Package(Dll("one"));
            TrustedCodeCheck unknown = TrustedCode.Check(p, null, CodeSignature.Untrusted(KeyA, "Someone"));
            Assert.That(unknown.Verdict, Is.EqualTo(TrustedCodeVerdict.Blocked));
            Assert.That(unknown.Reasons.Single(), Does.Contain("Trust its signer first"));

            TrustedCodeCheck broken = TrustedCode.Check(p, null, CodeSignature.Invalid("changed after signing", KeyA));
            Assert.That(broken.Verdict, Is.EqualTo(TrustedCodeVerdict.Blocked));
            Assert.That(broken.Reasons.Single(), Does.Contain("signature does not match"));
        }

        [Test]
        public void TrustedCodeWaitsForThePlayersPermission()
        {
            using ModPackage p = Package(Dll("one"));
            var consents = new TrustedCodeConsents();
            TrustedCodeCheck first = TrustedCode.Check(p, consents, CodeSignature.Trusted(KeyA, "Tester"));
            Assert.That(first.Verdict, Is.EqualTo(TrustedCodeVerdict.NeedsConsent));
            Assert.That(first.CanLoad, Is.False);
            Assert.That(first.Assemblies.Single().Path, Is.EqualTo("bin/Heavy.dll"));
            Assert.That(TrustedCode.IsHash(first.CodeHash), Is.True);

            Assert.That(consents.Grant(first), Is.True);
            TrustedCodeCheck allowed = TrustedCode.Check(p, consents, CodeSignature.Trusted(KeyA, "Tester"));
            Assert.That(allowed.Verdict, Is.EqualTo(TrustedCodeVerdict.Allowed));
            Assert.That(allowed.CanLoad, Is.True);
            Assert.That(allowed.Reasons, Is.Empty);
            Assert.That(consents.Grant(allowed), Is.False, "nothing to grant twice");

            Assert.That(consents.Revoke("someone.heavy"), Is.True);
            Assert.That(TrustedCode.Check(p, consents, CodeSignature.Trusted(KeyA)).Verdict, Is.EqualTo(TrustedCodeVerdict.NeedsConsent));
        }

        [Test]
        public void AnUpdateOrAnotherKeyAsksAgain()
        {
            var consents = new TrustedCodeConsents();
            using (ModPackage p = Package(Dll("one")))
            {
                Assert.That(consents.Grant(TrustedCode.Check(p, consents, CodeSignature.Trusted(KeyA))), Is.True);
            }

            using ModPackage updated = Package(Dll("two"), Manifest.Replace("1.0.0", "1.1.0"));
            TrustedCodeCheck changed = TrustedCode.Check(updated, consents, CodeSignature.Trusted(KeyA));
            Assert.That(changed.Verdict, Is.EqualTo(TrustedCodeVerdict.NeedsConsent));
            Assert.That(changed.Reasons.Single(), Does.Contain("changed since you allowed version 1.0.0"));

            using ModPackage same = Package(Dll("one"));
            TrustedCodeCheck otherKey = TrustedCode.Check(same, consents, CodeSignature.Trusted(KeyB));
            Assert.That(otherKey.Verdict, Is.EqualTo(TrustedCodeVerdict.NeedsConsent));
            Assert.That(otherKey.Reasons.Single(), Does.Contain("another key"));
        }

        [Test]
        public void MissingOrForeignAssembliesAreBlocked()
        {
            using ModPackage missing = ModPackage.FromMemory(Manifest);
            TrustedCodeCheck a = TrustedCode.Check(missing, null, CodeSignature.Trusted(KeyA));
            Assert.That(a.Verdict, Is.EqualTo(TrustedCodeVerdict.Blocked));
            Assert.That(a.Reasons.Single(), Does.Contain("not in the package"));

            using ModPackage text = Package(Encoding.ASCII.GetBytes("not a dll"));
            TrustedCodeCheck b = TrustedCode.Check(text, null, CodeSignature.Trusted(KeyA));
            Assert.That(b.Verdict, Is.EqualTo(TrustedCodeVerdict.Blocked));
            Assert.That(b.Reasons.Single(), Does.Contain("not a .NET assembly"));
        }

        [Test]
        public void TheHashCoversEveryAssemblyItsPathAndOrder()
        {
            var one = new List<(string, byte[])> { ("a.dll", Dll("1")), ("b.dll", Dll("2")) };
            string h = TrustedCode.Hash(one);
            Assert.That(TrustedCode.Hash(new List<(string, byte[])> { ("a.dll", Dll("1")), ("b.dll", Dll("2")) }), Is.EqualTo(h), "deterministic");
            Assert.That(TrustedCode.Hash(new List<(string, byte[])> { ("b.dll", Dll("2")), ("a.dll", Dll("1")) }), Is.Not.EqualTo(h), "order");
            Assert.That(TrustedCode.Hash(new List<(string, byte[])> { ("c.dll", Dll("1")), ("b.dll", Dll("2")) }), Is.Not.EqualTo(h), "path");
            Assert.That(TrustedCode.Hash(new List<(string, byte[])> { ("a.dll", Dll("1")), ("b.dll", Dll("3")) }), Is.Not.EqualTo(h), "bytes");
            // Moving a byte from one file to the next must not give the same hash.
            Assert.That(TrustedCode.Hash(new List<(string, byte[])> { ("a.dll", Dll("12")), ("b.dll", Dll("")) }),
                Is.Not.EqualTo(TrustedCode.Hash(new List<(string, byte[])> { ("a.dll", Dll("1")), ("b.dll", Dll("2")) })));
            Assert.That(TrustedCode.Short(h).Length, Is.EqualTo(12));
        }

        [Test]
        public void PermissionsSurviveTheirFileAndBadEntriesAreDropped()
        {
            var consents = new TrustedCodeConsents();
            using (ModPackage p = Package(Dll("one")))
            {
                consents.Grant(TrustedCode.Check(p, consents, CodeSignature.Trusted(KeyA)));
            }

            TrustedCodeConsents back = TrustedCodeConsents.Parse(consents.ToToml());
            TrustedCodeConsent c = back.Find("someone.heavy");
            Assert.That(c, Is.Not.Null);
            Assert.That(c.Version, Is.EqualTo("1.0.0"));
            Assert.That(c.SignerKeyId, Is.EqualTo(KeyA));
            Assert.That(c.CodeHash, Is.EqualTo(consents.Find("someone.heavy").CodeHash));

            string hash = c.CodeHash;
            TrustedCodeConsents edited = TrustedCodeConsents.Parse(
                $"[\"Not An Id\"]\ncode = \"{hash}\"\nsigner = \"{KeyA}\"\n\n" +
                $"[\"a.short-hash\"]\ncode = \"sha256:abc\"\nsigner = \"{KeyA}\"\n\n" +
                $"[\"a.no-signer\"]\ncode = \"{hash}\"\nsigner = \"\"\n\n" +
                $"[\"a.good\"]\ncode = \"{hash}\"\nsigner = \"{KeyB}\"\n");
            Assert.That(edited.All.Select(e => e.PackageId), Is.EqualTo(new[] { "a.good" }));
            Assert.That(TrustedCodeConsents.Parse("this is [not toml").All, Is.Empty, "a broken file allows nothing");
        }

        [Test]
        public void RealSignaturesDecideWhetherCodeCanBeAllowed()
        {
            ModTrust trusting = TrustingKey();
            ModTrust stranger = ModTrust.GameOnly();
            var consents = new TrustedCodeConsents();

            using ModPackage signed = Signed(Dll("one"));
            TrustedCodeCheck unknown = TrustedCode.Check(signed, consents, stranger);
            Assert.That(unknown.Signature.State, Is.EqualTo(CodeSignatureState.UntrustedKey));
            Assert.That(unknown.Verdict, Is.EqualTo(TrustedCodeVerdict.Blocked));

            TrustedCodeCheck waiting = TrustedCode.Check(signed, consents, trusting);
            Assert.That(waiting.Signature.State, Is.EqualTo(CodeSignatureState.Trusted));
            Assert.That(waiting.Signature.KeyId, Is.EqualTo(Key.PublicKey.Fingerprint));
            Assert.That(waiting.Signature.SignerName, Is.EqualTo("Tester"));
            Assert.That(waiting.Verdict, Is.EqualTo(TrustedCodeVerdict.NeedsConsent));
            Assert.That(consents.Grant(waiting), Is.True);
            Assert.That(TrustedCode.Check(signed, consents, trusting).Verdict, Is.EqualTo(TrustedCodeVerdict.Allowed));

            // The assembly swapped after signing, the old signature kept: the signature breaks, the code is blocked.
            using ModPackage original = Signed(Dll("one"));
            byte[] signature = original.ReadBytes(ModSigning.FileName);
            using ModPackage tampered = Package(Dll("evil"), more: new Dictionary<string, byte[]> { [ModSigning.FileName] = signature });
            TrustedCodeCheck broken = TrustedCode.Check(tampered, consents, trusting);
            Assert.That(broken.Signature.State, Is.EqualTo(CodeSignatureState.Invalid));
            Assert.That(broken.Verdict, Is.EqualTo(TrustedCodeVerdict.Blocked));

            // Signature removed: unsigned, blocked, whatever the permission says.
            using ModPackage stripped = Package(Dll("one"));
            Assert.That(TrustedCode.Check(stripped, consents, trusting).Verdict, Is.EqualTo(TrustedCodeVerdict.Blocked));
        }
    }
}
