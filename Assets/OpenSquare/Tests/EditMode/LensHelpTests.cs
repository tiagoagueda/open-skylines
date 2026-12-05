using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSquare.UI;

namespace OpenSquare.Tests
{
    /// <summary>The line every legend ends with (issue #685): one each, and no legend without one.</summary>
    public class LensHelpTests
    {
        static string HudFolder() =>
            Path.GetFullPath(Path.Combine(BasePackDatesTests.PackagesFolder(), "..", "..", "OpenSquare", "UI", "Hud"));

        [Test]
        public void EveryLineIsOneSentenceThatSaysWhatToDo()
        {
            Assert.That(LensHelp.Lenses.Count(), Is.GreaterThan(25));
            foreach (string lens in LensHelp.Lenses)
            {
                string help = LensHelp.For(lens);
                Assert.That(help, Does.StartWith("To improve: ").Or.StartWith("To use: "), lens);
                Assert.That(help, Does.EndWith("."), lens);
                Assert.That(help, Does.Not.Contain("\n"), lens);
                Assert.That(help.Length, Is.LessThanOrEqualTo(180), lens);
            }

            Assert.That(LensHelp.For("no-such-lens"), Is.Null);
            Assert.That(LensHelp.For(null), Is.Null);
        }

        [Test]
        public void EveryMapLegendNamesALensWithALine()
        {
            var sources = Directory.GetFiles(HudFolder(), "*.cs").ToDictionary(Path.GetFileName, File.ReadAllText);
            Assert.That(sources.Count, Is.GreaterThan(30), "the HUD's sources");
            var found = new List<string>();
            foreach (KeyValuePair<string, string> source in sources)
            {
                // Doc comments quote the call; LayerLens gives its own id (checked below).
                foreach (Match call in Regex.Matches(source.Value, @"^(?!\s*///).*?new MapLegend\((?<args>.*)\);", RegexOptions.Multiline))
                {
                    if (source.Key == "LayerLens.cs") continue;
                    Match lens = Regex.Match(call.Groups["args"].Value, @"lens:\s*(?:""(?<text>[^""]+)""|(?<constant>\w+))");
                    Assert.That(lens.Success, Is.True, source.Key + ": a MapLegend with no lens: id; add its line to LensHelp");
                    string id = lens.Groups["text"].Success
                        ? lens.Groups["text"].Value
                        : Regex.Match(source.Value, @"const string " + lens.Groups["constant"].Value + @" = ""(?<id>[^""]+)""").Groups["id"].Value;
                    Assert.That(LensHelp.For(id), Is.Not.Null, source.Key + ": no line in LensHelp for \"" + id + "\"");
                    found.Add(id);
                }

                foreach (Match lens in Regex.Matches(source.Value, @"new LayerLens<\w+>\s*\{\s*Id = ""(?<id>[^""]+)"""))
                {
                    Assert.That(LensHelp.For(lens.Groups["id"].Value), Is.Not.Null, source.Key + ": " + lens.Groups["id"].Value);
                    found.Add(lens.Groups["id"].Value);
                }

                foreach (Match lens in Regex.Matches(source.Value, @"MapLegend\.HelpLine\(""(?<id>[^""]+)""\)"))
                {
                    found.Add(lens.Groups["id"].Value);
                }
            }

            // Map modes with no legend: their line is in the overlay button's tooltip; each must be a map mode.
            string all = string.Concat(sources.Values);
            foreach (string id in LensHelp.NoLegend)
            {
                Assert.That(LensHelp.For(id), Is.Not.Null, id);
                Assert.That(Regex.IsMatch(all, @"Id = """ + Regex.Escape(id) + @"""|\(""" + Regex.Escape(id) + @""","), Is.True, "no map mode \"" + id + "\"");
                found.Add(id);
            }

            Assert.That(found, Has.Member("noise").And.Member("parking").And.Member("rent").And.Member("districts"));
            Assert.That(LensHelp.Lenses.Except(found), Is.Empty, "lines no legend shows");
        }
    }
}
