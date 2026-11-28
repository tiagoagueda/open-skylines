using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>The content pre-flight before a game loads (#410): problems of the set, the smallest fix, saves against what is installed.</summary>
    public class ModPreflightTests
    {
        static readonly SemVersion Game = new SemVersion(0, 2, 3);
        static readonly string[] Apis = { "1" };

        static ModPackage Package(string id, string version, string extra = "") =>
            ModPackage.FromMemory($"id = \"{id}\"\nversion = \"{version}\"\n{extra}\n");

        static ModPreflightResult ForSet(IEnumerable<string> enabled, System.Func<string, VersionRange, bool> canGet, params ModPackage[] installed) =>
            ModPreflight.ForSet(ModPreflightKind.NewGame, installed.ToList(), enabled, canGet, Game, Apis);

        [Test]
        public void AHealthySetNeedsNoDialog()
        {
            ModPreflightResult r = ForSet(new[] { "a.props" }, null, Package("core.base", "1.0.0"), Package("a.props", "1.0.0"));
            Assert.That(r.NeedsAttention, Is.False);
            Assert.That(r.RecommendedEnabled, Is.EqualTo(new[] { "a.props" }));
        }

        [Test]
        public void TurnsOffAsLittleAsPossible()
        {
            // a.metro needs b.rail, which is missing; a.props is fine and stays on.
            ModPreflightResult r = ForSet(new[] { "a.metro", "a.props" }, null,
                Package("core.base", "1.0.0"),
                Package("a.metro", "1.0.0", "[dependencies]\n\"b.rail\" = \">=2.0\""),
                Package("a.props", "1.0.0"));
            Assert.That(r.NeedsAttention, Is.True);
            Assert.That(r.CanContinueAnyway, Is.False, "the set cannot load as it is");
            Assert.That(r.HasFix, Is.True);
            Assert.That(r.TurnsOff, Is.EqualTo(new[] { "a.metro" }));
            Assert.That(r.RecommendedEnabled, Is.EqualTo(new[] { "a.props" }));
            Assert.That(r.ByPackage().Select(g => g.Package), Has.Member("a.metro"));
        }

        [Test]
        public void TurnsOffWhatNeedsAnIncompatiblePackageToo()
        {
            ModPreflightResult r = ForSet(new[] { "a.old", "a.addon", "a.props" }, null,
                Package("a.old", "1.0.0", "game = \"^0.1\""),
                Package("a.addon", "1.0.0", "[dependencies]\n\"a.old\" = \"^1\""),
                Package("a.props", "1.0.0"));
            Assert.That(r.RecommendedEnabled, Is.EqualTo(new[] { "a.props" }));
            Assert.That(r.TurnsOff, Is.EqualTo(new[] { "a.addon", "a.old" }));
        }

        [Test]
        public void PrefersGettingAMissingDependencyWhenItCanBeGot()
        {
            ModPreflightResult r = ForSet(new[] { "a.metro" }, (id, range) => id == "b.rail",
                Package("a.metro", "1.0.0", "[dependencies]\n\"b.rail\" = \">=2.0\""));
            Assert.That(r.CanGet, Is.EqualTo(new[] { "b.rail" }));
        }

        [Test]
        public void ASaveWhosePackagesAreInstalledOpensAsItIs()
        {
            var record = new ModSetRecord(new[] { ("core.base", new SemVersion(1, 0, 0)), ("a.props", new SemVersion(1, 2, 0)) });
            ModPreflightResult r = ModPreflight.ForSave(record, new[] { Package("core.base", "1.0.0"), Package("a.props", "1.2.0") }, null, Game, Apis);
            Assert.That(r.NeedsAttention, Is.False);
            Assert.That(r.HasFix, Is.True);
        }

        [Test]
        public void ASaveWithOtherVersionsSaysWhatChangesForTheCity()
        {
            var record = new ModSetRecord(new[]
            {
                ("core.base", new SemVersion(1, 0, 0)), ("a.props", new SemVersion(1, 2, 0)), ("b.gone", new SemVersion(2, 0, 0)),
            });
            ModPreflightResult r = ModPreflight.ForSave(record,
                new[] { Package("core.base", "1.0.0"), Package("a.props", "1.3.0") }, (id, range) => id == "b.gone", Game, Apis);
            Assert.That(r.NeedsAttention, Is.True);
            Assert.That(r.SaveDifferences.Count, Is.EqualTo(2));
            Assert.That(r.CanContinueAnyway, Is.False, "as recorded it cannot load");
            Assert.That(r.HasFix, Is.True);
            Assert.That(r.RecommendedRequests.Select(q => q.Id), Is.EqualTo(new[] { "core.base", "a.props" }));
            Assert.That(r.RecommendedRequests[1].Range.Matches(new SemVersion(1, 3, 0)), Is.True);
            Assert.That(r.RecommendedRequests[1].Range.Matches(new SemVersion(1, 2, 0)), Is.False);
            ModSaveChange props = r.SaveChanges.Single(c => c.Id == "a.props");
            Assert.That(props.Used, Is.EqualTo(new SemVersion(1, 3, 0)));
            ModSaveChange gone = r.SaveChanges.Single(c => c.Id == "b.gone");
            Assert.That(gone.Used, Is.Null);
            StringAssert.Contains("missing", gone.Meaning, "it says what the city loses");
            Assert.That(r.CanGet, Is.EqualTo(new[] { "b.gone" }));
            Assert.That(r.GetRanges["b.gone"].Matches(new SemVersion(2, 0, 0)), Is.True, "the version the city was made with first");
        }

        [Test]
        public void ASaveSaysHowManyBuildingsWillBeMissing()
        {
            var usage = new ModContentUsage();
            for (int i = 0; i < 142; i++) usage.AddBuilding("city.props");
            usage.AddPlaced("city.props");
            var record = new ModSetRecord(new[] { ("core.base", new SemVersion(1, 0, 0)), ("city.props", new SemVersion(1, 2, 0)) });
            ModPreflightResult r = ModPreflight.ForSave(record, new[] { Package("core.base", "1.0.0") }, null, Game, Apis, usage);
            ModSaveChange gone = r.SaveChanges.Single();
            Assert.That(gone.Usage, Is.EqualTo((142, 1)));
            StringAssert.Contains("142", gone.Meaning);
        }

        [Test]
        public void ContentUsageIsSavedAndReadBackBounded()
        {
            var usage = new ModContentUsage();
            usage.AddBuilding("a.props");
            usage.AddPlaced("a.props");
            usage.AddPlaced("b.trees");
            usage.AddBuilding(null); // an asset whose package is unknown
            var stream = new System.IO.MemoryStream();
            usage.Write(new System.IO.BinaryWriter(stream));
            var file = new OpenSkylines.Core.Saving.SaveFile();
            file.Chunks.Add(new OpenSkylines.Core.Saving.SaveChunk(ModContentUsage.ChunkId, ModContentUsage.Version, stream.ToArray()));
            ModContentUsage read = ModContentUsage.FromSave(file);
            Assert.That(read.Of("a.props"), Is.EqualTo((1, 1)));
            Assert.That(read.Of("b.trees"), Is.EqualTo((0, 1)));
            Assert.That(read.Of("c.none"), Is.EqualTo((0, 0)));

            // A hostile count is refused, not allocated.
            var bad = new OpenSkylines.Core.Saving.SaveFile();
            bad.Chunks.Add(new OpenSkylines.Core.Saving.SaveChunk(ModContentUsage.ChunkId, 1, System.BitConverter.GetBytes(int.MaxValue)));
            Assert.That(ModContentUsage.FromSave(bad), Is.Null);
            Assert.That(ModContentUsage.FromSave(new OpenSkylines.Core.Saving.SaveFile()), Is.Null, "an older save");
        }

        [Test]
        public void OffersAVersionSwitchForAPackageThatDoesNotWorkOnThisGame()
        {
            ModPreflightResult r = ForSet(new[] { "a.old" }, (id, range) => id == "a.old",
                Package("a.old", "2.0.0", "game = \"^0.1\""));
            Assert.That(r.CanGet, Is.EqualTo(new[] { "a.old" }));
            StringAssert.Contains("version", r.GetReason("a.old"));
        }

        [Test]
        public void AMissingDependencyIsAskedForInItsRange()
        {
            VersionRange asked = null;
            ForSet(new[] { "a.metro" }, (id, range) => { asked = range; return true; },
                Package("a.metro", "1.0.0", "[dependencies]\n\"b.rail\" = \">=2.0\""), Package("b.rail", "1.4.0"));
            Assert.That(asked.Matches(new SemVersion(2, 1, 0)), Is.True);
            Assert.That(asked.Matches(new SemVersion(1, 4, 0)), Is.False, "a version switch to one that fits");
        }

        const string Boulevard = "[\"x.boulevard\"]\nclass = \"arterial\"\nlanes = [\"driving both 3.5\"]\n";

        static ModPackage Roads(string id) => ModPackage.FromMemory($"id = \"{id}\"\nversion = \"1.0.0\"\nroads = [\"roads/presets.toml\"]\n",
            new Dictionary<string, string> { ["roads/presets.toml"] = Boulevard });

        [Test]
        public void TheDialogAsksWhichOfTwoOverlappingPackagesWins()
        {
            ModPackage a = Roads("a.roads"), b = Roads("b.roads");
            ModPreflightResult asked = ModPreflight.ForSet(ModPreflightKind.NewGame, new[] { a, b }, new[] { "a.roads", "b.roads" }, null, Game, Apis);
            ModProblem overlap = asked.Problems.Single(p => p.Kind == ModProblemKind.Overlap);
            Assert.That(overlap.Fixes.Where(f => f.Kind == ModFixKind.ChooseWinner).Select(f => f.PackageId), Has.Member("a.roads"));
            Assert.That(asked.CanContinueAnyway, Is.True, "an overlap does not stop the game");

            // a.roads chosen: it loads last, so it wins, nothing is turned off, and the dialog does not ask again.
            ModPreflightResult chosen = ModPreflight.ForSet(ModPreflightKind.NewGame, new[] { a, b }, new[] { "a.roads", "b.roads" }, null, Game, Apis, new[] { "a.roads" });
            Assert.That(chosen.NeedsAttention, Is.False);
            Assert.That(chosen.Diagnosis.Overlaps.Single().Winner, Is.EqualTo("a.roads"));
            Assert.That(chosen.Diagnosis.Overlaps.Single().ChosenByPlayer, Is.True);
            Assert.That(chosen.Diagnosis.Active.Select(p => p.Id), Is.EqualTo(new[] { "b.roads", "a.roads" }));
        }

        [Test]
        public void TheLoadOrderKeepsTheWinnersAndASavesOrder()
        {
            ModPackage core = Package("core.base", "1.0.0"), a = Package("a.x", "1.0.0"), b = Package("b.x", "1.0.0"), c = Package("c.x", "1.0.0", "[dependencies]\n\"b.x\" = \"^1\"");
            var installed = new[] { core, a, b, c };
            var asked = new[] { new ModRequest("core.base"), new ModRequest("a.x"), new ModRequest("b.x"), new ModRequest("c.x") };
            Assert.That(ModResolver.Resolve(installed, asked, Game).LoadOrder.Select(p => p.Id), Is.EqualTo(new[] { "core.base", "a.x", "b.x", "c.x" }));

            ModResolution won = ModResolver.Resolve(installed, ModRequest.WithLoadLast(asked, new[] { "a.x" }), Game);
            Assert.That(won.LoadOrder.Select(p => p.Id), Is.EqualTo(new[] { "core.base", "b.x", "c.x", "a.x" }), "the winner last");

            // A dependency still loads before what needs it, however the player ordered them.
            ModResolution dep = ModResolver.Resolve(installed, ModRequest.WithLoadLast(asked, new[] { "b.x" }), Game);
            Assert.That(dep.LoadOrder.Select(p => p.Id).ToList().IndexOf("b.x"), Is.LessThan(dep.LoadOrder.Select(p => p.Id).ToList().IndexOf("c.x")));

            // A save asks for the order it recorded, so it reopens with the same winner.
            ModSetRecord record = won.ToRecord();
            Assert.That(ModResolver.Resolve(installed, record.ToRequests(), Game).LoadOrder.Select(p => p.Id), Is.EqualTo(won.LoadOrder.Select(p => p.Id)));
        }

        [Test]
        public void ASaveSaysWhenAGitPackageMovedOnAndOffersItsCommit()
        {
            string made = new string('a', 40), now = new string('b', 40);
            var git = new ModGitRecord();
            git.Entries.Add(("a.props", "https://example.org/a/props.git", made));
            var record = new ModSetRecord(new[] { ("a.props", new SemVersion(1, 0, 0)) });
            ModPreflightResult r = ModPreflight.ForSave(record, new[] { Package("a.props", "1.0.0") }, null, Game, Apis, null, git, id => id == "a.props" ? now : null);
            Assert.That(r.NeedsAttention, Is.True);
            Assert.That(r.CanContinueAnyway, Is.True, "the same version is installed: it can open as it is");
            Assert.That(r.CheckOuts.Single(), Is.EqualTo(("a.props", made, now)));
            StringAssert.Contains(GitAddress.Short(made), r.SaveDifferences.Single());

            ModPreflightResult same = ModPreflight.ForSave(record, new[] { Package("a.props", "1.0.0") }, null, Game, Apis, null, git, id => made);
            Assert.That(same.NeedsAttention, Is.False);
        }

        [Test]
        public void AMultiplayerSetIsOnlyReportedNotFixed()
        {
            ModPackage[] installed = { Package("core.base", "1.0.0"), Package("a.props", "1.0.0") };
            ModPreflightResult ok = ModPreflight.ForRequests(installed, new[] { new ModRequest("core.base"), ModRequest.Exactly("a.props", new SemVersion(1, 0, 0)) }, Game, Apis);
            Assert.That(ok.NeedsAttention, Is.False);
            ModPreflightResult bad = ModPreflight.ForRequests(installed, new[] { ModRequest.Exactly("a.props", new SemVersion(1, 1, 0)) }, Game, Apis);
            Assert.That(bad.NeedsAttention, Is.True);
            Assert.That(bad.HasFix, Is.False);
            Assert.That(bad.CanContinueAnyway, Is.False);
        }
    }
}
