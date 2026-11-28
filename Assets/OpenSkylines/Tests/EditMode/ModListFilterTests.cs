using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>The Content page's search and origin filter (#408).</summary>
    public class ModListFilterTests
    {
        static ModPackage Package(string id, string name = null, string author = "", string description = "") =>
            ModPackage.FromMemory($"id = \"{id}\"\nversion = \"1.0.0\"\nname = \"{name ?? id}\"\nauthor = \"{author}\"\ndescription = \"{description}\"\n");

        [Test]
        public void SearchMatchesNameIdAuthorAndDescriptionIgnoringCase()
        {
            ModPackage p = Package("someone.tram-depot", "Tram Depot", "Ana Lopes", "A depot for Lisbon's trams");
            Assert.That(ModListFilter.Matches(p.Manifest, ""), Is.True, "empty search: everything");
            Assert.That(ModListFilter.Matches(p.Manifest, "tram"), Is.True);
            Assert.That(ModListFilter.Matches(p.Manifest, "SOMEONE."), Is.True, "the id");
            Assert.That(ModListFilter.Matches(p.Manifest, "lopes"), Is.True, "the author");
            Assert.That(ModListFilter.Matches(p.Manifest, "lisbon depot"), Is.True, "every word, anywhere");
            Assert.That(ModListFilter.Matches(p.Manifest, "lisbon metro"), Is.False);
        }

        [Test]
        public void AVeryLongSearchIsCutNotSlow()
        {
            string wall = string.Join(" ", Enumerable.Repeat("tram", 10_000));
            Assert.That(ModListFilter.Words(wall).Length, Is.LessThanOrEqualTo(ModListFilter.MaxQueryLength));
        }

        [Test]
        public void OriginFilterSeparatesCoreFromCustom()
        {
            ModPackage core = Package("core.base");
            ModPackage folder = Package("a.props");
            ModPackage git = Package("b.git");
            Assert.That(ModListFilter.OriginOf(core), Is.EqualTo(ModOrigin.Core));
            Assert.That(ModListFilter.OriginOf(folder), Is.EqualTo(ModOrigin.Folder));
            Assert.That(ModListFilter.OriginOf(git, location => location == git.Location), Is.EqualTo(ModOrigin.Git));
            Assert.That(ModListFilter.OriginOf(folder, null, location => true), Is.EqualTo(ModOrigin.Repository));

            var all = new List<ModPackage> { core, folder, git };
            ModOrigin Origin(ModPackage p) => p == git ? ModOrigin.Git : ModListFilter.OriginOf(p);
            Assert.That(ModListFilter.Apply(all, p => p.Manifest, Origin, "", ModOriginFilter.Core), Is.EqualTo(new[] { core }));
            Assert.That(ModListFilter.Apply(all, p => p.Manifest, Origin, "", ModOriginFilter.Custom), Is.EqualTo(new[] { folder, git }));
            Assert.That(ModListFilter.Apply(all, p => p.Manifest, Origin, "git", ModOriginFilter.Custom), Is.EqualTo(new[] { git }), "with the search");
            Assert.That(ModListFilter.Apply(all, p => p.Manifest, Origin, "", ModOriginFilter.All).Count, Is.EqualTo(3));
        }
    }
}
