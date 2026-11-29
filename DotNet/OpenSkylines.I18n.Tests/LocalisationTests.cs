using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using NUnit.Framework;

namespace OpenSkylines.I18n.Tests
{
    public class PluralRuleTests
    {
                [TestCase(0, 1)]
        [TestCase(1, 0)]
        [TestCase(2, 1)]
        [TestCase(-1, 0)]
        public void EnglishIsOneAndOther(long n, int form) => Assert.AreEqual(form, PluralRule.OneOther.FormFor(n));

                [TestCase(1, 0)]
        [TestCase(2, 1)]
        [TestCase(4, 1)]
        [TestCase(5, 2)]
        [TestCase(12, 2)]
        [TestCase(22, 1)]
        [TestCase(25, 2)]
        [TestCase(112, 2)]
        public void PolishHasThreeForms(long n, int form)
        {
            PluralRule rule = PluralRule.ForLanguage("pl-PL");
            Assert.AreEqual(3, rule.Count);
            Assert.AreEqual(form, rule.FormFor(n));
        }

        [Test]
        public void FrenchAndBrazilianPortugueseCountZeroAsOne()
        {
            Assert.AreEqual(0, PluralRule.ForLanguage("fr-FR").FormFor(0));
            Assert.AreEqual(0, PluralRule.ForLanguage("pt-BR").FormFor(0));
            Assert.AreEqual(1, PluralRule.ForLanguage("pt-PT").FormFor(0));
            Assert.AreEqual(0, PluralRule.ForLanguage("ja").FormFor(5));
        }

        [Test]
        public void ReadsHeaderRulesWithPrecedence()
        {
            PluralRule rule = PluralRule.Parse("nplurals=3; plural=n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2;");
            Assert.AreEqual(new[] { 0, 1, 2, 0, 2, 2 }, new long[] { 1, 3, 11, 21, 111, 5 }.Select(rule.FormFor).ToArray());
            Assert.AreEqual(1, PluralRule.Parse("nplurals=2; plural=!(n == 1);").FormFor(7));
            Assert.AreEqual(1, PluralRule.Parse("nplurals=2; plural=1 + 2 * 3 == 7;").FormFor(0));
        }

                [TestCase("")]
        [TestCase("plural=n != 1;")]
        [TestCase("nplurals=2; plural=(n != 1;")]
        [TestCase("nplurals=2; plural=x;")]
        [TestCase("nplurals=9; plural=0;")]
        public void BrokenRulesAreRejected(string text)
        {
            Assert.Throws<FormatException>(() => PluralRule.Parse(text));
            Assert.AreSame(PluralRule.OneOther, PluralRule.TryParse(text, PluralRule.OneOther));
        }

        [Test]
        public void AnOutOfRangeFormFallsToTheLast() => Assert.AreEqual(1, PluralRule.Parse("nplurals=2; plural=n;").FormFor(5));
    }

    public class LanguageCodeTests
    {
                [TestCase("pt_pt", "pt-PT")]
        [TestCase("PT-br", "pt-BR")]
        [TestCase("en-GB", "en-GB")]
        [TestCase("sr-latn-rs", "sr-Latn-RS")]
        [TestCase("es-419", "es-419")]
        [TestCase(" ", "")]
        public void Normalises(string input, string expected) => Assert.AreEqual(expected, LanguageCode.Normalise(input));

        [Test]
        public void FallsBackFromRegionToLanguage() =>
            Assert.AreEqual(new[] { "sr-Latn-RS", "sr-Latn", "sr" }, LanguageCode.FallbackChain("sr_latn_rs").ToArray());
    }

