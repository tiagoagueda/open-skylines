using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Tests
{
    /// <summary>The settings' language list (issue #832).</summary>
    public class KnownLanguagesTests
    {
        static string Name(string code) => "<" + code + ">";

        [Test]
        public void InstalledLanguagesComeFirstAndTheOthersAreNotAvailable()
        {
            var list = KnownLanguages.Choices(new[] { "en-GB", "pt-PT" }, Name);
            Assert.That(list[0].Code, Is.EqualTo("en-GB"));
            Assert.That(list[1].Code, Is.EqualTo("pt-PT"));
            Assert.That(list[1].Name, Is.EqualTo("<pt-PT>"), "an installed language names itself");
            Assert.That(list[0].Available && list[1].Available, Is.True);
            Assert.That(list.Skip(2).All(c => !c.Available), Is.True);
            Assert.That(list.Count(c => c.Code == "pt-PT"), Is.EqualTo(1), "not listed twice");
            Assert.That(list.Single(c => c.Code == "pt-BR").Available, Is.False);
            Assert.That(list.Single(c => c.Code == "de").Name, Is.EqualTo("Deutsch"));
            Assert.That(list.Count, Is.GreaterThan(25));
        }

        [Test]
        public void ABareLanguageServesItsRegionsAndAnUnknownOneIsStillListed()
        {
            var list = KnownLanguages.Choices(new[] { "en-GB", "pt", "eo" }, Name);
            Assert.That(list.Any(c => c.Code == "pt-PT" || c.Code == "pt-BR"), Is.False);
            Assert.That(list.Single(c => c.Code == "eo").Available, Is.True);
        }

        [Test]
        public void CodesAreWrittenAsTheGameWritesThemAndNamedOnce()
        {
            var list = KnownLanguages.Choices(new string[0], Name);
            Assert.That(list.All(c => LanguageCode.Normalise(c.Code) == c.Code), Is.True);
            Assert.That(list.Select(c => c.Code).Distinct().Count(), Is.EqualTo(list.Count));
            Assert.That(list.Select(c => c.Name).Distinct().Count(), Is.EqualTo(list.Count));
        }
    }
}
