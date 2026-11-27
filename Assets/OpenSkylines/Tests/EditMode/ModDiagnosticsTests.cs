using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>Content troubleshooting (#406): structured problems, fixes, overlaps, dependency trees, attribution, bisect, report.</summary>
    public class ModDiagnosticsTests
    {
        static readonly SemVersion Game = new SemVersion(0, 2, 3);
        static readonly string[] Apis = { "1" };

        static ModPackage Package(string id, string version, string extra = "", Dictionary<string, string> files = null) =>
            ModPackage.FromMemory($"id = \"{id}\"\nversion = \"{version}\"\n{extra}\n", files);

        static ModDiagnosis Diagnose(IEnumerable<string> enabled, params ModPackage[] installed) =>
            ModDiagnostics.Diagnose(installed.ToList(), enabled, null, null, Game, Apis);

        [Test]
        public void HealthySetHasNoProblems()
        {
            ModDiagnosis d = Diagnose(new[] { "a.props" }, Package("core.base", "1.0.0"), Package("a.props", "1.0.0", "[dependencies]\n\"core.base\" = \"^1\""));
            Assert.That(d.Problems, Is.Empty);
            Assert.That(d.Overall, Is.EqualTo(ModHealth.Ok));
            Assert.That(d.Resolution.Success, Is.True);
            Assert.That(d.Active.Select(p => p.Id), Is.EqualTo(new[] { "core.base", "a.props" }));
        }

        [Test]
        public void MissingDependencyOffersGetAndDisable()
        {
            ModDiagnosis d = Diagnose(new[] { "a.metro" }, Package("a.metro", "1.0.0", "[dependencies]\n\"b.rail\" = \">=2.0\""));
            ModProblem p = d.Problems.Single(x => x.Kind == ModProblemKind.MissingDependency);
            Assert.That(p.Severity, Is.EqualTo(ModHealth.Error));
            Assert.That(p.Packages, Is.EqualTo(new[] { "a.metro", "b.rail" }));
            Assert.That(p.Subject, Is.EqualTo("b.rail"));
            Assert.That(p.Fixes.Select(f => f.Kind), Is.EqualTo(new[] { ModFixKind.GetDependency, ModFixKind.Disable }));
            Assert.That(p.Fixes[1].Disable, Is.EqualTo(new[] { "a.metro" }));
            Assert.That(d.HealthOf("a.metro"), Is.EqualTo(ModHealth.Error));
            Assert.That(d.Resolution.Success, Is.False);
            Assert.That(d.Problems.Any(x => x.Kind == ModProblemKind.SetCannotLoad), Is.False, "explained already");
        }

        [Test]
        public void DependencyVersionMismatch()
        {
            ModDiagnosis d = Diagnose(new[] { "a.metro" },
                Package("a.metro", "1.0.0", "[dependencies]\n\"b.rail\" = \">=2.0\""), Package("b.rail", "1.4.0"));
            ModProblem p = d.Problems.Single();
            Assert.That(p.Kind, Is.EqualTo(ModProblemKind.DependencyVersion));
            StringAssert.Contains("1.4.0", p.Message);
        }

        [Test]
        public void GameAndApiProblems()
        {
            ModDiagnosis d = Diagnose(new[] { "a.old", "a.broken", "a.api" },
                Package("a.old", "1.0.0", "game = \"<=0.2.1\""),
                Package("a.broken", "1.0.0", "game = \"^0.1\""),
                Package("a.api", "1.0.0", "api = \"7\"\nkind = [\"lua\"]"));
            Assert.That(d.ProblemsOf("a.old").Single().Kind, Is.EqualTo(ModProblemKind.UntestedGame));
            Assert.That(d.ProblemsOf("a.broken").Single().Kind, Is.EqualTo(ModProblemKind.IncompatibleGame));
            Assert.That(d.ProblemsOf("a.api").Single().Kind, Is.EqualTo(ModProblemKind.UnsupportedApi));
        }

        [Test]
        public void DeclaredConflictIsReportedOnceWithBothFixes()
        {
            ModDiagnosis d = Diagnose(new[] { "a.one", "b.two" },
                Package("a.one", "1.0.0", "[conflicts]\n\"b.two\" = \"*\""), Package("b.two", "1.0.0"));
            ModProblem p = d.Problems.Single(x => x.Kind == ModProblemKind.DeclaredConflict);
            Assert.That(p.Packages, Is.EqualTo(new[] { "a.one", "b.two" }));
            Assert.That(p.Fixes.Select(f => f.PackageId), Is.EqualTo(new[] { "a.one", "b.two" }));
        }

        [Test]
        public void DisablingADependencyAlsoDisablesWhatNeedsIt()
        {
            ModDiagnosis d = Diagnose(new[] { "a.lib", "b.app", "c.top" },
                Package("a.lib", "1.0.0", "game = \"^0.1\""),
                Package("b.app", "1.0.0", "[dependencies]\n\"a.lib\" = \"*\""),
                Package("c.top", "1.0.0", "[dependencies]\n\"b.app\" = \"*\""));
            ModFix fix = d.ProblemsOf("a.lib").First(p => p.Kind == ModProblemKind.IncompatibleGame).Fixes.Single(f => f.Kind == ModFixKind.Disable);
            Assert.That(fix.Disable, Is.EqualTo(new[] { "a.lib", "b.app", "c.top" }));

            ModDependencyTree tree = d.TreeOf("a.lib");
            Assert.That(tree.NeededBy, Is.EqualTo(new[] { "b.app" }));
            Assert.That(tree.BreaksWithout, Is.EqualTo(new[] { "b.app", "c.top" }));
            Assert.That(d.TreeOf("c.top").Needs.Single().Id, Is.EqualTo("b.app"));
        }

        [Test]
        public void CorePackagesAreNeverOfferedForDisabling()
        {
            ModDiagnosis d = Diagnose(new string[0], Package("core.rules", "1.0.0", "game = \"^0.1\""));
            ModProblem p = d.Problems.Single(x => x.Kind == ModProblemKind.IncompatibleGame);
            Assert.That(p.Fixes, Is.Empty);
        }

        const string Boulevard = "[\"x.boulevard\"]\nclass = \"arterial\"\nlanes = [\"driving both 3.5\"]\n";

        [Test]
        public void OverlappingPresetsShowTheWinnerAndOfferAChoice()
        {
            var files = new Dictionary<string, string> { ["roads/presets.toml"] = Boulevard };
            ModDiagnosis d = Diagnose(new[] { "a.roads", "b.roads" },
                Package("a.roads", "1.0.0", "roads = [\"roads/presets.toml\"]", files),
                Package("b.roads", "1.0.0", "roads = [\"roads/presets.toml\"]", files));
            ModOverlap o = d.Overlaps.Single();
            Assert.That(o.Id, Is.EqualTo("x.boulevard"));
            Assert.That(o.Providers, Is.EqualTo(new[] { "a.roads", "b.roads" }));
            Assert.That(o.Winner, Is.EqualTo("b.roads"));

            ModProblem p = d.Problems.Single(x => x.Kind == ModProblemKind.Overlap);
            Assert.That(p.Severity, Is.EqualTo(ModHealth.Warning));
            Assert.That(p.Packages[0], Is.EqualTo("b.roads"), "the winner first");
            ModFix keepA = p.Fixes.Single(f => f.PackageId == "a.roads");
            Assert.That(keepA.Kind, Is.EqualTo(ModFixKind.ChooseWinner));
            Assert.That(keepA.Disable, Is.EqualTo(new[] { "b.roads" }));
        }

        [Test]
        public void ReplacingTheGamesOwnPresetIsNotAProblem()
        {
            var files = new Dictionary<string, string> { ["roads/presets.toml"] = Boulevard };
            ModDiagnosis d = Diagnose(new[] { "a.roads" },
                Package("core.roads", "1.0.0", "roads = [\"roads/presets.toml\"]", files),
                Package("a.roads", "1.0.0", "roads = [\"roads/presets.toml\"]", files));
            Assert.That(d.Overlaps.Single().Winner, Is.EqualTo("a.roads"));
            Assert.That(d.Problems, Is.Empty);
        }

        [Test]
        public void ListedFilesThatAreMissingOrUnreadableAreBroken()
        {
            ModDiagnosis d = Diagnose(new[] { "a.bad" },
                Package("a.bad", "1.0.0", "plugins = [\"plugins/gone.lua\"]\nroads = [\"roads/bad.toml\"]",
                    new Dictionary<string, string> { ["roads/bad.toml"] = "[[[ not toml" }));
            List<ModProblem> broken = d.Problems.Where(x => x.Kind == ModProblemKind.BrokenFile).ToList();
            Assert.That(broken.Count, Is.EqualTo(2));
            Assert.That(broken.All(b => b.Packages.Single() == "a.bad"), Is.True);
            Assert.That(broken.Any(b => b.Message.Contains("plugins/gone.lua")), Is.True);
        }

        [Test]
        public void InstallErrorsAndRuntimeErrorsAreListed()
        {
            ModRuntimeErrors.Clear();
            ModRuntimeErrors.RecordAll("assets", new[] { "a.props/bench: model 'bench.glb' is not in the package", "something unrelated" }, new[] { "a.props", "a" });
            ModRuntimeErrors.Record("a.props", "plugins", "plugin crashed");
            ModRuntimeErrors.Record("z.gone", "plugins", "an old package");
            ModDiagnosis d = ModDiagnostics.Diagnose(new[] { Package("a.props", "1.0.0") }, new[] { "a.props" },
                new[] { "broken.osmod is not a valid package archive" }, ModRuntimeErrors.All, Game, Apis);
            ModRuntimeErrors.Clear();

            Assert.That(d.ProblemsOf("a.props").Select(p => p.Kind), Is.EquivalentTo(new[] { ModProblemKind.ContentError, ModProblemKind.PluginError }));
            Assert.That(d.Problems.Count(p => p.Packages.Count == 0), Is.EqualTo(2), "the archive and the unattributed message");
            Assert.That(d.Problems.Any(p => p.Message.Contains("an old package")), Is.False, "errors of packages no longer loaded are history");
        }

        [Test]
        public void AttributionPicksTheLongestIdAtTheStart()
        {
            string[] ids = { "a.roads", "a.roads-extra" };
            Assert.That(ModRuntimeErrors.Attribute("a.roads-extra: roads/x.toml: bad", ids), Is.EqualTo("a.roads-extra"));
            Assert.That(ModRuntimeErrors.Attribute("a.roads/bench: bad", ids), Is.EqualTo("a.roads"));
            Assert.That(ModRuntimeErrors.Attribute("a.roadsx: bad", ids), Is.Null);
            Assert.That(ModRuntimeErrors.Attribute("nothing", ids), Is.Null);
        }

        [Test]
        public void EnabledButUninstalledIsAWarning()
        {
            ModDiagnosis d = Diagnose(new[] { "a.gone" }, Package("core.base", "1.0.0"));
            ModProblem p = d.Problems.Single();
            Assert.That(p.Severity, Is.EqualTo(ModHealth.Warning));
            Assert.That(p.Fixes.Single().Disable, Is.EqualTo(new[] { "a.gone" }));
            Assert.That(d.Resolution.Success, Is.True);
        }

        [TestCase(5, "c")]
        [TestCase(5, "a")]
        [TestCase(5, "e")]
        [TestCase(8, "f")]
        [TestCase(1, "a")]
        public void BisectFindsTheCulprit(int count, string culprit)
        {
            List<string> ids = Enumerable.Range(0, count).Select(i => ((char)('a' + i)).ToString()).ToList();
            var bisect = new ModBisect(ids);
            int rounds = 0;
            while (!bisect.Done && rounds++ < 10)
            {
                bisect.Report(bisect.Testing.Contains(culprit));
            }

            Assert.That(bisect.Culprit, Is.EqualTo(culprit));
            Assert.That(rounds, Is.LessThanOrEqualTo(3));
        }

        [Test]
        public void BisectNarrowsToWhatWasLeftOut()
        {
            // The problem happens with all of them (checked before starting), so the one never tested is it.
            var bisect = new ModBisect(new[] { "a", "b", "c" });
            while (!bisect.Done) bisect.Report(false);
            Assert.That(bisect.Culprit, Is.EqualTo("c"));
            Assert.That(new ModBisect(new string[0]).Culprit, Is.Null);
        }

        [Test]
        public void SaveComparison()
        {
            var record = new ModSetRecord(new[] { ("core.base", new SemVersion(1, 0, 0)), ("a.props", new SemVersion(2, 0, 0)), ("b.gone", new SemVersion(1, 0, 0)), ("c.old", new SemVersion(1, 0, 0)) });
            List<string> lines = ModDiagnostics.CompareWithSave(record, new[]
            {
                Package("core.base", "1.0.0"), Package("a.props", "2.1.0"), Package("c.old", "1.0.0", "game = \"^0.1\""),
            }, Game, Apis);
            Assert.That(lines.Count, Is.EqualTo(3));
            StringAssert.Contains("2.1.0", lines[0]);
            StringAssert.Contains("b.gone", lines[1]);
            StringAssert.Contains("c.old", lines[2]);
        }

        [Test]
        public void ReportListsPackagesProblemsAndLogWithoutFolders()
        {
            ModPackage a = Package("a.metro", "1.0.0", "[dependencies]\n\"b.rail\" = \"*\"");
            ModDiagnosis d = Diagnose(new[] { "a.metro" }, a);
            string report = ModDiagnostics.Report(d, new[] { a }, new[] { "a.metro" }, new[] { "last line" }, Game);
            StringAssert.Contains("Game version: 0.2.3", report);
            StringAssert.Contains("a.metro 1.0.0", report);
            StringAssert.Contains("MissingDependency", report);
            StringAssert.Contains("last line", report);
        }
    }
}
