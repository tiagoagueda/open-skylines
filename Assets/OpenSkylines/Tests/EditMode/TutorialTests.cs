using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Tutorials;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Tutorials (docs/TUTORIALS.md): the TOML format in packages, a run
    /// through its steps, what a step lights up, the player's progress, and
    /// the game's own first tutorial. Unity-free.
    /// </summary>
    public class TutorialTests
    {
        const string Manifest = "id = \"tiago.lessons\"\nversion = \"1.0.0\"\ntutorials = [\"tutorials/basics.toml\"]\n";

        const string Basics =
            "name = \"Basics\"\ndescription = \"The first steps.\"\norder = 5\n\n" +
            "[hello]\ntitle = \"Hello\"\ntext = \"Read this.\"\n\n" +
            "[tool]\ntext = \"Pick the road.\"\nhighlight = \"road.straight\"\ntool = \"road.straight\"\n\n" +
            "[roads]\ntext = \"Lay two roads.\"\nhighlight = [\"road.straight\", \"road.curved\"]\ncondition = \"roads_built >= 2\"\n\n" +
            "[town]\ntext = \"Grow.\"\ncondition = \"population >= 50 and powered_buildings > 0\"\n";

        static Func<string, double?> Stats(params (string name, double value)[] values)
        {
            var d = values.ToDictionary(v => v.name, v => v.value);
            return name => d.TryGetValue(name, out double v) ? v : (double?)null;
        }

        static TutorialCatalog Catalog(string file = Basics, List<string> errors = null, string manifest = Manifest)
        {
            using ModPackage package = ModPackage.FromMemory(manifest, new Dictionary<string, string> { ["tutorials/basics.toml"] = file });
            return TutorialCatalog.Build(new[] { package }, errors ?? new List<string>());
        }

        [Test]
        public void ATutorialFileReadsItsStepsInOrder()
        {
            var errors = new List<string>();
            TutorialCatalog catalog = Catalog(errors: errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Tutorial t = catalog.Find("tiago.lessons/basics");
            Assert.That(t, Is.Not.Null);
            Assert.That(t.Name, Is.EqualTo("Basics"));
            Assert.That(t.Description, Is.EqualTo("The first steps."));
            Assert.That(t.Order, Is.EqualTo(5));
            Assert.That(t.Icon, Is.EqualTo(Tutorial.DefaultIcon));
            Assert.That(t.Steps.Select(s => s.Id), Is.EqualTo(new[] { "hello", "tool", "roads", "town" }));

            Assert.That(t.Steps[0].Manual, Is.True);
            Assert.That(t.Steps[0].Title, Is.EqualTo("Hello"));
            Assert.That(t.Steps[1].Tool, Is.EqualTo("road.straight"));
            Assert.That(t.Steps[1].Highlight, Is.EqualTo(new[] { "road.straight" }));
            Assert.That(t.Steps[2].Highlight, Is.EqualTo(new[] { "road.straight", "road.curved" }));
            Assert.That(t.Steps[3].Condition.Stats, Is.EquivalentTo(new[] { "population", "powered_buildings" }));
            Assert.That(Tutorial.IdOf("tutorials/sub/first-town.toml"), Is.EqualTo("first-town"));
        }

        [Test]
        public void BrokenTutorialsAreReportedAndLeftOut()
        {
            void Broken(string file, string expected)
            {
                var errors = new List<string>();
                TutorialCatalog catalog = Catalog(file, errors);
                Assert.That(catalog.Count, Is.Zero, file);
                Assert.That(errors, Has.Count.EqualTo(1), file);
                Assert.That(errors[0], Does.Contain(expected), file);
            }

            Broken("description = \"x\"\n[a]\ntext = \"t\"\n", "needs a \"name\"");
            Broken("name = \"x\"\n", "has no steps");
            Broken("name = \"x\"\n[a]\ntitle = \"t\"\n", "needs a \"text\"");
            Broken("name = \"x\"\n[a]\ntext = \"t\"\ncondition = \"population is big\"\n", "condition");
            Broken("name = \"x\"\n[a]\ntext = \"t\"\nhighlight = 3\n", "highlight");
            Broken("name = \"x\"\n[\"Bad Step\"]\ntext = \"t\"\n", "step id");
            Broken("name = \"x\"\norder = \"first\"\n[a]\ntext = \"t\"\n", "order");

            var missing = new List<string>();
            using (ModPackage package = ModPackage.FromMemory(Manifest, new Dictionary<string, string>()))
            {
                Assert.That(TutorialCatalog.Build(new[] { package }, missing).Count, Is.Zero);
            }

            Assert.That(missing.Single(), Does.Contain("not in the package"));
        }

        [Test]
        public void TheCatalogPutsLowerOrdersFirst()
        {
            const string manifest = "id = \"tiago.lessons\"\nversion = \"1.0.0\"\ntutorials = [\"tutorials/late.toml\", \"tutorials/early.toml\", \"tutorials/plain.toml\"]\n";
            using ModPackage package = ModPackage.FromMemory(manifest, new Dictionary<string, string>
            {
                ["tutorials/late.toml"] = "name = \"Late\"\norder = 50\n[a]\ntext = \"t\"\n",
                ["tutorials/early.toml"] = "name = \"Early\"\norder = 1\n[a]\ntext = \"t\"\n",
                ["tutorials/plain.toml"] = "name = \"Plain\"\n[a]\ntext = \"t\"\n",
            });
            var errors = new List<string>();
            TutorialCatalog catalog = TutorialCatalog.Build(new[] { package }, errors);
            Assert.That(errors, Is.Empty);
            Assert.That(catalog.All.Select(t => t.Id), Is.EqualTo(new[] { "early", "late", "plain" }));
        }

        [Test]
        public void ARunMovesOnWhenEachStepIsDone()
        {
            Tutorial t = Catalog().All[0];
            var run = new TutorialRun(t);
            int changes = 0;
            run.Changed += _ => changes++;
            Func<string, double?> city = Stats(("population", 10), ("powered_buildings", 0));

            // A step the player reads waits for Next.
            Assert.That(run.Check(city), Is.Zero);
            Assert.That(run.Current.Id, Is.EqualTo("hello"));
            run.Next();
            Assert.That(run.Current.Id, Is.EqualTo("tool"));

            // A tool step waits for that tool.
            run.ToolTurnedOn("road.curved");
            Assert.That(run.Check(city), Is.Zero);
            run.ToolTurnedOn("road.straight");
            Assert.That(run.Check(city), Is.EqualTo(1));
            Assert.That(run.Current.Id, Is.EqualTo("roads"));

            // Counted statistics read zero, not "unmeasured", before anything is done.
            Assert.That(run.Read("roads_built", city), Is.EqualTo(0));
            run.Count(TutorialStats.RoadsBuilt);
            Assert.That(run.Check(city), Is.Zero);
            run.Count(TutorialStats.RoadsBuilt);
            Assert.That(run.Check(city), Is.EqualTo(1));

            // The city's statistics.
            Assert.That(run.Check(Stats(("population", 60), ("powered_buildings", 0))), Is.Zero);
            Assert.That(run.Check(Stats(("population", 60), ("powered_buildings", 3))), Is.EqualTo(1));
            Assert.That(run.Finished, Is.True);
            Assert.That(run.Running, Is.False);
            Assert.That(run.Current, Is.Null);
            Assert.That(changes, Is.EqualTo(4));
        }

        [Test]
        public void APlayerAheadOfTheTutorialPassesSeveralStepsAtOnce()
        {
            Tutorial t = Catalog().All[0];
            var run = new TutorialRun(t, startStep: 1);
            run.Count(TutorialStats.RoadsBuilt, 5);
            run.ToolTurnedOn("road.straight");
            Assert.That(run.Check(Stats(("population", 100), ("powered_buildings", 1))), Is.EqualTo(3));
            Assert.That(run.Finished, Is.True);
        }

        [Test]
        public void SkipRestartAndEnd()
        {
            Tutorial t = Catalog().All[0];
            var run = new TutorialRun(t);
            run.Next();
            run.Next(); // skips the tool step
            Assert.That(run.Current.Id, Is.EqualTo("roads"));
            run.Count(TutorialStats.RoadsBuilt);

            run.Restart();
            Assert.That(run.StepIndex, Is.Zero);
            Assert.That(run.CountOf(TutorialStats.RoadsBuilt), Is.Zero);

            run.Abandon();
            Assert.That(run.Abandoned, Is.True);
            Assert.That(run.Running, Is.False);
            run.Next();
            Assert.That(run.StepIndex, Is.Zero, "an ended tutorial does not move");

            run.Restart();
            Assert.That(run.Running, Is.True);
        }

        [Test]
        public void HighlightsMatchIdsPrefixesAndZoneGroups()
        {
            Func<string, string> groups = id => id == "habitacional" ? "residential" : id == "uxc" ? "commercial" : null;
            Assert.That(TutorialHighlight.Matches("road.straight", "road.straight"), Is.True);
            Assert.That(TutorialHighlight.Matches("road.straight", "road.curved"), Is.False);
            Assert.That(TutorialHighlight.Matches("power.*", "power.road"), Is.True);
            Assert.That(TutorialHighlight.Matches("power.*", "water.road"), Is.False);
            Assert.That(TutorialHighlight.Matches("zone:residential", "zoning.zone.habitacional", groups), Is.True);
            Assert.That(TutorialHighlight.Matches("zone:residential", "zoning.zone.uxc", groups), Is.False);
            Assert.That(TutorialHighlight.Matches("zone:residential", "zoning.zone.habitacional"), Is.False, "no zones known");
            Assert.That(TutorialHighlight.Matches(null, "x"), Is.False);

            TutorialStep step = Catalog().All[0].Steps[2];
            Assert.That(TutorialHighlight.Any(step, "road.curved"), Is.True);
            Assert.That(TutorialHighlight.Any(step, "overlays"), Is.False);
            Assert.That(TutorialHighlight.Any(null, "road.curved"), Is.False);
        }

        [Test]
        public void ProgressIsKeptForThePlayer()
        {
            Tutorial t = Catalog().All[0];
            var profile = new TutorialProfile();
            Assert.That(profile.Get(t.FullId).State, Is.EqualTo(TutorialState.NotStarted));

            var run = new TutorialRun(t);
            run.Next();
            var when = new DateTime(2026, 11, 28, 10, 15, 0, DateTimeKind.Utc);
            profile.Record(run, when);
            TutorialProgress p = profile.Get(t.FullId);
            Assert.That(p.State, Is.EqualTo(TutorialState.Started));
            Assert.That(p.Step, Is.EqualTo(1));
            Assert.That(p.Steps, Is.EqualTo(4));

            string toml = profile.ToToml();
            Assert.That(toml, Does.Contain("[\"tiago.lessons/basics\"]"));
            TutorialProfile read = TutorialProfile.Parse(toml);
            Assert.That(read.Get(t.FullId).Step, Is.EqualTo(1));
            Assert.That(read.Get(t.FullId).State, Is.EqualTo(TutorialState.Started));
            Assert.That(read.Get(t.FullId).UpdatedUtc, Is.EqualTo(when));

            // Finished stays finished, even when played again and ended early.
            run.Next();
            run.Next();
            run.Next();
            profile.Record(run, when);
            Assert.That(profile.Get(t.FullId).State, Is.EqualTo(TutorialState.Finished));
            var again = new TutorialRun(t);
            again.Abandon();
            profile.Record(again, when);
            Assert.That(profile.Get(t.FullId).State, Is.EqualTo(TutorialState.Finished));
            Assert.That(TutorialProfile.Parse(profile.ToToml()).Get(t.FullId).State, Is.EqualTo(TutorialState.Finished));
        }

        [Test]
        public void AnUnreadableProgressFileIsKeptAside()
        {
            string folder = Path.Combine(Path.GetTempPath(), "OpenSkylines.TutorialTests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string path = Path.Combine(folder, TutorialProfile.FileName);
                Assert.That(TutorialProfile.Load(path).Count, Is.Zero, "a missing file is an empty profile");

                File.WriteAllText(path, "[\"a/b\"\nstate = ");
                var errors = new List<string>();
                TutorialProfile profile = TutorialProfile.Load(path, errors);
                Assert.That(errors, Is.Not.Empty);
                Assert.That(File.Exists(path + ".bad"), Is.True);

                profile.Record(new TutorialProgress("a/b", TutorialState.Abandoned, 2, 5, DateTime.UtcNow));
                profile.Save();
                TutorialProgress read = TutorialProfile.Load(path).Get("a/b");
                Assert.That(read.State, Is.EqualTo(TutorialState.Abandoned));
                Assert.That(read.Step, Is.EqualTo(2));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void TheGamesFirstTutorialReads()
        {
            string folder = null;
            foreach (string begin in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(begin); d != null && folder == null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", "core.tutorials");
                    if (Directory.Exists(candidate))
                    {
                        folder = candidate;
                    }
                }
            }

            Assert.That(folder, Is.Not.Null, "core.tutorials not found");
            using ModPackage package = ModPackage.Open(folder);
            Assert.That(package.Manifest.IsCore, Is.True);
            var errors = new List<string>();
            TutorialCatalog catalog = TutorialCatalog.Build(new[] { package }, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Tutorial first = catalog.Find("core.tutorials/first-town");
            Assert.That(first, Is.Not.Null);
            Assert.That(first.Steps.Count, Is.GreaterThanOrEqualTo(5));
            Assert.That(first.Steps[0].Manual, Is.True, "it opens with a welcome to read");
            Assert.That(first.Steps.Last().Manual, Is.True, "it ends with a step to read");

            // Every statistic is one the tutorials or the game measure (rule statistics are listed in Scripting/RuleStats.cs).
            var known = new HashSet<string>(TutorialStats.Names) { "population", "buildings", "homes", "jobs", "money" };
            Assert.That(first.Steps.Where(s => s.Condition != null).SelectMany(s => s.Condition.Stats).Where(s => !known.Contains(s)), Is.Empty);

            // It teaches roads, zoning, electricity and water: each lit up by some step.
            string[] lit = first.Steps.SelectMany(s => s.Highlight).ToArray();
            Assert.That(lit, Has.Member("road.straight"));
            Assert.That(lit, Has.Member("zone:residential"));
            Assert.That(lit.Any(h => h.StartsWith("power.", StringComparison.Ordinal)), Is.True);
            Assert.That(lit.Any(h => h.StartsWith("water.", StringComparison.Ordinal)), Is.True);
        }
    }
}
