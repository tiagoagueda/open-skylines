using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;
using NUnit.Framework;

namespace OpenSkylines.I18n.Tests
{
    public class ScannerTests
    {
        static StringScanner Scan(params (string path, string code)[] files)
        {
            var scanner = new StringScanner(Path.GetTempPath());
            foreach ((string path, string code) in files)
            {
                scanner.AddSource(path, code);
            }

            scanner.Scan();
            return scanner;
        }

        const string Helpers = @"
using OpenSkylines.Core.Localization;
public static class Ui
{
    public static Label Text([Localised] string english, params string[] classes) => null;
    public static Label Raw(string text, params string[] classes) => null;
    public static object Segmented<T>([Localised] IReadOnlyList<(T value, string english)> options) => null;
}
public sealed class HudTool { [Localised] public string Name; public string Id; }
public static class Units { public const string UnitContext = ""unit""; static string Unit([Localised(UnitContext)] string f) => f; static string Km() => Unit(""{0} km""); }
";

        [Test]
        public void FindsEveryWayTextIsMarked()
        {
            StringScanner s = Scan(("Ui.cs", Helpers), ("Screen.cs", @"
using OpenSkylines.Core.Localization;
class Screen
{
    static readonly string[] Months = { Translations.Mark(""month"", ""May"") };
    void Build(int n)
    {
        // TRANSLATORS: the big button
        var a = Translations.T(""New game"");
        var b = Translations.T(""Welcome to {0}"", city);
        var c = Translations.TC(""verb"", ""Load"");
        var d = Translations.N(n, ""{0} household"", ""{0} households"");
        var e = Ui.Text(""Settings"", ""os-h3"");
        var f = Ui.Segmented(new List<(int, string)> { (1, ""Left""), (2, ""Right"") });
        var g = new HudTool { Id = ""road"", Name = ""Curved road"" };
        var h = Translations.T(variable);
        var i = Translations.Mark(""Off"");
        var j = Translations.T(""Long "" + ""line"");
    }
}"));
            var keys = s.Texts.Select(t => t.Key).ToList();
            CollectionAssert.Contains(keys, Catalog.KeyOf("month", "May"));
            CollectionAssert.Contains(keys, "New game");
            CollectionAssert.Contains(keys, "Welcome to {0}");
            CollectionAssert.Contains(keys, Catalog.KeyOf("verb", "Load"));
            CollectionAssert.Contains(keys, "{0} household");
            Assert.AreEqual("{0} households", s.Texts.Single(t => t.Id == "{0} household").IdPlural);
            CollectionAssert.Contains(keys, "Settings");
            CollectionAssert.DoesNotContain(keys, "os-h3");
            CollectionAssert.Contains(keys, "Left");
            CollectionAssert.Contains(keys, "Right");
            CollectionAssert.Contains(keys, "Curved road");
            CollectionAssert.DoesNotContain(keys, "road");
            CollectionAssert.Contains(keys, "Off");
            CollectionAssert.Contains(keys, "Long line");
            CollectionAssert.Contains(keys, Catalog.KeyOf("unit", "{0} km"));
            Assert.AreEqual(new[] { "the big button" }, s.Texts.Single(t => t.Id == "New game").Comments);
            CollectionAssert.IsEmpty(s.Findings);
        }

        [Test]
        public void ReportsHardCodedText()
        {
            StringScanner s = Scan(("Ui.cs", Helpers), ("Screen.cs", @"
using OpenSkylines.Core.Localization;
class Screen
{
    void Build(Label label, int n)
    {
        label.text = ""Hello there"";
        label.tooltip = $""{n} cars on the road"";
        var x = new Label(""Population"");
        var y = Ui.Raw(""Paused"");
        var z = Translations.T($""{n} trees"");
        NotificationFeed.Post(0, area, importance, ""Road finished"");
        label.text = ""os-dim"";
        label.text = Translations.T(""Fine"");
        label.text = n.ToString();
        label.text = ""Ctrl+Shift+C""; // i18n-ignore: key names
        var w = Ui.Raw(city.Name);
        label.text = ""×"";
    }
}"));
            Assert.AreEqual(new[] { 7, 8, 9, 10, 11, 12 }, s.Findings.Select(f => f.Line).ToArray());
        }

                [TestCase("Hello", true)]
        [TestCase("New game", true)]
        [TestCase("os-dim", false)]
        [TestCase("traffic", false)]
        [TestCase("settings.json", false)]
        [TestCase("×", false)]
        [TestCase("{0}%", false)]
        [TestCase("x", false)]
        [TestCase("wait.", false)]
        [TestCase("wait a second", true)]
        public void TellsWordsFromIds(string text, bool words) => Assert.AreEqual(words, StringScanner.LooksLikeWords(text));
    }

    public class TemplateTests
    {
        static List<FoundText> Found(params (string context, string id, string plural, string file)[] texts) =>
            texts.Select(t => new FoundText { Context = t.context, Id = t.id, IdPlural = t.plural, File = t.file }).ToList();

        [Test]
        public void MergesRepeatsAndFlagsFormats()
        {
            PoFile pot = Template.Build(Found(
                (null, "Start", null, "a.cs"), (null, "Start", null, "b.cs"), ("verb", "Load", null, "a.cs"),
                (null, "{0} car", "{0} cars", "c.cs")));
            Assert.AreEqual(3, pot.Messages.Count);
            Assert.AreEqual(new[] { "a.cs", "b.cs" }, pot.Messages[0].References);
            CollectionAssert.Contains(pot.Messages[2].Flags, "csharp-format");
            Assert.AreEqual(2, pot.Messages[2].Strings.Count);
            Assert.AreEqual(pot.Write(), PoFile.Parse(pot.Write()).Write().Replace("\n\n", "\n\n"));
        }

        [Test]
        public void UpdatingKeepsTranslationsAndSizesPluralForms()
        {
            PoFile pot = Template.Build(Found((null, "Start", null, "a.cs"), (null, "{0} car", "{0} cars", "c.cs"), (null, "New", null, "a.cs")));
            PoFile old = PoFile.Parse("msgid \"Start\"\nmsgstr \"Start\"\n\nmsgid \"Gone\"\nmsgstr \"Weg\"\n");
            PoFile pl = Template.Update(pot, old, "pl", "Polski");
            Assert.AreEqual("pl", pl.Headers["Language"]);
            Assert.AreEqual("Polski", pl.Headers["Language-Name"]);
            Assert.AreEqual(3, PluralRule.Parse(pl.Headers["Plural-Forms"]).Count);
            Assert.AreEqual("Start", pl.Entries["Start"]);
            Assert.AreEqual(3, pl.Messages.Single(m => m.IsPlural).Strings.Count);
            string text = Template.Write(pl);
            StringAssert.Contains("#~ msgid \"Gone\"", text);
            Assert.IsFalse(PoFile.Parse(text).Entries.ContainsKey("Gone"));
            CollectionAssert.IsEmpty(CatalogCheck.Problems(PoFile.Parse(text), "pl"));
        }
    }

    /// <summary>Language files only warn (issue #594): they come from Weblate and never block a build.</summary>
    public class TranslationWarningTests
    {
        [Test]
        public void ABrokenLanguageFileWarnsAndPassesTheCheck()
        {
            string root = Path.Combine(Path.GetTempPath(), "osi18n-warn-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Assets", "OpenSkylines"));
            Directory.CreateDirectory(Path.Combine(root, "Assets", "StreamingAssets", "Packages"));
            Directory.CreateDirectory(Program.LanguagesFolder(root));
            try
            {
                File.WriteAllText(Program.TemplatePath(root), Program.TemplateText(root));
                File.WriteAllText(Path.Combine(Program.LanguagesFolder(root), "fr-FR.po"),
                    "msgid \"\"\nmsgstr \"\"\n\"Language: fr-FR\\n\"\n\nmsgid \"Welcome to {0}\"\nmsgstr \"Bienvenue\"\n");

                var output = new StringWriter();
                Assert.AreEqual(0, Program.Check(root, output), output.ToString());
                CollectionAssert.IsEmpty(Program.Problems(root));
                Assert.AreEqual(1, Program.TranslationWarnings(root).Count);
                StringAssert.Contains("warning: Assets/StreamingAssets/Languages/fr-FR.po", output.ToString());

                // The template is the code's side: it still fails.
                File.WriteAllText(Program.TemplatePath(root), "stale");
                Assert.AreEqual(1, Program.Check(root, new StringWriter()));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>The repository itself: no hard-coded text and an up-to-date template. Its language files are only reported.</summary>
    public class RepositoryTests
    {
        static readonly string Root = Program.FindRoot(Directory.GetCurrentDirectory());

        [Test]
        public void HasNoStringProblems()
        {
            Assert.IsNotNull(Root);
            foreach (string warning in Program.TranslationWarnings(Root))
            {
                TestContext.Progress.WriteLine("warning: " + warning);
            }

            List<string> problems = Program.Problems(Root);
            Assert.IsTrue(problems.Count == 0, "Run `dotnet run --project DotNet/OpenSkylines.I18n -- check` for details:\n" + string.Join("\n", problems));
        }

        [Test]
        public void TheTemplateTranslatesUnitsAndDates()
        {
            PoFile pot = PoFile.Parse(File.ReadAllText(Program.TemplatePath(Root)));
            Assert.IsTrue(pot.Messages.Any(m => m.Context == "unit" && m.Id == "{0} km"));
            Assert.IsTrue(pot.Messages.Any(m => m.Context == "month" && m.Id == "May"));
            Assert.IsTrue(pot.Messages.Any(m => m.Id == "New game"));
        }

        [Test]
        public void FindsTheGamesAchievementTexts()
        {
            string package = Path.Combine(PackageTexts.PackagesFolder(Root), "core.achievements");
            List<FoundText> texts = PackageTexts.AchievementTexts(Root, package).ToList();
            FoundText name = texts.Single(t => t.Id == "A thousand neighbours");
            Assert.AreEqual("Assets/StreamingAssets/Packages/core.achievements/achievements/game.toml", name.File);
            Assert.Greater(name.Line, 1);
            Assert.IsTrue(name.Comments.Any(c => c.Contains("core.achievements/first-thousand")));
            Assert.IsTrue(texts.Any(t => t.Id == "Reach a population of 1 000."));
            Assert.IsTrue(PackageTexts.Find(Root).Any(t => t.Id == "Mission accomplished"));
        }

        [Test]
        public void FindsTheGamesPublicHolidayNames()
        {
            string package = Path.Combine(PackageTexts.PackagesFolder(Root), "core.rules-portugal");
            List<FoundText> texts = PackageTexts.HolidayTexts(Root, package).ToList();
            Assert.AreEqual(13, texts.Count);
            Assert.IsTrue(texts.Any(t => t.Id == "Freedom Day"));
            Assert.IsTrue(PackageTexts.Find(Root).Any(t => t.Id == "Bastille Day"));
        }

        [Test]
        public void FindsTheGamesTransportTypeNames()
        {
            string package = Path.Combine(PackageTexts.PackagesFolder(Root), "core.transport");
            List<FoundText> texts = PackageTexts.TransportTexts(Root, package).ToList();
            FoundText depot = texts.Single(t => t.Id == "Bus depot, 40 buses");
            Assert.AreEqual("Assets/StreamingAssets/Packages/core.transport/transport/facilities.toml", depot.File);
            Assert.Greater(depot.Line, 1);
            Assert.IsTrue(depot.Comments.Any(c => c.Contains("bus.depot")));
            foreach (string name in new[] { "Car ferry, ro-pax", "Suspended monorail", "Gondola lift, 10-seat cabins", "Airship mast and hangar",
                         "Street lift tower, two cabins", "Hill funicular", "International airport", "Narrow-body airliner", "High-speed station, 400 m platform" })
            {
                Assert.IsTrue(texts.Any(t => t.Id == name), name);
            }

            Assert.IsTrue(PackageTexts.Find(Root).Any(t => t.Id == "Tram depot, 12 trams"));
        }
    }
}