    public class PoFileTests
    {
        const string Sample =
            "# A translator's note\n" +
            "msgid \"\"\nmsgstr \"\"\n\"Language: pl\\n\"\n\"Language-Name: Polski\\n\"\n" +
            "\"Plural-Forms: nplurals=3; plural=(n==1 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);\\n\"\n\n" +
            "#. TRANSLATORS: the main menu\n#: Assets/OpenSkylines/UI/Menu/MainMenu.cs\nmsgid \"Start\"\nmsgstr \"Start\"\n\n" +
            "msgctxt \"verb\"\nmsgid \"Load\"\nmsgstr \"Wczytaj\"\n\n" +
            "msgctxt \"electrical\"\nmsgid \"Load\"\nmsgstr \"Obciążenie\"\n\n" +
            "#, csharp-format\nmsgid \"{0} household\"\nmsgid_plural \"{0} households\"\nmsgstr[0] \"{0} gospodarstwo\"\nmsgstr[1] \"{0} gospodarstwa\"\nmsgstr[2] \"{0} gospodarstw\"\n\n" +
            "msgid \"\"\n\"Two \"\n\"lines\\n\"\nmsgstr \"\"\n\"Dwie \"\n\"linie\\n\"\n\n" +
            "#, fuzzy\nmsgid \"Unsure\"\nmsgstr \"Niepewne\"\n\n" +
            "msgid \"Empty\"\nmsgstr \"\"\n\n" +
            "msgid \"{0} tree\"\nmsgid_plural \"{0} trees\"\nmsgstr[0] \"{0} drzewo\"\nmsgstr[1] \"\"\nmsgstr[2] \"\"\n\n" +
            "#~ msgid \"Gone\"\n#~ msgstr \"Nie ma\"\n";

        [Test]
        public void ReadsEverythingATranslationNeeds()
        {
            PoFile file = PoFile.Parse(Sample);
            Assert.AreEqual("pl", file.Language);
            Assert.AreEqual("Polski", file.Headers["Language-Name"]);
            Assert.AreEqual(3, file.PluralRule.Count);
            Assert.AreEqual("Start", file.Entries["Start"]);
            Assert.AreEqual("Wczytaj", file.Entries[Catalog.KeyOf("verb", "Load")]);
            Assert.AreEqual("Obciążenie", file.Entries[Catalog.KeyOf("electrical", "Load")]);
            Assert.IsFalse(file.Entries.ContainsKey("Load"));
            Assert.AreEqual(new[] { "{0} gospodarstwo", "{0} gospodarstwa", "{0} gospodarstw" }, file.Plurals["{0} household"]);
            Assert.AreEqual("Dwie linie\n", file.Entries["Two lines\n"]);
            Assert.IsFalse(file.Entries.ContainsKey("Unsure"));
            Assert.IsFalse(file.Entries.ContainsKey("Empty"));
            Assert.IsFalse(file.Plurals.ContainsKey("{0} tree"), "a plural with a missing form is not used");
            Assert.IsFalse(file.Messages.Any(m => m.Id == "Gone"));
            PoEntry start = file.Messages.Single(m => m.Id == "Start");
            Assert.AreEqual(new[] { "TRANSLATORS: the main menu" }, start.ExtractedComments);
            Assert.AreEqual(new[] { "Assets/OpenSkylines/UI/Menu/MainMenu.cs" }, start.References);
        }

        [Test]
        public void WritesWhatItReads()
        {
            PoFile file = PoFile.Parse(Sample);
            PoFile again = PoFile.Parse(file.Write());
            Assert.AreEqual(file.Entries, again.Entries);
            Assert.AreEqual(file.Headers, again.Headers);
            Assert.AreEqual(file.Plurals.Keys.OrderBy(k => k), again.Plurals.Keys.OrderBy(k => k));
            Assert.AreEqual(file.Messages.Count, again.Messages.Count);
            Assert.AreEqual(file.Write(), again.Write());
        }

        [Test]
        public void ReadsWindowsLineEndingsAndQuotes()
        {
            PoFile file = PoFile.Parse("msgid \"Say \\\"hi\\\"\"\r\nmsgstr \"Diz \\\"olá\\\"\"\r\n");
            Assert.AreEqual("Diz \"olá\"", file.Entries["Say \"hi\""]);
        }
    }

    // Translations is static; NUnit runs these one at a time (no [Parallelizable]).
    public class TranslationsTests
    {
        string m_Folder;

