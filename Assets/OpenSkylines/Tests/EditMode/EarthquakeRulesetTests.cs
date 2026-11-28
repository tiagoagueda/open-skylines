using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Scripting;
using UnityEngine;

namespace OpenSkylines.Tests
{
    /// <summary>The rulesets' <c>earthquakes</c> table (issue #346), read the way a game reads it.</summary>
    public class EarthquakeRulesetTests
    {
        static SimClock Clock => SimClock.Create(42, GameCalendar.DefaultStartMs);

        static string Packages => Path.Combine(Application.streamingAssetsPath, "Packages");

        static Ruleset Load(string package, string file) =>
            Ruleset.FromSource(package, File.ReadAllText(Path.Combine(Packages, package, "rulesets", file)), "rulesets/" + file, Clock);

        [Test]
        public void PortugalHasLisbonsHazardAndItsCodes()
        {
            using Ruleset r = Load("core.rules-portugal", "portugal.lua");
            EarthquakeRules q = r.Earthquakes;
            Assert.That(q, Is.Not.Null);
            Assert.That(q.ReferencePgaG, Is.EqualTo(0.15).Within(1e-9));
            Assert.That(q.MaxMagnitude, Is.EqualTo(8.7).Within(1e-9));
            Assert.That(q.CodeFor(1950), Is.EqualTo(SeismicCode.PreCode));
            Assert.That(q.CodeFor(1970), Is.EqualTo(SeismicCode.Low));
            Assert.That(q.CodeFor(2000), Is.EqualTo(SeismicCode.Moderate));
            Assert.That(q.CodeFor(2020), Is.EqualTo(SeismicCode.High));
        }

        [Test]
        public void FranceAndTheDefaultRules()
        {
            using Ruleset fr = Load("core.rules-france", "france.lua");
            Assert.That(fr.Earthquakes.MaxMagnitude, Is.EqualTo(6.5).Within(1e-9));
            Assert.That(fr.Earthquakes.CodeFor(1995), Is.EqualTo(SeismicCode.Moderate));

            using Ruleset plain = Load("core.rules", "default.lua");
            Assert.That(plain.Earthquakes, Is.Null, "the game's defaults");
        }

        [Test]
        public void BadTablesAreRefused()
        {
            Assert.Throws<ScriptException>(() => Ruleset.FromSource("test", "return { id = 'x', earthquakes = { shaking = 1 } }", "x.lua", Clock).Dispose());
            Assert.Throws<ScriptException>(() => Ruleset.FromSource("test", "return { id = 'x', earthquakes = { codes = { { from = 1990, code = 'strong' } } } }", "x.lua", Clock).Dispose());
            Assert.Throws<ScriptException>(() => Ruleset.FromSource("test", "return { id = 'x', earthquakes = { codes = { { from = 1990, code = 'high' }, { from = 1980, code = 'low' } } } }", "x.lua", Clock).Dispose());
        }
    }
}
