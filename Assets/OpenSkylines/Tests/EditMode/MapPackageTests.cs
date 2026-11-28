using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #574: the scenario editor's map exported alone, as a map package:
    /// its manifest, its settings' checks, the checks of the written package,
    /// and how the new-game screen finds a package's maps. Plain C#; runs in
    /// Unity and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class MapPackageTests
    {
        static MapExport Export() => new MapExport
        {
            PackageId = "me.river-valley-map",
            Name = "River \"Valley\"",
            Description = "Two lines\nof text",
            Version = "1.2.0",
        };

        [Test]
        public void TheManifestIsAMapPackageThatRunsNothing()
        {
            MapExport e = Export();
            Assert.That(e.Validate(), Is.Empty);
            ModManifest m = ModManifest.Parse(e.ManifestToml());
            Assert.That(m.Id, Is.EqualTo("me.river-valley-map"));
            Assert.That(m.Name, Is.EqualTo("River \"Valley\""));
            Assert.That(m.Version.ToString(), Is.EqualTo("1.2.0"));
            Assert.That(m.Categories, Has.Member(ModCategory.Maps));
            Assert.That(m.Categories, Has.No.Member(ModCategory.Scenarios));
            Assert.That(m.Scenarios, Is.Empty);
            Assert.That(m.Kind & (ModKind.Lua | ModKind.CSharp), Is.EqualTo(ModKind.None));
            Assert.That(e.MapPath, Is.EqualTo("maps/river-valley"));
        }

        [Test]
        public void BadSettingsAreRefused()
        {
            MapExport e = Export();
            e.PackageId = "Not An Id";
            Assert.That(e.Validate(), Is.Not.Empty);

            e = Export();
            e.PackageId = "core.maps";
            Assert.That(e.Validate(), Is.Not.Empty, "core ids are the game's");

            e = Export();
            e.Name = "  ";
            Assert.That(e.Validate(), Is.Not.Empty);

            e = Export();
            e.Name = "!!!";
            Assert.That(e.Validate(), Is.Not.Empty, "no letter or digit for a folder name");

            e = Export();
            e.MapId = "../escape";
            Assert.That(e.Validate(), Is.Not.Empty, "the map's folder stays a plain slug");

            e = Export();
            e.Version = "one";
            Assert.That(e.Validate(), Is.Not.Empty);
        }

        [Test]
        public void TheWrittenPackageMustHoldExactlyItsMap()
        {
            MapExport e = Export();
            ModManifest m = ModManifest.Parse(e.ManifestToml());
            Assert.That(e.CheckWritten(m, new[] { "manifest.toml", "maps/river-valley/map.json", "maps/river-valley/tiles/0_0.bin" }), Is.Empty);
            Assert.That(e.CheckWritten(m, new[] { "manifest.toml" }), Is.Not.Empty, "no map");
            Assert.That(e.CheckWritten(m, new[] { "maps/river-valley/map.json", "maps/other/map.json" }), Is.Not.Empty, "two maps");
            Assert.That(e.CheckWritten(null, new[] { "maps/river-valley/map.json" }), Is.Not.Empty);

            ModManifest other = ModManifest.Parse(new MapExport { PackageId = "me.other", Name = "Other" }.ManifestToml());
            Assert.That(e.CheckWritten(other, new[] { "maps/river-valley/map.json" }), Is.Not.Empty, "another package's manifest");
        }

        [Test]
        public void APackagesMapsAreTheFoldersWithAMapFile()
        {
            Assert.That(ScenarioPackage.MapFoldersIn(new[]
            {
                "manifest.toml", "maps/b/map.json", "maps/a/map.json", "maps/a/tiles/x.bin", "maps/a/notmap.json", "cities/a.ossave",
            }), Is.EqualTo(new[] { "maps/a", "maps/b" }));
            Assert.That(ScenarioPackage.MapFoldersIn(new[] { "map.json" }), Is.EqualTo(new[] { string.Empty }));
            Assert.That(ScenarioPackage.MapFoldersIn(null), Is.Empty);
        }
    }
}
