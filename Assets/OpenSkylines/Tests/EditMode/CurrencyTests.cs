using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
{
    /// <summary>Money as the ruleset's currency shows it (issue #772, docs/RULESETS.md "Currency"). Pure: runs in .NET too.</summary>
    public class CurrencyTests
    {
        Currency m_Before;

        [SetUp]
        public void SetUp() => m_Before = Currency.Current;

        [TearDown]
        public void TearDown() => Currency.Current = m_Before;

        // The number as the language in use writes it, so the test does not depend on it.
        static string N(double value, string format = "#,0") => value.ToString(format, Translations.Culture);

        static string Minus => Translations.Culture.NumberFormat.NegativeSign;

        [Test]
        public void WithoutACurrencyTheNumberIsBare()
        {
            Currency.Current = Currency.None;
            Assert.That(DisplayUnits.Money(1_234_567), Is.EqualTo(N(1_234_567)));
            Assert.That(DisplayUnits.Money(-25), Is.EqualTo(Minus + N(25)));
            Assert.That(DisplayUnits.Money(-0.2), Is.EqualTo(N(0)), "nothing has no sign");
        }

        [Test]
        public void TheSymbolGoesWhereTheFormatSaysAndTheSignBeforeBoth()
        {
            Currency.Current = Currency.Create("EUR", "€", "{amount} {symbol}");
            Assert.That(DisplayUnits.Money(1500), Is.EqualTo(N(1500) + " €"), "the space does not break");
            Assert.That(DisplayUnits.Money(1.5, "#,0.00"), Is.EqualTo(N(1.5, "#,0.00") + " €"));
            Currency.Current = Currency.Create("USD", "$", "{symbol}{amount}");
            Assert.That(DisplayUnits.Money(-1500), Is.EqualTo(Minus + "$" + N(1500)));
            Assert.That(Currency.Create("", "kr").Format, Is.EqualTo("{symbol}{amount}"), "left out, the symbol goes first");
        }

        [Test]
        public void ThePriceScaleChangesOnlyWhatIsShown()
        {
            Currency.Current = Currency.Create("JPY", "¥", "{symbol}{amount}", 160);
            Assert.That(DisplayUnits.Money(10), Is.EqualTo("¥" + N(1600)));
            Assert.That(DisplayUnits.ShortMoney(-10_000, v => N(v / 1000) + "k"), Is.EqualTo(Minus + "¥" + N(1600) + "k"));
        }

        [TestCase("EUR", "", "{amount}", 1)]
        [TestCase("EUR", "much too long", "{amount}", 1)]
        [TestCase("EURO", "€", "{amount}", 1)]
        [TestCase("EUR", "€", "{symbol}", 1)]
        [TestCase("EUR", "€", "{amount}{amount}", 1)]
        [TestCase("EUR", "€", "{amount}", 0)]
        [TestCase("EUR", "€", "{amount}", double.NaN)]
        public void AnUnsoundCurrencyIsRefused(string code, string symbol, string format, double scale) =>
            Assert.Throws<ArgumentException>(() => Currency.Create(code, symbol, format, scale));

        [TestCase("core.rules-portugal/rulesets/portugal.lua")]
        [TestCase("core.rules-france/rulesets/france.lua")]
        public void TheEuroCountriesRulesetsDeclareIt(string file)
        {
            for (string d = Path.GetFullPath(TestContext.CurrentContext.TestDirectory); d != null; d = Path.GetDirectoryName(d))
            {
                string path = Path.Combine(d, "Assets", "StreamingAssets", "Packages", file);
                if (!File.Exists(path)) continue;
                Assert.That(File.ReadAllText(path), Does.Contain("currency = { code = \"EUR\", symbol = \"€\""));
                return;
            }

            // Unity runs tests from the project folder.
            Assert.That(File.ReadAllText(Path.Combine("Assets", "StreamingAssets", "Packages", file)), Does.Contain("currency = { code = \"EUR\""));
        }
    }
}
