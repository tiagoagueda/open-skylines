using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// A package signer's public key: RSA (at least 2048 bits), written as
    /// <c>rsa:&lt;exponent&gt;:&lt;modulus&gt;</c> in base64, big-endian with
    /// no leading zero bytes. RSA because it is what the .NET Standard 2.1
    /// profile and Unity's Mono both implement (Ed25519 is not there, and
    /// Mono has no ECDSA). Its <see cref="Fingerprint"/> is the SHA-256 of
    /// that text, in lower-case hex. See docs/MODDING.md ("Signing").
    /// </summary>
    public sealed class ModPublicKey
    {
        public const int MinBits = 2048;
        public const int MaxBits = 8192;
        const string Prefix = "rsa:";

        public byte[] Exponent { get; }
        public byte[] Modulus { get; }

        /// <summary>The canonical text form, as in <c>signature.toml</c>.</summary>
        public string Text { get; }

        /// <summary>SHA-256 of <see cref="Text"/>, 64 lower-case hex digits. What players trust.</summary>
        public string Fingerprint { get; }

        public int Bits => Modulus.Length * 8;

        ModPublicKey(byte[] exponent, byte[] modulus)
        {
            Exponent = Trim(exponent);
            Modulus = Trim(modulus);
            Text = Prefix + Convert.ToBase64String(Exponent) + ":" + Convert.ToBase64String(Modulus);
            Fingerprint = ModSigning.Hex(ModSigning.Sha256(Encoding.UTF8.GetBytes(Text)));
        }

        public override string ToString() => ShortFingerprint(Fingerprint);

        internal static ModPublicKey FromParameters(RSAParameters p) => new ModPublicKey(p.Exponent, p.Modulus);

        /// <summary>Reads the text form; false (with a reason) when it is not a usable key.</summary>
        public static bool TryParse(string text, out ModPublicKey key, out string error)
        {
            key = null;
            error = null;
            string[] parts = (text ?? string.Empty).Trim().Split(':');
            if (parts.Length != 3 || parts[0] + ":" != Prefix)
            {
                error = "the key is not of the form rsa:<exponent>:<modulus>";
                return false;
            }

            byte[] e, n;
            try
            {
                e = Convert.FromBase64String(parts[1]);
                n = Convert.FromBase64String(parts[2]);
            }
            catch (FormatException)
            {
                error = "the key is not valid base64";
                return false;
            }

            var candidate = new ModPublicKey(e, n);
            if (candidate.Exponent.Length == 0 || candidate.Exponent.Length > 8 || (candidate.Exponent[candidate.Exponent.Length - 1] & 1) == 0)
            {
                error = "the key's exponent is not usable";
                return false;
            }

            if (candidate.Bits < MinBits || candidate.Bits > MaxBits)
            {
                error = $"the key has {candidate.Bits} bits; {MinBits} to {MaxBits} are accepted";
                return false;
            }

            key = candidate;
            return true;
        }

        /// <summary>The first 16 hex digits in groups of four, for the screen: "3f2a 9c01 77b4 e0d2".</summary>
        public static string ShortFingerprint(string fingerprint)
        {
            if (string.IsNullOrEmpty(fingerprint)) return string.Empty;
            string head = fingerprint.Length > 16 ? fingerprint.Substring(0, 16) : fingerprint;
            var groups = new List<string>();
            for (int i = 0; i < head.Length; i += 4)
            {
                groups.Add(head.Substring(i, Math.Min(4, head.Length - i)));
            }

            return string.Join(" ", groups);
        }

        internal RSAParameters Parameters() => new RSAParameters { Exponent = Exponent, Modulus = Modulus };

        static byte[] Trim(byte[] bytes)
        {
            int start = 0;
            while (start < bytes.Length - 1 && bytes[start] == 0) start++;
            return start == 0 ? bytes : bytes.Skip(start).ToArray();
        }
    }

    /// <summary>
    /// A signer's private key, kept by the package author in a <c>.oskey</c>
    /// file outside every package and repository. Made with
    /// <see cref="Generate"/> (RSA 3072) or read back with <see cref="Parse"/>.
    /// </summary>
    public sealed class ModSigningKey
    {
        public const string Extension = ".oskey";
        public const int GeneratedBits = 3072;

        /// <summary>First line of every key file; signing refuses a package that contains one.</summary>
        public const string FileMarker = "# Open Skylines package signing key";

        readonly RSAParameters m_Private;

        /// <summary>The name the author signs with, shown to players next to the key.</summary>
        public string Signer { get; }

        public ModPublicKey PublicKey { get; }

        ModSigningKey(RSAParameters privateParameters, string signer)
        {
            m_Private = privateParameters;
            Signer = signer;
            PublicKey = ModPublicKey.FromParameters(privateParameters);
        }

        /// <summary>A new random key (the system's cryptographic random source).</summary>
        public static ModSigningKey Generate(string signer, int bits = GeneratedBits)
        {
            ModSigning.CheckSigner(signer);
            if (bits < ModPublicKey.MinBits || bits > ModPublicKey.MaxBits)
            {
                throw new ModException($"a signing key needs {ModPublicKey.MinBits} to {ModPublicKey.MaxBits} bits");
            }

            RSAParameters p;
            using (RSA rsa = RSA.Create())
            {
                rsa.KeySize = bits;
                p = rsa.ExportParameters(true);
            }

            if (p.Modulus.Length * 8 != bits)
            {
                // Mono's RSA ignores a key size set after creation; its CSP class takes it up front.
                using var csp = new RSACryptoServiceProvider(bits);
                p = csp.ExportParameters(true);
            }

            var key = new ModSigningKey(p, signer);
            if (key.PublicKey.Bits != bits)
            {
                throw new ModException($"this runtime made a {key.PublicKey.Bits}-bit key instead of {bits}; make keys with the ossign tool");
            }

            return key;
        }

        /// <summary>The key file's text. Private: whoever has it can sign as this author.</summary>
        public string ToFileText()
        {
            var w = new TomlWriter()
                .Comment(FileMarker.Substring(2) + ". PRIVATE: whoever has this file can sign packages as you.\n" +
                         "Keep it out of every package and repository, and back it up. Players trust its fingerprint:\n" +
                         PublicKey.Fingerprint)
                .Set("format", 1)
                .Set("signer", Signer)
                .Set("n", Convert.ToBase64String(m_Private.Modulus))
                .Set("e", Convert.ToBase64String(m_Private.Exponent))
                .Set("d", Convert.ToBase64String(m_Private.D))
                .Set("p", Convert.ToBase64String(m_Private.P))
                .Set("q", Convert.ToBase64String(m_Private.Q))
                .Set("dp", Convert.ToBase64String(m_Private.DP))
                .Set("dq", Convert.ToBase64String(m_Private.DQ))
                .Set("qi", Convert.ToBase64String(m_Private.InverseQ));
            return w.ToString();
        }

        public static ModSigningKey Parse(string text)
        {
            Dictionary<string, object> toml;
            try
            {
                toml = TomlLite.Parse(text);
            }
            catch (TomlLite.ParseException e)
            {
                throw new ModException($"signing key: {e.Message}");
            }

            if (!(toml.TryGetValue("format", out object format) && format is long f && f == 1))
            {
                throw new ModException("signing key: unknown format (expected format = 1)");
            }

            string signer = toml.TryGetValue("signer", out object s) ? s as string : null;
            ModSigning.CheckSigner(signer);
            var p = new RSAParameters
            {
                Modulus = Field(toml, "n"),
                Exponent = Field(toml, "e"),
                D = Field(toml, "d"),
                P = Field(toml, "p"),
                Q = Field(toml, "q"),
                DP = Field(toml, "dp"),
                DQ = Field(toml, "dq"),
                InverseQ = Field(toml, "qi"),
            };
            var key = new ModSigningKey(p, signer);

            // A key whose halves do not match would sign packages nobody can verify.
            byte[] probe = ModSigning.Sha256(Encoding.UTF8.GetBytes("probe"));
            bool matches;
            try
            {
                matches = ModSigning.VerifyHash(key.PublicKey, probe, key.SignHash(probe));
            }
            catch (Exception e) when (e is CryptographicException || e is ArgumentException)
            {
                matches = false; // Windows (CNG) already refuses to import inconsistent parts
            }

            if (!matches)
            {
                throw new ModException("signing key: its private and public parts do not match");
            }

            return key;
        }

        public static ModSigningKey Load(string path) => Parse(File.ReadAllText(path));

        /// <summary>Writes the key file; refuses to overwrite one.</summary>
        public void Save(string path)
        {
            if (File.Exists(path))
            {
                throw new ModException($"{path} already exists; a signing key is never overwritten");
            }

            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            PrivateFile.Write(path, ToFileText());
        }

        internal byte[] SignHash(byte[] sha256)
        {
            using RSA rsa = RSA.Create();
            rsa.ImportParameters(m_Private);
            try
            {
                return rsa.SignHash(sha256, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            catch (Exception e) when (e is NotImplementedException || e is NotSupportedException || e is PlatformNotSupportedException)
            {
                // Older Mono profiles: the same PKCS#1 v1.5 signature through the formatter.
                var formatter = new RSAPKCS1SignatureFormatter(rsa);
                formatter.SetHashAlgorithm("SHA256");
                return formatter.CreateSignature(sha256);
            }
        }

        static byte[] Field(Dictionary<string, object> toml, string name)
        {
            if (!(toml.TryGetValue(name, out object value) && value is string text))
            {
                throw new ModException($"signing key: \"{name}\" is missing");
            }

            try
            {
                return Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                throw new ModException($"signing key: \"{name}\" is not valid base64");
            }
        }
    }

    /// <summary>What a package's signature says, worst last.</summary>
    public enum ModSignatureStatus
    {
        /// <summary>Signed, its files unchanged, by a key the player (or the game) trusts.</summary>
        Trusted,
        /// <summary>Signed and its files unchanged, but by a key nobody here has trusted yet.</summary>
        UnknownKey,
        /// <summary>No <c>signature.toml</c>.</summary>
        Unsigned,
        /// <summary>A signature that does not match the files (changed after signing) or cannot be read. Such a package does not load.</summary>
        Invalid,
    }

    /// <summary>
    /// Writes files only their owner may read: signing keys (#519). The file
    /// is created empty, restricted (mode 0600 on Linux and macOS, an
    /// owner-only ACL without inherited entries on Windows), and only then
    /// filled; when it cannot be restricted it is deleted and a
    /// <see cref="ModException"/> thrown, so a key is never left readable.
    /// </summary>
    public static class PrivateFile
    {
        public static void Write(string path, string text)
        {
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            try
            {
                Restrict(path);
                using (var stream = new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch
            {
                try { File.Delete(path); } catch (Exception) { /* best effort */ }
                throw;
            }
        }

        static void Restrict(string path)
        {
            string full = Path.GetFullPath(path);
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                RestrictWindows(full);
            }
            else
            {
                RestrictUnix(full);
            }
        }

        const int OwnerReadWrite = 0x180; // 0600

        [DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
        static extern int Chmod(string path, int mode);

        static void RestrictUnix(string path)
        {
            // .NET 7+: File.SetUnixFileMode, found by reflection (this code builds against .NET Standard 2.1).
            Type modeType = Type.GetType("System.IO.UnixFileMode");
            System.Reflection.MethodInfo set = modeType == null ? null : typeof(File).GetMethod("SetUnixFileMode", new[] { typeof(string), modeType });
            if (set != null)
            {
                set.Invoke(null, new[] { path, Enum.ToObject(modeType, OwnerReadWrite) });
                return;
            }

            try
            {
                if (Chmod(path, OwnerReadWrite) == 0) return; // Mono maps "libc" to the system's C library
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
            }

            RunTool(path, "chmod", "600", path);
        }

        static void RestrictWindows(string path)
        {
            // icacls ships with every Windows; the .NET Standard profile has no ACL API.
            // Replaces the inherited entries (Users, Authenticated Users...) with full control for this user only.
            string user = string.IsNullOrEmpty(Environment.UserDomainName) ? Environment.UserName : Environment.UserDomainName + "\\" + Environment.UserName;
            RunTool(path, "icacls", path, "/inheritance:r", "/grant:r", user + ":F");
        }

        static void RunTool(string path, string tool, params string[] args)
        {
            var info = new System.Diagnostics.ProcessStartInfo
            {
                FileName = tool,
                Arguments = string.Join(" ", Array.ConvertAll(args, ProcessGitRunner.QuoteArgument)),
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            ChildProcess.Outcome run;
            try
            {
                run = ChildProcess.Run(info, TimeSpan.FromSeconds(30));
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException || e is IOException)
            {
                throw new ModException($"{path} could not be made private: {e.Message}");
            }

            if (!run.Started || run.TimedOut || run.ExitCode != 0)
            {
                throw new ModException($"{path} could not be made private: {tool} failed {run.Error.Trim()}");
            }
        }
    }

    /// <summary>The result of checking one package's signature.</summary>
    public sealed class ModSignatureReport
    {
        public ModSignatureStatus Status { get; }
        /// <summary>The signing key, when the signature could be read.</summary>
        public ModPublicKey Key { get; }
        /// <summary>The name in the signature (signed, so unchanged, but chosen by whoever holds the key).</summary>
        public string Signer { get; }
        /// <summary>The name the player gave the key when trusting it; null unless <see cref="ModSignatureStatus.Trusted"/>.</summary>
        public string TrustedAs { get; }
        /// <summary>Why the signature is invalid, in English; empty otherwise.</summary>
        public string Problem { get; }

        public string Fingerprint => Key?.Fingerprint ?? string.Empty;
        public bool IsValid => Status == ModSignatureStatus.Trusted || Status == ModSignatureStatus.UnknownKey;

        internal ModSignatureReport(ModSignatureStatus status, ModPublicKey key = null, string signer = null, string trustedAs = null, string problem = null)
        {
            Status = status;
            Key = key;
            Signer = signer ?? string.Empty;
            TrustedAs = trustedAs;
            Problem = problem ?? string.Empty;
        }

        public override string ToString() => Status + (Key != null ? " " + Key : string.Empty) + (Problem.Length > 0 ? ": " + Problem : string.Empty);
    }

    /// <summary>
    /// The keys whose signatures count as trusted: the game's own
    /// (<see cref="GameKeys"/>) and the ones the player trusted on the
    /// Content page, kept in <c>&lt;content folder&gt;/trusted-keys.toml</c>
    /// as one table per fingerprint with the name the player gave it.
    /// </summary>
    public sealed class ModTrust
    {
        public const string FileName = "trusted-keys.toml";

        /// <summary>
        /// Public keys of the project itself, trusted everywhere (the text form
        /// of <see cref="ModPublicKey"/>). Empty until the project makes its
        /// release key; its private half never goes into the repository.
        /// </summary>
        public static readonly string[] GameKeys = Array.Empty<string>();

        readonly Dictionary<string, string> m_Names = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly HashSet<string> m_Game = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The player's file under the content folder.</summary>
        public static string PlayerFile => Path.Combine(ModPaths.UserModsFolder, FileName);

        static ModTrust s_Current;

        /// <summary>Changes with every <see cref="Trust"/>, <see cref="Forget"/> and <see cref="Read"/>, so remembered checks are redone.</summary>
        public int Version { get; private set; }

        /// <summary>The game's keys plus the player's file, read once; <see cref="Reload"/> after the file changes.</summary>
        public static ModTrust Current => s_Current ??= Load(PlayerFile);

        public static void Reload() => s_Current = null;

        /// <summary>Fingerprints the player trusted (not the game's), with their names, sorted.</summary>
        public IEnumerable<KeyValuePair<string, string>> PlayerKeys =>
            m_Names.Where(k => !m_Game.Contains(k.Key)).OrderBy(k => k.Key, StringComparer.Ordinal);

        /// <summary>Only the game's keys.</summary>
        public static ModTrust GameOnly()
        {
            var t = new ModTrust();
            foreach (string text in GameKeys)
            {
                if (ModPublicKey.TryParse(text, out ModPublicKey key, out _))
                {
                    t.m_Names[key.Fingerprint] = "Open Skylines"; // i18n-ignore: the project's name
                    t.m_Game.Add(key.Fingerprint);
                }
            }

            return t;
        }

        /// <summary>The game's keys plus a player file (missing is fine; bad entries are skipped).</summary>
        public static ModTrust Load(string path)
        {
            ModTrust t = GameOnly();
            if (path == null || !File.Exists(path)) return t;
            try
            {
                t.Read(File.ReadAllText(path));
            }
            catch (TomlLite.ParseException)
            {
                // A broken file trusts nothing beyond the game's keys.
            }
            catch (IOException)
            {
            }

            return t;
        }

        /// <summary>Adds the tables of a trusted-keys file.</summary>
        public void Read(string toml)
        {
            Version++;
            foreach (KeyValuePair<string, object> e in TomlLite.Parse(toml))
            {
                if (IsFingerprint(e.Key) && e.Value is Dictionary<string, object> table)
                {
                    string name = table.TryGetValue("name", out object n) ? n as string : null;
                    if (!m_Game.Contains(e.Key)) m_Names[e.Key] = string.IsNullOrWhiteSpace(name) ? ModPublicKey.ShortFingerprint(e.Key) : name.Trim();
                }
            }
        }

        public bool IsTrusted(string fingerprint) => fingerprint != null && m_Names.ContainsKey(fingerprint);

        public bool IsGameKey(string fingerprint) => fingerprint != null && m_Game.Contains(fingerprint);

        public string NameOf(string fingerprint) => fingerprint != null && m_Names.TryGetValue(fingerprint, out string n) ? n : null;

        /// <summary>Trusts a key under a name (the signer's own name when none is given).</summary>
        public void Trust(string fingerprint, string name)
        {
            if (!IsFingerprint(fingerprint)) throw new ModException($"'{fingerprint}' is not a key fingerprint");
            if (m_Game.Contains(fingerprint)) return;
            Version++;
            m_Names[fingerprint] = string.IsNullOrWhiteSpace(name) ? ModPublicKey.ShortFingerprint(fingerprint) : name.Trim();
        }

        /// <summary>Stops trusting a key the player trusted; the game's keys stay. True when it was there.</summary>
        public bool Forget(string fingerprint)
        {
            if (fingerprint == null || m_Game.Contains(fingerprint) || !m_Names.Remove(fingerprint)) return false;
            Version++;
            return true;
        }

        /// <summary>The player's part as a trusted-keys file.</summary>
        public string ToToml()
        {
            var w = new TomlWriter().Comment("Package signing keys you trust (docs/MODDING.md, \"Signing\"). One table per key fingerprint.");
            foreach (KeyValuePair<string, string> k in PlayerKeys)
            {
                w.Table(k.Key).Set("name", k.Value);
            }

            return w.ToString();
        }

        public void Save(string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, ToToml());
        }

        /// <summary>Saves to <see cref="PlayerFile"/> and makes this the current trust.</summary>
        public void SaveAsPlayer()
        {
            Save(PlayerFile);
            s_Current = this;
        }

        public static bool IsFingerprint(string text) =>
            text != null && text.Length == 64 && text.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
    }

    /// <summary>
    /// Package signatures (#361). A signed package carries
    /// <c>signature.toml</c> at its root:
    /// <code>
    /// format = 1
    /// algorithm = "rsa-pkcs1-sha256"
    /// signer = "Tiago"
    /// key = "rsa:AQAB:..."
    /// signature = "..."
    /// </code>
    /// The signature (RSA PKCS#1 v1.5 over SHA-256) covers <see cref="SignedText"/>:
    /// a header, the signer's name, and one line per file of the package
    /// (every file but <c>signature.toml</c>, sorted) with its SHA-256. So
    /// any file changed, added or removed after signing breaks it; removing
    /// <c>signature.toml</c> makes the package unsigned, which the mod
    /// manager shows as such. A folder package is hashed as it would be
    /// packed (no <c>.meta</c> files, no <c>.git/</c>).
    /// </summary>
    public static class ModSigning
    {
        public const string FileName = "signature.toml";
        public const string Algorithm = "rsa-pkcs1-sha256";
        const string Header = "open-skylines package signature 1";
        const int MaxSignerLength = 100;

        static readonly ConditionalWeakTable<ModPackage, Dictionary<ModTrust, (int Version, ModSignatureReport Report)>> s_Cache =
            new ConditionalWeakTable<ModPackage, Dictionary<ModTrust, (int Version, ModSignatureReport Report)>>();

        /// <summary>
        /// The text that is signed. Throws <see cref="ModException"/> for a
        /// path that cannot be listed on one line.
        /// </summary>
        public static string SignedText(ModPackage package, string signer)
        {
            var text = new StringBuilder();
            text.Append(Header).Append('\n');
            text.Append("signer ").Append(signer ?? string.Empty).Append('\n');
            foreach (string path in package.ListFiles())
            {
                if (path == FileName) continue;
                if (path.IndexOf('\n') >= 0 || path.IndexOf('\r') >= 0)
                {
                    throw new ModException($"{package.Id}: a file name contains a line break");
                }

                text.Append(Hex(Sha256(package.ReadBytes(path)))).Append(' ').Append(path).Append('\n');
            }

            return text.ToString();
        }

        /// <summary>The <c>signature.toml</c> text that signs <paramref name="package"/> as it is now.</summary>
        public static string CreateSignature(ModPackage package, ModSigningKey key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            foreach (string path in package.ListFiles())
            {
                if (path.EndsWith(ModSigningKey.Extension, StringComparison.OrdinalIgnoreCase) || LooksLikeKeyFile(package.ReadBytes(path)))
                {
                    throw new ModException($"{package.Id}: '{path}' looks like a private signing key; it must never be inside a package");
                }
            }

            byte[] hash = Sha256(Encoding.UTF8.GetBytes(SignedText(package, key.Signer)));
            return new TomlWriter()
                .Comment("Package signature (docs/MODDING.md, \"Signing\"). Changing any file of the package breaks it.")
                .Set("format", 1)
                .Set("algorithm", Algorithm)
                .Set("signer", key.Signer)
                .Set("key", key.PublicKey.Text)
                .Set("signature", Convert.ToBase64String(key.SignHash(hash)))
                .ToString();
        }

        /// <summary>Signs a package folder in place: writes its <c>signature.toml</c>, replacing an old one. Pack it afterwards.</summary>
        public static ModPublicKey SignFolder(string folder, ModSigningKey key)
        {
            if (!Directory.Exists(folder)) throw new ModException($"{folder} is not a package folder");
            string signature;
            using (ModPackage package = ModPackage.Open(folder))
            {
                signature = CreateSignature(package, key);
            }

            File.WriteAllText(Path.Combine(folder, FileName), signature);
            return key.PublicKey;
        }

        /// <summary>Signs a package folder, then packs it into a .osmod file (<see cref="ModPackage.Pack"/>).</summary>
        public static void SignAndPack(string folder, string outputFile, ModSigningKey key)
        {
            SignFolder(folder, key);
            ModPackage.Pack(folder, outputFile);
        }

        /// <summary>Checks a package against the player's trust (<see cref="ModTrust.Current"/>).</summary>
        public static ModSignatureReport Verify(ModPackage package) => Verify(package, ModTrust.Current);

        /// <summary>Checks a package's signature. Remembered per package object and trust.</summary>
        public static ModSignatureReport Verify(ModPackage package, ModTrust trust)
        {
            if (package == null) throw new ArgumentNullException(nameof(package));
            trust ??= ModTrust.GameOnly();
            Dictionary<ModTrust, (int Version, ModSignatureReport Report)> cached = s_Cache.GetOrCreateValue(package);
            lock (cached)
            {
                if (!cached.TryGetValue(trust, out var entry) || entry.Version != trust.Version)
                {
                    ModSignatureReport report;
                    try
                    {
                        report = Check(package, trust);
                    }
                    catch (Exception e) when (e is ModException || e is FormatException || e is ArgumentException || e is CryptographicException)
                    {
                        report = Invalid(e.Message); // whatever is wrong with a signature, it does not count
                    }

                    cached[trust] = entry = (trust.Version, report);
                }

                return entry.Report;
            }
        }

        static ModSignatureReport Check(ModPackage package, ModTrust trust)
        {
            if (!package.Exists(FileName))
            {
                return new ModSignatureReport(ModSignatureStatus.Unsigned);
            }

            // What is hashed below is what the game reads afterwards: a signed
            // folder is read into memory once, so a git update running at the
            // same time cannot swap files after the check (#517).
            package.LoadIntoMemory();

            Dictionary<string, object> toml;
            try
            {
                byte[] raw = package.ReadBytes(FileName);
                toml = TomlLite.Parse(Encoding.UTF8.GetString(raw));
            }
            catch (TomlLite.ParseException e)
            {
                return Invalid($"{FileName}: {e.Message}");
            }

            if (!(toml.TryGetValue("format", out object format) && format is long f && f == 1))
            {
                return Invalid($"{FileName} has an unknown format");
            }

            if (!(toml.TryGetValue("algorithm", out object algorithm) && Algorithm.Equals(algorithm as string)))
            {
                return Invalid($"{FileName} uses an unknown algorithm");
            }

            string signer = toml.TryGetValue("signer", out object s) ? s as string : null;
            if (!IsValidSigner(signer))
            {
                return Invalid($"{FileName} has no valid signer name");
            }

            if (!(toml.TryGetValue("key", out object keyText) && keyText is string kt))
            {
                return Invalid($"{FileName} has no key");
            }

            if (!ModPublicKey.TryParse(kt, out ModPublicKey key, out string keyError))
            {
                return Invalid($"{FileName}: {keyError}");
            }

            byte[] signature;
            try
            {
                signature = Convert.FromBase64String(toml.TryGetValue("signature", out object sig) ? sig as string ?? string.Empty : string.Empty);
            }
            catch (FormatException)
            {
                return Invalid($"{FileName}: the signature is not valid base64", key, signer);
            }

            string text;
            try
            {
                text = SignedText(package, signer);
            }
            catch (ModException e)
            {
                return Invalid(e.Message, key, signer);
            }

            if (signature.Length == 0 || !VerifyHash(key, Sha256(Encoding.UTF8.GetBytes(text)), signature))
            {
                return Invalid("the files do not match the signature: the package was changed after it was signed", key, signer);
            }

            return trust.IsTrusted(key.Fingerprint)
                ? new ModSignatureReport(ModSignatureStatus.Trusted, key, signer, trust.NameOf(key.Fingerprint))
                : new ModSignatureReport(ModSignatureStatus.UnknownKey, key, signer);
        }

        /// <summary>
        /// Leaves out packages whose signature is invalid (changed after
        /// signing, or unreadable), adding a line to <paramref name="errors"/>
        /// for each; unsigned and unknown-key packages stay (the mod manager
        /// labels them).
        /// </summary>
        public static List<ModPackage> DropInvalid(List<ModPackage> packages, ModTrust trust, List<string> errors)
        {
            var kept = new List<ModPackage>(packages.Count);
            foreach (ModPackage p in packages)
            {
                ModSignatureReport report = Verify(p, trust);
                if (report.Status == ModSignatureStatus.Invalid)
                {
                    errors?.Add($"{Path.GetFileName(p.Location)}: its signature is broken ({report.Problem}); it will not load.");
                    p.Dispose();
                }
                else
                {
                    kept.Add(p);
                }
            }

            return kept;
        }

        /// <summary>
        /// Whether the package's C# may run: only when signed by a trusted
        /// key. The rule C# plugin loading must follow once it exists.
        /// </summary>
        public static bool MayRunCSharp(ModPackage package, ModTrust trust) =>
            (package.Manifest.Kind & ModKind.CSharp) != 0 && Verify(package, trust).Status == ModSignatureStatus.Trusted;

        internal static bool VerifyHash(ModPublicKey key, byte[] sha256, byte[] signature)
        {
            try
            {
                using RSA rsa = RSA.Create();
                rsa.ImportParameters(key.Parameters());
                try
                {
                    return rsa.VerifyHash(sha256, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
                catch (Exception e) when (e is NotImplementedException || e is NotSupportedException || e is PlatformNotSupportedException)
                {
                    // Older Mono profiles: the same PKCS#1 v1.5 check through the deformatter.
                    var deformatter = new RSAPKCS1SignatureDeformatter(rsa);
                    deformatter.SetHashAlgorithm("SHA256");
                    return deformatter.VerifySignature(sha256, signature);
                }
            }
            catch (CryptographicException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false; // a signature of the wrong length on some runtimes
            }
        }

        public static bool IsValidSigner(string signer) =>
            !string.IsNullOrWhiteSpace(signer) && signer.Length <= MaxSignerLength && signer == signer.Trim() && !signer.Any(char.IsControl);

        internal static void CheckSigner(string signer)
        {
            if (!IsValidSigner(signer))
            {
                throw new ModException($"a signer name is one line of 1 to {MaxSignerLength} characters");
            }
        }

        static bool LooksLikeKeyFile(byte[] bytes)
        {
            byte[] marker = Encoding.UTF8.GetBytes(ModSigningKey.FileMarker);
            int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            if (bytes.Length - start < marker.Length) return false;
            for (int i = 0; i < marker.Length; i++)
            {
                if (bytes[start + i] != marker[i]) return false;
            }

            return true;
        }

        static ModSignatureReport Invalid(string problem, ModPublicKey key = null, string signer = null) =>
            new ModSignatureReport(ModSignatureStatus.Invalid, key, signer, problem: problem);

        internal static byte[] Sha256(byte[] data)
        {
            using SHA256 sha = SHA256.Create();
            return sha.ComputeHash(data);
        }

        internal static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