        [SetUp]
        public void MakeFolder()
        {
            m_Folder = Path.Combine(Path.GetTempPath(), "osi18n-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_Folder);
        }

        [TearDown]
        public void BackToEnglish()
        {
            Translations.Use(null);
            Directory.Delete(m_Folder, true);
        }

        [Test]
        public void EnglishIsTheBaseAndNeedsNoFile()
        {
            Translations.Load("en-GB", m_Folder);
            Assert.AreEqual("en-GB", Translations.Language);
            Assert.AreEqual("Colour", Translations.T("Colour"));
            Assert.AreEqual("Welcome to Lisboa", Translations.T("Welcome to {0}", "Lisboa"));
            Assert.AreEqual("1 household", Translations.N(1, "{0} household", "{0} households"));
            Assert.AreEqual("2,500 households", Translations.N(2500, "{0:#,0} household", "{0:#,0} households"));
            Assert.AreEqual("Load", Translations.TC("verb", "Load"));
        }

        [Test]
        public void TranslatesWithContextsPluralsAndFallback()
        {
            File.WriteAllText(Path.Combine(m_Folder, "pl.po"),
                "msgid \"\"\nmsgstr \"\"\n\"Language: pl\\n\"\n\n" +
                "msgctxt \"verb\"\nmsgid \"Load\"\nmsgstr \"Wczytaj\"\n\n" +
                "msgid \"{0} household\"\nmsgid_plural \"{0} households\"\nmsgstr[0] \"{0} gospodarstwo\"\nmsgstr[1] \"{0} gospodarstwa\"\nmsgstr[2] \"{0} gospodarstw\"\n\n" +
                "msgid \"{0} in {1}\"\nmsgid_plural \"{0} in {1}\"\nmsgstr[0] \"{0} w {1}\"\nmsgstr[1] \"{0} w {1}\"\nmsgstr[2] \"{0} w {1}\"\n");
            Translations.Load("pl-PL", m_Folder);
            Assert.AreEqual("pl-PL", Translations.Language);
            Assert.AreEqual("Wczytaj", Translations.TC("verb", "Load"));
            Assert.AreEqual("Load", Translations.T("Load"));
            Assert.AreEqual("1 gospodarstwo", Translations.N(1, "{0} household", "{0} households"));
            Assert.AreEqual("3 gospodarstwa", Translations.N(3, "{0} household", "{0} households"));
            Assert.AreEqual("5 gospodarstw", Translations.N(5, "{0} household", "{0} households"));
            Assert.AreEqual("2 w Lisboa", Translations.N(2, "{0} in {1}", "{0} in {1}", "Lisboa"));
            Assert.AreEqual("Not translated", Translations.T("Not translated"));
        }

        [Test]
        public void LaterSourcesWinAndRegionsOverrideTheLanguage()
        {
            string shipped = Path.Combine(m_Folder, "shipped");
            string community = Path.Combine(m_Folder, "community");
            Directory.CreateDirectory(shipped);
            Directory.CreateDirectory(community);
            File.WriteAllText(Path.Combine(shipped, "pt.po"), "msgid \"Bus\"\nmsgstr \"Autocarro\"\n\nmsgid \"Train\"\nmsgstr \"Comboio\"\n\nmsgid \"Mods\"\nmsgstr \"Mods\"\n");
            File.WriteAllText(Path.Combine(shipped, "pt-BR.po"), "msgid \"\"\nmsgstr \"\"\n\"Language: pt-BR\\n\"\n\"Language-Name: Português (Brasil)\\n\"\n\nmsgid \"Bus\"\nmsgstr \"Ônibus\"\n\nmsgid \"Train\"\nmsgstr \"Trem\"\n");
            File.WriteAllText(Path.Combine(community, "pt-BR.po"), "msgid \"Train\"\nmsgstr \"Trem!\"\n");
            var package = TranslationSource.From("someone.pack", () => new[] { "pt_BR" }, code => code == "pt-BR" ? "msgid \"Mods\"\nmsgstr \"Modificações\"\n" : null);
            var sources = new[] { TranslationSource.Folder(shipped), package, TranslationSource.Folder(community) };

            Translations.Load("pt-BR", sources);
            Assert.AreEqual("Ônibus", Translations.T("Bus"));
            Assert.AreEqual("Trem!", Translations.T("Train"));
            Assert.AreEqual("Modificações", Translations.T("Mods"));
            Assert.AreEqual(new[] { "en-GB", "pt", "pt-BR" }, Translations.Available(sources));
            Assert.AreEqual("Português (Brasil)", Translations.NativeName("pt-BR", sources));

            Translations.Load("pt-PT", sources);
            Assert.AreEqual("pt-PT", Translations.Language);
            Assert.AreEqual("Autocarro", Translations.T("Bus"));
        }

        [Test]
        public void AnUnknownLanguageStaysInEnglish()
        {
            Translations.Load("xx", m_Folder);
            Assert.AreEqual(Translations.English, Translations.Language);
        }

        [Test]
        public void LanguageSetsTheNumberStyle()
        {
            Translations.Use("pt-PT", new Dictionary<string, string>());
            Assert.AreEqual("12,4 km", DisplayUnits.Length(12_400, UnitSystem.Metric));
            Assert.AreEqual("12,3 of 5", Translations.T("{0:0.0} of {1}", 12.34, 5)); // no translation: English pattern, Portuguese number
            Translations.Use("en-GB", null);
            Assert.AreEqual("12.4 km", DisplayUnits.Length(12_400, UnitSystem.Metric));
        }

        [Test]
        public void PseudoLanguageMarksTranslatedTextAndKeepsPlaceholders()
        {
            Translations.Load(Translations.Pseudo);
            Assert.IsTrue(Translations.IsPseudo);
            string text = Translations.T("Welcome to {0}", "Lisboa");
            StringAssert.StartsWith("[", text);
            StringAssert.Contains("Lisboa", text);
            StringAssert.DoesNotContain("Welcome", text);
            StringAssert.EndsWith("]", text);
            StringAssert.Contains("<b>", PseudoLocale.Transform("a <b>bold</b> move"));
            Assert.AreEqual(string.Empty, PseudoLocale.Transform(string.Empty));
        }

        [Test]
        public void ABrokenEntryIsLeftOutAndShowsInEnglish()
        {
            File.WriteAllText(Path.Combine(m_Folder, "fr.po"),
                "msgid \"\"\nmsgstr \"\"\n\"Language: fr\\n\"\n\"Plural-Forms: nplurals=2; plural=(n > 1);\\n\"\n\n" +
                "msgid \"Welcome to {0}\"\nmsgstr \"Bienvenue\"\n\n" +
                "msgid \"Hello {0}\"\nmsgstr \"Salut {0} {1}\"\n\n" +
                "msgid \"Day {0}\"\nmsgstr \"Jour {0} {\"\n\n" +
                "msgid \"Bus\"\nmsgstr \"Autobus\"\n\n" +
                "msgid \"{0} bus\"\nmsgid_plural \"{0} buses\"\nmsgstr[0] \"{0} autobus\"\n\n" +
                "msgid \"{0} car\"\nmsgid_plural \"{0} cars\"\nmsgstr[0] \"{0} voiture\"\nmsgstr[1] \"{2} voitures\"\n\n" +
                "msgid \"{0} tram\"\nmsgid_plural \"{0} trams\"\nmsgstr[0] \"un tram\"\nmsgstr[1] \"{0} trams\"\n");
            var warnings = new List<string>();
            Translations.Load("fr", new[] { TranslationSource.Folder(m_Folder) }, warnings);

            Assert.AreEqual("Welcome to Lisboa", Translations.T("Welcome to {0}", "Lisboa"));
            Assert.AreEqual("Hello Ana", Translations.T("Hello {0}", "Ana"));
            Assert.AreEqual("Day 3", Translations.T("Day {0}", 3));
            Assert.AreEqual("3 buses", Translations.N(3, "{0} bus", "{0} buses"));
            Assert.AreEqual("3 cars", Translations.N(3, "{0} car", "{0} cars"));
            Assert.AreEqual("Autobus", Translations.T("Bus"), "sound entries stay");
            Assert.AreEqual("un tram", Translations.N(1, "{0} tram", "{0} trams"));
            Assert.AreEqual(5, warnings.Count, string.Join("\n", warnings));
            StringAssert.Contains("fr.po: left out:", warnings[0]);
        }

        [Test]
        public void ABrokenEntryOverASoundOneKeepsTheSoundOne()
        {
            var catalog = new Catalog("fr");
            catalog.Merge(PoFile.Parse("msgid \"Welcome to {0}\"\nmsgstr \"Bienvenue à {0}\"\n"));
            catalog.Merge(PoFile.Parse("msgid \"Welcome to {0}\"\nmsgstr \"Bienvenue\"\n"));
            Assert.AreEqual("Bienvenue à {0}", catalog.Get(null, "Welcome to {0}"));
        }

        [TestCase("nplurals=2; plural=n > 99999999999999999999999;")]
        [TestCase("nplurals=2; plural=@;")]
        public void ABrokenPluralRuleFallsBackAndNeverThrows(string rule)
        {
            Assert.AreSame(PluralRule.OneOther, PluralRule.TryParse(rule, PluralRule.OneOther));
        }

        [Test]
        public void AnEndlessPluralRuleIsRefused()
        {
            string rule = "nplurals=2; plural=" + new string('(', 100000) + "n" + new string(')', 100000) + ";";
            Assert.AreSame(PluralRule.OneOther, PluralRule.TryParse(rule, PluralRule.OneOther));
        }

        [Test]
        public void BrokenTranslationsDoNotThrow()
        {
            Translations.Use("pl", new Dictionary<string, string> { ["Welcome to {0}"] = "Witaj w {0} {1}" });
            Assert.AreEqual("Witaj w {0} {1} Lisboa", Translations.T("Welcome to {0}", "Lisboa"));
        }
    }

