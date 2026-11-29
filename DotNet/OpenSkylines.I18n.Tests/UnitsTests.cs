using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;

namespace OpenSkylines.I18n.Tests
{
    /// <summary>
    /// Every number a player reads follows the metric or imperial choice
    /// (issue #776; docs/TRANSLATING.md, "Units"): no text may write a unit
    /// beside a number itself. DisplayUnits writes them, and its unit symbols
    /// (the "unit" context) are the only translatable texts that may. A line
    /// that rightly keeps its unit (a fixed engineering name) says why in a
    /// <c>// units-ignore: reason</c> comment on it or on the line above.
    /// </summary>
    public class UnitsTests
    {
        const string Ignore = "units-ignore:";

        // A unit that differs between metric and imperial. Units both systems use here (µg/m³, W/m², dB, kWh, MW) are not listed.
        const string Unit = @"(?:km/h|mph|m³/s|ft³/s|m/s|L/s|gpm|km²|mi²|m²|ft²|m³|ft³|yd³|km|cm|mm|°C|°F|ft|mi|ha|ac|kg|lb|t|m|" +
                            @"met(?:re|er)s?|kilomet(?:re|er)s?|hectares?|acres?|feet|miles?|tonnes?)";

        // After a value (a placeholder or a digit); or a unit that is one wherever it stands, and a unit in a label's brackets.
        static readonly Regex s_Unit = new Regex(
            @"(?:\}|\d)(?:[   ]|-)?" + Unit + @"(?![\p{L}\d²³])|km/h|°[CF](?!\p{L})|(?<![\p{L}])mph(?![\p{L}])|km²|m³|m²|\((?:m|km|ft|mi|cm|mm|ha)\)|^\p{Lu}\p{Ll}+ (?:km|mi|ft)$|(?:\bper |\ba |/|place-)(?:km|kilomet(?:re|er))(?![\p{L}])",
            RegexOptions.Compiled);

        // Where text stays metric: the developer console, whose commands are typed in metric, the debug
        // overlays, and the asset editor and its checks, which edit asset files written in metric.
        static bool KeepsMetric(string rel) =>
            rel.Contains("/UI/Console/") || rel.Contains("/Presentation/Debugging/") || rel.Contains("/AssetEditor/") ||
            rel.EndsWith("Console.cs", StringComparison.Ordinal) || rel.EndsWith("ConsoleCommands.cs", StringComparison.Ordinal) ||
            rel.EndsWith("/AssetChecks.cs", StringComparison.Ordinal) || rel.EndsWith("/LucideIcons.cs", StringComparison.Ordinal);

        static readonly Regex s_SameInBoth = new Regex(@"[µμ]g/m³|W/m²", RegexOptions.Compiled);

        static bool HasUnit(string text) => text != null && s_Unit.IsMatch(s_SameInBoth.Replace(text, string.Empty));

        static readonly string Root = Program.FindRoot(Directory.GetCurrentDirectory());

        static bool Ignored(string[] lines, int line) =>
            new[] { line, line - 1 }.Any(n => n >= 1 && n <= lines.Length && lines[n - 1].Contains(Ignore, StringComparison.Ordinal));

        [TestCase("{0} m")]
        [TestCase("{0} of {1} tonnes")]
        [TestCase("Compact roundabout, 26 m across")]
        [TestCase("Width (km)")]
        [TestCase("Road: {0} km/h")]
        [TestCase("{0} per m²")]
        [TestCase("{x:0.#} cm")]
        public void SeesAHardCodedUnit(string text) => Assert.That(HasUnit(text), Is.True);

        [TestCase("{0} min")]
        [TestCase("{1} million height samples")]
        [TestCase("{0} µg/m³ of fine particles")]
        [TestCase("{0} MW now; {1} MWh this year")]
        [TestCase("{0} metro lines")]
        [TestCase("Runs at {0}.")]
        [TestCase("{0} months")]
        public void LeavesOtherTextAlone(string text) => Assert.That(HasUnit(text), Is.False);

        [Test]
        public void NoTranslatedTextWritesItsOwnUnit()
        {
            var scanner = new StringScanner(Root);
            foreach (string file in StringScanner.GameSources(Root)) scanner.AddFile(file);
            scanner.Scan();
            Assert.That(scanner.Texts.Count, Is.GreaterThan(1000), "the game's texts were found");

            var lines = new Dictionary<string, string[]>();
            var bad = new List<string>();
            foreach (FoundText text in scanner.Texts)
            {
                if (text.Context == "unit" || KeepsMetric("/" + text.File) || !(HasUnit(text.Id) || HasUnit(text.IdPlural))) continue;
                if (!lines.TryGetValue(text.File, out string[] source))
                {
                    lines[text.File] = source = File.ReadAllLines(Path.Combine(Root, text.File));
                }

                if (!Ignored(source, text.Line)) bad.Add($"{text.File}:{text.Line}: \"{text.Id}\"");
            }

            Assert.That(bad, Is.Empty, "write the number with DisplayUnits and pass it in:\n" + string.Join("\n", bad.Distinct()));
        }

        /// <summary>Text built without a translation in what draws on the screen (<see cref="KeepsMetric"/> aside).</summary>
        [Test]
        public void NoUntranslatedScreenTextWritesItsOwnUnit()
        {
            var bad = new List<string>();
            int files = 0;
            foreach (string file in StringScanner.GameSources(Root))
            {
                string rel = file.Substring(Root.Length).Replace('\\', '/').TrimStart('/');
                bool screen = rel.StartsWith("Assets/OpenSkylines/UI/", StringComparison.Ordinal) ||
                              rel.StartsWith("Assets/OpenSkylines/Presentation/", StringComparison.Ordinal);
                if (!screen || KeepsMetric("/" + rel)) continue;

                files++;
                string code = File.ReadAllText(file);
                string[] source = code.Replace("\r\n", "\n").Split('\n');
                foreach (var node in CSharpSyntaxTree.ParseText(code).GetRoot().DescendantNodes())
                {
                    // An interpolated string is read whole, its holes as "{}".
                    string text = node is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
                        ? literal.Token.ValueText
                        : node is InterpolatedStringExpressionSyntax interpolated
                            ? string.Concat(interpolated.Contents.Select(c => c is InterpolatedStringTextSyntax t ? t.TextToken.ValueText : "{}"))
                            : null;
                    if (!HasUnit(text)) continue;
                    // Log lines are for the developer.
                    if (node.Ancestors().OfType<InvocationExpressionSyntax>().Any(i => i.Expression.ToString().StartsWith("Debug.Log", StringComparison.Ordinal))) continue;
                    int line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    if (!Ignored(source, line)) bad.Add($"{rel}:{line}: \"{text}\"");
                }
            }

            Assert.That(files, Is.GreaterThan(100));
            Assert.That(bad, Is.Empty, "write the number with DisplayUnits:\n" + string.Join("\n", bad));
        }
    }
}
