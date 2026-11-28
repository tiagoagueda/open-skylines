using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>What package signing (#361, <see cref="ModSigning"/>) says about a package, as trusted C# code needs it.</summary>
    public enum CodeSignatureState
    {
        /// <summary>The package carries no signature.</summary>
        Unsigned,
        /// <summary>Signed and unchanged, but by a key the player has not trusted.</summary>
        UntrustedKey,
        /// <summary>Signed and unchanged, by a key the player (or the game) trusts.</summary>
        Trusted,
        /// <summary>The signature does not match the files, or cannot be read.</summary>
        Invalid,
    }

    /// <summary>A package's signature as seen by <see cref="TrustedCode"/>.</summary>
    public sealed class CodeSignature
    {
        public static readonly CodeSignature None = new CodeSignature(CodeSignatureState.Unsigned, null);

        public CodeSignatureState State { get; }
        /// <summary>The signing key's fingerprint (<see cref="ModPublicKey.Fingerprint"/>); empty when unsigned.</summary>
        public string KeyId { get; }
        /// <summary>Who the key belongs to, for the player: the name it was trusted as, else the signer's own; empty when unknown.</summary>
        public string SignerName { get; }
        /// <summary>Why an invalid signature is invalid, in English.</summary>
        public string Problem { get; }

        public CodeSignature(CodeSignatureState state, string keyId, string signerName = null, string problem = null)
        {
            State = state;
            KeyId = keyId ?? string.Empty;
            SignerName = signerName ?? string.Empty;
            Problem = problem ?? string.Empty;
        }

        public static CodeSignature Trusted(string keyId, string signerName = null) => new CodeSignature(CodeSignatureState.Trusted, keyId, signerName);
        public static CodeSignature Untrusted(string keyId, string signerName = null) => new CodeSignature(CodeSignatureState.UntrustedKey, keyId, signerName);
        public static CodeSignature Invalid(string problem, string keyId = null) => new CodeSignature(CodeSignatureState.Invalid, keyId, null, problem);

        /// <summary>The same facts as a package signing report.</summary>
        public static CodeSignature From(ModSignatureReport report)
        {
            if (report == null) return None;
            switch (report.Status)
            {
                case ModSignatureStatus.Trusted: return Trusted(report.Fingerprint, string.IsNullOrEmpty(report.TrustedAs) ? report.Signer : report.TrustedAs);
                case ModSignatureStatus.UnknownKey: return Untrusted(report.Fingerprint, report.Signer);
                case ModSignatureStatus.Invalid: return Invalid(report.Problem, report.Fingerprint);
                default: return None;
            }
        }
    }

    /// <summary>What the game will do with a package's C# code.</summary>
    public enum TrustedCodeVerdict
    {
        /// <summary>The package has no C# assemblies.</summary>
        NoCode,
        /// <summary>The player allowed exactly this code from this signer: it loads.</summary>
        Allowed,
        /// <summary>Signed by a trusted key, but the player has not allowed this code (or allowed other code, or another key): it does not load until they do.</summary>
        NeedsConsent,
        /// <summary>It cannot load whatever the player allowed: a missing or broken assembly, or not signed by a trusted key.</summary>
        Blocked,
    }

    /// <summary>One package's C# assemblies, read once, with their hash and the verdict.</summary>
    public sealed class TrustedCodeCheck
    {
        public ModPackage Package { get; internal set; }
        public TrustedCodeVerdict Verdict { get; internal set; }
        /// <summary><c>sha256:</c> and the hex hash of the assemblies (<see cref="TrustedCode.Hash"/>); empty when they could not be read.</summary>
        public string CodeHash { get; internal set; } = string.Empty;
        public CodeSignature Signature { get; internal set; } = CodeSignature.None;
        /// <summary>The permission on record for this package, if any (possibly for other code or another key).</summary>
        public TrustedCodeConsent Consent { get; internal set; }
        /// <summary>The assemblies in manifest order, with the exact bytes the hash covers: load these, not a second read.</summary>
        public IReadOnlyList<(string Path, byte[] Bytes)> Assemblies { get; internal set; } = Array.Empty<(string, byte[])>();
        /// <summary>Why it is not allowed, or what changed since it was; for the player.</summary>
        public List<string> Reasons { get; } = new List<string>();

        public bool CanLoad => Verdict == TrustedCodeVerdict.Allowed;
    }

    /// <summary>A player's permission for one package's C# code: that package, that code, that signing key.</summary>
    public sealed class TrustedCodeConsent
    {
        public string PackageId { get; }
        /// <summary>The version allowed, for messages; the hash is what counts.</summary>
        public string Version { get; }
        public string CodeHash { get; }
        /// <summary>The signing key's fingerprint at the time.</summary>
        public string SignerKeyId { get; }

        public TrustedCodeConsent(string packageId, string version, string codeHash, string signerKeyId)
        {
            PackageId = packageId;
            Version = version ?? string.Empty;
            CodeHash = codeHash ?? string.Empty;
            SignerKeyId = signerKeyId ?? string.Empty;
        }
    }

    /// <summary>
    /// The player's permissions for C# code (#368), kept in
    /// <c>&lt;persistent data&gt;/trusted-plugins.toml</c>, outside the content
    /// folder, so no package can bring or grant itself one:
    /// <code>
    /// ["someone.heavy-traffic"]
    /// version = "1.2.0"
    /// code = "sha256:0f3a..."
    /// signer = "9c1d..."        # the signing key's fingerprint
    /// </code>
    /// Entries that do not parse are ignored (a hand-edited file only ever
    /// loses permissions).
    /// </summary>
    public sealed class TrustedCodeConsents
    {
        public const string FileName = "trusted-plugins.toml";

        readonly SortedDictionary<string, TrustedCodeConsent> m_ById = new SortedDictionary<string, TrustedCodeConsent>(StringComparer.Ordinal);

        public IEnumerable<TrustedCodeConsent> All => m_ById.Values;

        /// <summary>Where the game keeps the file.</summary>
        public static string DefaultPath => Path.Combine(UnityEngine.Application.persistentDataPath, FileName);

        public TrustedCodeConsent Find(string packageId) =>
            packageId != null && m_ById.TryGetValue(packageId, out TrustedCodeConsent c) ? c : null;

        /// <summary>Allows exactly the code <paramref name="check"/> read, from its signer. Refused (false) unless it was waiting for consent.</summary>
        public bool Grant(TrustedCodeCheck check)
        {
            if (check == null || check.Verdict != TrustedCodeVerdict.NeedsConsent || !TrustedCode.IsHash(check.CodeHash)
                || check.Signature.State != CodeSignatureState.Trusted || string.IsNullOrEmpty(check.Signature.KeyId))
            {
                return false;
            }

            m_ById[check.Package.Id] = new TrustedCodeConsent(check.Package.Id, check.Package.Version.ToString(), check.CodeHash, check.Signature.KeyId);
            return true;
        }

        /// <summary>Takes back the permission for a package's code. It no longer loads from the next game on.</summary>
        public bool Revoke(string packageId) => packageId != null && m_ById.Remove(packageId);

        public static TrustedCodeConsents Parse(string text)
        {
            var consents = new TrustedCodeConsents();
            Dictionary<string, object> toml;
            try
            {
                toml = TomlLite.Parse(text ?? string.Empty);
            }
            catch (TomlLite.ParseException)
            {
                return consents; // a broken file allows nothing
            }

            foreach (KeyValuePair<string, object> e in toml)
            {
                if (!(e.Value is Dictionary<string, object> table) || !ModManifest.IsValidId(e.Key))
                {
                    continue;
                }

                string code = table.TryGetValue("code", out object c) ? c as string : null;
                string signer = table.TryGetValue("signer", out object s) ? s as string : null;
                if (!TrustedCode.IsHash(code) || !ModTrust.IsFingerprint(signer))
                {
                    continue;
                }

                string version = table.TryGetValue("version", out object v) ? v as string : null;
                consents.m_ById[e.Key] = new TrustedCodeConsent(e.Key, version, code, signer);
            }

            return consents;
        }

        public string ToToml()
        {
            var w = new TomlWriter();
            w.Comment("C# plugins you allowed (docs/MODDING.md, \"Trusted C# plugins\").\nEach entry allows exactly one package's code signed by one key; a change takes effect at the next game.");
            foreach (TrustedCodeConsent c in m_ById.Values)
            {
                w.Table(c.PackageId);
                w.Set("version", c.Version);
                w.Set("code", c.CodeHash);
                w.Set("signer", c.SignerKeyId);
            }

            return w.ToString();
        }

        /// <summary>Reads the file; a missing or unreadable one allows nothing.</summary>
        public static TrustedCodeConsents Load(string path)
        {
            try
            {
                return File.Exists(path) ? Parse(File.ReadAllText(path)) : new TrustedCodeConsents();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return new TrustedCodeConsents();
            }
        }

        public void Save(string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = path + ".tmp";
            File.WriteAllText(temp, ToToml());
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }

    /// <summary>
    /// The gate in front of trusted C# plugins (#368). A package lists its
    /// assemblies under <c>assemblies</c> in its manifest; they load only when
    /// <see cref="Check(ModPackage, TrustedCodeConsents)"/> says
    /// <see cref="TrustedCodeVerdict.Allowed"/>, which takes both:
    /// <list type="bullet">
    /// <item>a signature (#361) by a key the player trusts
    /// (<see cref="ModSigning.MayRunCSharp"/>): unsigned, unknown-key and
    /// broken signatures block the code, whatever else;</item>
    /// <item>the player's explicit permission for exactly these bytes
    /// (<see cref="Hash"/>) signed by exactly that key: an update, or the
    /// same code signed by another key, asks again.</item>
    /// </list>
    /// Nothing here loads anything; the Unity side (<c>TrustedPlugins</c> in
    /// Scripting) loads the bytes a check read.
    /// </summary>
    public static class TrustedCode
    {
        /// <summary>The manifest key listing a package's assemblies.</summary>
        public const string ManifestKey = "assemblies";

        /// <summary>Largest assembly the game reads, so a broken package cannot fill memory.</summary>
        public const int MaxAssemblyBytes = 64 * 1024 * 1024;

        const string HashPrefix = "sha256:";

        public static bool HasCode(ModPackage package) => package != null && package.Manifest.Assemblies.Count > 0;

        public static bool IsHash(string text) =>
            text != null && text.Length == HashPrefix.Length + 64 && text.StartsWith(HashPrefix, StringComparison.Ordinal)
            && text.Skip(HashPrefix.Length).All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

        /// <summary>
        /// The hash a permission is bound to: SHA-256 over each assembly in
        /// manifest order (its path, its length, its bytes), so renaming,
        /// reordering or changing any of them gives another hash.
        /// </summary>
        public static string Hash(IReadOnlyList<(string Path, byte[] Bytes)> assemblies)
        {
            using SHA256 sha = SHA256.Create();
            using var buffer = new MemoryStream();
            foreach ((string path, byte[] bytes) in assemblies)
            {
                byte[] name = Encoding.UTF8.GetBytes(path);
                WriteLength(buffer, name.Length);
                buffer.Write(name, 0, name.Length);
                WriteLength(buffer, bytes.Length);
                buffer.Write(bytes, 0, bytes.Length);
            }

            byte[] digest = sha.ComputeHash(buffer.ToArray());
            var sb = new StringBuilder(HashPrefix);
            foreach (byte b in digest) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Eight bytes, little-endian on every machine.</summary>
        static void WriteLength(Stream s, long length)
        {
            for (int i = 0; i < 8; i++) s.WriteByte((byte)(length >> (8 * i)));
        }

        /// <summary>A short form of a code hash for the screen: its first 12 hex digits.</summary>
        public static string Short(string hash)
        {
            if (string.IsNullOrEmpty(hash)) return string.Empty;
            string body = hash.StartsWith(HashPrefix, StringComparison.Ordinal) ? hash.Substring(HashPrefix.Length) : hash;
            return body.Length <= 12 ? body : body.Substring(0, 12);
        }

        /// <summary>Checks a package against the player's trusted keys (<see cref="ModTrust.Current"/>).</summary>
        public static TrustedCodeCheck Check(ModPackage package, TrustedCodeConsents consents) =>
            Check(package, consents, ModTrust.Current);

        /// <summary>Checks a package with its signature against <paramref name="trust"/>.</summary>
        public static TrustedCodeCheck Check(ModPackage package, TrustedCodeConsents consents, ModTrust trust)
        {
            CodeSignature signature = CodeSignature.None;
            if (HasCode(package))
            {
                try
                {
                    signature = CodeSignature.From(ModSigning.Verify(package, trust));
                }
                catch (Exception e) when (e is ModException || e is IOException || e is CryptographicException)
                {
                    signature = CodeSignature.Invalid(e.Message);
                }
            }

            return Check(package, consents, signature);
        }

        /// <summary>Reads the package's assemblies and decides whether they may load. Never loads them.</summary>
        public static TrustedCodeCheck Check(ModPackage package, TrustedCodeConsents consents, CodeSignature signature)
        {
            var check = new TrustedCodeCheck { Package = package, Signature = signature ?? CodeSignature.None };
            if (!HasCode(package))
            {
                check.Verdict = TrustedCodeVerdict.NoCode;
                if (package != null && (package.Manifest.Kind & ModKind.CSharp) != 0)
                {
                    check.Reasons.Add(Translations.T("{0} says it has C# code but lists no assemblies, so none loads.", package));
                }

                return check;
            }

            consents ??= new TrustedCodeConsents();
            check.Consent = consents.Find(package.Id);

            var read = new List<(string, byte[])>();
            foreach (string path in package.Manifest.Assemblies)
            {
                if (!package.Exists(path))
                {
                    check.Reasons.Add(Translations.T("{0} lists the assembly {1}, which is not in the package.", package, path));
                    continue;
                }

                byte[] bytes = package.ReadBytes(path);
                if (bytes.Length < 2 || bytes.Length > MaxAssemblyBytes || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
                {
                    check.Reasons.Add(Translations.T("{0}: {1} is not a .NET assembly.", package, path));
                    continue;
                }

                read.Add((path, bytes));
            }

            if (check.Reasons.Count > 0)
            {
                check.Verdict = TrustedCodeVerdict.Blocked;
                return check;
            }

            check.Assemblies = read;
            check.CodeHash = Hash(read);

            switch (check.Signature.State)
            {
                case CodeSignatureState.Invalid:
                    check.Verdict = TrustedCodeVerdict.Blocked;
                    check.Reasons.Add(Translations.T("{0}'s signature does not match its files: it may have been changed after it was signed. Its C# code will not load.", package));
                    return check;
                case CodeSignatureState.Unsigned:
                    check.Verdict = TrustedCodeVerdict.Blocked;
                    check.Reasons.Add(Translations.T("{0} is not signed. The game runs C# code only from packages signed by a key you trust.", package));
                    return check;
                case CodeSignatureState.UntrustedKey:
                    check.Verdict = TrustedCodeVerdict.Blocked;
                    check.Reasons.Add(Translations.T("{0} is signed by a key you have not trusted ({1}). Trust its signer first, then allow its C# code.", package, ModPublicKey.ShortFingerprint(check.Signature.KeyId)));
                    return check;
            }

            string signer = check.Signature.KeyId;
            TrustedCodeConsent consent = check.Consent;
            if (consent != null && consent.CodeHash == check.CodeHash && consent.SignerKeyId == signer)
            {
                check.Verdict = TrustedCodeVerdict.Allowed;
                return check;
            }

            check.Verdict = TrustedCodeVerdict.NeedsConsent;
            if (consent == null)
            {
                check.Reasons.Add(Translations.T("{0} runs C# code that is not sandboxed. It does not load until you allow it.", package));
            }
            else if (consent.SignerKeyId != signer)
            {
                check.Reasons.Add(Translations.T("{0} is signed by another key ({1}) than the one you allowed ({2}). Allow it again only if you trust the new signer.", package,
                    ModPublicKey.ShortFingerprint(signer), ModPublicKey.ShortFingerprint(consent.SignerKeyId)));
            }
            else
            {
                check.Reasons.Add(Translations.T("{0}'s C# code changed since you allowed version {1}. Allow it again to load it.", package, consent.Version));
            }

            return check;
        }
    }
}