    public class DisplayUnitsTests
    {
        [Test]
        public void LengthsAreMetricOrImperial()
        {
            Assert.AreEqual("850 m", DisplayUnits.Length(850, UnitSystem.Metric));
            Assert.AreEqual("200 km", DisplayUnits.Length(200_000, UnitSystem.Metric));
            Assert.AreEqual("328 ft", DisplayUnits.Length(100, UnitSystem.Imperial));
            Assert.AreEqual("10.0 mi", DisplayUnits.Length(16_093.44, UnitSystem.Imperial));
            Assert.AreEqual("328 ft", DisplayUnits.Height(100, UnitSystem.Imperial));
            Assert.AreEqual("1,200 m", DisplayUnits.Height(1200, UnitSystem.Metric));
        }

        [Test]
        public void AreasVolumesSpeedsAndTemperatures()
        {
            Assert.AreEqual("5 ha", DisplayUnits.Area(50_000, UnitSystem.Metric));
            Assert.AreEqual("96 km²", DisplayUnits.Area(96_000_000, UnitSystem.Metric));
            Assert.AreEqual("10 ac", DisplayUnits.Area(4046.8564224 * 10, UnitSystem.Imperial));
            Assert.AreEqual("1,000 m³", DisplayUnits.Volume(1000, UnitSystem.Metric));
            Assert.AreEqual("50 km/h", DisplayUnits.Speed(50, UnitSystem.Metric));
            Assert.AreEqual("31 mph", DisplayUnits.Speed(50, UnitSystem.Imperial));
            Assert.AreEqual("20 °C", DisplayUnits.Temperature(20, UnitSystem.Metric));
            Assert.AreEqual("68 °F", DisplayUnits.Temperature(20, UnitSystem.Imperial));
        }
    }

