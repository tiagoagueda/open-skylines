using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Core.Modding
{
    /// <summary>What a repository's signed verification result is worth here.</summary>
    public enum RepositoryVerificationStatus
    {
        /// <summary>The signature checks, and its key is one the player (or the game) trusts: shown as "Verified by &lt;name&gt;".</summary>
        Trusted,
        /// <summary>The signature checks, but nobody here trusts its key: shown only as a note, never as a badge.</summary>
        UnknownKey,
        /// <summary>The signature does not check, or cannot be read: ignored.</summary>
        Invalid,
    }

    /// <summary>
    /// A verification result a repository publishes for one version in its
    /// index (#409): "this file passed (or failed) <see cref="ModVerification"/>
    /// on game version X", signed with the repository's key using the
    /// package signing keys (<see cref="ModSigningKey"/>, RSA PKCS#1 v1.5 over
    /// SHA-256). In <c>index.json</c>, a version's <c>verified</c> object:
    /// <code>
    /// "verified": { "game": "0.5.0", "passed": true, "checked": "2026-11-28T10:30:00Z",
    ///   "failures": [], "signer": "Open Skylines content", "key": "rsa:AQAB:...", "signature": "..." }
    /// </code>
    /// The signature covers <see cref="SignedText"/>, which names the package
    /// id, version and the file's SHA-256 from the same index entry, so a
    /// result cannot be moved to another file. The game counts it only when
    /// the signature checks against a key the player trusts; a check the
    /// player ran here takes precedence. Everything read from an index is
    /// bounded (lengths, counts), and a bad entry drops only the result, not
    /// the version. Written by <c>ossign attest</c> (Tools/modding/build_index.py --attest).
    /// </summary>
    public sealed class RepositoryVerification
    {
        public const string JsonKey = "verified";
        const string Header = "open-skylines repository verification 1";
        const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

        /// <summary>Most failure lines kept, and their length.</summary>
        public const int MaxFailures = 20;
        public const int MaxFailureLength = 300;

        /// <summary>Longest key text (an 8192-bit key is about 1400 characters) and signature (base64) accepted.</summary>
        public const int MaxKeyLength = 4096;
        public const int MaxSignatureLength = 2048;

        public string Id { get; private set; } = string.Empty;
        public SemVersion Version { get; private set; }

        /// <summary>SHA-256 of the <c>.osmod</c> file the result is about (the index entry's <c>sha256</c>).</summary>
        public string Sha256 { get; private set; } = string.Empty;

        public SemVersion Game { get; private set; }
        public bool Passed { get; private set; }
        public DateTime CheckedUtc { get; private set; }
        public IReadOnlyList<string> Failures { get; private set; } = Array.Empty<string>();

        /// <summary>The name in the result (signed, but chosen by whoever holds the key).</summary>
        public string Signer { get; private set; } = string.Empty;

        public ModPublicKey Key { get; private set; }
        public string Fingerprint => Key?.Fingerprint ?? string.Empty;

        byte[] m_Signature = Array.Empty<byte>();

        readonly object m_Lock = new object();
        ModTrust m_CheckedTrust;
        int m_CheckedVersion = -1;
        RepositoryVerificationStatus m_Status;
        bool? m_SignatureMatches;

        RepositoryVerification()
        {
        }

        /// <summary>The text that is signed: header, signer, the file it is about, and the result.</summary>
        public static string SignedText(string signer, string id, SemVersion version, string sha256, SemVersion game, bool passed, DateTime checkedUtc, IEnumerable<string> failures)
        {
            var text = new StringBuilder();
            text.Append(Header).Append('\n');
            text.Append("signer ").Append(signer).Append('\n');
            text.Append("id ").Append(id).Append('\n');
            text.Append("version ").Append(version).Append('\n');
            text.Append("sha256 ").Append(sha256).Append('\n');
            text.Append("game ").Append(game).Append('\n');
            text.Append("passed ").Append(passed ? "true" : "false").Append('\n');
            text.Append("checked ").Append(checkedUtc.ToString(DateFormat, CultureInfo.InvariantCulture)).Append('\n');
            foreach (string f in failures) text.Append("failure ").Append(f).Append('\n');
            return text.ToString();
        }

        string SignedText() => SignedText(Signer, Id, Version, Sha256, Game, Passed, CheckedUtc, Failures);

        /// <summary>Signs <paramref name="result"/> (of the file whose SHA-256 is <paramref name="sha256"/>) with the repository's key.</summary>
        public static RepositoryVerification Create(ModVerificationResult result, string sha256, ModSigningKey key)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (key == null) throw new ArgumentNullException(nameof(key));
            string sha = (sha256 ?? string.Empty).Trim().ToLowerInvariant();
            if (!ModTrust.IsFingerprint(sha)) throw new ModException("a verification result needs the file's SHA-256 (64 hex digits)");
            DateTime when = result.CheckedUtc;
            var v = new RepositoryVerification
            {
                Id = result.Id,
                Version = result.Version,
                Sha256 = sha,
                Game = result.Game,
                Passed = result.Passed,
                CheckedUtc = new DateTime(when.Year, when.Month, when.Day, when.Hour, when.Minute, when.Second, DateTimeKind.Utc),
                Failures = result.Failures.Take(MaxFailures).Select(OneLine).ToList(),
                Signer = key.Signer,
                Key = key.PublicKey,
            };
            v.m_Signature = key.SignHash(ModSigning.Sha256(Encoding.UTF8.GetBytes(v.SignedText())));
            return v;
        }

        static string OneLine(string s)
        {
            var sb = new StringBuilder(Math.Min((s ?? string.Empty).Length, MaxFailureLength));
            foreach (char c in s ?? string.Empty)
            {
                if (sb.Length >= MaxFailureLength) break;
                sb.Append(char.IsControl(c) ? ' ' : c);
            }

            return sb.ToString().Trim();
        }

        /// <summary>
        /// Reads a version's <c>verified</c> object for the file
        /// <paramref name="sha256"/> of <paramref name="id"/> <paramref name="version"/>.
        /// Null with a reason when it is not well formed (the signature itself is checked later, by <see cref="Check"/>).
        /// </summary>
        public static RepositoryVerification Read(object json, string id, SemVersion version, string sha256, out string problem)
        {
            problem = null;
            if (!(json is Dictionary<string, object> o))
            {
                problem = "its verification result is not an object";
                return null;
            }

            if (!SemVersion.TryParse(Bounded(JsonLite.Str(o, "game"), 100), out SemVersion game))
            {
                problem = "its verification result has no valid game version";
                return null;
            }

            if (!(o.TryGetValue("passed", out object p) && p is bool passed))
            {
                problem = "its verification result does not say whether it passed";
                return null;
            }

            string checkedText = Bounded(JsonLite.Str(o, "checked"), 40);
            if (checkedText == null || !DateTime.TryParseExact(checkedText, DateFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime when))
            {
                problem = "its verification result has no valid date";
                return null;
            }

            var failures = new List<string>();
            if (o.TryGetValue("failures", out object fl) && fl != null)
            {
                if (!(fl is List<object> list) || list.Count > MaxFailures)
                {
                    problem = $"its verification result has more than {MaxFailures} failures or they are not a list";
                    return null;
                }

                foreach (object f in list)
                {
                    if (!(f is string line) || line.Length > MaxFailureLength || line != line.Trim() || line.Any(char.IsControl))
                    {
                        problem = "its verification result has a failure that is not one short line";
                        return null;
                    }

                    failures.Add(line);
                }
            }

            string signer = Bounded(JsonLite.Str(o, "signer"), 200);
            if (!ModSigning.IsValidSigner(signer))
            {
                problem = "its verification result has no valid signer name";
                return null;
            }

            string keyText = Bounded(JsonLite.Str(o, "key"), MaxKeyLength);
            if (keyText == null || !ModPublicKey.TryParse(keyText, out ModPublicKey key, out string keyError))
            {
                problem = "its verification result has no usable key";
                return null;
            }

            byte[] signature;
            try
            {
                signature = Convert.FromBase64String(Bounded(JsonLite.Str(o, "signature"), MaxSignatureLength) ?? string.Empty);
            }
            catch (FormatException)
            {
                problem = "its verification result's signature is not valid base64";
                return null;
            }

            if (signature.Length == 0)
            {
                problem = "its verification result is not signed";
                return null;
            }

            return new RepositoryVerification
            {
                Id = id,
                Version = version,
                Sha256 = sha256 ?? string.Empty,
                Game = game,
                Passed = passed,
                CheckedUtc = DateTime.SpecifyKind(when, DateTimeKind.Utc),
                Failures = failures,
                Signer = signer,
                Key = key,
                m_Signature = signature,
            };
        }

        static string Bounded(string s, int max) => s == null || s.Length > max ? null : s;

        /// <summary>Whether the signature checks, and against a trusted key. Remembered per trust and its version.</summary>
        public RepositoryVerificationStatus Check(ModTrust trust)
        {
            trust ??= ModTrust.GameOnly();
            lock (m_Lock)
            {
                if (ReferenceEquals(trust, m_CheckedTrust) && trust.Version == m_CheckedVersion) return m_Status;
                if (m_SignatureMatches == null)
                {
                    bool ok;
                    try
                    {
                        ok = ModSigning.VerifyHash(Key, ModSigning.Sha256(Encoding.UTF8.GetBytes(SignedText())), m_Signature);
                    }
                    catch (Exception e) when (e is CryptographicException || e is ArgumentException || e is FormatException)
                    {
                        ok = false;
                    }

                    m_SignatureMatches = ok;
                }

                m_Status = m_SignatureMatches != true ? RepositoryVerificationStatus.Invalid
                    : trust.IsTrusted(Key.Fingerprint) ? RepositoryVerificationStatus.Trusted
                    : RepositoryVerificationStatus.UnknownKey;
                m_CheckedTrust = trust;
                m_CheckedVersion = trust.Version;
                return m_Status;
            }
        }

        /// <summary>The name to show: what the player trusted the key as, else the signer's own name.</summary>
        public string ShownName(ModTrust trust) => trust?.NameOf(Fingerprint) ?? Signer;

        /// <summary>
        /// Whether the Content page shows this repository result for a
        /// version: only when trusted, and only when the player has no check
        /// of their own (<paramref name="local"/>) for it on this game, which takes precedence.
        /// </summary>
        public static bool Shows(RepositoryVerification result, ModTrust trust, ModVerificationResult local, SemVersion? gameVersion = null)
        {
            if (result == null || result.Check(trust) != RepositoryVerificationStatus.Trusted) return false;
            SemVersion game = gameVersion ?? GameVersion.Current;
            return local == null || local.Id != result.Id || local.Version != result.Version || local.Game != game;
        }

        /// <summary>The <c>verified</c> object, as JSON (what <c>ossign attest</c> prints and build_index.py puts in the index).</summary>
        public string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\"game\": ").Append(Quote(Game.ToString()));
            sb.Append(", \"passed\": ").Append(Passed ? "true" : "false");
            sb.Append(", \"checked\": ").Append(Quote(CheckedUtc.ToString(DateFormat, CultureInfo.InvariantCulture)));
            sb.Append(", \"failures\": [").Append(string.Join(", ", Failures.Select(Quote))).Append(']');
            sb.Append(", \"signer\": ").Append(Quote(Signer));
            sb.Append(", \"key\": ").Append(Quote(Key.Text));
            sb.Append(", \"signature\": ").Append(Quote(Convert.ToBase64String(m_Signature)));
            sb.Append('}');
            return sb.ToString();
        }

        static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? string.Empty)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }

            return sb.Append('"').ToString();
        }

        public override string ToString() => $"{Id} {Version} on {Game}: {(Passed ? "passed" : "failed")}, signed by {Signer} ({ModPublicKey.ShortFingerprint(Fingerprint)})";
    }
}
