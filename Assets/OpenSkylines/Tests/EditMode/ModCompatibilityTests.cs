using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Package listings (#404): the compatibility badge against the running
    /// game version and the <c>thumbnail</c> of a manifest.
    /// </summary>
    public class ModCompatibilityTests
    {
        static readonly SemVersion Game = new SemVersion(0, 2, 3);

        static ModPackage Package(string id, string version, string extra = "") =>
            ModPackage.FromMemory($"id = \"{id}\"\nversion = \"{version}\"\n{extra}\n");

        static ModCompatibilityReport Check(ModPackage package, params ModPackage[] others) =>
            ModCompatibility.Check(package, others.Concat(new[] { package }).ToList(), Game, new[] { "1" });

        [TestCase(">=0.1, <0.2", false)] // crossed a breaking release (0.x minor)
        [TestCase("^0.1", false)]
        [TestCase("<0.2.0", false)]
        [TestCase(">=0.1, <0.1.5", false)]
        [TestCase(">=0.3", false)] // too old a game
        [TestCase("<=0.2.1", true)] // same 0.2 line, just newer
        [TestCase(">=0.2, <0.2.2", true)]
        [TestCase("=0.2.1", true)]
        [TestCase("^0.2", false)] // matches: not outgrown
        [TestCase("*", false)]
        public void RangeIsOutgrownOnlyWithinACompatibilityLine(string range, bool outgrown)
        {
            Assert.That(VersionRange.Parse(range).IsOutgrownBy(Game), Is.EqualTo(outgrown));
        }

        [Test]
        public void OutgrownForMajorVersionsKeepsToTheMajor()
        {
            Assert.That(VersionRange.Parse("<1.3").IsOutgrownBy(new SemVersion(1, 4, 0)), Is.True);
            Assert.That(VersionRange.Parse("^1.2").IsOutgrownBy(new SemVersion(2, 0, 0)), Is.False);
            Assert.That(VersionRange.Parse("<2.0").IsOutgrownBy(new SemVersion(2, 1, 0)), Is.False);
        }

        [Test]
        public void BadgeStates()
        {
            Assert.That(Check(Package("a.ok", "1.0.0", "game = \">=0.2, <0.3\"")).State, Is.EqualTo(ModCompatibilityState.Compatible));
            Assert.That(Check(Package("a.any", "1.0.0")).Reasons, Is.Empty);

            ModCompatibilityReport untested = Check(Package("a.old", "1.0.0", "game = \"<=0.2.1\""));
            Assert.That(untested.State, Is.EqualTo(ModCompatibilityState.Untested));
            StringAssert.Contains("<=0.2.1", untested.Reasons.Single());

            Assert.That(Check(Package("a.broken", "1.0.0", "game = \">=0.1, <0.2\"")).State, Is.EqualTo(ModCompatibilityState.Incompatible));
            Assert.That(Check(Package("a.future", "1.0.0", "game = \">=0.5\"")).State, Is.EqualTo(ModCompatibilityState.Incompatible));

            ModCompatibilityReport api = Check(Package("a.api", "1.0.0", "api = \"7\""));
            Assert.That(api.State, Is.EqualTo(ModCompatibilityState.Incompatible));
            StringAssert.Contains("7", api.Reasons.Single());
        }

        [Test]
        public void MissingAndWrongDependencies()
        {
            ModPackage needs = Package("a.needs", "1.0.0", "[dependencies]\n\"b.lib\" = \">=2.0\"\n\"c.other\" = \"*\"");
            ModCompatibilityReport none = Check(needs);
            Assert.That(none.State, Is.EqualTo(ModCompatibilityState.MissingDependencies));
            Assert.That(none.MissingIds, Is.EqualTo(new[] { "b.lib", "c.other" }));
            Assert.That(none.Reasons.Count, Is.EqualTo(2));

            ModCompatibilityReport old = Check(needs, Package("b.lib", "1.4.0"), Package("c.other", "1.0.0"));
            Assert.That(old.State, Is.EqualTo(ModCompatibilityState.MissingDependencies));
            Assert.That(old.MissingIds, Is.Empty);
            StringAssert.Contains("installed: 1.4.0", old.Reasons.Single());

            Assert.That(Check(needs, Package("b.lib", "2.1.0"), Package("c.other", "1.0.0")).State, Is.EqualTo(ModCompatibilityState.Compatible));

            // A dependency that is installed but cannot load on this game counts too.
            ModCompatibilityReport deep = Check(needs, Package("b.lib", "2.1.0", "game = \">=0.9\""), Package("c.other", "1.0.0"));
            Assert.That(deep.State, Is.EqualTo(ModCompatibilityState.MissingDependencies));
        }

        [Test]
        public void IncompatibleOutranksMissingDependencies()
        {
            ModPackage both = Package("a.both", "1.0.0", "game = \">=0.9\"\n[dependencies]\n\"b.lib\" = \"*\"");
            ModCompatibilityReport report = Check(both);
            Assert.That(report.State, Is.EqualTo(ModCompatibilityState.Incompatible));
            Assert.That(report.Reasons.Count, Is.EqualTo(2));
        }

        [Test]
        public void BestVersionGivesTheBadge()
        {
            ModPackage v1 = Package("a.multi", "1.0.0", "game = \">=0.2, <0.3\"");
            ModPackage v2 = Package("a.multi", "2.0.0", "game = \">=0.5\"");
            var installed = new List<ModPackage> { v1, v2 };
            ModCompatibilityReport best = ModCompatibility.Best(installed, installed, Game, new[] { "1" });
            Assert.That(best.State, Is.EqualTo(ModCompatibilityState.Compatible));
            Assert.That(best.Package, Is.SameAs(v1));
        }

        // ---------- Thumbnails ----------

        static byte[] Png(int w, int h, int padding = 0)
        {
            var b = new List<byte> { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
            b.AddRange(BigEndian(w));
            b.AddRange(BigEndian(h));
            b.AddRange(new byte[5 + padding]);
            return b.ToArray();
        }

        static byte[] Jpeg(int w, int h)
        {
            var b = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0, 16 };
            b.AddRange(new byte[14]); // APP0 body
            b.AddRange(new byte[] { 0xFF, 0xC0, 0, 17, 8, (byte)(h >> 8), (byte)h, (byte)(w >> 8), (byte)w, 3 });
            b.AddRange(new byte[9]);
            return b.ToArray();
        }

        static byte[] BigEndian(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

        [Test]
        public void ReadsPictureSizesFromHeaders()
        {
            Assert.That(ModThumbnail.TryReadSize(Png(640, 360), out int w, out int h), Is.True);
            Assert.That((w, h), Is.EqualTo((640, 360)));
            Assert.That(ModThumbnail.TryReadSize(Jpeg(320, 180), out w, out h), Is.True);
            Assert.That((w, h), Is.EqualTo((320, 180)));
            Assert.That(ModThumbnail.TryReadSize(new byte[] { 1, 2, 3 }, out _, out _), Is.False);
        }

        [Test]
        public void ThumbnailRules()
        {
            Assert.That(ModThumbnail.Problems(Png(640, 360)), Is.Empty);
            Assert.That(ModThumbnail.Problems(Jpeg(320, 180)), Is.Empty);
            Assert.That(ModThumbnail.Problems(Png(1280, 720)).Count, Is.EqualTo(1)); // too large
            Assert.That(ModThumbnail.Problems(Png(64, 36)).Count, Is.EqualTo(1)); // too small
            Assert.That(ModThumbnail.Problems(Png(300, 300)).Count, Is.EqualTo(1)); // square
            Assert.That(ModThumbnail.Problems(Png(640, 360, ModThumbnail.MaxBytes)).Count, Is.EqualTo(1)); // too many bytes
            Assert.That(ModThumbnail.Problems(new byte[] { 1, 2, 3 }).Count, Is.EqualTo(1));
        }

        [Test]
        public void ManifestNamesAThumbnail()
        {
            Assert.That(Package("a.pic", "1.0.0", "thumbnail = \"./pics\\\\cover.png\"").Manifest.Thumbnail, Is.EqualTo("pics/cover.png"));
            Assert.That(Package("a.none", "1.0.0").Manifest.Thumbnail, Is.Empty);
            Assert.Throws<ModException>(() => Package("a.gif", "1.0.0", "thumbnail = \"cover.gif\""));
            Assert.Throws<ModException>(() => Package("a.escape", "1.0.0", "thumbnail = \"../cover.png\""));
        }

        [Test]
        public void PackageThumbnailIsReadOnlyWhenUsable()
        {
            const string manifest = "id = \"a.pic\"\nversion = \"1.0.0\"\nthumbnail = \"thumbnail.png\"\n";
            Assert.That(ModThumbnail.Read(ModPackage.FromMemoryBinary(manifest, new Dictionary<string, byte[]> { ["thumbnail.png"] = Png(640, 360) })), Is.Not.Null);
            Assert.That(ModThumbnail.Read(ModPackage.FromMemoryBinary(manifest, new Dictionary<string, byte[]> { ["thumbnail.png"] = Png(400, 400) })), Is.Null);
            Assert.That(ModThumbnail.Read(ModPackage.FromMemoryBinary(manifest, new Dictionary<string, byte[]>())), Is.Null);
            Assert.That(ModThumbnail.Read(Package("a.none", "1.0.0")), Is.Null);
        }

        [Test]
        public void DraftKeepsTheThumbnail()
        {
            var draft = new ModManifestDraft { Id = "a.pic", Name = "Pic", Thumbnail = "cover.jpg" };
            Assert.That(draft.Validate(), Is.Empty);
            ModManifest parsed = ModManifest.Parse(draft.ToToml());
            Assert.That(parsed.Thumbnail, Is.EqualTo("cover.jpg"));
            Assert.That(ModManifestDraft.From(parsed).Thumbnail, Is.EqualTo("cover.jpg"));

            draft.Thumbnail = "cover.bmp";
            Assert.That(draft.Validate(), Is.Not.Empty);
        }

        [Test]
        public void PackingToolsGenerateUnlessTheAuthorNamedTheirOwn()
        {
            Assert.That(ModThumbnail.ShouldGenerate(""), Is.True);
            Assert.That(ModThumbnail.ShouldGenerate(ModThumbnail.GeneratedFileName), Is.True);
            Assert.That(ModThumbnail.ShouldGenerate("cover.png"), Is.False);

            string folder = Path.Combine(Path.GetTempPath(), "os-thumb-" + Guid.NewGuid().ToString("N"));
            try
            {
                var draft = new ModManifestDraft { Id = "a.pic", Name = "Pic" };
                AssetPackageFolder.WriteManifest(folder, draft);
                Assert.That(AssetPackageFolder.CheckThumbnail(folder, draft.Thumbnail).All(r => r.Severity == CheckSeverity.Info));

                Assert.That(AssetPackageFolder.WriteGeneratedThumbnail(folder, draft, Png(640, 360)), Is.True);
                Assert.That(draft.Thumbnail, Is.EqualTo(ModThumbnail.GeneratedFileName));
                Assert.That(AssetPackageFolder.CheckThumbnail(folder, draft.Thumbnail), Is.Empty);

                draft.Thumbnail = "cover.png";
                Assert.That(AssetPackageFolder.WriteGeneratedThumbnail(folder, draft, Png(640, 360)), Is.False);
                Assert.That(AssetPackageFolder.CheckThumbnail(folder, draft.Thumbnail).Single().Severity, Is.EqualTo(CheckSeverity.Error));
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
    }
}