    public class CatalogCheckTests
    {
        [Test]
        public void FindsBrokenPlaceholdersFormsAndHeaders()
        {
            PoFile file = PoFile.Parse(
                "msgid \"\"\nmsgstr \"\"\n\"Language: fr\\n\"\n\"Plural-Forms: nplurals=2; plural=(n > 1);\\n\"\n\n" +
                "msgid \"Welcome to {0}\"\nmsgstr \"Bienvenue\"\n\n" +
                "msgid \"{0} of {1}\"\nmsgstr \"{1} sur {0}\"\n\n" +
                "msgid \"{0} bus\"\nmsgid_plural \"{0} buses\"\nmsgstr[0] \"un bus\"\nmsgstr[1] \"{0} bus {2}\"\n\n" +
                "msgid \"{0} car\"\nmsgid_plural \"{0} cars\"\nmsgstr[0] \"{0} voiture\"\nmsgstr[1] \"{0} voitures\"\nmsgstr[2] \"{0} voitures\"\n");
            List<string> problems = CatalogCheck.Problems(file, "fr-FR");
            Assert.IsTrue(problems.Any(p => p.Contains("Welcome to {0}")));
            Assert.IsFalse(problems.Any(p => p.Contains("{0} of {1}")));
            Assert.IsTrue(problems.Any(p => p.Contains("{2}")));
            Assert.IsTrue(problems.Any(p => p.Contains("3 plural forms")));
            Assert.IsTrue(problems.Any(p => p.Contains("named fr-FR")));
            Assert.AreEqual(4, problems.Count);
        }

        [Test]
        public void PlaceholdersIgnoreEscapedBraces() =>
            Assert.AreEqual(new[] { 0, 2 }, CatalogCheck.Placeholders("{0:N0} {{1}} {2,5}").ToArray());
    }
}
