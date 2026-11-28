using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>Signed verification results in a repository index (#409): made by the repository, read and trusted by the game.</summary>
    public class RepositoryVerificationTests
    {
        const string IndexUrl = "https://example.org/packages/index.json";
        const string Sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        static readonly SemVersion Game = new SemVersion(0, 2, 3);
        static readonly DateTime When = new DateTime(2026, 11, 28, 10, 30, 0, DateTimeKind.Utc);

        static ModSigningKey s_Key;
        static ModSigningKey s_Other;
        static ModSigningKey Key => s_Key ??= ModSigningKey.Generate("Example repository", 2048);
        static ModSigningKey Other => s_Other ??= ModSigningKey.Generate("Someone else", 2048);

        static ModTrust Trusting(ModSigningKey key)
        {
            ModTrust t = ModTrust.GameOnly();
            t.Trust(key.PublicKey.Fingerprint, "Example (checked)");
            return t;
        }

        static ModVerificationResult Result(bool passed, params string[] failures)
        {
            ModPackage p = ModPackage.FromMemory("id = \"a.props\"\nversion = \"1.2.0\"\n");
            ModVerificationResult r = ModVerification.Verify(p, null, Game, new[] { "1" }, When);
            r.Passed = passed;
            r.Failures = failures.ToList();
            return r;
        }

        static string Index(string verifiedJson, string sha = Sha, string version = "1.2.0") =>
            "{\"format\": 1, \"name\": \"Example\", \"packages\": [{\"id\": \"a.props\", \"name\": \"Props\", \"versions\": [" +
            "{\"version\": \"" + version + "\", \"url\": \"a.props-" + version + ".osmod\", \"sha256\": \"" + sha + "\", \"size\": 100" +
            (verifiedJson == null ? string.Empty : ", \"verified\": " + verifiedJson) + "}]}]}";

        static RepositoryVersion Read(string json, List<string> errors = null) =>
            RepositoryIndex.Parse(json, IndexUrl, errors).Packages.Single().Versions.Single();

        [Test]
        public void ASignedResultRoundTripsThroughTheIndexAndCountsOnlyWithATrustedKey()
        {
            string json = RepositoryVerification.Create(Result(true), Sha, Key).ToJson();
            var errors = new List<string>();
            RepositoryVersion v = Read(Index(json), errors);
            Assert.That(errors, Is.Empty);
            Assert.That(v.Verification, Is.Not.Null);
            Assert.That(v.Verification.Passed, Is.True);
            Assert.That(v.Verification.Game, Is.EqualTo(Game));
            Assert.That(v.Verification.CheckedUtc, Is.EqualTo(When));
            Assert.That(v.Verification.Fingerprint, Is.EqualTo(Key.PublicKey.Fingerprint));

            Assert.That(v.Verification.Check(Trusting(Key)), Is.EqualTo(RepositoryVerificationStatus.Trusted));
            Assert.That(v.Verification.ShownName(Trusting(Key)), Is.EqualTo("Example (checked)"));
            Assert.That(v.Verification.Check(ModTrust.GameOnly()), Is.EqualTo(RepositoryVerificationStatus.UnknownKey));
            Assert.That(v.Verification.Check(Trusting(Other)), Is.EqualTo(RepositoryVerificationStatus.UnknownKey));
            Assert.That(RepositoryVerification.Shows(v.Verification, ModTrust.GameOnly(), null, Game), Is.False, "an unknown key is never shown as verified");
            Assert.That(RepositoryVerification.Shows(v.Verification, Trusting(Key), null, Game), Is.True);
        }

        [Test]
        public void TrustingTheKeyLaterIsSeen()
        {
            RepositoryVerification r = Read(Index(RepositoryVerification.Create(Result(true), Sha, Key).ToJson())).Verification;
            ModTrust trust = ModTrust.GameOnly();
            Assert.That(r.Check(trust), Is.EqualTo(RepositoryVerificationStatus.UnknownKey));
            trust.Trust(Key.PublicKey.Fingerprint, "Example");
            Assert.That(r.Check(trust), Is.EqualTo(RepositoryVerificationStatus.Trusted));
        }

        [Test]
        public void AResultMovedToAnotherFileOrEditedNoLongerChecks()
        {
            string json = RepositoryVerification.Create(Result(false, "a.props: plugins/x.lua calls game.nope"), Sha, Key).ToJson();
            ModTrust trust = Trusting(Key);
            Assert.That(Read(Index(json)).Verification.Check(trust), Is.EqualTo(RepositoryVerificationStatus.Trusted));
            Assert.That(Read(Index(json)).Verification.Failures, Has.Member("a.props: plugins/x.lua calls game.nope"));

            // Another file, another version: the signature names the SHA-256 and the version it was made for.
            Assert.That(Read(Index(json, sha: new string('b', 64))).Verification.Check(trust), Is.EqualTo(RepositoryVerificationStatus.Invalid));
            Assert.That(Read(Index(json, version: "1.2.1")).Verification.Check(trust), Is.EqualTo(RepositoryVerificationStatus.Invalid));

            // A failed check turned into a pass, a failure dropped, another game version.
            Assert.That(Read(Index(json.Replace("\"passed\": false", "\"passed\": true"))).Verification.Check(trust), Is.EqualTo(RepositoryVerificationStatus.Invalid));
            Assert.That(Read(Index(json.Replace("\"a.props: plugins/x.lua calls game.nope\"", string.Empty))).Verification.Check(trust), Is.EqualTo(RepositoryVerificationStatus.Invalid));
            Assert.That(Read(Index(json.Replace("\"game\": \"0.2.3\"", "\"game\": \"0.9.0\""))).Verification.Check(trust), Is.EqualTo(RepositoryVerificationStatus.Invalid));
            Assert.That(RepositoryVerification.Shows(Read(Index(json, sha: new string('b', 64))).Verification, trust, null, Game), Is.False);
        }

        [Test]
        public void AMalformedOrOversizedResultIsDroppedButTheVersionStays()
        {
            string good = RepositoryVerification.Create(Result(true), Sha, Key).ToJson();
            string[] bad =
            {
                "\"yes\"",
                good.Replace("\"passed\": true", "\"passed\": \"true\""),
                good.Replace("\"game\": \"0.2.3\"", "\"game\": \"soon\""),
                good.Replace("\"checked\": \"2026-11-28T10:30:00Z\"", "\"checked\": \"yesterday\""),
                good.Replace("\"failures\": []", "\"failures\": [" + string.Join(", ", Enumerable.Repeat("\"x\"", RepositoryVerification.MaxFailures + 1)) + "]"),
                good.Replace("\"failures\": []", "\"failures\": [\"" + new string('x', RepositoryVerification.MaxFailureLength + 1) + "\"]"),
                good.Replace("\"failures\": []", "\"failures\": [\"two\\nlines\"]"),
                good.Replace("\"signer\": \"Example repository\"", "\"signer\": \"\""),
                good.Replace("\"key\": \"rsa:", "\"key\": \"rsa:" + new string('A', RepositoryVerification.MaxKeyLength)),
                good.Replace("\"signature\": \"", "\"signature\": \"" + new string('A', RepositoryVerification.MaxSignatureLength)),
                good.Replace("\"signature\": \"", "\"signature\": \"!!"),
            };
            foreach (string b in bad)
            {
                var errors = new List<string>();
                RepositoryVersion v = Read(Index(b), errors);
                Assert.That(v.Verification, Is.Null, b);
                Assert.That(errors.Count, Is.EqualTo(1), b);
                Assert.That(v.Sha256, Is.EqualTo(Sha), "the version itself is kept");
            }

            Assert.That(Read(Index(null)).Verification, Is.Null, "no result at all");
        }

        [Test]
        public void ACheckThePlayerRanHereTakesPrecedence()
        {
            RepositoryVerification repo = Read(Index(RepositoryVerification.Create(Result(true), Sha, Key).ToJson())).Verification;
            ModTrust trust = Trusting(Key);
            ModVerificationResult local = Result(false, "a.props: broken here");
            Assert.That(RepositoryVerification.Shows(repo, trust, local, Game), Is.False);
            Assert.That(RepositoryVerification.Shows(repo, trust, local, new SemVersion(0, 3, 0)), Is.True, "a local check on another game version does not count");
        }

        [Test]
        public void FailuresAreMadeOneBoundedLineWhenSigned()
        {
            var many = Enumerable.Range(0, 50).Select(i => "line " + i + "\nmore").ToArray();
            RepositoryVerification r = RepositoryVerification.Create(Result(false, many), Sha, Key);
            Assert.That(r.Failures.Count, Is.EqualTo(RepositoryVerification.MaxFailures));
            Assert.That(r.Failures.All(f => f.IndexOf('\n') < 0), Is.True);
            Assert.That(Read(Index(r.ToJson())).Verification.Check(Trusting(Key)), Is.EqualTo(RepositoryVerificationStatus.Trusted));
            Assert.Throws<ModException>(() => RepositoryVerification.Create(Result(true), "not a hash", Key));
        }
    }
}
